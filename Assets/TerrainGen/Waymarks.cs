// Assets/TerrainGen/Waymarks.cs
//
// TASK 276 -- ROADS STEP 4: WAYMARKS (owner 2026-11-28, "go with all your suggestions", task 271's
// plan step 4). Behind the same `-roads 1` (TerrainSpec.Roads, DEFAULT OFF): with it off there is no
// road section, so nothing here runs. `-waymarks 0` = a capture / cost arm (roads on, no waymarks).
//
// WHAT (Q-R3 (a)): a CAIRN where two routes meet (RoadPlan's junction marks, site -1), a SIGNPOST
// whose board points along the spur where a settlement's spur leaves a route (the turn-offs, site
// -2), and a SIGNPOST 3 m outside every settlement entry (boards into the settlement and out along
// its path). Shapes (Q-R4 (a)): BuildingKit.CairnVoxel / SignVoxel (0.8 m x 1.2 m stacked biome
// rock; a 2.2 m kit-wood post with 1 board per direction).
//
// WHERE (the owner's rule: off the path surface, on solid dry ground, never in water or inside a
// building). RoadPlan's spot is only the START: the planner searches rings around it (0.5 m apart,
// out to 6 m, 16 directions from a fixed integer table, nearest first) for the first spot where
//   off path   no column of the shape's reach box (+0.1 m) is on a path, street, lane or square
//              (Roads.Hit, the drawn surface: the worn edge included)
//   by a path  a centre line (any piece) within NEAR_MAX (5 m) of the centre: seen from the path
//   ground     every column under the cairn's disc / the post is plain dry land (Roads.Plain: above
//              the sea, not under water, no stamp / ledge / lip / opening), its ground range <= 0.3 m
//   clear      the reach box + 1 m meets no building box and no crossing (bridge / ford) box, and is
//              >= 2 m from every waymark placed before it
// No spot -> the waymark is DROPPED (counted, reported; never forced). All of it is integer: the
// ring offsets are a fixed table, distances are squared integers (Roads.Within / InBox).
// The shape stands on the highest ground under its middle 2 x 2 columns (y0 = that + 1) and is
// buried BURY (0.4 m) under the lowest ground under it, so it never floats on a slope.
// TREES: Roads.NoTree drops a tree whose trunk is within TREE_CLEAR (2 m) of a waymark's box.
//
// THE DATA (rule 11): a waymark is one record + one part in the crossing section (Crossings.cs),
// record kind WAYMARK, part kind PART_CAIRN / PART_SIGN: 16 ints (64 B) each, ~2 KB per island.
// Every consumer of the crossings (LOD 0 + shells OverlayCrossings, the point query, FarQuery, the
// column top) reads them with no new code path; band limit: a signpost drops out at shell 2, a
// cairn at shell 3 (texel over its half width), like the stones.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Mathematics;

namespace TerrainGen
{
    public static unsafe class Waymarks
    {
        public const int CAIRN = 0, TURNOFF = 1, ENTRY = 2;
        /// Search: rings RING_STEP (0.5 m) apart, out to RINGS x RING_STEP (6 m), 16 directions.
        public const int RINGS = 12, RING_STEP = 5;
        public const int MAX_STEP = 3, BURY = 4, NEAR_MAX = 50, APART = 20, CLEAR = 10, TREE_CLEAR = 20;
        /// The 16 directions x 1024 (cos, sin of i x 22.5 deg, rounded): integer ring offsets.
        private static readonly int[] DIRS =
        {
            1024, 0, 946, 392, 724, 724, 392, 946, 0, 1024, -392, 946, -724, 724, -946, 392,
            -1024, 0, -946, -392, -724, -724, -392, -946, 0, -1024, 392, -946, 724, -724, 946, -392,
        };

        /// What the planner reads: a column at texel 1 (the road section in force) and the drawn road surface.
        public interface IColumns
        {
            ColumnSample At(int x, int z);
            /// Roads.Hit at texel 1 (HIT_NONE off every piece).
            int Hit(int x, int z);
            /// A centre line (a square: its box) within r voxels of column (x, z), any r.
            bool NearLine(int x, int z, int r);
            bool Plain(in ColumnSample c);
        }

