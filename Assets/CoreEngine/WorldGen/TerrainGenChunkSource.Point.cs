// Assets/CoreEngine/WorldGen/TerrainGenChunkSource.Point.cs
//
// Amendment 8.15 row Q1 (task 104): ONE VOXEL of a 0.1 m chunk, without the
// chunk. The same calls Generate makes for that voxel, in the same Burst float
// mode (Strict, High), so the byte is the chunk's byte (FarQueryTests):
//   ColumnJob  S = ShapeField.Sample at (x + 0.5, z + 0.5), texel 1; the step
//              at the top = max |S.height(neighbour) - S.height| over the four
//              +-1 columns (ColumnJob reads those from its grid; they are the
//              neighbours' own samples, the same floats); D's column detail
//              (PrepareColumn) with the ore multiplier from the ore plane.
//   VoxelJob   CullBrick of the voxel's brick, then DetailField.Material,
//              mapped through FarField.GenToEngine.
// Generate's fast paths (air above a column's top, task 82b's brick skip) are
// exact by construction, so the per-voxel answer is the chunk's on them too.
//
// THREADING: a pure function of its arguments; the map arrays are this
// source's, shared read-only exactly as the stream workers share them.
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace VoxelEngine.WorldGen
{
    public sealed partial class TerrainGenChunkSource
    {
        /// One column's generator inputs, kept between consecutive points of the
        /// same (x, z) (a vertical probe pays the column pass once).
        public struct PointColumn
        {
            internal bool valid;
            internal int x, z;
            internal TerrainGen.ColumnSample c;
            internal float st;
            internal TerrainGen.DetailField.ColumnDetail cd;
            // task 180: the trees touching this column (gathered on the first air voxel); task 218: the trees of
            // the CHUNK COLUMN (treeTileX, treeTileZ), kept across the voxel columns inside it
            internal bool treesValid;
            internal int treeTileX, treeTileZ;
            internal int treePrimCount;
            internal int treeCount;   // task 210: 192's trees + the library trees in treeList
            // Task 218: UnsafeUtility.Malloc(Allocator.Persistent) -- a job may not create a Persistent NativeArray,
            // and its Allocator.Temp is given back only when the whole job ends. Call Dispose.
            internal unsafe TerrainGen.Tree* treeList;
            internal unsafe TerrainGen.TreePrim* treePrims;
            internal int treeListCap, treePrimsCap;

            /// Task 218: frees the tree lists (the job calls this at the end of its batch).
            internal unsafe void Dispose()
            {
                if (treeList != null) UnsafeUtility.Free(treeList, Allocator.Persistent);
                if (treePrims != null) UnsafeUtility.Free(treePrims, Allocator.Persistent);
                treeList = null; treePrims = null; treeListCap = treePrimsCap = 0;
                treesValid = false;
            }
        }

        // The read-only arrays a point job holds (valid while this source lives).
        internal NativeArray<float> PointHeight => _h;
        internal NativeArray<float> PointRough => _r;
        internal NativeArray<float> PointWater => _w;
        internal NativeArray<byte> PointWaterClass => _cls;
        internal NativeArray<ushort> PointFlow => _flow;
        internal NativeArray<byte> PointRoute => _route;   // task 178b
        internal NativeArray<ushort> PointShore => _shore;   // task 180b
        internal NativeArray<byte> PointLandSig => _landSig;   // task 189
        internal NativeArray<byte> PointOre => _ore;
        internal NativeArray<uint> PointOreCell => _oreCell;   // task 181
        internal NativeArray<int> PointPocket => _pocket;   // task 183
        internal NativeArray<byte> PointToEngine => _toEngine;

        /// The engine material Generate gives voxel `v` (world voxel coordinates).
        /// Call from a Burst job compiled FloatMode.Strict / FloatPrecision.High.
        internal static unsafe byte PointVoxel(in TerrainGen.TerrainSpec spec, in TerrainGen.Offsets o, in TerrainGen.MapView map,
                                        NativeArray<byte> ore, NativeArray<byte> toEngine, int3 v,
                                        ref PointColumn col, ref TerrainGen.DetailField.NodeCache nodes)
        {
            if (!col.valid || col.x != v.x || col.z != v.z)
            {
                int x = v.x, z = v.z;
                var c = TerrainGen.ShapeField.Sample(in spec, in map, in o, x + 0.5f, z + 0.5f, 1);
                int ch = c.height;
                int he = TerrainGen.ShapeField.Sample(in spec, in map, in o, (x + 1) + 0.5f, z + 0.5f, 1, false).height;
                int hw = TerrainGen.ShapeField.Sample(in spec, in map, in o, (x - 1) + 0.5f, z + 0.5f, 1, false).height;
                int hn = TerrainGen.ShapeField.Sample(in spec, in map, in o, x + 0.5f, (z + 1) + 0.5f, 1, false).height;
                int hs = TerrainGen.ShapeField.Sample(in spec, in map, in o, x + 0.5f, (z - 1) + 0.5f, 1, false).height;
                int m = math.max(math.max(math.abs(he - ch), math.abs(hw - ch)),
                                 math.max(math.abs(hn - ch), math.abs(hs - ch)));
                var cd = TerrainGen.DetailField.PrepareColumn(in spec, in o, x, z, ref nodes);
                if (cd.oreMul != 0) cd.oreMul = ore[TerrainGen.Ores.CellIndex(x, z, spec.mapCells, spec.mapCellVoxels)];
                if (map.oreCell != null) cd.oreCell = map.oreCell[TerrainGen.Ores.CellIndex(x, z, spec.mapCells, spec.mapCellVoxels)];   // task 181
                col.c = c; col.st = m / 1f; col.cd = cd;
                col.x = x; col.z = z; col.valid = true;
                // task 218: the tree list belongs to the chunk column (PointTree checks it), not this voxel column
            }
            // Task 190: a building part wins (OverlayBuildings runs last in the chunk pass).
            if (spec.Towns && map.town != null && TerrainGen.Towns.VoxelAt(map.town, v, out byte bg)) return toEngine[bg];
            // Task 275: a river crossing's stone / plank (OverlayCrossings' rule at LOD 0).
            if (spec.Roads && map.town != null && TerrainGen.Crossings.Count(map.town) > 0 && TerrainGen.Crossings.Claim(map.town, v, 1, out byte xg)) return toEngine[xg];
            // The brick's origin: (v >> 3) << 3 by mask, negatives included.
            var cr = TerrainGen.DetailField.CullBrick(in spec, in o, v.x & ~7, v.y & ~7, v.z & ~7);
            byte g = TerrainGen.DetailField.Material(in spec, in o, in col.c, in col.cd, col.st, v.x, v.y, v.z, in cr);
            if (g == TerrainGen.GenMat.Air && (spec.Trees || spec.SolidProps) && map.trees != null)   // task 180: OverlayTrees' rule (253: + the props)
                g = PointTree(in spec, in map, in o, v, ref col);
            return toEngine[g];
        }
    }
}
