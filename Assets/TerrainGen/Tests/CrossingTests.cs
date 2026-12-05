// Assets/TerrainGen/Tests/CrossingTests.cs
//
// Task 275 (roads step 3): the crossing plan (TerrainGen.Crossings) on ADVERSARIAL synthetic
// rivers, fast. A river here is an analytic column field built the way Rivers.Column builds
// one (a channel of half width w: depth SHAPED_EDGE + SHAPED_SHELF x (w - d) capped at the
// centre depth; banks rising at BANK_CARVE from the edge), so every case is exact and no case
// is a seed's terrain:
//   perpendicular shallow (stones), the 0.6 m threshold (6 voxels -> stones, 7 -> bridge),
//   an oblique deep crossing over two pieces with a bend in the water (one straight deck),
//   a path running ALONG a river and grazing its edge (one crossing per grazing, never one
//   per piece), deep + wide water (11 m, 4 m: deck, piers to under the bed), a river stepping
//   down over a LIP on a slope (each stone at its own level; the deck over the highest),
//   two paths 1.5 m apart over the same water (one crossing), and a low bank (deck ends).
// Every case checks: stones only on wet columns, each 0.1-0.2 m over its own water, buried
// under the deepest bed round it; every wet centre column within 1.2 m of a stone (fords) or
// under the planks with 0.2 m of air over the water (bridges); deck ends on the ground.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;

namespace TerrainGen.Tests
{
    public unsafe class CrossingTests
    {
        private sealed class River : Crossings.IColumns
        {
            public float2 c = new float2(2000.5f, 2000.5f), d = new float2(0f, 1f);   // centre point, flow direction (unit)
            public float w = 20f; public int dc = 5, L0 = 300;
            public float stepAt = float.MaxValue; public int drop; public bool lip;
            public int sampled;
            public int Level(float s) => s < stepAt ? L0 : L0 - drop;
            public Crossings.Col At(int x, int z)
            {
                sampled++;
                float2 p = new float2(x + 0.5f, z + 0.5f) - c;
                float s = math.dot(p, d), dist = math.abs(p.x * d.y - p.y * d.x);
                int L = Level(s);
                if (lip && s >= stepAt && s < stepAt + 1f && dist < w)
                    return new Crossings.Col { ground = L0, water = ColumnSample.NO_WATER_Y, lipLo = L + 1 };
                if (dist < w)
                {
                    int depth = math.max(1, (int)math.min(dc, math.floor(Rivers.SHAPED_EDGE + Rivers.SHAPED_SHELF * (w - dist))));
                    return new Crossings.Col { ground = L - depth, water = L };
                }
                return new Crossings.Col { ground = L + 1 + (int)math.floor((dist - w) * Rivers.BANK_CARVE), water = ColumnSample.NO_WATER_Y };
            }
            public bool MaybeWet(int x, int z) => true;
            public byte Biome(int x, int z) => GenBiome.Forest;
        }

        private sealed class Result
        {
            public int[] plane; public int n; public Crossings.Stats st; public List<RoadPlan.Seg> segs;
            public List<int4> stones = new List<int4>();          // x, z, top, base
            public List<int[]> decks = new List<int[]>();
            public List<int2> wetCentre = new List<int2>();
            public List<int> kinds = new List<int>();
        }

        private static RoadPlan.Seg Seg(float2 a, float2 b) => new RoadPlan.Seg { a = a, b = b, kind = RoadPlan.SEG_ROUTE, hw = RoadPlan.PATH_HW };

