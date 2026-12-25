// Assets/TerrainGen/Tests/WaymarkTests.cs
//
// Task 276 (roads step 4, `-roads 1`): the two waymark kit shapes (BuildingKit.CairnVoxel /
// SignVoxel) and the placement rules of Waymarks.Plan on a synthetic, adversarial world:
//   a flat field (ground y 100) with a straight 3.6 m path along z = 0, a 6 m wide strip of water,
//   a building box beside the path, a STEEP band 30 m wide, and plan spots put where they must NOT
//   stand: on the path's centre line, in the water, beside the building, in the steep band (no spot
//   within 6 m: dropped), two spots 1 m apart (the second keeps 2 m).
// Fast (no world map). The real worlds (seeds 42 + 7, the engine) are WaymarkChunkTests.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;

namespace TerrainGen.Tests
{
    public unsafe class WaymarkTests
    {
        // ---------------- the kit shapes ----------------

        [Test]
        public void Cairn_Shape_SizeStackedSupported()
        {
            int total = 0;
            for (int s = 0; s < 40; s++)
            {
                int cx = 1000 + s * 37, cz = 2000 - s * 53, y0 = 300, baseY = 296;
                var at = new HashSet<int3>();
                for (int y = baseY - 2; y < y0 + 16; y++)
                for (int z = cz - 8; z < cz + 8; z++)
                for (int x = cx - 8; x < cx + 8; x++)
                    if (BuildingKit.CairnVoxel(cx, cz, y0, baseY, x, y, z)) at.Add(new int3(x, y, z));
                Assert.IsTrue(at.All(v => v.y >= baseY && v.y < y0 + BuildingKit.CAIRN_H), "inside its height");
                Assert.IsTrue(at.Any(v => v.y == y0 + BuildingKit.CAIRN_H - 1), "1.2 m tall");
                Assert.IsTrue(at.All(v => v.x >= cx - BuildingKit.CAIRN_REACH && v.x <= cx + BuildingKit.CAIRN_REACH - 1
                                       && v.z >= cz - BuildingKit.CAIRN_REACH && v.z <= cz + BuildingKit.CAIRN_REACH - 1), "inside its reach box");
                // 0.8 m wide at the bottom stone
                var row = at.Where(v => v.y == y0 + 1 && v.z == cz).Select(v => v.x).ToList();
                Assert.AreEqual(8, row.Count, "bottom stone 8 voxels across");
                Assert.AreEqual(cx - 4, row.Min()); Assert.AreEqual(cx + 3, row.Max());
                // stacked: every voxel above y0 stands on a cairn voxel (no overhang between the stones)
                foreach (var v in at)
                    if (v.y > y0 && !at.Contains(v - new int3(0, 1, 0)))
                    {
                        // inside one stone, a full row may reach past its own seam row: it must still rest on that stone's widest row
                        int dy = v.y - y0;
                        Assert.IsTrue(dy != 4 && dy != 7 && dy != 10, $"stone bottom voxel {v} (dy {dy}) hangs in the air");
                    }
                // narrower going up
                int W(int dy) => at.Count(v => v.y == y0 + dy);
                Assert.Greater(W(1), W(5)); Assert.Greater(W(5), W(8)); Assert.Greater(W(8), W(11));
                total += at.Count(v => v.y >= y0);
            }
            TestContext.WriteLine($"cairn voxels above ground: {total / 40.0:F0} on average");
        }

