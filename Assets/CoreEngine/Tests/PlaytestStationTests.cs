// Assets/CoreEngine/Tests/PlaytestStationTests.cs
//
// Task 267: every Playtest station kind on seeds 42 and 7 either finds a real
// instance from the world's own data, or says why not, without throwing. A found
// station's stand is a dry land column, and the landing rule (TryLand, the game's
// own) lands on it in the GENERATED chunks there: solid non-fluid top, open air
// for the body above it. The ore seam's subject is checked against the generated
// voxels too (an ore voxel at the vein). Also: the test yard's site rule finds
// flat ground beside the play start on both seeds.

using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using VoxelEngine.Memory;
using VoxelEngine.WorldGen;

[Category("Slow")]
public class PlaytestStationTests
{
    private static readonly float2 Sun = math.normalize(new float2(0.6f, -0.8f));

    private static int2 Start(TerrainGenChunkSource src)
    {
        Assert.IsTrue(TerrainGen.PlayStart.Find(src.Map, out var p, true), "play start");
        return p.column;
    }

    /// The chunks of box [lo, hi] (voxels) generated into a fresh store.
    private sealed class Patch : System.IDisposable
    {
        public readonly ChunkStore Store;
        private readonly BrickDataPool _pool;
        public Patch(TerrainGenChunkSource src, int3 lo, int3 hi)
        {
            int3 c0 = CoordMath.VoxelToChunk(lo), c1 = CoordMath.VoxelToChunk(hi);
            int3 n = c1 - c0 + 1;
            _pool = new BrickDataPool(n.x * n.y * n.z * EngineConfig.BRICKS_PER_CHUNK + 64);
            var alloc = new ChunkHandleAllocator(n.x * n.y * n.z + 4);
            Store = new ChunkStore(_pool, alloc);
            for (int z = c0.z; z <= c1.z; z++) for (int y = c0.y; y <= c1.y; y++) for (int x = c0.x; x <= c1.x; x++)
            {
                var cc = new int3(x, y, z);
                var ch = new Chunk();
                src.Generate(cc, ch, alloc, _pool, null);
                ch.coord = cc;
                Store.InsertChunk(ch);
            }
        }
        public void Dispose() => _pool.Dispose();
    }

    private static void CheckSeed(uint seed)
    {
        using var src = new TerrainGenChunkSource(seed, 4);
        int2 from = Start(src);
        int found = 0;
        var lines = new List<string>();
        foreach (var kind in PlaytestStations.All)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var st = PlaytestStations.Find(kind, src, from, Sun);
            double ms = sw.Elapsed.TotalMilliseconds;
            Assert.IsFalse(string.IsNullOrEmpty(st.what), $"{kind}: says what it found or why not");
            if (!st.found) { lines.Add($"  {kind,-10} NONE ({st.what}) {ms:F0} ms"); continue; }
            found++;
            // the stand column, exactly as the map has it
            var c = TerrainGen.ShapeField.Sample(src.Spec, src.Map.View, src.O, st.stand.x + 0.5f, st.stand.z + 0.5f, 1);
            Assert.AreEqual(c.height, st.stand.y, $"{kind}: stand y is the column top");
            Assert.Greater(c.height, src.Spec.seaLevelY, $"{kind}: stand above the sea");
            Assert.IsTrue(c.water == TerrainGen.ColumnSample.NO_WATER_Y || c.water <= c.height, $"{kind}: no water over the stand");
            if (kind == PlaytestStations.Kind.Town || kind == PlaytestStations.Kind.Village)
            {
                // outside the site, looking in (a stand among the houses can face a wall at arm's length)
                foreach (var site in src.Map.Record.SiteList)
                    if (math.lengthsq((float2)(site.centre - st.stand.xz)) < (float)site.radius * site.radius)
                        Assert.Fail($"{kind}: stand {st.stand} is inside a site (centre {site.centre}, radius {site.radius}) -- {st.what}");
            }
            // the landing, on the generated voxels round the stand
            int3 lo = new int3(st.stand.x - 40, st.stand.y - 40, st.stand.z - 40), hi = new int3(st.stand.x + 40, st.stand.y + 70, st.stand.z + 40);
            using (var patch = new Patch(src, lo, hi))
            {
                var s = patch.Store;
                bool landed = PlaytestStations.TryLand(s, s.IsResident, st.stand, st.stand.y, 32, 20, out int3 col);
                Assert.IsTrue(landed, $"{kind}: lands within 3.2 m of the stand {st.stand} ({st.what})");
                byte top = s.GetVoxel(col);
                Assert.AreNotEqual(Materials.Air, top);
                Assert.IsFalse(MaterialRules.IsFluidMaterial(top), $"{kind}: lands on a solid, not {top}");
                for (int k = 1; k <= PlaytestStations.BODY_ROOM; k++)
                    Assert.AreEqual(Materials.Air, s.GetVoxel(col + new int3(0, k, 0)), $"{kind}: body room at {col} + {k}");
                lines.Add($"  {kind,-10} {st.distanceM,6:F0} m  stand {st.stand} -> land {col} (top {top})  look {st.subject}  {st.what}  {ms:F0} ms");
            }
            if (kind == PlaytestStations.Kind.OreSeam)
            {
                using var patch = new Patch(src, st.subject - 3, st.subject + 3);
                int ores = 0;
                for (int z = -2; z <= 2; z++) for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++)
                {
                    byte m = patch.Store.GetVoxel(st.subject + new int3(x, y, z));
                    if (m >= Materials.TG2_BASE && (TerrainGen.Ores.IsOre((byte)(m - Materials.TG2_BASE)))) ores++;
                }
                Assert.Greater(ores, 0, $"ore seam: generated ore at {st.subject}");
                lines[lines.Count - 1] += $"  ({ores} ore voxels within 0.2 m)";
            }
        }
        Assert.IsTrue(PlaytestYard.FindSite(src, from, out int3 yard, out int treeSum), "the yard finds flat ground near the start");
        Debug.Log($"[267] seed {seed}: start {from}, {found}/{PlaytestStations.All.Length} stations found, yard origin {yard} tree sum {treeSum} " +
                  $"({math.length((float2)(yard.xz + new int2(PlaytestYard.SIZE_X, PlaytestYard.SIZE_Z) / 2 - from)) * 0.1f:F0} m from the start)\n" + string.Join("\n", lines));
        Assert.GreaterOrEqual(found, PlaytestStations.All.Length / 2, "at least half the kinds exist on an island this size");
    }

    [Test, Timeout(1200000)] public void Seed42_EveryKindFoundOrReported() => CheckSeed(42u);
    [Test, Timeout(1200000)] public void Seed7_EveryKindFoundOrReported() => CheckSeed(7u);
}