        public struct Stats
        {
            public int marks, cairns, turnoffs, entries, boards, dropCairn, dropTurnoff, dropEntry, moved, samples, bytes;
            public float maxMoveM;
            public long ms;
            public string dropped;   // each dropped waymark: kind (x, z)
            public int Placed => cairns + turnoffs + entries;
            public string Line() =>
                $"{Placed} waymarks of {marks} plan spots: {cairns} junction cairns, {turnoffs} turn-off signposts, {entries} entry signposts ({boards} boards); " +
                $"dropped {dropCairn + dropTurnoff + dropEntry} (cairn {dropCairn}, turn-off {dropTurnoff}, entry {dropEntry}); moved off the plan spot {moved} (farthest {maxMoveM:F1} m); " +
                $"{samples} columns sampled; section {bytes} B; {ms} ms";
        }

        public static int KindOf(in RoadPlan.Mark m)
            => m.kind == RoadPlan.MARK_SIGN ? ENTRY : m.site == -2 ? TURNOFF : CAIRN;

        /// Building boxes (x0, z0, x1, z1 inclusive) of a town plane.
        public static List<int4> BuildingBoxes(int[] plane)
        {
            var res = new List<int4>();
            if (plane == null || plane.Length <= Towns.HDR) return res;
            int nb = plane[1];
            for (int b = 0; b < nb; b++)
            {
                int f = plane[3] + b * Towns.BLD_INTS;
                res.Add(new int4(plane[f + 1], plane[f + 3], plane[f + 5] - 1, plane[f + 6] - 1));
            }
            return res;
        }

        private static bool Meets(int4 a, int4 b, int g) => a.x - g <= b.z && a.z + g >= b.x && a.y - g <= b.w && a.w + g >= b.y;

        /// The waymarks of the network's marks: the section (records then parts, a record's first part
        /// relative to the parts' start, as Crossings.Plan) and its record count. `avoid`: building and
        /// crossing boxes (x0, z0, x1, z1 inclusive).
        public static int[] Plan(RoadPlan.Net net, IColumns cols, List<int4> avoid, out int count, out Stats st)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var stats = new Stats { marks = net.marks.Count };
            var cache = new Dictionary<long, ColumnSample>();
            ColumnSample S(int x, int z)
            {
                long key = ((long)x << 32) ^ (uint)z;
                if (!cache.TryGetValue(key, out var c)) { c = cols.At(x, z); cache[key] = c; stats.samples++; }
                return c;
            }
            var recs = new List<int>(); var parts = new List<int>();
            var placed = new List<int2>();
            foreach (var m in net.marks)
            {
                int kind = KindOf(in m);
                int reach = kind == CAIRN ? BuildingKit.CAIRN_REACH : BuildingKit.SIGN_REACH;
                int half = kind == CAIRN ? BuildingKit.CAIRN_HALF : 1;
                int2 a = (int2)math.round(m.p);
                bool found = false; int2 at = a; int y0 = 0, baseY = 0; int dist = 0;
                for (int ring = 0; ring <= RINGS && !found; ring++)
                {
                    int nd = ring == 0 ? 1 : 16;
                    for (int i = 0; i < nd && !found; i++)
                    {
                        int r = ring * RING_STEP;
                        int2 c = a + new int2((r * DIRS[2 * i]) >> 10, (r * DIRS[2 * i + 1]) >> 10);
                        // clear of the other waymarks, the buildings and the crossings
                        bool ok = true;
                        foreach (var q in placed) if (math.lengthsq(q - c) < APART * APART) { ok = false; break; }
                        if (!ok) continue;
                        var box = new int4(c.x - reach, c.y - reach, c.x + reach - 1, c.y + reach - 1);
                        foreach (var b in avoid) if (Meets(box, b, CLEAR)) { ok = false; break; }
                        if (!ok) continue;
                        if (!cols.NearLine(c.x, c.y, NEAR_MAX)) continue;
                        // off the drawn path surface (the reach box + 1 voxel)
                        for (int z = box.y - 1; z <= box.w + 1 && ok; z++)
                        for (int x = box.x - 1; x <= box.z + 1 && ok; x++)
                            if (cols.Hit(x, z) != Roads.HIT_NONE) ok = false;
                        if (!ok) continue;
                        // solid dry ground under the disc / the post
                        int lo = int.MaxValue, hi = int.MinValue, mid = int.MinValue;
                        for (int z = c.y - half; z < c.y + half && ok; z++)
                        for (int x = c.x - half; x < c.x + half && ok; x++)
                        {
                            int qx = 2 * (x - c.x) + 1, qz = 2 * (z - c.y) + 1;
                            if (kind == CAIRN && qx * qx + qz * qz > 64) continue;   // the bottom stone's disc
                            var s = S(x, z);
                            if (!cols.Plain(in s)) { ok = false; break; }
                            lo = math.min(lo, s.height); hi = math.max(hi, s.height);
                            if (qx * qx <= 1 && qz * qz <= 1) mid = math.max(mid, s.height);
                        }
                        if (!ok || hi - lo > MAX_STEP) continue;
                        found = true; at = c; y0 = mid + 1; baseY = lo - BURY; dist = r;
                    }
                }
                if (!found)
                {
                    if (kind == CAIRN) stats.dropCairn++; else if (kind == TURNOFF) stats.dropTurnoff++; else stats.dropEntry++;
                    stats.dropped += $"{(kind == CAIRN ? "cairn" : kind == TURNOFF ? "turn-off" : "entry")} ({a.x}, {a.y}); ";
                    continue;
                }
                if (dist > 0) { stats.moved++; stats.maxMoveM = math.max(stats.maxMoveM, dist * 0.1f); }
                placed.Add(at);
                byte biome = S(at.x, at.y).surfBiome;
                int boards = kind == CAIRN ? 0 : math.min(m.dirs, BuildingKit.MAX_BOARDS);
                int b0 = boards > 0 ? BuildingKit.PackDir(m.d0) : 0, b1 = boards > 1 ? BuildingKit.PackDir(m.d1) : 0;
                int top = y0 + (kind == CAIRN ? BuildingKit.CAIRN_H : BuildingKit.SIGN_H) - 1;
                int first = parts.Count / Crossings.PART_INTS;
                parts.Add((kind == CAIRN ? Crossings.PART_CAIRN : Crossings.PART_SIGN) | biome << 8 | boards << 16);
                parts.Add(at.x); parts.Add(at.y); parts.Add(b0 | b1 << 16); parts.Add(0);
                parts.Add(top); parts.Add(baseY); parts.Add(y0);
                recs.Add(at.x - reach); recs.Add(at.y - reach); recs.Add(at.x + reach - 1); recs.Add(at.y + reach - 1);
                recs.Add(baseY); recs.Add(top); recs.Add(first); recs.Add(1 | Crossings.WAYMARK << 24);
                if (kind == CAIRN) stats.cairns++; else if (kind == TURNOFF) stats.turnoffs++; else stats.entries++;
                stats.boards += boards;
            }
            count = recs.Count / Crossings.CROSS_INTS;
            var res = new int[recs.Count + parts.Count];
            recs.CopyTo(res, 0);
            parts.CopyTo(res, recs.Count);
            stats.bytes = res.Length * 4;
            stats.ms = sw.ElapsedMilliseconds;
            st = stats;
            return res;
        }

