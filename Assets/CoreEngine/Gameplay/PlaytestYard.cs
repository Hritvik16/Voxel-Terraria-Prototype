// Assets/CoreEngine/Gameplay/PlaytestYard.cs
//
// TASK 267: the Playtest TEST YARD beside the play start. One 16 x 12 m pad with
// a piece per feature: a water pool, a lava / reaction tray, a 6 m climbing wall
// with two torches, a 12 m grapple pillar, a sand pile and a row of dig cubes,
// one per pick tier (loam .. bedrock).
//
// BUILT THROUGH THE NORMAL EDIT PATH ONLY: EditService.SetBox (the CPU is the sole
// terrain writer, ChunkStore.SetVoxel underneath; the mirror marks, fluid wakes
// and torch lights come with it). No generator change: the yard is a player's
// edit like any other (with KEEP=1 it is in the deltas).
//
// THE PLAN IS DATA: Plan() lists axis-aligned boxes; later boxes overwrite
// earlier ones, and Build() writes them in order. The whole footprint is first
// set to the slab and to air above it, so a rebuild restores the exact same
// voxels whatever happened since (the slab's body under its 0.2 m floor is
// FILL-ONLY: it fills air and fluid, ground that is already solid is left as it
// is -- writing 0.77 M voxels of stone over stone was 90 % of the first build) (idempotent: a second Build on an untouched
// yard writes nothing). PlaytestYardTests checks every voxel against Expected().
//
// THE SITE: FindSite() takes the nearest flat dry footprint to the start from
// the map's own columns (ShapeField), the start column kept outside it -- the
// same "data, not coordinates" rule as the stations.
//
// Cost: ~3.1 M voxel reads once per Build (the 160 x 120 x 160 clear, mostly air
// already: no write). Writes: the 0.2 m floor, the pieces and what fills a hollow
// under the floor (fill-only), ~0.1-0.2 M voxels on open ground. Nothing per frame.

using System.Collections.Generic;
using TerrainGen;
using Unity.Mathematics;
using VoxelEngine.WorldGen;

public static class PlaytestYard
{
    public const int SIZE_X = 160, SIZE_Z = 120;   // voxels: 16 x 12 m
    public const int CLEAR_H = 160;                // air cleared above the slab (16 m)
    public const int SLAB_DEPTH = 40;
    public const int OPEN_MAX_R = 4000;            // voxels: how far the yard looks for open ground (400 m)              // the slab reaches 4 m under the floor (fills a hollow)

    public struct Box { public int3 lo, hi; public byte mat; public string tag; public bool fillOnly; }   // inclusive corners; fillOnly: writes only over air / fluid

    public static byte Marble => Materials.FromTg2(GenMat.Marble);
    public static byte Slab => Materials.FromTg2(GenMat.Limestone);
    public static byte Wall => Materials.FromTg2(GenMat.KopjeGranite);

    /// The dig cubes, softest first: what each pick tier can dig (Tools.RequiredTier).
    public static readonly (byte genMat, string name)[] DigTiers =
    {
        (GenMat.Loam, "loam"), (GenMat.Limestone, "limestone"), (Ores.Copper, "copper ore"), (Ores.Gold, "gold ore"),
        (Ores.Iron, "iron ore"), (Ores.Cobalt, "cobalt ore"), (Ores.Emberstone, "emberstone"), (GenMat.Bedrock, "bedrock"),
    };

    /// The torches-at-night view (offsets from the origin; y above the floor voxel): eye 1.7 m
    /// up on the open floor between the reaction tray and the dig row, looking at the climbing
    /// wall's two torches. The front and above views are placed on the sun side by the game.
    public static readonly int3 NightView = new int3(120, 17, 58);
    /// The walk-in view: on the pad's open back strip (z 102-119 is free floor from x 42), looking over the yard.
    public static readonly int3 FrontView = new int3(110, 17, 114);
    public static readonly int3 FrontLook = new int3(70, 12, 30);
    public static readonly int3 NightLook = new int3(120, 23, 18);

    public const string Hint =
        "Pool: swim (Left Ctrl dives). Tray: lava | water -- Creative + V pours. Wall: walk in, hold W to climb. " +
        "Pillar: grapple (hold F). Sand pile: dig / slide. Dig cubes left to right: softest to bedrock (Z / X pick tier).";
    public const string NightHint =
        "Midnight: the wall's two torches light the yard (torch flood). Place more (RMB, torches in the hotbar); F7 > Torch light flips flood / point lights.";

