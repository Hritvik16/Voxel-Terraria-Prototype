// Assets/CoreEngine/Tests/RoadChunkTests.cs
//
// Task 271b (`-roads 1`): the paths in the engine's generators. Seed 42, the path piece
// with the most trees around it (a route through forest):
//   - LOD 0: ON twice = same bytes; every path column's ground voxel (ShapeField's
//     height) is the column's path soil (GroundRules.Soil through FarField.GenToEngine);
//     OFF shows something else in some of them (the control);
//   - FarQuery's point path = the chunk bytes on the path voxels; shell 0 = Generate;
//   - shells 1-3: a path column's surface cell (or the one under it) shows the soil in
//     >= 95 % of path columns, and more often than with the roads OFF;
//   - every tree (task 192's and the library's) whose trunk stands in a road grid cell has
//     it more than 2.5 m from every centre line; trees ON vs OFF in those cells = the
//     trees the paths dropped on the island -> Logs/TerrainGen/roads271b/chunks.txt.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using TerrainGen;
using Unity.Collections;
using Unity.Mathematics;
using VoxelEngine;
using VoxelEngine.Memory;
using VoxelEngine.Rendering;
using VoxelEngine.Streaming;
using VoxelEngine.WorldGen;

public unsafe class RoadChunkTests
{
    private static byte[] Gen(TerrainGenChunkSource src, int3 coord)
    {
        var pool = new BrickDataPool(EngineConfig.BRICKS_PER_CHUNK + 8);
        try
        {
            var chunk = new Chunk();
            src.Generate(coord, chunk, new ChunkHandleAllocator(2), pool, null);
            var v = new byte[128 * 128 * 128];
            if (chunk.isUniform) { for (int i = 0; i < v.Length; i++) v[i] = chunk.uniformMaterial; return v; }
            var raw = pool.RawData;
            for (int y = 0; y < 128; y++)
            for (int z = 0; z < 128; z++)
            for (int x = 0; x < 128; x++)
            {
                uint d = chunk.bricks[((z >> 3) << 8) | ((y >> 3) << 4) | (x >> 3)].data;
                v[TerrainGenChunkSource.Index(x, y, z)] = (d & 0x80000000u) == 0 ? (byte)d
                    : raw[(int)(d & 0x7FFFFFFFu) * 512 + (((z & 7) << 6) | ((y & 7) << 3) | (x & 7))];
            }
            return v;
        }
        finally { pool.Dispose(); }
    }

    private sealed class Empty : IDisposable
    {
        private readonly BrickDataPool _pool = new BrickDataPool(16);
        public readonly ChunkStore store;
        public Empty() { store = new ChunkStore(_pool, new ChunkHandleAllocator(1)); }
        public void Dispose() => _pool.Dispose();
    }

    private static bool IsSoil(in ColumnSample c, byte m)
        => m == FarField.GenToEngine(GroundRules.Soil(c.surfBiome)) || m == FarField.GenToEngine(GroundRules.Soil(DetailField.RockA(in c)))
           || m == FarField.GenToEngine(GroundRules.Soil(DetailField.RockB(in c)));

    private static int TreesWithRootIn(TerrainGen.Tree[] t, int x0, int z0, int x1, int z1)
        => t.Count(q => q.root.x >= x0 && q.root.x <= x1 && q.root.z >= z0 && q.root.z <= z1);

