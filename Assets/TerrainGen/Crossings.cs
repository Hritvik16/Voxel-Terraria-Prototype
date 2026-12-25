// Assets/TerrainGen/Crossings.cs
//
// TASK 275 -- ROADS STEP 3: RIVER CROSSINGS (owner 2026-11-28, "go with all your
// suggestions", task 271's plan step 3). Behind the same `-roads 1` (TerrainSpec.Roads,
// DEFAULT OFF): with it off there is no road section, so nothing here runs.
//
// WHERE: a path (every RoadPlan line piece: route, spur, street, lane) whose centre line
// passes over still water -- a river channel, a river LIP (drawn as water), a lake or a
// pond / pocket stream -- CROSSES it. The plan reads the columns themselves
// (ShapeField.Sample at every voxel column the centre line steps through, with the road
// section in the view), never a place or a seed constant:
//   wet      water over the ground (water > height) or a river lip (lipLo != 0)
//   level    the top water voxel (a lip: its top), bed = the ground under it
//   depth    water - height (a lip: 0: it is solid and only drawn as water)
// A RUN is a stretch of wet columns along one piece; dry gaps of <= GAP_MERGE (2 m) inside
// it join it. DEDUP (271 counted 2 m samples, so a path running beside a river counted
// many times): runs whose centre-line spans come within JOIN (2 m) of each other -- the
// next piece of the same path, a parallel path, a path grazing the same channel twice --
// are ONE crossing (union-find).
// KIND per crossing (the owner's rule): the deepest wet column <= FORD_MAX_DEPTH (0.6 m)
// -> STEPPING STONES of the biome's rock (BuildingKit.Stone), else a PLANK BRIDGE of the
// biome's kit wood (BuildingKit.Wood). NOTE (data, not a choice): a river channel's centre
// is SHAPED_EDGE + SHAPED_SHELF x half width >= 7.5 voxels deep by construction (Rivers.cs),
// so a path that reaches a river's middle always gets a bridge; stones go on ponds' streams
// (<= 0.35 m) and where a path only grazes a channel's shallow edge.
//
// STONES: along each run's span at most every STONE_PITCH (1 m), jittered +-STONE_JITTER across
// by a hash, only on a wet column (else the run's nearest wet column within half a pitch),
// never closer than STONE_MIN_SEP to another; a disc of
// radius STONE_R (0.7 m wide) from under the deepest bed round it up to ITS OWN level +
// STONE_RISE (0.2 m; a hash takes 0.1 m off), rounded shoulder. Per-stone tops, so a ford
// over a sloping river or a lip step keeps every stone just above its own water.
// BRIDGE: one flat deck at the crossing's highest level + DECK_RISE (two plank voxels,
// 0.2 m of air over the water), DECK_HW (1.2 m) either side of the line; rails (posts every
// POST_PITCH, a top rail RAIL_H up) on both edges; piers (every PIER_PITCH under the rails)
// down to under the deepest bed. One straight deck when every wet column lies within
// CHORD_TOL of the chord between the crossing's farthest run ends, else one deck per run
// (round ends at a JOINT: where the path's next piece goes on in the water). Each OUTER end runs on along its line until the
// ground (path dip included) reaches the deck - END_STEP, at most EXT_MAX (6 m): the deck
// lands on the bank. A LOW bank (a floodplain at the water's level, a lower step) never gets
// there: the deck ends at the first dry column where a RAMP fits -- the planks come down 1
// voxel per 2 to 1 voxel over that column's ground, the whole ramp over dry columns past the
// water (part bits 18-24 / 25-31: the drop at end a / b). The water, the river bed and the routes are not changed: stones,
// decks and piers are GENERATED VOXELS laid over the terrain (as BuildingKit's buildings),
// so every column sample is the same with or without them.
//
// THE SECTION (rule 11: a few KB, built once per world, read-only): appended to the road
// plane; the road header's free slots hold [5] crossings, [6] their offset, [7] the parts'
// offset (0 = none: every older plane reads as "no crossings").
//   crossing  CROSS_INTS: x0, z0, x1, z1 (inclusive box), yLo, yHi, first part, parts | kind << 24
//   part      PART_INTS:  kind | biome << 8 | round ends << 16, ax, az, bx, bz, top, base, len (deck) / radius (stone)
// PER VOXEL (Claim, Burst-safe, integers only): the first part of the first crossing whose
// box holds the voxel decides; LOD 0 (shift 0), the point query and FarQuery call it
// directly, the shells through Coarse (the sample point, else the highest claimed voxel of
// the coarse cell's stride-2 sub-grid, = Towns.CoarseRole). Band limit: a part drops out
// where the texel is over its half width (stones from shell 2, decks from shell 4), as the
// paths do. The column top (the chunk passes' air fast path) is raised by TopOver.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Mathematics;