    /// origin = the slab's top voxel at the footprint's min corner (x, floorY, z).
    public static List<Box> Plan(int3 origin)
    {
        var b = new List<Box>();
        int x0 = origin.x, z0 = origin.z, f = origin.y, g = f + 1;   // g: the first row above the floor
        void Add(string tag, int ax, int ay, int az, int bx, int by, int bz, byte m, bool fillOnly = false) =>
            b.Add(new Box { tag = tag, lo = new int3(x0 + ax, ay, z0 + az), hi = new int3(x0 + bx, by, z0 + bz), mat = m, fillOnly = fillOnly });

        // the pad: a 0.2 m floor, the slab under it down to SLAB_DEPTH filling only air / fluid, air above
        Add("slab fill", 0, f - SLAB_DEPTH, 0, SIZE_X - 1, f - 2, SIZE_Z - 1, Slab, fillOnly: true);
        Add("floor", 0, f - 1, 0, SIZE_X - 1, f, SIZE_Z - 1, Slab);
        Add("clear", 0, g, 0, SIZE_X - 1, g + CLEAR_H - 1, SIZE_Z - 1, Materials.Air);

        // 1. water pool: a marble tray 4 x 4 m outside, 1 m of water
        Add("pool rim", 8, g, 8, 47, g + 11, 47, Marble);
        Add("pool hollow", 10, g, 10, 45, g + 11, 45, Materials.Air);
        Add("pool water", 10, g, 10, 45, g + 9, 45, Materials.Water);

        // 2. reaction tray: lava | marble divider | water; sand and snow standing in the lava
        Add("tray rim", 52, g, 8, 91, g + 11, 47, Marble);
        Add("tray hollow", 54, g, 10, 89, g + 11, 45, Materials.Air);
        Add("tray lava", 54, g, 10, 71, g + 3, 45, Materials.Lava);
        Add("tray divider", 72, g, 10, 73, g + 11, 45, Marble);
        Add("tray water", 74, g, 10, 89, g + 7, 45, Materials.Water);
        Add("tray sand", 56, g, 12, 61, g + 7, 17, Materials.FromTg2(GenMat.Sand));
        Add("tray snow", 56, g, 38, 61, g + 7, 43, Materials.FromTg2(GenMat.Snow));

        // 3. climbing wall 4 m wide, 6 m tall, 0.8 m thick; two torches on its front
        Add("climb wall", 100, g, 10, 139, g + 59, 17, Wall);
        Add("torch", 108, g + 22, 18, 108, g + 22, 18, Materials.Torch);
        Add("torch", 131, g + 22, 18, 131, g + 22, 18, Materials.Torch);

        // 4. grapple pillar 0.8 x 0.8 m, 12 m tall
        Add("grapple pillar", 148, g, 10, 155, g + 119, 17, Wall);

        // 5. sand pile: a stepped 3.2 m pyramid
        for (int k = 0; k < 4; k++)
            Add("sand pile", 10 + 4 * k, g + 4 * k, 70 + 4 * k, 41 - 4 * k, g + 4 * k + 3, 101 - 4 * k, Materials.FromTg2(GenMat.Sand));

        // 6. dig cubes: 0.8 m, one per tier, 0.4 m apart, a marble plinth under the row
        Add("dig plinth", 58, g, 68, 155, g, 79, Marble);
        for (int t = 0; t < DigTiers.Length; t++)
            Add("dig " + DigTiers[t].name, 60 + 12 * t, g + 1, 70, 67 + 12 * t, g + 8, 77, Materials.FromTg2(DigTiers[t].genMat));
        return b;
    }

    /// What Plan(origin) leaves at v (the last box holding it), or -1 outside every box.
    /// fillOnly: that box only fills air / fluid (a solid voxel there stays as it was).
    public static int Expected(List<Box> plan, int3 v, out bool fillOnly)
    {
        fillOnly = false;
        for (int i = plan.Count - 1; i >= 0; i--)
        {
            var p = plan[i];
            if (math.all(v >= p.lo) && math.all(v <= p.hi)) { fillOnly = p.fillOnly; return p.mat; }
        }
        return -1;
    }

    /// A fill-only box writes over this (air or a fluid), not over solid ground.
    public static bool Fillable(byte m) => m == Materials.Air || MaterialRules.IsFluidMaterial(m);

    /// The whole yard's box (inclusive), for tests and the game's residency wait.
    public static void Bounds(int3 origin, out int3 lo, out int3 hi)
    {
        lo = new int3(origin.x, origin.y - SLAB_DEPTH, origin.z);
        hi = new int3(origin.x + SIZE_X - 1, origin.y + CLEAR_H, origin.z + SIZE_Z - 1);
    }

