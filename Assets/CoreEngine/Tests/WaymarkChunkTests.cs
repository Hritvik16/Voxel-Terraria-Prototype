// Assets/CoreEngine/Tests/WaymarkChunkTests.cs
//
// Task 276 (`-roads 1`): the waymarks (TerrainGen.Waymarks: junction cairns, turn-off and entry
// signposts) in the real worlds of seeds 42 and 7, through the engine's own chunk source.
//   counts      per kind, dropped, moved off the plan spot (-> Logs/TerrainGen/roads276/waymarks_<seed>.txt)
//   placement   re-checked here for EVERY waymark: no column of its box (+0.1 m) on the drawn road
//               surface, plain dry ground under it (range <= 0.3 m), clear of every building and
//               crossing box (+1 m), 2 m apart, a centre line within 5 m
//   trees       no trunk within 2 m of any waymark box (Roads.NoTree); trunks the waymarks removed
//   engine      at one waymark of each kind: LOD 0 = Crossings.Claim on every claimed voxel; ON vs the
//               same plane with the waymarks switched off differs ONLY on claimed voxels; it STANDS:
//               under every footprint column the bare terrain reaches the buried base (no gap), and no
//               water stands in it; roads OFF + the plane = roads OFF + the plane without them (inert);
//               FarQuery = chunk; shell 0 = Generate; shell 1 (and 2 for a cairn) show it.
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