        private static Result Plan(Crossings.IColumns r, params RoadPlan.Seg[] segs)
        {
            var net = new RoadPlan.Net();
            net.segs.AddRange(segs);
            var town = new int[] { 0, 0, Towns.HDR, Towns.HDR };
            var plane = Roads.Append(town, net, 4096, out _);
            var sec = Crossings.Plan(net.segs, r, 42u, out int n, out var st);
            var res = new Result { plane = Crossings.Append(plane, sec, n), n = n, st = st, segs = net.segs };
            Assert.AreEqual(n, Crossings.Count(res.plane));
            int H = Towns.HDR, P = res.plane[H + Crossings.R_PARTS], C = res.plane[H + Crossings.R_CROSS];
            for (int k = 0; k < n; k++)
            {
                int c0 = C + k * Crossings.CROSS_INTS;
                res.kinds.Add(res.plane[c0 + 7] >> 24);
                for (int i = res.plane[c0 + 6]; i < res.plane[c0 + 6] + (res.plane[c0 + 7] & 0xFFFFFF); i++)
                {
                    int o = P + i * Crossings.PART_INTS;
                    if ((res.plane[o] & 255) == Crossings.PART_STONE) res.stones.Add(new int4(res.plane[o + 1], res.plane[o + 2], res.plane[o + 5], res.plane[o + 6]));
                    else res.decks.Add(res.plane.Skip(o).Take(Crossings.PART_INTS).ToArray());
                }
            }
            // the wet centre columns, stepped as the plan steps (Roads.Append's rounded ends)
            var seen = new HashSet<int2>();
            foreach (var s in segs)
            {
                int2 a = new int2((int)math.round(s.a.x), (int)math.round(s.a.y)), b = new int2((int)math.round(s.b.x), (int)math.round(s.b.y));
                int m = math.max(math.abs(b.x - a.x), math.abs(b.y - a.y));
                for (int j = 0; j <= m; j++)
                {
                    int2 q = new int2(a.x + (int)((long)(b.x - a.x) * j / m), a.y + (int)((long)(b.y - a.y) * j / m));
                    if (Crossings.Wet(r.At(q.x, q.y)) && seen.Add(q)) res.wetCentre.Add(q);
                }
            }
            UnityEngine.Debug.Log($"[275] {st.Line()}");
            return res;
        }

        /// Stones: on wet columns, 1-2 voxels over their own water, base under the bed round them;
        /// every wet centre column within `reach` of a stone centre.
        private static void CheckFord(River r, Result res, int reach = 12)
        {
            Assert.Greater(res.stones.Count, 0, "a ford has stones");
            foreach (var s in res.stones)
            {
                var c = r.At(s.x, s.y);
                Assert.IsTrue(Crossings.Wet(c), $"stone at ({s.x}, {s.y}) on a dry column");
                int above = s.z - Crossings.Level(c);
                Assert.That(above, Is.InRange(Crossings.STONE_RISE - 1, Crossings.STONE_RISE), $"stone at ({s.x}, {s.y}): top {s.z}, its water {Crossings.Level(c)}");
                for (int dz = -Crossings.STONE_R; dz <= Crossings.STONE_R; dz++)
                for (int dx = -Crossings.STONE_R; dx <= Crossings.STONE_R; dx++)
                {
                    if (dx * dx + dz * dz > Crossings.STONE_R * Crossings.STONE_R + Crossings.STONE_R) continue;
                    var q = r.At(s.x + dx, s.y + dz);
                    int under = Crossings.Wet(q) ? Crossings.Bed(q) : q.ground;
                    Assert.LessOrEqual(s.w, under, $"stone at ({s.x}, {s.y}): base {s.w} over the ground {under} at ({dx}, {dz}): a floating stone");
                }
            }
            for (int i = 0; i < res.stones.Count; i++)
            for (int j = i + 1; j < res.stones.Count; j++)
                Assert.GreaterOrEqual(math.lengthsq(res.stones[i].xy - res.stones[j].xy), Crossings.STONE_MIN_SEP * Crossings.STONE_MIN_SEP, "two stones overlap");
            int worst = 0;
            foreach (var q in res.wetCentre)
                worst = math.max(worst, res.stones.Min(s => (s.x - q.x) * (s.x - q.x) + (s.y - q.y) * (s.y - q.y)));
            Assert.LessOrEqual(worst, reach * reach, $"a wet centre column {math.sqrt(worst):F1} voxels from every stone");
        }