        [Test]
        public void Sign_Shape_PostBoardsPointTheirWay()
        {
            int cx = 500, cz = 700, y0 = 200, baseY = 196;
            // the post: 2 x 2, from the base to 2.2 m
            for (int y = baseY; y < y0 + BuildingKit.SIGN_H; y++)
                for (int z = cz - 1; z <= cz; z++) for (int x = cx - 1; x <= cx; x++)
                    Assert.IsTrue(BuildingKit.SignVoxel(cx, cz, y0, baseY, 0, 0, 0, 0, x, y, z), $"post ({x}, {y}, {z})");
            Assert.IsFalse(BuildingKit.SignVoxel(cx, cz, y0, baseY, 0, 0, 0, 0, cx, y0 + BuildingKit.SIGN_H, cz), "post top");
            Assert.IsFalse(BuildingKit.SignVoxel(cx, cz, y0, baseY, 0, 0, 0, 0, cx, baseY - 1, cz), "under the base");
            // a board along +x: the middle row 0.8 m out (to cx + 7), the rows above / below 0.1 m shorter (the point)
            int px = BuildingKit.PackDir(new float2(1, 0));
            int mid = y0 + BuildingKit.SIGN_H - 3;
            Assert.IsTrue(BuildingKit.SignVoxel(cx, cz, y0, baseY, 1, px, 0, 0, cx + 7, mid, cz));
            Assert.IsFalse(BuildingKit.SignVoxel(cx, cz, y0, baseY, 1, px, 0, 0, cx + 8, mid, cz));
            Assert.IsFalse(BuildingKit.SignVoxel(cx, cz, y0, baseY, 1, px, 0, 0, cx + 7, mid + 1, cz));
            Assert.IsTrue(BuildingKit.SignVoxel(cx, cz, y0, baseY, 1, px, 0, 0, cx + 6, mid + 1, cz));
            Assert.IsFalse(BuildingKit.SignVoxel(cx, cz, y0, baseY, 1, px, 0, 0, cx - 4, mid, cz), "tail 0.1 m behind the post only");
            // 16 directions, 2 boards: each board's voxels lie the board's way, in its own rows
            for (int i = 0; i < 16; i++)
            {
                float a0 = i * math.PI / 8f, a1 = a0 + 2.2f;
                float2 d0 = new float2(math.cos(a0), math.sin(a0)), d1 = new float2(math.cos(a1), math.sin(a1));
                int b0 = BuildingKit.PackDir(d0), b1 = BuildingKit.PackDir(d1);
                var rows = new List<float2>[2] { new List<float2>(), new List<float2>() };
                for (int y = y0; y < y0 + BuildingKit.SIGN_H; y++)
                for (int z = cz - 12; z < cz + 12; z++)
                for (int x = cx - 12; x < cx + 12; x++)
                {
                    if (!BuildingKit.SignVoxel(cx, cz, y0, baseY, 2, b0, b1, 0, x, y, z)) continue;
                    Assert.IsTrue(x >= cx - BuildingKit.SIGN_REACH && x <= cx + BuildingKit.SIGN_REACH - 1 && z >= cz - BuildingKit.SIGN_REACH && z <= cz + BuildingKit.SIGN_REACH - 1, "inside its reach box");
                    if (x >= cx - 1 && x <= cx && z >= cz - 1 && z <= cz) continue;   // the post
                    int dy = y - y0;
                    int k = dy >= BuildingKit.SIGN_H - 4 ? 0 : dy >= BuildingKit.SIGN_H - 8 ? 1 : -1;
                    Assert.AreNotEqual(-1, k, $"a board voxel at dy {dy} (boards are 0.3 m, 0.1 m apart)");
                    Assert.AreNotEqual(BuildingKit.SIGN_H - 5, dy, "the gap between the boards");
                    rows[k].Add(new float2(x + 0.5f - cx, z + 0.5f - cz));
                }
                for (int k = 0; k < 2; k++)
                {
                    float2 d = k == 0 ? d0 : d1, c = rows[k].Aggregate(float2.zero, (s, v) => s + v) / rows[k].Count;
                    float ang = math.degrees(math.acos(math.clamp(math.dot(math.normalize(c), d), -1f, 1f)));
                    Assert.Less(ang, 10f, $"direction {i} board {k}: points {ang:F1} deg off");
                    Assert.GreaterOrEqual(rows[k].Count, 20, "a board, not a stub");
                }
            }
        }

        // ---------------- placement on a synthetic world ----------------

        private sealed class Field : Waymarks.IColumns
        {
            public const int GROUND = 100, PATH = 18;
            public int samples;
            public ColumnSample At(int x, int z)
            {
                samples++;
                var c = new ColumnSample { height = GROUND, water = ColumnSample.NO_WATER_Y, surfBiome = GenBiome.Forest };
                if (x >= 200 && x < 260) c.water = GROUND + 5;                 // a 6 m strip of water across the path
                if (x >= -400 && x < -100) c.height = GROUND + (z & 15);       // steep: 1.5 m saw teeth every 1.6 m
                return c;
            }
            public int Hit(int x, int z) => math.abs(z) <= PATH ? Roads.HIT_PATH : Roads.HIT_NONE;
            public bool NearLine(int x, int z, int r) => math.abs(z) <= r;
            public bool Plain(in ColumnSample c) => c.height > 0 && (c.water == ColumnSample.NO_WATER_Y || c.water < c.height);
        }

        private static RoadPlan.Mark M(float x, float z, int kind)
            => new RoadPlan.Mark
            {
                p = new float2(x, z), kind = kind == Waymarks.ENTRY ? RoadPlan.MARK_SIGN : RoadPlan.MARK_CAIRN,
                site = kind == Waymarks.CAIRN ? -1 : kind == Waymarks.TURNOFF ? -2 : 0,
                at = new float2(x, z), d0 = new float2(0, 1), d1 = new float2(1, 0), dirs = kind == Waymarks.CAIRN ? 0 : kind == Waymarks.TURNOFF ? 1 : 2,
            };