namespace TerrainGen
{
    public static unsafe class Crossings
    {
        public const int R_COUNT = 5, R_CROSS = 6, R_PARTS = 7;
        public const int CROSS_INTS = 8, PART_INTS = 8;
        public const int PART_STONE = 0, PART_DECK = 1;
        public const int FORD = 0, BRIDGE = 1;
        /// Task 276: waymarks ride in the same record list (Waymarks.cs): record kind WAYMARK, one
        /// part each, PART_CAIRN / PART_SIGN: [0] kind | biome << 8 | boards << 16, [1] cx, [2] cz,
        /// [3] board 0 | board 1 << 16 (BuildingKit.PackDir), [4] board 2, [5] top, [6] base, [7] y0.
        /// They follow the crossings; Count() is crossings + waymarks.
        public const int PART_CAIRN = 2, PART_SIGN = 3, WAYMARK = 2;
        /// The owner's rule: stones where the water is <= 0.6 m deep.
        public const int FORD_MAX_DEPTH = 6;
        /// A dry gap of up to 2 m inside a run joins it; runs within 2 m are one crossing.
        public const int GAP_MERGE = 20, JOIN = 20;
        public const int STONE_R = 3, STONE_PITCH = 10, STONE_RISE = 2, STONE_JITTER = 2, STONE_MIN_SEP = 7;
        public const int DECK_HW = 12, DECK_RISE = 4, DECK_THICK = 2, RAIL_H = 9, POST_PITCH = 15, PIER_PITCH = 30;
        public const int END_STEP = 2, EXT_MAX = 60, CHORD_TOL = 8, RAMP_MAX = 29;
        private const uint SALT = 0x6B7C0F3Du;

        // ------------------------------------------------------------------
        // Per voxel (Burst-safe, integer)
        // ------------------------------------------------------------------

        /// Crossings in plane t (0 without a road section or without crossings).
        public static int Count(int* t) => Roads.Has(t) ? t[Towns.HDR + R_COUNT] : 0;
        public static int Count(int[] t) => Roads.Has(t) ? t[Towns.HDR + R_COUNT] : 0;

        /// Does part p claim voxel (x, y, z) at footprint `texel`? g = its GenMat.
        public static bool PartVoxel(int* p, int x, int y, int z, int texel, out byte g)
        {
            g = GenMat.Air;
            int kind = p[0] & 255;
            byte biome = (byte)((p[0] >> 8) & 255);
            int top = p[5];
            if (y < p[6]) return false;
            if (kind >= PART_CAIRN)   // task 276: a waymark (band limit: its half width, 0.4 m / 0.1 m)
            {
                if (y > top || texel > (kind == PART_CAIRN ? BuildingKit.CAIRN_HALF : 2)) return false;
                bool on = kind == PART_CAIRN
                    ? BuildingKit.CairnVoxel(p[1], p[2], p[7], p[6], x, y, z)
                    : BuildingKit.SignVoxel(p[1], p[2], p[7], p[6], (p[0] >> 16) & 3, p[3] & 0xFFFF, (p[3] >> 16) & 0xFFFF, p[4], x, y, z);
                if (!on) return false;
                g = kind == PART_CAIRN ? BuildingKit.Stone(biome) : BuildingKit.Wood(biome);
                return true;
            }
            if (kind == PART_STONE)
            {
                int r = p[7];
                if (texel > r || y > top) return false;
                long dx = x - p[1], dz = z - p[2], d2 = dx * dx + dz * dz;
                if (d2 > (long)r * r + r) return false;
                if (y == top && d2 > (long)(r - 1) * (r - 1) + (r - 1)) return false;   // the rounded shoulder
                g = BuildingKit.Stone(biome);
                return true;
            }
            int hw = DECK_HW;
            if (texel > hw || y > top + RAIL_H) return false;
            long ax = p[1], az = p[2], bx = p[3], bz = p[4];
            long ddx = bx - ax, ddz = bz - az, qx = x - ax, qz = z - az;
            long len2 = ddx * ddx + ddz * ddz, dot = qx * ddx + qz * ddz, cr = qx * ddz - qz * ddx;
            long hw2 = (long)hw * hw;
            bool rect = len2 > 0 && dot >= 0 && dot <= len2 && cr * cr <= hw2 * len2;
            int flags = (p[0] >> 16) & 3;
            bool cap = (((flags & 1) != 0 || len2 == 0) && dot <= 0 && qx * qx + qz * qz <= hw2)
                    || ((flags & 2) != 0 && dot >= len2 && (x - bx) * (x - bx) + (z - bz) * (z - bz) <= hw2);
            if (!rect && !cap) return false;
            g = BuildingKit.Wood(biome);
            int len = math.max(1, p[7]);
            if (rect)
            {
                // a RAMP at a low end: the planks come down 1 voxel per 2 to that end's drop
                long uu = dot / len, rA = ((p[0] >> 18) & 127) - (uu >> 1), rB = ((p[0] >> 25) & 127) - ((len - uu) >> 1);
                top -= (int)math.max(0L, math.max(rA, rB));
            }
            if (y > top - DECK_THICK && y <= top) return true;                      // the planks
            if (!rect || cr * cr <= (long)(hw - 2) * (hw - 2) * len2) return false;  // rails and piers: the outer 2 voxels
            long u = dot / len;                                                      // along the deck, voxels
            if (y > top)
            {
                bool post = u % POST_PITCH < 2 || u >= len - 1;
                return post || y >= top + RAIL_H - 1;                                // posts + the top rail
            }
            return u % PIER_PITCH < 2;                                               // a pier, down to the base
        }

