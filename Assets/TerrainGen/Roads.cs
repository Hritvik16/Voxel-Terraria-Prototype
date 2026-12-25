// Assets/TerrainGen/Roads.cs
//
// TASK 271b -- ROADS STEP 1: PATHS IN THE WORLD (owner 2026-11-28, "go with all your
// suggestions": Q-R1 (a) paths in the biome's own soil). Behind `-roads 1` =
// TerrainSpec.roadsOn (needs the towns), DEFAULT OFF: with it off nothing here runs
// and every byte is as before (RoadTests pins it).
//
// RoadPlan (task 271's prototype, moved here from RoadPlanTests unchanged) builds the
// network from the records: every route centre line, the area links, one spur per
// settlement (a Dijkstra on the 8 m map with the routes' cell cost, Climb x5), pruned
// to the parts that join settlements, cut at the town / frontier / village discs (an
// outpost keeps its path to the centre). Managed, once per world (WorldMap.EnsureTowns),
// like Routes and Sites. Task 271c (step 2): layout = true in the world -- the square, the
// streets and lanes (gravel, Q-R1 (a)) and the buildings re-placed along them (the same
// programs; WorldMap.WithRoads puts them in the town plane instead of the ring rule's).
//
// THE SECTION (Roads.Append): the segments go into the TOWN PLANE, which already
// reaches every consumer (LOD 0, shells, the point query, the far band; the far band's
// 8 m texel drops the path, the band limit below). With a road section the plane's site offset [2] is HDR + ROAD_HDR (without
// one it is HDR, so an old plane reads as "no roads"); [HDR..] holds
//   [0] pieces, [1] piece offset, [2] grid start offset, [3] grid list offset, [4] grid side.
// A PIECE is SEG_INTS ints (ax, az, bx, bz, kind) in integer voxels, at most MAX_PIECE
// long (longer segments are split evenly: the integer products below stay in range).
// THE GRID: 2^GRID_SHIFT voxel cells (51.2 m; the plan's "64 m" rounded to a power of
// two, the hard rule for coordinate math), CSR lists: a piece is listed in every cell
// its box grown by REACH (2.5 m) touches, so a lookup reads ONE cell.
//
// PER COLUMN (Apply, ShapeField.Sample right after Towns.Apply, so every path agrees):
// a plain land column (above the sea, not under still water, no stamp, ledge, river lip
// or opening -- Trees2.SiteOk's set) whose centre lies within PATH_HW (1.5 m) + the WORN
// EDGE (+-0.3 m: an integer value noise on a 1.6 m lattice, a function of the column)
// of a piece is ON THE PATH: GroundRules.PATH_BIT, which GroundRules.Column keeps unless
// the slot is steep / bare or the 6 m slope is over 30 deg (the steep slot wins), and
// which makes the skin and soil the biome's soil (Q-R1 (a): forest loam, jungle mud,
// savanna red earth, desert packed sand, snow packed ice, badlands hardpan). Within
// DIP_HW (1 m) of the centre line the ground is 1 voxel (0.1 m) lower: a worn track.
// No path under water: a river crossing keeps its bed (fords and bridges are step 3).
// Band limit: a 3 m path drops out where the footprint is over half its width (cover
// texel > 1.5 m: shells 4+ and the far band), as the noise octaves do.
// TREES (Trees.Build, Trees2.Site): no tree whose trunk stands within TREE_CLEAR (2.5 m)
// of a path centre line -- per tree, not per 8 m cell, so no wide lanes are cut.
// All per-column geometry is integer (squared distances, no division by a float).
using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Mathematics;

namespace TerrainGen
{
    public static class RoadPlan
    {
        public const int PATH_HW = 15;            // 3 m path
        public const int LANE_HW = 15;            // 3 m lane inside a site
        public const int SNAP = 300;              // 30 m (the core of a 60 m route corridor): a later route's point joins an earlier route's node
        public const int SETBACK = 10;            // 1 m between a street edge and a building box
        public const int FRONT_GAP = 30;          // 3 m between building boxes (doors face the street now)
        public const int JUNCTION_MERGE = 300;    // 30 m
        public const int SPUR_CLIMB_MUL = 5;      // Climb / Sheer cells cost 5x more on a spur (the route lines are eased; spurs are not)
        public static int StreetHW(byte kind) => kind == Site.VILLAGE ? 20 : 25;                       // 4 / 5 m
        public static int SquareHalf(byte kind) => kind == Site.TOWN ? 120 : kind == Site.FRONTIER ? 100 : kind == Site.VILLAGE ? 60 : 0;   // 24 / 20 / 12 m

        public const byte SEG_ROUTE = 0, SEG_SPUR = 1, SEG_STREET = 2, SEG_LANE = 3;
        public struct Seg { public float2 a, b; public byte kind; public int hw; }
        public const byte MARK_CAIRN = 0, MARK_SIGN = 1;
        /// A waymark spot. p: the prototype's spot (task 271's map renders); task 276: `at` is the
        /// junction node / the entry it marks, `dirs` boards pointing along d0 (, d1): a turn-off
        /// (site -2) points along the spur, an entry signpost into the settlement and out along its path.
        public struct Mark { public float2 p; public byte kind; public int site; public float2 at, d0, d1; public int dirs; }

        public sealed class SiteLayout
        {
            public Site site;
            public int2 mainAxis, sideAxis;   // unit axes (sideAxis zero = none)
            public int sq, streetHW;
            public List<float2> entries = new List<float2>();
            public List<float2> ends = new List<float2>();
            public List<float2> direct = new List<float2>();   // task 271c: entries on a street line (no lane)   // task 271c: every path end on the disc edge (entries = these, 10 m apart)
            public int connectors;
            public List<Building> buildings = new List<Building>();
            public int frontage, ring, wanted, oldPlaced, trimmed;
            public string diag = "";
        }

        public sealed class Net
        {
            public List<Seg> segs = new List<Seg>();
            public List<Mark> marks = new List<Mark>();
            public List<SiteLayout> sites = new List<SiteLayout>();
            public int nodes, routeNodes, spurCells, prunedNodes, terminals, components, junctions, spursFailed, areaLinks;
            public float routeKm, spurKm;
        }

        // ------------------------------------------------------------------
        public static int CellCost(SiteInput inp, int i)
        {
            var c = inp.rec[i];
            if (c.IsSea || inp.h[i] <= 0) return 0;
            int k = Routes.BandCost(c.MoveBand) * (1 + c.Danger);
            byte wc = inp.waterClass[i];
            if (wc == Hydrology.LAKE) k = Routes.BandCost(Danger.Sheer) * (1 + c.Danger);
            else if (wc == Hydrology.RIVER) k *= Routes.RIVER_MUL;
            if (c.IsFeature) k *= Routes.FEATURE_MUL;
            if (inp.blocked != null && inp.blocked[i] && (inp.start == null || !inp.start[i])) k = math.max(k, Routes.BandCost(Danger.Sheer) * (1 + c.Danger));
            if (c.MoveBand >= 2) k *= SPUR_CLIMB_MUL;   // a spur is a walking path: it detours up to ~5x rather than climb
            return k;
        }

