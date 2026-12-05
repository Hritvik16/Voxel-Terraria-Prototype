// Assets/CoreEngine/WorldGen/TerrainGenChunkSource.Shell.cs
//
// Engine step 10, COARSE-FIRST GENERATION (Amendment 8.14 §5 rows 12-13;
// ENGINE_PHASE_PLAN.md row 10): a shell-k chunk generated directly at
// 0.1 * 2^k m voxels from the world map, on the same compiled Burst path as
// Generate (step 1) -- no 0.1 m chunk is built first.
//
// A shell-k chunk is 128^3 of its own voxels, 12.8 * 2^k m on a side; its fine
// (0.1 m) origin is coord << (7 + k). Coarse voxel i samples the fine voxel
// origin + (i << k) + half, half = 2^(k-1) - 1 (0 at k = 0): one fine voxel
// below the centre, which matches the cascades' tie-to-solid vote better than
// the centre (task 74 Q2 (a), 2026-10-11; row 13 as amended).
// THE TOP VOXEL (task 74 Q1 (a)): the coarse voxel whose sample is the
// highest one at or below the column's ground height h (S, the column's top
// solid fine voxel -- Material is air/fluid above it) takes, if it is solid,
// the material of the fine voxel AT h, so a distant surface keeps its 0.3 m
// grass/sand/snow layer instead of the soil or rock a sample inside it hits.
// Every coarse voxel is therefore EXACTLY Generate's voxel at one position
// (row 13, Q5 (a)): the same S at (x + 0.5, z + 0.5), the same spacing-1
// MaxStep (its four neighbours are not on the coarse grid, so they are
// sampled here: (x + 1) + 0.5f is the float ColumnJob's grid uses), the same
// column detail and ore multiplier, and the cull record of the 8^3 FINE brick
// that holds the sample (geology is decided per fine brick). Shell 0 is
// Generate itself, byte for byte (ShellChunkTests).
//
// Render-only product (8.14 row 3): it never enters ChunkStore, is never saved
// and is never queried by IWorldQuery. Nothing reads it yet -- step 11 adds the
// shell pools. Edit ops (row 9, task 81): the overload taking an
// EditOpSnapshot applies them after generation (EditOpApply.ApplyToShell).
//
// CAVE FILL (task 83, owner Q44 (a); every shell since task 93b2, owner Q54 (a)):
// shells >= FIRST_FILL_SHELL then fill enclosed underground air, open small cave
// mouths and flatten interior mixed bricks (TerrainGenChunkSource.ShellFill.cs);
// below the surface they are no longer the generator's voxels. Tier 0 is unchanged.
//
// BRICK SKIP (task 82b): the same proofs as Generate's (its header), over a
// brick's 8 coarse sample heights. The samples' fine bricks differ (k >= 3), so
// the brick-geology offsets are only bounded and the pocket test covers the
// fine-brick box all samples lie in; a skipped brick still fills Mats.
//
// THREADING: like Generate -- the map arrays are shared read-only; each call
// writes only the ShellChunk the caller owns (single-writer, CLAUDE.md).
using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using VoxelEngine.Memory;

namespace VoxelEngine.WorldGen
{
    public sealed partial class TerrainGenChunkSource
    {
        /// Shells 0-7: 0.1 m to 12.8 m voxels (8.14 §2a).
        public const int MAX_SHELL = 7;
        /// log2 of the 128-voxel chunk edge (EngineConfig.CHUNK_EDGE_VOXELS).
        private const int CHUNK_SHIFT = 7;

        /// Highest shell-k chunk layer that can hold anything but air.
        public int ShellTopLayer(int shell) => MaxContentY >> (CHUNK_SHIFT + shell);