        /// The crossing voxel at v (footprint texel): the first part of the first crossing
        /// whose box holds v. t must have a road section (Count > 0).
        public static bool Claim(int* t, int3 v, int texel, out byte g)
        {
            g = GenMat.Air;
            int* R = t + Towns.HDR;
            int n = R[R_COUNT];
            int* C = t + R[R_CROSS]; int* P = t + R[R_PARTS];
            for (int k = 0; k < n; k++)
            {
                int* c = C + k * CROSS_INTS;
                if (v.x < c[0] || v.x > c[2] || v.z < c[1] || v.z > c[3] || v.y < c[4] || v.y > c[5]) continue;
                int first = c[6], cnt = c[7] & 0xFFFFFF;
                for (int i = first; i < first + cnt; i++)
                    if (PartVoxel(P + i * PART_INTS, v.x, v.y, v.z, texel, out g)) return true;
            }
            return false;
        }

        /// A coarse voxel (sample point p, shell shift, sample offset half): the sample point's
        /// claim, else the highest claim on the cell's stride-2 sub-grid (y high to low, then z,
        /// x) -- Towns.CoarseRole's rule. shift 0 = Claim at p.
        public static bool Coarse(int* t, int3 p, int shift, int half, out byte g)
        {
            int texel = 1 << shift;
            if (Claim(t, p, texel, out g)) return true;
            if (shift <= 0) return false;
            int cnt = 1 << (shift - 1);
            int3 s0 = p - half + (half & 1);
            for (int j = cnt - 1; j >= 0; j--)
            for (int kz = 0; kz < cnt; kz++)
            for (int kx = 0; kx < cnt; kx++)
                if (Claim(t, s0 + new int3(kx, j, kz) * 2, texel, out g)) return true;
            return false;
        }

        /// The highest crossing voxel over footprint [x0, x1] x [z0, z1], or int.MinValue.
        public static int TopOver(int* t, int x0, int z0, int x1, int z1)
        {
            int n = Count(t), top = int.MinValue;
            if (n <= 0) return top;
            int* C = t + t[Towns.HDR + R_CROSS];
            for (int k = 0; k < n; k++)
            {
                int* c = C + k * CROSS_INTS;
                if (c[2] < x0 || c[0] > x1 || c[3] < z0 || c[1] > z1) continue;
                top = math.max(top, c[5]);
            }
            return top;
        }

        /// Task 276: a waymark's box grown by r holds column (x, z) (Roads.NoTree: no trunk there).
        public static bool NearMark(int* t, int x, int z, int r)
        {
            int n = Count(t);
            if (n <= 0) return false;
            int* C = t + t[Towns.HDR + R_CROSS];
            for (int k = n - 1; k >= 0; k--)   // waymarks follow the crossings
            {
                int* c = C + k * CROSS_INTS;
                if ((c[7] >> 24) != WAYMARK) break;
                if (x >= c[0] - r && x <= c[2] + r && z >= c[1] - r && z <= c[3] + r) return true;
            }
            return false;
        }

        // ------------------------------------------------------------------
        // The plan (managed, once per world)
        // ------------------------------------------------------------------

