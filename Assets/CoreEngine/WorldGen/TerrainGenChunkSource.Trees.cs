// Assets/CoreEngine/WorldGen/TerrainGenChunkSource.Trees.cs
//
// Task 180 (placement, first test; `-trees`, default ON since task 195a, owner
// 2026-11-13 Q-X (a); `-trees 0` = no trees, byte for byte): GENERATED VOXEL
// TREES in the chunk pass. TerrainGen.Trees decides every tree from its 6.4 m
// tree cell (header there); this file plumbs it through the engine's generators
// so LOD 0, the shells and the point query give the same voxel:
//   ColumnJob / ShellColumnJob  gather the trees of the cells round the chunk's
//                               footprint into the column scratch (TreeScratch)
//                               and raise the column top by their crowns, so the
//                               air fast paths stay exact;
//   VoxelJob / ShellVoxelJob    OverlayTrees after the voxel pass: every AIR voxel
//                               a trunk, then a leaf primitive contains takes its
//                               material (coarse voxels test their sample point);
//                               touched bricks are re-checked for uniformity;
//   PointVoxel                  the same rule for one voxel (FarQuery).
// Shells above TerrainGen.Trees.MAX_SHELL gather nothing. The far band draws no
// trees (visible only past the last shell, where a texel is wider than a tree).
//
// THREADING: the plane is read-only and shared like the map arrays; each scratch
// belongs to the ColumnPass / ShellChunk that owns it (single-writer, CLAUDE.md).
using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using VoxelEngine.Memory;

namespace VoxelEngine.WorldGen
{
    public sealed partial class TerrainGenChunkSource
    {
        private NativeArray<byte> _treePlane;   // task 180: TreeTable.DensityPlane (zeros without a record)

        internal NativeArray<byte> PointTreePlane => _treePlane;

        /// -trees 0 (task 180; default flipped by task 195a): spec.treesOn stays 0, no
        /// trees, byte for byte. Absent or 1 = spec.treesOn = 1, generated voxel trees
        /// (the default). Last match wins. Only this chunk source sets it: a bare
        /// TerrainSpec stays 0 (the trees need the tree plane this source builds).
        public static bool TreesArg()
        {
            string[] a = Environment.GetCommandLineArgs();
            bool on = true;
            for (int i = 0; i + 1 < a.Length; i++)
                if (a[i] == "-trees" && int.TryParse(a[i + 1], out int p)) on = p != 0;
            return on;
        }

        /// -leaffill N (task 192): the trees' leaf fill target, percent of a crown's
        /// envelope (the owner's arms 30 / 45 / 60). Absent = 0 = Trees.DEFAULT_LEAF_FILL. Last match wins.
        public static byte LeafFillArg()
        {
            string[] a = Environment.GetCommandLineArgs();
            byte v = 0;
            for (int i = 0; i + 1 < a.Length; i++)
                if (a[i] == "-leaffill" && int.TryParse(a[i + 1], out int p)) v = (byte)math.clamp(p, 0, 90);
            return v;
        }

        /// -treestyle 0 (task 192, diagnostic): task 180's tree families byte for byte.
        /// Absent or 1 = 192's open crowns. Last match wins.
        public static bool TreeStyle180Arg()
        {
            string[] a = Environment.GetCommandLineArgs();
            bool old = false;
            for (int i = 0; i + 1 < a.Length; i++)
                if (a[i] == "-treestyle" && int.TryParse(a[i + 1], out int p)) old = p == 0;
            return old;
        }

        /// Tests and reports (task 192): the leaf fill target (0 = the default) and
        /// task 180's style (true) for the chunks generated from now on. Not thread-safe.
        public void SetTreeLook(byte leafFill, bool style180)
        {
            var t = Spec; t.treeLeafFill = leafFill; t.treeStyle180 = style180 ? (byte)1 : (byte)0; Spec = t;
            _columnTop.Clear(); _specStamp++;
        }

        /// Tests and reports (task 180's on / off): spec.treesOn for the chunks
        /// generated from now on. Not thread-safe: call between Generate calls.
        public void SetTrees(bool on)
        {
            var t = Spec; t.treesOn = on ? (byte)1 : (byte)0; Spec = t;
            _columnTop.Clear(); _specStamp++;
        }

