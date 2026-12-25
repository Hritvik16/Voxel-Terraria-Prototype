// Assets/TerrainGen/Props.cs
//
// Task 253 (WORLD_FILL_BUDGET.md sec. 5, experiment E4; `-solidprops 0|1|2|3`, TerrainSpec.solidProps,
// DEFAULT 0 = every byte as before): SOLID VOXEL PROPS -- boulders and fallen logs -- as a MEMORY CARD
// experiment: how many GPU bodies / CPU bricks does one solid prop cost, how much of it is sealed, and
// does it add tier-0 ray steps (WORLD_FILL_BUDGET sec. 1b.3 predicts ~0 for solid content)?
//
// THE STAMP PATH. A prop is a TerrainGen.Tree entry (Tree.shape bit SHAPE_PROP) with 1-2 TreePrim
// primitives (BLOB boulders, CAPSULE logs), all in the LAST pass (leaf = 1, after every leaf primitive), appended AFTER
// task 192's trees and task 210's library instances in the same gather (TerrainGenChunkSource.GatherTrees / PointTree). So every consumer
// the trees already have gets the props with no new code path, and they agree voxel for voxel:
//   LOD 0        OverlayTrees pass 1, after every tree voxel (a prop takes only the air the trees left)
//   shells 1-3   the same at each coarse voxel's sample point; shells > MAX_SHELL gather none
//   point query  Trees.MaterialAt (prims in the same order: 192's, then the props)
//   far band     none (a 3.2 m prop is below a 12.8 m texel)
// Props fill AIR only (the tree rule, and after the trees): never inside rock, water or a tree, so a boulder's buried half keeps the
// soil, and the CPU stays the sole terrain writer (generated voxels, CLAUDE.md invariants).
//
// EFFICIENT BY CONSTRUCTION (rule 11): a prop is a pure function of (seed, its 3.2 m prop cell): nothing is
// stored per prop (no instance list, no new pass, no per-frame work); its voxels are the only cost. The
// shapes are closed and convex-ish, so the interior bricks come out UNIFORM solid (no CPU brick, no GPU
// body) or sealed (all-opaque inside an opaque shell: no GPU body since 201a). Only the surface skin
// pays -- that is what this experiment measures.
//
// PLACEMENT, from local data only (memory "no terrain-specific engineering"):
//   density   spec.solidProps 1 / 2 / 3 = 1 / 4 / 16 props per 16 prop cells (a cell's hash picks it)
//   mask      the tree density plane (TreeTable.CellValue) is not 0: no props on sea, route corridors,
//             signature-feature cells or sheer ground; none inside a town site (Towns.TopOver)
//   column    the anchor column (ShapeField.Sample) is above sea, dry, with no stamp or opening (the tree rule)
//   slope     boulder: the 4 ground heights at +-(radius + 1) differ from the anchor's by <= that distance
//             (<= 45 deg); log: its two ends' grounds differ by <= 0.4 x its length, the middle not below
//             the lower end by more than its radius (no bridge over a dip)
//   kind      a log with probability LOG16[biome] / 16 (biomes that grow wood: forest, jungle, snow, savanna),
//             else a boulder
//   material  boulder: the biome's rock (ROCK); log: the biome's trunk wood (Trees.Wood)
// COORDINATES: the prop grid is integer (>> CELL_SHIFT); primitives are relative to the anchor (int3).
using Unity.Mathematics;

namespace TerrainGen
{
    public static unsafe class Props
    {
        public const int CELL_SHIFT = 5, CELL = 1 << CELL_SHIFT;   // 3.2 m cells, at most one prop each
        public const int JITTER_MARGIN = 4, JITTER_SPAN = 24;       // anchor at [4, 28) inside its cell
        /// No prop voxel lies further than this from its anchor column (x or z); Build rejects one that would.
        public const int REACH = 31;
        /// ... nor more than this above its anchor's ground.
        public const int MAX_HEIGHT = 40;
        /// Primitives per prop (boulder: 1-2 blobs; log: the trunk + an optional branch stub).
        public const int MAX_PRIMS = 2;
        /// Shells above this draw no props (0.8 m voxels; a 1.2-2.8 m prop is 2-3 voxels there).
        public const int MAX_SHELL = 3;
        /// Tree.shape bit of a prop entry (192's forms are 0-3, SHAPE_LIB is 0x80); shape & 1 = the kind.
        public const byte SHAPE_PROP = 0x40;
        public const byte KIND_BOULDER = 0, KIND_LOG = 1;

        /// Props per 16 prop cells at spec.solidProps 0..3.
        private static readonly byte[] PER16 = { 0, 1, 4, 16 };
        /// Logs per 16 props by GenBiome: forest, desert, snow, jungle, savanna, badlands (wood-growing biomes only).
        private static readonly byte[] LOG16 = { 8, 0, 6, 8, 4, 0 };
        private const uint SALT = 0x50B07D3u;

        public static int PerSixteen(byte level) => PER16[math.min((int)level, 3)];

