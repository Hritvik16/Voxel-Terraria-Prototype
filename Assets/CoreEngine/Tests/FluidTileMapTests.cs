// Assets/CoreEngine/Tests/FluidTileMapTests.cs
//
// §7.2's sparse active set, proven without a GPU.
//
// These pin the four properties the design rests on, and each one exists
// because getting it wrong fails SILENTLY rather than loudly:
//
//   ALIASING     two tiles a ring apart must not share cells (§6.2's bug class)
//   ALIGNMENT    a tile must never straddle a chunk boundary (Phase 5d's bug)
//   LIFETIME     empty tiles free IMMEDIATELY (§3.10's eviction spiral)
//   BOUNDEDNESS  memory is capped and independent of the radius (the point)

using NUnit.Framework;
using System;
using Unity.Mathematics;
using VoxelEngine.Simulation;

public class FluidTileMapTests
{
    private static FluidTileMap Map(int tileEdge = 32, int ring = 128, int cap = 512)
        => new FluidTileMap(tileEdge, new int3(ring, ring, ring), cap);

    // =====================================================================
    // Aliasing -- §6.2's bug class, in a different buffer
    // =====================================================================

    [Test]
    public void TwoTilesARingApart_DoNotShareCells()
    {
        // THE §6.2 BUG, as an assertion. Tile coords 128 apart land on the same
        // ring entry. Without the identity check the second silently reads the
        // first's cells, which is "phantom terrain" again with water in it.
        var m = Map(ring: 128);
        int3 a = new int3(5, 3, 7);
        int3 b = a + new int3(128, 0, 0);

        Assert.AreEqual(m.RingIndex(a), m.RingIndex(b),
            "the test is only meaningful if these really do collide on one entry");

        int slotA = m.Acquire(a);
        Assert.AreNotEqual(FluidTileMap.NO_TILE, slotA);

        Assert.AreEqual(FluidTileMap.NO_TILE, m.TryGetSlot(b),
            "a DIFFERENT tile on the same ring entry must not resolve to A's slot");
        Assert.AreEqual(slotA, m.TryGetSlot(a), "and A must still resolve to itself");
    }

    [Test]
    public void AReleasedEntryIsReusableByTheTileThatCollidedWithIt()
    {
        // The other half: once A is gone the entry is genuinely free, otherwise
        // the ring leaks entries and the pool slowly stops working.
        var m = Map(ring: 128);
        int3 a = new int3(5, 3, 7), b = a + new int3(128, 0, 0);

        m.Acquire(a);
        Assert.IsTrue(m.Release(a));

        int slotB = m.Acquire(b);
        Assert.AreNotEqual(FluidTileMap.NO_TILE, slotB, "B must be able to take the entry now");
        Assert.AreEqual(slotB, m.TryGetSlot(b));
        Assert.AreEqual(FluidTileMap.NO_TILE, m.TryGetSlot(a), "and A is gone, not still mapped");
    }

    [Test]
    public void TheRadiusIsCheckedAgainstTheRing_NotAssumedToFit()
    {
        // The invariant that makes aliasing impossible in practice: the resident
        // set must span fewer tiles than the ring. Assumed and untestable is how
        // §6.2 happened; this makes it a question with an answer.
        var m = Map(tileEdge: 32, ring: 128);
        Assert.IsTrue(m.RadiusFitsRing(EngineConfig.FLUID_ACTIVE_RADIUS_VOXELS),
            "the SHIPPED 1280-voxel radius must fit a 128-tile ring of 32-voxel tiles " +
            "(2*1280/32 = 80 tiles, +2 margin, against 128)");
        Assert.IsFalse(m.RadiusFitsRing(4096),
            "and a radius too large for the ring must be reported, not silently aliased");
    }

    // =====================================================================
    // Alignment -- Phase 5d's bug class, removed by construction
    // =====================================================================