        public struct Col { public int ground, water, lipLo; }
        public static bool Wet(in Col c) => (c.water != ColumnSample.NO_WATER_Y && c.water > c.ground) || c.lipLo != 0;
        public static int Level(in Col c) => c.lipLo != 0 ? c.ground : c.water;
        public static int Bed(in Col c) => c.lipLo != 0 ? c.lipLo - 1 : c.ground;
        public static int Depth(in Col c) => c.lipLo != 0 ? 0 : c.water - c.ground;

        /// What the plan reads: a column (texel 1, the road section in force), a cheap exact
        /// "no water can be here" test, and the biome whose palette a crossing wears.
        public interface IColumns
        {
            Col At(int x, int z);
            bool MaybeWet(int x, int z);
            byte Biome(int x, int z);
        }

        public struct Stats
        {
            public int pieces, samples, wetSamples, runs, crossings, fords, bridges, stones, decks, straight, endsExtended, endsRamped, maxRampDrop, endsShort, maxEndGap, maxEndRise, bytes;
            public int riverWet, lipWet, maxDepth;
            public float deckM, longestDeckM, longestFordM;
            public string shortEnds;   // each deck end that did not reach the bank: (x, z) deck top, ground, run
            public long ms;
            public string Line() =>
                $"{crossings} crossings ({fords} stepping-stone fords, {bridges} plank bridges) from {runs} wet runs on {pieces} pieces; " +
                $"{stones} stones, {decks} decks ({straight} straight), {deckM:F1} m of deck (longest {longestDeckM:F1} m), longest ford {longestFordM:F1} m; " +
                $"deck ends landed {endsExtended}, ramped down to a low bank {endsRamped} (largest {maxRampDrop / 10f:F1} m), short {endsShort} (largest drop {maxEndGap / 10f:F1} m); largest rise onto a bank {maxEndRise / 10f:F1} m; " +
                $"{samples} columns sampled, {wetSamples} wet ({lipWet} lips), deepest {maxDepth / 10f:F1} m; section {bytes} B; {ms} ms";
        }

        private sealed class Run { public int seg; public int2 a, b, dir; public List<int2> wet = new List<int2>(); }

        private static bool Touch(int2 a, int2 b) => math.cmax(math.abs(a - b)) <= 2;

        private static int2 Lerp(int2 a, int2 b, int i, int n)
            => n == 0 ? a : new int2(a.x + (int)((long)(b.x - a.x) * i / n), a.y + (int)((long)(b.y - a.y) * i / n));

        private static float SegSegDist(float2 a, float2 b, float2 c, float2 d)
        {
            float2 r = b - a, s = d - c;
            float den = r.x * s.y - r.y * s.x;
            if (math.abs(den) > 1e-6f)
            {
                float2 ca = c - a;
                float t = (ca.x * s.y - ca.y * s.x) / den, u = (ca.x * r.y - ca.y * r.x) / den;
                if (t >= 0f && t <= 1f && u >= 0f && u <= 1f) return 0f;
            }
            return math.min(math.min(math.distance(RoadPlan.Closest(a, b, c), c), math.distance(RoadPlan.Closest(a, b, d), d)),
                            math.min(math.distance(RoadPlan.Closest(c, d, a), a), math.distance(RoadPlan.Closest(c, d, b), b)));
        }