        /// One shell chunk's scratch and result, owned by one caller (a worker,
        /// later; a test, today). Materials are engine ids, laid out by Index().
        public sealed class ShellChunk : IDisposable
        {
            public int Shell;
            public int3 Coord;
            /// Wholly above every sampled column's ground, water and sea: no
            /// voxel pass ran, Mats is NOT written, every brick is uniform air.
            public bool IsUniformAir;
            /// Edit ops 0..OpsApplied of the save's log are in Mats (task 82: a chunk
            /// that finishes after a newer op lands is caught up before upload).
            public int OpsApplied;
            /// ShellStreamer: this chunk re-makes one the shell already holds (an op redraw).
            public bool Redraw;
            /// Task 93a: edit summaries written into Mats (0 = none), and the snapshot
            /// the streamer handed this generation at dispatch (null = none).
            public int SummariesApplied;
            public VoxelEngine.Streaming.EditSummarySnapshot Summaries;
            /// Task 93b2 (diagnostic): the last generation's time in the column pass,
            /// the voxel pass and the rest (ops, summaries, task 83's fill), ms.
            public double ColumnMs, VoxelMs, RestMs;
            /// Task 93b2d (diagnostic): the last generation ran task 83's fill, and its
            /// time per phase (FILL_PHASES, FillPhaseNames), ms; inside RestMs.
            public bool FillRan;
            public readonly double[] FillMs = new double[FILL_PHASES];
            /// Task 93b2: the last generation took colS/colSt/colCd/top as they were
            /// (the same shell, chunk column and sample offset as the one before).
            public bool ColumnReused;
            // The column the col arrays hold (task 93b2, header COLUMN REUSE).
            internal bool colValid;
            internal object colSource;
            internal int colStamp, colShell, colX, colZ, colHalf;
            /// Do the col arrays hold shell `shell`'s chunk column (x, z)?
            public bool ColumnHolds(int shell, int x, int z) => colValid && colShell == shell && colX == x && colZ == z;
            public NativeArray<byte> Mats;          // 128^3, Index(x, y, z)
            public NativeArray<byte> BrickMat;      // 4096, (bz << 8) | (by << 4) | bx
            public NativeArray<bool> BrickUniform;
            internal NativeArray<TerrainGen.ColumnSample> colS;
            internal NativeArray<float> colSt;
            internal NativeArray<TerrainGen.DetailField.ColumnDetail> colCd;
            internal NativeArray<int> top;
            internal TreeScratch trees;   // task 180: the trees gathered with the column pass
            /// Task 188 (reports): the trees the column pass gathered, and their fine y span
            /// (min lo.y, max hi.y; (MaxValue, MinValue) when none).
            public int TreeCount => trees.counts[0] - trees.counts[2];   // task 253: the props are not trees
            public int PropCount => trees.counts[2];
            public int2 TreeSpanY
            {
                get
                {
                    int2 s = new int2(int.MaxValue, int.MinValue);
                    for (int i = 0; i < TreeCount; i++) s = new int2(math.min(s.x, trees.trees[i].lo.y), math.max(s.y, trees.trees[i].hi.y));
                    return s;
                }
            }

            public ShellChunk(Allocator a = Allocator.Persistent)
            {
                const int E = EngineConfig.CHUNK_EDGE_VOXELS;
                Mats = new NativeArray<byte>(E * E * E, a, NativeArrayOptions.UninitializedMemory);
                BrickMat = new NativeArray<byte>(EngineConfig.BRICKS_PER_CHUNK, a);
                BrickUniform = new NativeArray<bool>(EngineConfig.BRICKS_PER_CHUNK, a);
                colS = new NativeArray<TerrainGen.ColumnSample>(E * E, a, NativeArrayOptions.UninitializedMemory);
                colSt = new NativeArray<float>(E * E, a, NativeArrayOptions.UninitializedMemory);
                colCd = new NativeArray<TerrainGen.DetailField.ColumnDetail>(E * E, a, NativeArrayOptions.UninitializedMemory);
                top = new NativeArray<int>(1, a);
                trees = new TreeScratch(1, a);
            }

            public byte Get(int x, int y, int z) => IsUniformAir ? Materials.Air : Mats[Index(x, y, z)];
            /// The ground height h (fine voxels, S's top solid) of coarse column (x, z)'s sample.
            public int GroundY(int x, int z) => colS[(z << 7) | x].height;
            /// Tests (task 182): coarse column (x, z)'s sample and its fine step, as the voxel pass read them.
            public TerrainGen.ColumnSample Column(int x, int z) => colS[(z << 7) | x];
            public float ColumnStep(int x, int z) => colSt[(z << 7) | x];

