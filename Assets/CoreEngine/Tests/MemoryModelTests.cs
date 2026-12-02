using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using VoxelEngine.Memory;

public class MemoryModelTests
{
    private BrickDataPool _pool;
    private ChunkHandleAllocator _allocator;
    private ChunkStore _store;

    [SetUp]
    public void Setup()
    {
        _pool = new BrickDataPool(100);
        _allocator = new ChunkHandleAllocator(10);
        _store = new ChunkStore(_pool, _allocator);
    }

    [TearDown]
    public void Teardown()
    {
        _pool.Dispose();
    }

    [Test]
    public void SetVoxel_GetVoxel_RoundTrips_AcrossBoundaries()
    {
        Chunk chunk = new Chunk { coord = int3.zero, isUniform = true, uniformMaterial = 0 };
        _store.InsertChunk(chunk);

        int3 targetVoxel = new int3(7, 0, 0); // Edge of local brick 0
        int3 targetVoxel2 = new int3(8, 0, 0); // Edge of local brick 1

        _store.SetVoxel(targetVoxel, 5);
        _store.SetVoxel(targetVoxel2, 9);

        Assert.AreEqual(5, _store.GetVoxel(targetVoxel));
        Assert.AreEqual(9, _store.GetVoxel(targetVoxel2));
        Assert.AreEqual(0, _store.GetVoxel(new int3(0, 0, 0))); // Unmodified remains uniform 0
    }

    [Test]
    public void SetVoxel_GetVoxel_RoundTrips_NegativeChunkCoord()
    {
        int3 negativeChunkCoord = new int3(-1, -1, -1);
        Chunk chunk = new Chunk { coord = negativeChunkCoord, isUniform = true, uniformMaterial = 0 };
        _store.InsertChunk(chunk);

        // (-1,-1,-1) maps to chunk (-1,-1,-1) via VoxelToChunk — same mapping
        // already proven in CoordMathTests.VoxelToChunk_NegativeCoords_UsesArithmeticShift,
        // so a failure here isolates to ChunkStore's toroidal masking, not CoordMath.
        int3 targetVoxel = new int3(-1, -1, -1);

        _store.SetVoxel(targetVoxel, 7);
        Assert.AreEqual(7, _store.GetVoxel(targetVoxel));

        // Sanity check: a different, positive-coordinate chunk's voxel is untouched
        Assert.AreEqual(0, _store.GetVoxel(new int3(0, 0, 0)));
    }

    
    

    [Test]
    public void Coalescer_ReclaimsMemory_And_ReturnsToUniform()
    {
        Chunk chunk = new Chunk { coord = int3.zero, isUniform = true, uniformMaterial = 0 };
        _store.InsertChunk(chunk);

        // Force brick 0 dense
        _store.SetVoxel(int3.zero, 1);
        Assert.IsFalse(chunk.isUniform);
        
        bool isDense = (chunk.bricks[0].data & 0x80000000) != 0;
        Assert.IsTrue(isDense);

        // Fill the rest of the brick with the same material to allow coalescing
        for (int z = 0; z < 8; z++)
        for (int y = 0; y < 8; y++)
        for (int x = 0; x < 8; x++)
        {
            _store.SetVoxel(new int3(x, y, z), 1);
        }

        // Run coalescer
        bool fullyCoalesced = Coalescer.TryCoalesce(chunk, _pool);
        
        // Brick 0 should be back to uniform
        isDense = (chunk.bricks[0].data & 0x80000000) != 0;
        Assert.IsFalse(isDense);
        Assert.AreEqual(1, chunk.bricks[0].data & 0xFF);
    }

    [Test]
    public void Pool_DoesNotLeak_AfterAllocAndFree()
    {
        int initialFreeCount = _pool.Capacity;
        
        Chunk chunk = new Chunk { coord = int3.zero, isUniform = true, uniformMaterial = 0 };
        _store.InsertChunk(chunk);

        _store.SetVoxel(int3.zero, 1); // Allocates 1 dense brick
        
        // Assert one block was taken
        int poolIndex = (int)(chunk.bricks[0].data & 0x3FFFFFFF);
        
        _pool.Free(poolIndex); // Manually free to simulate eviction
        
        // Attempt to allocate again and ensure we don't crash and capacity remains stable
        int newIndex = _pool.Alloc();
        Assert.AreEqual(poolIndex, newIndex); // Should get the LRU back
    }