        /// The crossings of the network's line pieces: the section to append (crossings, then
        /// parts; offsets relative to the parts' start) and its crossing count.
        public static int[] Plan(List<RoadPlan.Seg> segs, IColumns cols, uint seed, out int count, out Stats st)
        {
            st = default;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var cache = new Dictionary<long, Col>();
            var stats = st;
            Col S(int x, int z)
            {
                long key = ((long)x << 32) ^ (uint)z;
                if (!cache.TryGetValue(key, out var c)) { c = cols.At(x, z); cache[key] = c; stats.samples++; }
                return c;
            }
            bool W(int2 p) => cols.MaybeWet(p.x, p.y) && Wet(S(p.x, p.y));

            // 1. wet runs along every line piece (the integer stepping of Roads.Append's ends)
            var runs = new List<Run>();
            for (int si = 0; si < segs.Count; si++)
            {
                var s = segs[si];
                int2 a = new int2((int)math.round(s.a.x), (int)math.round(s.a.y)), b = new int2((int)math.round(s.b.x), (int)math.round(s.b.y));
                int n = math.max(math.abs(b.x - a.x), math.abs(b.y - a.y));
                if (n == 0) continue;
                stats.pieces++;
                int2 dir = b - a;
                int j0 = -1, last = -1;
                var wet = new List<int2>();
                void Close()
                {
                    if (j0 < 0) return;
                    var r = new Run { seg = si, a = Lerp(a, b, j0, n), b = Lerp(a, b, last, n), dir = dir };
                    r.wet.AddRange(wet);
                    runs.Add(r);
                    wet.Clear(); j0 = -1;
                }
                for (int j = 0; j <= n; j++)
                {
                    int2 p = Lerp(a, b, j, n);
                    if (!W(p)) continue;
                    if (j0 >= 0 && j - last > GAP_MERGE) Close();
                    if (j0 < 0) j0 = j;
                    last = j;
                    wet.Add(p);
                }
                Close();
            }
            stats.runs = runs.Count;

            // 2. dedup: runs within JOIN of each other are one crossing
            int nr = runs.Count;
            var parent = new int[nr];
            for (int i = 0; i < nr; i++) parent[i] = i;
            int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
            for (int i = 0; i < nr; i++)
            for (int j = i + 1; j < nr; j++)
                if (SegSegDist(runs[i].a, runs[i].b, runs[j].a, runs[j].b) <= JOIN) { int x = Find(i), y = Find(j); if (x != y) parent[math.max(x, y)] = math.min(x, y); }
            var comps = new List<List<Run>>();
            var compOf = new Dictionary<int, int>();
            for (int i = 0; i < nr; i++)
            {
                int r = Find(i);
                if (!compOf.TryGetValue(r, out int ci)) { ci = comps.Count; compOf[r] = ci; comps.Add(new List<Run>()); }
                comps[ci].Add(runs[i]);
            }

            // 3. per crossing: kind, parts
            var cross = new List<int>();
            var parts = new List<int>();
            foreach (var comp in comps)
            {
                var pts = new List<int2>();
                var seen = new HashSet<long>();
                foreach (var r in comp) foreach (var p in r.wet) if (seen.Add(((long)p.x << 32) ^ (uint)p.y)) pts.Add(p);
                int maxDepth = 0, maxLevel = int.MinValue, minBed = int.MaxValue;
                foreach (var p in pts)
                {
                    var c = S(p.x, p.y);
                    stats.wetSamples++;
                    if (c.lipLo != 0) stats.lipWet++; else stats.riverWet++;
                    maxDepth = math.max(maxDepth, Depth(in c)); maxLevel = math.max(maxLevel, Level(in c)); minBed = math.min(minBed, Bed(in c));
                }
                stats.maxDepth = math.max(stats.maxDepth, maxDepth);
                int2 mid = pts[pts.Count / 2];
                byte biome = cols.Biome(mid.x, mid.y);
                int kind = maxDepth > FORD_MAX_DEPTH ? BRIDGE : FORD;
                int firstPart = parts.Count / PART_INTS;
                int x0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, z1 = int.MinValue, yLo = int.MaxValue, yHi = int.MinValue;
                void Box(int ax, int az, int bx, int bz, int pad, int lo, int hi)
                {
                    x0 = math.min(x0, math.min(ax, bx) - pad); x1 = math.max(x1, math.max(ax, bx) + pad);
                    z0 = math.min(z0, math.min(az, bz) - pad); z1 = math.max(z1, math.max(az, bz) + pad);
                    yLo = math.min(yLo, lo); yHi = math.max(yHi, hi);
                }
                if (kind == FORD)
                {
                    stats.fords++;
                    var stones = new List<int2>();
                    float fordLen = 0f;
                    foreach (var r in comp)
                    {
                        float len = math.distance((float2)r.a, (float2)r.b);
                        fordLen += len;
                        int k = math.max(1, (int)math.ceil(len / STONE_PITCH));
                        bool alongX = math.abs(r.dir.x) >= math.abs(r.dir.y);
                        for (int i = 0; i <= k; i++)
                        {
                            int2 c = Lerp(r.a, r.b, i, k);
                            int jit = (int)(Ores.Hash(seed ^ SALT, c.x, 0, c.y) % (2u * STONE_JITTER + 1u)) - STONE_JITTER;
                            int2 cj = alongX ? new int2(c.x, c.y + jit) : new int2(c.x + jit, c.y);
                            if (!W(cj))
                            {
                                if (W(c)) cj = c;
                                else
                                {
                                    // a dry gap inside the run: the run's nearest wet column, within half a pitch
                                    int bestD = (STONE_PITCH / 2) * (STONE_PITCH / 2) + 1; bool found = false;
                                    foreach (var q in r.wet) { int2 e = q - c; int d2 = e.x * e.x + e.y * e.y; if (d2 < bestD) { bestD = d2; cj = q; found = true; } }
                                    if (!found) continue;
                                }
                            }
                            bool close = false;
                            foreach (var q in stones) if (math.lengthsq(q - cj) < STONE_MIN_SEP * STONE_MIN_SEP) { close = true; break; }
                            if (close) continue;
                            stones.Add(cj);
                            var col = S(cj.x, cj.y);
                            int top = Level(in col) + STONE_RISE - (int)(Ores.Hash(seed ^ SALT, cj.x, 1, cj.y) & 1u);
                            int bed = Bed(in col);
                            for (int d = 0; d < 4; d++)
                            {
                                int2 q = cj + (d == 0 ? new int2(STONE_R, 0) : d == 1 ? new int2(-STONE_R, 0) : d == 2 ? new int2(0, STONE_R) : new int2(0, -STONE_R));
                                var cq = S(q.x, q.y);
                                bed = math.min(bed, Wet(in cq) ? Bed(in cq) : cq.ground);
                            }
                            int baseY = bed - 2;   // the 5 samples miss the disc's diagonals by < 1 voxel on a 0.5 shelf
                            parts.Add(PART_STONE | biome << 8); parts.Add(cj.x); parts.Add(cj.y); parts.Add(cj.x); parts.Add(cj.y);
                            parts.Add(top); parts.Add(baseY); parts.Add(STONE_R);
                            Box(cj.x, cj.y, cj.x, cj.y, STONE_R, baseY, top);
                            stats.stones++;
                        }
                    }
                    stats.longestFordM = math.max(stats.longestFordM, fordLen * 0.1f);
                }
                else
                {
                    stats.bridges++;
                    int top = maxLevel + DECK_RISE, baseY = minBed - 1;
                    // one straight deck when every wet column lies near the chord of the farthest run ends
                    var ends = new List<int2>();
                    foreach (var r in comp) { ends.Add(r.a); ends.Add(r.b); }
                    int2 A = ends[0], B = ends[0]; float best = -1f;
                    for (int i = 0; i < ends.Count; i++)
                    for (int j = i + 1; j < ends.Count; j++)
                    {
                        float d = math.distancesq((float2)ends[i], (float2)ends[j]);
                        if (d > best) { best = d; A = ends[i]; B = ends[j]; }
                    }
                    bool straight = true;
                    foreach (var p in pts) if (math.distance(RoadPlan.Closest(A, B, p), p) > CHORD_TOL) { straight = false; break; }
                    var lines = new List<(int2 a, int2 b, int2 dir, int flags)>();
                    if (straight) { lines.Add((A, B, math.any(A != B) ? B - A : comp[0].dir, 0)); stats.straight++; }
                    else
                    {
                        foreach (var r in comp)
                        {
                            int f = 0;
                            foreach (var q in comp)   // a JOINT: the path's next piece goes on from this end in the water
                            {
                                if (q == r) continue;
                                if (Touch(r.a, q.a) || Touch(r.a, q.b)) f |= 1;
                                if (Touch(r.b, q.a) || Touch(r.b, q.b)) f |= 2;
                            }
                            lines.Add((r.a, r.b, math.any(r.a != r.b) ? r.b - r.a : r.dir, f));
                        }
                    }
                    foreach (var (la, lb, ldir, flags) in lines)
                    {
                        float2 u = math.normalize((float2)ldir);
                        int2 Extend(int2 e, float2 away, out int drop)
                        {
                            drop = 0;
                            int lastWet = 0, rampDrop = -1; int2 rampAt = e;
                            for (int t = 1; t <= EXT_MAX; t++)
                            {
                                int2 q = (int2)math.round((float2)e + away * t);
                                var c = S(q.x, q.y);
                                if (Wet(in c)) { lastWet = t; continue; }
                                if (c.ground >= top - END_STEP)
                                {
                                    stats.endsExtended++;
                                    stats.maxEndRise = math.max(stats.maxEndRise, c.ground - top);
                                    return q;
                                }
                                // a low bank: the first column where a RAMP (1 voxel down per 2, to 1 voxel
                                // over this ground) fits with the whole ramp over dry columns past the water;
                                // taken only if no bank within EXT_MAX reaches the deck
                                int d = top - 1 - c.ground;
                                if (rampDrop < 0 && d <= RAMP_MAX && 2 * d <= t - lastWet - 1) { rampDrop = d; rampAt = q; }
                            }
                            if (rampDrop >= 0)   // its ramp lay over dry columns when it was found
                            {
                                drop = rampDrop;
                                stats.endsRamped++;
                                stats.maxRampDrop = math.max(stats.maxRampDrop, rampDrop);
                                return rampAt;
                            }
                            int2 qe = (int2)math.round((float2)e + away * EXT_MAX);
                            stats.endsShort++;
                            var ce = S(qe.x, qe.y);
                            stats.maxEndGap = math.max(stats.maxEndGap, top - ce.ground);
                            string prof = "";
                            for (int t = 0; t <= EXT_MAX; t += 10) { int2 q = (int2)math.round((float2)e + away * t); var c = S(q.x, q.y); prof += $" {c.ground}{(Wet(in c) ? "w" + c.water : "")}"; }
                            stats.shortEnds += $"({qe.x}, {qe.y}) top {top} ground {ce.ground}{(Wet(in ce) ? " WET" : "")}, every 1 m:{prof}; ";
                            return qe;
                        }
                        int dropA = 0, dropB = 0;
                        int2 da = (flags & 1) != 0 ? la : Extend(la, -u, out dropA), db = (flags & 2) != 0 ? lb : Extend(lb, u, out dropB);
                        int len = (int)math.round(math.distance((float2)da, (float2)db));
                        parts.Add(PART_DECK | biome << 8 | flags << 16 | dropA << 18 | dropB << 25); parts.Add(da.x); parts.Add(da.y); parts.Add(db.x); parts.Add(db.y);
                        parts.Add(top); parts.Add(baseY); parts.Add(len);
                        Box(da.x, da.y, db.x, db.y, DECK_HW, baseY, top + RAIL_H);
                        stats.decks++;
                        stats.deckM += len * 0.1f;
                        stats.longestDeckM = math.max(stats.longestDeckM, len * 0.1f);
                    }
                }
                int nParts = parts.Count / PART_INTS - firstPart;
                if (nParts == 0) { if (kind == FORD) stats.fords--; else stats.bridges--; continue; }
                cross.Add(x0); cross.Add(z0); cross.Add(x1); cross.Add(z1); cross.Add(yLo); cross.Add(yHi); cross.Add(firstPart); cross.Add(nParts | kind << 24);
            }
            count = cross.Count / CROSS_INTS;
            stats.crossings = count;
            var res = new int[cross.Count + parts.Count];
            cross.CopyTo(res, 0);
            parts.CopyTo(res, cross.Count);
            stats.bytes = res.Length * 4;
            stats.ms = sw.ElapsedMilliseconds;
            st = stats;
            return res;
        }