        /// Task 188 (tests only): spec.treesOn raw -- 0 off, 1 on, 2 + b the
        /// adversarial cover of biome b (TerrainSpec.treesOn). Not thread-safe.
        public void SetTreesMode(byte mode)
        {
            var t = Spec; t.treesOn = mode; Spec = t;
            _columnTop.Clear(); _specStamp++;
        }

        /// Tests and reports (task 180b's on / off): spec.MatRules (matRulesOff = !on) for the chunks
        /// generated from now on (bakes the shore field the first time). Not
        /// thread-safe: call between Generate calls.
        public void SetMatRules(bool on)
        {
            var t = Spec; t.matRulesOff = on ? (byte)0 : (byte)1; Spec = t;
            if (on)
            {
                Map.EnsureShoreField();
                if (_shore.IsCreated) _shore.Dispose();
                _shore = new NativeArray<ushort>(Map.ShoreField, Allocator.Persistent);
            }
            _columnTop.Clear(); _specStamp++;
        }

        /// The gathered trees of one footprint (a chunk column or a shell chunk).
        internal sealed class TreeScratch : IDisposable
        {
            internal NativeArray<TerrainGen.Tree> trees;
            internal NativeArray<TerrainGen.TreePrim> prims;
            internal NativeArray<int> counts;   // [0] trees, [1] primitives, [2] task 253's props (the LAST counts[2] of the counts[0] entries)
            private readonly Allocator _a;

            internal TreeScratch(int maxTrees, Allocator a)
            {
                _a = a;
                Alloc(math.max(1, maxTrees));
                counts = new NativeArray<int>(3, a);
            }

            private void Alloc(int maxTrees)
            {
                trees = new NativeArray<TerrainGen.Tree>(maxTrees, _a, NativeArrayOptions.UninitializedMemory);
                prims = new NativeArray<TerrainGen.TreePrim>(maxTrees * TerrainGen.Trees.MAX_PRIMS, _a, NativeArrayOptions.UninitializedMemory);
            }

            /// Above this size (512 KiB; Shell 4/5 spikes), oversized buffers are trimmed
            /// back down once no longer needed so idle ShellChunks do not retain ~10 MiB each.
            internal const long TRIM_THRESHOLD_BYTES = 512 * 1024;

            /// Grow to hold `maxTrees` (contents lost), or shrink an oversized buffer when
            /// the new column needs at most half its current allocation. Task 210: `extra`
            /// more tree entries without primitives (library instances, -trees2 1); 0 = the old sizes.
            internal void Ensure(int maxTrees, int extra = 0)
            {
                int needTrees = math.max(1, maxTrees + extra);
                int needPrims = math.max(1, maxTrees) * TerrainGen.Trees.MAX_PRIMS;
                bool fits = trees.Length >= needTrees && prims.Length >= needPrims;
                if (fits)
                {
                    long curBytes = Bytes;
                    if (curBytes <= TRIM_THRESHOLD_BYTES) return;
                    long wantBytes = (long)needTrees * UnsafeUtility.SizeOf<TerrainGen.Tree>()
                                   + (long)needPrims * UnsafeUtility.SizeOf<TerrainGen.TreePrim>();
                    if (wantBytes * 2 > curBytes) return;
                    Trim(maxTrees, extra);
                    return;
                }
                int pt = math.max(maxTrees, prims.Length / TerrainGen.Trees.MAX_PRIMS);
                long cur = Bytes;
                if (cur > TRIM_THRESHOLD_BYTES)
                {
                    long exactPrims = (long)math.max(1, maxTrees) * TerrainGen.Trees.MAX_PRIMS * UnsafeUtility.SizeOf<TerrainGen.TreePrim>();
                    if (exactPrims * 2 <= (long)prims.Length * UnsafeUtility.SizeOf<TerrainGen.TreePrim>())
                        pt = maxTrees;
                }
                trees.Dispose(); prims.Dispose();
                trees = new NativeArray<TerrainGen.Tree>(math.max(1, pt + extra), _a, NativeArrayOptions.UninitializedMemory);
                prims = new NativeArray<TerrainGen.TreePrim>(math.max(1, pt) * TerrainGen.Trees.MAX_PRIMS, _a, NativeArrayOptions.UninitializedMemory);
            }