    [Test, Category("Slow")]
    public void Paths_TrunksClear_TreesDropped()
    {
        var log = new StringBuilder("Task 271b trees along the paths (seed 42)\n");
        var src = new TerrainGenChunkSource(42u);
        try
        {
            src.SetRoads(true);
            var plane = src.Map.TownPlane;
            Assert.IsTrue(Roads.Has(plane), "no road section");
            int startOff = plane[Towns.HDR + 2], gn = plane[Towns.HDR + 4];
            log.AppendLine($"{src.Map.RoadStats.Line()}; plan {src.Map.RoadMs} ms");
            fixed (int* tp = plane)
            {
                // ---- trunks: every road grid cell, ON vs OFF ----
                int cells = 0, on = 0, off = 0, near = 0;
                const int G = 1 << Roads.GRID_SHIFT;
                var cellList = new List<int2>();
                for (int c = 0; c < gn * gn; c++) if (plane[startOff + c + 1] > plane[startOff + c]) cellList.Add(new int2(c % gn, c / gn));
                foreach (var g in cellList)
                {
                    int x0 = g.x * G, z0 = g.y * G, x1 = x0 + G - 1, z1 = z0 + G - 1;
                    var tOn = src.AllTreesIn(x0, z0, x1, z1);
                    foreach (var t in tOn)
                    {
                        if (t.root.x < x0 || t.root.x > x1 || t.root.z < z0 || t.root.z > z1) continue;
                        on++;
                        if (Roads.Near(tp, t.root.x, t.root.z, Roads.TREE_CLEAR)) Assert.Fail($"tree trunk at {t.root} within 2.5 m of a path");
                    }
                    src.SetRoads(false);
                    var tOff = src.AllTreesIn(x0, z0, x1, z1);
                    src.SetRoads(true);
                    foreach (var t in tOff)
                    {
                        if (t.root.x < x0 || t.root.x > x1 || t.root.z < z0 || t.root.z > z1) continue;
                        off++;
                        if (Roads.Near(tp, t.root.x, t.root.z, Roads.TREE_CLEAR)) near++;
                    }
                    cells++;
                }
                Assert.Greater(near, 0, "no tree stood on a path with the roads OFF: the forest case is missing");
                log.AppendLine($"trees in the {cells} road grid cells (51.2 m): OFF {off}, ON {on} ({off - on} fewer); OFF trunks within 2.5 m of a centre line {near}, ON 0");

            }
        }
        finally { src.Dispose(); }
        Directory.CreateDirectory(Path.Combine("Logs", "TerrainGen", "roads271b"));
        File.WriteAllText(Path.Combine("Logs", "TerrainGen", "roads271b", "trees.txt"), log.ToString());
        UnityEngine.Debug.Log(log.ToString());
    }