        /// Bridges: every wet centre column under the planks (Claim at the deck top = wood) with
        /// the two voxels over its water free; the deck over every level; the ends on the ground.
        private static void CheckBridge(Crossings.IColumns cols, Result res)
        {
            var r = cols;
            Assert.Greater(res.decks.Count, 0, "a bridge has a deck");
            fixed (int* t = res.plane)
            {
                foreach (var q in res.wetCentre)
                {
                    var c = r.At(q.x, q.y);
                    int top = res.decks.Where(dk => DeckCovers(dk, q)).Select(dk => dk[5]).DefaultIfEmpty(int.MinValue).Max();
                    Assert.AreNotEqual(int.MinValue, top, $"wet centre column ({q.x}, {q.y}) under no deck");
                    Assert.IsTrue(Crossings.Claim(t, new int3(q.x, top, q.y), 1, out byte g) && g == BuildingKit.Wood(GenBiome.Forest), $"({q.x}, {q.y}): no plank at the deck top {top}");
                    Assert.IsTrue(Crossings.Coarse(t, new int3(q.x, top, q.y), 0, 0, out byte g0) && g0 == g, "Coarse at shift 0 = Claim");
                    Assert.GreaterOrEqual(top - Crossings.Level(c), Crossings.DECK_RISE, $"({q.x}, {q.y}): deck {top} over the water {Crossings.Level(c)}");
                    for (int y = Crossings.Level(c) + 1; y <= Crossings.Level(c) + 2; y++)
                        Assert.IsFalse(Crossings.Claim(t, new int3(q.x, y, q.y), 1, out _), $"({q.x}, {y}, {q.y}): no air over the water");
                }
                foreach (var dk in res.decks)
                {
                    int dA = (dk[0] >> 18) & 127, dB = (dk[0] >> 25) & 127;
                    if (((dk[0] >> 16) & 1) == 0) Assert.GreaterOrEqual(cols.At(dk[1], dk[2]).ground, dk[5] - dA - Crossings.END_STEP, "deck end a lands on the bank");
                    if (((dk[0] >> 16) & 2) == 0) Assert.GreaterOrEqual(cols.At(dk[3], dk[4]).ground, dk[5] - dB - Crossings.END_STEP, "deck end b lands on the bank");
                    if (dA > 0)   // the ramp's last plank stands 1 voxel over the end column's ground
                    {
                        Assert.IsTrue(Crossings.Claim(t, new int3(dk[1], dk[5] - dA, dk[2]), 1, out _), "ramp end plank");
                        Assert.IsFalse(Crossings.Claim(t, new int3(dk[1], dk[5] - dA + 1, dk[2]), 1, out _), "nothing over the ramp end");
                    }
                    // a rail and a pier exist
                    bool rail = false, pier = false;
                    int2 a = new int2(dk[1], dk[2]), b = new int2(dk[3], dk[4]);
                    float2 u = math.normalize((float2)(b - a)), nrm = new float2(-u.y, u.x);
                    for (int s = 0; s <= dk[7]; s++)
                    {
                        int2 e = (int2)math.round((float2)a + u * s + nrm * (Crossings.DECK_HW - 0.5f));
                        if (Crossings.Claim(t, new int3(e.x, dk[5] + Crossings.RAIL_H, e.y), 1, out _)) rail = true;
                        if (Crossings.Claim(t, new int3(e.x, dk[6], e.y), 1, out _)) pier = true;
                    }
                    Assert.IsTrue(rail, "the deck has a rail"); Assert.IsTrue(pier, "the deck has piers down to its base");
                }
            }
        }

        private static bool DeckCovers(int[] dk, int2 q)
        {
            long ax = dk[1], az = dk[2], dx = dk[3] - ax, dz = dk[4] - az, qx = q.x - ax, qz = q.y - az;
            long len2 = dx * dx + dz * dz, dot = qx * dx + qz * dz, cr = qx * dz - qz * dx;
            return len2 > 0 && dot >= 0 && dot <= len2 && cr * cr <= (long)(Crossings.DECK_HW - 2) * (Crossings.DECK_HW - 2) * len2;
        }

        [Test]
        public void Ford_Perpendicular_Shallow()
        {
            var r = new River { dc = 5 };
            var res = Plan(r, Seg(new float2(1900, 2000), new float2(2100, 2000)));
            Assert.AreEqual(1, res.n, "one crossing"); Assert.AreEqual(Crossings.FORD, res.kinds[0]);
            Assert.GreaterOrEqual(res.stones.Count, 3);
            CheckFord(r, res);
        }

        [TestCase(6, Crossings.FORD), TestCase(7, Crossings.BRIDGE)]
        public void DepthThreshold_PointSixMetres(int dc, int want)
        {
            var r = new River { dc = dc };
            var res = Plan(r, Seg(new float2(1900, 2000), new float2(2100, 2000)));
            Assert.AreEqual(1, res.n);
            Assert.AreEqual(want, res.kinds[0], $"centre depth {dc} voxels");
            Assert.AreEqual(dc, res.st.maxDepth);
            if (want == Crossings.FORD) CheckFord(r, res); else CheckBridge(r, res);
        }

