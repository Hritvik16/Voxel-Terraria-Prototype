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
            public int[] plane, rplane; public RoadPlan.Net net; public Roads.Stats st; public long ms;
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
                net = RoadPlan.Build(inp, sites, false);
                rplane = Roads.Append(plane, net, off.mapCells * off.mapCellVoxels, out st);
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
                int pts = 0, path = 0, sheer = 0, steep = 0, steepSame = 0, wet = 0, sea = 0, other = 0, dipped = 0;
                var fails = new List<string>();
                for (int i = 0; i < w.Pieces; i++)
                {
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
                              $"{wet} under water (= OFF), {sea} sea, {other} stamp / ledge / opening; fails {fails.Count}";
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
    }
}