    /// Writes the plan through the edit path. Each voxel is written once, by the
    /// box that has the last word on it (so a rebuild of an untouched yard writes
    /// nothing, and the clear never wipes a piece only to put it back). Per box:
    /// EditService.WriteVoxelDeferred for the voxels, then ONE wake scan
    /// (NotifyEditedRegion) and one torch-flood box (TorchFloodPool.NotifyBox),
    /// SetBox's sequence; a voxel that is or was emissive goes through
    /// TrySetVoxel instead, so the torch registry sees it (SetBox would not).
    /// Returns voxels changed.
    public static int Build(EditService edits, IWorldQuery world, int3 origin)
    {
        var plan = Plan(origin);
        int changed = 0;
        var later = new List<Box>();
        for (int i = 0; i < plan.Count; i++)
        {
            var p = plan[i];
            later.Clear();
            for (int j = i + 1; j < plan.Count; j++)
                if (math.all(plan[j].lo <= p.hi) && math.all(plan[j].hi >= p.lo)) later.Add(plan[j]);
            bool emissive = MaterialRules.IsEmissiveMaterial(p.mat);
            int n = 0;
            var col = new List<Box>();
            for (int z = p.lo.z; z <= p.hi.z; z++)
            for (int x = p.lo.x; x <= p.hi.x; x++)
            {
                col.Clear();
                foreach (var q in later) if (x >= q.lo.x && x <= q.hi.x && z >= q.lo.z && z <= q.hi.z) col.Add(q);
                for (int y = p.lo.y; y <= p.hi.y; y++)
                {
                    int final = p.mat;
                    for (int k = col.Count - 1; k >= 0; k--)
                        if (y >= col[k].lo.y && y <= col[k].hi.y) { final = col[k].mat; break; }
                    if (final != p.mat) continue;   // a later box owns this voxel
                    var v = new int3(x, y, z);
                    byte prev = world.GetVoxel(v);
                    if (prev == p.mat) continue;
                    if (p.fillOnly && !Fillable(prev)) continue;   // solid ground under the floor stays
                    bool w = emissive || MaterialRules.IsEmissiveMaterial(prev) ? edits.TrySetVoxel(v, p.mat) : edits.WriteVoxelDeferred(v, p.mat);
                    if (w) n++;
                }
            }
            if (n > 0)
            {
                edits.NotifyEditedRegion(p.lo, p.hi);
                VoxelEngine.Rendering.TorchFloodPool.NotifyBox(p.lo, p.hi);
            }
            changed += n;
        }
        return changed;
    }

    /// THE SITE: a flat dry footprint near `startXZ` (voxels), candidates on a
    /// 40-voxel grid: every 20-voxel sample of the footprint is land with no still
    /// water, its record cell dry and Walk, the samples' height range <= `maxRange`,
    /// and the start column at least 40 voxels outside the footprint. origin.y =
    /// the highest sample (the slab fills the rest).
    /// FEWEST TREES (task 267: a yard in the start's forest had crowns over the
    /// pad and hid it): within OPEN_MAX_R (400 m), the candidate whose footprint
    /// and one map cell round it carry the least total tree density (the
    /// generator's own TreeTable plane, one byte per cell; 0 = no trees), no
    /// route or feature cell under it, 20 m clear of every town / village; ties
    /// go to the nearest. Without trees (or no such candidate): the nearest flat
    /// one within maxR. treeSum = that total (-1: the fallback). false = no ground.
    public static bool FindSite(TerrainGenChunkSource src, int2 startXZ, out int3 origin, int maxR = 1600, int maxRange = 15)
        => FindSite(src, startXZ, out origin, out _, maxR, maxRange);

    public static bool FindSite(TerrainGenChunkSource src, int2 startXZ, out int3 origin, out int treeSum, int maxR = 1600, int maxRange = 15)
    {
        var trees = src.PointTreePlane;
        bool anyTrees = src.Spec.Trees && trees.IsCreated && trees.Length == src.Spec.mapCells * src.Spec.mapCells;
        treeSum = -1;
        if (anyTrees && Search(src, startXZ, out origin, math.max(maxR, OPEN_MAX_R), maxRange, true, out treeSum)) return true;
        treeSum = -1;
        return Search(src, startXZ, out origin, maxR, maxRange, false, out _);
    }