        [Test]
        public void Bridge_Oblique_Deep_TwoPiecesBendInWater()
        {
            // river along x; the path crosses at ~30 deg with its node (a 6 deg bend) in the water
            var r = new River { d = new float2(1f, 0f), w = 40f, dc = 25 };
            float2 mid = new float2(2000, 2002);
            float2 u1 = new float2(math.cos(math.radians(27f)), math.sin(math.radians(27f))), u2 = new float2(math.cos(math.radians(33f)), math.sin(math.radians(33f)));
            var res = Plan(r, Seg(mid - u1 * 160f, mid), Seg(mid, mid + u2 * 160f));
            Assert.AreEqual(1, res.n, "the two pieces' runs are one crossing");
            Assert.AreEqual(Crossings.BRIDGE, res.kinds[0]);
            Assert.AreEqual(1, res.decks.Count, "one straight deck (every wet column within CHORD_TOL of the chord)");
            Assert.AreEqual(0, res.st.endsShort);
            CheckBridge(r, res);
        }

        [Test]
        public void AlongRiver_GrazingEdge_OneCrossingPerGrazing()
        {
            // river along x; the path runs beside it, its nodes alternately 4 voxels inside the
            // edge (0.35 m deep) and 10 outside: 5 grazings over 10 pieces
            var r = new River { d = new float2(1f, 0f), w = 20f, dc = 12 };
            var segs = new List<RoadPlan.Seg>();
            int inside = 0;
            for (int i = 0; i < 10; i++)
            {
                float za = (i & 1) == 0 ? 2000.5f + 30f : 2000.5f + 16f, zb = (i & 1) == 0 ? 2000.5f + 16f : 2000.5f + 30f;
                if ((i & 1) == 0) inside++;
                segs.Add(Seg(new float2(1700 + i * 60, za), new float2(1760 + i * 60, zb)));
            }
            var res = Plan(r, segs.ToArray());
            Assert.Greater(res.st.runs, res.n, "runs on both pieces of a grazing join");
            Assert.AreEqual(inside, res.n, $"one crossing per grazing ({res.st.runs} runs)");
            Assert.IsTrue(res.kinds.All(k => k == Crossings.FORD), "the edge is shallow: stones");
            CheckFord(r, res);
        }

        [Test]
        public void Bridge_DeepWide_PiersUnderTheBed()
        {
            var r = new River { w = Rivers.HALF_W_MAX, dc = Rivers.MAX_DEPTH };   // 11 m wide; the shelf caps the centre at 2.9 m
            var res = Plan(r, Seg(new float2(1800, 2000), new float2(2200, 2000)));
            Assert.AreEqual(1, res.n); Assert.AreEqual(Crossings.BRIDGE, res.kinds[0]);
            var dk = res.decks[0];
            Assert.AreEqual(r.L0 + Crossings.DECK_RISE, dk[5], "deck top");
            Assert.AreEqual((int)math.floor(Rivers.SHAPED_EDGE + Rivers.SHAPED_SHELF * Rivers.HALF_W_MAX), res.st.maxDepth, "the deepest column");
            Assert.LessOrEqual(dk[6], r.L0 - res.st.maxDepth - 1, "piers reach under the deepest bed");
            Assert.GreaterOrEqual(dk[7], 2 * (int)Rivers.HALF_W_MAX, "the deck spans the water");
            CheckBridge(r, res);
        }

        [TestCase(5), TestCase(20)]
        public void Slope_LipStep_StonesAtOwnLevel_DeckOverHighest(int dc)
        {
            // river along z stepping down 3 voxels over a lip at s = 0; the path crosses obliquely
            // (45 deg), so its run holds upper water, the lip and lower water
            var r = new River { dc = dc, stepAt = 0f, drop = 3, lip = true };
            var res = Plan(r, Seg(new float2(1880, 1880), new float2(2120, 2120)));
            Assert.Greater(res.st.lipWet, 0, "the run crosses the lip");
            Assert.AreEqual(1, res.n);
            if (dc <= Crossings.FORD_MAX_DEPTH)
            {
                Assert.AreEqual(Crossings.FORD, res.kinds[0]);
                Assert.IsTrue(res.stones.Any(s => s.z < r.L0), "a stone below the step stands at the lower level");
                CheckFord(r, res);
            }
            else
            {
                Assert.AreEqual(Crossings.BRIDGE, res.kinds[0]);
                Assert.AreEqual(r.L0 + Crossings.DECK_RISE, res.decks[0][5], "one deck over the highest level");
                CheckBridge(r, res);
            }
        }