            /// Tests and reports: this chunk becomes a copy of `o` (voxels, bricks
            /// and the column data the fill reads).
            public void CopyFrom(ShellChunk o)
            {
                Shell = o.Shell; Coord = o.Coord; IsUniformAir = o.IsUniformAir; OpsApplied = o.OpsApplied; Redraw = false;
                SummariesApplied = o.SummariesApplied; Summaries = o.Summaries;
                Mats.CopyFrom(o.Mats); BrickMat.CopyFrom(o.BrickMat); BrickUniform.CopyFrom(o.BrickUniform);
                colS.CopyFrom(o.colS); colSt.CopyFrom(o.colSt); colCd.CopyFrom(o.colCd); top.CopyFrom(o.top);
                trees.CopyFrom(o.trees);
                colValid = o.colValid; colSource = o.colSource; colStamp = o.colStamp;
                colShell = o.colShell; colX = o.colX; colZ = o.colZ; colHalf = o.colHalf;
            }

            /// Bricks that need a 512-byte body.
            public int DenseBricks
            {
                get
                {
                    if (IsUniformAir) return 0;
                    int n = 0;
                    for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++) if (!BrickUniform[i]) n++;
                    return n;
                }
            }

            /// Default trim threshold for oversized TreeScratch buffers (512 KiB; Shell 4/5 spikes).
            public const long TREE_SCRATCH_TRIM_BYTES = 512 * 1024;

            /// Bytes currently held by this ShellChunk's TreeScratch buffers (diagnostics / tests).
            public long TreeScratchBytes => trees != null ? trees.Bytes : 0;

            /// Shrinks an oversized TreeScratch buffer (e.g. after Shell 4/5) back to minimal
            /// capacity so idle ShellChunks do not permanently retain ~10 MiB each.
            /// Returns true if a trim occurred (which also invalidates column reuse).
            public bool TrimTreeScratch(long maxBytes = TREE_SCRATCH_TRIM_BYTES)
            {
                if (trees == null || trees.Bytes <= maxBytes) return false;
                trees.Trim(1, 0);
                colValid = false;
                return true;
            }

            public void Dispose()
            {
                if (Mats.IsCreated) Mats.Dispose();
                if (BrickMat.IsCreated) BrickMat.Dispose();
                if (BrickUniform.IsCreated) BrickUniform.Dispose();
                if (colS.IsCreated) colS.Dispose();
                if (colSt.IsCreated) colSt.Dispose();
                if (colCd.IsCreated) colCd.Dispose();
                if (top.IsCreated) top.Dispose();
                trees?.Dispose();
            }
        }

        /// 8.14 row 12's GenerateShellChunk: shell `shell`'s chunk `coord` (in
        /// that shell's own chunk units) into `output`, without edit ops (the
        /// overload below applies them).
        /// `sampleIndex` (diagnostic): which of the 2^k fine voxels per axis a
        /// coarse voxel takes; -1 = row 13's 2^(k-1) - 1. ShellChunkTests
        /// reports the old centre 2^(k-1) beside it; nothing else passes it.
        public void GenerateShellChunk(int shell, int3 coord, ShellChunk output, int sampleIndex = -1)
        {
            int half = GenerateShellChunkRaw(shell, coord, output, sampleIndex);
            FillShellChunk(output, half, null);   // task 83: shells >= FIRST_FILL_SHELL
        }

        /// Task 93b2: off = every shell chunk runs its column job (the pre-93b2 work; same bytes).
        public bool ShellColumnReuse = true;
        /// Shell column jobs run (all callers; task 93b2's ShellColumnReuseTests).
        public int ShellColumnPasses => _shellColumnPasses;
        private int _shellColumnPasses;