            /// Reallocates buffers directly to `(maxTrees, extra)` and clears counts.
            internal void Trim(int maxTrees, int extra = 0)
            {
                int nt = math.max(1, maxTrees + extra);
                int np = math.max(1, maxTrees) * TerrainGen.Trees.MAX_PRIMS;
                if (trees.IsCreated) trees.Dispose();
                if (prims.IsCreated) prims.Dispose();
                trees = new NativeArray<TerrainGen.Tree>(nt, _a, NativeArrayOptions.UninitializedMemory);
                prims = new NativeArray<TerrainGen.TreePrim>(np, _a, NativeArrayOptions.UninitializedMemory);
                if (counts.IsCreated) { counts[0] = 0; counts[1] = 0; counts[2] = 0; }
            }

            internal void CopyFrom(TreeScratch o)
            {
                int pt = o.prims.Length / TerrainGen.Trees.MAX_PRIMS;
                Ensure(pt, math.max(0, o.trees.Length - pt));
                int nt = o.counts[0], np = o.counts[1];
                NativeArray<TerrainGen.Tree>.Copy(o.trees, trees, nt);
                NativeArray<TerrainGen.TreePrim>.Copy(o.prims, prims, np);
                counts[0] = nt; counts[1] = np; counts[2] = o.counts[2];
            }

            internal long Bytes => (long)trees.Length * UnsafeUtility.SizeOf<TerrainGen.Tree>()
                                 + (long)prims.Length * UnsafeUtility.SizeOf<TerrainGen.TreePrim>();

            public void Dispose()
            {
                if (trees.IsCreated) trees.Dispose();
                if (prims.IsCreated) prims.Dispose();
                if (counts.IsCreated) counts.Dispose();
            }
        }

        /// Trees a LOD-0 chunk column can gather (16: 4 x 4 tree cells).
        internal static readonly int ChunkMaxTrees = TerrainGen.Trees.MaxTrees(0, 0, EngineConfig.CHUNK_EDGE_VOXELS - 1, EngineConfig.CHUNK_EDGE_VOXELS - 1);

        /// Trees a shell chunk's sampled footprint can gather (0 above Trees.MAX_SHELL or with trees off).
        internal int ShellMaxTrees(int shell, int3 origin, int half)
        {
            if (!Spec.Trees || shell > TerrainGen.Trees.MAX_SHELL) return 0;
            int w = (EngineConfig.CHUNK_EDGE_VOXELS - 1) << shell;
            return TerrainGen.Trees.MaxTrees(origin.x + half, origin.z + half, origin.x + half + w, origin.z + half + w);
        }

        /// Task 210: library trees a shell chunk's sampled footprint can gather (0 without -trees2 1).
        internal int ShellMaxLibTrees(int shell, int3 origin, int half)
        {
            if (!Spec.Trees2 || shell > TerrainGen.Trees.MAX_SHELL) return 0;
            int w = (EngineConfig.CHUNK_EDGE_VOXELS - 1) << shell;
            return TerrainGen.Trees2.MaxTrees(origin.x + half, origin.z + half, origin.x + half + w, origin.z + half + w, Spec.Trees2Dense);
        }

        /// Gather into a scratch from a Burst job (ColumnJob / ShellColumnJob).
        internal static unsafe void GatherTrees(in TerrainGen.TerrainSpec spec, in TerrainGen.MapView map, in TerrainGen.Offsets o,
                                                int x0, int z0, int x1, int z1,
                                                NativeArray<TerrainGen.Tree> trees, NativeArray<TerrainGen.TreePrim> prims,
                                                NativeArray<int> counts, ref int top, bool withProps)
        {
            int np;
            int nt = TerrainGen.Trees.Gather(in spec, in map, in o, x0, z0, x1, z1,
                (TerrainGen.Tree*)trees.GetUnsafePtr(), trees.Length,
                (TerrainGen.TreePrim*)prims.GetUnsafePtr(), prims.Length, out np, ref top);
            if (spec.Trees2)   // task 210: the library trees after 192's (which they may empty)
                nt += GatherLib(in spec, in map, in o, x0, z0, x1, z1, (TerrainGen.Tree*)trees.GetUnsafePtr(), trees.Length, nt,
                                (TerrainGen.TreePrim*)prims.GetUnsafePtr(), ref top);
            int npr = 0;
            if (withProps && spec.SolidProps)   // task 253: the solid props LAST (leaf pass, after every tree voxel)
            {
                npr = TerrainGen.Props.Gather(in spec, in map, in o, x0, z0, x1, z1, (TerrainGen.Tree*)trees.GetUnsafePtr() + nt, trees.Length - nt,
                                              (TerrainGen.TreePrim*)prims.GetUnsafePtr(), prims.Length, ref np, ref top);
                nt += npr;
            }
            counts[0] = nt; counts[1] = np; counts[2] = npr;
            top = math.max(top, GalleryTop(x0, z0, x1, z1));   // task 200 (int.MinValue without a gallery)
        }