        [Test]
        public void TwoPaths_SameWater_OneCrossing()
        {
            var r = new River { dc = 20 };
            var res = Plan(r, Seg(new float2(1900, 2000), new float2(2100, 2000)), Seg(new float2(1900, 2015), new float2(2100, 2015)));
            Assert.AreEqual(2, res.st.runs);
            Assert.AreEqual(1, res.n, "1.5 m apart: one crossing");
            Assert.AreEqual(Crossings.BRIDGE, res.kinds[0]);
            CheckBridge(r, res);
        }

        [TestCase(1), TestCase(-4)]
        public void LowBank_DeckRampsDown(int bank)
        {
            // a flat bank at the water's level + `bank` (seed 7 has both: a floodplain at the level and a
            // dry bank 0.5 m UNDER it beside a lower step): the deck never meets it, so it ramps down
            var r = new River { dc = 20 };
            var flat = new FlatBanks(r, bank);
            var res = Plan(flat, Seg(new float2(1800, 2000), new float2(2200, 2000)));
            Assert.AreEqual(1, res.n); Assert.AreEqual(Crossings.BRIDGE, res.kinds[0]);
            Assert.AreEqual(0, res.st.endsShort, "no end left hanging");
            Assert.AreEqual(2, res.st.endsRamped, "both ends ramp down");
            Assert.AreEqual(Crossings.DECK_RISE - 1 - bank, res.st.maxRampDrop);
            CheckBridge(flat, res);
        }

        private sealed class FlatBanks : Crossings.IColumns
        {
            private readonly River _r; private readonly int _bank;
            public FlatBanks(River r, int bank) { _r = r; _bank = bank; }
            public Crossings.Col At(int x, int z) { var c = _r.At(x, z); if (!Crossings.Wet(c)) c.ground = _r.L0 + _bank; return c; }
            public bool MaybeWet(int x, int z) => true;
            public byte Biome(int x, int z) => GenBiome.Forest;
        }

        [Test]
        public void Coarse_ShellsKeepTheDeck_DropStonesPastTheirWidth()
        {
            var rb = new River { dc = 20 };
            var b = Plan(rb, Seg(new float2(1900, 2000), new float2(2100, 2000)));
            var rf = new River { dc = 5 };
            var f = Plan(rf, Seg(new float2(1900, 2000), new float2(2100, 2000)));
            fixed (int* t = b.plane)
            {
                var dk = b.decks[0];
                for (int k = 1; k <= 3; k++)
                {
                    int half = (1 << (k - 1)) - 1, hit = 0, tot = 0;
                    foreach (var q in b.wetCentre)
                    {
                        // the planks (top - 1, top) show in the coarse cell holding either
                        int3 cell = (new int3(q.x, dk[5], q.y) >> k) << k, below = (new int3(q.x, dk[5] - 1, q.y) >> k) << k;
                        tot++;
                        if (Crossings.Coarse(t, cell + half, k, half, out _) || Crossings.Coarse(t, below + half, k, half, out _)) hit++;
                    }
                    Assert.AreEqual(tot, hit, $"shell {k}: the deck shows over every wet centre column");
                }
                Assert.IsFalse(Crossings.Coarse(t, new int3(2000, dk[5], 2000), 4, 7, out _), "shell 4: the 2.4 m deck is under two footprints");
            }
            fixed (int* t = f.plane)
            {
                var s = f.stones[0];
                Assert.IsTrue(Crossings.Coarse(t, new int3(s.x & ~1, s.z & ~1, s.y & ~1), 1, 0, out _), "shell 1 keeps a stone");
                Assert.IsFalse(Crossings.Coarse(t, new int3((s.x & ~3) + 1, s.z & ~3, (s.y & ~3) + 1), 2, 1, out _), "shell 2 drops the 0.7 m stones");
            }
        }
    }
}