        /// Task 276: two sections (records then parts, first parts relative) as one: a's records, b's
        /// records (their first parts moved past a's parts), a's parts, b's parts.
        public static int[] Merge(int[] a, int na, int[] b, int nb)
        {
            int ar = na * CROSS_INTS, br = nb * CROSS_INTS, aParts = (a.Length - ar) / PART_INTS;
            var res = new int[a.Length + b.Length];
            Array.Copy(a, 0, res, 0, ar);
            Array.Copy(b, 0, res, ar, br);
            for (int k = 0; k < nb; k++) res[ar + k * CROSS_INTS + 6] += aParts;
            Array.Copy(a, ar, res, ar + br, a.Length - ar);
            Array.Copy(b, br, res, ar + br + (a.Length - ar), b.Length - br);
            return res;
        }

        /// The road plane with the crossing section appended (header slots [5]..[7]).
        public static int[] Append(int[] plane, int[] section, int count)
        {
            if (!Roads.Has(plane) || plane[Towns.HDR + R_COUNT] != 0) throw new ArgumentException("Crossings.Append needs a road plane without crossings");
            if (count == 0) return plane;
            var res = new int[plane.Length + section.Length];
            Array.Copy(plane, res, plane.Length);
            Array.Copy(section, 0, res, plane.Length, section.Length);
            res[Towns.HDR + R_COUNT] = count;
            res[Towns.HDR + R_CROSS] = plane.Length;
            res[Towns.HDR + R_PARTS] = plane.Length + count * CROSS_INTS;
            return res;
        }

