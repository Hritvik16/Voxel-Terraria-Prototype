// Assets/CoreEngine/Gameplay/PlaytestStations.cs
//
// TASK 267 (owner 2026-11-26: "make playground easy for dev playtesting ... test
// all features in an easy seamless way"): the Playtest menu's GO TO stations.
// Each kind finds the NEAREST real instance from data the generator already has
// -- the 8 m map (height, water class, water level, flow, routes), the world
// record (biome, landform, movement band, site list), the stamp grid, the fluid
// pocket plane and the ore cell plane -- never a coordinate or a seed constant
// (owner rule: no terrain-specific engineering; works on any -worldseed). A kind
// with no instance in this world reports found = false with a reason; nothing is
// hard-coded in its place.
//
// Pure functions over a TerrainGenChunkSource (no Unity objects): EditMode tests
// run them on seeds 42 and 7 (PlaytestStationTests). Map reads only; the finder
// writes nothing (the generator and its planes are untouched).
//
// THE STAND: every station returns a subject (what to look at) and a stand (where
// the feet go: an exact ShapeField column that is land, above the sea, with no
// still water over it, not Climb / Sheer ground unless the kind needs it). The
// stand is searched round the subject on headings starting at `sunSide` (the
// direction TOWARD the sun), so the camera looks at the subject with the sun
// behind it. The game then lands on the nearest column of the LOADED world that
// passes TryLand (task 32d's dry-column rule, plus "within 2 m of the map's
// ground", so a tree crown or a roof is never the landing).
//
// Efficient by construction: nothing is precomputed or stored; a station is a
// ring search outward from the player that stops at the first ring holding a
// match (a few ms for most kinds, the ore seam's column scan well under a second).
// The game caches each answer for the session.

using System;
using System.Collections.Generic;
using TerrainGen;
using Unity.Collections;
using Unity.Mathematics;
using VoxelEngine.WorldGen;

public static class PlaytestStations
{
    public enum Kind { Town, Village, Forest, RiverFord, Waterfall, LakeShore, SeaShore, Summit, Cliff, Cave, OreSeam, LavaPond, OddPond, Quicksand }

    public static readonly Kind[] All = (Kind[])Enum.GetValues(typeof(Kind));

    public struct Station
    {
        public Kind kind;
        public bool found;
        public int3 subject;     // voxels: what the camera looks at
        public int3 stand;       // voxels: x, ground top Y (ShapeField), z
        public string what;      // one line: what was found, or why nothing was
        public float distanceM;  // stand from the search origin, metres
    }

    public static string Label(Kind k)
    {
        switch (k)
        {
            case Kind.Town: return "Town";
            case Kind.Village: return "Village";
            case Kind.Forest: return "Forest";
            case Kind.RiverFord: return "River ford";
            case Kind.Waterfall: return "Waterfall / drop";
            case Kind.LakeShore: return "Lake shore";
            case Kind.SeaShore: return "Sea shore (swim)";
            case Kind.Summit: return "Summit (glide off)";
            case Kind.Cliff: return "Cliff (climb)";
            case Kind.Cave: return "Cave mouth";
            case Kind.OreSeam: return "Ore seam (cliff vein)";
            case Kind.LavaPond: return "Lava pond";
            case Kind.OddPond: return "Oil / honey / acid pond";
            case Kind.Quicksand: return "Quicksand pit";
        }
        return k.ToString();
    }

    /// The 1-2 line card shown on arrival (what to try, which keys).
    public static string Hint(Kind k)
    {
        switch (k)
        {
            case Kind.Town: return "A planned town on flattened ground. Walk the streets (WASD), grapple a roof (hold F), dig a wall (LMB).";
            case Kind.Village: return "A village by fresh water. Walk in, try the double jump (Space x2) onto a roof.";
            case Kind.Forest: return "Generated trees. Climb a trunk (walk into it, hold W), grapple a branch (F), dig wood (LMB).";
            case Kind.RiverFord: return "Where a route crosses a river. Wade in: WASD swims, Space up, Left Ctrl down.";
            case Kind.Waterfall: return "A river drop. Swim up the pool; watch the see-through water and the river look.";
            case Kind.LakeShore: return "A lake. Swim out (WASD where you look), dive with Left Ctrl; V pours more water.";
            case Kind.SeaShore: return "The sea. Swim, dive (Left Ctrl), look back at the island's far band.";
            case Kind.Summit: return "A summit. Jump, Space again (double jump), keep Space HELD to glide; the mouse steers, S brakes.";
            case Kind.Cliff: return "A sheer face. Walk into it and hold W to climb (stamina bar); Space jumps off, A/D sideways.";
            case Kind.Cave: return "A cave mouth. Walk in; place a torch (RMB with torches held) and try the torch flood at night (L).";
            case Kind.OreSeam: return "An ore vein in a cliff face. Dig it (LMB); Z/X switch the pick tier (too hard = refused).";
            case Kind.LavaPond: return "A lava pond. Don't fall in (vitals). Pour water (V with water) on it: cooled stone + steam.";
            case Kind.OddPond: return "A pond of an odd fluid. Swim it to feel the drag; pour another fluid to see a reaction.";
            case Kind.Quicksand: return "Quicksand: walk in and feel it pull; jump to get out.";
        }
        return "";
    }