        /// Generation alone (rows 12-13, exact); returns the sample offset used.
        private int GenerateShellChunkRaw(int shell, int3 coord, ShellChunk output, int sampleIndex, ShellScratch scratch = null)
        {
            if (shell < 0 || shell > MAX_SHELL) throw new ArgumentOutOfRangeException(nameof(shell));
            if (sampleIndex >= (1 << shell)) throw new ArgumentOutOfRangeException(nameof(sampleIndex));
            int3 origin = coord << (CHUNK_SHIFT + shell);
            int half = sampleIndex >= 0 ? sampleIndex : shell == 0 ? 0 : (1 << (shell - 1)) - 1;
            output.Shell = shell; output.Coord = coord; output.IsUniformAir = false; output.OpsApplied = 0; output.SummariesApplied = 0;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            output.VoxelMs = 0;
            output.FillRan = false;
            for (int p = 0; p < FILL_PHASES; p++) output.FillMs[p] = 0;

            // COLUMN REUSE (task 93b2): the column job reads origin.x / origin.z,
            // shift and half, never y -- the same bug task 30 fixed for Generate. A
            // scratch that already holds this column (the streamer hands a scratch
            // the next layer of its column) keeps it: the same job's bytes.
            bool reuse = ShellColumnReuse && output.colValid && output.colSource == this && output.colStamp == _specStamp
                      && output.colShell == shell && output.colX == coord.x && output.colZ == coord.z && output.colHalf == half;
            output.ColumnReused = reuse;
            if (!reuse)
            {
                output.colValid = false;
                int maxTrees = ShellMaxTrees(shell, origin, half);   // task 180
                int maxProps = ShellMaxProps(shell, origin, half);   // task 253 (0 when off or above Props.MAX_SHELL)
                output.trees.Ensure(maxTrees + PropUnits(maxProps), ShellMaxLibTrees(shell, origin, half) + maxProps);   // task 210: + library trees (0 when off)
                new ShellColumnJob
                {
                    h = _h, r = _r, w = _w, cls = _cls, flow = _flow, routeMask = _route, shoreField = _shore, pocketPlane = _pocket, landSigPlane = _landSig, townPlane = _town, ore = _ore, spec = Spec, o = O,
                    origin = origin, shift = shell, half = half,
                    colS = output.colS, colSt = output.colSt, colCd = output.colCd, top = output.top,
                    treePlane = _treePlane, oreCellPlane = _oreCell, gatherTrees = maxTrees > 0 || maxProps > 0, gatherProps = maxProps > 0,
                    trees = output.trees.trees, prims = output.trees.prims, treeCounts = output.trees.counts,
                }.Run();
                System.Threading.Interlocked.Increment(ref _shellColumnPasses);
                output.colValid = true; output.colSource = this; output.colStamp = _specStamp;
                output.colShell = shell; output.colX = coord.x; output.colZ = coord.z; output.colHalf = half;
            }
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            output.ColumnMs = (t1 - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

            // The air fast path of Generate, at the coarse sample positions: above
            // max(ground, still water, sea) Material returns air (its first block).
            if (origin.y + half > output.top[0])
            {
                output.IsUniformAir = true;
                for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++) { output.BrickUniform[i] = true; output.BrickMat[i] = Materials.Air; }
                return half;
            }

            // Task 223: Persistent, not TempJob. Task 224: the worker's reused stats (zeroed = a fresh one), or one-shot.
            var stats = scratch != null ? scratch.voxStats : new NativeArray<int>(4, Allocator.Persistent);
            if (scratch != null) ShellScratch.Zero(stats);
            try
            {
                new ShellVoxelJob
                {
                    toEngine = _toEngine, spec = Spec, o = O, origin = origin, shift = shell, half = half,
                    colS = output.colS, colSt = output.colSt, colCd = output.colCd,
                    mats = output.Mats, brickMat = output.BrickMat, brickUniform = output.BrickUniform,
                    skip = BrickSkip, stats = stats,
                    trees = output.trees.trees, prims = output.trees.prims, treeCount = output.trees.counts[0],
                    townPlane = _town,   // task 190 (length 1 while -towns is off)
                }.Run();
                AddSkipStats(stats, 4);
            }
            finally { if (scratch == null) stats.Dispose(); }
            output.VoxelMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t1) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return half;
        }

        /// Row 12 with ops: generation, then the snapshot's ops in seq order at
        /// this shell's voxel size (row 9), then task 83's fill (shells >= 3; the
        /// ops go first, so a far crater or tunnel open to the sky stays open).
        /// Returns the op count applied (the snapshot's), so a caller can tell
        /// which later ops the chunk lacks.
        /// Task 93a (8.15 §5 "Live"): `summaries`, if given, are written over the
        /// result after the ops and BEFORE the fill (EditSummary.cs): the resident
        /// edited chunks inside this shell chunk, majority-voted to its voxel size.
        /// Task 108 (8.15 E2): a SAVED summary (an evicted chunk, D.5) goes in row 10's
        /// order instead -- ops <= its S, the summary, ops > S -- so an op recorded
        /// after the chunk was saved still shows over it. Live ones (S = int.MaxValue)
        /// go after every op, as before.
        public int GenerateShellChunk(int shell, int3 coord, ShellChunk output, VoxelEngine.Streaming.EditOpSnapshot ops,
                                      VoxelEngine.Streaming.EditSummarySnapshot summaries = null)
            => GenerateShellChunk(shell, coord, output, ops, summaries, null);

        /// Task 224: the same, with the calling worker's reused scratch (null = one-shot scratch per call, the old way).
        /// Same bytes either way (GenScratchHashTests).
        public int GenerateShellChunk(int shell, int3 coord, ShellChunk output, VoxelEngine.Streaming.EditOpSnapshot ops,
                                      VoxelEngine.Streaming.EditSummarySnapshot summaries, ShellScratch scratch)
        {
            int half = GenerateShellChunkRaw(shell, coord, output, -1, scratch);
            long tr = System.Diagnostics.Stopwatch.GetTimestamp();
            int n = ops != null ? ops.Count : 0, done = 0, applied = 0;
            if (summaries != null && n > 0)
                for (int s = -1; (s = VoxelEngine.Streaming.EditSummaryOps.NextOpsBefore(summaries, shell, coord, s, n)) >= 0; )
                {
                    if (s > done) VoxelEngine.Streaming.EditOpApply.ApplyToShell(output, ops.Ops, done, s);
                    done = math.max(done, s);
                    applied += VoxelEngine.Streaming.EditSummaryOps.ApplyToShell(output, summaries, s, s);
                }
            if (n > done) VoxelEngine.Streaming.EditOpApply.ApplyToShell(output, ops.Ops, done, n);
            output.OpsApplied = n;
            if (summaries != null) applied += VoxelEngine.Streaming.EditSummaryOps.ApplyToShell(output, summaries, n);
            output.SummariesApplied = applied;
            FillShellChunk(output, half, ops, false, output.SummariesApplied > 0 ? summaries : null, scratch);
            output.RestMs = (System.Diagnostics.Stopwatch.GetTimestamp() - tr) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return n;
        }

        [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.High, CompileSynchronously = true)]
        private struct ShellColumnJob : IJob
        {
            [ReadOnly] public NativeArray<float> h, r, w;
            [ReadOnly] public NativeArray<byte> cls;
            [ReadOnly] public NativeArray<ushort> flow;
            [ReadOnly] public NativeArray<byte> routeMask;   // task 178b: WorldMap.RouteMask (length 1 = none)
            [ReadOnly] public NativeArray<ushort> shoreField;   // task 180b: GroundRules.BakeShore (length 1 = none)
            [ReadOnly] public NativeArray<int> pocketPlane;   // task 183: FluidPockets site plane (length 1 = none)
            [ReadOnly] public NativeArray<byte> landSigPlane;   // task 189: LandSig weight plane (length 1 = none)
            [ReadOnly] public NativeArray<int> townPlane;   // task 190: Towns plane (length 1 = none)
            [ReadOnly] public NativeArray<byte> ore;
            public TerrainGen.TerrainSpec spec; public TerrainGen.Offsets o;
            public int3 origin;
            public int shift, half;
            public NativeArray<TerrainGen.ColumnSample> colS;   // task 182: read back for mrExpose
            [WriteOnly] public NativeArray<float> colSt;
            [WriteOnly] public NativeArray<TerrainGen.DetailField.ColumnDetail> colCd;
            public NativeArray<int> top;   // [0] = max over sampled columns of max(height, water, sea)
            [ReadOnly] public NativeArray<byte> treePlane;   // task 180
            [ReadOnly] public NativeArray<uint> oreCellPlane;   // task 181
            public bool gatherTrees;
            public bool gatherProps;   // task 253
            public NativeArray<TerrainGen.Tree> trees;
            public NativeArray<TerrainGen.TreePrim> prims;
            public NativeArray<int> treeCounts;

            public unsafe void Execute()
            {
                const int E = 128;
                var map = new TerrainGen.MapView
                {
                    height = (float*)h.GetUnsafeReadOnlyPtr(), rough = (float*)r.GetUnsafeReadOnlyPtr(),
                    water = (float*)w.GetUnsafeReadOnlyPtr(), waterClass = (byte*)cls.GetUnsafeReadOnlyPtr(),
                    flowDir = flow.Length > 1 ? (ushort*)flow.GetUnsafeReadOnlyPtr() : null,   // task 76
                    route = routeMask.Length > 1 ? (byte*)routeMask.GetUnsafeReadOnlyPtr() : null,   // task 178b
                    shore = shoreField.Length > 1 ? (ushort*)shoreField.GetUnsafeReadOnlyPtr() : null,   // task 180b
                    pocket = pocketPlane.Length > 1 ? (int*)pocketPlane.GetUnsafeReadOnlyPtr() : null,   // task 183
                    stream = pocketPlane.Length > 1 ? TerrainGen.PocketStreams.Section((int*)pocketPlane.GetUnsafeReadOnlyPtr(), pocketPlane.Length, spec.mapCells, spec.mapCellVoxels) : null,   // task 209b
                    landSig = landSigPlane.Length > 1 ? (byte*)landSigPlane.GetUnsafeReadOnlyPtr() : null,   // task 189
                    town = townPlane.Length > 1 ? (int*)townPlane.GetUnsafeReadOnlyPtr() : null,   // task 190
                    trees = treePlane.Length > 1 ? (byte*)treePlane.GetUnsafeReadOnlyPtr() : null,   // task 180
                    oreCell = oreCellPlane.Length > 1 ? (uint*)oreCellPlane.GetUnsafeReadOnlyPtr() : null,   // task 181
                    cells = spec.mapCells, cellVoxels = spec.mapCellVoxels,
                };
                int maxTop = spec.seaLevelY;
                var nodes = new TerrainGen.DetailField.NodeCache();   // task 86 (shells > 3: one node per column)
                for (int k = 0; k < E; k++)
                for (int i = 0; i < E; i++)
                {
                    int x = origin.x + (i << shift) + half, z = origin.z + (k << shift) + half, ci = k * E + i;
                    var c = TerrainGen.ShapeField.Sample(in spec, in map, in o, x + 0.5f, z + 0.5f, 1, true, 1 << shift);   // task 177: cover at the shell's voxel
                    // Spacing-1 MaxStep from the four fine neighbours, at the same
                    // float coordinates as ColumnJob's grid ((x + 1) + 0.5f).
                    int ch = c.height;
                    int a = TerrainGen.ShapeField.Sample(in spec, in map, in o, (x + 1) + 0.5f, z + 0.5f, 1, false).height;
                    int b = TerrainGen.ShapeField.Sample(in spec, in map, in o, (x - 1) + 0.5f, z + 0.5f, 1, false).height;
                    int d = TerrainGen.ShapeField.Sample(in spec, in map, in o, x + 0.5f, (z + 1) + 0.5f, 1, false).height;
                    int e = TerrainGen.ShapeField.Sample(in spec, in map, in o, x + 0.5f, (z - 1) + 0.5f, 1, false).height;
                    int m = math.max(math.max(math.abs(a - ch), math.abs(b - ch)), math.max(math.abs(d - ch), math.abs(e - ch)));
                    colSt[ci] = m / 1f;
                    var cd = TerrainGen.DetailField.PrepareColumn(in spec, in o, x, z, ref nodes);
                    if (cd.oreMul != 0) cd.oreMul = ore[TerrainGen.Ores.CellIndex(x, z, spec.mapCells, spec.mapCellVoxels)];
                    if (map.oreCell != null) cd.oreCell = map.oreCell[TerrainGen.Ores.CellIndex(x, z, spec.mapCells, spec.mapCellVoxels)];   // task 181
                    colCd[ci] = cd;
                    colS[ci] = c;
                    maxTop = math.max(maxTop, math.max(c.height, c.water));
                }
                if (spec.MatRules && shift > 0) Expose(ref map);
                treeCounts[0] = 0; treeCounts[1] = 0; treeCounts[2] = 0;
                if (gatherTrees)   // task 180: the trees round the sampled footprint; crowns raise the top
                    GatherTrees(in spec, in map, in o, origin.x + half, origin.z + half,
                                origin.x + half + ((E - 1) << shift), origin.z + half + ((E - 1) << shift), trees, prims, treeCounts, ref maxTop, gatherProps);
                if (spec.Towns)   // task 190: a coarse cell reaches 2^shift past its sample
                    maxTop = math.max(maxTop, TownTop(townPlane, origin.x, origin.z, origin.x + (E << shift) - 1, origin.z + (E << shift) - 1, 1 << shift, spec.Roads));
                top[0] = maxTop;
            }

            /// Task 182 (GroundRules SHELL EXPOSURE): each column's exposure depth,
            /// max(2^shift, h - the lowest of its 4 coarse neighbours) -- a coarse
            /// voxel with depth under it is bared on top or on a side (the neighbour's
            /// voxel at that height is above its ground). Neighbours outside the chunk
            /// are sampled at the same positions their own chunk samples (height only).
            private void Expose(ref TerrainGen.MapView map)
            {
                const int E = 128;
                int t = 1 << shift;
                for (int k = 0; k < E; k++)
                for (int i = 0; i < E; i++)
                {
                    int ci = k * E + i;
                    var c = colS[ci];
                    int x = origin.x + (i << shift) + half, z = origin.z + (k << shift) + half;
                    int lo = math.min(math.min(H(i - 1, k, x - t, z, ref map), H(i + 1, k, x + t, z, ref map)),
                                      math.min(H(i, k - 1, x, z - t, ref map), H(i, k + 1, x, z + t, ref map)));
                    c.mrExpose = (ushort)math.clamp(math.max(t, c.height - lo), 0, 65535);
                    colS[ci] = c;
                }
            }

            private int H(int i, int k, int x, int z, ref TerrainGen.MapView map)
                => i >= 0 && k >= 0 && i < 128 && k < 128 ? colS[k * 128 + i].height
                 : TerrainGen.ShapeField.Sample(in spec, in map, in o, x + 0.5f, z + 0.5f, 1, false).height;
        }

        [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.High, CompileSynchronously = true)]
        private struct ShellVoxelJob : IJob
        {
            [ReadOnly] public NativeArray<byte> toEngine;
            public TerrainGen.TerrainSpec spec; public TerrainGen.Offsets o;
            public int3 origin;
            public int shift, half;
            [ReadOnly] public NativeArray<TerrainGen.ColumnSample> colS;
            [ReadOnly] public NativeArray<float> colSt;
            [ReadOnly] public NativeArray<TerrainGen.DetailField.ColumnDetail> colCd;
            public NativeArray<byte> mats;
            public NativeArray<byte> brickMat;
            public NativeArray<bool> brickUniform;
            public bool skip;
            public NativeArray<int> stats;   // task 82b: SkipStats' four counts for this chunk
            [ReadOnly] public NativeArray<TerrainGen.Tree> trees;   // task 180
            [ReadOnly] public NativeArray<TerrainGen.TreePrim> prims;
            public int treeCount;
            [ReadOnly] public NativeArray<int> townPlane;   // task 190 (length 1 = none)

            public void Execute()
            {
                const int E = 128;
                const int FINE_BRICK_MASK = ~(TerrainGen.DetailField.BRICK - 1);
                // Coarse voxels per fine 8^3 brick, per axis: 8, 4, 2, then 1. The
                // cull record is valid for every sample inside one fine brick.
                int s = math.max(1, 8 >> shift);
                var bTop = new NativeArray<int>(256, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                var bMinH = new NativeArray<int>(256, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                var bMaxH = new NativeArray<int>(256, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                if (skip) BrickColumnBounds(in spec, colS, bTop, bMinH, bMaxH);
                stats[3] += EngineConfig.BRICKS_PER_CHUNK;
                int span = 7 << shift;   // fine voxels from a brick's first sample to its last, per axis
                for (int by = 0; by < 16; by++)
                for (int bz = 0; bz < 16; bz++)
                for (int bx = 0; bx < 16; bx++)
                {
                    int bi = (bz << 8) | (by << 4) | bx;
                    if (skip)
                    {
                        int bc = (bz << 4) | bx;
                        int3 f0 = origin + (new int3(bx, by, bz) << (3 + shift)) + half;   // the brick's first sample
                        byte g = 255;
                        if (f0.y > bTop[bc]) g = TerrainGen.GenMat.Air;
                        else if (f0.y + span <= bMinH[bc] || f0.y > bMaxH[bc])
                        {
                            bool noPocket = TerrainGen.DetailField.NoPocketInBox(in spec, in o, f0 & FINE_BRICK_MASK,
                                                                                 ((f0 + span) & FINE_BRICK_MASK) + TerrainGen.DetailField.BRICK);
                            g = ProveBrick(in spec, colS, colSt, colCd, origin, shift, half, bx, bz, f0.y, noPocket, false, 0f, 0f, 0f, 0f);
                        }
                        if (g != 255)
                        {
                            byte m = toEngine[g];
                            for (int vy = 0; vy < 8; vy++)
                            for (int vz = 0; vz < 8; vz++)
                            {
                                int row = (((by << 3) + vy) << 14) | (((bz << 3) + vz) << 7) | (bx << 3);
                                for (int vx = 0; vx < 8; vx++) mats[row + vx] = m;
                            }
                            brickUniform[bi] = true; brickMat[bi] = m;
                            stats[SkipKind(g)]++;
                            continue;
                        }
                    }
                    byte first = 0; bool uni = true, any = false;
                    for (int sy = 0; sy < 8; sy += s)
                    for (int sz = 0; sz < 8; sz += s)
                    for (int sx = 0; sx < 8; sx += s)
                    {
                        int fx = origin.x + (((bx << 3) + sx) << shift) + half;
                        int fy = origin.y + (((by << 3) + sy) << shift) + half;
                        int fz = origin.z + (((bz << 3) + sz) << shift) + half;
                        var cr = TerrainGen.DetailField.CullBrick(in spec, in o, fx & FINE_BRICK_MASK, fy & FINE_BRICK_MASK, fz & FINE_BRICK_MASK);
                        for (int vz = sz; vz < sz + s; vz++)
                        for (int vx = sx; vx < sx + s; vx++)
                        {
                            int lx = (bx << 3) + vx, lz = (bz << 3) + vz, ci = lz * E + lx;
                            var c = colS[ci]; var cd = colCd[ci]; float st = colSt[ci];
                            int x = origin.x + (lx << shift) + half, z = origin.z + (lz << shift) + half;
                            for (int vy = sy; vy < sy + s; vy++)
                            {
                                int ly = (by << 3) + vy;
                                byte g = TerrainGen.DetailField.Material(in spec, in o, in c, in cd, st,
                                    x, origin.y + (ly << shift) + half, z, in cr);
                                byte m = toEngine[g];
                                mats[(ly << 14) | (lz << 7) | lx] = m;
                                if (!any) { first = m; any = true; }
                                else if (m != first) uni = false;
                            }
                        }
                    }
                    brickUniform[bi] = uni;
                    brickMat[bi] = first;
                }
                bTop.Dispose(); bMinH.Dispose(); bMaxH.Dispose();

                // The top voxel (task 74 Q1 (a)). Shell 0 samples every fine
                // voxel, so its top voxel IS h already; skip it (== Generate).
                if (shift == 0)
                {
                    OverlayTrees(trees, prims, treeCount, origin, 0, half, toEngine, mats, brickMat, brickUniform);   // task 180
                    if (spec.Towns) OverlayBuildings(townPlane, origin, 0, half, toEngine, mats, brickMat, brickUniform, spec.Roads);   // task 190
                    return;
                }
                for (int lz = 0; lz < E; lz++)
                for (int lx = 0; lx < E; lx++)
                {
                    int ci = lz * E + lx;
                    var c = colS[ci];
                    int ly = (c.height - origin.y - half) >> shift;   // floor: the highest sample <= h
                    if (ly < 0 || ly >= E) continue;
                    int x = origin.x + (lx << shift) + half, z = origin.z + (lz << shift) + half;
                    int y = origin.y + (ly << shift) + half;
                    var cd = colCd[ci]; float st = colSt[ci];
                    var cs = TerrainGen.DetailField.CullBrick(in spec, in o, x & FINE_BRICK_MASK, y & FINE_BRICK_MASK, z & FINE_BRICK_MASK);
                    if (TerrainGen.DetailField.Material(in spec, in o, in c, in cd, st, x, y, z, in cs) < TerrainGen.GenMat.RiverLip)
                        continue;   // air or a fluid at the sample (an opening): not a solid top
                    var ch = TerrainGen.DetailField.CullBrick(in spec, in o, x & FINE_BRICK_MASK, c.height & FINE_BRICK_MASK, z & FINE_BRICK_MASK);
                    byte m = toEngine[TerrainGen.DetailField.Material(in spec, in o, in c, in cd, st, x, c.height, z, in ch)];
                    mats[(ly << 14) | (lz << 7) | lx] = m;
                    int bi = ((lz >> 3) << 8) | ((ly >> 3) << 4) | (lx >> 3);
                    if (brickUniform[bi] && brickMat[bi] != m) brickUniform[bi] = false;
                }
                OverlayTrees(trees, prims, treeCount, origin, shift, half, toEngine, mats, brickMat, brickUniform);   // task 180
                if (spec.Towns) OverlayBuildings(townPlane, origin, shift, half, toEngine, mats, brickMat, brickUniform, spec.Roads);   // task 190 (after the trees)
            }
        }
    }
}