        /// The tree overlay after a voxel pass (LOD 0: shift = half = 0). Coarse
        /// voxel i is fine voxel origin + (i << shift) + half; an AIR voxel takes
        /// the first trunk, then leaf primitive containing it. A uniform brick is
        /// expanded into mats when first touched (LOD 0 leaves its mats unwritten);
        /// touched bricks are re-checked for uniformity at the end.
        internal static void OverlayTrees(NativeArray<TerrainGen.Tree> trees, NativeArray<TerrainGen.TreePrim> prims, int nTrees,
                                          int3 origin, int shift, int half, NativeArray<byte> toEngine,
                                          NativeArray<byte> mats, NativeArray<byte> brickMat, NativeArray<bool> brickUniform)
        {
            OverlayGallery(origin, shift, half, toEngine, mats, brickMat, brickUniform);   // task 200 (returns at once without a gallery)
            if (nTrees <= 0) return;
            OverlayLib(trees, nTrees, origin, shift, half, toEngine, mats, brickMat, brickUniform);   // task 210 (returns at once without library trees)
            const int E = 128;
            byte air = toEngine[TerrainGen.GenMat.Air];
            int step = 1 << shift;
            var touched = new NativeArray<bool>(EngineConfig.BRICKS_PER_CHUNK, Allocator.Temp);
            for (int pass = 0; pass < 2; pass++)
            for (int t = 0; t < nTrees; t++)
            {
                var tr = trees[t];
                for (int pi = tr.prim0; pi < tr.prim0 + tr.primCount; pi++)
                {
                    var p = prims[pi];
                    if (p.leaf != pass) continue;
                    int3 i0 = math.max((p.lo - origin - half + (step - 1)) >> shift, 0);   // first sample >= lo
                    int3 i1 = math.min((p.hi - origin - half) >> shift, E - 1);           // last sample <= hi
                    if (math.any(i0 > i1)) continue;
                    byte m = toEngine[p.mat];
                    for (int by = i0.y >> 3; by <= i1.y >> 3; by++)
                    for (int bz = i0.z >> 3; bz <= i1.z >> 3; bz++)
                    for (int bx = i0.x >> 3; bx <= i1.x >> 3; bx++)
                    {
                        int bi = (bz << 8) | (by << 4) | bx;
                        if (brickUniform[bi] && !touched[bi])
                        {
                            if (brickMat[bi] != air) continue;   // uniform solid or fluid: no air to fill
                            for (int vy = 0; vy < 8; vy++)
                            for (int vz = 0; vz < 8; vz++)
                            {
                                int row = (((by << 3) + vy) << 14) | (((bz << 3) + vz) << 7) | (bx << 3);
                                for (int vx = 0; vx < 8; vx++) mats[row + vx] = air;
                            }
                        }
                        touched[bi] = true;
                        int3 b0 = new int3(bx, by, bz) << 3;
                        int3 v0 = math.max(b0, i0), v1 = math.min(b0 + 7, i1);
                        bool full = TerrainGen.Trees.ContainsBox(in p, origin + (v0 << shift) + half, origin + (v1 << shift) + half);
                        for (int y = v0.y; y <= v1.y; y++)
                        for (int z = v0.z; z <= v1.z; z++)
                        for (int x = v0.x; x <= v1.x; x++)
                        {
                            int idx = (y << 14) | (z << 7) | x;
                            if (mats[idx] != air) continue;
                            if (full || TerrainGen.Trees.Contains(in p, origin + (new int3(x, y, z) << shift) + half)) mats[idx] = m;
                        }
                    }
                }
            }
            for (int bi = 0; bi < EngineConfig.BRICKS_PER_CHUNK; bi++)
            {
                if (!touched[bi]) continue;
                int bx = bi & 15, by = (bi >> 4) & 15, bz = bi >> 8;
                byte first = mats[((by << 3) << 14) | ((bz << 3) << 7) | (bx << 3)];
                bool uni = true;
                for (int vy = 0; vy < 8 && uni; vy++)
                for (int vz = 0; vz < 8 && uni; vz++)
                {
                    int row = (((by << 3) + vy) << 14) | (((bz << 3) + vz) << 7) | (bx << 3);
                    for (int vx = 0; vx < 8; vx++) if (mats[row + vx] != first) { uni = false; break; }
                }
                brickUniform[bi] = uni;
                brickMat[bi] = first;
            }
            touched.Dispose();
        }