        [Test]
        public void Placement_OffPathDryClear_DropsWhenNoSpot()
        {
            var building = new int4(400, 20, 500, 80);
            var net = new RoadPlan.Net();
            net.marks.Add(M(0, 0, Waymarks.CAIRN));        // on the centre line
            net.marks.Add(M(230, 25, Waymarks.ENTRY));     // in the water, beside the path
            net.marks.Add(M(450, 25, Waymarks.TURNOFF));   // inside the building's 1 m margin
            net.marks.Add(M(-250, 0, Waymarks.CAIRN));     // the steep band: no spot within 6 m
            net.marks.Add(M(800, 25, Waymarks.CAIRN));
            net.marks.Add(M(810, 25, Waymarks.ENTRY));     // 1 m from the one before
            var f = new Field();
            var sec = Waymarks.Plan(net, f, new List<int4> { building }, out int n, out var st);
            Assert.AreEqual(5, n, st.Line());
            Assert.AreEqual(1, st.dropCairn, "the steep band's cairn is dropped");
            Assert.AreEqual(2, st.cairns); Assert.AreEqual(1, st.turnoffs); Assert.AreEqual(2, st.entries);
            Assert.AreEqual(1 + 2 + 2, st.boards);
            var centres = new List<int2>();
            for (int k = 0; k < n; k++)
            {
                int r = k * Crossings.CROSS_INTS, p = n * Crossings.CROSS_INTS + sec[r + 6] * Crossings.PART_INTS;
                Assert.AreEqual(Crossings.WAYMARK, sec[r + 7] >> 24);
                int kind = sec[p] & 255, cx = sec[p + 1], cz = sec[p + 2], top = sec[p + 5], baseY = sec[p + 6], y0 = sec[p + 7];
                int reach = kind == Crossings.PART_CAIRN ? BuildingKit.CAIRN_REACH : BuildingKit.SIGN_REACH;
                Assert.AreEqual(new int4(cx - reach, cz - reach, cx + reach - 1, cz + reach - 1), new int4(sec[r], sec[r + 1], sec[r + 2], sec[r + 3]), "record box");
                // off the path, by it
                Assert.Greater(math.abs(cz) - reach, Field.PATH, $"waymark {k} at ({cx}, {cz}) reaches the path");
                Assert.LessOrEqual(math.abs(cz), Waymarks.NEAR_MAX, $"waymark {k} too far from the path");
                // dry flat ground, standing on it, buried
                int half = kind == Crossings.PART_CAIRN ? BuildingKit.CAIRN_HALF : 1;
                for (int z = cz - half; z < cz + half; z++)
                    for (int x = cx - half; x < cx + half; x++)
                    {
                        var c = f.At(x, z);
                        Assert.IsTrue(f.Plain(in c), $"waymark {k} at ({cx}, {cz}) stands over water ({x}, {z})");
                        Assert.AreEqual(Field.GROUND, c.height, $"waymark {k} at ({cx}, {cz}) on the steep band");
                    }
                Assert.AreEqual(Field.GROUND + 1, y0); Assert.AreEqual(Field.GROUND - Waymarks.BURY, baseY);
                Assert.AreEqual(y0 + (kind == Crossings.PART_CAIRN ? BuildingKit.CAIRN_H : BuildingKit.SIGN_H) - 1, top);
                // clear of the building (+1 m) and of each other (2 m)
                Assert.IsFalse(cx + reach - 1 + Waymarks.CLEAR >= building.x && cx - reach - Waymarks.CLEAR <= building.z
                            && cz + reach - 1 + Waymarks.CLEAR >= building.y && cz - reach - Waymarks.CLEAR <= building.w, $"waymark {k} by the building");
                foreach (var q in centres) Assert.GreaterOrEqual(math.lengthsq(q - new int2(cx, cz)), Waymarks.APART * Waymarks.APART, "2 m apart");
                centres.Add(new int2(cx, cz));
            }

            // the section in a road plane: Claim = the kit shapes, NearMark = the box + r
            var plane = new int[Towns.HDR + Roads.ROAD_HDR];
            plane[2] = plane[3] = Towns.HDR + Roads.ROAD_HDR;
            var res = Crossings.Append(plane, sec, n);
            fixed (int* t = res)
            {
                Assert.AreEqual(n, Crossings.Count(t));
                int cx = sec[n * Crossings.CROSS_INTS + 1], cz = sec[n * Crossings.CROSS_INTS + 2], y0 = sec[n * Crossings.CROSS_INTS + 7];
                int claimed = 0;
                for (int y = y0 - 6; y < y0 + 14; y++)
                for (int z = cz - 6; z < cz + 6; z++)
                for (int x = cx - 6; x < cx + 6; x++)
                {
                    bool c = Crossings.Claim(t, new int3(x, y, z), 1, out byte g);
                    Assert.AreEqual(BuildingKit.CairnVoxel(cx, cz, y0, y0 - 1 - Waymarks.BURY, x, y, z), c, $"Claim ({x}, {y}, {z})");
                    if (c) { claimed++; Assert.AreEqual(BuildingKit.Stone(GenBiome.Forest), g); }
                }
                Assert.Greater(claimed, 200);
                Assert.IsTrue(Crossings.NearMark(t, cx + 5 + Waymarks.TREE_CLEAR - 1, cz, Waymarks.TREE_CLEAR));
                Assert.IsFalse(Crossings.NearMark(t, cx + 5 + Waymarks.TREE_CLEAR, cz, Waymarks.TREE_CLEAR));
                // band limit: a cairn shows to texel 4, a signpost to texel 2
                Assert.IsTrue(Crossings.Claim(t, new int3(cx, y0 + 1, cz), 4, out _));
                Assert.IsFalse(Crossings.Claim(t, new int3(cx, y0 + 1, cz), 8, out _));
            }
            TestContext.WriteLine(st.Line());
        }
    }
}