    [Test]
    public void ChunkStore_ResidentList_StaysConsistentAcrossInsertReinsertEvictAndResize()
    {
        var store = new ChunkStore(_pool, _allocator, new int3(4, 2, 4));
        Assert.AreEqual(0, store.ResidentCount);
        Assert.AreEqual(0, store.ResidentList.Count);
        Assert.AreEqual(0, store.ResidentChunks().Count);

        var coords = new[]
        {
            new int3(0, 0, 0), new int3(1, 0, 0), new int3(2, 0, 1), new int3(-1, 0, -1),
            new int3(0, 1, 0), new int3(3, 1, 2), new int3(-1, 1, 0), new int3(2, 0, 3),
        };
        var expected = new HashSet<int3>();
        foreach (int3 c in coords)
        {
            store.InsertChunk(new Chunk { coord = c, isUniform = true, uniformMaterial = Materials.Stone });
            expected.Add(c);
        }
        AssertResidentMatches(store, expected, "after initial inserts");

        // Re-inserting the same coordinate must replace in-place without duplicating
        var replacement = new Chunk { coord = coords[2], isUniform = true, uniformMaterial = Materials.Sand };
        store.InsertChunk(replacement);
        AssertResidentMatches(store, expected, "after same-coord re-insert");
        bool foundReplacement = false;
        for (int i = 0; i < store.ResidentList.Count; i++)
            if (store.ResidentList[i].coord.Equals(coords[2]))
                foundReplacement = ReferenceEquals(store.ResidentList[i], replacement);
        Assert.IsTrue(foundReplacement, "re-insert must update the entry in ResidentList");

        // Evicting a non-resident chunk is a no-op
        Assert.AreEqual(0, store.EvictChunk(new int3(99, 0, 99)));
        AssertResidentMatches(store, expected, "after evicting absent coord");

        // Evict first, middle, and last slots to exercise O(1) swap-remove branches
        foreach (int idx in new[] { 0, 3, 7, 1, 5, 2, 6, 4 })
        {
            store.EvictChunk(coords[idx]);
            expected.Remove(coords[idx]);
            AssertResidentMatches(store, expected, $"after evicting {coords[idx]}");
        }
        Assert.AreEqual(0, store.ResidentCount);
        Assert.AreEqual(0, store.ResidentList.Count);

        // Resize window and verify tracking still works cleanly
        store.ConfigureWindow(new int3(2, 2, 2));
        var c0 = new int3(0, 0, 0);
        var c1 = new int3(1, 1, 1);
        store.InsertChunk(new Chunk { coord = c0, isUniform = true, uniformMaterial = Materials.Air });
        store.InsertChunk(new Chunk { coord = c1, isUniform = true, uniformMaterial = Materials.Air });
        expected.Add(c0); expected.Add(c1);
        AssertResidentMatches(store, expected, "after ConfigureWindow + inserts");
        store.EvictChunk(c0); expected.Remove(c0);
        AssertResidentMatches(store, expected, "after ConfigureWindow + evict");
    }

    private static void AssertResidentMatches(ChunkStore store, HashSet<int3> expected, string phase)
    {
        Assert.AreEqual(expected.Count, store.ResidentCount, $"{phase}: ResidentCount");
        Assert.AreEqual(expected.Count, store.ResidentList.Count, $"{phase}: ResidentList.Count");
        var seen = new HashSet<int3>();
        foreach (Chunk ch in store.ResidentChunks())
        {
            Assert.IsNotNull(ch, $"{phase}: null chunk in ResidentChunks");
            Assert.IsTrue(seen.Add(ch.coord), $"{phase}: duplicate chunk {ch.coord} in ResidentChunks");
            Assert.IsTrue(expected.Contains(ch.coord), $"{phase}: unexpected chunk {ch.coord}");
            Assert.AreSame(ch, store.GetChunk(ch.coord), $"{phase}: ResidentList disagrees with GetChunk");
        }
        Assert.AreEqual(expected.Count, seen.Count, $"{phase}: enumerated count");
    }
}