        /// PointVoxel's tree step: the trees touching the CHUNK COLUMN of (v.x, v.z) -- the footprint Generate
        /// gathers, so the point path reads the chunk's own tree list -- gathered once per chunk column into
        /// the PointColumn (task 218; was once per voxel column). The lists are Allocator.Persistent, freed by
        /// PointColumn.Dispose at the end of the job's batch: Allocator.Temp in FarQuery's IJobParallelFor is
        /// given back only when the whole job ends (task 218).
        internal static unsafe byte PointTree(in TerrainGen.TerrainSpec spec, in TerrainGen.MapView map, in TerrainGen.Offsets o,
                                              int3 v, ref PointColumn col)
        {
            byte gallery = GalleryAt(v);   // task 200 (0 without a gallery)
            if (gallery != 0) return gallery;
            const int E = EngineConfig.CHUNK_EDGE_VOXELS;   // 128, a power of two
            int tx = v.x & ~(E - 1), tz = v.z & ~(E - 1);
            if (!col.treesValid || col.treeTileX != tx || col.treeTileZ != tz)
            {
                int x1 = tx + E - 1, z1 = tz + E - 1;
                int cap = TerrainGen.Trees.MaxTrees(tx, tz, x1, z1);
                int libCap = spec.Trees2 ? TerrainGen.Trees2.MaxTrees(tx, tz, x1, z1, spec.Trees2Dense) : 0;   // task 210 / 213
                int propCap = spec.SolidProps ? TerrainGen.Props.MaxProps(tx, tz, x1, z1) : 0;   // task 253
                int primNeed = cap * TerrainGen.Trees.MAX_PRIMS + propCap * TerrainGen.Props.MAX_PRIMS;
                if (col.treeList == null || col.treePrimsCap < primNeed || col.treeListCap < cap + libCap + propCap)
                {
                    col.Dispose();
                    col.treeListCap = math.max(1, cap + libCap + propCap);
                    col.treePrimsCap = math.max(1, primNeed);
                    col.treeList = (TerrainGen.Tree*)UnsafeUtility.Malloc((long)UnsafeUtility.SizeOf<TerrainGen.Tree>() * col.treeListCap,
                                                                          UnsafeUtility.AlignOf<TerrainGen.Tree>(), Allocator.Persistent);
                    col.treePrims = (TerrainGen.TreePrim*)UnsafeUtility.Malloc((long)UnsafeUtility.SizeOf<TerrainGen.TreePrim>() * col.treePrimsCap,
                                                                               UnsafeUtility.AlignOf<TerrainGen.TreePrim>(), Allocator.Persistent);
                }
                int top = 0;
                int nt = TerrainGen.Trees.Gather(in spec, in map, in o, tx, tz, x1, z1,
                    col.treeList, cap, col.treePrims, col.treePrimsCap, out col.treePrimCount, ref top);
                col.treeCount = nt;
                if (spec.Trees2)
                    col.treeCount += GatherLib(in spec, in map, in o, tx, tz, x1, z1, col.treeList, cap + libCap, nt, col.treePrims, ref top);
                if (spec.SolidProps)   // task 253: the props after every tree, as GatherTrees appends them
                    col.treeCount += TerrainGen.Props.Gather(in spec, in map, in o, tx, tz, x1, z1, col.treeList + col.treeCount,
                                                             col.treeListCap - col.treeCount, col.treePrims, col.treePrimsCap, ref col.treePrimCount, ref top);
                col.treeTileX = tx; col.treeTileZ = tz;
                col.treesValid = true;
            }
            if (spec.Trees2 && col.treeCount > 0)   // task 210: library wood, then library leaves, before 192's
            {
                byte lm = TerrainGen.Trees2.At(in Trees2Shared.Lib.Data, col.treeList, col.treeCount, v);
                if (lm != 0) return lm;
            }
            if (col.treePrimCount == 0) return TerrainGen.GenMat.Air;
            return TerrainGen.Trees.MaterialAt(col.treePrims, col.treePrimCount, v);
        }
    }
}
