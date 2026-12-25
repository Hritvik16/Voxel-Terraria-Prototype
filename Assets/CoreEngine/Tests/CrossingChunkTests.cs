// Assets/CoreEngine/Tests/CrossingChunkTests.cs
//
// Task 275 (`-roads 1`): the river crossings (TerrainGen.Crossings) in the real worlds of
// seeds 42 and 7, through the engine's own chunk source (ponds + pocket streams included).
//   counts      crossings per kind, runs before the dedup, stones, decks (-> crossings_<seed>.txt)
//   prefilter   every 1 m centre sample the plan skipped (MaybeWet false) is dry
//   coverage    every wet centre column (every voxel column a line piece steps through) is
//               under a deck's planks or within 1.2 m of a stone
//   engine      at the longest bridge and at a ford: LOD 0 = Crossings.Claim on every crossing
//               voxel of the chunk; ON vs the same plane with the crossing section switched off
//               differs ONLY on claimed voxels (water, bed and banks unchanged); roads OFF + the
//               crossing plane = roads OFF + the plane without them (inert); FarQuery = chunk;
//               shell 0 = Generate; shells 1-3 show the deck (bridge) / shell 1 the stones (ford).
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

public unsafe class CrossingChunkTests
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

    private struct Part { public int kind, ax, az, bx, bz, top, baseY, len, cross; }

    private static List<Part> Parts(int[] plane, out List<int> kinds)
    {
        var res = new List<Part>(); kinds = new List<int>();
        int H = Towns.HDR, n = Crossings.Count(plane), C = plane[H + Crossings.R_CROSS], P = plane[H + Crossings.R_PARTS];
        for (int k = 0; k < n; k++)
        {
            int c = C + k * Crossings.CROSS_INTS;
            kinds.Add(plane[c + 7] >> 24);
            for (int i = plane[c + 6]; i < plane[c + 6] + (plane[c + 7] & 0xFFFFFF); i++)
            {
                int o = P + i * Crossings.PART_INTS;
                res.Add(new Part { kind = plane[o] & 255, ax = plane[o + 1], az = plane[o + 2], bx = plane[o + 3], bz = plane[o + 4], top = plane[o + 5], baseY = plane[o + 6], len = plane[o + 7], cross = k });
            }
        }
        return res;
    }

    private static bool DeckCovers(in Part d, int2 q)
    {
        long ax = d.ax, az = d.az, dx = d.bx - ax, dz = d.bz - az, qx = q.x - ax, qz = q.y - az;
        long len2 = dx * dx + dz * dz, dot = qx * dx + qz * dz, cr = qx * dz - qz * dx;
        return len2 > 0 && dot >= 0 && dot <= len2 && cr * cr <= (long)(Crossings.DECK_HW - 2) * (Crossings.DECK_HW - 2) * len2;
    }

    [TestCase(42u), TestCase(7u), Category("Slow")]
    public void Crossings_CountsCoverage_ChunksPointShellsAgree(uint seed)
    {
        var log = new StringBuilder($"Task 275 river crossings, seed {seed}\n");
        var src = new TerrainGenChunkSource(seed);
        try
        {
            src.SetRoads(true);
            var map = src.Map;
            int[] plane = map.TownPlane;
            var st = map.CrossStats;
            log.AppendLine(st.Line());
            if (!string.IsNullOrEmpty(st.shortEnds)) log.AppendLine("  short ends: " + st.shortEnds);
            log.AppendLine($"  sea level {src.Spec.seaLevelY}");
            Assert.Greater(Crossings.Count(plane), 0, "seed has crossings");
            var parts = Parts(plane, out var kinds);
            var view = map.View;
            var cols = new Crossings.WorldColumns(src.Spec, in view);

            // ---- prefilter + coverage along every line piece ----
            int skipped = 0, skippedWet = 0, wetCols = 0, underDeck = 0, byStone = 0, worstStone = 0;
            var miss = new List<string>();
            var seen = new HashSet<int2>();
            foreach (var s in map.RoadNet.segs)
            {
                int2 a = new int2((int)math.round(s.a.x), (int)math.round(s.a.y)), b = new int2((int)math.round(s.b.x), (int)math.round(s.b.y));
                int m = math.max(math.abs(b.x - a.x), math.abs(b.y - a.y));
                for (int j = 0; j <= m; j++)
                {
                    int2 q = new int2(a.x + (int)((long)(b.x - a.x) * j / math.max(1, m)), a.y + (int)((long)(b.y - a.y) * j / math.max(1, m)));
                    bool maybe = cols.MaybeWet(q.x, q.y);
                    if (!maybe)
                    {
                        if (j % 10 == 0) { skipped++; if (Crossings.Wet(cols.At(q.x, q.y))) skippedWet++; }
                        continue;
                    }
                    if (!seen.Add(q)) continue;
                    var c = cols.At(q.x, q.y);
                    if (!Crossings.Wet(c)) continue;
                    wetCols++;
                    var decks = parts.Where(p => p.kind == Crossings.PART_DECK && DeckCovers(p, q)).ToList();
                    if (decks.Count > 0)
                    {
                        int top = decks.Max(p => p.top);
                        fixed (int* t = plane)
                            if (!Crossings.Claim(t, new int3(q.x, top, q.y), 1, out _)) miss.Add($"({q.x}, {q.y}) deck top {top} unclaimed");
                        if (top - Crossings.Level(c) < Crossings.DECK_RISE) miss.Add($"({q.x}, {q.y}) deck {top} over water {Crossings.Level(c)}");
                        underDeck++;
                        continue;
                    }
                    int best = int.MaxValue;
                    foreach (var p in parts) if (p.kind == Crossings.PART_STONE) best = math.min(best, (p.ax - q.x) * (p.ax - q.x) + (p.az - q.y) * (p.az - q.y));
                    if (best <= 12 * 12) { byStone++; worstStone = math.max(worstStone, best); }
                    else miss.Add($"({q.x}, {q.y}) depth {Crossings.Depth(c)}: no deck, nearest stone {math.sqrt(best):F1} voxels");
                }
            }
            log.AppendLine($"  prefilter: {skipped} skipped 1 m centre samples, {skippedWet} of them wet");
            log.AppendLine($"  coverage: {wetCols} wet centre columns: {underDeck} under a deck, {byStone} within 1.2 m of a stone (worst {math.sqrt(worstStone):F1} voxels); missed {miss.Count}");
            foreach (var x in miss.Take(10)) log.AppendLine("    " + x);
            Assert.AreEqual(0, skippedWet, "the prefilter skipped a wet column");
            Assert.IsEmpty(miss, string.Join("\n", miss.Take(10)));
            foreach (var p in parts.Where(p => p.kind == Crossings.PART_STONE))
                Assert.IsTrue(Crossings.Wet(cols.At(p.ax, p.az)), $"stone at ({p.ax}, {p.az}) on a dry column");

            // ---- the engine at the longest bridge and at a ford ----
            var stripped = (int[])plane.Clone();
            // task 276: switch the crossings off (their boxes hold nothing), keep the waymarks (and their tree clearance)
            for (int k = 0, C0 = stripped[Towns.HDR + Crossings.R_CROSS]; k < Crossings.Count(stripped); k++)
                if ((stripped[C0 + k * Crossings.CROSS_INTS + 7] >> 24) != Crossings.WAYMARK) stripped[C0 + k * Crossings.CROSS_INTS + 4] = 1 << 28;
            var picks = new List<Part>();
            var deck = parts.Where(p => p.kind == Crossings.PART_DECK).OrderByDescending(p => p.len).FirstOrDefault();
            if (deck.len > 0) picks.Add(deck);
            var stoneParts = parts.Where(p => p.kind == Crossings.PART_STONE).ToList();
            if (stoneParts.Count > 0) picks.Add(stoneParts[stoneParts.Count / 2]);
            log.AppendLine($"  picks: {string.Join(", ", picks.Select(p => (p.kind == 1 ? "bridge" : "ford") + $" ({(p.ax + p.bx) / 2}, {p.top}, {(p.az + p.bz) / 2}) len {p.len}"))}");
            byte wood = 0;
            foreach (var pk in picks)
            {
                int3 mid = new int3((pk.ax + pk.bx) >> 1, pk.top, (pk.az + pk.bz) >> 1);
                int3 cc = mid >> 7, org = cc << 7;
                var on = Gen(src, cc);
                Assert.IsTrue(on.SequenceEqual(Gen(src, cc)), "two ON runs differ");
                src.OverrideTownPlane(stripped);
                var bare = Gen(src, cc);
                src.OverrideTownPlane(plane);
                int claimed = 0, changed = 0;
                var pts = new List<int3>(); var want = new List<byte>();
                fixed (int* t = plane)
                {
                    for (int i = 0; i < on.Length; i++)
                    {
                        int lx = i & 127, ly = i >> 14, lz = (i >> 7) & 127;
                        int3 v = org + new int3(lx, ly, lz);
                        bool cl = Crossings.Claim(t, v, 1, out byte g);
                        if (cl)
                        {
                            claimed++;
                            if (on[i] != FarField.GenToEngine(g)) Assert.Fail($"LOD 0 {v}: {on[i]} != crossing {FarField.GenToEngine(g)}");
                            if (pk.kind == Crossings.PART_DECK && v.y == pk.top) wood = on[i];
                            if (pts.Count < 4000 && (claimed % 3) == 0) { pts.Add(v); want.Add(on[i]); pts.Add(v + new int3(0, 1, 0)); want.Add(ly < 127 ? on[i + (1 << 14)] : (byte)255); }
                        }
                        else if (on[i] != bare[i]) Assert.Fail($"{v}: an unclaimed voxel changed ({bare[i]} -> {on[i]})");
                        if (on[i] != bare[i]) changed++;
                    }
                }
                Assert.Greater(claimed, 20, $"crossing voxels in chunk {cc}");
                log.AppendLine($"  chunk {cc}: {claimed} crossing voxels = Claim, {changed} changed vs the crossings off, 0 unclaimed changed");

                // inert with the roads off
                src.SetRoads(false);
                src.OverrideTownPlane(plane);
                var offX = Gen(src, cc);
                src.OverrideTownPlane(stripped);
                var offB = Gen(src, cc);
                Assert.IsTrue(offX.SequenceEqual(offB), "roads OFF: the crossing section changed a voxel");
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
                    log.AppendLine($"  point path: {keep.Length} crossing voxels (+ the one above) equal");
                }

                // shells
                using var sc = new TerrainGenChunkSource.ShellChunk();
                src.GenerateShellChunk(0, cc, sc);
                for (int i = 0; i < on.Length; i++)
                    if (sc.Get(i & 127, i >> 14, (i >> 7) & 127) != on[i]) Assert.Fail($"shell 0 voxel {i} != Generate");
                src.ShellFill = false;
                int kMax = pk.kind == Crossings.PART_DECK ? 3 : 1;
                // the part's own material at LOD 0: a plank at the deck top / the stone's core under its top
                byte mat = pk.kind == Crossings.PART_DECK ? wood : on[TerrainGenChunkSource.Index(pk.ax - org.x, pk.top - 1 - org.y, pk.az - org.z)];
                Assert.AreNotEqual(0, mat, "the part's LOD 0 material");
                for (int k = 1; k <= kMax; k++)
                {
                    int half = (1 << (k - 1)) - 1;
                    int3 scc = mid >> (7 + k), so = scc << (7 + k);
                    src.GenerateShellChunk(k, scc, sc);
                    int tot = 0, hit = 0;
                    var cols2 = new List<int2>();
                    if (pk.kind == Crossings.PART_DECK)
                        for (int s = 0; s <= pk.len; s += 2) cols2.Add((int2)math.round(math.lerp(new float2(pk.ax, pk.az), new float2(pk.bx, pk.bz), s / (float)math.max(1, pk.len))));
                    else cols2.Add(new int2(pk.ax, pk.az));
                    foreach (var q in cols2)
                    {
                        int ix = (q.x - so.x) >> k, iz = (q.y - so.z) >> k;
                        if (ix < 0 || iz < 0 || ix > 127 || iz > 127) continue;
                        int yTop = pk.top;   // this column's plank top (a ramp lowers it): the highest claimed voxel at or under the deck top
                        if (pk.kind == Crossings.PART_DECK)
                            fixed (int* tp = plane)
                                while (yTop > pk.top - Crossings.RAMP_MAX - 1 && !Crossings.Claim(tp, new int3(q.x, yTop, q.y), 1, out _)) yTop--;
                        int j0 = (yTop - so.y) >> k, j1 = (yTop - 1 - so.y) >> k;
                        if (j1 < 0 || j0 > 127) continue;
                        tot++;
                        byte g0 = sc.Get(ix, j0, iz), g1 = sc.Get(ix, j1, iz);
                        if (g0 == mat || g1 == mat) hit++;
                    }
                    Assert.Greater(tot, 0, $"shell {k}: columns");
                    Assert.GreaterOrEqual(hit * 100, tot * 95, $"shell {k}: {hit} / {tot} show the {(pk.kind == 1 ? "deck" : "stone")}");
                    log.AppendLine($"  shell {k}: {hit} / {tot} {(pk.kind == 1 ? "deck centre-line columns show the planks" : "stone shows")}");
                }
                src.ShellFill = true;
            }
        }
        finally { src.Dispose(); }
        Directory.CreateDirectory(Path.Combine("Logs", "TerrainGen", "roads275"));
        File.WriteAllText(Path.Combine("Logs", "TerrainGen", "roads275", $"crossings_{seed}.txt"), log.ToString());
        UnityEngine.Debug.Log(log.ToString());
    }

    /// Report (REPORTS=1): seed 42's picture poses for the -roads 0 / 1 launch, "name|eye|target" in
    /// metres (run-look-review's -wsfixed), midday: the camera on the +z side (the sun is there at
    /// -tod 12, GroundRules.SUN_Z) looking -z. bridge_side: the longest straight deck from 12 m up or
    /// down its river, standing on the water; bridge_deck: on the path 5 m before its +z end, along the
    /// deck; ford: the ford with the most stones from 5 m on its +z side; bridge_overhead150: 150 m over
    /// the bridge, 40 m to +z. -> Logs/TerrainGen/roads275/poses_42.txt
    [Test, Category("Slow")]
    public void Poses275_Seed42_Report()
    {
        if (System.Environment.GetEnvironmentVariable("REPORTS") != "1") Assert.Ignore("report only: set REPORTS=1");
        var src = new TerrainGenChunkSource(42u);
        try
        {
            src.SetRoads(true);
            var map = src.Map; var plane = map.TownPlane; var view = map.View;
            var cols = new Crossings.WorldColumns(src.Spec, in view);
            var parts = Parts(plane, out var kinds);
            float Top(float2 q) { var c = cols.At((int)q.x, (int)q.y); return math.max(c.ground, c.water == ColumnSample.NO_WATER_Y ? int.MinValue : c.water); }
            string V(float3 v) => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F1},{1:F1},{2:F1}", v.x / 10f, v.y / 10f, v.z / 10f);
            string Pose(string name, float2 eye, float up, float3 tgt) => $"{name}|{V(new float3(eye.x, Top(eye) + up * 10f, eye.y))}|{V(tgt)}";
            var poses = new List<string>();
            var why = new StringBuilder();
            var dk = parts.Where(p => p.kind == Crossings.PART_DECK && kinds[p.cross] == Crossings.BRIDGE).OrderByDescending(p => p.len).First();
            float2 a = new float2(dk.ax, dk.az), b = new float2(dk.bx, dk.bz), m = (a + b) * 0.5f, u = math.normalize(b - a), n = new float2(-u.y, u.x);
            if (n.y < 0f) n = -n;
            poses.Add(Pose("bridge_side", m + n * 120f + u * 40f, 1.7f, new float3(m.x, dk.top + 5, m.y)));
            float2 hiEnd = a.y > b.y ? a : b, loEnd = a.y > b.y ? b : a, back = math.normalize(hiEnd - loEnd);
            poses.Add(Pose("bridge_deck", hiEnd + back * 50f, 1.7f, new float3(loEnd.x, dk.top + 10, loEnd.y)));
            why.AppendLine($"bridge: deck ({dk.ax}, {dk.az}) - ({dk.bx}, {dk.bz}) top {dk.top} base {dk.baseY} len {dk.len} (crossing #{dk.cross})");
            var ford = parts.Where(p => p.kind == Crossings.PART_STONE).GroupBy(p => p.cross).OrderByDescending(g => g.Count()).First().ToList();
            float2 fc = new float2((float)ford.Average(p => p.ax), (float)ford.Average(p => p.az));
            int ftop = ford.Max(p => p.top);
            poses.Add(Pose("ford", fc + new float2(15f, 50f), 1.7f, new float3(fc.x, ftop, fc.y)));
            why.AppendLine($"ford: crossing #{ford[0].cross}, {ford.Count} stones round ({fc.x:F0}, {fc.y:F0}) top {ftop}: " + string.Join(" ", ford.Select(p => $"({p.ax},{p.az},{p.top})")));
            poses.Add($"bridge_overhead150|{V(new float3(m.x, dk.top + 1500, m.y + 400))}|{V(new float3(m.x, dk.top, m.y))}");
            Directory.CreateDirectory(Path.Combine("Logs", "TerrainGen", "roads275"));
            File.WriteAllText(Path.Combine("Logs", "TerrainGen", "roads275", "poses_42.txt"), string.Join(";", poses));
            File.WriteAllText(Path.Combine("Logs", "TerrainGen", "roads275", "poses_42_why.txt"), why.ToString() + string.Join("\n", poses));
            UnityEngine.Debug.Log(why.ToString() + string.Join("\n", poses));
        }
        finally { src.Dispose(); }
    }
}