    /// Total tree density of the map cells under the footprint and one round it;
    /// -1 when a cell is off the map, a route or a feature, or a town / village
    /// site is within 20 m (their cells are tree-free too).
    private static int TreeSum(TerrainGenChunkSource src, int x0, int z0)
    {
        var trees = src.PointTreePlane;
        var rec = src.Map.Record;
        int n = src.Spec.mapCells, cv = src.Spec.mapCellVoxels;
        int c0x = (x0 - cv) / cv, c0z = (z0 - cv) / cv, c1x = (x0 + SIZE_X + cv) / cv, c1z = (z0 + SIZE_Z + cv) / cv;
        int sum = 0;
        for (int cz = c0z; cz <= c1z; cz++)
        for (int cx = c0x; cx <= c1x; cx++)
        {
            if (cx < 0 || cz < 0 || cx >= n || cz >= n) return -1;
            int i = cz * n + cx;
            if (rec.Data[i].IsRoute || rec.Data[i].IsFeature) return -1;
            sum += trees[i];
        }
        var sites = rec.SiteList;
        long cxv = x0 + SIZE_X / 2, czv = z0 + SIZE_Z / 2, half = SIZE_X / 2 + 200;
        for (int k = 0; sites != null && k < sites.Length; k++)
        {
            long dx = sites[k].centre.x - cxv, dz = sites[k].centre.y - czv, rr = sites[k].radius + half;
            if (dx * dx + dz * dz < rr * rr) return -1;
        }
        return sum;
    }

    /// byTrees false: the nearest flat candidate (stops at the first ring with one).
    /// byTrees true: every ring to maxR; the least tree sum, then the nearest. The
    /// flatness samples run only for a candidate that would beat the best so far.
    private static bool Search(TerrainGenChunkSource src, int2 startXZ, out int3 origin, int maxR, int maxRange, bool byTrees, out int bestSum)
    {
        origin = default;
        bestSum = int.MaxValue;
        var spec = src.Spec; var view = src.Map.View; var o = src.O; var rec = src.Map.Record;
        if (rec == null) return false;
        int sea = spec.seaLevelY, mc = spec.mapCells * spec.mapCellVoxels;
        long best = long.MaxValue;
        bool found = false;
        for (int r = 0; r <= maxR; r += 40)
        {
            for (int dz = -r; dz <= r; dz += 40)
            for (int dx = -r; dx <= r; dx += 40)
            {
                if (math.max(math.abs(dx), math.abs(dz)) != r) continue;
                // candidate: the footprint's centre at start + (dx, dz)
                int cx = startXZ.x + dx, cz = startXZ.y + dz;
                int x0 = cx - SIZE_X / 2, z0 = cz - SIZE_Z / 2;
                if (x0 < spec.mapCellVoxels || z0 < spec.mapCellVoxels || x0 + SIZE_X >= mc - spec.mapCellVoxels || z0 + SIZE_Z >= mc - spec.mapCellVoxels) continue;
                if (startXZ.x >= x0 - 40 && startXZ.x < x0 + SIZE_X + 40 && startXZ.y >= z0 - 40 && startXZ.y < z0 + SIZE_Z + 40) continue;
                long d2 = (long)dx * dx + (long)dz * dz;
                int sum = 0;
                if (byTrees)
                {
                    sum = TreeSum(src, x0, z0);
                    if (sum < 0 || sum > bestSum || (sum == bestSum && d2 >= best)) continue;
                }
                else if (d2 >= best) continue;
                int lo = int.MaxValue, hi = int.MinValue;
                bool ok = true;
                for (int sz = 0; sz <= SIZE_Z && ok; sz += 20)
                for (int sx = 0; sx <= SIZE_X && ok; sx += 20)
                {
                    int x = x0 + sx, z = z0 + sz;
                    var rc = rec.At(x, z);
                    if (rc.IsSea || rc.MoveBand != Danger.Walk) { ok = false; break; }
                    if (src.Map.WaterClass[(z / spec.mapCellVoxels) * spec.mapCells + x / spec.mapCellVoxels] != Hydrology.DRY) { ok = false; break; }
                    var c = ShapeField.Sample(in spec, in view, in o, x + 0.5f, z + 0.5f, 1);
                    if (c.height <= sea + 2 || (c.water != ColumnSample.NO_WATER_Y && c.water > c.height)) { ok = false; break; }
                    lo = math.min(lo, c.height); hi = math.max(hi, c.height);
                    if (hi - lo > maxRange) ok = false;
                }
                if (!ok) continue;
                best = d2; bestSum = sum; origin = new int3(x0, hi, z0); found = true;
            }
            if (found && !byTrees) return true;
        }
        return found;
    }
}