    [Test, Category("Slow")]
    public void Paths_ChunksPointShellsAgree()
    {
        var log = new StringBuilder("Task 271b paths in the engine (seed 42)\n");
        var src = new TerrainGenChunkSource(42u);
        try
        {
            src.SetRoads(true);
            var map = src.Map;
            var plane = map.TownPlane;
            Assert.IsTrue(Roads.Has(plane), "no road section");
            var spec = src.Spec; var o = src.O; var view = map.View;
            Assert.IsTrue(spec.Roads);
            int np = plane[Towns.HDR], segOff = plane[Towns.HDR + 1];
            log.AppendLine($"{map.RoadStats.Line()}; plan {map.RoadMs} ms");
            fixed (int* tp = plane)
            {
                // ---- the forest pick: the piece midpoint on the path with the most OFF trees within 15 m ----
                int3 best = default; int bestTrees = -1;
                for (int i = 0; i < np; i += math.max(1, np / 60))
                {
                    int* s = tp + segOff + i * Roads.SEG_INTS;
                    if (s[4] != RoadPlan.SEG_SPUR) continue;   // route corridors carry no trees (TreeTable.CellValue)
                    int x = (s[0] + s[2]) >> 1, z = (s[1] + s[3]) >> 1;
                    var c = ShapeField.Sample(in spec, in view, in o, x + 0.5f, z + 0.5f, 1);
                    if (!GroundRules.IsPath(c.mrSlot)) continue;
                    src.SetRoads(false);
                    int n = TreesWithRootIn(src.AllTreesIn(x - 150, z - 150, x + 150, z + 150), x - 150, z - 150, x + 150, z + 150);
                    src.SetRoads(true);
                    if (n > bestTrees) { bestTrees = n; best = new int3(x, c.height, z); }
                }
                Assert.Greater(bestTrees, 0, "no path piece through trees");
                log.AppendLine($"forest pick {best}: {bestTrees} OFF trees within 15 m");

                // ---- LOD 0 ----
                int3 cc = best >> 7, org = cc << 7;
                var a = Gen(src, cc);
                Assert.IsTrue(a.SequenceEqual(Gen(src, cc)), "two ON runs differ");
                src.SetRoads(false);
                var offV = Gen(src, cc);
                src.SetRoads(true);
                int pathVox = 0, offDiff = 0;
                var pts = new List<int3>(); var want = new List<byte>();
                for (int lz = 0; lz < 128; lz++)
                for (int lx = 0; lx < 128; lx++)
                {
                    int x = org.x + lx, z = org.z + lz;
                    var c = ShapeField.Sample(in spec, in view, in o, x + 0.5f, z + 0.5f, 1);
                    if (!GroundRules.IsPath(c.mrSlot) || GroundRules.IsStreet(c.mrSlot)) continue;   // (gravel: Streets_ test)
                    int ly = c.height - org.y;
                    if (ly < 1 || ly > 126) continue;
                    byte got = a[TerrainGenChunkSource.Index(lx, ly, lz)];
                    if (!IsSoil(in c, got)) Assert.Fail($"LOD 0 path voxel ({x}, {c.height}, {z}): {got}, not the soil of biome {c.surfBiome}");
                    pathVox++;
                    if (offV[TerrainGenChunkSource.Index(lx, ly, lz)] != got) offDiff++;
                    for (int dy = -1; dy <= 1; dy++) { pts.Add(new int3(x, c.height + dy, z)); want.Add(a[TerrainGenChunkSource.Index(lx, ly + dy, lz)]); }
                }
                Assert.Greater(pathVox, 300, "path columns in the chunk");
                Assert.Greater(offDiff, 0, "the path looks the same as OFF (the control)");
                log.AppendLine($"  LOD 0 chunk {cc}: {pathVox} path ground voxels = the soil; {offDiff} differ from OFF");

                // ---- the point path ----
                using (var empty = new Empty())
                using (var fq = new FarQuery(empty.store, empty.store, src, EditOpLog.InMemory(42u), null, 42u))
                {
                    var p = new NativeArray<int3>(pts.ToArray(), Allocator.TempJob);
                    var res = new NativeArray<byte>(pts.Count, Allocator.TempJob);
                    try
                    {
                        fq.GetVoxels(p, res);
                        for (int i = 0; i < pts.Count; i++)
                            if (want[i] != res[i]) Assert.AreEqual(want[i], res[i], $"point {pts[i]}: FarQuery {res[i]} != chunk {want[i]}");
                    }
                    finally { p.Dispose(); res.Dispose(); }
                }
                log.AppendLine($"  point path: {pts.Count} path voxels (ground, above, below) equal");

                // ---- shells ----
                using var sc = new TerrainGenChunkSource.ShellChunk();
                src.GenerateShellChunk(0, cc, sc);
                for (int i = 0; i < a.Length; i++)
                {
                    byte g = sc.Get(i & 127, i >> 14, (i >> 7) & 127);
                    if (g != a[i]) Assert.Fail($"shell 0 voxel {i}: {g} != Generate {a[i]}");
                }
                src.ShellFill = false;
                for (int k = 1; k <= 3; k++)
                {
                    int3 scc = best >> (7 + k), origin = scc << (7 + k);
                    int half = (1 << (k - 1)) - 1;
                    int[] pass = new int[2], total = new int[2];
                    var cols = new ColumnSample[128 * 128]; var isPath = new bool[128 * 128];   // the ON spec's columns, sampled once
                    for (int arm = 0; arm < 2; arm++)   // 0 ON, 1 OFF (the control)
                    {
                        src.SetRoads(arm == 0);
                        src.GenerateShellChunk(k, scc, sc);
                        for (int iz = 0; iz < 128; iz++)
                        for (int ix = 0; ix < 128; ix++)
                        {
                            int sx = origin.x + (ix << k) + half, sz = origin.z + (iz << k) + half;
                            if (math.abs(sx - best.x) > 400 || math.abs(sz - best.z) > 400) continue;   // the pick's neighbourhood
                            int ci = iz * 128 + ix;
                            if (arm == 0)
                            {
                                cols[ci] = ShapeField.Sample(in spec, in view, in o, sx + 0.5f, sz + 0.5f, 1, true, 1 << k);   // ON spec: the path columns
                                isPath[ci] = GroundRules.IsPath(cols[ci].mrSlot) && !GroundRules.IsStreet(cols[ci].mrSlot);
                            }
                            if (!isPath[ci]) continue;
                            var c = cols[ci];
                            int j0 = (c.height - origin.y) >> k;
                            if (j0 < 1 || j0 > 127) continue;
                            total[arm]++;
                            if (IsSoil(in c, sc.Get(ix, j0, iz)) || IsSoil(in c, sc.Get(ix, j0 - 1, iz))) pass[arm]++;
                        }
                    }
                    src.SetRoads(true);
                    Assert.Greater(total[0], 20, $"shell {k}: path columns");
                    Assert.GreaterOrEqual(pass[0] * 100, total[0] * 95, $"shell {k}: {pass[0]} / {total[0]} path columns show the soil");
                    Assert.Greater(pass[0], pass[1], $"shell {k}: OFF shows the soil as often as ON (the control)");
                    log.AppendLine($"  shell {k}: {pass[0]} / {total[0]} path columns show the soil at the surface cell (OFF {pass[1]})");
                }
                src.ShellFill = true;
            }
        }
        finally { src.Dispose(); }
        Directory.CreateDirectory(Path.Combine("Logs", "TerrainGen", "roads271b"));
        File.WriteAllText(Path.Combine("Logs", "TerrainGen", "roads271b", "chunks.txt"), log.ToString());
        UnityEngine.Debug.Log(log.ToString());
    }