    [Test]
    public void ATileNeverStraddlesAChunkBoundary()
    {
        // Phase 5d destroyed 7 water voxels of 52 because the region straddled a
        // chunk edge with one side evicted. With T dividing 128 that cannot be
        // expressed: every voxel of a tile is in one chunk.
        foreach (int T in new[] { 8, 16, 32, 64, 128 })
        {
            var m = new FluidTileMap(T, new int3(64, 64, 64), 64);
            for (int i = 0; i < 400; i++)
            {
                int3 v = new int3(i * 37 - 5000, (i * 13) & 127, i * 91 - 3000);
                int3 tile = m.TileOf(v);
                int3 lo = tile << m.TileShift;
                int3 hi = lo + new int3(T - 1, T - 1, T - 1);
                Assert.AreEqual(CoordMath.VoxelToChunk(lo), CoordMath.VoxelToChunk(hi),
                    $"T={T}: tile {tile} spans voxels {lo}..{hi}, which must be one chunk");
            }
        }
    }

    [Test]
    public void ATileEdgeThatDoesNotDivideAChunk_IsRefused()
    {
        // The control for the test above. If a bad edge were accepted, the
        // straddle guarantee would be a comment rather than a property.
        Assert.Throws<ArgumentException>(() => new FluidTileMap(96, new int3(64, 64, 64), 16),
            "96 does not divide 128 and must be refused at construction");
    }

    [Test]
    public void NonPowerOfTwoDimensionsAreRefused()
    {
        Assert.Throws<ArgumentException>(() => new FluidTileMap(24, new int3(64, 64, 64), 16));
        Assert.Throws<ArgumentException>(() => new FluidTileMap(32, new int3(48, 64, 64), 16));
    }

    // =====================================================================
    // Addressing round-trip
    // =====================================================================

    [Test]
    public void EveryVoxelInATileMapsToADistinctCell_AndBackToItsTile()
    {
        var m = Map(tileEdge: 8, ring: 16, cap: 4);
        int3 tile = new int3(3, 1, 2);
        int slot = m.Acquire(tile);
        Assert.AreNotEqual(FluidTileMap.NO_TILE, slot);

        var seen = new System.Collections.Generic.HashSet<int>();
        int3 basis = tile << m.TileShift;
        for (int z = 0; z < 8; z++)
        for (int y = 0; y < 8; y++)
        for (int x = 0; x < 8; x++)
        {
            int idx = m.CellIndex(basis + new int3(x, y, z));
            Assert.AreNotEqual(-1, idx, "every voxel of a resident tile has a cell");
            Assert.IsTrue(seen.Add(idx), $"cell {idx} was handed out twice -- cells must be 1:1");
            Assert.IsTrue(idx >= slot * m.TileCells && idx < (slot + 1) * m.TileCells,
                "and must lie inside its own tile's block, never in a neighbour's");
        }
        Assert.AreEqual(512, seen.Count);
    }

    [Test]
    public void AVoxelWhoseTileIsAbsent_HasNoCell()
    {
        // The sparse half: absence must be reported, not silently answered with
        // some other tile's cell.
        var m = Map();
        Assert.AreEqual(-1, m.CellIndex(new int3(9999, 40, 9999)));
    }

    // =====================================================================
    // Lifetime -- §3.10's Volatile rule
    // =====================================================================

    [Test]
    public void EmptyTilesAreFreedImmediately_NotLazily()
    {
        // §3.10: a waterfall through open air allocates constantly. If empty
        // tiles only freed lazily, the pool would fill with tiles holding air
        // the water already left and evict real fluid to house it.
        var m = Map(tileEdge: 8, ring: 16, cap: 8);
        for (int i = 0; i < 6; i++) m.Acquire(new int3(i, 0, 0));
        Assert.AreEqual(6, m.ResidentTiles);

        m.SetLiveCells(m.TryGetSlot(new int3(2, 0, 0)), 5);   // one tile still has fluid

        int freed = m.ReleaseEmptyTiles();
        Assert.AreEqual(5, freed, "every tile with no live fluid goes back at once");
        Assert.AreEqual(1, m.ResidentTiles, "and only the occupied one survives");
        Assert.AreNotEqual(FluidTileMap.NO_TILE, m.TryGetSlot(new int3(2, 0, 0)));
    }