        /// The world's columns for the plan: ShapeField.Sample at texel 1 with the road plane in
        /// the view and the roads on (the path dip on the banks), height + water only.
        public sealed class WorldColumns : IColumns
        {
            private readonly TerrainSpec _spec; private readonly MapView _view; private readonly Offsets _o;
            public WorldColumns(in TerrainSpec spec, in MapView view)
            {
                _spec = spec; _spec.sitesOn = 1; _spec.townsOn = 1; _spec.roadsOn = 1;
                _view = view; _o = Offsets.For(in _spec);
            }
            public Col At(int x, int z)
            {
                var c = ShapeField.Sample(in _spec, in _view, in _o, x + 0.5f, z + 0.5f, 1, false);
                return new Col { ground = c.height, water = c.water, lipLo = c.lipLo };
            }
            public byte Biome(int x, int z) => ShapeField.Sample(in _spec, in _view, in _o, x + 0.5f, z + 0.5f, 1).surfBiome;
            /// False only where no water can stand: no lake / river map cell within 2 cells
            /// (a river's channel stays within one cell of its cells, Rivers.MEANDER_REACH),
            /// no pond in the column's pocket-plane cell (FluidPockets.Apply reads only that
            /// cell) and no pocket-stream record box over it (PocketStreams.Column's own test).
            public bool MaybeWet(int x, int z)
            {
                var v = _view;
                if (v.waterClass == null) return true;
                int cv = (int)v.cellVoxels, n = v.cells;
                int cx = x / cv, cz = z / cv;
                for (int dz = -2; dz <= 2; dz++)
                for (int dx = -2; dx <= 2; dx++)
                {
                    int qx = cx + dx, qz = cz + dz;
                    if (qx < 0 || qz < 0 || qx >= n || qz >= n) continue;
                    if (v.waterClass[qz * n + qx] != Hydrology.DRY) return true;
                }
                if (v.pocket != null && _spec.Pockets)
                {
                    int pn = FluidPockets.PlaneCells(in _spec), pcx = x >> FluidPockets.CELL_SHIFT, pcz = z >> FluidPockets.CELL_SHIFT;
                    if ((uint)pcx < (uint)pn && (uint)pcz < (uint)pn && v.pocket[(pcz * pn + pcx) * FluidPockets.STRIDE + 3] != 0) return true;
                }
                int* s = v.stream;
                if (s != null)
                {
                    int G = s[1], gx = x >> PocketStreams.GRID_SHIFT, gz = z >> PocketStreams.GRID_SHIFT;
                    if ((uint)gx < (uint)G && (uint)gz < (uint)G)
                    {
                        int lo = s[PocketStreams.HEAD + gz * G + gx], hi = s[PocketStreams.HEAD + gz * G + gx + 1];
                        int ids = PocketStreams.HEAD + G * G + 1;
                        for (int k = lo; k < hi; k++)
                        {
                            int* rec = s + s[ids + k];
                            if (x >= rec[2] - 2 && z >= rec[3] - 2 && x <= rec[4] + 2 && z <= rec[5] + 2) return true;
                        }
                    }
                }
                return false;
            }
        }