    /// Task 271c: the first town's square + its hall in the engine (seed 42, `-roads 1`).
    /// LOD 0: every street / square column's ground voxel (no building part there, no sheer
    /// step) is GRAVEL; ON twice = same bytes; OFF has no gravel there (the control). The
    /// hall's solid parts in its chunk are the kit's (Towns.VoxelAt) and absent with the roads
    /// OFF (it moved). FarQuery = chunk; shell 0 = Generate; shells 1-3 show gravel in the
    /// square's inner columns. -> Logs/TerrainGen/roads271c/chunks.txt
    [Test, Category("Slow")]
    public void Streets_SquareHall_ChunksPointShellsAgree()
    {
        var log = new StringBuilder("Task 271c the square, streets and hall in the engine (seed 42)\n");
        var src = new TerrainGenChunkSource(42u);
        try
        {
            src.SetRoads(true);
            var map = src.Map;
            var plane = map.TownPlane;
            Assert.IsTrue(Roads.Has(plane), "no road section");
            var spec = src.Spec; var o = src.O; var view = map.View;
            byte gravel = FarField.GenToEngine(GenMat.Gravel);
            var L = map.RoadNet.sites.First(q => q.site.kind == Site.TOWN && q.buildings.Any(b => b.shape == BuildingKit.HALL));
            var hall = L.buildings.First(b => b.shape == BuildingKit.HALL);
            var hp = BuildingKit.Footprint(in hall);
            log.AppendLine($"{map.RoadStats.Line()}; plan {map.RoadMs} ms\ntown #{L.site.id} centre {L.site.centre} r {L.site.radius} pad {L.site.padLevelY}; square half {L.sq}; hall {hp.min} - {hp.max}");
            fixed (int* tp = plane)
            {
                // ---- LOD 0: the square's centre chunk ----
                int3 cc = new int3(L.site.centre.x, L.site.padLevelY, L.site.centre.y) >> 7, org = cc << 7;
                var a = Gen(src, cc);
                Assert.IsTrue(a.SequenceEqual(Gen(src, cc)), "two ON runs differ");
                src.SetRoads(false);
                var offV = Gen(src, cc);
                src.SetRoads(true);
                int gv = 0, offGravel = 0;
                var pts = new List<int3>(); var want = new List<byte>();
                for (int lz = 0; lz < 128; lz++)
                for (int lx = 0; lx < 128; lx++)
                {
                    int x = org.x + lx, z = org.z + lz;
                    var c = ShapeField.Sample(in spec, in view, in o, x + 0.5f, z + 0.5f, 1);
                    if (!GroundRules.IsStreet(c.mrSlot)) continue;
                    int ly = c.height - org.y;
                    if (ly < 1 || ly > 126) continue;
                    if (Towns.VoxelAt(tp, new int3(x, c.height, z), out _) || Towns.VoxelAt(tp, new int3(x, c.height + 1, z), out _)) continue;   // under a building
                    float st = ShapeField.MaxStep(in spec, in view, in o, x + 0.5f, z + 0.5f, 1, c.height);
                    if (st > DetailField.SHEER_STEP) continue;
                    byte got = a[TerrainGenChunkSource.Index(lx, ly, lz)];
                    if (got != gravel) Assert.Fail($"LOD 0 street voxel ({x}, {c.height}, {z}): {got}, not gravel {gravel}");
                    gv++;
                    if (offV[TerrainGenChunkSource.Index(lx, ly, lz)] == gravel) offGravel++;
                    for (int dy = -1; dy <= 1; dy++) { pts.Add(new int3(x, c.height + dy, z)); want.Add(a[TerrainGenChunkSource.Index(lx, ly + dy, lz)]); }
                }
                Assert.Greater(gv, 2000, "gravel columns in the square's chunk");
                Assert.Less(offGravel * 10, gv, "OFF shows gravel there as well (the control)");
                log.AppendLine($"  LOD 0 chunk {cc}: {gv} street / square ground voxels = gravel ({offGravel} gravel with the roads OFF)");

                // ---- the hall: its chunk ON = the kit, OFF = not there ----
                int3 hc = new int3((hp.min.x + hp.max.x) >> 1, hall.origin.y + 2, (hp.min.z + hp.max.z) >> 1);
                int3 hcc = hc >> 7, horg = hcc << 7;
                var h = Gen(src, hcc);
                src.SetRoads(false);
                var hOff = Gen(src, hcc);
                src.SetRoads(true);
                int hv = 0, hOffSame = 0;
                for (int y = hp.min.y; y < hp.max.y; y++)
                for (int z = hp.min.z; z < hp.max.z; z++)
                for (int x = hp.min.x; x < hp.max.x; x++)
                {
                    int3 l = new int3(x, y, z) - horg;
                    if (math.any(l < 0) || math.any(l > 127)) continue;
                    if (!Towns.VoxelAt(tp, new int3(x, y, z), out byte g) || g == GenMat.Air) continue;
                    byte got = h[TerrainGenChunkSource.Index(l.x, l.y, l.z)];
                    if (got != FarField.GenToEngine(g)) Assert.Fail($"hall voxel ({x}, {y}, {z}): {got} != kit {FarField.GenToEngine(g)}");
                    hv++;
                    if (hOff[TerrainGenChunkSource.Index(l.x, l.y, l.z)] == got) hOffSame++;
                }
                Assert.Greater(hv, 100, "hall voxels in its chunk");
                Assert.Less(hOffSame * 2, hv, "the hall stands there with the roads OFF too (the control)");
                log.AppendLine($"  hall chunk {hcc}: {hv} solid hall voxels = the kit ({hOffSame} equal with the roads OFF)");

                // ---- the point path ----
                using (var empty = new Empty())
                using (var fq = new FarQuery(empty.store, empty.store, src, EditOpLog.InMemory(42u), null, 42u))
                {
                    var p = new NativeArray<int3>(pts.ToArray(), Allocator.TempJob);
                    var res = new NativeArray<byte>(pts.Count, Allocator.TempJob);
                    try
                    {
                        fq.GetVoxels(p, res);
                        for (int i = 0; i < pts.Count; i++)
                            if (want[i] != res[i]) Assert.AreEqual(want[i], res[i], $"point {pts[i]}: FarQuery {res[i]} != chunk {want[i]}");
                    }
                    finally { p.Dispose(); res.Dispose(); }
                }
                log.AppendLine($"  point path: {pts.Count} street voxels (ground, above, below) equal");

                // ---- shells ----
                using var sc = new TerrainGenChunkSource.ShellChunk();
                src.GenerateShellChunk(0, cc, sc);
                for (int i = 0; i < a.Length; i++)
                {
                    byte g = sc.Get(i & 127, i >> 14, (i >> 7) & 127);
                    if (g != a[i]) Assert.Fail($"shell 0 voxel {i}: {g} != Generate {a[i]}");
                }
                src.ShellFill = false;
                int sq = L.sq - 20;   // the square's inner columns (2 m off its worn edge; no building there)
                for (int k = 1; k <= 3; k++)
                {
                    int3 ctr = new int3(L.site.centre.x, L.site.padLevelY, L.site.centre.y);
                    int3 scc = ctr >> (7 + k), origin = scc << (7 + k);
                    int half = (1 << (k - 1)) - 1;
                    int pass = 0, total = 0;
                    src.GenerateShellChunk(k, scc, sc);
                    for (int iz = 0; iz < 128; iz++)
                    for (int ix = 0; ix < 128; ix++)
                    {
                        int sx = origin.x + (ix << k) + half, sz = origin.z + (iz << k) + half;
                        if (math.abs(sx - ctr.x) > sq || math.abs(sz - ctr.z) > sq) continue;
                        var c = ShapeField.Sample(in spec, in view, in o, sx + 0.5f, sz + 0.5f, 1, true, 1 << k);
                        int j0 = (c.height - origin.y) >> k;
                        if (j0 < 1 || j0 > 127) continue;
                        total++;
                        if (sc.Get(ix, j0, iz) == gravel || sc.Get(ix, j0 - 1, iz) == gravel) pass++;
                    }
                    Assert.Greater(total, 20, $"shell {k}: square columns");
                    Assert.GreaterOrEqual(pass * 100, total * 95, $"shell {k}: {pass} / {total} square columns show gravel");
                    log.AppendLine($"  shell {k}: {pass} / {total} inner square columns show gravel at the surface cell");
                }
                src.ShellFill = true;
            }
        }
        finally { src.Dispose(); }
        Directory.CreateDirectory(Path.Combine("Logs", "TerrainGen", "roads271c"));
        File.WriteAllText(Path.Combine("Logs", "TerrainGen", "roads271c", "chunks.txt"), log.ToString());
        UnityEngine.Debug.Log(log.ToString());
    }
}