    [Test]
    public void FreedSlotsAreReused_SoAWaterfallDoesNotExhaustThePool()
    {
        // The behaviour that makes the pool a pool. 200 cycles through an
        // 8-tile pool is a waterfall's worth of churn.
        var m = Map(tileEdge: 8, ring: 16, cap: 8);
        for (int cycle = 0; cycle < 200; cycle++)
        {
            for (int i = 0; i < 8; i++)
                Assert.AreNotEqual(FluidTileMap.NO_TILE, m.Acquire(new int3(i, cycle & 3, 0)),
                    $"cycle {cycle}: acquire must succeed after the previous cycle freed");
            Assert.AreEqual(8, m.ReleaseEmptyTiles());
        }
        Assert.AreEqual(0, m.PoolExhaustionsTotal, "reuse must mean the pool never runs dry");
        Assert.AreEqual(0, m.ResidentTiles);
    }

    [Test]
    public void FarthestResident_IgnoresFreedSlots_AndUsesTheNearestPointOfEachTile()
    {
        // Task 39: a wake into a full pool displaces this tile, so a freed slot
        // (which keeps its old coord) must never be reported as resident.
        var m = Map(tileEdge: 8, ring: 16, cap: 4);
        int3 centre = new int3(4, 4, 4);                      // inside tile (0,0,0)
        Assert.IsFalse(m.TryFarthestResident(centre, out _, out _), "empty pool");
        m.Acquire(new int3(0, 0, 0));
        m.Acquire(new int3(1, 0, 0));
        m.Acquire(new int3(5, 0, 0));
        m.Acquire(new int3(0, 2, 0));
        Assert.AreEqual(0, m.TileDistSq(new int3(0, 0, 0), centre), "the tile you are in is at distance 0");
        Assert.AreEqual(16L, m.TileDistSq(new int3(1, 0, 0), centre), "nearest face at x=8: 4 voxels");

        Assert.IsTrue(m.TryFarthestResident(centre, out int3 far, out long d2));
        Assert.AreEqual(new int3(5, 0, 0), far);
        Assert.AreEqual(36L * 36L, d2);

        m.Release(new int3(5, 0, 0));
        Assert.IsTrue(m.TryFarthestResident(centre, out far, out _));
        Assert.AreEqual(new int3(0, 2, 0), far, "the freed slot's stale coord is not resident");
    }

    [Test]
    public void PoolExhaustionIsAGuardedNoOp_AndIsCounted()
    {
        // §7.7: "Underflow on promotion is a guarded no-op -- retry next tick.
        // No invalid write, ever." Counted, because a silent one is how the
        // scratch-pool leak hid for eight days.
        var m = Map(tileEdge: 8, ring: 16, cap: 3);
        for (int i = 0; i < 3; i++) m.Acquire(new int3(i, 0, 0));

        Assert.AreEqual(FluidTileMap.NO_TILE, m.Acquire(new int3(9, 0, 0)),
            "a full pool refuses rather than overwriting someone");
        Assert.AreEqual(1, m.PoolExhaustionsTotal);
        Assert.AreEqual(3, m.ResidentTiles, "and the refusal changes nothing else");
    }

    [Test]
    public void TilesBeyondTheSleepRadiusAreReleased_AndOnesInsideAreNot()
    {
        var m = Map(tileEdge: 32, ring: 128, cap: 64);
        int3 centre = new int3(4096, 64, 4096);
        int3 near = m.TileOf(centre);
        int3 far = near + new int3(30, 0, 0);            // 960 voxels away
        m.Acquire(near);
        m.Acquire(far);

        int freed = m.ReleaseBeyond(centre, 320);
        Assert.AreEqual(1, freed);
        Assert.AreNotEqual(FluidTileMap.NO_TILE, m.TryGetSlot(near), "the near tile stays");
        Assert.AreEqual(FluidTileMap.NO_TILE, m.TryGetSlot(far), "the far one goes");
    }

    // =====================================================================
    // Boundedness -- the whole point of the design
    // =====================================================================

