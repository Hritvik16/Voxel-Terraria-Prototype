// Assets/TerrainGen/Tests/RoadTests.cs
//
// Task 271b (`-roads 1`, default OFF): the paths in the generator (TerrainGen.Roads).
//   Off_ByteIdentical_SectionInert: -towns 0 with the road plane in the view = TownTests'
//     FNV pins; towns ON + roads OFF with the road plane = with the plain town plane (the
//     section shifts the site / building offsets and nothing reads differently); roads ON
//     changes no column off the path (Roads.Hit == 0), on a band either side of every piece.
//   CentreLine_SteepRiverSoil: every 1 m along every centre line (seeds 42 and 7):
//     a path column's top is the biome's soil (rock on a > 0.3 m voxel step, DetailField.SHEER_STEP)
//     and 0.1 m lower (dry); a column over
//     30 deg (the 6 m slope, as the rules measure it) carries no path material (seed 42
//     has some: the steep slot wins); a column under water (the river crossings) is the
//     OFF column byte for byte (no path under water). -> Logs/TerrainGen/roads271b/.
// The ridge + river spur rules are RoadPlanTests.Spur_Adversarial_RidgeGap_RiverFord.
// Task 271c (step 2, the same flag): W builds the world's road plane (the street layout's
// buildings + paths, streets, lanes, squares). Streets_Gravel_Joins_Buildings (seeds 42, 7):
//   buildings per settlement OFF (ring rule) vs ON (street frontage), every building box off
//   every road surface, street / square columns = gravel on the pad (no dip), every path end
//   on a disc edge reaches the gravel without a gap (and the join angle) -> roads271c/.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace TerrainGen.Tests
{
    public unsafe class RoadTests
    {
        private static string LogDir => Path.Combine(Directory.GetCurrentDirectory(), "Logs", "TerrainGen", "roads271b");

        private sealed class W : IDisposable
        {
            public TerrainSpec off, towns, roads; public Offsets o; public WorldMap map; public SiteInput inp; public Site[] sites;
            public int[] plane, rplane; public RoadPlan.Net net; public Roads.Stats st; public Crossings.Stats cst; public long ms;
            private GCHandle _h, _hr;
            public MapView tview, rview;
            public W(uint seed)
            {
                off = TerrainSpec.SizeClass2(seed, 4);
                towns = off; towns.sitesOn = 1; towns.townsOn = 1;
                roads = towns; roads.roadsOn = 1;
                o = Offsets.For(in off);
                map = SharedMaps.Get(off);
                inp = Sites.FromMap(map);
                sites = Sites.Plan(inp, out _, true);
                plane = Towns.Build(inp, sites, out _, out _, out _);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                net = RoadPlan.Build(inp, sites, true);   // task 271c: the world's plane (WorldMap.WithRoads)
                var given = net.sites.Select(L => L.buildings).ToList();
                rplane = Roads.Append(Towns.Build(inp, sites, out _, out _, out _, given), net, off.mapCells * off.mapCellVoxels, out st);
                rplane = Crossings.Build(in roads, map.View, rplane, net, out cst);   // task 275: the section reads as before
                ms = sw.ElapsedMilliseconds;
                _h = GCHandle.Alloc(plane, GCHandleType.Pinned);
                _hr = GCHandle.Alloc(rplane, GCHandleType.Pinned);
                tview = map.View; tview.town = (int*)_h.AddrOfPinnedObject();
                rview = map.View; rview.town = (int*)_hr.AddrOfPinnedObject();
            }
            public int* R => rview.town;
            public int Pieces => rplane[Towns.HDR];
            public int4 Piece(int i) { int b = rplane[Towns.HDR + 1] + i * Roads.SEG_INTS; return new int4(rplane[b], rplane[b + 1], rplane[b + 2], rplane[b + 3]); }
            public int Kind(int i) => rplane[rplane[Towns.HDR + 1] + i * Roads.SEG_INTS + 4];
            public void Dispose() { if (_h.IsAllocated) _h.Free(); if (_hr.IsAllocated) _hr.Free(); }
        }

        private static void ColHash(ref uint h, in ColumnSample c)
        {
            foreach (int v in new[] { c.height, c.water, c.cover, c.mrSlot, c.mrSoil, c.mrSub, c.surfBiome, c.riverFloor, c.open1Lo, c.open3Hi, c.stampMat })
                h = (h ^ (uint)v) * 16777619u;
        }

        private static uint Col(in TerrainSpec spec, in MapView view, in Offsets o, int x, int z)
        {
            var c = ShapeField.Sample(in spec, in view, in o, x + 0.5f, z + 0.5f, 1);
            uint h = 2166136261u; ColHash(ref h, in c);
            float st = ShapeField.MaxStep(in spec, in view, in o, x + 0.5f, z + 0.5f, 1, c.height);
            var cd = DetailField.PrepareColumn(in spec, in o, x, z);
            h = (h ^ DetailField.TopMaterial(in spec, in c, st, in o, x, z)) * 16777619u;
            for (int d = 0; d < 24; d++) h = (h ^ DetailField.Material(in spec, in o, in c, in cd, st, x, c.height - d, z)) * 16777619u;
            return h;
        }

        // TownTests' pins (task 188a's -matvariant 1 arm, before the landform signatures) and its pin hash.
        private const uint PIN_42 = 0x6f6c8910u, PIN_7 = 0xeaaad676u;

        private static uint PinHash(in TerrainSpec spec, WorldMap map, in MapView view)
        {
            var o = Offsets.For(in spec);
            var rng = new Unity.Mathematics.Random(0x188a);
            int n = spec.mapCells, cv = spec.mapCellVoxels, cols = 0, guard = 0;
            uint h = 2166136261u;
            void Mix(int v) { h = (h ^ (uint)v) * 16777619u; }
            while (cols < 600 && guard++ < 60000)
            {
                int cx = rng.NextInt(2, n - 2), cz = rng.NextInt(2, n - 2);
                int x = cx * cv + rng.NextInt(cv), z = cz * cv + rng.NextInt(cv);
                if (map.Height[cz * n + cx] <= 0f) continue;
                var c = ShapeField.Sample(in spec, in view, in o, x + 0.5f, z + 0.5f, 1);
                float st = ShapeField.MaxStep(in spec, in view, in o, x + 0.5f, z + 0.5f, 1, c.height);
                var cd = DetailField.PrepareColumn(in spec, in o, x, z);
                Mix(c.height); Mix(c.mrSlot); Mix(c.cover); Mix(c.mrSoil); Mix(c.mrSub); Mix(c.surfBiome);
                Mix(DetailField.TopMaterial(in spec, in c, st, in o, x, z));
                for (int d = 0; d < 48; d++) Mix(DetailField.Material(in spec, in o, in c, in cd, st, x, c.height - d, z));
                cols++;
            }
            return h;
        }

        [TestCase(42u), TestCase(7u), Category("Slow")]   // one seed per case (< 25 s each, task 263)
        public void Off_ByteIdentical_SectionInert(uint seed)
        {
            var log = new StringBuilder("Task 271b OFF byte-identical + locality\n");
            {
                using var w = new W(seed);
                Assert.IsFalse(w.off.Roads, "the default stays OFF");
                Assert.IsTrue(Roads.Has(w.rplane) && !Roads.Has(w.plane));
                Assert.Greater(w.Pieces, 100, $"seed {seed}: a network");
                // (1) -towns 0 with the road plane in the view == TownTests' pin
                var off1 = w.off; off1.matVariantOn = 1; off1.landSigOff = 1;
                var rv1 = off1; rv1.roadsOn = 1;   // roadsOn without the towns is not in force
                uint pin = PinHash(in off1, w.map, in w.rview), pinR = PinHash(in rv1, w.map, in w.rview);
                Assert.AreEqual(seed == 42u ? PIN_42 : PIN_7, pin, $"seed {seed}: -towns 0 with the road plane == before");
                Assert.AreEqual(pin, pinR, $"seed {seed}: roadsOn without the towns changed something");
                // (2) towns ON, roads OFF: the road plane reads as the town plane (random columns + every site's disc / ring)
                var t1 = w.towns; t1.matVariantOn = 1; t1.landSigOff = 1;
                Assert.AreEqual(PinHash(in t1, w.map, in w.tview), PinHash(in t1, w.map, in w.rview), $"seed {seed}: the road section moved a town read");
                uint hT = 2166136261u, hR = 2166136261u; int siteCols = 0;
                foreach (var s in w.sites)
                {
                    int reach = s.radius + s.radius / 2 + 80;
                    for (int dz = -reach; dz <= reach; dz += 80) for (int dx = -reach; dx <= reach; dx += 80)
                    {
                        int x = s.centre.x + dx, z = s.centre.y + dz;
                        hT = (hT ^ Col(in w.towns, in w.tview, in w.o, x, z)) * 16777619u;
                        hR = (hR ^ Col(in w.towns, in w.rview, in w.o, x, z)) * 16777619u;
                        siteCols++;
                    }
                }
                Assert.AreEqual(hT, hR, $"seed {seed}: a site column differs with the road section (roads OFF)");
                // (3) roads ON: a band +-6 m across every 8th piece; off the path (Hit 0) == OFF, on it counted
                int offPath = 0, onPath = 0, changed = 0;
                for (int i = 0; i < w.Pieces; i += 8)
                {
                    int4 p = w.Piece(i);
                    float2 a = new float2(p.x, p.y), b = new float2(p.z, p.w), d = b - a;
                    float len = math.length(d);
                    if (len < 1f) continue;
                    float2 u = d / len, nrm = new float2(-u.y, u.x);
                    for (int k = -60; k <= 60; k += 3)
                    {
                        float2 q = a + 0.5f * d + nrm * k;
                        int x = (int)math.floor(q.x), z = (int)math.floor(q.y);
                        uint ha = Col(in w.towns, in w.tview, in w.o, x, z), hb = Col(in w.roads, in w.rview, in w.o, x, z);
                        if (Roads.Hit(w.R, w.roads.seed, x, z) == 0)
                        {
                            offPath++;
                            if (ha != hb) Assert.Fail($"seed {seed} ({x}, {z}): roads ON changed a column off the path");
                        }
                        else { onPath++; if (ha != hb) changed++; }
                    }
                }
                Assert.Greater(changed, 0, $"seed {seed}: the path changed nothing");
                log.AppendLine($"seed {seed}: pin 0x{pin:x8} (= TownTests'); towns-on pin + {siteCols} site columns equal with the section; " +
                               $"{offPath} off-path columns ON == OFF; {onPath} on the path ({changed} changed). {w.st.Line()}; plan {w.ms} ms");
            }
            Directory.CreateDirectory(LogDir);
            File.WriteAllText(Path.Combine(LogDir, $"off_identical_{seed}.txt"), log.ToString());
            Debug.Log(log.ToString());
        }

        // ------------------------------------------------------------------
        // Report (REPORTS=1): seed 42's picture poses for the -roads 0 / 1 launch, "name|eye|target"
        // in metres (run-look-review's -wsfixed). The camera stands on the +z side (the sun is
        // there at -tod 12: GroundRules.SUN_Z), so it looks -z with the sun behind it.
        // ------------------------------------------------------------------
        [Test, Category("Slow")]
        public void Poses_Seed42_Report()
        {
            ReportOnly.Require();
            using var w = new W(42u);
            int n = w.off.mapCells, cv = w.off.mapCellVoxels;
            var dens = TreeTable.DensityPlane(w.map.Record, n);
            float G(int x, int z) => ShapeField.Sample(in w.roads, in w.rview, in w.o, x + 0.5f, z + 0.5f, 1).height;
            string V(float3 v) => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F1},{1:F1},{2:F1}", v.x, v.y, v.z);
            string Pose(string name, int2 eye, float up, int2 tgt, float tUp)
                => $"{name}|{V(new float3(eye.x, G(eye.x, eye.y) + up * 10f, eye.y) / 10f)}|{V(new float3(tgt.x, G(tgt.x, tgt.y) + tUp * 10f, tgt.y) / 10f)}";
            var poses = new List<string>();
            var why = new StringBuilder();
            // forest: a SPUR piece (route corridors carry no trees: TreeTable.CellValue) running mostly along z, the most
            // tree density in the 3 x 3 map cells round its middle. ford: the first river column under water on a piece
            // running mostly along z (else any piece), every 2 m along it.
            int2 forest = default, ford = default; int fBest = -1; int2 fordDir = default, forestDir = default; float fordZ = -1f;
            int2 Way(float2 u) => u.y > 0 ? new int2((int)math.round(u.x * 100), (int)math.round(u.y * 100)) : new int2((int)math.round(-u.x * 100), (int)math.round(-u.y * 100));   // +z way, per 10 m
            for (int i = 0; i < w.Pieces; i++)
            {
                int4 p = w.Piece(i);
                float2 d = new float2(p.z - p.x, p.w - p.y);
                if (math.length(d) < 60f) continue;
                float2 u = math.normalize(d);
                if (math.abs(u.y) > fordZ)
                    for (int t = 0; t <= 8; t++)
                    {
                        int2 q = new int2(p.x + (p.z - p.x) * t / 8, p.y + (p.w - p.y) * t / 8);
                        var Q = ShapeField.Sample(in w.towns, in w.tview, in w.o, q.x + 0.5f, q.y + 0.5f, 1);
                        if (Q.water != ColumnSample.NO_WATER_Y && Q.water >= Q.height && Q.height > w.off.seaLevelY)
                        { ford = q; fordDir = Way(u); fordZ = math.abs(u.y); break; }
                    }
                if (w.Kind(i) != RoadPlan.SEG_SPUR || math.abs(u.y) < 0.8f) continue;
                int2 m = new int2((p.x + p.z) >> 1, (p.y + p.w) >> 1);
                var A = ShapeField.Sample(in w.towns, in w.tview, in w.o, m.x + 0.5f, m.y + 0.5f, 1);
                if (!Roads.Plain(in w.towns, in A)) continue;
                int cx = m.x / cv, cz = m.y / cv, sum = 0;
                for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++)
                {
                    int x = math.clamp(cx + dx, 0, n - 1), z = math.clamp(cz + dz, 0, n - 1);
                    sum += dens[z * n + x];
                }
                if (sum > fBest) { fBest = sum; forest = m; forestDir = Way(u); }
            }
            bool haveFord = fordZ >= 0f;
            why.AppendLine($"ford: {ford} (piece |dir z| {fordZ:F2})");
            why.AppendLine($"forest: {forest} tree density (3x3 cells) {fBest}");
            poses.Add(Pose("path_forest", forest + forestDir * 2, 1.7f, forest - forestDir * 2, 1.0f));   // 20 m behind, looking 20 m ahead
            if (haveFord) poses.Add(Pose("path_ford", ford + fordDir * 2, 1.7f, ford - fordDir, 0.5f));
            // town entry: the piece end on a town's disc edge most on its +z side; the town from 25 m outside
            int town = Array.FindIndex(w.sites, s => s.kind == Site.TOWN);
            Assert.GreaterOrEqual(town, 0);
            var T = w.sites[town];
            int2 entry = default; float bestZ = -2f;
            for (int i = 0; i < w.Pieces; i++)
            {
                int4 p = w.Piece(i);
                foreach (var e in new[] { p.xy, p.zw })
                {
                    float2 r = new float2(e - T.centre);
                    float len = math.length(r);
                    if (math.abs(len - T.radius) > 3f) continue;
                    float zz = r.y / len;
                    if (zz > bestZ) { bestZ = zz; entry = e; }
                }
            }
            if (bestZ > -2f)
            {
                float2 outw = math.normalize(new float2(entry - T.centre));
                int2 eye = entry + new int2((int)math.round(outw.x * 250), (int)math.round(outw.y * 250));
                poses.Add(Pose("town_entry", eye, 1.7f, T.centre, 3f));
                why.AppendLine($"town #{T.id} centre {T.centre} r {T.radius}: entry {entry} (outward z {bestZ:F2})");
            }
            poses.Add($"town_overhead|{V(new float3(T.centre.x, T.padLevelY + 1000, T.centre.y + 1000) / 10f)}|{V(new float3(T.centre.x, T.padLevelY, T.centre.y) / 10f)}");
            Directory.CreateDirectory(LogDir);
            File.WriteAllText(Path.Combine(LogDir, "poses_42.txt"), string.Join(";", poses));
            File.WriteAllText(Path.Combine(LogDir, "poses_42_why.txt"), why.ToString() + string.Join("\n", poses));
            Debug.Log(why.ToString() + string.Join("\n", poses));
        }

        /// The 6 m slope GroundRules.Inputs measures (texel 1).
        private static float Slope(in MapView view, in Offsets o, float2 p)
        {
            int oct = math.min(Cover.COVER_OCTAVES, ShapeField.OctavesFor(1));
            float hE = Cover.SmoothHeight(in view, in o, p + new float2(Cover.COVER_SPAN, 0f), oct);
            float hW = Cover.SmoothHeight(in view, in o, p - new float2(Cover.COVER_SPAN, 0f), oct);
            float hN = Cover.SmoothHeight(in view, in o, p + new float2(0f, Cover.COVER_SPAN), oct);
            float hS = Cover.SmoothHeight(in view, in o, p - new float2(0f, Cover.COVER_SPAN), oct);
            float gx = (hE - hW) * (0.5f / Cover.COVER_SPAN), gz = (hN - hS) * (0.5f / Cover.COVER_SPAN);
            return math.degrees(math.atan(math.sqrt(gx * gx + gz * gz)));
        }

        [Test, Category("Slow")]
        public void CentreLine_SteepRiverSoil()
        {
            var log = new StringBuilder("Task 271b centre lines: path soil, steep wins, no path under water\n");
            foreach (uint seed in new[] { 42u, 7u })
            {
                using var w = new W(seed);
                int pts = 0, path = 0, sheer = 0, steep = 0, steepSame = 0, wet = 0, sea = 0, other = 0, dipped = 0, joinGravel = 0;
                var fails = new List<string>();
                for (int i = 0; i < w.Pieces; i++)
                {
                    if ((w.Kind(i) & 255) > RoadPlan.SEG_SPUR) continue;   // the paths (streets / lanes / squares: task 271c's test)
                    int4 p = w.Piece(i);
                    int2 a = p.xy, b = p.zw;
                    int n = math.max(1, math.max(math.abs(b.x - a.x), math.abs(b.y - a.y)) / 10);
                    for (int j = 0; j < n; j++)   // the piece's end is the next piece's start
                    {
                        int x = a.x + (b.x - a.x) * j / n, z = a.y + (b.y - a.y) * j / n;
                        pts++;
                        var A = ShapeField.Sample(in w.towns, in w.tview, in w.o, x + 0.5f, z + 0.5f, 1);
                        var B = ShapeField.Sample(in w.roads, in w.rview, in w.o, x + 0.5f, z + 0.5f, 1);
                        bool under = A.water != ColumnSample.NO_WATER_Y && A.water >= A.height;
                        if (under || A.height <= w.off.seaLevelY)
                        {
                            if (under) wet++; else sea++;
                            if (Col(in w.towns, in w.tview, in w.o, x, z) != Col(in w.roads, in w.rview, in w.o, x, z))
                                fails.Add($"({x}, {z}) under water / sea: ON != OFF");
                            if (GroundRules.IsPath(B.mrSlot)) fails.Add($"({x}, {z}) under water: path bit");
                            continue;
                        }
                        if (!Roads.Plain(in w.towns, in A)) { other++; continue; }
                        if (Roads.Hit(w.R, w.roads.seed, x, z) == Roads.HIT_GRAVEL) { joinGravel++; continue; }   // task 271c: a lane / street end covers the path's end
                        float slope = Slope(in w.rview, in w.o, new float2(x + 0.5f, z + 0.5f));
                        int slot = GroundRules.Slot(B.mrSlot);
                        if (slope > Cover.STEEP_DEG || slot == GroundRules.Steep || slot == GroundRules.Bare)
                        {
                            if (slope > Cover.STEEP_DEG) steep++;
                            if (GroundRules.IsPath(B.mrSlot)) fails.Add($"({x}, {z}) slope {slope:F1} deg slot {slot}: path material");
                            float sa = ShapeField.MaxStep(in w.towns, in w.tview, in w.o, x + 0.5f, z + 0.5f, 1, A.height);
                            float sb = ShapeField.MaxStep(in w.roads, in w.rview, in w.o, x + 0.5f, z + 0.5f, 1, B.height);
                            if (DetailField.TopMaterial(in w.towns, in A, sa, in w.o, x, z) == DetailField.TopMaterial(in w.roads, in B, sb, in w.o, x, z)) steepSame++;
                            continue;
                        }
                        if (!GroundRules.IsPath(B.mrSlot)) { fails.Add($"({x}, {z}) a plain {slope:F1} deg centre column without the path"); continue; }
                        path++;
                        int hit = Roads.Hit(w.R, w.roads.seed, x, z);
                        bool wetNear = A.water != ColumnSample.NO_WATER_Y && A.water >= A.height - Roads.DIP;
                        int want = hit == 2 && !wetNear ? A.height - Roads.DIP : A.height;
                        if (B.height != want) fails.Add($"({x}, {z}) height {B.height}, want {want} (natural {A.height}, hit {hit})");
                        if (B.height < A.height) dipped++;
                        float st = ShapeField.MaxStep(in w.roads, in w.rview, in w.o, x + 0.5f, z + 0.5f, 1, B.height);
                        if (st > DetailField.SHEER_STEP) { sheer++; continue; }   // a > 0.3 m step shows its rock (the steep rule at voxel scale)
                        byte top = DetailField.TopMaterial(in w.roads, in B, st, in w.o, x, z);
                        if (top != GroundRules.Soil(B.surfBiome)) fails.Add($"({x}, {z}) top {top} != soil {GroundRules.Soil(B.surfBiome)} of biome {B.surfBiome}");
                    }
                }
                string line = $"seed {seed}: {pts} centre points: {path} path ({dipped} 0.1 m lower; {sheer} on a > 0.3 m step show rock, the rest soil), {steep} over 30 deg (no path; {steepSame} keep the OFF top), " +
                              $"{wet} under water (= OFF), {sea} sea, {other} stamp / ledge / opening, {joinGravel} under a lane / street end (gravel); fails {fails.Count}";
                log.AppendLine(line);
                foreach (var f in fails.Take(20)) log.AppendLine("  " + f);
                Assert.IsEmpty(fails, line + "\n" + string.Join("\n", fails.Take(10)));
                Assert.Greater(path, pts / 2, line);
                if (seed == 42u) { Assert.Greater(steep, 0, "seed 42 has steep path (the adversarial case): " + line); Assert.Greater(wet, 0, "seed 42 crosses rivers: " + line); }
            }
            Directory.CreateDirectory(LogDir);
            File.WriteAllText(Path.Combine(LogDir, "centre_lines.txt"), log.ToString());
            Debug.Log(log.ToString());
        }

        // ------------------------------------------------------------------
        // Task 271c: square + streets + buildings along them.
        // ------------------------------------------------------------------
        private static string KindName(byte k) => k == Site.TOWN ? "town" : k == Site.FRONTIER ? "frontier" : k == Site.VILLAGE ? "village" : "outpost";

        [TestCase(42u), TestCase(7u), Category("Slow")]
        public void Streets_Gravel_Joins_Buildings(uint seed)
        {
            var log = new StringBuilder($"Task 271c square + streets (seed {seed})\n");
            using var w = new W(seed);
            var fails = new List<string>();
            int rp2 = w.rplane[2], rp3 = w.rplane[3];
            // ---- buildings per settlement, OFF (ring rule, the plain plane) vs ON ----
            log.AppendLine("site | kind | program | OFF | ON (street frontage + ring rule) | hall on the square");
            int sumOff = 0, sumOn = 0;
            for (int k = 0; k < w.sites.Length; k++)
            {
                var L = w.net.sites[k];
                int offN = w.plane[w.plane[2] + k * Towns.SITE_INTS + 6], onN = w.rplane[rp2 + k * Towns.SITE_INTS + 6];
                Assert.AreEqual(L.buildings.Count, onN, "the plane holds the layout's buildings");
                sumOff += offN; sumOn += onN;
                bool hallOk = true;
                if (L.site.kind == Site.TOWN || L.site.kind == Site.FRONTIER)
                {
                    var hall = L.buildings.Where(b => b.shape == BuildingKit.HALL).ToList();
                    hallOk = hall.Count == 1;
                    if (hallOk)
                    {
                        var f = BuildingKit.Footprint(hall[0]);
                        int2 c = L.site.centre; int q = L.sq;
                        // the hall's box touches one side of the square (its front on the square's edge line)
                        bool touches = (f.max.x == c.x - q || f.min.x == c.x + q) && f.max.z > c.y - q && f.min.z < c.y + q
                                    || (f.max.z == c.y - q || f.min.z == c.y + q) && f.max.x > c.x - q && f.min.x < c.x + q;
                        hallOk = touches;
                    }
                    if (!hallOk) fails.Add($"site #{L.site.id}: no hall on the square");
                }
                log.AppendLine($"#{L.site.id} | {KindName(L.site.kind)} | {L.wanted} | {offN} | {onN} ({L.frontage} + {L.ring}) | {(L.site.kind == Site.TOWN || L.site.kind == Site.FRONTIER ? (hallOk ? "yes" : "NO") : "-")}");
            }
            log.AppendLine($"total OFF {sumOff}, ON {sumOn}");
            Assert.GreaterOrEqual(sumOn, sumOff, "the streets place fewer buildings than the rings");

            fixed (int* R = w.rplane)
            {
                // ---- every building box off every road surface ----
                int nb = w.rplane[1], bCols = 0;
                for (int b = 0; b < nb; b++)
                {
                    int f = rp3 + b * Towns.BLD_INTS;
                    int x0 = w.rplane[f + 1], z0 = w.rplane[f + 3], x1 = w.rplane[f + 5], z1 = w.rplane[f + 6];
                    for (int z = z0; z < z1; z += 2) for (int x = x0; x < x1; x += 2)
                    {
                        bCols++;
                        int h = Roads.Hit(R, w.roads.seed, x, z);
                        if (h != Roads.HIT_NONE) { fails.Add($"building {b} column ({x}, {z}) on a road surface ({h})"); break; }
                    }
                }
                log.AppendLine($"{nb} buildings, {bCols} footprint columns (2 voxel grid): none on a road surface");

                // ---- street / lane / square columns: gravel on the pad, no dip ----
                int gravel = 0, sheer = 0, other = 0;
                void Check(int x, int z)
                {
                    var A = ShapeField.Sample(in w.towns, in w.tview, in w.o, x + 0.5f, z + 0.5f, 1);
                    var B = ShapeField.Sample(in w.roads, in w.rview, in w.o, x + 0.5f, z + 0.5f, 1);
                    if (!Roads.Plain(in w.towns, in A)) { other++; return; }
                    if (B.height != A.height) { fails.Add($"({x}, {z}) street height {B.height} != OFF {A.height}"); return; }
                    if (!GroundRules.IsStreet(B.mrSlot)) { fails.Add($"({x}, {z}) street column without the street bit (slot {GroundRules.Slot(B.mrSlot)})"); return; }
                    float st = ShapeField.MaxStep(in w.roads, in w.rview, in w.o, x + 0.5f, z + 0.5f, 1, B.height);
                    if (st > DetailField.SHEER_STEP) { sheer++; return; }
                    byte top = DetailField.TopMaterial(in w.roads, in B, st, in w.o, x, z);
                    if (top != GenMat.Gravel) fails.Add($"({x}, {z}) street top {top} != gravel"); else gravel++;
                }
                foreach (var L in w.net.sites)
                {
                    if (L.site.kind == Site.OUTPOST) continue;
                    int2 c = L.site.centre;
                    long r2 = (long)(L.site.radius - 10) * (L.site.radius - 10);
                    for (int z = c.y - L.sq + 4; z < c.y + L.sq - 4; z += 8) for (int x = c.x - L.sq + 4; x < c.x + L.sq - 4; x += 8) Check(x, z);
                    foreach (var sg in w.net.segs)
                    {
                        if (sg.kind < RoadPlan.SEG_STREET || math.distancesq(sg.a, (float2)c) > (float)L.site.radius * L.site.radius * 1.01f) continue;
                        int n = math.max(1, (int)(math.distance(sg.a, sg.b) / 10f));
                        for (int j = 0; j <= n; j++)
                        {
                            float2 q = math.lerp(sg.a, sg.b, j / (float)n);
                            int x = (int)math.floor(q.x), z = (int)math.floor(q.y);
                            long dx = x - c.x, dz = z - c.y;
                            if (dx * dx + dz * dz > r2) continue;   // inside the disc (the pad), 1 m off its edge
                            Check(x, z);
                        }
                    }
                }
                log.AppendLine($"street / lane / square columns in the discs: {gravel} gravel at the pad height, {sheer} on a > 0.3 m step, {other} not plain land");
                Assert.Greater(gravel, 1000, "gravel columns");

                // ---- joins: every path end on a disc edge reaches the gravel ----
                int stubs = 0, joins = 0, gaps = 0, viaLane = 0, direct = 0, viaConn = 0, steepAngle = 0; float maxAng = 0f;
                var angles = new List<float>();
                var wide = new List<string>();
                foreach (var L in w.net.sites)
                {
                    if (L.site.kind == Site.OUTPOST) continue;
                    float2 c = new float2(L.site.centre.x, L.site.centre.y);
                    var lanes = w.net.segs.Where(q => q.kind == RoadPlan.SEG_LANE).ToList();
                    var streets = w.net.segs.Where(q => q.kind == RoadPlan.SEG_STREET && math.distance(Closest(q, c), c) < L.site.radius).ToList();
                    foreach (var sg in w.net.segs)
                    {
                        if (sg.kind > RoadPlan.SEG_SPUR) continue;
                        // (a < 1 m leftover where Clip cut a spur's cell-centre end at the edge has no direction;
                        // the path piece it hangs on ends within 1 m and is walked itself)
                        if (math.distance(sg.a, sg.b) < 10f) { if (math.abs(math.distance(sg.a, c) - L.site.radius) <= 2f) stubs++; continue; }
                        foreach (var (e, other2) in new[] { (sg.a, sg.b), (sg.b, sg.a) })
                        {
                            if (math.abs(math.distance(e, c) - L.site.radius) > 2f) continue;
                            joins++;
                            float2 inw = math.normalizesafe(e - other2);   // the path's way into the town
                            // the walk: the path's last 10 m, then the lane (or connector + lane) or straight to the street
                            var walk = new List<float2> { e - inw * math.min(100f, math.distance(e, other2)), e };
                            float2 cur = e;
                            var conn = lanes.FirstOrDefault(q => math.distance(q.a, cur) < 1f && math.distance(q.b, c) > L.site.radius - 2f && math.distance(q.b, cur) > 1f);
                            if (conn.hw > 0 && math.abs(math.distance(conn.b, c) - L.site.radius) < 2f) { cur = conn.b; walk.Add(cur); viaConn++; }
                            var lane = lanes.FirstOrDefault(q => math.distance(q.a, cur) < 1f && math.abs(math.distance(q.b, c) - L.site.radius) >= 2f);
                            float2 next, outDir;
                            if (lane.hw > 0) { next = lane.b; viaLane++; outDir = math.normalizesafe(next - cur); }
                            else
                            {
                                next = cur; float bd = float.MaxValue; outDir = default;
                                foreach (var st in streets) { var q = Closest(st, cur); float d = math.distance(q, cur); if (d < bd) { bd = d; next = q; outDir = math.normalizesafe(st.a - st.b); } }
                                direct++;   // (the turn: onto the street, toward its square end)
                            }
                            walk.Add(next);
                            float ang = math.lengthsq(outDir) > 0 ? math.degrees(math.acos(math.clamp(math.dot(inw, outDir), -1f, 1f))) : 0f;
                            angles.Add(ang); maxAng = math.max(maxAng, ang); if (ang > 45f) steepAngle++;
                            if (ang > 45f) wide.Add($"  wide join site #{L.site.id} ({KindName(L.site.kind)}) end {e} from {other2} (piece {math.distance(e, other2) / 10f:F0} m, kind {sg.kind}): " +
                                                    $"{(lane.hw > 0 ? "lane" : "street end")} -> {next}, turn {ang:F0} deg; end at {math.degrees(math.atan2(e.y - c.y, e.x - c.x)):F0} deg round the centre");
                            // every 0.2 m along the walk is on a road surface (Hit != 0)
                            bool gap = false;
                            for (int q = 0; q + 1 < walk.Count && !gap; q++)
                            {
                                int n = math.max(1, (int)(math.distance(walk[q], walk[q + 1]) / 2f));
                                for (int j = 0; j <= n; j++)
                                {
                                    float2 pt = math.lerp(walk[q], walk[q + 1], j / (float)n);
                                    if (Roads.Hit(R, w.roads.seed, (int)math.floor(pt.x), (int)math.floor(pt.y)) == Roads.HIT_NONE)
                                    { gap = true; fails.Add($"site #{L.site.id}: gap at ({pt.x:F0}, {pt.y:F0}) on the walk from the path end {e} into the town"); break; }
                                }
                            }
                            if (gap) gaps++;
                            // the walk ends on gravel
                            if (Roads.Hit(R, w.roads.seed, (int)math.floor(next.x), (int)math.floor(next.y)) != Roads.HIT_GRAVEL) fails.Add($"site #{L.site.id}: the walk from {e} ends off the gravel at {next}");
                        }
                    }
                }
                angles.Sort();
                string angLine = angles.Count > 0 ? $"turn angle path -> lane / street median {angles[angles.Count / 2]:F0} deg, max {maxAng:F0} deg, {steepAngle} over 45 deg" : "no joins";
                log.AppendLine($"joins: {joins} path ends on a disc edge ({stubs} < 1 m leftover pieces skipped): {viaLane} by a lane, {direct} straight onto a street end, {viaConn} through a connector; gaps {gaps}; {angLine}");
                foreach (var x in wide) log.AppendLine(x);
                Assert.Greater(joins, 4, "path ends on the disc edges");
            }
            log.AppendLine(w.st.Line());
            log.AppendLine("per site: " + Roads.SiteLine(w.net));
            foreach (var f in fails.Take(20)) log.AppendLine("  FAIL " + f);
            Directory.CreateDirectory(LogDir271c);
            File.WriteAllText(Path.Combine(LogDir271c, $"streets_{seed}.txt"), log.ToString());
            Debug.Log(log.ToString());
            Assert.IsEmpty(fails, string.Join("\n", fails.Take(10)));
        }

        private static float2 Closest(in RoadPlan.Seg s, float2 p) => RoadPlan.Closest(s.a, s.b, p);
        private static string LogDir271c => Path.Combine(Directory.GetCurrentDirectory(), "Logs", "TerrainGen", "roads271c");

        /// Report (REPORTS=1): seed 42's step-2 poses (metres, "name|eye|target"): eye level in the first
        /// town's street looking at the square, the square looking at the hall, a village, 150 m overhead,
        /// and the join with the widest path -> street turn seen from 6 m up. Camera on the +z side where it can.
        [Test, Category("Slow")]
        public void Poses271c_Seed42_Report()
        {
            ReportOnly.Require();
            using var w = new W(42u);
            float G(float x, float z) => ShapeField.Sample(in w.roads, in w.rview, in w.o, x + 0.5f, z + 0.5f, 1).height;
            string V(float3 v) => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F1},{1:F1},{2:F1}", v.x / 10f, v.y / 10f, v.z / 10f);
            string Pose(string name, float2 eye, float up, float2 tgt, float tUp)
                => $"{name}|{V(new float3(eye.x, G(eye.x, eye.y) + up * 10f, eye.y))}|{V(new float3(tgt.x, G(tgt.x, tgt.y) + tUp * 10f, tgt.y))}";
            var poses = new List<string>(); var why = new StringBuilder();
            var T = w.net.sites.First(L => L.site.kind == Site.TOWN && L.buildings.Any(b => b.shape == BuildingKit.HALL));
            float2 c = new float2(T.site.centre.x, T.site.centre.y);
            // street: the arm (a street from this town's square) most toward +z; eye 12 m past the square edge on it, looking at the centre
            var arms = w.net.segs.Where(q => q.kind == RoadPlan.SEG_STREET && math.distance(q.a, c) <= T.sq * 1.5f).ToList();
            var arm = arms.OrderByDescending(q => math.normalizesafe(q.b - q.a).y).First();
            float2 ad = math.normalizesafe(arm.b - arm.a);
            float2 eye = c + ad * (T.sq + 120);
            poses.Add(Pose("town_street", eye, 1.7f, c, 2f));
            why.AppendLine($"town #{T.site.id} centre {T.site.centre} r {T.site.radius} sq {T.sq}; street arm dir {ad} len {math.distance(arm.a, arm.b) / 10f:F0} m");
            // square: from the square's far side, looking at the hall's front
            var hall = BuildingKit.Footprint(T.buildings.First(b => b.shape == BuildingKit.HALL));
            float2 hc = new float2((hall.min.x + hall.max.x) * 0.5f, (hall.min.z + hall.max.z) * 0.5f);
            float2 hd = math.normalizesafe(hc - c);
            poses.Add(Pose("square_hall", c - hd * (T.sq - 10), 2.5f, hc, 3f));
            why.AppendLine($"hall {hall.min} - {hall.max}");
            // village: 35 m out on the +z side, 8 m up, looking at the centre
            var Vl = w.net.sites.First(L => L.site.kind == Site.VILLAGE && L.buildings.Count > 0);
            float2 vc = new float2(Vl.site.centre.x, Vl.site.centre.y);
            poses.Add(Pose("village", vc + new float2(0, Vl.site.radius + 150), 8f, vc, 1f));
            why.AppendLine($"village #{Vl.site.id} centre {Vl.site.centre} r {Vl.site.radius}; {Vl.buildings.Count} buildings");
            // overhead: 150 m over the town, 40 m to +z so the frame looks a little north
            poses.Add($"town_overhead150|{V(new float3(c.x, T.site.padLevelY + 1500, c.y + 400))}|{V(new float3(c.x, T.site.padLevelY, c.y))}");
            // join: the path end on the town's edge with the widest turn onto its lane / street, from 15 m out, 6 m up
            float best = -1f; float2 je = default, jin = default;
            foreach (var sg in w.net.segs)
            {
                if (sg.kind > RoadPlan.SEG_SPUR) continue;
                foreach (var (e, o2) in new[] { (sg.a, sg.b), (sg.b, sg.a) })
                {
                    if (math.abs(math.distance(e, c) - T.site.radius) > 2f) continue;
                    float2 inw = math.normalizesafe(e - o2);
                    var lane = w.net.segs.FirstOrDefault(q => q.kind == RoadPlan.SEG_LANE && math.distance(q.a, e) < 1f);
                    float2 nx = lane.hw > 0 ? lane.b : c;
                    float ang = math.degrees(math.acos(math.clamp(math.dot(inw, math.normalizesafe(nx - e)), -1f, 1f)));
                    if (ang > best) { best = ang; je = e; jin = inw; }
                }
            }
            if (best >= 0f) { poses.Add(Pose("town_join", je - jin * 150, 6f, je + jin * 60, 0f)); why.AppendLine($"join {je}: turn {best:F0} deg"); }
            Directory.CreateDirectory(LogDir271c);
            File.WriteAllText(Path.Combine(LogDir271c, "poses_42.txt"), string.Join(";", poses));
            File.WriteAllText(Path.Combine(LogDir271c, "poses_42_why.txt"), why.ToString() + string.Join("\n", poses));
            Debug.Log(why.ToString() + string.Join("\n", poses));
        }
    }
}