        private sealed class Graph
        {
            public List<float2> pos = new List<float2>();
            public List<int> owner = new List<int>();        // route index, -1 spur, -2 - site index = a settlement terminal
            public List<HashSet<int>> adj = new List<HashSet<int>>();
            public Dictionary<long, List<int>> hash = new Dictionary<long, List<int>>();
            public bool[] dead;
            static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;
            public int Add(float2 p, int own)
            {
                int id = pos.Count; pos.Add(p); owner.Add(own); adj.Add(new HashSet<int>());
                long k = Key((int)math.floor(p.x / SNAP), (int)math.floor(p.y / SNAP));
                if (!hash.TryGetValue(k, out var l)) hash[k] = l = new List<int>();
                l.Add(id);
                return id;
            }
            public int Near(float2 p, Func<int, bool> ok, int reach = 1)
            {
                int gx = (int)math.floor(p.x / SNAP), gz = (int)math.floor(p.y / SNAP);
                int best = -1; float bd = (float)SNAP * reach * SNAP * reach;
                for (int dz = -reach; dz <= reach; dz++)
                for (int dx = -reach; dx <= reach; dx++)
                    if (hash.TryGetValue(Key(gx + dx, gz + dz), out var l))
                        foreach (int id in l) { float d = math.distancesq(pos[id], p); if (d <= bd && ok(id)) { bd = d; best = id; } }
                return best;
            }
            public void Link(int a, int b) { if (a == b) return; adj[a].Add(b); adj[b].Add(a); }
        }

        /// The whole network for one world. layout false: stop after the path segments and
        /// junction marks (task 271b's world); true (task 271c's world, the prototype): + the
        /// square, streets, lanes, signposts and buildings per settlement.
        public static Net Build(SiteInput inp, Site[] sites, bool layout = true)
        {
            var net = new Net();
            var g = new Graph();
            int n = inp.n, cv = inp.cellVoxels;
            // 1. route centre lines
            var lines = inp.routeLines ?? new float2[0][];
            var firstId = new int[lines.Length]; var lastId = new int[lines.Length];
            for (int r = 0; r < lines.Length; r++)
            {
                int prev = -1; bool on = false; firstId[r] = lastId[r] = -1;
                foreach (var p in lines[r])
                {
                    // hysteresis: a route that joined an earlier one stays on it until 2 x SNAP away
                    int id = g.Near(p, j => g.owner[j] >= 0 && g.owner[j] < r, on ? 2 : 1);
                    bool wasOn = on;
                    on = id >= 0;
                    if (id < 0) id = g.Add(p, r);
                    // both ends on the same earlier route: that route already joins them (no chord)
                    if (prev >= 0 && !(wasOn && on && g.owner[prev] == g.owner[id])) g.Link(prev, id);
                    if (firstId[r] < 0) firstId[r] = id;
                    prev = id;
                }
                lastId[r] = prev;
            }
            net.routeNodes = g.pos.Count;
            // the cell -> node index the searches stop on (Dijkstra on the map, the routes' cell cost)
            var nodeAt = new Dictionary<int, int>();
            void Index(int id)
            {
                var p = g.pos[id];
                int x = (int)math.floor(p.x / cv), z = (int)math.floor(p.y / cv);
                if (x >= 0 && z >= 0 && x < n && z < n && !nodeAt.ContainsKey(z * n + x)) nodeAt[z * n + x] = id;
            }
            for (int id = 0; id < g.pos.Count; id++) Index(id);
            var dist = new long[n * n]; var from = new int[n * n];
            // a searched cell path from `start` (a node) to `hit`, smoothed like a route line, becomes spur nodes
            void Chain(int start, List<int> cells, int hit, int own)
            {
                net.spurCells += cells.Count;
                var pts = cells.Select(c => new float2((c % n + 0.5f) * cv, (c / n + 0.5f) * cv)).ToList();
                pts[0] = g.pos[start]; pts[pts.Count - 1] = g.pos[hit];
                for (int pass = 0; pass < 3; pass++)
                {
                    var q = new List<float2>(pts);
                    for (int i = 2; i < pts.Count - 2; i++)
                    {
                        float2 v = (pts[i - 2] + 4 * pts[i - 1] + 6 * pts[i] + 4 * pts[i + 1] + pts[i + 2]) / 16f;
                        // never smoothed onto a harder cell than the search's own (a corner of a gap stays out of the ridge)
                        int vc = (int)math.floor(v.y / cv) * n + (int)math.floor(v.x / cv);
                        if (vc >= 0 && vc < n * n && Hard(inp, vc) <= Hard(inp, cells[i])) q[i] = v;
                    }
                    pts = q;
                }
                int prev = start;
                for (int i = 1; i < pts.Count - 1; i++) { int id = g.Add(pts[i], own); Index(id); g.Link(prev, id); prev = id; }
                g.Link(prev, hit);
            }
            int CellOf(float2 q) => (int)math.floor(q.y / cv) * n + (int)math.floor(q.x / cv);
            // 1b. routes join the easy AREAS, not each other: two route ends in one area can be
            // far apart. In each area, every route but the first links its end to the nearest
            // node of the area's earlier routes (the same search as a spur).
            if (inp.easyCells != null)
            {
                var areaOf = new Dictionary<int, int>();
                for (int a = 0; a < inp.easyCells.Length; a++) foreach (int c in inp.easyCells[a]) areaOf[c] = a;
                var inArea = new Dictionary<int, List<(int route, int node)>>();
                for (int r = 0; r < lines.Length; r++)
                    foreach (int e in new[] { firstId[r], lastId[r] })
                    {
                        if (e < 0 || !areaOf.TryGetValue(CellOf(g.pos[e]), out int a)) continue;
                        if (!inArea.TryGetValue(a, out var l)) inArea[a] = l = new List<(int, int)>();
                        l.Add((r, e));
                    }
                foreach (var kv in inArea)
                {
                    var l = kv.Value.OrderBy(t => t.route).ToList();
                    for (int q = 1; q < l.Count; q++)
                    {
                        var (r, e) = l[q];
                        var earlier = new HashSet<int>(l.Take(q).Select(t => t.route).Where(t => t < r));
                        if (earlier.Count == 0 || earlier.Contains(g.owner[e])) continue;   // none, or already snapped onto one
                        var fake = new Site { centre = new int2((int)g.pos[e].x, (int)g.pos[e].y), radius = 0 };
                        var cells = Search(inp, fake, CellOf(g.pos[e]), nodeAt, dist, from, out int hit, id => g.owner[id] >= 0 && earlier.Contains(g.owner[id]));
                        if (cells == null) continue;
                        Chain(e, cells, hit, lines.Length + kv.Key); net.areaLinks++;   // a route-like link (owner >= 0)
                    }
                }
            }
            // 2. spurs
            for (int k = 0; k < sites.Length; k++)
            {
                var s = sites[k];
                int term = g.Add(new float2(s.centre.x, s.centre.y), -2 - k);
                int sc = (s.centre.y / cv) * n + s.centre.x / cv;
                List<int> cells = Search(inp, s, sc, nodeAt, dist, from, out int hit);
                if (cells == null) { net.spursFailed++; continue; }
                Chain(term, cells, hit, -1);
            }
            // 3. prune every dangling end that is not a settlement
            int N = g.pos.Count;
            g.dead = new bool[N];
            var deg = new int[N];
            var stack = new Stack<int>();
            for (int i = 0; i < N; i++) { deg[i] = g.adj[i].Count; if (deg[i] <= 1 && g.owner[i] > -2) stack.Push(i); }
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                if (g.dead[i]) continue;
                g.dead[i] = true; net.prunedNodes++;
                foreach (int j in g.adj[i]) if (!g.dead[j] && --deg[j] <= 1 && g.owner[j] > -2) stack.Push(j);
            }
            net.nodes = N;
            // components among the settlements
            var comp = new int[N]; for (int i = 0; i < N; i++) comp[i] = -1;
            int nc = 0;
            for (int i = 0; i < N; i++)
            {
                if (g.dead[i] || comp[i] >= 0 || g.owner[i] > -2) continue;
                var st = new Stack<int>(); st.Push(i); comp[i] = nc;
                while (st.Count > 0) { int u = st.Pop(); foreach (int v in g.adj[u]) if (!g.dead[v] && comp[v] < 0) { comp[v] = nc; st.Push(v); } }
                nc++;
            }
            net.terminals = sites.Length; net.components = nc;
            // 4. segments, cut at the discs
            var raw = new List<Seg>();
            for (int u = 0; u < N; u++)
            {
                if (g.dead[u]) continue;
                foreach (int v in g.adj[u])
                {
                    if (v < u || g.dead[v]) continue;
                    byte kind = g.owner[u] >= 0 && g.owner[v] >= 0 ? SEG_ROUTE : SEG_SPUR;
                    raw.Add(new Seg { a = g.pos[u], b = g.pos[v], kind = kind, hw = PATH_HW });
                }
            }
            var layouts = sites.Select(s => new SiteLayout { site = s, sq = SquareHalf(s.kind), streetHW = StreetHW(s.kind) }).ToList();
            foreach (var L in layouts)
            {
                float2 cc = new float2(L.site.centre.x, L.site.centre.y);
                int inside = raw.Count(q => math.distance(q.a, cc) <= L.site.radius || math.distance(q.b, cc) <= L.site.radius);
                int cross = raw.Count(q => (math.distance(q.a, cc) <= L.site.radius) != (math.distance(q.b, cc) <= L.site.radius));
                float md = raw.Count > 0 ? raw.Min(q => SegDist(in q, cc)) : -1;
                L.diag = $"raw segs touching {inside}, crossing {cross}, nearest {md / 10f:F0} m";
            }
            foreach (var sg in raw)
            {
                var parts = new List<(float2, float2)> { (sg.a, sg.b) };
                foreach (var L in layouts)
                {
                    var nxt = new List<(float2, float2)>();
                    foreach (var (a, b) in parts) Clip(a, b, L, nxt);
                    parts = nxt;
                }
                foreach (var (a, b) in parts)
                {
                    float len = math.distance(a, b);
                    if (len < 1f) continue;
                    net.segs.Add(new Seg { a = a, b = b, kind = sg.kind, hw = PATH_HW });
                    if (sg.kind == SEG_ROUTE) net.routeKm += len * 1e-4f; else net.spurKm += len * 1e-4f;
                }
            }
            // 5. junction cairns
            var junc = new List<float2>();
            for (int u = 0; u < N; u++)
            {
                if (g.dead[u]) continue;
                int d = 0; foreach (int v in g.adj[u]) if (!g.dead[v]) d++;
                if (d < 3) continue;
                var p = g.pos[u];
                if (layouts.Any(L => math.distance(p, L.site.centre) < L.site.radius * 3 / 2 + 50)) continue;
                if (junc.Any(q => math.distance(q, p) < JUNCTION_MERGE)) continue;
                junc.Add(p);
                int v0 = g.adj[u].First(v => !g.dead[v]);
                float2 dir = math.normalizesafe(g.pos[v0] - p);
                bool turnoff = g.adj[u].Any(v => !g.dead[v] && g.owner[v] < 0) || g.owner[u] < 0;   // a spur branches off here
                // task 276: a turn-off's board points along the spur (the first live spur neighbour)
                int vs = -1;
                foreach (int v in g.adj[u]) if (!g.dead[v] && g.owner[v] < 0) { vs = v; break; }
                float2 sd = vs >= 0 ? math.normalizesafe(g.pos[vs] - p) : dir;
                net.marks.Add(new Mark { p = p + new float2(dir.y, -dir.x) * 25f, kind = MARK_CAIRN, site = turnoff ? -2 : -1, at = p, d0 = sd, dirs = turnoff ? 1 : 0 });
            }
            net.junctions = junc.Count;
            // 6. square, streets, buildings, signposts per site
            if (layout) for (int k = 0; k < layouts.Count; k++) LayOut(inp, layouts[k], net, k, layouts);
            net.sites = layouts;
            return net;
        }

