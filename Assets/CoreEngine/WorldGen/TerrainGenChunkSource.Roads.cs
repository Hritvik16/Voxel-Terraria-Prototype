// Assets/CoreEngine/WorldGen/TerrainGenChunkSource.Roads.cs
//
// Task 271b (`-roads 1`, DEFAULT OFF): the engine side of TerrainGen.Roads (header there).
// The paths ride the town plane (a road section; TerrainGenChunkSource.Towns.cs plumbs the
// plane to every MapView), so LOD 0, the shells, the point query and the far band read the
// same carve. This file holds the tests' / reports' tree gather only (RoadsArg / SetRoads
// sit beside -towns in TerrainGenChunkSource.Towns.cs).
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;

namespace VoxelEngine.WorldGen
{
    public sealed partial class TerrainGenChunkSource
    {
        /// Tests and reports (task 271b): every tree a chunk column over fine columns [x0, x1] x [z0, z1]
        /// gathers -- task 192's trees (those a library tree emptied are left out) then the library
        /// trees -- through GatherTrees in a Burst job over the chunk pass's map planes. No props.
        public TerrainGen.Tree[] AllTreesIn(int x0, int z0, int x1, int z1)
        {
            int cap = TerrainGen.Trees.MaxTrees(x0, z0, x1, z1) + (Spec.Trees2 ? TerrainGen.Trees2.MaxTrees(x0, z0, x1, z1, Spec.Trees2Dense) : 0);
            var t = new NativeArray<TerrainGen.Tree>(math.max(1, cap), Allocator.TempJob);
            var p = new NativeArray<TerrainGen.TreePrim>(math.max(1, TerrainGen.Trees.MaxTrees(x0, z0, x1, z1)) * TerrainGen.Trees.MAX_PRIMS, Allocator.TempJob);
            var n = new NativeArray<int>(4, Allocator.TempJob);
            try
            {
                new AllTreesJob
                {
                    h = _h, r = _r, w = _w, cls = _cls, flow = _flow, routeMask = _route, shoreField = _shore, pocketPlane = _pocket,
                    landSigPlane = _landSig, townPlane = _town, treePlane = _treePlane, oreCellPlane = _oreCell, spec = Spec, o = O,
                    box = new int4(x0, z0, x1, z1), trees = t, prims = p, counts = n,
                }.Run();
                var res = new System.Collections.Generic.List<TerrainGen.Tree>(n[0]);
                for (int i = 0; i < n[0]; i++)
                    if (i >= n[3] || t[i].primCount > 0) res.Add(t[i]);   // [3] = task 192's count; a library tree has primCount 0
                return res.ToArray();
            }
            finally { t.Dispose(); p.Dispose(); n.Dispose(); }
        }

        [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.High, CompileSynchronously = true)]
        private struct AllTreesJob : IJob
        {
            [ReadOnly] public NativeArray<float> h, r, w;
            [ReadOnly] public NativeArray<byte> cls, routeMask, landSigPlane, treePlane;
            [ReadOnly] public NativeArray<ushort> flow, shoreField;
            [ReadOnly] public NativeArray<int> pocketPlane, townPlane;
            [ReadOnly] public NativeArray<uint> oreCellPlane;
            public TerrainGen.TerrainSpec spec; public TerrainGen.Offsets o; public int4 box;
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
                int np, top = 0;
                int n192 = TerrainGen.Trees.Gather(in spec, in map, in o, box.x, box.y, box.z, box.w,
                    (TerrainGen.Tree*)trees.GetUnsafePtr(), trees.Length, (TerrainGen.TreePrim*)prims.GetUnsafePtr(), prims.Length, out np, ref top);
                int nl = GatherLib(in spec, in map, in o, box.x, box.y, box.z, box.w, (TerrainGen.Tree*)trees.GetUnsafePtr(), trees.Length, n192,
                                   (TerrainGen.TreePrim*)prims.GetUnsafePtr(), ref top);
                counts[0] = n192 + nl; counts[1] = np; counts[3] = n192;
            }
        }
    }
}