public unsafe class WaymarkChunkTests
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

    private sealed class Empty : System.IDisposable
    {
        private readonly BrickDataPool _pool = new BrickDataPool(16);
        public readonly ChunkStore store;
        public Empty() { store = new ChunkStore(_pool, new ChunkHandleAllocator(1)); }
        public void Dispose() => _pool.Dispose();
    }

    public struct WM { public int rec, kind, cx, cz, top, baseY, y0, boards, x0, z0, x1, z1; public byte biome; }

    public static List<WM> Marks(int[] plane)
    {
        var res = new List<WM>();
        int H = Towns.HDR, n = Crossings.Count(plane), C = plane[H + Crossings.R_CROSS], P = plane[H + Crossings.R_PARTS];
        for (int k = 0; k < n; k++)
        {
            int c = C + k * Crossings.CROSS_INTS;
            if ((plane[c + 7] >> 24) != Crossings.WAYMARK) continue;
            int o = P + plane[c + 6] * Crossings.PART_INTS;
            res.Add(new WM
            {
                rec = k, kind = plane[o] & 255, biome = (byte)((plane[o] >> 8) & 255), boards = (plane[o] >> 16) & 3, cx = plane[o + 1], cz = plane[o + 2],
                top = plane[o + 5], baseY = plane[o + 6], y0 = plane[o + 7], x0 = plane[c], z0 = plane[c + 1], x1 = plane[c + 2], z1 = plane[c + 3],
            });
        }
        return res;
    }

    /// The plane with the waymarks switched off (their boxes hold nothing; NearMark still reads them).
    private static int[] NoWaymarkVoxels(int[] plane)
    {
        var s = (int[])plane.Clone();
        int C0 = s[Towns.HDR + Crossings.R_CROSS];
        for (int k = 0; k < Crossings.Count(s); k++)
            if ((s[C0 + k * Crossings.CROSS_INTS + 7] >> 24) == Crossings.WAYMARK) s[C0 + k * Crossings.CROSS_INTS + 4] = 1 << 28;
        return s;
    }

    /// The plane without the waymark records at all (the `-waymarks 0` world: crossings only).
    private static int[] WithoutWaymarks(int[] plane, int crossings)
    {
        var s = (int[])plane.Clone();
        s[Towns.HDR + Crossings.R_COUNT] = crossings;
        return s;
    }

    private static string KindName(int k) => k == Crossings.PART_CAIRN ? "cairn" : "signpost";

    [TestCase(42u), TestCase(7u), Category("Slow")]
    public void Waymarks_PlacedOffPathOnDryGround_ChunksPointShellsAgree(uint seed)
    {
        var log = new StringBuilder($"Task 276 waymarks, seed {seed}\n");
        var src = new TerrainGenChunkSource(seed);
        try
        {
            src.SetRoads(true);
            var map = src.Map;
            int[] plane = map.TownPlane;
            var st = map.MarkStats;
            log.AppendLine(st.Line());
            if (!string.IsNullOrEmpty(st.dropped)) log.AppendLine("  dropped: " + st.dropped);
            var marks = Marks(plane);
            Assert.AreEqual(st.Placed, marks.Count, "records = placed");
            Assert.Greater(marks.Count, 0, "seed has waymarks");
            int crossings = Crossings.Count(plane) - marks.Count;
            Assert.AreEqual(map.CrossStats.crossings, crossings, "the crossings come first, unchanged in number");
            var turnoffs = map.RoadNet.marks.Where(m => Waymarks.KindOf(in m) == Waymarks.TURNOFF).ToList();
            log.AppendLine($"  plan spots: {map.RoadNet.marks.Count(m => Waymarks.KindOf(in m) == Waymarks.CAIRN)} route x route junctions, {turnoffs.Count} spur turn-offs, {map.RoadNet.marks.Count(m => m.kind == RoadPlan.MARK_SIGN)} settlement entries");

            // ---- placement, re-checked for every waymark ----
            var view = map.View;
            var avoid = Waymarks.BuildingBoxes(plane);
            int C0 = plane[Towns.HDR + Crossings.R_CROSS];
            for (int k = 0; k < crossings; k++) { int c = C0 + k * Crossings.CROSS_INTS; avoid.Add(new int4(plane[c], plane[c + 1], plane[c + 2], plane[c + 3])); }
            fixed (int* tp = plane)
            {
                view.town = tp;
                var cols = new Waymarks.WorldColumns(src.Spec, in view);
                var bad = new List<string>();
                var byBiome = new Dictionary<byte, int>();
                foreach (var w in marks)
                {
                    string id = $"{KindName(w.kind)} ({w.cx}, {w.cz})";
                    byBiome[w.biome] = byBiome.TryGetValue(w.biome, out int nb) ? nb + 1 : 1;
                    for (int z = w.z0 - 1; z <= w.z1 + 1; z++)
                        for (int x = w.x0 - 1; x <= w.x1 + 1; x++)
                            if (cols.Hit(x, z) != Roads.HIT_NONE) { bad.Add($"{id}: road surface at ({x}, {z})"); goto next; }
                    if (!cols.NearLine(w.cx, w.cz, Waymarks.NEAR_MAX)) bad.Add($"{id}: no path within 5 m");
                    int half = w.kind == Crossings.PART_CAIRN ? BuildingKit.CAIRN_HALF : 1, lo = int.MaxValue, hi = int.MinValue;
                    for (int z = w.cz - half; z < w.cz + half; z++)
                    for (int x = w.cx - half; x < w.cx + half; x++)
                    {
                        int qx = 2 * (x - w.cx) + 1, qz = 2 * (z - w.cz) + 1;
                        if (w.kind == Crossings.PART_CAIRN && qx * qx + qz * qz > 64) continue;
                        var c = cols.At(x, z);
                        if (!cols.Plain(in c)) bad.Add($"{id}: not plain dry land at ({x}, {z})");
                        lo = math.min(lo, c.height); hi = math.max(hi, c.height);
                    }
                    if (hi - lo > Waymarks.MAX_STEP) bad.Add($"{id}: ground range {hi - lo}");
                    if (w.baseY != lo - Waymarks.BURY) bad.Add($"{id}: base {w.baseY} vs lowest ground {lo}");
                    foreach (var b in avoid)
                        if (w.x0 - Waymarks.CLEAR <= b.z && w.x1 + Waymarks.CLEAR >= b.x && w.z0 - Waymarks.CLEAR <= b.w && w.z1 + Waymarks.CLEAR >= b.y)
                            bad.Add($"{id}: within 1 m of a building / crossing box {b}");
                    foreach (var o in marks)
                        if (o.rec != w.rec && (o.cx - w.cx) * (o.cx - w.cx) + (o.cz - w.cz) * (o.cz - w.cz) < Waymarks.APART * Waymarks.APART) bad.Add($"{id}: within 2 m of another");
                    if (w.kind == Crossings.PART_SIGN && w.boards == 0) bad.Add($"{id}: no board");
                    next:;
                }
                foreach (var x in bad.Take(10)) log.AppendLine("    BAD " + x);
                log.AppendLine($"  placement: {marks.Count} waymarks re-checked, {bad.Count} problems; biomes {string.Join(", ", byBiome.Select(kv => $"{kv.Key}: {kv.Value}"))}");
                Assert.IsEmpty(bad, string.Join("\n", bad.Take(10)));
            }

            // ---- trees: no trunk within 2 m of a waymark box; the trunks they took ----
            var bare = WithoutWaymarks(plane, crossings);
            int trunksOn = 0, taken = 0;
            foreach (var w in marks)
                {
                    int r = Waymarks.TREE_CLEAR + 40;
                    foreach (var t in src.AllTreesIn(w.x0 - r, w.z0 - r, w.x1 + r, w.z1 + r))
                    {
                        if (t.root.x < w.x0 - r || t.root.x > w.x1 + r || t.root.z < w.z0 - r || t.root.z > w.z1 + r) continue;
                        trunksOn++;
                        if (t.root.x >= w.x0 - Waymarks.TREE_CLEAR && t.root.x <= w.x1 + Waymarks.TREE_CLEAR && t.root.z >= w.z0 - Waymarks.TREE_CLEAR && t.root.z <= w.z1 + Waymarks.TREE_CLEAR)
                            Assert.Fail($"tree trunk at {t.root} within 2 m of the {KindName(w.kind)} at ({w.cx}, {w.cz})");
                    }
                    src.OverrideTownPlane(bare);
                    foreach (var t in src.AllTreesIn(w.x0 - r, w.z0 - r, w.x1 + r, w.z1 + r))
                        if (t.root.x >= w.x0 - Waymarks.TREE_CLEAR && t.root.x <= w.x1 + Waymarks.TREE_CLEAR && t.root.z >= w.z0 - Waymarks.TREE_CLEAR && t.root.z <= w.z1 + Waymarks.TREE_CLEAR)
                            taken++;
                    src.OverrideTownPlane(plane);
                }
            log.AppendLine($"  trees: 0 trunks within 2 m of a waymark box ({trunksOn} trunks within 6 m); the waymarks took {taken} trunks (P4)");

            // ---- the engine at one waymark of each kind ----
            var noVox = NoWaymarkVoxels(plane);
            var picks = new List<WM>();
            var cairn = marks.Where(w => w.kind == Crossings.PART_CAIRN).ToList();
            if (cairn.Count > 0) picks.Add(cairn[0]);
            var signs = marks.Where(w => w.kind == Crossings.PART_SIGN).ToList();
            if (signs.Count > 0) picks.Add(signs[0]);
            if (signs.Count > 1) picks.Add(signs.OrderBy(w => w.boards).First());   // a 1-board one (a turn-off) if there is one
            byte water = FarField.GenToEngine(GenMat.Water);
            foreach (var w in picks.Distinct())
            {
                int3 cc = new int3(w.cx, w.y0, w.cz) >> 7, org = cc << 7;
                var on = Gen(src, cc);
                Assert.IsTrue(on.SequenceEqual(Gen(src, cc)), "two ON runs differ");
                src.OverrideTownPlane(noVox);
                var bareV = Gen(src, cc);
                src.OverrideTownPlane(plane);
                int claimed = 0, above = 0, changed = 0;
                var pts = new List<int3>(); var want = new List<byte>();
                byte mat = 0;
                fixed (int* t = plane)
                {
                    for (int i = 0; i < on.Length; i++)
                    {
                        int lx = i & 127, ly = i >> 14, lz = (i >> 7) & 127;
                        int3 v = org + new int3(lx, ly, lz);
                        if (Crossings.Claim(t, v, 1, out byte g))
                        {
                            claimed++;
                            if (on[i] != FarField.GenToEngine(g)) Assert.Fail($"LOD 0 {v}: {on[i]} != waymark {FarField.GenToEngine(g)}");
                            if (v.y >= w.y0 && v.x >= w.x0 && v.x <= w.x1 && v.z >= w.z0 && v.z <= w.z1) { above++; mat = on[i]; }
                            if (pts.Count < 3000 && (claimed % 2) == 0) { pts.Add(v); want.Add(on[i]); pts.Add(v + new int3(0, 1, 0)); want.Add(ly < 127 ? on[i + (1 << 14)] : (byte)255); }
                        }
                        else if (on[i] != bareV[i]) Assert.Fail($"{v}: an unclaimed voxel changed ({bareV[i]} -> {on[i]})");
                        if (on[i] != bareV[i]) changed++;
                    }
                }
                Assert.Greater(above, w.kind == Crossings.PART_CAIRN ? 200 : 60, $"{KindName(w.kind)} voxels above its ground in chunk {cc}");
                // it STANDS: the bare terrain under each footprint column reaches the buried base; no water in the footprint
                int half = w.kind == Crossings.PART_CAIRN ? BuildingKit.CAIRN_HALF : 1, worstGap = int.MinValue, minBury = int.MaxValue;
                for (int z = w.cz - half; z < w.cz + half; z++)
                for (int x = w.cx - half; x < w.cx + half; x++)
                {
                    int qx = 2 * (x - w.cx) + 1, qz = 2 * (z - w.cz) + 1;
                    if (w.kind == Crossings.PART_CAIRN && qx * qx + qz * qz > 64) continue;
                    int lx = x - org.x, lz = z - org.z;
                    if (lx < 0 || lz < 0 || lx > 127 || lz > 127) continue;
                    int surf = int.MinValue;
                    for (int y = math.min(127, w.top - org.y); y >= math.max(0, w.baseY - 8 - org.y); y--)
                    {
                        byte b = bareV[TerrainGenChunkSource.Index(lx, y, lz)];
                        if (b == water) Assert.Fail($"water at ({x}, {y + org.y}, {z}) in the {KindName(w.kind)}'s footprint");
                        if (b != 0) { surf = y + org.y; break; }
                    }
                    Assert.Greater(surf, w.baseY, $"{KindName(w.kind)} at ({w.cx}, {w.cz}): ground under ({x}, {z}) at {surf}, buried base {w.baseY}: it floats");
                    minBury = math.min(minBury, surf - w.baseY + 1);
                    worstGap = math.max(worstGap, w.y0 - 1 - surf);
                }
                log.AppendLine($"  {KindName(w.kind)} ({w.cx}, {w.y0}, {w.cz}) {w.boards} boards, chunk {cc}: {claimed} voxels = Claim ({above} above its ground), {changed} changed vs off, 0 unclaimed changed; " +
                               $"buried >= {minBury} voxels in the LOD 0 ground, plinth <= {math.max(0, worstGap)} voxels on the low side");

                // inert with the roads off
                src.SetRoads(false);
                src.OverrideTownPlane(plane);
                var offX = Gen(src, cc);
                src.OverrideTownPlane(bare);
                var offB = Gen(src, cc);
                Assert.IsTrue(offX.SequenceEqual(offB), "roads OFF: the waymarks changed a voxel");
                src.SetRoads(true);
                src.OverrideTownPlane(plane);

                // the point path
                using (var empty = new Empty())
                using (var fq = new FarQuery(empty.store, empty.store, src, EditOpLog.InMemory(seed), null, seed))
                {
                    var keep = Enumerable.Range(0, pts.Count).Where(i => want[i] != 255).ToArray();
                    var p = new NativeArray<int3>(keep.Select(i => pts[i]).ToArray(), Allocator.TempJob);
                    var res = new NativeArray<byte>(keep.Length, Allocator.TempJob);
                    try
                    {
                        fq.GetVoxels(p, res);
                        for (int i = 0; i < keep.Length; i++)
                            if (want[keep[i]] != res[i]) Assert.AreEqual(want[keep[i]], res[i], $"point {pts[keep[i]]}: FarQuery {res[i]} != chunk {want[keep[i]]}");
                    }
                    finally { p.Dispose(); res.Dispose(); }
                    log.AppendLine($"    point path: {keep.Length} voxels equal");
                }

                // shells
                using var sc = new TerrainGenChunkSource.ShellChunk();
                src.GenerateShellChunk(0, cc, sc);
                for (int i = 0; i < on.Length; i++)
                    if (sc.Get(i & 127, i >> 14, (i >> 7) & 127) != on[i]) Assert.Fail($"shell 0 voxel {i} != Generate");
                src.ShellFill = false;
                int kMax = w.kind == Crossings.PART_CAIRN ? 2 : 1;
                for (int k = 1; k <= kMax; k++)
                {
                    int3 scc = new int3(w.cx, w.y0, w.cz) >> (7 + k), so = scc << (7 + k);
                    src.GenerateShellChunk(k, scc, sc);
                    int shown = 0;
                    for (int y = (w.y0 - so.y) >> k; y <= (w.top - so.y) >> k; y++)
                    for (int z = (w.z0 - so.z) >> k; z <= (w.z1 - so.z) >> k; z++)
                    for (int x = (w.x0 - so.x) >> k; x <= (w.x1 - so.x) >> k; x++)
                        if (x >= 0 && y >= 0 && z >= 0 && x < 128 && y < 128 && z < 128 && sc.Get(x, y, z) == mat) shown++;
                    Assert.Greater(shown, 0, $"shell {k} shows the {KindName(w.kind)}");
                    log.AppendLine($"    shell {k}: {shown} coarse voxels of the {KindName(w.kind)}'s material over its ground");
                }
                src.ShellFill = true;
            }
        }
        finally { src.Dispose(); }
        Directory.CreateDirectory(Path.Combine("Logs", "TerrainGen", "roads276"));
        File.WriteAllText(Path.Combine("Logs", "TerrainGen", "roads276", $"waymarks_{seed}.txt"), log.ToString());
        UnityEngine.Debug.Log(log.ToString());
    }

    /// Report (REPORTS=1): seed 42's picture poses for the -roads 0 / 1 launch, "name|eye|target" in
    /// metres (run-look-review's -wsfixed), midday: the camera on the +z side (the sun is there at
    /// -tod 12) looking -z. For a junction cairn, a turn-off signpost and an entry signpost: CLOSE
    /// (4 m, eye 1.7 m over the ground) and FAR (30 m, eye 1.7 m over the higher of that ground and
    /// the waymark's). -> Logs/TerrainGen/roads276/poses_42.txt (+ _why.txt)
    [Test, Category("Slow")]
    public void Poses276_Seed42_Report()
    {
        if (System.Environment.GetEnvironmentVariable("REPORTS") != "1") Assert.Ignore("report only: set REPORTS=1");
        var src = new TerrainGenChunkSource(42u);
        try
        {
            src.SetRoads(true);
            var map = src.Map; var plane = map.TownPlane; var view = map.View;
            var marks = Marks(plane);
            var why = new StringBuilder();
            var poses = new List<string>();
            fixed (int* tp = plane)
            {
                view.town = tp;
                var cols = new Waymarks.WorldColumns(src.Spec, in view);
                float Top(float2 q) { var c = cols.At((int)q.x, (int)q.y); return math.max(c.height, c.water == ColumnSample.NO_WATER_Y ? int.MinValue : c.water); }
                string V(float3 v) => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F1},{1:F1},{2:F1}", v.x / 10f, v.y / 10f, v.z / 10f);
                void Add(string name, WM w)
                {
                    float2 c = new float2(w.cx, w.cz);
                    float3 tgt = new float3(w.cx, w.y0 + (w.kind == Crossings.PART_CAIRN ? 6 : 12), w.cz);
                    float2 e1 = c + new float2(8f, 40f), e2 = c + new float2(40f, 300f);
                    poses.Add($"{name}_close|{V(new float3(e1.x, math.max(Top(e1), w.y0) + 17f, e1.y))}|{V(tgt)}");
                    poses.Add($"{name}_30m|{V(new float3(e2.x, math.max(Top(e2), w.y0) + 17f, e2.y))}|{V(tgt)}");
                    why.AppendLine($"{name}: {KindName(w.kind)} at ({w.cx}, {w.y0}, {w.cz}) top {w.top} boards {w.boards} biome {w.biome}; ground at the 30 m eye {Top(e2)}");
                }
                // the 3 kinds: a junction cairn; a 1-board signpost (a turn-off); a 2-board signpost (an entry)
                var cairn = marks.Where(w => w.kind == Crossings.PART_CAIRN).ToList();
                var turn = marks.Where(w => w.kind == Crossings.PART_SIGN && w.boards == 1).ToList();
                var entry = marks.Where(w => w.kind == Crossings.PART_SIGN && w.boards == 2).ToList();
                if (cairn.Count > 0) Add("cairn", cairn[0]);
                if (turn.Count > 0) Add("turnoff", turn[0]);
                if (entry.Count > 0) Add("entry", entry[entry.Count / 2]);
            }
            Directory.CreateDirectory(Path.Combine("Logs", "TerrainGen", "roads276"));
            File.WriteAllText(Path.Combine("Logs", "TerrainGen", "roads276", "poses_42.txt"), string.Join(";", poses));
            File.WriteAllText(Path.Combine("Logs", "TerrainGen", "roads276", "poses_42_why.txt"), why.ToString() + string.Join("\n", poses));
            UnityEngine.Debug.Log(why.ToString() + string.Join("\n", poses));
        }
        finally { src.Dispose(); }
    }
}