    [Test]
    public void MemoryIsBounded_AndIndependentOfTheRadius()
    {
        // THE ACCEPTANCE PROPERTY, as arithmetic over the real configuration.
        // The dense region needed 137 GB to reach a 1280-voxel radius; this
        // configuration reaches it for a fixed, capped cost that does not move
        // when the radius does.
        var m = Map(tileEdge: 32, ring: 128, cap: 512);
        long bytes = m.GpuBytes();

        Assert.Less(bytes, 512L * 1024 * 1024,
            $"the whole active set must fit well under half a gigabyte (got {bytes / (1024 * 1024)} MB)");
        Assert.IsTrue(m.RadiusFitsRing(1280), "at the SHIPPED radius, not a demo one");

        // Independence: the cost is a function of ring and cap, and the radius
        // appears nowhere in it.
        foreach (int r in new[] { 128, 640, 1280 })
            if (m.RadiusFitsRing(r))
                Assert.AreEqual(bytes, m.GpuBytes(),
                    $"footprint must not change with radius {r}");
    }

    [Test]
    public void TheDenseEquivalentWouldBeAstronomical_WhichIsWhyThisExists()
    {
        // The control that gives the number above meaning. A dense region whose
        // half-diagonal reaches 1280 voxels is 2048^3 cells at 16 B.
        const long denseCells = 2048L * 2048L * 2048L;
        long denseBytes = denseCells * 16;
        var m = Map(tileEdge: 32, ring: 128, cap: 512);

        Assert.Greater(denseBytes / m.GpuBytes(), 400L,
            "the tiled active set must be orders of magnitude smaller than the dense one; " +
            "if this ratio is small the design is not buying anything");
    }

    [Test]
    public void CellIndexAndVoxelOfCell_AreExactInverses()
    {
        // THE CPU MIRROR OF THE SHADER'S RegionIndex/RegionVoxel PAIR. A wake
        // request is produced on the CPU and consumed on the GPU; if the two
        // directions disagree by one axis the request names a different cell
        // than the one that asked for it, and both indices are valid so nothing
        // complains. This is the same class as the TileInChunkOf bug that used
        // the brick-local helper instead of the chunk-local one.
        var m = Map(tileEdge: 32, ring: 128, cap: 8);
        foreach (int3 tile in new[] { new int3(0, 0, 0), new int3(5, 2, 9), new int3(-3, 1, -7) })
        {
            Assert.AreNotEqual(FluidTileMap.NO_TILE, m.Acquire(tile));
            int3 basis = tile << m.TileShift;
            foreach (int3 off in new[]
            {
                new int3(0, 0, 0), new int3(31, 31, 31), new int3(1, 0, 0),
                new int3(0, 1, 0), new int3(0, 0, 1), new int3(17, 5, 29),
            })
            {
                int3 v = basis + off;
                int cell = m.CellIndex(v);
                Assert.AreNotEqual(-1, cell, $"{v} should have a cell");
                Assert.AreEqual(v, m.VoxelOfCell(cell),
                    $"round trip must be exact for {v} (cell {cell})");
            }
        }
    }

    [Test]
    public void TheInverseDistinguishesAxes_NotJustMagnitude()
    {
        // A mapping that swapped Y and Z would round-trip a symmetric probe
        // perfectly and be wrong everywhere else, so the probe is deliberately
        // asymmetric on all three axes.
        var m = Map(tileEdge: 32, ring: 128, cap: 4);
        int3 tile = new int3(2, 6, 11);
        m.Acquire(tile);
        int3 v = (tile << m.TileShift) + new int3(3, 17, 28);

        int3 back = m.VoxelOfCell(m.CellIndex(v));
        Assert.AreEqual(v.x, back.x, "x");
        Assert.AreEqual(v.y, back.y, "y");
        Assert.AreEqual(v.z, back.z, "z");
    }

    // =====================================================================
    // Spatial hash directory: negative coords, collision chains, versioning
    // =====================================================================

