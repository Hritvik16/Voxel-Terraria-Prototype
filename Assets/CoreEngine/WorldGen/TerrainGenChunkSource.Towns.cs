// Assets/CoreEngine/WorldGen/TerrainGenChunkSource.Towns.cs
//
// Task 190 (`-towns`, default ON since task 195a, owner 2026-11-13 Q-X (a);
// `-towns 0` = no towns and, unless `-sites 1`, no site records, byte for byte):
// TOWNS ON THE SITES in the chunk pass.
// TerrainGen.Towns holds the rules (header there); this file plumbs its plane
// through the engine's generators so LOD 0, the shells and the point query
// give the same voxel:
//   every MapView      MapView.town (the flatten runs inside ShapeField.Sample)
//   ColumnJob /        the highest building voxel over the footprint raises
//   ShellColumnJob     the column top, so the air fast paths stay exact
//   VoxelJob /         OverlayBuildings after the voxel pass (and after the
//   ShellVoxelJob      trees): every voxel a building part claims takes it
//                      (AIR parts carve); uniform bricks touched are expanded,
//                      touched bricks re-checked for uniformity
//   PointVoxel         Towns.VoxelAt first (FarQuery)
// The far band draws the flattened heights only (no buildings, like trees).
//
// THREADING: the plane is read-only and shared like the map arrays.
using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace VoxelEngine.WorldGen
{
    public sealed partial class TerrainGenChunkSource
    {
        private NativeArray<int> _town;   // task 190: WorldMap.TownPlane (length 1 = none)

        internal NativeArray<int> PointTown => _town;

        /// -towns 0 (task 190; default flipped by task 195a): spec.townsOn stays 0 (and
        /// spec.sitesOn stays 0 unless -sites 1), no towns, byte for byte. Absent or
        /// 1 = spec.townsOn = 1 AND spec.sitesOn = 1 -- the site discs flattened and
        /// the building kit placed on them (the default). Last match wins. Read by this
        /// chunk source and FarField's own map (the flattened heights); a bare
        /// TerrainSpec stays 0.
        public static bool TownsArg()
        {
            string[] a = Environment.GetCommandLineArgs();
            bool on = true;
            for (int i = 0; i + 1 < a.Length; i++)
                if (a[i] == "-towns" && int.TryParse(a[i + 1], out int p)) on = p != 0;
            return on;
        }

        /// Tests and reports (task 190's on / off): spec.Towns for the chunks
        /// generated from now on (plans the sites and builds the plane on this
        /// source's own map the first time; trees keep their plane). Not
        /// thread-safe: call between Generate calls.
        public void SetTowns(bool on)
        {
            var t = Spec;
            t.townsOn = on ? (byte)1 : (byte)0;
            if (on)
            {
                t.sitesOn = 1;
                Map.EnsureTowns(true);
                if (_town.IsCreated) _town.Dispose();
                _town = new NativeArray<int>(Map.TownPlane, Allocator.Persistent);
            }
            Spec = t;
            _columnTop.Clear(); _specStamp++;
        }

        /// -roads 0|1 (task 271b, DEFAULT OFF): spec.roadsOn = 1 -- the paths (TerrainGen.Roads) as a
        /// section of the town plane, carved into the ground and kept clear of tree trunks. Needs the
        /// towns (ignored under -towns 0). Last match wins.
        public static bool RoadsArg()
        {
            string[] a = Environment.GetCommandLineArgs();
            bool on = false;
            for (int i = 0; i + 1 < a.Length; i++)
                if (a[i] == "-roads" && int.TryParse(a[i + 1], out int p)) on = p != 0;
            return on;
        }

        /// -crossings 0 (task 275, a capture / cost arm): `-roads 1` without the river crossings (no
        /// crossing section: the plane is step 2's). Absent or 1 = on (they are part of -roads 1).
        /// Last match wins.
        /// Task 276: `-waymarks 0` = roads without the waymarks (capture / cost arm only).
        public static bool WaymarksArg()
        {
            string[] a = Environment.GetCommandLineArgs();
            bool on = true;
            for (int i = 0; i + 1 < a.Length; i++)
                if (a[i] == "-waymarks" && int.TryParse(a[i + 1], out int p)) on = p != 0;
            return on;
        }

        public static bool CrossingsArg()
        {
            string[] a = Environment.GetCommandLineArgs();
            bool on = true;
            for (int i = 0; i + 1 < a.Length; i++)
                if (a[i] == "-crossings" && int.TryParse(a[i + 1], out int p)) on = p != 0;
            return on;
        }

        /// Tests and reports (task 271b's on / off): spec.roadsOn for the chunks generated from now
        /// on. ON turns the towns on (SetTowns(true)) and appends the road section to this source's
        /// town plane the first time (WorldMap.EnsureRoads). Task 271c: the road plane also moves the
        /// buildings onto the streets, so OFF switches this source back to the PLAIN town plane
        /// (WorldMap.PlainPlane: the ring-rule buildings, no section; every byte as before) while the
        /// towns are on. Trees2 instances already built keep their placement. Not thread-safe: call
        /// between Generate calls.
        public void SetRoads(bool on)
        {
            if (on)
            {
                if (!Spec.Towns) SetTowns(true);
                Map.EnsureRoads();
                Map.EnsureCrossings(Spec, CrossingsArg(), WaymarksArg());   // task 275 / 276 (the pocket plane is already built: ponds + streams count)
                if (_town.IsCreated) _town.Dispose();
                _town = new NativeArray<int>(Map.TownPlane, Allocator.Persistent);
            }
            else if (Spec.Towns && Map.TownPlane != null)
            {
                if (_town.IsCreated) _town.Dispose();
                _town = new NativeArray<int>(Map.PlainPlane(), Allocator.Persistent);
            }
            var t = Spec;
            t.roadsOn = on ? (byte)1 : (byte)0;
            Spec = t;
            _columnTop.Clear(); _specStamp++;
        }

        /// TESTS ONLY (task 275): replace this source's town plane copy with `plane` (the WorldMap's
        /// plane is untouched), e.g. the road plane with its crossing section switched off. Call
        /// between Generate calls.
        public void OverrideTownPlane(int[] plane)
        {
            if (_town.IsCreated) _town.Dispose();
            _town = new NativeArray<int>(plane, Allocator.Persistent);
            _columnTop.Clear(); _specStamp++;
        }

        /// The town plane as a job array (length 1 = none), building it if the spec asks.
        public static NativeArray<int> TownArray(TerrainGen.WorldMap map)
        {
            if (map.Spec.Towns) map.EnsureTowns();
            return new NativeArray<int>(map.Spec.Towns && map.TownPlane != null ? map.TownPlane : new int[1], Allocator.Persistent);
        }

        /// The highest building voxel over a footprint, + `pad` (a shell's coarse
        /// cell reaches up to 2^shift above its sample), or int.MinValue.
        internal static unsafe int TownTop(NativeArray<int> town, int x0, int z0, int x1, int z1, int pad, bool roads = false)
        {
            if (town.Length <= 1) return int.MinValue;
            int* tp = (int*)town.GetUnsafeReadOnlyPtr();
            int t = TerrainGen.Towns.TopOver(tp, x0, z0, x1, z1);
            if (roads) t = math.max(t, TerrainGen.Crossings.TopOver(tp, x0, z0, x1, z1));   // task 275: decks, rails, stones
            return t == int.MinValue ? t : t + pad;
        }

        /// The building overlay after a voxel pass (LOD 0: shift = half = 0).
        /// Coarse voxel i samples fine voxel origin + (i << shift) + half and
        /// covers fine [origin + (i << shift), + 2^shift); Towns.CoarseRole decides
        /// its part. A voxel no part claims keeps the terrain.
        /// Task 275 (`roads`: spec.Roads): then the river crossings (TerrainGen.Crossings.Coarse, the
        /// same rule as the point query), written the same way.
        internal static unsafe void OverlayBuildings(NativeArray<int> town, int3 origin, int shift, int half, NativeArray<byte> toEngine,
                                                     NativeArray<byte> mats, NativeArray<byte> brickMat, NativeArray<bool> brickUniform, bool roads = false)
        {
            if (town.Length <= 1) return;
            int* t = (int*)town.GetUnsafeReadOnlyPtr();
            int ns = t[0];
            const int E = 128;
            int span = E << shift;
            int3 hi = origin + span - 1;
            NativeArray<bool> touched = default;
            if (roads && TerrainGen.Crossings.Count(t) > 0) OverlayCrossings(t, origin, shift, half, toEngine, mats, brickMat, brickUniform, ref touched);
            if (ns <= 0) { FinishTouched(touched, mats, brickMat, brickUniform); return; }
            for (int k = 0; k < ns; k++)
            {
                int* e = t + t[2] + k * TerrainGen.Towns.SITE_INTS;
                int R = e[2];
                if (e[6] == 0 || e[0] + R < origin.x || e[0] - R > hi.x || e[1] + R < origin.z || e[1] - R > hi.z) continue;
                for (int b = e[5]; b < e[5] + e[6]; b++)
                {
                    int* f = t + t[3] + b * TerrainGen.Towns.BLD_INTS;
                    int3 bmin = new int3(f[1], f[2] - f[4], f[3]), bmax = new int3(f[5], f[7], f[6]);   // half-open
                    int3 i0 = math.max((bmin - origin) >> shift, 0);
                    int3 i1 = math.min((bmax - 1 - origin) >> shift, E - 1);
                    if (math.any(i0 > i1)) continue;
                    if (!touched.IsCreated) touched = new NativeArray<bool>(EngineConfig.BRICKS_PER_CHUNK, Allocator.Temp);
                    var bd = TerrainGen.Towns.BuildingAt(f);
                    for (int y = i0.y; y <= i1.y; y++)
                    for (int z = i0.z; z <= i1.z; z++)
                    for (int x = i0.x; x <= i1.x; x++)
                    {
                        int3 p = origin + (new int3(x, y, z) << shift) + half;
                        byte r = TerrainGen.Towns.CoarseRole(in bd, p, shift, half);
                        if (r == TerrainGen.BuildingKit.NONE) continue;
                        byte m = toEngine[TerrainGen.BuildingKit.Material(r, bd.biome, bd.shape)];
                        int bi = ((z >> 3) << 8) | ((y >> 3) << 4) | (x >> 3);
                        if (brickUniform[bi] && !touched[bi])
                        {
                            byte u = brickMat[bi];   // LOD 0 leaves a uniform brick's mats unwritten
                            int bx = x >> 3, by = y >> 3, bz = z >> 3;
                            for (int vy = 0; vy < 8; vy++)
                            for (int vz = 0; vz < 8; vz++)
                            {
                                int row = (((by << 3) + vy) << 14) | (((bz << 3) + vz) << 7) | (bx << 3);
                                for (int vx = 0; vx < 8; vx++) mats[row + vx] = u;
                            }
                        }
                        touched[bi] = true;
                        mats[(y << 14) | (z << 7) | x] = m;
                    }
                }
            }
            FinishTouched(touched, mats, brickMat, brickUniform);
        }

        /// Task 275: the crossings' voxels in this chunk (coarse voxel i samples fine origin +
        /// (i << shift) + half, as OverlayBuildings). Runs BEFORE the buildings (they never meet:
        /// a crossing stands over water, a building inside a flattened disc).
        private static unsafe void OverlayCrossings(int* t, int3 origin, int shift, int half, NativeArray<byte> toEngine,
                                                    NativeArray<byte> mats, NativeArray<byte> brickMat, NativeArray<bool> brickUniform, ref NativeArray<bool> touched)
        {
            const int E = 128;
            int* R = t + TerrainGen.Towns.HDR;
            int n = R[TerrainGen.Crossings.R_COUNT];
            int* C = t + R[TerrainGen.Crossings.R_CROSS];
            for (int k = 0; k < n; k++)
            {
                int* c = C + k * TerrainGen.Crossings.CROSS_INTS;
                // a coarse voxel covers fine [origin + (i << shift), + 2^shift): its sub-grid reaches the box
                int3 bmin = new int3(c[0], c[4], c[1]), bmax = new int3(c[2], c[5], c[3]);
                int3 i0 = math.max((bmin - origin) >> shift, 0);
                int3 i1 = math.min((bmax - origin) >> shift, E - 1);
                if (math.any(i0 > i1)) continue;
                if (!touched.IsCreated) touched = new NativeArray<bool>(EngineConfig.BRICKS_PER_CHUNK, Allocator.Temp);
                for (int y = i0.y; y <= i1.y; y++)
                for (int z = i0.z; z <= i1.z; z++)
                for (int x = i0.x; x <= i1.x; x++)
                {
                    int3 p = origin + (new int3(x, y, z) << shift) + half;
                    if (!TerrainGen.Crossings.Coarse(t, p, shift, half, out byte g)) continue;
                    byte m = toEngine[g];
                    int bi = ((z >> 3) << 8) | ((y >> 3) << 4) | (x >> 3);
                    if (brickUniform[bi] && !touched[bi])
                    {
                        byte u = brickMat[bi];   // LOD 0 leaves a uniform brick's mats unwritten
                        int bx = x >> 3, by = y >> 3, bz = z >> 3;
                        for (int vy = 0; vy < 8; vy++)
                        for (int vz = 0; vz < 8; vz++)
                        {
                            int row = (((by << 3) + vy) << 14) | (((bz << 3) + vz) << 7) | (bx << 3);
                            for (int vx = 0; vx < 8; vx++) mats[row + vx] = u;
                        }
                    }
                    touched[bi] = true;
                    mats[(y << 14) | (z << 7) | x] = m;
                }
            }
        }

        /// Re-checks every touched brick for uniformity (OverlayBuildings / OverlayCrossings).
        private static void FinishTouched(NativeArray<bool> touched, NativeArray<byte> mats, NativeArray<byte> brickMat, NativeArray<bool> brickUniform)
        {
            if (!touched.IsCreated) return;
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
    }
}