        /// The biome's boulder rock (one of its own strata).
        public static byte Rock(byte biome)
        {
            switch (biome)
            {
                case GenBiome.Desert: return GenMat.RedSandstone;
                case GenBiome.Snow: return GenMat.Basalt;
                case GenBiome.Jungle: return GenMat.MossRock;
                case GenBiome.Savanna: return GenMat.KopjeGranite;
                case GenBiome.Badlands: return GenMat.RedBand;
                default: return GenMat.Granite;
            }
        }

        public static bool IsProp(in Tree t) => (t.shape & SHAPE_PROP) != 0;

        // ---- the gather ----

        /// Prop cells whose prop can touch fine columns [x0, x1] x [z0, z1].
        public static int4 CellRange(int x0, int z0, int x1, int z1)
            => new int4((x0 - REACH) >> CELL_SHIFT, (z0 - REACH) >> CELL_SHIFT, (x1 + REACH) >> CELL_SHIFT, (z1 + REACH) >> CELL_SHIFT);

        /// Upper bound on the props Gather can return for that footprint.
        public static int MaxProps(int x0, int z0, int x1, int z1)
        {
            int4 r = CellRange(x0, z0, x1, z1);
            return (r.z - r.x + 1) * (r.w - r.y + 1);
        }

        /// Every prop touching fine columns [x0, x1] x [z0, z1], in cell order (z, then x), appended at
        /// trees[0..] with their primitives at prims[primCount..] (primCount advanced). Returns the count;
        /// `top` = max(top, highest prop voxel). 0 without spec.SolidProps or the tree plane.
        public static int Gather(in TerrainSpec spec, in MapView map, in Offsets o, int x0, int z0, int x1, int z1,
                                 Tree* trees, int treeCap, TreePrim* prims, int primCap, ref int primCount, ref int top)
        {
            if (!spec.SolidProps || map.trees == null) return 0;
            int4 r = CellRange(x0, z0, x1, z1);
            int n = 0;
            for (int cz = r.y; cz <= r.w; cz++)
            for (int cx = r.x; cx <= r.z; cx++)
            {
                if (n >= treeCap || primCount + MAX_PRIMS > primCap) return n;
                int start = primCount;
                if (!Build(in spec, in map, in o, cx, cz, prims, ref primCount, out Tree t)) continue;
                if (t.hi.x < x0 || t.lo.x > x1 || t.hi.z < z0 || t.lo.z > z1) { primCount = start; continue; }
                trees[n++] = t;
                top = math.max(top, t.hi.y);
            }
            return n;
        }

        // ---- one cell's prop ----