    [Test]
    public void SpatialHash_NegativeCoordsLookupEvictionAndCollisionChain()
    {
        var m = Map(tileEdge: 32, ring: 128, cap: 512);
        Assert.AreEqual(4096, m.HashSize, "480..1024 tiles use a 4096-entry (64 KiB) table");

        // Find three distinct negative-coordinate tiles that hash to the SAME bucket
        // so linear probing and backward-shift deletion are directly exercised.
        int3 first = new int3(-1, -1, -1);
        int targetBucket = (int)(FluidTileMap.HashTileCoord(first) & (uint)m.HashMask);
        var colliding = new System.Collections.Generic.List<int3> { first };
        for (int x = -2; colliding.Count < 3 && x > -500000; x--)
        {
            int3 cand = new int3(x, -17, -4096);
            if ((int)(FluidTileMap.HashTileCoord(cand) & (uint)m.HashMask) == targetBucket)
                colliding.Add(cand);
        }
        Assert.AreEqual(3, colliding.Count, "must find 3 keys sharing a hash bucket");

        int s0 = m.Acquire(colliding[0]);
        int s1 = m.Acquire(colliding[1]);
        int s2 = m.Acquire(colliding[2]);
        Assert.AreNotEqual(FluidTileMap.NO_TILE, s0);
        Assert.AreNotEqual(FluidTileMap.NO_TILE, s1);
        Assert.AreNotEqual(FluidTileMap.NO_TILE, s2);

        // Delete the HEAD of the collision chain; backward-shift must keep the tail reachable.
        Assert.IsTrue(m.Release(colliding[0]));
        Assert.AreEqual(FluidTileMap.NO_TILE, m.TryGetSlot(colliding[0]), "released head is gone");
        Assert.AreEqual(s1, m.TryGetSlot(colliding[1]), "second key in probe chain must survive head deletion");
        Assert.AreEqual(s2, m.TryGetSlot(colliding[2]), "third key in probe chain must survive head deletion");

        // Delete the MIDDLE key and verify tail still resolves and round-trips voxels.
        Assert.IsTrue(m.Release(colliding[1]));
        Assert.AreEqual(FluidTileMap.NO_TILE, m.TryGetSlot(colliding[1]));
        Assert.AreEqual(s2, m.TryGetSlot(colliding[2]));

        int3 negVoxel = (colliding[2] << m.TileShift) + new int3(19, 31, 0);
        int cell = m.CellIndex(negVoxel);
        Assert.AreNotEqual(-1, cell);
        Assert.AreEqual(negVoxel, m.VoxelOfCell(cell));

        // Zero-alloc FillResidentTileCoords matches ResidentTileCoords.
        var dst = new System.Collections.Generic.List<int3>();
        m.FillResidentTileCoords(dst);
        Assert.AreEqual(1, dst.Count);
        Assert.AreEqual(colliding[2], dst[0]);
        CollectionAssert.AreEquivalent(m.ResidentTileCoords(), dst);
    }

    [Test]
    public void SpatialHash_DirectoryVersionTracksAcquireAndRelease()
    {
        var m = Map(tileEdge: 32, ring: 128, cap: 64);
        Assert.AreEqual(0L, m.TileDirectoryVersion);

        int3 a = new int3(-40, 2, -99);
        int3 b = new int3(1024, -5, 2048);

        Assert.AreNotEqual(FluidTileMap.NO_TILE, m.Acquire(a));
        long v1 = m.TileDirectoryVersion;
        Assert.AreEqual(1L, v1, "Acquire increments version");

        // Idempotent re-acquire does not dirty the directory.
        m.Acquire(a);
        Assert.AreEqual(v1, m.TileDirectoryVersion, "idempotent Acquire must not bump version");

        // Releasing a non-resident tile does not dirty the directory.
        Assert.IsFalse(m.Release(b));
        Assert.AreEqual(v1, m.TileDirectoryVersion, "no-op Release must not bump version");

        m.Acquire(b);
        Assert.AreEqual(2L, m.TileDirectoryVersion);

        Assert.IsTrue(m.Release(a));
        Assert.AreEqual(3L, m.TileDirectoryVersion, "Release increments version");
    }

    [Test]
    public void SpatialHash_IsAtMostAQuarterFull()
    {
        foreach (int cap in new[] { 1, 480, 1024, 1025, 2048, 5000 })
        {
            var m = Map(cap: cap);
            Assert.GreaterOrEqual(m.HashSize, 4 * cap, "a chain must always meet an empty bucket");
            Assert.AreEqual(0, m.HashSize & (m.HashSize - 1), "a mask needs a power of two (§0)");
        }
        Assert.AreEqual(4096, Map(cap: 1024).HashSize);
        Assert.AreEqual(8192, Map(cap: 1025).HashSize);
    }

