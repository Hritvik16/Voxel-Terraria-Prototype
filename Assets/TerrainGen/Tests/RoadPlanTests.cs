// Assets/TerrainGen/Tests/RoadPlanTests.cs
//
// Task 271 -- PROTOTYPE of the towns + roads plan, step 1 (paths, square, streets,
// buildings along the streets, waymark spots) as MAP RENDERS. Task 271b moved
// `RoadPlan` into Assets/TerrainGen/Roads.cs (the paths now reach the world behind
// `-roads 1`; streets / squares / waymarks are still map renders only).
// Every rule is a function of the existing records (RouteList centre lines, the
// site plan, the 8 m map's move band / danger / water / features): no place or
// seed constant.
//   THE NETWORK   every route centre line (Routes B8) becomes path nodes; a node
//                 within SNAP (30 m) of an EARLIER route's node is that node (shared
//                 stretch, a junction where they part; it stays joined until
//                 2 x SNAP away, so a route wavering at SNAP makes no braid). Routes
//                 join easy AREAS, not each other, so inside each area every route
//                 end but the first is linked (a spur-like search) to the nearest
//                 node of the area's earlier routes. Each settlement adds a
//                 SPUR: a Dijkstra on the 8 m map from its centre to the nearest
//                 network node, with the routes' own cell cost (band x (1 +
//                 danger), lake = Sheer, river x RIVER_MUL, feature x FEATURE_MUL,
//                 sea closed, stamp discs Sheer; the settlement's own disc Walk;
//                 Climb / Sheer x SPUR_CLIMB_MUL: a spur is not eased like a route),
//                 smoothed like a route line. Then every dangling end that is not
//                 a settlement is pruned: a path runs only between settlements.
//   IN A SITE     the path inside a town / frontier / village disc is replaced by
//                 the square + streets; an outpost keeps it to its centre. Streets
//                 are axis-aligned (the kit has 4 rotations): the MAIN street runs
//                 through the square along the axis nearest the main entry (the
//                 entry nearest the site's route join); towns and frontier towns
//                 add ONE side street (toward a second entry, else a hash side);
//                 the hall stands on the square facing it, opposite the side
//                 street. Every other entry gets a 3 m lane to the nearest street.
//   BUILDINGS     the same programs (Towns.Program), each in the free FRONTAGE slot
//                 nearest the centre (both sides of every street, every square
//                 side; door toward the street), else the old ring rule with the
//                 door toward the nearest street. Route corridor cells no longer
//                 refuse a slot inside a disc (the street keeps the way open).
//   WAYMARKS      a cairn at each junction (node of degree >= 3 outside every
//                 disc + ring; junctions within 30 m share one), a signpost where a
//                 path enters a settlement (3 m outside the disc edge, to the
//                 right of the path walking in). None on straights.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace TerrainGen.Tests
{
    public unsafe class RoadPlanTests
    {
        private static string LogDir => Path.Combine(Directory.GetCurrentDirectory(), "Logs", "TerrainGen", "roads271");
        private static string ShotDir => Path.Combine(Directory.GetCurrentDirectory(), "Screenshots", "271");
        private static readonly CultureInfo CI = CultureInfo.InvariantCulture;

        // ------------------------------------------------------------------
        // Adversarial (fast): a 4 km Walk island, a route along z = 150; a village
        // at z = 260 behind a Climb ridge (z 200..208, coast to coast) open only at x 300..304;
        // a river across x 230..231 between the village and the gap. The spur
        // must go round through the gap (no Climb / Sheer cell), cross the river
        // once (a ford), and join the route (an outpost at the route's east end is the
        // second settlement: a path with one settlement is pruned). Negative control: with the gap
        // shut it climbs the ridge (Climb cells on the spur).
        // ------------------------------------------------------------------
        private static SiteInput Ridge(bool gap)
        {
            const int n = 512, cv = 80;
            int N = n * n;
            var inp = new SiteInput { n = n, cellVoxels = cv, seaLevelY = 5120, h = new int[N], waterClass = new byte[N], rec = new RecordCell[N], blocked = new bool[N] };
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                int i = z * n + x, dx = x - 256, dz = z - 256;
                if (dx * dx + dz * dz > 240 * 240) { inp.h[i] = -100; inp.rec[i] = new RecordCell { landform = WorldRecord.SEA }; continue; }
                bool ridge = z >= 200 && z <= 208 && !(gap && x >= 300 && x <= 304);
                inp.h[i] = ridge ? 600 : 100;
                if (x >= 230 && x <= 231 && z > 150 && z < 300) inp.waterClass[i] = Hydrology.RIVER;
                byte flags = (z == 150 || z == 151) && x >= 60 && x <= 450 ? WorldRecord.FLAG_ROUTE : (byte)0;
                inp.rec[i] = new RecordCell { landform = ridge ? Regions.Highlands : Regions.Plains, biome = GenBiome.Forest, hazard = (byte)((ridge ? 2 : 0) << 3), flags = flags, freshWater = 3 };
            }
            var line = new List<float2>();
            for (int x = 60; x <= 450; x++) line.Add(new float2(x * cv + 40, 150 * cv + 40));
            inp.routeLines = new[] { line.ToArray() };
            return inp;
        }

        [Test]
        public void Spur_Adversarial_RidgeGap_RiverFord()
        {
            foreach (bool gap in new[] { true, false })
            {
                var inp = Ridge(gap);
                var s = new Site { id = 16, kind = Site.VILLAGE, centre = new int2(200 * 80 + 40, 260 * 80 + 40), radius = Sites.VILLAGE_R, route = 0, joinPoint = new int2(200 * 80 + 40, 150 * 80 + 40), padLevelY = 5220, biome = GenBiome.Forest };
                var s2 = new Site { id = 17, kind = Site.OUTPOST, centre = new int2(420 * 80 + 40, 140 * 80 + 40), radius = Sites.OUTPOST_R, route = 0, joinPoint = new int2(420 * 80 + 40, 150 * 80 + 40), padLevelY = 5220, biome = GenBiome.Forest };
                var net = RoadPlan.Build(inp, new[] { s, s2 });
                Assert.AreEqual(0, net.spursFailed);
                Assert.AreEqual(1, net.components, "the village is joined to the route");
                int climb = 0, river = 0; bool wasRiver = false; string where = "";
                foreach (var sg in net.segs.Where(q => q.kind == RoadPlan.SEG_SPUR))
                {
                    float len = math.distance(sg.a, sg.b);
                    for (float t = 0; t <= len; t += 20f)
                    {
                        float2 p = math.lerp(sg.a, sg.b, len > 0 ? t / len : 0);
                        int i = (int)(p.y / 80) * 512 + (int)(p.x / 80);
                        if (inp.rec[i].MoveBand >= 2) { climb++; where += $" ({(int)(p.x / 80)},{(int)(p.y / 80)})"; }
                        bool r = inp.waterClass[i] == Hydrology.RIVER;
                        if (r && !wasRiver) river++;
                        wasRiver = r;
                    }
                }
                if (gap) { Assert.AreEqual(0, climb, "the spur goes round through the gap; climb cells" + where); Assert.LessOrEqual(river, 2, "at most one ford (sampled per segment)"); Assert.GreaterOrEqual(river, 1, "the river lies between: one ford; spur " + string.Join(" ", net.segs.Where(q => q.kind == RoadPlan.SEG_SPUR).Select(q => $"({(int)(q.a.x / 80)},{(int)(q.a.y / 80)})"))); }
                else Assert.Greater(climb, 0, "negative control: no gap, the spur must climb");
                Debug.Log($"[271] ridge gap {gap}: spur km {net.spurKm:F2}, climb samples {climb}, ford entries {river}");
            }
        }

        // ------------------------------------------------------------------
        // The prototype on seeds 42 and 7 (Slow): table + maps + 150 m town views.
        // ------------------------------------------------------------------
        private sealed class Plan : IDisposable
        {
            public TerrainSpec off, on; public Offsets o; public WorldMap map; public SiteInput inp; public Site[] sites;
            public int[] plane; public Building[] all; public BuildingFootprint[] prints; public Towns.Stats st; public Sites.Stats sst;
            private GCHandle _h; public MapView view, bare;
            public Plan(uint seed)
            {
                off = TerrainSpec.SizeClass2(seed, 4);
                on = off; on.sitesOn = 1; on.townsOn = 1;
                o = Offsets.For(in off);
                map = SharedMaps.Get(off);
                inp = Sites.FromMap(map);
                sites = Sites.Plan(inp, out sst, true);
                plane = Towns.Build(inp, sites, out st, out all, out prints);
                _h = GCHandle.Alloc(plane, GCHandleType.Pinned);
                bare = map.View; bare.town = null;
                view = bare; view.town = (int*)_h.AddrOfPinnedObject();
            }
            public void Dispose() { if (_h.IsAllocated) _h.Free(); }
        }

        [Test, Category("Slow")]
        public void Prototype_Seeds42And7_Maps_TownViews()
        {
            Directory.CreateDirectory(LogDir); Directory.CreateDirectory(ShotDir);
            var rep = new StringBuilder("Task 271 PROTOTYPE (test-side, nothing in the world): paths from the route records + spurs, square + streets, buildings along them, waymarks.\n\n");
            rep.AppendLine("| seed | routes | path km (route / spur) | sites with a path entry | components | spurs failed | pruned nodes | cairns at junctions | signposts | river fords | lake crossings | path > 22 deg / > 30 deg | path in tree cells | buildings old -> new (frontage / ring) | ms |");
            rep.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
            var detail = new StringBuilder();
            var fails = new List<string>();
            foreach (uint seed in new[] { 42u, 7u })
            {
                using var p = new Plan(seed);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var net = RoadPlan.Build(p.inp, p.sites);
                long ms = sw.ElapsedMilliseconds;
                int n = p.inp.n, cv = p.inp.cellVoxels;
                var trees = TreeTable.DensityPlane(p.map.Record, n);
                // path metrics on 2 m samples
                int fords = 0, lakes = 0; float km22 = 0, km30 = 0, kmTree = 0, kmAll = 0;
                foreach (var sg in net.segs.Where(q => q.kind == RoadPlan.SEG_ROUTE || q.kind == RoadPlan.SEG_SPUR))
                {
                    float len = math.distance(sg.a, sg.b);
                    int steps = math.max(1, (int)(len / 20f));
                    int hPrev = int.MinValue; byte wPrev = Hydrology.DRY;
                    for (int i = 0; i <= steps; i++)
                    {
                        float2 q = math.lerp(sg.a, sg.b, i / (float)steps);
                        int cx = (int)(q.x / cv), cz = (int)(q.y / cv);
                        if (cx < 0 || cz < 0 || cx >= n || cz >= n) continue;
                        int ci = cz * n + cx;
                        byte w = p.inp.waterClass[ci];
                        if (w == Hydrology.RIVER && wPrev != Hydrology.RIVER) fords++;
                        if (w == Hydrology.LAKE && wPrev != Hydrology.LAKE) lakes++;
                        wPrev = w;
                        if (p.inp.rec[ci].IsSea) fails.Add($"seed {seed}: path on the sea at ({q.x:F0}, {q.y:F0})");
                        int h = p.inp.ground((int)q.x, (int)q.y);
                        if (i > 0)
                        {
                            float ds = len / steps * 0.1f, km = ds * 1e-3f;
                            double deg = math.degrees(math.atan(math.abs(h - hPrev) * 0.1 / ds));
                            kmAll += km; if (deg > 22) km22 += km; if (deg > 30) km30 += km;
                            if (trees[ci] > 0) kmTree += km;
                        }
                        hPrev = h;
                    }
                }
                int oldB = net.sites.Sum(L => L.oldPlaced), newB = net.sites.Sum(L => L.buildings.Count);
                int front = net.sites.Sum(L => L.frontage), ring = net.sites.Sum(L => L.ring);
                int connected = net.sites.Count(L => L.entries.Count > 0 || L.site.kind == Site.OUTPOST);
                rep.AppendLine(string.Format(CI, "| {0} | {1} | {2:F1} ({3:F1} / {4:F1}) | {5} of {6} | {7} | {8} | {9} | {10} | {11} | {12} | {13} | {14:F0} % / {15:F0} % | {16:F0} % | {17} -> {18} ({19} / {20}) | {21} |",
                    seed, p.inp.routeLines.Length, net.routeKm + net.spurKm, net.routeKm, net.spurKm, connected, p.sites.Length, net.components, net.spursFailed, net.prunedNodes,
                    $"{net.marks.Count(m => m.kind == RoadPlan.MARK_CAIRN)} ({net.marks.Count(m => m.kind == RoadPlan.MARK_CAIRN && m.site == -1)} route x route, {net.marks.Count(m => m.kind == RoadPlan.MARK_CAIRN && m.site == -2)} spur turn-offs)", net.marks.Count(m => m.kind == RoadPlan.MARK_SIGN), fords, lakes,
                    100 * km22 / math.max(kmAll, 1e-6f), 100 * km30 / math.max(kmAll, 1e-6f), 100 * kmTree / math.max(kmAll, 1e-6f), oldB, newB, front, ring, ms));
                detail.AppendLine($"seed {seed}: nodes {net.nodes} (route {net.routeNodes}), spur cells {net.spurCells}, in-area route links {net.areaLinks}");
                foreach (var L in net.sites)
                    detail.AppendLine(string.Format(CI, "  #{0} {1,-8} ({2}, {3}) r {4} m: entries {5}, main axis ({6},{7}) side ({8},{9}), square {10} m, buildings {11} of {12} (old {13}; frontage {14}, ring {15})",
                        L.site.id, Site.KindName(L.site.kind), L.site.centre.x, L.site.centre.y, L.site.radius / 10, L.entries.Count, L.mainAxis.x, L.mainAxis.y, L.sideAxis.x, L.sideAxis.y,
                        L.sq * 2 / 10, L.buildings.Count, L.wanted, L.oldPlaced, L.frontage, L.ring) + $"; dead-end arms trimmed {L.trimmed}; " + L.diag);
                // rules: no building on a street / square, inside the disc, no overlap
                foreach (var L in net.sites)
                {
                    var boxes = L.buildings.Select(b => BuildingKit.Footprint(in b)).ToList();
                    for (int a = 0; a < boxes.Count; a++)
                    {
                        var f = boxes[a]; var bx = new int4(f.min.x, f.min.z, f.max.x, f.max.z);
                        if (!RoadPlan.InsideDisc(bx, L.site.centre, L.site.radius)) fails.Add($"seed {seed} #{L.site.id}: building outside the disc");
                        foreach (var sg in net.segs.Where(q => q.kind >= RoadPlan.SEG_STREET))
                            if (RoadPlan.BoxSegDist(bx, sg.a, sg.b) < sg.hw) fails.Add($"seed {seed} #{L.site.id}: building on a street");
                        for (int b = a + 1; b < boxes.Count; b++)
                        { var g = boxes[b]; if (f.min.x < g.max.x && g.min.x < f.max.x && f.min.z < g.max.z && g.min.z < f.max.z) fails.Add($"seed {seed} #{L.site.id}: overlap"); }
                    }
                }
                // pictures
                WriteIsland(Path.Combine(ShotDir, $"island_{seed}_off.png"), p, null);
                WriteIsland(Path.Combine(ShotDir, $"island_{seed}_on.png"), p, net);
                var town = net.sites.FirstOrDefault(L => L.site.kind == Site.TOWN) ?? net.sites.FirstOrDefault();
                if (town != null)
                {
                    WriteTown(Path.Combine(ShotDir, $"town_{seed}_off.png"), p, town, null);
                    WriteTown(Path.Combine(ShotDir, $"town_{seed}_on.png"), p, town, net);
                }
                var vil = net.sites.FirstOrDefault(L => L.site.kind == Site.VILLAGE);
                if (vil != null && seed == 42u)
                {
                    WriteTown(Path.Combine(ShotDir, $"village_{seed}_off.png"), p, vil, null);
                    WriteTown(Path.Combine(ShotDir, $"village_{seed}_on.png"), p, vil, net);
                }
                // the junction / entry list for step 1's QA poses
                File.WriteAllLines(Path.Combine(LogDir, $"marks_{seed}.txt"), net.marks.Select(m => string.Format(CI, "{0} {1:F0} {2:F0} site {3}", m.kind == RoadPlan.MARK_CAIRN ? "cairn" : "signpost", m.p.x, m.p.y, m.site)));
            }
            string all = rep + "\n" + detail + (fails.Count > 0 ? "FAILURES:\n" + string.Join("\n", fails.Distinct().Take(60)) : "every rule holds\n");
            File.WriteAllText(Path.Combine(LogDir, "table.txt"), all);
            Debug.Log(all);
            Assert.IsEmpty(fails, string.Join("\n", fails.Distinct().Take(40)));
        }

        // ------------------------------------------------------------------
        // Pictures
        // ------------------------------------------------------------------
        private static readonly Color32 PathCol = new Color32(150, 70, 25, 255), StreetCol = new Color32(205, 180, 135, 255);

        /// The island, 2 px per 8 m cell, north up. OFF = today (route corridors cyan,
        /// sites, task 190's buildings); ON = the paths (brown, drawn ~4x wider than
        /// 3 m so they show), streets, the new buildings, cairns (white) and
        /// signposts (magenta); cairns white at a route x route junction, yellow at a spur turn-off.
        private static void WriteIsland(string path, Plan p, RoadPlan.Net net)
        {
            int n = p.inp.n, cv = p.inp.cellVoxels, S = 2, W = n * S;
            var rec = p.inp.rec;
            var px = new Color32[W * W];
            Color32[] band = { new Color32(214, 208, 190, 255), new Color32(178, 168, 148, 255), new Color32(130, 120, 105, 255), new Color32(90, 80, 72, 255) };
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                int i = z * n + x; var c = rec[i];
                Color32 col = c.IsSea || p.inp.h[i] <= 0 ? new Color32(26, 46, 89, 255) : p.inp.waterClass[i] != Hydrology.DRY ? new Color32(89, 153, 230, 255) : band[c.MoveBand];
                if (!c.IsSea && p.inp.h[i] > 0 && p.inp.waterClass[i] == Hydrology.DRY)
                {
                    if (c.IsEasy) col = Color32.Lerp(col, new Color32(70, 170, 80, 255), 0.45f);
                    if (c.IsFeature) col = Color32.Lerp(col, new Color32(200, 90, 200, 255), 0.6f);
                    if (net == null && c.IsRoute) col = Color32.Lerp(col, new Color32(0, 200, 230, 255), 0.6f);
                }
                for (int b = 0; b < S * S; b++) px[(z * S + b / S) * W + x * S + b % S] = col;
            }
            void Dot(float2 q, int r, Color32 col)
            {
                int cx = (int)(q.x / cv * S), cz = (int)(q.y / cv * S);
                for (int dz = -r; dz <= r; dz++) for (int dx = -r; dx <= r; dx++)
                {
                    int X = cx + dx, Z = cz + dz;
                    if (X >= 0 && Z >= 0 && X < W && Z < W && dx * dx + dz * dz <= r * r) px[Z * W + X] = col;
                }
            }
            foreach (var s in p.sites)
            {
                Color32 ring = s.kind == Site.TOWN ? new Color32(255, 140, 0, 255) : s.kind == Site.FRONTIER ? new Color32(230, 20, 20, 255) : s.kind == Site.VILLAGE ? new Color32(170, 230, 40, 255) : new Color32(255, 255, 255, 255);
                int rr = math.max(3, s.radius / cv * S);
                for (int a = 0; a < 720; a++)
                {
                    float an = a * math.PI / 360f;
                    Dot(new float2(s.centre.x, s.centre.y) + new float2(math.cos(an), math.sin(an)) * (rr * cv / (float)S), 0, ring);
                }
            }
            if (net != null)
                foreach (var sg in net.segs)
                {
                    float len = math.distance(sg.a, sg.b);
                    for (float t = 0; t <= len; t += cv / (float)S / 2)
                        Dot(math.lerp(sg.a, sg.b, len > 0 ? t / len : 0), sg.kind >= RoadPlan.SEG_STREET ? 0 : 1, sg.kind >= RoadPlan.SEG_STREET ? StreetCol : PathCol);
                }
            var prints = net == null ? p.prints : net.sites.SelectMany(L => L.buildings).Select(b => BuildingKit.Footprint(in b)).ToArray();
            foreach (var b in prints)
                for (int z = b.min.z * S / cv; z <= (b.max.z - 1) * S / cv; z++)
                for (int x = b.min.x * S / cv; x <= (b.max.x - 1) * S / cv; x++)
                    if (x >= 0 && z >= 0 && x < W && z < W) px[z * W + x] = new Color32(70, 35, 10, 255);
            if (net != null)
                foreach (var m in net.marks)
                {
                    Dot(m.p, 4, new Color32(0, 0, 0, 255));
                    Dot(m.p, 3, m.kind == RoadPlan.MARK_SIGN ? new Color32(255, 0, 200, 255) : m.site == -1 ? new Color32(255, 255, 255, 255) : new Color32(255, 230, 0, 255));
                }
            Save(path, px, W, W);
        }

        /// 150 m around a site at 0.25 m per pixel (600 px), north up. Ground: the
        /// flattened terrain (towns ON, today's disc + ring), hillshaded, coloured by
        /// biome; water blue. OFF: today's buildings. ON: path (brown, 3 m with a
        /// worn edge), square + streets (light), the new buildings, waymarks. Roofs:
        /// hall dark red, house brown, hut straw; the door wall black. Trees not drawn.
        private static void WriteTown(string path, Plan p, RoadPlan.SiteLayout L, RoadPlan.Net net)
        {
            const int T = 600, STEP = 5;   // 0.5 m samples, 2x2 px each
            var s = L.site;
            int ox = s.centre.x - 750, oz = s.centre.y - 750;
            int G = T / 2 + 2;
            var hgt = new int[G * G]; var wet = new bool[G * G]; var bio = new byte[G * G];
            for (int j = 0; j < G; j++)
            for (int i = 0; i < G; i++)
            {
                var c = ShapeField.Sample(in p.on, in p.view, in p.o, ox + i * STEP + 0.5f, oz + j * STEP + 0.5f, 1);
                hgt[j * G + i] = c.height; wet[j * G + i] = c.water > c.height; bio[j * G + i] = c.surfBiome;
            }
            var px = new Color32[T * T];
            var segs = net == null ? new List<RoadPlan.Seg>() : net.segs.Where(q => math.distance(RoadPlan.Closest(q.a, q.b, new float2(s.centre.x, s.centre.y)), new float2(s.centre.x, s.centre.y)) < 1200).ToList();
            var sq = new int4(s.centre.x - L.sq, s.centre.y - L.sq, s.centre.x + L.sq, s.centre.y + L.sq);
            for (int y = 0; y < T; y++)
            for (int x = 0; x < T; x++)
            {
                int i = x / 2, j = y / 2;
                float gx = (hgt[j * G + i + 1] - hgt[j * G + i]) / (float)STEP, gz = (hgt[(j + 1) * G + i] - hgt[j * G + i]) / (float)STEP;
                float shade = math.clamp(0.75f + 0.8f * (-gx * 0.6f + gz * 0.6f), 0.35f, 1.15f);
                byte b = bio[j * G + i];
                Color32 baseC = b == GenBiome.Desert ? new Color32(220, 200, 150, 255) : b == GenBiome.Snow ? new Color32(235, 238, 242, 255) : b == GenBiome.Savanna ? new Color32(200, 180, 100, 255)
                              : b == GenBiome.Badlands ? new Color32(190, 120, 80, 255) : b == GenBiome.Jungle ? new Color32(70, 130, 60, 255) : new Color32(100, 145, 75, 255);
                if (wet[j * G + i]) { baseC = new Color32(70, 130, 210, 255); shade = 1f; }
                float wx = ox + x * 2.5f, wz = oz + y * 2.5f;
                float2 q = new float2(wx, wz);
                if (net != null && !wet[j * G + i])
                {
                    bool onSq = L.sq > 0 && wx >= sq.x && wx < sq.z && wz >= sq.y && wz < sq.w;
                    float edge = 3f * noise.snoise(q / 40f);   // a worn edge, +-0.3 m
                    foreach (var sg in segs)
                    {
                        float d = RoadPlan.SegDist(in sg, q);
                        if (d <= sg.hw + (sg.kind == RoadPlan.SEG_STREET ? 0 : edge)) { baseC = sg.kind >= RoadPlan.SEG_STREET ? StreetCol : PathCol; break; }
                    }
                    if (onSq) baseC = StreetCol;
                }
                px[y * T + x] = new Color32((byte)math.min(255, baseC.r * shade), (byte)math.min(255, baseC.g * shade), (byte)math.min(255, baseC.b * shade), 255);
            }
            var blds = net == null ? p.all.Where(b => b.id == s.id).ToList() : L.buildings;
            foreach (var b in blds)
            {
                var f = BuildingKit.Footprint(in b);
                var fill = b.shape == BuildingKit.HALL ? new Color32(160, 40, 30, 255) : b.shape == BuildingKit.HOUSE ? new Color32(140, 90, 50, 255) : new Color32(215, 190, 110, 255);
                int2 fd = BuildingKit.FrontDir(b.rot);
                for (int z = f.min.z; z < f.max.z; z += 2)
                for (int x = f.min.x; x < f.max.x; x += 2)
                {
                    int i = (int)((x - ox) / 2.5f), j = (int)((z - oz) / 2.5f);
                    if (i < 0 || j < 0 || i >= T || j >= T) continue;
                    bool door = (fd.y < 0 && z < f.min.z + 6) || (fd.y > 0 && z >= f.max.z - 6) || (fd.x < 0 && x < f.min.x + 6) || (fd.x > 0 && x >= f.max.x - 6);
                    bool ridge = (b.rot & 1) == 0 ? math.abs(z - (f.min.z + f.max.z) / 2) < 3 : math.abs(x - (f.min.x + f.max.x) / 2) < 3;
                    px[j * T + i] = door ? new Color32(20, 15, 10, 255) : ridge ? new Color32((byte)(fill.r * 0.7f), (byte)(fill.g * 0.7f), (byte)(fill.b * 0.7f), 255) : fill;
                }
            }
            if (net != null)
                foreach (var m in net.marks)
                {
                    int cx = (int)((m.p.x - ox) / 2.5f), cz = (int)((m.p.y - oz) / 2.5f);
                    for (int dz = -5; dz <= 5; dz++) for (int dx = -5; dx <= 5; dx++)
                    {
                        int X = cx + dx, Z = cz + dz;
                        if (X < 0 || Z < 0 || X >= T || Z >= T || dx * dx + dz * dz > 25) continue;
                        px[Z * T + X] = dx * dx + dz * dz > 12 ? new Color32(0, 0, 0, 255) : m.kind == RoadPlan.MARK_CAIRN ? new Color32(150, 150, 150, 255) : new Color32(255, 0, 200, 255);
                    }
                }
            Save(path, px, T, T);
        }

        private static void Save(string path, Color32[] px, int w, int h)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.SetPixels32(px); tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }
    }
}