        /// The world's columns: ShapeField.Sample at texel 1 with the road plane `t` in the view
        /// (roads on: the path dip), the drawn road surface and the centre lines of `t`.
        public sealed class WorldColumns : IColumns
        {
            private readonly TerrainSpec _spec; private readonly MapView _view; private readonly Offsets _o;
            private readonly int* _t;
            public WorldColumns(in TerrainSpec spec, in MapView view)
            {
                _spec = spec; _spec.sitesOn = 1; _spec.townsOn = 1; _spec.roadsOn = 1;
                _view = view; _o = Offsets.For(in _spec); _t = view.town;
            }
            public ColumnSample At(int x, int z) => ShapeField.Sample(in _spec, in _view, in _o, x + 0.5f, z + 0.5f, 1);
            public int Hit(int x, int z) => Roads.Hit(_t, _spec.seed, x, z, 1);
            public bool Plain(in ColumnSample c) => Roads.Plain(in _spec, in c);
            public bool NearLine(int x, int z, int r)
            {
                // the grid lists a piece only in cells within REACH of it: read the 3 x 3 cells round (x, z) (r << 51.2 m)
                int* R = _t + Towns.HDR;
                int gn = R[4], gx = x >> Roads.GRID_SHIFT, gz = z >> Roads.GRID_SHIFT;
                int* start = _t + R[2]; int* list = _t + R[3]; int* seg = _t + R[1];
                for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int cx = gx + dx, cz = gz + dz;
                    if (cx < 0 || cz < 0 || cx >= gn || cz >= gn) continue;
                    int cell = cz * gn + cx;
                    for (int i = start[cell]; i < start[cell + 1]; i++)
                    {
                        int* s = seg + list[i] * Roads.SEG_INTS;
                        if (Roads.KindOf(s) == Roads.SEG_SQUARE ? Roads.InBox(s, x, z, r * 16L) : Roads.Within(s, x, z, r * 16L)) return true;
                    }
                }
                return false;
            }
        }
    }
}
