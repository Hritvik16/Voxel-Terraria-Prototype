// Assets/CoreEngine/Tests/PlaytestYardTests.cs
//
// Task 267: the Playtest test yard is written through the edit path (EditService
// -> ChunkStore.SetVoxel), voxel for voxel as PlaytestYard.Plan says, and a
// rebuild is idempotent (nothing to write on an untouched yard; a damaged yard
// comes back exactly).

using NUnit.Framework;
using Unity.Mathematics;
using VoxelEngine.Memory;

public class PlaytestYardTests
{
    private BrickDataPool _pool;
    private ChunkStore _store;
    private EditService _edits;
    private static readonly int3 Origin = new int3(48, 70, 64);   // the slab's top voxel, min corner

    [SetUp]
    public void SetUp()
    {
        _pool = new BrickDataPool(8000, rangeAware: true);
        _store = new ChunkStore(_pool, new ChunkHandleAllocator(600), new int3(8, 8, 8));
        for (int z = 0; z < 8; z++) for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
            _store.InsertChunk(new Chunk { coord = new int3(x, y, z), isUniform = true, uniformMaterial = Materials.Air });
        // some ground with a hollow, and a "tree" in the footprint, so the build has real work
        _edits = new EditService();
        _edits.AttachWorld(_store, _store, _store, null);
        _edits.SetBox(new int3(40, 24, 56), new int3(215, 66, 191), Materials.FromTg2(TerrainGen.GenMat.Loam));
        _edits.SetBox(new int3(90, 50, 90), new int3(120, 66, 120), Materials.Air);
        _edits.SetBox(new int3(150, 67, 150), new int3(153, 140, 153), Materials.FromTg2(TerrainGen.GenMat.Bark));
    }

    [TearDown]
    public void TearDown() => _pool?.Dispose();

    private int Mismatches(out string first)
    {
        var plan = PlaytestYard.Plan(Origin);
        PlaytestYard.Bounds(Origin, out int3 lo, out int3 hi);
        int bad = 0; first = "";
        for (int z = lo.z; z <= hi.z; z++)
        for (int y = lo.y; y <= hi.y; y++)
        for (int x = lo.x; x <= hi.x; x++)
        {
            var v = new int3(x, y, z);
            int e = PlaytestYard.Expected(plan, v, out bool fillOnly);
            if (e < 0) continue;
            byte m = _store.GetVoxel(v);
            // a fill-only box (the slab under the floor): its material, or the solid ground that was there
            bool ok = fillOnly ? (m == e || !PlaytestYard.Fillable(m)) : m == e;
            if (!ok) { if (bad++ == 0) first = $"{v}: {m} expected {e}{(fillOnly ? " (or solid ground)" : "")}"; }
        }
        return bad;
    }

    [Test]
    public void Build_WritesExactlyThePlan_ThroughTheEditPath()
    {
        long w0 = _edits.VoxelsWritten;
        int changed = PlaytestYard.Build(_edits, _store, Origin);
        Assert.Greater(changed, 0);
        Assert.AreEqual(changed, _edits.VoxelsWritten - w0, "every voxel went through EditService");
        Assert.AreEqual(0, Mismatches(out string first), "first: " + first);
        // the pieces are there
        int g = Origin.y + 1;
        Assert.AreEqual(Materials.Water, _store.GetVoxel(Origin + new int3(20, 1, 20)), "pool water");
        Assert.AreEqual(Materials.Lava, _store.GetVoxel(Origin + new int3(65, 1, 30)), "tray lava");
        Assert.AreEqual(Materials.Torch, _store.GetVoxel(new int3(Origin.x + 108, g + 22, Origin.z + 18)), "torch on the wall");
        Assert.AreEqual(PlaytestYard.Wall, _store.GetVoxel(new int3(Origin.x + 150, g + 119, Origin.z + 12)), "pillar top");
        Assert.AreEqual(Materials.Air, _store.GetVoxel(new int3(151, 100, 151)), "the tree in the footprint is cleared");
        // under the floor: the hollow is filled with the slab, the solid ground is left as it was (fill-only)
        Assert.AreEqual(PlaytestYard.Slab, _store.GetVoxel(new int3(100, 55, 100)), "the hollow under the pad is filled");
        Assert.AreEqual(Materials.FromTg2(TerrainGen.GenMat.Loam), _store.GetVoxel(new int3(Origin.x + 2, Origin.y - 5, Origin.z + 2)), "solid ground under the floor is not rewritten");
        for (int t = 0; t < PlaytestYard.DigTiers.Length; t++)
            Assert.AreEqual(Materials.FromTg2(PlaytestYard.DigTiers[t].genMat), _store.GetVoxel(new int3(Origin.x + 63 + 12 * t, g + 4, Origin.z + 73)), PlaytestYard.DigTiers[t].name);
    }

    [Test]
    public void Rebuild_IsIdempotent_AndRestoresADamagedYard()
    {
        PlaytestYard.Build(_edits, _store, Origin);
        Assert.AreEqual(0, PlaytestYard.Build(_edits, _store, Origin), "an untouched yard: a rebuild writes nothing");
        // damage it: dig the wall, drain the pool, drop stone in the tray, add a block on the pad
        _edits.SetBox(Origin + new int3(110, 1, 10), Origin + new int3(120, 30, 17), Materials.Air);
        _edits.SetBox(Origin + new int3(10, 1, 10), Origin + new int3(45, 10, 45), Materials.Air);
        _edits.SetBox(Origin + new int3(60, 1, 20), Origin + new int3(62, 4, 22), Materials.Stone);
        _edits.SetBox(Origin + new int3(5, 1, 110), Origin + new int3(9, 5, 115), Materials.Stone);
        // and a hole dug through the floor into the slab under it
        _edits.SetBox(Origin + new int3(130, -10, 100), Origin + new int3(135, 0, 105), Materials.Air);
        Assert.Greater(Mismatches(out _), 0);
        Assert.Greater(PlaytestYard.Build(_edits, _store, Origin), 0);
        Assert.AreEqual(0, Mismatches(out string first), "first: " + first);
        Assert.AreEqual(0, PlaytestYard.Build(_edits, _store, Origin));
    }

    [Test]
    public void DigCubes_RunSoftestToHardest_OnePerPickTier()
    {
        int prev = -1;
        for (int t = 0; t < PlaytestYard.DigTiers.Length; t++)
        {
            int req = Tools.RequiredTier(Materials.FromTg2(PlaytestYard.DigTiers[t].genMat));
            Assert.GreaterOrEqual(req, prev, PlaytestYard.DigTiers[t].name);
            prev = req;
        }
        Assert.AreEqual(Tools.Never, Tools.RequiredTier(Materials.FromTg2(TerrainGen.GenMat.Bedrock)), "the last cube no pick digs");
    }
}