        /// The world's crossings: plans them on `plane` (a road plane without crossings, pinned
        /// here for the samples) and returns the plane with the section appended.
        public static int[] Build(in TerrainSpec spec, MapView view, int[] plane, RoadPlan.Net net, out Stats st)
            => Build(in spec, view, plane, net, true, true, out st, out _);

        /// Task 276: + the waymarks (after the crossings, clear of them). `crossings` / `waymarks`
        /// false = that part left out (the `-crossings 0` / `-waymarks 0` cost arms).
        public static int[] Build(in TerrainSpec spec, MapView view, int[] plane, RoadPlan.Net net, bool crossings, bool waymarks,
                                  out Stats st, out Waymarks.Stats wst)
        {
            st = default; wst = default;
            var h = GCHandle.Alloc(plane, GCHandleType.Pinned);
            try
            {
                view.town = (int*)h.AddrOfPinnedObject();
                int n = 0;
                var sec = crossings ? Plan(net.segs, new WorldColumns(in spec, in view), spec.seed, out n, out st) : new int[0];
                int sb = sec.Length * 4;
                if (waymarks)
                {
                    var avoid = Waymarks.BuildingBoxes(plane);
                    for (int k = 0; k < n; k++) avoid.Add(new int4(sec[k * CROSS_INTS], sec[k * CROSS_INTS + 1], sec[k * CROSS_INTS + 2], sec[k * CROSS_INTS + 3]));
                    var marks = Waymarks.Plan(net, new Waymarks.WorldColumns(in spec, in view), avoid, out int nm, out wst);
                    sec = Merge(sec, n, marks, nm);
                    n += nm;
                }
                var res = Append(plane, sec, n);
                if (crossings) st.bytes = sb;
                return res;
            }
            finally { h.Free(); }
        }
    }
}