    [Test]
    public void SpatialHash_ChurnMatchesADictionary_OnKeysThatShareBuckets()
    {
        // The probe-chain adversary (task 270b3): keys chosen to hash into 12 neighbouring buckets that WRAP past the
        // end of the table, acquired and released at random for 20,000 steps. Every step every key must answer as a
        // Dictionary does, slots must stay unique, and no chain may lose a later key when an earlier one leaves.
        var m = Map(cap: 64);
        var keys = new System.Collections.Generic.List<int3>();
        for (int x = -400000; keys.Count < 96 && x < 400000; x++)
        {
            var k = new int3(x, (x & 7) - 4, -x >> 3);
            int b = (int)(FluidTileMap.HashTileCoord(k) & (uint)m.HashMask);
            if (b >= m.HashSize - 6 || b < 6) keys.Add(k);
        }
        Assert.AreEqual(96, keys.Count);
        var want = new System.Collections.Generic.Dictionary<int3, int>();
        var rng = new Unity.Mathematics.Random(270);
        int refused = 0, longest = 0;
        for (int step = 0; step < 20000; step++)
        {
            int3 k = keys[rng.NextInt(keys.Count)];
            if (rng.NextInt(100) < 70)
            {
                int s = m.Acquire(k);
                if (want.TryGetValue(k, out int had)) Assert.AreEqual(had, s);
                else if (want.Count == 64) { Assert.AreEqual(FluidTileMap.NO_TILE, s); refused++; }
                else { Assert.IsFalse(want.ContainsValue(s), "a slot handed out twice"); want[k] = s; }
            }
            else Assert.AreEqual(want.Remove(k), m.Release(k));
            Assert.AreEqual(want.Count, m.ResidentTiles);
            longest = math.max(longest, want.Count);
            for (int i = 0; i < keys.Count; i++)
            {
                int slot = m.TryGetSlot(keys[i]);
                if (want.TryGetValue(keys[i], out int w) ? slot != w : slot != FluidTileMap.NO_TILE)
                    Assert.Fail($"step {step}: key {keys[i]} answers {slot}");
            }
        }
        Assert.Greater(refused, 100, "the pool must have been full for the test to mean anything");
        Assert.AreEqual(64, longest);
    }

    [Test]
    public void SpatialHash_TheShaderHashesTheSameWay()
    {
        // -nographics cannot run the kernel, so this pins the text: FluidReplay.cs runs it.
        string hlsl = System.IO.File.ReadAllText("Assets/CoreEngine/Simulation/FluidCA.compute");
        foreach (string s in new[]
        {
            "((uint)c.x * 73856093u)", "^ ((uint)c.y * 19349663u)", "^ ((uint)c.z * 83492791u)",
            "h ^= h >> 16;", "h *= 0x7FEB352Du;", "h ^= h >> 15;",
        })
            StringAssert.Contains(s, hlsl);
        uint x = unchecked((uint)-5 * 73856093u) ^ unchecked((uint)7 * 19349663u) ^ unchecked((uint)-11 * 83492791u);
        x ^= x >> 16; x *= 0x7FEB352Du; x ^= x >> 15;
        Assert.AreEqual(x, FluidTileMap.HashTileCoord(new int3(-5, 7, -11)));
    }

    [Test]
    public void CellBytes_IsEightAndThreeEighths()
    {
        Assert.AreEqual(32768L * 8 + 32768 / 8 + 32768 / 4, FluidTileMap.CellBytes(32768));
        Assert.AreEqual(8 + 4 + 4, FluidTileMap.CellBytes(1), "packed words are whole");
        Assert.AreEqual(33 * 8 + 8 + 12, FluidTileMap.CellBytes(33));
        var m = Map(cap: 480);
        Assert.AreEqual(4096L * 16 + FluidTileMap.CellBytes(480L * 32768), m.GpuBytes());
    }
}