/// Task 267's landing rule on a synthetic store (fast): under a crown it lands
/// on the ground, never the crown; no ground in reach, a pond or no head room
/// means no landing.
public class PlaytestLandingTests
{
    private BrickDataPool _pool;
    private ChunkStore _store;
    private EditService _edits;

    [SetUp]
    public void SetUp()
    {
        _pool = new BrickDataPool(8000, rangeAware: true);
        _store = new ChunkStore(_pool, new ChunkHandleAllocator(100), new int3(4, 4, 4));
        for (int z = 0; z < 4; z++) for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++)
            _store.InsertChunk(new Chunk { coord = new int3(x, y, z), isUniform = true, uniformMaterial = Materials.Air });
        _edits = new EditService();
        _edits.AttachWorld(_store, _store, _store, null);
        _edits.SetBox(new int3(48, 72, 48), new int3(207, 100, 207), Materials.Stone);   // ground top y 100
    }

    [TearDown] public void TearDown() => _pool?.Dispose();

    [Test]
    public void UnderACrown_LandsOnTheGround()
    {
        _edits.SetBox(new int3(80, 140, 80), new int3(176, 170, 176), Materials.FromTg2(TerrainGen.GenMat.Bark));   // a 10 m crown
        Assert.IsTrue(PlaytestStations.TryLand(_store, _store.IsResident, new int3(128, 100, 128), 100, 32, 20, out int3 col));
        Assert.AreEqual(new int3(128, 100, 128), col);
    }

    [Test]
    public void UnderARoof_PrefersOpenSkyNearby()
    {
        // a 4 m-high room (a house) over the stand, 1.6 m out to its wall: the street beside it wins
        _edits.SetBox(new int3(112, 140, 112), new int3(144, 143, 144), Materials.FromTg2(TerrainGen.GenMat.Bark));
        Assert.IsTrue(PlaytestStations.TryLand(_store, _store.IsResident, new int3(128, 100, 128), 100, 32, 20, out int3 col));
        Assert.AreEqual(100, col.y);
        Assert.IsTrue(col.x < 112 || col.x > 144 || col.z < 112 || col.z > 144, $"landed in the street, not under the roof: {col}");
        Assert.AreEqual(24, math.max(math.abs(col.x - 128), math.abs(col.z - 128)), "the nearest open ring (8-voxel grid)");
    }

    [Test]
    public void LowRoof_Pond_OrNoGroundInReach_NoLanding()
    {
        // a 1 m gap under a 3 m slab (its top is past the 2 m reach): no head room anywhere within 3.2 m
        _edits.SetBox(new int3(64, 111, 64), new int3(192, 140, 192), Materials.Stone);
        Assert.IsFalse(PlaytestStations.TryLand(_store, _store.IsResident, new int3(128, 100, 128), 100, 32, 20, out _), "no body room");
        // water over the ground
        _edits.SetBox(new int3(64, 101, 64), new int3(192, 140, 192), Materials.Water);
        Assert.IsFalse(PlaytestStations.TryLand(_store, _store.IsResident, new int3(128, 100, 128), 100, 32, 20, out _), "a pond is not ground");
        // the map says ground is 5 m higher than it is: out of reach
        _edits.SetBox(new int3(64, 101, 64), new int3(192, 140, 192), Materials.Air);
        Assert.IsFalse(PlaytestStations.TryLand(_store, _store.IsResident, new int3(128, 150, 128), 150, 32, 20, out _), "ground out of tol");
        Assert.IsTrue(PlaytestStations.TryLand(_store, _store.IsResident, new int3(128, 150, 128), 150, 32, 60, out int3 c));
        Assert.AreEqual(100, c.y);
    }
}
