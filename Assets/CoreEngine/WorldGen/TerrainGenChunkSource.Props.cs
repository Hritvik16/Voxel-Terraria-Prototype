// Assets/CoreEngine/WorldGen/TerrainGenChunkSource.Props.cs
//
// Task 253 (WORLD_FILL_BUDGET.md sec. 5, experiment E4; `-solidprops 0|1|2|3`, DEFAULT 0): the engine side of
// TerrainGen.Props (header there). The props ride the tree gather (GatherTrees appends them after every tree;
// PointTree does the same), so this file only holds the flag, the scratch sizes and the launch's counters.
// Shells above TerrainGen.Props.MAX_SHELL gather none; the far band draws none.
using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace VoxelEngine.WorldGen
{
    public sealed partial class TerrainGenChunkSource
    {
        /// -solidprops 0|1|2|3 (task 253): spec.solidProps (1 / 4 / 16 props per 16 prop cells). DEFAULT 0; last match wins.
        public static byte SolidPropsArg()
        {
            string[] a = Environment.GetCommandLineArgs();
            byte v = 0;
            for (int i = 0; i + 1 < a.Length; i++)
                if (a[i] == "-solidprops" && int.TryParse(a[i + 1], out int p)) v = (byte)math.clamp(p, 0, 3);
            return v;
        }

        /// Tests and reports (task 253): the prop density for the chunks generated from now on (0 = off).
        /// Not thread-safe: call between Generate calls.
        public void SetSolidProps(byte level)
        {
            var t = Spec; t.solidProps = (byte)math.clamp((int)level, 0, 3); Spec = t;
            _columnTop.Clear(); _specStamp++;
        }

        /// Props a LOD-0 chunk column can gather (36: 6 x 6 prop cells).
        internal static readonly int ChunkMaxProps = TerrainGen.Props.MaxProps(0, 0, EngineConfig.CHUNK_EDGE_VOXELS - 1, EngineConfig.CHUNK_EDGE_VOXELS - 1);

        /// Props a shell chunk's sampled footprint can gather (0 above Props.MAX_SHELL or with props off).
        internal int ShellMaxProps(int shell, int3 origin, int half)
        {
            if (!Spec.SolidProps || shell > TerrainGen.Props.MAX_SHELL) return 0;
            int w = (EngineConfig.CHUNK_EDGE_VOXELS - 1) << shell;
            return TerrainGen.Props.MaxProps(origin.x + half, origin.z + half, origin.x + half + w, origin.z + half + w);
        }

        /// TreeScratch sizes primitives in units of Trees.MAX_PRIMS per tree entry: the units `props` props' primitives need.
        internal static int PropUnits(int props)
            => (props * TerrainGen.Props.MAX_PRIMS + TerrainGen.Trees.MAX_PRIMS - 1) / TerrainGen.Trees.MAX_PRIMS;

        /// Prop counters since construction, LOD-0 column passes only (a column two workers both build is counted
        /// twice): [0] column passes, [1] props anchored in the column (boulders), [2] (logs), [3] prop primitives.
        public readonly long[] PropStats = new long[4];

        private void AddPropStats(ColumnPass cp, int3 coord)
        {
            const int E = EngineConfig.CHUNK_EDGE_VOXELS;
            int nt = cp.trees.counts[0], npr = cp.trees.counts[2];
            int x0 = coord.x * E, z0 = coord.z * E;
            long b = 0, l = 0, pr = 0;
            for (int i = nt - npr; i < nt; i++)
            {
                var t = cp.trees.trees[i];
                if (t.root.x < x0 || t.root.x >= x0 + E || t.root.z < z0 || t.root.z >= z0 + E) continue;   // anchored here: counted once
                if ((t.shape & 1) == TerrainGen.Props.KIND_LOG) l++; else b++;
                pr += t.primCount;
            }
            long n = System.Threading.Interlocked.Increment(ref PropStats[0]);
            System.Threading.Interlocked.Add(ref PropStats[1], b);
            System.Threading.Interlocked.Add(ref PropStats[2], l);
            System.Threading.Interlocked.Add(ref PropStats[3], pr);
            if (n == 1 || (n & 255) == 0) UnityEngine.Debug.Log("[props] " + PropSummary());
        }

        /// Tests and reports (task 253): the props touching fine columns [x0, x1] x [z0, z1], gathered exactly as the
        /// chunk pass gathers them (a Burst job over the same map planes). `prims` holds every prop's primitives
        /// (Tree.prim0 indexes it). Empty with props off.
        public TerrainGen.Tree[] PropsAround(int x0, int z0, int x1, int z1, out TerrainGen.TreePrim[] prims)
        {
            int cap = TerrainGen.Props.MaxProps(x0, z0, x1, z1);
            var t = new NativeArray<TerrainGen.Tree>(math.max(1, cap), Allocator.TempJob);
            var p = new NativeArray<TerrainGen.TreePrim>(math.max(1, cap * TerrainGen.Props.MAX_PRIMS), Allocator.TempJob);
            var n = new NativeArray<int>(2, Allocator.TempJob);
            try
            {
                new PropsGatherJob
                {
                    h = _h, r = _r, w = _w, cls = _cls, flow = _flow, routeMask = _route, shoreField = _shore, pocketPlane = _pocket,
                    landSigPlane = _landSig, townPlane = _town, treePlane = _treePlane, oreCellPlane = _oreCell, spec = Spec, o = O,
                    x0 = x0, z0 = z0, x1 = x1, z1 = z1, trees = t, prims = p, counts = n,
                }.Run();
                prims = new TerrainGen.TreePrim[n[1]];
                NativeArray<TerrainGen.TreePrim>.Copy(p, prims, n[1]);
                var res = new TerrainGen.Tree[n[0]];
                NativeArray<TerrainGen.Tree>.Copy(t, res, n[0]);
                return res;
            }
            finally { t.Dispose(); p.Dispose(); n.Dispose(); }
        }

        [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.High, CompileSynchronously = true)]
        private struct PropsGatherJob : IJob
        {
            [ReadOnly] public NativeArray<float> h, r, w;
            [ReadOnly] public NativeArray<byte> cls, routeMask, landSigPlane, treePlane;
            [ReadOnly] public NativeArray<ushort> flow, shoreField;
            [ReadOnly] public NativeArray<int> pocketPlane, townPlane;
            [ReadOnly] public NativeArray<uint> oreCellPlane;
            public TerrainGen.TerrainSpec spec; public TerrainGen.Offsets o;
            public int x0, z0, x1, z1;
            public NativeArray<TerrainGen.Tree> trees;
            public NativeArray<TerrainGen.TreePrim> prims;
            public NativeArray<int> counts;

            public unsafe void Execute()
            {
                var map = new TerrainGen.MapView   // = ColumnJob's
                {
                    height = (float*)h.GetUnsafeReadOnlyPtr(), rough = (float*)r.GetUnsafeReadOnlyPtr(),
                    water = (float*)w.GetUnsafeReadOnlyPtr(), waterClass = (byte*)cls.GetUnsafeReadOnlyPtr(),
                    flowDir = flow.Length > 1 ? (ushort*)flow.GetUnsafeReadOnlyPtr() : null,
                    route = routeMask.Length > 1 ? (byte*)routeMask.GetUnsafeReadOnlyPtr() : null,
                    shore = shoreField.Length > 1 ? (ushort*)shoreField.GetUnsafeReadOnlyPtr() : null,
                    pocket = pocketPlane.Length > 1 ? (int*)pocketPlane.GetUnsafeReadOnlyPtr() : null,
                    stream = pocketPlane.Length > 1 ? TerrainGen.PocketStreams.Section((int*)pocketPlane.GetUnsafeReadOnlyPtr(), pocketPlane.Length, spec.mapCells, spec.mapCellVoxels) : null,
                    landSig = landSigPlane.Length > 1 ? (byte*)landSigPlane.GetUnsafeReadOnlyPtr() : null,
                    town = townPlane.Length > 1 ? (int*)townPlane.GetUnsafeReadOnlyPtr() : null,
                    trees = treePlane.Length > 1 ? (byte*)treePlane.GetUnsafeReadOnlyPtr() : null,
                    oreCell = oreCellPlane.Length > 1 ? (uint*)oreCellPlane.GetUnsafeReadOnlyPtr() : null,
                    cells = spec.mapCells, cellVoxels = spec.mapCellVoxels,
                };
                int np = 0, top = 0;
                counts[0] = TerrainGen.Props.Gather(in spec, in map, in o, x0, z0, x1, z1, (TerrainGen.Tree*)trees.GetUnsafePtr(), trees.Length,
                                                    (TerrainGen.TreePrim*)prims.GetUnsafePtr(), prims.Length, ref np, ref top);
                counts[1] = np;
            }
        }

        /// One line: the prop counters so far.
        public string PropSummary()
            => $"-solidprops {Spec.solidProps}: {PropStats[0]:N0} column passes, {PropStats[1]:N0} boulders, {PropStats[2]:N0} logs, {PropStats[3]:N0} primitives";
    }
}