    // =====================================================================
    // The finder
    // =====================================================================

    private sealed class Ctx
    {
        public TerrainSpec spec; public MapView view; public Offsets o;
        public WorldMap map; public WorldRecord rec;
        public int n, cv, sea;
        public int2 from; public float2 sun;
        public NativeArray<uint> oreCells;   // not created / length 1 = no ore rules in this world
        public NativeArray<byte> trees;      // TreeTable density plane, one byte per map cell
    }

    /// The nearest station of `kind` to `fromVoxelXZ`. `sunSide`: direction
    /// toward the sun in xz (zero = toward the search origin). The ore seam
    /// reads TerrainGenChunkSource.OreCellPlane in place (read only, no copy).
    public static Station Find(Kind kind, TerrainGenChunkSource src, int2 fromVoxelXZ, float2 sunSide)
    {
        var c = new Ctx
        {
            spec = src.Spec, view = src.Map.View, o = src.O, map = src.Map, rec = src.Map.Record,
            n = src.Spec.mapCells, cv = src.Spec.mapCellVoxels, sea = src.Spec.seaLevelY,
            from = fromVoxelXZ, oreCells = src.OreCellPlane, trees = src.PointTreePlane,
        };
        c.sun = math.lengthsq(sunSide) > 1e-6f ? math.normalize(sunSide) : float2.zero;
        var st = new Station { kind = kind };
        if (c.rec == null) { st.what = "no world record (map below v4)"; return st; }
        switch (kind)
        {
            case Kind.Town: FindSite(c, ref st, Site.TOWN); break;
            case Kind.Village: FindSite(c, ref st, Site.VILLAGE); break;
            case Kind.Forest: FindForest(c, ref st); break;
            case Kind.RiverFord: FindFord(c, ref st); break;
            case Kind.Waterfall: FindWaterfall(c, ref st); break;
            case Kind.LakeShore: FindLakeShore(c, ref st); break;
            case Kind.SeaShore: FindSeaShore(c, ref st); break;
            case Kind.Summit: FindSummit(c, ref st); break;
            case Kind.Cliff: FindCliff(c, ref st); break;
            case Kind.Cave: FindCave(c, ref st); break;
            case Kind.OreSeam: FindOre(c, ref st); break;
            case Kind.LavaPond: FindPocket(c, ref st, f => f == GenMat.Lava, "lava"); break;
            case Kind.OddPond: FindPocket(c, ref st, f => f == GenMat.Oil || f == GenMat.Honey || f == GenMat.Acid || f == GenMat.Sludge, "oil/honey/acid/sludge"); break;
            case Kind.Quicksand: FindPocket(c, ref st, f => f == GenMat.Quicksand, "quicksand"); break;
        }
        if (st.found) st.distanceM = math.length((float2)(st.stand.xz - c.from)) * 0.1f;
        return st;
    }