        private static int Hard(SiteInput inp, int i) => inp.rec[i].IsSea || inp.h[i] <= 0 ? 9 : inp.waterClass[i] == Hydrology.LAKE ? 8 : inp.rec[i].MoveBand;

        private static List<int> Search(SiteInput inp, Site s, int start, Dictionary<int, int> nodeAt, long[] dist, int[] from, out int hit, Func<int, bool> target = null)
        {
            int n = inp.n, cv = inp.cellVoxels;
            hit = -1; int hitCell = -1;
            for (int i = 0; i < dist.Length; i++) { dist[i] = long.MaxValue; from[i] = -1; }
            var heap = new LongHeap();
            dist[start] = 0; heap.Push(start);
            long r2 = (long)s.radius * s.radius;
            int Cost(int i)
            {
                int x = i % n, z = i / n;
                long dx = (x * cv + cv / 2) - s.centre.x, dz = (z * cv + cv / 2) - s.centre.y;
                if (dx * dx + dz * dz <= r2) return 1;
                return CellCost(inp, i);
            }
            while (heap.Count > 0)
            {
                long top = heap.Pop();
                int i = (int)(top & 0xFFFFFFF); long d = top >> 28;
                if (d != dist[i]) continue;
                if (nodeAt.TryGetValue(i, out int id) && (target == null || target(id))) { hit = id; hitCell = i; break; }
                int x = i % n, z = i / n, ci = Cost(i);
                for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    int X = x + dx, Z = z + dz;
                    if (X < 0 || Z < 0 || X >= n || Z >= n) continue;
                    int j = Z * n + X, cj = Cost(j);
                    if (cj == 0) continue;
                    // no diagonal past the corner of a harder cell (the segment would graze it)
                    if (dx != 0 && dz != 0 && math.max(Hard(inp, z * n + X), Hard(inp, Z * n + x)) > math.max(Hard(inp, i), Hard(inp, j))) continue;
                    long nd = d + (long)(ci + cj) * (dx != 0 && dz != 0 ? Routes.DIAG : Routes.ORTHO);
                    if (nd < dist[j]) { dist[j] = nd; from[j] = i; heap.Push(j | (nd << 28)); }
                }
            }
            if (hit < 0) return null;
            int end = hitCell;
            var cells = new List<int>();
            for (int c = end; c >= 0; c = from[c]) cells.Add(c);
            cells.Reverse();
            if (cells.Count < 2) cells.Add(cells[0]);
            return cells;
        }

        private sealed class LongHeap
        {
            private readonly List<long> a = new List<long>();
            public int Count => a.Count;
            public void Push(long v)
            {
                a.Add(v); int i = a.Count - 1;
                while (i > 0) { int p = (i - 1) >> 1; if (a[p] <= a[i]) break; (a[p], a[i]) = (a[i], a[p]); i = p; }
            }
            public long Pop()
            {
                long r = a[0]; a[0] = a[a.Count - 1]; a.RemoveAt(a.Count - 1);
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1, m = i;
                    if (l < a.Count && a[l] < a[m]) m = l;
                    if (l + 1 < a.Count && a[l + 1] < a[m]) m = l + 1;
                    if (m == i) break;
                    (a[m], a[i]) = (a[i], a[m]); i = m;
                }
                return r;
            }
        }

        /// The part(s) of a-b outside L's disc (outposts keep theirs); records the entries.
        private static void Clip(float2 a, float2 b, SiteLayout L, List<(float2, float2)> o)
        {
            float2 c = new float2(L.site.centre.x, L.site.centre.y);
            float R = L.site.radius;
            float2 d = b - a; float A = math.dot(d, d), B = 2 * math.dot(a - c, d), C = math.dot(a - c, a - c) - R * R;
            float disc = B * B - 4 * A * C;
            if (L.site.kind == Site.OUTPOST)
            {
                // the path runs on to the centre; only record where it crosses the disc edge
                if (A > 0 && disc >= 0)
                {
                    float sq = math.sqrt(disc);
                    foreach (float t in new[] { (-B - sq) / (2 * A), (-B + sq) / (2 * A) })
                        if (t > 0 && t < 1) AddEntry(L, a + d * t);
                }
                o.Add((a, b)); return;
            }
            // an end ON the edge (spur points are cell centres and radii whole cells, so this is common): that end is the entry
            bool aOn = math.abs(math.distance(a, c) - R) < 1f, bOn = math.abs(math.distance(b, c) - R) < 1f;
            if (A <= 0 || disc <= 0) { if (C > 0) { o.Add((a, b)); if (aOn) AddEntry(L, a); if (bOn) AddEntry(L, b); } return; }
            float s2 = math.sqrt(disc), t0 = (-B - s2) / (2 * A), t1 = (-B + s2) / (2 * A);
            if (t1 <= 1e-4f || t0 >= 1 - 1e-4f) { o.Add((a, b)); if (aOn) AddEntry(L, a); if (bOn) AddEntry(L, b); return; }      // the circle is beyond the segment
            if (t0 > 0) { o.Add((a, a + d * t0)); AddEntry(L, a + d * t0); }
            if (t1 < 1) { o.Add((a + d * t1, b)); AddEntry(L, a + d * t1); }
        }

        private static void AddEntry(SiteLayout L, float2 p)
        {
            L.ends.Add(p);
            if (L.entries.Any(q => math.distance(q, p) < 100f)) return;
            L.entries.Add(p);
        }

        private static int2 Axis(float2 v) => BuildingKit.FrontDir(Towns.FaceRot((int)math.round(v.x), (int)math.round(v.y)));

        private static void LayOut(SiteInput inp, SiteLayout L, Net net, int k, List<SiteLayout> all)
        {
            var s = L.site;
            float2 c = new float2(s.centre.x, s.centre.y);
            var streets = new List<Seg>();
            // main entry: the one nearest the route join (else the join direction itself)
            float2 join = s.route >= 0 ? new float2(s.joinPoint.x, s.joinPoint.y) : c + new float2(0, -1);
            float2 mainDir = L.entries.Count > 0 ? L.entries.OrderBy(e => math.distancesq(e, join)).First() - c : join - c;
            if (math.lengthsq(mainDir) < 1f) mainDir = new float2(0, -1);
            L.mainAxis = Axis(mainDir);
            uint hsh = ((uint)s.centre.x * 73856093u) ^ ((uint)s.centre.y * 19349663u); hsh ^= hsh >> 13; hsh *= 2246822519u;
            if (s.kind != Site.OUTPOST)
            {
                int2 u = L.mainAxis, p = new int2(-u.y, u.x);
                for (int sgn = -1; sgn <= 1; sgn += 2)
                    streets.Add(new Seg { a = c + (float2)(u * sgn) * L.sq, b = c + (float2)(u * sgn) * (s.radius - 1), kind = SEG_STREET, hw = L.streetHW });
                if (s.kind == Site.TOWN || s.kind == Site.FRONTIER)
                {
                    // the side street: toward a second entry (most across the main axis), else a hash side
                    float2 pf = p;
                    var second = L.entries.Where(e => math.abs(math.dot(math.normalizesafe(e - c), pf)) > 0.5f).OrderByDescending(e => math.abs(math.dot(math.normalizesafe(e - c), pf))).ToList();
                    int side = second.Count > 0 ? (math.dot(second[0] - c, pf) > 0 ? 1 : -1) : ((hsh >> 31) != 0 ? 1 : -1);
                    L.sideAxis = p * side;
                    streets.Add(new Seg { a = c + (float2)L.sideAxis * L.sq, b = c + (float2)L.sideAxis * (s.radius - 1), kind = SEG_STREET, hw = L.streetHW });
                }
                // lanes: every entry to the nearest street. Task 271c (the join, 271's known risk): the
                // lane meets the street at 45 deg, `best` INWARD of the nearest centre-line point (toward
                // the square, clamped to the arm), not square-on: a path coming in toward the centre turns
                // |45 - its angle off the axis| deg onto the lane, then 45 onto the street (the
                // prototype's square-on lane made an L: up to 90 + 90). An entry within 2 m of a street
                // line has no lane: the street's round end takes the path (L.direct).
                int nStreets = streets.Count;
                foreach (var e in L.entries)
                {
                    float best = float.MaxValue; float2 bp = c; int bi = -1;
                    for (int q = 0; q < nStreets; q++) { float2 cq = Closest(streets[q].a, streets[q].b, e); float d = math.distance(cq, e); if (d < best) { best = d; bp = cq; bi = q; } }
                    if (best <= 20f) { L.direct.Add(e); continue; }
                    var st = streets[bi];
                    float2 inw = math.normalizesafe(st.a - st.b);   // an arm runs a (square edge) -> b (outward)
                    float back = math.min(best, math.dot(bp - st.a, -inw));
                    streets.Add(new Seg { a = e, b = bp + inw * back, kind = SEG_LANE, hw = LANE_HW });
                }
                // task 271c: a path that ends within 10 m of another's entry (AddEntry kept one) joins it
                // along the edge, so every path reaches the gravel (no path stops short of the town)
                foreach (var pe in L.ends)
                {
                    float2 e = L.entries.OrderBy(q => math.distancesq(q, pe)).First();
                    if (math.distance(e, pe) < 10f) continue;   // (1 m: it is the entry)
                    streets.Add(new Seg { a = pe, b = e, kind = SEG_LANE, hw = LANE_HW });
                    L.connectors++;
                }
            }
            // signposts: 3 m outside the edge, 2.5 m to the right walking in
            foreach (var e in L.entries)
            {
                float2 outw = math.normalizesafe(e - c), inw = -outw;
                float2 right = new float2(inw.y, -inw.x);
                // task 276: boards into the settlement and out along the path (the far end of the
                // line piece that ends nearest this entry, if one ends within 15 m)
                float2 outPath = default; float best = 15f * 15f * 100f;
                foreach (var q in net.segs)
                {
                    if (q.kind > SEG_SPUR) continue;
                    float da = math.distancesq(q.a, e), db = math.distancesq(q.b, e);
                    float2 far = da <= db ? q.b : q.a; float dn = math.min(da, db);
                    if (dn < best && math.distancesq(far, e) > 400f) { best = dn; outPath = math.normalizesafe(far - e); }
                }
                bool two = math.lengthsq(outPath) > 0.5f;
                net.marks.Add(new Mark { p = e + outw * 30f + right * 25f, kind = MARK_SIGN, site = k, at = e, d0 = inw, d1 = outPath, dirs = two ? 2 : 1 });
            }
            // buildings
            var prog = Towns.Program(s.kind);
            L.wanted = prog.Length;
            var dummy = default(Towns.Stats);
            L.oldPlaced = Towns.Layout(inp, s, ref dummy).Count;
            var boxes = new List<int4>();
            int floorY = s.padLevelY + 1;
            var sqBox = new int4(s.centre.x - L.sq, s.centre.y - L.sq, s.centre.x + L.sq, s.centre.y + L.sq);
            // task 271c: an outpost has no streets, but its path runs on to the centre: its huts keep clear of that
            var clear = s.kind == Site.OUTPOST ? net.segs.Where(q => q.kind <= SEG_SPUR && SegDist(in q, c) < s.radius + 100).ToList() : streets;
            foreach (byte shape in prog)
            {
                bool placed = false;
                foreach (var (box, rot) in Candidates(L, shape, streets))
                {
                    if (!Ok(inp, L, box, boxes, clear, sqBox)) continue;
                    Add(L, shape, rot, box, floorY, boxes); L.frontage++; placed = true; break;
                }
                if (placed) continue;
                if (shape == BuildingKit.HALL && s.kind != Site.OUTPOST) continue;   // a hall only on the square
                // the old ring rule, door toward the nearest street
                for (int rho = Towns.PLAZA; rho <= s.radius && !placed; rho += 10)
                for (int j = 0; j < Towns.DIRS && !placed; j++)
                {
                    int kk = (int)((hsh >> 27) + j) & 31;
                    int bx = s.centre.x + rho * Towns.Cos(kk) / 1024, bz = s.centre.y + rho * Towns.Sin(kk) / 1024;
                    float2 tgt = c;
                    float bd = float.MaxValue;
                    foreach (var st in streets) { var q = Closest(st.a, st.b, new float2(bx, bz)); float d = math.distance(q, new float2(bx, bz)); if (d < bd) { bd = d; tgt = q; } }
                    byte rot = Towns.FaceRot((int)(tgt.x - bx), (int)(tgt.y - bz));
                    int3 size = BuildingKit.Size(shape, rot);
                    int ox = bx - size.x / 2, oz = bz - size.z / 2;
                    var box = new int4(ox, oz, ox + size.x, oz + size.z);
                    if (!Ok(inp, L, box, boxes, clear, sqBox)) continue;
                    Add(L, shape, rot, box, floorY, boxes); L.ring++; placed = true;
                }
            }
            // an arm no path enters ends 4 m past its last building or lane join (else at the square)
            for (int q = 0; q < streets.Count; q++)
            {
                var st = streets[q];
                if (st.kind != SEG_STREET || L.direct.Any(e => math.distance(e, st.b) < 200f)) continue;   // (task 271c: a lane-only arm is trimmed past its join)
                float2 dir = math.normalizesafe(st.b - st.a);
                float far = -1f;
                foreach (var l in streets)   // a lane joining it partway keeps the arm to that join
                    if (l.kind == SEG_LANE && math.distance(Closest(st.a, st.b, l.b), l.b) < 1f) far = math.max(far, math.dot(l.b - st.a, dir) + l.hw - 40f);
                foreach (var b in L.buildings)
                {
                    var f = BuildingKit.Footprint(in b);
                    var bx = new int4(f.min.x, f.min.z, f.max.x, f.max.z);
                    if (BoxSegDist(bx, st.a, st.b) > st.hw + SETBACK + 5) continue;
                    for (int k2 = 0; k2 < 4; k2++)
                    {
                        float2 corner = new float2((k2 & 1) == 0 ? bx.x : bx.z, (k2 & 2) == 0 ? bx.y : bx.w);
                        far = math.max(far, math.dot(corner - st.a, dir));
                    }
                }
                float len = math.distance(st.a, st.b);
                if (far < 0f) { streets.RemoveAt(q); q--; continue; }
                st.b = st.a + dir * math.min(len, far + 40f);
                streets[q] = st;
                L.trimmed++;
            }
            net.segs.AddRange(streets);
        }

        private static void Add(SiteLayout L, byte shape, byte rot, int4 box, int floorY, List<int4> boxes)
        {
            boxes.Add(box);
            L.buildings.Add(new Building { id = L.site.id, shape = shape, rot = rot, biome = L.site.biome, origin = new int3(box.x, floorY, box.y), foundDepth = Towns.FOUND });
        }

        /// Frontage slots nearest the centre first: both sides of every street arm,
        /// every square side (a hall: only the square side opposite the side street,
        /// else opposite the main entry).
        private static IEnumerable<(int4, byte)> Candidates(SiteLayout L, byte shape, List<Seg> streets)
        {
            var s = L.site;
            var list = new List<(long, int, int4, byte)>();
            int order = 0;
            void Edge(float2 S, int2 d, int len, int2 nrm, int lineHW)
            {
                byte rot = Towns.FaceRot(-nrm.x, -nrm.y);
                int3 size = BuildingKit.Size(shape, rot);
                int along = d.x != 0 ? size.x : size.z, depth = nrm.x != 0 ? size.x : size.z;
                for (int t = 0; t + along <= len + along / 2; t += 10)
                {
                    float2 p0 = S + (float2)d * t + (float2)nrm * (lineHW + SETBACK);
                    float2 p1 = p0 + (float2)d * along + (float2)nrm * depth;
                    var box = new int4((int)math.floor(math.min(p0.x, p1.x)), (int)math.floor(math.min(p0.y, p1.y)), 0, 0);
                    box.z = box.x + size.x; box.w = box.y + size.z;
                    long cx = (box.x + box.z) / 2 - s.centre.x, cz = (box.y + box.w) / 2 - s.centre.y;
                    list.Add((cx * cx + cz * cz, order++, box, rot));
                }
            }
            float2 c = new float2(s.centre.x, s.centre.y);
            if (L.sq > 0)
            {
                int2 hallSide = math.any(L.sideAxis != 0) ? -L.sideAxis : -L.mainAxis;
                for (int q = 0; q < 4; q++)
                {
                    int2 nrm = BuildingKit.FrontDir(q), d = new int2(-nrm.y, nrm.x);
                    if (shape == BuildingKit.HALL && math.any(nrm != hallSide)) continue;
                    // the square side runs from -sq to +sq; buildings start at the square edge line
                    float2 S = c + (float2)nrm * L.sq - (float2)d * L.sq;
                    Edge(S - (float2)nrm * SETBACK, d, 2 * L.sq, nrm, 0);
                }
            }
            if (shape != BuildingKit.HALL)
                foreach (var st in streets)
                {
                    if (st.kind != SEG_STREET) continue;
                    float2 dv = math.normalizesafe(st.b - st.a);
                    int2 d = new int2((int)math.round(dv.x), (int)math.round(dv.y));
                    int len = (int)math.distance(st.a, st.b);
                    for (int sgn = -1; sgn <= 1; sgn += 2)
                        Edge(st.a, d, len, new int2(-d.y, d.x) * sgn, st.hw);
                }
            foreach (var e in list.OrderBy(e => e.Item1).ThenBy(e => e.Item2)) yield return (e.Item3, e.Item4);
        }

        private static bool Ok(SiteInput inp, SiteLayout L, int4 box, List<int4> boxes, List<Seg> streets, int4 sq)
        {
            var s = L.site;
            if (!InsideDisc(box, s.centre, s.radius - Towns.EDGE)) return false;
            foreach (var o in boxes)
                if (box.x < o.z + FRONT_GAP && o.x < box.z + FRONT_GAP && box.y < o.w + FRONT_GAP && o.y < box.w + FRONT_GAP) return false;
            if (L.sq > 0 && box.x < sq.z && sq.x < box.z && box.y < sq.w && sq.y < box.w) return false;
            foreach (var st in streets)
                if (BoxSegDist(box, st.a, st.b) < st.hw + SETBACK - 1) return false;
            return SlotGroundOk(inp, box);
        }

        /// Towns.SlotGroundOk without the route-corridor refusal (inside a disc the street keeps the way open).
        public static bool SlotGroundOk(SiteInput inp, int4 b)
        {
            int n = inp.n, cv = inp.cellVoxels;
            for (int z = b.y / cv; z <= (b.w - 1) / cv; z++)
            for (int x = b.x / cv; x <= (b.z - 1) / cv; x++)
            {
                if (x < 0 || z < 0 || x >= n || z >= n) return false;
                int i = z * n + x;
                var c = inp.rec[i];
                if (c.IsSea || inp.h[i] <= 0 || inp.waterClass[i] != Hydrology.DRY || c.freshWater < 1) return false;
                if (c.IsFeature || inp.blocked[i]) return false;
            }
            if (inp.ground == null) return true;
            int g = Sites.GROUND_STEP;
            int mx = (b.z - 1 - b.x) / g + 1, mz = (b.w - 1 - b.y) / g + 1;
            var h = new int[mx * mz];
            for (int zz = 0; zz < mz; zz++)
            for (int xx = 0; xx < mx; xx++)
            {
                int v = inp.ground(b.x + xx * g, b.y + zz * g);
                h[zz * mx + xx] = v;
                if (xx > 0 && Sites.StepTooSteep(math.abs(v - h[zz * mx + xx - 1]))) return false;
                if (zz > 0 && Sites.StepTooSteep(math.abs(v - h[(zz - 1) * mx + xx]))) return false;
            }
            return true;
        }

        public static bool InsideDisc(int4 b, int2 c, int r)
        {
            long r2 = (long)r * r;
            for (int q = 0; q < 4; q++)
            {
                long x = ((q & 1) == 0 ? b.x : b.z - 1) - c.x, z = ((q & 2) == 0 ? b.y : b.w - 1) - c.y;
                if (x * x + z * z > r2) return false;
            }
            return true;
        }

        public static float2 Closest(float2 a, float2 b, float2 p)
        {
            float2 d = b - a; float l = math.dot(d, d);
            float t = l > 0 ? math.clamp(math.dot(p - a, d) / l, 0f, 1f) : 0f;
            return a + d * t;
        }

        public static float BoxSegDist(int4 box, float2 a, float2 b)
        {
            float best = float.MaxValue;
            float len = math.distance(a, b);
            int steps = math.max(1, (int)(len / 5f));
            for (int i = 0; i <= steps; i++)
            {
                float2 p = math.lerp(a, b, i / (float)steps);
                float dx = math.max(math.max(box.x - p.x, 0f), p.x - (box.z - 1)), dz = math.max(math.max(box.y - p.y, 0f), p.y - (box.w - 1));
                best = math.min(best, math.sqrt(dx * dx + dz * dz));
            }
            return best;
        }

        public static float SegDist(in Seg s, float2 p) => math.distance(Closest(s.a, s.b, p), p);
    }

    public static unsafe class Roads
    {
        public const int ROAD_HDR = 8, SEG_INTS = 5;
        /// Grid cells of 2^9 voxels (51.2 m).
        public const int GRID_SHIFT = 9;
        /// Longest piece (25.6 m).
        public const int MAX_PIECE = 256;
        /// Half the path (1.5 m), the worn edge (+-0.3 m in 1/16 voxel), its lattice (2^4 voxels = 1.6 m).
        public const int PATH_HW = RoadPlan.PATH_HW, EDGE_AMP16 = 48, EDGE_SHIFT = 4;
        /// The worn middle: within DIP_HW (1 m) of the centre line the ground is DIP (0.1 m) lower.
        public const int DIP_HW = 10, DIP = 1;
        /// No tree trunk within 2.5 m of a centre line; the grid's reach (>= PATH_HW + the edge).
        public const int TREE_CLEAR = 25, REACH = TREE_CLEAR;
        /// Task 271c: a SQUARE piece (ax, az) - (bx, bz) is a box (min inclusive, max exclusive), not a line.
        public const byte SEG_SQUARE = 4;
        /// Hit's answers: off, path (soil), path's worn middle (soil, 0.1 m lower), street / lane / square (gravel).
        public const int HIT_NONE = 0, HIT_PATH = 1, HIT_DIP = 2, HIT_GRAVEL = 3;
        private const uint SALT_EDGE = 0x52D0A71Bu;

        /// A piece's [4]: kind | half width << 8 (task 271c; 0 = PATH_HW, so step 1's route /
        /// spur pieces keep [4] = kind). A square's half width is its half side (the band limit).
        public static int KindOf(int* s) => s[4] & 255;
        public static int HalfWidth(int* s) { int w = s[4] >> 8; return w == 0 ? PATH_HW : w; }
        public static bool Gravel(int kind) => kind >= RoadPlan.SEG_STREET;   // street, lane, square (Q-R1 (a))

        public struct Stats
        {
            public int segs, pieces, routeSegs, spurSegs, streetSegs, laneSegs, squares, gridSide, gridListed, bytes, spursFailed, components, terminals;
            public float routeKm, spurKm, streetKm;
            public string Line() =>
                $"{segs} segments ({routeSegs} route, {spurSegs} spur, {streetSegs} street, {laneSegs} lane) + {squares} squares -> {pieces} pieces, " +
                $"{routeKm + spurKm:F1} km paths ({routeKm:F1} route / {spurKm:F1} spur), {streetKm:F2} km streets + lanes; " +
                $"{terminals} settlements in {components} network(s), spurs failed {spursFailed}; grid {gridSide}^2 cells, {gridListed} listings; section {bytes} B";
        }

        /// Per settlement (task 271c): kind, buildings placed of the program, how (street frontage / ring rule).
        public static string SiteLine(RoadPlan.Net net)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var L in net.sites)
            {
                string k = L.site.kind == Site.TOWN ? "town" : L.site.kind == Site.FRONTIER ? "frontier" : L.site.kind == Site.VILLAGE ? "village" : "outpost";
                sb.Append($"#{L.site.id} {k} {L.buildings.Count}/{L.wanted} (street {L.frontage}, ring {L.ring}; ring rule alone {L.oldPlaced}; entries {L.entries.Count}, direct {L.direct.Count}, connectors {L.connectors}); ");
            }
            return sb.ToString();
        }

        public static bool Has(int* t) => t != null && t[2] > Towns.HDR;
        public static bool Has(int[] t) => t != null && t.Length > Towns.HDR && t[2] > Towns.HDR;

        /// The town plane with the road section inserted after the header (everything after
        /// it shifts by ROAD_HDR; [2] and [3] follow) and the pieces + grid appended.
        /// Task 271c: + the streets and lanes (gravel, their own half width) and one SQUARE
        /// piece per town / frontier / village square.
        public static int[] Append(int[] plane, RoadPlan.Net net, int worldVoxels, out Stats st)
        {
            st = default;
            if (plane == null || plane.Length <= 1 || Has(plane)) throw new ArgumentException("Roads.Append needs a town plane without a road section");
            var pieces = new List<int>();
            foreach (var s in net.segs)
            {
                st.segs++;
                if (s.kind == RoadPlan.SEG_ROUTE) st.routeSegs++; else if (s.kind == RoadPlan.SEG_SPUR) st.spurSegs++;
                else if (s.kind == RoadPlan.SEG_STREET) st.streetSegs++; else st.laneSegs++;
                if (s.kind >= RoadPlan.SEG_STREET) st.streetKm += math.distance(s.a, s.b) * 1e-4f;
                int code = s.kind | (s.hw == PATH_HW ? 0 : s.hw << 8);
                int ax = (int)math.round(s.a.x), az = (int)math.round(s.a.y), bx = (int)math.round(s.b.x), bz = (int)math.round(s.b.y);
                long dx = bx - ax, dz = bz - az;
                int k = (int)((math.max(math.abs(dx), math.abs(dz)) + MAX_PIECE - 1) / MAX_PIECE);
                k = math.max(1, k);
                int px = ax, pz = az;
                for (int i = 1; i <= k; i++)
                {
                    int qx = ax + (int)(dx * i / k), qz = az + (int)(dz * i / k);
                    pieces.Add(px); pieces.Add(pz); pieces.Add(qx); pieces.Add(qz); pieces.Add(code);
                    px = qx; pz = qz;
                }
            }
            foreach (var L in net.sites)
            {
                if (L.sq <= 0 || L.site.kind == Site.OUTPOST) continue;
                int2 c = L.site.centre;
                pieces.Add(c.x - L.sq); pieces.Add(c.y - L.sq); pieces.Add(c.x + L.sq); pieces.Add(c.y + L.sq); pieces.Add(SEG_SQUARE | (L.sq << 8));
                st.squares++;
            }
            st.routeKm = net.routeKm; st.spurKm = net.spurKm; st.spursFailed = net.spursFailed; st.components = net.components; st.terminals = net.terminals;
            int np = pieces.Count / SEG_INTS;
            int gn = math.max(1, (worldVoxels + (1 << GRID_SHIFT) - 1) >> GRID_SHIFT);
            var count = new int[gn * gn + 1];
            void Cells(int p, Action<int> f)
            {
                int ax = pieces[p * SEG_INTS], az = pieces[p * SEG_INTS + 1], bx = pieces[p * SEG_INTS + 2], bz = pieces[p * SEG_INTS + 3];
                int w = pieces[p * SEG_INTS + 4] >> 8;
                int reach = math.max(REACH, w + (EDGE_AMP16 >> 4) + 1);   // a street's own half width + its worn edge
                int x0 = math.max(0, (math.min(ax, bx) - reach) >> GRID_SHIFT), x1 = math.min(gn - 1, (math.max(ax, bx) + reach) >> GRID_SHIFT);
                int z0 = math.max(0, (math.min(az, bz) - reach) >> GRID_SHIFT), z1 = math.min(gn - 1, (math.max(az, bz) + reach) >> GRID_SHIFT);
                for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++) f(z * gn + x);
            }
            for (int p = 0; p < np; p++) Cells(p, c => count[c + 1]++);
            for (int c = 0; c < gn * gn; c++) count[c + 1] += count[c];
            int listed = count[gn * gn];
            var list = new int[listed];
            var fill = (int[])count.Clone();
            for (int p = 0; p < np; p++) Cells(p, c => list[fill[c]++] = p);

            int shift = ROAD_HDR;
            int body = plane.Length - Towns.HDR;
            int segOff = Towns.HDR + ROAD_HDR + body, startOff = segOff + np * SEG_INTS, listOff = startOff + gn * gn + 1;
            var res = new int[listOff + listed];
            res[0] = plane[0]; res[1] = plane[1]; res[2] = plane[2] + shift; res[3] = plane[3] + shift;
            Array.Copy(plane, Towns.HDR, res, Towns.HDR + ROAD_HDR, body);
            res[Towns.HDR + 0] = np; res[Towns.HDR + 1] = segOff; res[Towns.HDR + 2] = startOff; res[Towns.HDR + 3] = listOff; res[Towns.HDR + 4] = gn;
            for (int i = 0; i < pieces.Count; i++) res[segOff + i] = pieces[i];
            Array.Copy(count, 0, res, startOff, gn * gn + 1);
            Array.Copy(list, 0, res, listOff, listed);
            st.pieces = np; st.gridSide = gn; st.gridListed = listed; st.bytes = (res.Length - plane.Length) * 4;
            return res;
        }

        // ------------------------------------------------------------------
        // Per column / point (Burst-safe, integer)
        // ------------------------------------------------------------------

        /// Column (px, pz) within r16 / 16 voxels of piece s (squared, exact in integers).
        public static bool Within(int* s, long px, long pz, long r16)
        {
            long ax = s[0], az = s[1], dx = s[2] - ax, dz = s[3] - az, qx = px - ax, qz = pz - az;
            long len2 = dx * dx + dz * dz, dot = qx * dx + qz * dz, r2 = r16 * r16;
            if (len2 == 0 || dot <= 0) return (qx * qx + qz * qz) * 256 <= r2;
            if (dot >= len2) { long ex = px - s[2], ez = pz - s[3]; return (ex * ex + ez * ez) * 256 <= r2; }
            long cr = qx * dz - qz * dx;
            return cr * cr * 256 <= r2 * len2;
        }

        /// Column (px, pz) inside square piece s grown by g16 / 16 voxels (g16 may be negative).
        public static bool InBox(int* s, long px, long pz, long g16)
            => (px - s[0]) * 16 >= -g16 && (s[2] - 1 - px) * 16 >= -g16 && (pz - s[1]) * 16 >= -g16 && (s[3] - 1 - pz) * 16 >= -g16;

        private static int Lattice(uint seed, int gx, int gz)
            => (int)(Ores.Hash(seed ^ SALT_EDGE, gx, 5, gz) % (2u * EDGE_AMP16 + 1u)) - EDGE_AMP16;

        /// The worn edge at column (x, z), in 1/16 voxel: a bilinear integer value noise in [-EDGE_AMP16, EDGE_AMP16].
        public static int Edge(uint seed, int x, int z)
        {
            const int C = 1 << EDGE_SHIFT, M = C - 1;
            int gx = x >> EDGE_SHIFT, gz = z >> EDGE_SHIFT, fx = x & M, fz = z & M;
            int v = Lattice(seed, gx, gz) * (C - fx) * (C - fz) + Lattice(seed, gx + 1, gz) * fx * (C - fz)
                  + Lattice(seed, gx, gz + 1) * (C - fx) * fz + Lattice(seed, gx + 1, gz + 1) * fx * fz;
            return v >> (2 * EDGE_SHIFT);
        }

        /// HIT_NONE off every piece, HIT_PATH on a path (inside the worn edge), HIT_DIP in its worn
        /// middle, HIT_GRAVEL on a street / lane / square (gravel wins over a path: where a path
        /// meets a lane or a street end, the gravel's round end covers the path's). texel: the
        /// footprint; a piece drops out where it is over the piece's half width (the band limit).
        /// t has a road section.
        public static int Hit(int* t, uint seed, int x, int z, int texel = 1)
        {
            int* R = t + Towns.HDR;
            int gn = R[4], gx = x >> GRID_SHIFT, gz = z >> GRID_SHIFT;
            if (gx < 0 || gz < 0 || gx >= gn || gz >= gn) return HIT_NONE;
            int* start = t + R[2];
            int cell = gz * gn + gx, a = start[cell], b = start[cell + 1];
            if (a == b) return HIT_NONE;
            int* list = t + R[3]; int* seg = t + R[1];
            int e16 = Edge(seed, x, z);
            int hit = HIT_NONE;
            for (int i = a; i < b; i++)
            {
                int* s = seg + list[i] * SEG_INTS;
                int kind = KindOf(s), hw = HalfWidth(s);
                if (texel > hw) continue;
                // a square wears INWARD only (0..0.3 m): the buildings round it stand on its edge line
                if (kind == SEG_SQUARE) { if (InBox(s, x, z, (e16 - EDGE_AMP16) >> 1)) return HIT_GRAVEL; continue; }
                if (Gravel(kind)) { if (Within(s, x, z, hw * 16L + e16)) return HIT_GRAVEL; continue; }
                if (hit < HIT_DIP && Within(s, x, z, DIP_HW * 16)) hit = HIT_DIP;
                else if (hit == HIT_NONE && Within(s, x, z, hw * 16L + e16)) hit = HIT_PATH;
            }
            return hit;
        }

        /// A centre line (a square: its box) within r voxels (r <= REACH) of column (x, z). t has a road section.
        public static bool Near(int* t, int x, int z, int r)
        {
            int* R = t + Towns.HDR;
            int gn = R[4], gx = x >> GRID_SHIFT, gz = z >> GRID_SHIFT;
            if (gx < 0 || gz < 0 || gx >= gn || gz >= gn) return false;
            int* start = t + R[2];
            int cell = gz * gn + gx;
            int* list = t + R[3]; int* seg = t + R[1];
            for (int i = start[cell]; i < start[cell + 1]; i++)
            {
                int* s = seg + list[i] * SEG_INTS;
                if (KindOf(s) == SEG_SQUARE ? InBox(s, x, z, r * 16L) : Within(s, x, z, r * 16L)) return true;
            }
            return false;
        }

        /// Trees: no trunk at (x, z) while the roads are on (Trees.Build, Trees2.Site).
        /// Task 276: nor within 2 m of a waymark's box (Waymarks.TREE_CLEAR).
        public static bool NoTree(in TerrainSpec spec, in MapView map, int x, int z)
            => spec.Roads && Has(map.town) && (Near(map.town, x, z, TREE_CLEAR) || Crossings.NearMark(map.town, x, z, Waymarks.TREE_CLEAR));

        /// The column rules Trees2.SiteOk uses: land, not under still water, no stamp / ledge / lip / opening.
        public static bool Plain(in TerrainSpec spec, in ColumnSample c)
        {
            if (c.height <= spec.seaLevelY) return false;
            if (c.water != ColumnSample.NO_WATER_Y && c.water >= c.height) return false;
            return !(c.stampMat != 0 || c.stamp3D || c.carvesTop || c.lipLo != 0
                     || c.open1Hi > c.open1Lo || c.open2Hi > c.open2Lo || c.open3Hi > c.open3Lo);
        }

        /// THE PATH at column (x, z): ShapeField.Sample, right after Towns.Apply. coverTexel:
        /// the footprint the column is drawn at (a piece drops out over its half width: a path
        /// over 1.5 m, a street over 2.5 / 2 m, a square over its half side; the band limit).
        /// Task 271c: a street / lane / square column is GRAVEL (GroundRules.STREET_BIT with the
        /// path bit; no dip: the square and the streets lie on the flattened pad).
        public static void Apply(in TerrainSpec spec, in MapView map, float x, float z, int coverTexel, ref ColumnSample c)
        {
            if (!spec.Roads || !Has(map.town)) return;
            if (!Plain(in spec, in c)) return;
            int h = Hit(map.town, spec.seed, (int)math.floor(x), (int)math.floor(z), coverTexel);
            if (h == HIT_NONE) return;
            // the worn middle, unless the dip would put the ground under a nearby water surface
            // (the column stays dry: no path under water, and no new pond in the track)
            if (h == HIT_DIP && (c.water == ColumnSample.NO_WATER_Y || c.water < c.height - DIP)) c.height -= DIP;
            if (!spec.MatRules) return;   // GroundRules.Column decides (steep wins); 0 before it otherwise
            c.mrSlot |= GroundRules.PATH_BIT;
            if (h == HIT_GRAVEL) c.mrSlot |= GroundRules.STREET_BIT;
        }
    }
}
