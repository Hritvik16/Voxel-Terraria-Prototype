// Assets/TerrainGen/Tests/RoadPlanTests.cs
//
// Task 271 -- PROTOTYPE of the towns + roads plan, step 1 (paths, square, streets,
// buildings along the streets, waymark spots) as MAP RENDERS. TEST-SIDE ONLY: no
// generator file changes and nothing reaches the world; `RoadPlan` below is what
// step 1 would move into Assets/TerrainGen/Roads.cs behind `-roads 1`.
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
        public struct Mark { public float2 p; public byte kind; public int site; }

        public sealed class SiteLayout
        {
            public Site site;
            public int2 mainAxis, sideAxis;   // unit axes (sideAxis zero = none)
            public int sq, streetHW;
            public List<float2> entries = new List<float2>();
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

        /// The whole prototype for one world.
        public static Net Build(SiteInput inp, Site[] sites)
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
                net.marks.Add(new Mark { p = p + new float2(dir.y, -dir.x) * 25f, kind = MARK_CAIRN, site = turnoff ? -2 : -1 });
            }
            net.junctions = junc.Count;
            // 6. square, streets, buildings, signposts per site
            for (int k = 0; k < layouts.Count; k++) LayOut(inp, layouts[k], net, k, layouts);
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
                // lanes: every entry to the nearest street centre-line point
                foreach (var e in L.entries)
                {
                    float best = float.MaxValue; float2 bp = c;
                    foreach (var st in streets) { float2 q = Closest(st.a, st.b, e); float d = math.distance(q, e); if (d < best) { best = d; bp = q; } }
                    if (best > 20f) streets.Add(new Seg { a = e, b = bp, kind = SEG_LANE, hw = LANE_HW });
                }
            }
            // signposts: 3 m outside the edge, 2.5 m to the right walking in
            foreach (var e in L.entries)
            {
                float2 outw = math.normalizesafe(e - c), inw = -outw;
                float2 right = new float2(inw.y, -inw.x);
                net.marks.Add(new Mark { p = e + outw * 30f + right * 25f, kind = MARK_SIGN, site = k });
            }
            // buildings
            var prog = Towns.Program(s.kind);
            L.wanted = prog.Length;
            var dummy = default(Towns.Stats);
            L.oldPlaced = Towns.Layout(inp, s, ref dummy).Count;
            var boxes = new List<int4>();
            int floorY = s.padLevelY + 1;
            var sqBox = new int4(s.centre.x - L.sq, s.centre.y - L.sq, s.centre.x + L.sq, s.centre.y + L.sq);
            foreach (byte shape in prog)
            {
                bool placed = false;
                foreach (var (box, rot) in Candidates(L, shape, streets))
                {
                    if (!Ok(inp, L, box, boxes, streets, sqBox)) continue;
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
                    if (!Ok(inp, L, box, boxes, streets, sqBox)) continue;
                    Add(L, shape, rot, box, floorY, boxes); L.ring++; placed = true;
                }
            }
            // an arm no path enters ends 4 m past its last building or lane join (else at the square)
            for (int q = 0; q < streets.Count; q++)
            {
                var st = streets[q];
                if (st.kind != SEG_STREET || L.entries.Any(e => math.distance(e, st.b) < 200f)) continue;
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