    // ---- map cell helpers ----
    private static bool InMap(Ctx c, int cx, int cz) => cx >= 1 && cz >= 1 && cx < c.n - 1 && cz < c.n - 1;
    private static bool Land(Ctx c, int i) => c.map.Height[i] > 0f && !c.rec.Data[i].IsSea;
    private static bool DryCell(Ctx c, int i) => c.map.WaterClass[i] == Hydrology.DRY;
    private static int WY(Ctx c, int i) => c.sea + (int)math.floor(c.map.Water[i]);
    private static int GroundY(Ctx c, int i) => c.sea + (int)math.round(c.map.Height[i]);
    private static int2 Centre(Ctx c, int cx, int cz) => new int2(cx * c.cv + c.cv / 2, cz * c.cv + c.cv / 2);
    private static int2 CentreOf(Ctx c, int i) => Centre(c, i % c.n, i / c.n);
    private static readonly int2[] N4 = { new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1) };
    private static readonly int2[] N8 = { new int2(1, 0), new int2(-1, 0), new int2(0, 1), new int2(0, -1),
                                          new int2(1, 1), new int2(-1, 1), new int2(1, -1), new int2(-1, -1) };

    /// Square rings of map cells round the origin; within the first ring that
    /// holds a match, the one nearest the origin (ties: the earlier cell).
    private static bool NearestCell(Ctx c, Func<int, int, bool> test, out int bestOut)
    {
        int best = -1;
        bestOut = -1;
        int fcx = c.from.x / c.cv, fcz = c.from.y / c.cv;
        long bestD = long.MaxValue;
        for (int r = 0; r < c.n; r++)
        {
            for (int s = -r; s <= r; s++)
            {
                Try(fcx + s, fcz - r); if (r > 0) Try(fcx + s, fcz + r);
                if (s > -r && s < r) { Try(fcx - r, fcz + s); Try(fcx + r, fcz + s); }
            }
            if (best >= 0) { bestOut = best; return true; }
        }
        return false;
        void Try(int cx, int cz)
        {
            if (!InMap(c, cx, cz)) return;
            long dx = cx - fcx, dz = cz - fcz, d = dx * dx + dz * dz;
            if (d >= bestD || !test(cx, cz)) return;
            bestD = d; best = cz * c.n + cx;
        }
    }

    /// NearestCell, but a candidate `accept` turns down (no dry stand round it)
    /// is skipped and the next nearest tried, up to `tries` candidates.
    private static bool NearestAccepted(Ctx c, Func<int, int, bool> test, Func<int, bool> accept, out int best, out int rejected, int tries = 24)
    {
        var skip = new HashSet<int>();
        best = -1; rejected = 0;
        for (int t = 0; t < tries; t++)
        {
            if (!NearestCell(c, (x, z) => !skip.Contains(z * c.n + x) && test(x, z), out int i)) return false;
            if (accept(i)) { best = i; return true; }
            skip.Add(i); rejected++;
        }
        return false;
    }

    // ---- exact column helpers ----
    private static ColumnSample Col(Ctx c, int x, int z) => ShapeField.Sample(in c.spec, in c.view, in c.o, x + 0.5f, z + 0.5f, 1);

    /// A column the feet may land on: land above the sea, no still water over its
    /// top, its record cell dry and at most `bandMax` (Danger.Walk .. Sheer).
    private static bool StandColumn(Ctx c, int x, int z, int bandMax, out int h)
    {
        h = -1;
        int mc = c.n * c.cv;
        if (x < c.cv || z < c.cv || x >= mc - c.cv || z >= mc - c.cv) return false;
        var rc = c.rec.At(x, z);
        if (rc.IsSea || rc.MoveBand > bandMax) return false;
        int ci = (z / c.cv) * c.n + x / c.cv;
        if (!DryCell(c, ci)) return false;
        var s = Col(c, x, z);
        if (s.height <= c.sea + 2) return false;
        if (s.water != ColumnSample.NO_WATER_Y && s.water > s.height) return false;
        h = s.height;
        return true;
    }

    /// The stand round `subj` (voxels xz): 16 headings starting at `pref` (the
    /// sun side, else toward the search origin), outward from dMin to dMax; the
    /// first column that is a StandColumn and within [refY - maxDrop, refY + maxRise].
    private static bool StandAround(Ctx c, int2 subj, int refY, int dMin, int dMax, int maxRise, int maxDrop,
                                    out int3 stand, float2 pref = default, int bandMax = Danger.Scramble)
    {
        stand = default;
        if (math.lengthsq(pref) < 1e-6f) pref = c.sun;
        if (math.lengthsq(pref) < 1e-6f)
        {
            float2 t = (float2)(c.from - subj);
            pref = math.lengthsq(t) > 1f ? math.normalize(t) : new float2(0f, -1f);
        }
        float a0 = math.atan2(pref.y, pref.x);
        for (int k = 0; k < 16; k++)
        {
            int q = (k + 1) / 2 * ((k & 1) == 1 ? 1 : -1);   // 0, +1, -1, +2, -2, ...
            float a = a0 + q * (math.PI / 8f);
            float2 d = new float2(math.cos(a), math.sin(a));
            for (int r = dMin; r <= dMax; r += 20)
            {
                int x = subj.x + (int)math.round(d.x * r), z = subj.y + (int)math.round(d.y * r);
                if (!StandColumn(c, x, z, bandMax, out int h)) continue;
                if (h > refY + maxRise || h < refY - maxDrop) continue;
                stand = new int3(x, h, z);
                return true;
            }
        }
        return false;
    }

    private static string M(int v) => $"{v * 0.1f:F0} m";

    // ---- the kinds ----

    private static void FindSite(Ctx c, ref Station st, byte kind)
    {
        var list = c.rec.SiteList;
        int best = -1; long bestD = long.MaxValue;
        for (int i = 0; list != null && i < list.Length; i++)
        {
            if (list[i].kind != kind) continue;
            long dx = list[i].centre.x - c.from.x, dz = list[i].centre.y - c.from.y, d = dx * dx + dz * dz;
            if (d < bestD) { bestD = d; best = i; }
        }
        string name = kind == Site.TOWN ? "town" : "village";
        if (best < 0) { st.what = $"no {name} in this world (sites/towns {(c.spec.Towns ? "on" : "off")})"; return; }
        var s = list[best];
        st.subject = new int3(s.centre.x, s.padLevelY + 30, s.centre.y);
        // Just OUTSIDE the site's edge, looking in: the houses are stamped inside the
        // radius and ShapeField does not see them, so a stand inside can face a wall
        // at arm's length (the first seed-42 town still was all wall). Inside only if
        // no outside column fits.
        if (!StandAround(c, s.centre, s.padLevelY, s.radius + 60, s.radius + 400, 80, 80, out st.stand) &&
            !StandAround(c, s.centre, s.padLevelY, s.radius / 3, s.radius, 40, 40, out st.stand))
            st.stand = new int3(s.centre.x, s.padLevelY, s.centre.y);
        st.found = true;
        st.what = $"{name} #{best}: centre {s.centre}, radius {M(s.radius)}, pad y {s.padLevelY}";
    }

    private static void FindForest(Ctx c, ref Station st)
    {
        if (!c.spec.Trees || !c.trees.IsCreated || c.trees.Length != c.n * c.n) { st.what = "trees are off in this world (-trees 0)"; return; }
        // The generator's own tree density plane (TreeTable: landform x movement
        // band, towns cleared): the densest value present, then a 5x5-cell block
        // (40 m) of dry walkable land all at >= 3/4 of it -- deep forest.
        int maxD = 0;
        for (int i = 0; i < c.trees.Length; i++) maxD = math.max(maxD, c.trees[i]);
        if (maxD == 0) { st.what = "no tree cells in this world"; return; }
        int need = (maxD * 3 + 3) / 4;
        bool Deep(int cx, int cz)
        {
            for (int dz = -2; dz <= 2; dz++)
            for (int dx = -2; dx <= 2; dx++)
            {
                int x = cx + dx, z = cz + dz;
                if (!InMap(c, x, z)) return false;
                int j = z * c.n + x;
                if (c.trees[j] < need || !Land(c, j) || !DryCell(c, j) || c.rec.Data[j].MoveBand > Danger.Scramble) return false;
            }
            return true;
        }
        int3 stand = default;
        bool Accept(int i)
        {
            int2 p = CentreOf(c, i);
            return StandAround(c, p, Col(c, p.x, p.y).height, 40, 160, 60, 60, out stand);
        }
        if (!NearestAccepted(c, Deep, Accept, out int k, out int rej))
        { st.what = rej > 0 ? $"deep forest found, but none of the {rej} nearest has a stand" : $"no 40 m block of tree density >= {need} (of {maxD}) on dry land"; return; }
        int2 q = CentreOf(c, k);
        st.stand = stand;
        st.subject = new int3(q.x, stand.y + 20, q.y);   // into the trunks at eye level, not up at the crowns
        st.found = true;
        st.what = $"cell ({k % c.n},{k / c.n}): tree density >= {need} of {maxD} over 5x5 cells, biome {c.rec.Data[k].Biome}" + Skipped(rej);
    }

    private static void FindFord(Ctx c, ref Station st)
    {
        var route = c.map.RouteMask;
        int3 stand = default;
        bool ford = true;
        Func<int, bool> accept = i => StandAround(c, CentreOf(c, i), WY(c, i), 40, 200, 60, 30, out stand);
        int i = -1, rej = 0, rej2 = 0;
        bool ok = route != null && NearestAccepted(c, (cx, cz) =>
        {
            int k = cz * c.n + cx;
            return c.map.WaterClass[k] == Hydrology.RIVER && route[k] != 0;
        }, accept, out i, out rej);
        // No route crosses a river: the nearest one-cell-wide reach (dry on both sides).
        if (!ok)
        {
            ford = false;
            ok = NearestAccepted(c, (cx, cz) =>
            {
                int k = cz * c.n + cx;
                if (c.map.WaterClass[k] != Hydrology.RIVER) return false;
                bool ax = DryCell(c, k + 1) && DryCell(c, k - 1) && Land(c, k + 1) && Land(c, k - 1);
                bool az = DryCell(c, k + c.n) && DryCell(c, k - c.n) && Land(c, k + c.n) && Land(c, k - c.n);
                return ax || az;
            }, accept, out i, out rej2);
        }
        if (!ok) { st.what = rej + rej2 > 0 ? $"rivers found, but none of the {rej + rej2} nearest has a dry stand within 20 m" : "no river in this world"; return; }
        int2 p = CentreOf(c, i);
        int wy = WY(c, i);
        st.stand = stand;
        st.subject = new int3(p.x, wy, p.y);
        st.found = true;
        st.what = (ford ? "route crosses the river" : "no route crossing: a one-cell reach") +
                  $" at cell ({i % c.n},{i / c.n}), water y {wy}, flow {c.map.Flow[i]:F0}" + Skipped(rej + rej2);
    }

    private static string Skipped(int n) => n > 0 ? $" ({n} nearer without a stand skipped)" : "";

    private static void FindWaterfall(Ctx c, ref Station st)
    {
        int jBest = -1;
        bool Fall(int cx, int cz)
        {
            int i = cz * c.n + cx;
            if (c.map.WaterClass[i] != Hydrology.RIVER) return false;
            int drop = 0, jj = -1;
            foreach (var d in N8)
            {
                int x = cx + d.x, z = cz + d.y;
                if (!InMap(c, x, z)) continue;
                int j = z * c.n + x;
                byte w = c.map.WaterClass[j];
                if (w != Hydrology.RIVER && w != Hydrology.LAKE) continue;
                int dd = WY(c, i) - WY(c, j);
                if (dd > drop) { drop = dd; jj = j; }
            }
            if (drop < 100) return false;   // 10 m: RiverDemo's waterfall rule (task 73)
            jBest = jj;
            return true;
        }
        int3 stand = default;
        bool Accept(int top)
        {
            Fall(top % c.n, top / c.n);
            int2 pi = CentreOf(c, top), pj = CentreOf(c, jBest);
            return StandAround(c, pj, WY(c, jBest), 60, 300, 80, 40, out stand, (float2)(pj - pi) * 0.5f + c.sun);
        }
        if (!NearestAccepted(c, Fall, Accept, out int t, out int rej))
        { st.what = rej > 0 ? $"river drops found, but none of the {rej} nearest has a dry stand near its foot" : "no river drop of 10 m+ in this world"; return; }
        Fall(t % c.n, t / c.n);
        int2 a = CentreOf(c, t), b = CentreOf(c, jBest);
        int lo = WY(c, jBest), hi = WY(c, t);
        st.stand = stand;
        st.subject = new int3((a.x + b.x) / 2, (lo + hi) / 2, (a.y + b.y) / 2);
        st.found = true;
        st.what = $"river cell ({t % c.n},{t / c.n}) -> ({jBest % c.n},{jBest / c.n}), drop {M(hi - lo)}" + Skipped(rej);
    }

    private static void FindLakeShore(Ctx c, ref Station st)
    {
        bool Shore(int cx, int cz)
        {
            int i = cz * c.n + cx;
            if (c.map.WaterClass[i] != Hydrology.LAKE) return false;
            int lake = 0; bool dry = false;
            foreach (var d in N8)
            {
                int j = (cz + d.y) * c.n + cx + d.x;
                if (c.map.WaterClass[j] == Hydrology.LAKE) lake++;
            }
            foreach (var d in N4)
            {
                int j = (cz + d.y) * c.n + cx + d.x;
                if (Land(c, j) && DryCell(c, j) && c.rec.Data[j].MoveBand == Danger.Walk) dry = true;
            }
            return lake >= 4 && dry;   // a lake, not a puddle, with walkable shore beside it
        }
        int3 stand = default;
        if (!NearestAccepted(c, Shore, i => StandAround(c, CentreOf(c, i), WY(c, i), 40, 200, 50, 0, out stand), out int k, out int rej))
        { st.what = rej > 0 ? $"lakes found, but none of the {rej} nearest has a dry stand" : "no lake with a walkable shore in this world"; return; }
        int2 p = CentreOf(c, k);
        int wy = WY(c, k);
        st.stand = stand;
        st.subject = new int3(p.x, wy, p.y);
        st.found = true;
        st.what = $"lake cell ({k % c.n},{k / c.n}), water y {wy}" + Skipped(rej);
    }

    private static void FindSeaShore(Ctx c, ref Station st)
    {
        bool Shore(int cx, int cz)
        {
            int i = cz * c.n + cx;
            if (!(c.rec.Data[i].IsSea || c.map.Height[i] <= 0f)) return false;
            foreach (var d in N4)
            {
                int j = (cz + d.y) * c.n + cx + d.x;
                if (Land(c, j) && DryCell(c, j) && c.rec.Data[j].MoveBand == Danger.Walk) return true;
            }
            return false;
        }
        int3 stand = default;
        if (!NearestAccepted(c, Shore, i => StandAround(c, CentreOf(c, i), c.sea, 40, 240, 50, 0, out stand), out int k, out int rej))
        { st.what = rej > 0 ? $"sea shore found, but none of the {rej} nearest cells has a dry stand" : "no walkable sea shore"; return; }
        int2 p = CentreOf(c, k);
        st.stand = stand;
        st.subject = new int3(p.x, c.sea, p.y);
        st.found = true;
        st.what = $"sea cell ({k % c.n},{k / c.n}) beside walkable land" + Skipped(rej);
    }

    private const int SUMMIT_R = 6;        // cells (48 m): the top is the highest within this
    private const int SUMMIT_RING = 10;    // cells (80 m): the drop is measured this far out
    private const int SUMMIT_DROP = 300;   // voxels (30 m): enough fall to glide

    private static void FindSummit(Ctx c, ref Station st)
    {
        int outI = -1;
        bool Top(int cx, int cz)
        {
            int i = cz * c.n + cx;
            if (!Land(c, i) || !DryCell(c, i)) return false;
            if (cx < SUMMIT_RING || cz < SUMMIT_RING || cx >= c.n - SUMMIT_RING || cz >= c.n - SUMMIT_RING) return false;
            float h = c.map.Height[i];
            for (int dz = -SUMMIT_R; dz <= SUMMIT_R; dz++)
            for (int dx = -SUMMIT_R; dx <= SUMMIT_R; dx++)
                if (c.map.Height[(cz + dz) * c.n + cx + dx] > h) return false;
            // The ring cell that falls 30 m+ and faces most away from the sun.
            float bestDot = float.MinValue; int bo = -1;
            float2 look = math.lengthsq(c.sun) > 0f ? -c.sun : new float2(0f, 1f);
            for (int s = -SUMMIT_RING; s <= SUMMIT_RING; s++)
            {
                int2[] ring = { new int2(s, -SUMMIT_RING), new int2(s, SUMMIT_RING), new int2(-SUMMIT_RING, s), new int2(SUMMIT_RING, s) };
                foreach (var q in ring)
                {
                    int j = (cz + q.y) * c.n + cx + q.x;
                    if (h - c.map.Height[j] < SUMMIT_DROP) continue;
                    float dot = math.dot(math.normalize((float2)q), look);
                    if (dot > bestDot) { bestDot = dot; bo = j; }
                }
            }
            if (bo < 0) return false;
            outI = bo;
            return true;
        }
        int3 stand = default;
        bool Accept(int i)
        {
            int2 p = CentreOf(c, i);
            return StandAround(c, p, Col(c, p.x, p.y).height, 0, 80, 30, 60, out stand, bandMax: Danger.Climb);
        }
        if (!NearestAccepted(c, Top, Accept, out int k, out int rej))
        { st.what = rej > 0 ? $"summits found, but none of the {rej} nearest has a stand on top" : "no summit with a 30 m drop in this world"; return; }
        Top(k % c.n, k / c.n);
        int2 po = CentreOf(c, outI);
        st.stand = stand;
        st.subject = new int3(po.x, GroundY(c, outI), po.y);
        st.found = true;
        st.what = $"summit cell ({k % c.n},{k / c.n}) {M(GroundY(c, k) - c.sea)} above the sea, drop {M((int)(c.map.Height[k] - c.map.Height[outI]))} toward ({outI % c.n},{outI / c.n})" + Skipped(rej);
    }

    private static void FindCliff(Ctx c, ref Station st)
    {
        int foot = -1;
        bool Face(int cx, int cz)
        {
            int i = cz * c.n + cx;
            if (!Land(c, i) || c.rec.Data[i].MoveBand != Danger.Sheer) return false;
            float best = float.MinValue; int bk = -1;
            foreach (var d in N4)
            {
                int j = (cz + d.y) * c.n + cx + d.x;
                if (!Land(c, j) || !DryCell(c, j) || c.rec.Data[j].MoveBand != Danger.Walk) continue;
                if (c.map.Height[i] - c.map.Height[j] < 60f) continue;   // a 6 m+ face
                float dot = math.dot((float2)d, c.sun);
                if (dot > best) { best = dot; bk = j; }
            }
            if (bk < 0) return false;
            foot = bk;
            return true;
        }
        int3 stand = default;
        bool Accept(int i)
        {
            Face(i % c.n, i / c.n);
            int2 pi = CentreOf(c, i), pf = CentreOf(c, foot);
            return StandAround(c, pf, GroundY(c, foot), 0, 80, 30, 60, out stand, (float2)(pf - pi));
        }
        if (!NearestAccepted(c, Face, Accept, out int k, out int rej))
        { st.what = rej > 0 ? $"sheer faces found, but none of the {rej} nearest has a stand at its foot" : "no sheer face above walkable ground"; return; }
        Face(k % c.n, k / c.n);
        int2 a = CentreOf(c, k), f = CentreOf(c, foot);
        int fy = GroundY(c, foot);
        st.stand = stand;
        st.subject = new int3((a.x + f.x) / 2, (GroundY(c, k) + fy) / 2, (a.y + f.y) / 2);
        st.found = true;
        st.what = $"sheer cell ({k % c.n},{k / c.n}) {M(GroundY(c, k) - fy)} above its walkable foot" + Skipped(rej);
    }

    private static void FindCave(Ctx c, ref Station st)
    {
        int g0x = c.from.x >> Stamps.CELL_SHIFT, g0z = c.from.y >> Stamps.CELL_SHIFT;
        int gn = (c.n * c.cv) >> Stamps.CELL_SHIFT;
        for (int r = 0; r <= gn; r++)
        {
            long bestD = long.MaxValue; Stamps.Stamp best = default; int bestG = 0;
            for (int gz = g0z - r; gz <= g0z + r; gz++)
            for (int gx = g0x - r; gx <= g0x + r; gx++)
            {
                if (math.max(math.abs(gx - g0x), math.abs(gz - g0z)) != r) continue;
                if (gx < 0 || gz < 0 || gx > gn || gz > gn) continue;
                if (!Stamps.CellStamp(in c.o, gx, gz, out var s) || s.kind != Stamps.CaveMouth) continue;
                int px = (int)s.pos.x, pz = (int)s.pos.y;
                if (px < c.cv || pz < c.cv || px >= (c.n - 1) * c.cv || pz >= (c.n - 1) * c.cv) continue;
                if (!Col(c, px, pz).stamp3D) continue;   // the generator dropped it (sea, lake, no fit)
                Stamps.SampleSiteHeight(in c.spec, in c.view, s.pos, out int sg);
                if (c.spec.StampFit && !Stamps.FitCave(in c.spec, in c.view, ref s, sg, out _)) continue;
                long dx = px - c.from.x, dz = pz - c.from.y, d = dx * dx + dz * dz;
                if (d < bestD) { bestD = d; best = s; bestG = sg; }
            }
            if (bestD == long.MaxValue) continue;
            float rad = Stamps.CaveRadius(in best);
            int2 pos = (int2)best.pos;
            int2 back = new int2((int)math.round(-best.dir.x * (rad + 40f)), (int)math.round(-best.dir.y * (rad + 40f)));
            if (!StandAround(c, pos + back, bestG, 0, 200, 60, 80, out st.stand, -best.dir))
            { st.what = $"cave at {pos}: no dry stand outside its mouth"; return; }
            st.subject = new int3(pos.x + (int)(best.dir.x * rad), bestG - (int)(rad * 0.3f), pos.y + (int)(best.dir.y * rad));
            st.found = true;
            st.what = $"cave mouth stamp at {pos}, radius {M((int)rad)}, axis ({best.dir.x:F2},{best.dir.y:F2})";
            return;
        }
        st.what = "no cave mouth stamp in this world";
    }

    private static void FindOre(Ctx c, ref Station st)
    {
        if (!c.oreCells.IsCreated || c.oreCells.Length <= 1 || !c.spec.Ores2) { st.what = "ore rules are off in this world (-ores 0)"; return; }
        int3 ore = default; int2 outDir = default; byte oreMat = 0;
        int scanned = 0;
        bool Vein(int cx, int cz)
        {
            int i = cz * c.n + cx;
            int band = c.rec.Data[i].MoveBand;
            if (!Land(c, i) || !DryCell(c, i) || band < Danger.Climb || c.rec.Data[i].IsRoute) return false;
            if (++scanned > 4000) return false;   // a bound, so an ore-less world costs < ~1 s
            for (int sz = 0; sz < 4; sz++)
            for (int sx = 0; sx < 4; sx++)
            {
                int x = cx * c.cv + 10 + sx * 20, z = cz * c.cv + 10 + sz * 20;
                var s = Col(c, x, z);
                float step = ShapeField.MaxStep(in c.spec, in c.view, in c.o, x + 0.5f, z + 0.5f, 1, s.height);
                if (!(step > OreRules.VEIN_STEP)) continue;
                uint cell = c.oreCells[Ores.CellIndex(x, z, c.n, c.cv)];
                // the lowest 4-neighbour column at 1 voxel: the face looks that way
                int lowH = int.MaxValue; int2 low = default;
                foreach (var d in N4)
                {
                    int hn = Col(c, x + d.x, z + d.y).height;
                    if (hn < lowH) { lowH = hn; low = d; }
                }
                int maxDepth = (int)step + OreRules.VEIN_MARGIN;
                for (int depth = 0; depth <= maxDepth; depth++)
                {
                    int y = s.height - depth;
                    if (y <= lowH) break;   // below the neighbour's top: not on the face
                    if (!OreRules.VeinColumn(cell, step, depth, y)) continue;
                    byte m = OreRules.Vein(in c.spec, s.biome, cell, x, y, z);
                    if (m == 0) continue;
                    ore = new int3(x, y, z); outDir = low; oreMat = m;
                    return true;
                }
            }
            return false;
        }
        if (!NearestCell(c, Vein, out int ci)) { st.what = $"no exposed wall vein found ({scanned} cliff cells scanned)"; return; }
        if (!StandAround(c, ore.xz, ore.y, 20, 160, 40, 200, out st.stand, (float2)outDir, Danger.Climb))
        { st.what = $"vein at {ore}: no stand in front of the face"; return; }
        st.subject = ore;
        st.found = true;
        st.what = $"wall vein of GenMat {oreMat} at {ore} (cell ({ci % c.n},{ci / c.n})), face toward {outDir}";
    }

    private static void FindPocket(Ctx c, ref Station st, Func<byte, bool> fluid, string name)
    {
        int[] plane = c.map.PocketPlane;
        if (plane == null) { st.what = "fluid pockets are off in this world (-fluidpockets 0)"; return; }
        int pn = FluidPockets.PlaneCells(in c.spec);
        long bestD = long.MaxValue; FluidPockets.Site best = default;
        for (int i = 0; i < pn * pn && (i + 1) * FluidPockets.STRIDE <= plane.Length; i++)
        {
            if (plane[i * FluidPockets.STRIDE + 3] == 0) continue;
            var s = FluidPockets.Decode(plane, i);
            if (!fluid(s.fluid)) continue;
            long dx = s.cx - c.from.x, dz = s.cz - c.from.y, d = dx * dx + dz * dz;
            if (d < bestD) { bestD = d; best = s; }
        }
        if (bestD == long.MaxValue) { st.what = $"no {name} pond in this world"; return; }
        int2 p = new int2(best.cx, best.cz);
        int rr = math.max(best.rx, best.rz) + FluidPockets.BankBand(best.up, best.dn);
        if (!StandAround(c, p, best.level, rr + 20, rr + 300, 80, 60, out st.stand))
        { st.what = $"{name} pond at {p}: no dry stand round it"; return; }
        st.subject = new int3(p.x, best.level, p.y);
        st.found = true;
        st.what = $"{name} pond (GenMat {best.fluid}) at {p}, {M(best.rx * 2)} x {M(best.rz * 2)}, level y {best.level}";
    }

    // =====================================================================
    // The landing (game and tests): task 32d's dry-column rule on the LOADED world
    // =====================================================================

    public const int BODY_ROOM = 18;   // voxels of air the body needs above the feet (1.8 m)
    public const int SKY_ROOM = 120;   // voxels of air that count as open sky over the feet (12 m)

    /// Nearest column to `stand` (8-voxel grid, square rings out to maxR) with
    /// a GROUND voxel within `tol` of the map's ground `groundY`: the highest
    /// solid (not air, not fluid) voxel in [groundY - tol, groundY + tol] with
    /// BODY_ROOM voxels of air over it, every chunk it reads resident. Under a
    /// tree crown this is the forest floor, never the crown (task 267: the old
    /// "topmost voxel" rule refused every column of a forest). col.y = that voxel.
    /// OPEN SKY FIRST: a column with SKY_ROOM of air over it wins anywhere within
    /// maxR (a town station landed inside a house: its floor had body room);
    /// only if there is none, the body-room rule (the forest floor under crowns).
    public static bool TryLand(IWorldQuery world, Func<int3, bool> residentChunk, int3 stand, int groundY,
                               int maxR, int tol, out int3 col)
        => TryLand(world, residentChunk, stand, groundY, maxR, tol, SKY_ROOM, out col)
        || TryLand(world, residentChunk, stand, groundY, maxR, tol, BODY_ROOM, out col);

    private static bool TryLand(IWorldQuery world, Func<int3, bool> residentChunk, int3 stand, int groundY,
                                int maxR, int tol, int room, out int3 col)
    {
        col = default;
        for (int r = 0; r <= maxR; r += 8)
        {
            long best = long.MaxValue;
            for (int dz = -r; dz <= r; dz += 8)
            for (int dx = -r; dx <= r; dx += 8)
            {
                if (math.max(math.abs(dx), math.abs(dz)) != r) continue;
                long d2 = (long)dx * dx + (long)dz * dz;
                if (d2 >= best) continue;
                int t = GroundTop(world, residentChunk, stand.x + dx, stand.z + dz, groundY, tol, room);
                if (t < 0) continue;
                best = d2;
                col = new int3(stand.x + dx, t, stand.z + dz);
            }
            if (best != long.MaxValue) return true;
        }
        return false;
    }

    /// The highest y in [groundY - tol, groundY + tol] whose voxel is solid with
    /// `room` air voxels above it (default BODY_ROOM); -1 if none, or a chunk read
    /// is not resident.
    public static int GroundTop(IWorldQuery world, Func<int3, bool> residentChunk, int x, int z, int groundY, int tol, int room = BODY_ROOM)
    {
        int lo = groundY - tol, hi = groundY + tol;
        for (int y = hi + room; y >= lo; y -= EngineConfig.CHUNK_EDGE_VOXELS)
            if (!residentChunk(CoordMath.VoxelToChunk(new int3(x, y, z)))) return -1;
        if (!residentChunk(CoordMath.VoxelToChunk(new int3(x, lo, z)))) return -1;
        int air = 0;   // air voxels counted down from hi + room
        for (int y = hi + room; y >= lo; y--)
        {
            byte m = world.GetVoxel(new int3(x, y, z));
            if (m == Materials.Air) { air++; continue; }
            if (y <= hi && air >= room && !MaterialRules.IsFluidMaterial(m)) return y;
            air = 0;
        }
        return -1;
    }
}