        /// The prop of prop cell (cx, cz), or false. Appends its primitives at prims[n..] (n advanced;
        /// restored when there is no prop).
        public static bool Build(in TerrainSpec spec, in MapView map, in Offsets o, int cx, int cz,
                                 TreePrim* prims, ref int n, out Tree t)
        {
            t = default;
            if (map.trees == null || !spec.SolidProps) return false;
            uint seed = spec.seed ^ SALT;
            if ((Ores.Hash(seed, cx, 1, cz) & 15u) >= PerSixteen(spec.solidProps)) return false;   // the density pick
            uint h0 = Ores.Hash(seed, cx, 0, cz);
            int ax = (cx << CELL_SHIFT) + JITTER_MARGIN + Span(h0 & 0xFFFFu, JITTER_SPAN);
            int az = (cz << CELL_SHIFT) + JITTER_MARGIN + Span(h0 >> 16, JITTER_SPAN);
            if (ax < 0 || az < 0 || ax >= spec.worldSizeVoxels || az >= spec.worldSizeVoxels) return false;
            if (map.trees[Ores.CellIndex(ax, az, spec.mapCells, spec.mapCellVoxels)] == 0) return false;   // the mask

            var c = ShapeField.Sample(in spec, in map, in o, ax + 0.5f, az + 0.5f, 1);
            if (c.height <= spec.seaLevelY) return false;
            if (c.water != ColumnSample.NO_WATER_Y && c.water >= c.height) return false;
            if (c.stampMat != 0 || c.stamp3D || c.carvesTop || c.lipLo != 0
                || c.open1Hi > c.open1Lo || c.open2Hi > c.open2Lo || c.open3Hi > c.open3Lo) return false;
            byte biome = c.surfBiome;
            var rng = new Rng { seed = seed, cx = cx, cz = cz, k = 16 };
            int log16 = biome < LOG16.Length ? LOG16[biome] : 0;
            byte kind = (int)(rng.Next() * 16f) < log16 ? KIND_LOG : KIND_BOULDER;
            int start = n;
            int3 root;
            if (kind == KIND_BOULDER)
            {
                float rx = rng.Range(6f, 13f), rz = rx * rng.Range(0.75f, 1.25f), ry = rx * rng.Range(0.55f, 0.8f);
                int d = (int)math.ceil(math.max(rx, rz)) + 1;
                int hE = HeightAt(in spec, in map, in o, ax + d, az), hW = HeightAt(in spec, in map, in o, ax - d, az);
                int hN = HeightAt(in spec, in map, in o, ax, az + d), hS = HeightAt(in spec, in map, in o, ax, az - d);
                int dmax = math.max(math.max(math.abs(hE - c.height), math.abs(hW - c.height)),
                                    math.max(math.abs(hN - c.height), math.abs(hS - c.height)));
                if (dmax > d) return false;
                int minH = math.min(math.min(math.min(hE, hW), math.min(hN, hS)), c.height);
                root = new int3(ax, minH, az);   // the lowest ground round it: the boulder sinks into the uphill side
                byte m = Rock(biome);
                Blob(prims, ref n, root, new float3(0f, ry * 0.45f, 0f), new float3(rx, ry, rz), 0.18f, m, ref rng);
                if (rng.Next() < 0.5f)
                {   // a second, smaller lump leaning on the first
                    float a = rng.Angle(), s = rng.Range(0.5f, 0.7f);
                    float3 off = new float3(math.cos(a) * rx * 0.7f, ry * 0.25f, math.sin(a) * rz * 0.7f);
                    Blob(prims, ref n, root, off, new float3(rx, ry, rz) * s, 0.18f, m, ref rng);
                }
            }
            else
            {
                byte m = Trees.Wood(biome);
                float len = rng.Range(20f, 48f), r = rng.Range(2.5f, 4.5f), a = rng.Angle();
                float2 dir = new float2(math.cos(a), math.sin(a));
                int2 A = new int2(ax, az) + (int2)math.round(-dir * (len * 0.5f));
                int2 B = new int2(ax, az) + (int2)math.round(dir * (len * 0.5f));
                int hA = HeightAt(in spec, in map, in o, A.x, A.y), hB = HeightAt(in spec, in map, in o, B.x, B.y);
                if (math.abs(hA - hB) > len * 0.4f) return false;   // too steep to lie on
                if (c.height < math.min(hA, hB) - r) return false;   // a dip: the log would bridge it in the air
                root = new int3(ax, c.height, az);
                float yA = hA + r - 1f - root.y, yB = hB + r - 1f - root.y;   // the log rests on the ground at both ends
                float3 pa = new float3(A.x - ax, yA, A.y - az), pb = new float3(B.x - ax, yB, B.y - az);
                Capsule(prims, ref n, root, pa, pb, r, r * 0.85f, m);
                if (rng.Next() < 0.4f)
                {   // a broken branch stub, up and out from the log's side
                    float tt = rng.Range(0.3f, 0.7f), sl = rng.Range(6f, 10f), side = rng.Next() < 0.5f ? -1f : 1f;
                    float3 p0 = math.lerp(pa, pb, tt);
                    float3 p1 = p0 + new float3(-dir.y * side * sl * 0.6f, sl * 0.8f, dir.x * side * sl * 0.6f);
                    Capsule(prims, ref n, root, p0, p1, math.max(1.5f, r * 0.45f), 1.2f, m);
                }
            }
            int3 lo = prims[start].lo, hi = prims[start].hi;
            for (int i = start + 1; i < n; i++) { lo = math.min(lo, prims[i].lo); hi = math.max(hi, prims[i].hi); }
            if (math.cmax(math.abs(new int4(lo.xz - root.xz, hi.xz - root.xz))) > REACH || hi.y - root.y > MAX_HEIGHT)
            { n = start; return false; }
            if (spec.Towns && map.town != null && Towns.TopOver(map.town, lo.x - 8, lo.z - 8, hi.x + 8, hi.z + 8) != int.MinValue)
            { n = start; return false; }   // none inside a town site
            t = new Tree { root = root, lo = lo, hi = hi, prim0 = start, primCount = n - start, cellX = cx, cellZ = cz,
                           biome = biome, shape = (byte)(SHAPE_PROP | kind) };
            return true;
        }

        private static int HeightAt(in TerrainSpec spec, in MapView map, in Offsets o, int x, int z)
            => ShapeField.Sample(in spec, in map, in o, x + 0.5f, z + 0.5f, 1, false).height;

        private static int Span(uint u16, int span) => (int)((u16 * (uint)span) >> 16);

        private static void Capsule(TreePrim* p, ref int n, int3 root, float3 a, float3 b, float r0, float r1, byte mat)
        {
            p[n] = new TreePrim { root = root, a = a, b = b, r0 = r0, r1 = r1, kind = Trees.CAPSULE, mat = mat, leaf = 1 };   // leaf = 1: the last pass
            Trees.Bounds(ref p[n]);
            n++;
        }

        private static void Blob(TreePrim* p, ref int n, int3 root, float3 c, float3 radii, float amp, byte mat, ref Rng r)
        {
            p[n] = new TreePrim { root = root, a = c, b = radii, r0 = amp, kind = Trees.BLOB, mat = mat, leaf = 1,
                                  noise = Ores.Hash(r.seed, r.cx, r.k++, r.cz) };
            Trees.Bounds(ref p[n]);
            n++;
        }

        /// A per-prop stream of uniform floats in [0, 1) from the cell's integer hash.
        private struct Rng
        {
            public uint seed; public int cx, cz, k;
            public float Next() => (Ores.Hash(seed, cx, k++, cz) & 0xFFFFFFu) / 16777216f;
            public float Range(float a, float b) => a + (b - a) * Next();
            public float Angle() => Next() * 6.2831853f;
        }
    }
}
