// Assets/CoreEngine/Tests/AirMipPackedTests.cs
//
// Correctness bar for the bit-packed mip: packing is a pure transform of
// AirMip's already-proven output, so the whole question reduces to "does
// every cell round-trip exactly". These fuzz that directly rather than
// trusting the argument.

using NUnit.Framework;
using Unity.Mathematics;
using VoxelEngine.Memory;

public class AirMipPackedTests
{
    private static readonly int3 L0Dims = new int3(512, 256, 512);

    private static uint[] AllAirL0() => new uint[L0Dims.x * L0Dims.y * L0Dims.z];
    private static int L0Index(int3 brick) => AirMip.FlatIndex(brick, L0Dims);

    [Test]
    [Category("Slow")][Category("Nightly")]   // task 184b: test-suite tier
    public void Pack_AllAir_EveryBitClear()
    {
        AirMipData mips = AirMip.Build(AllAirL0(), L0Dims, 4);
        AirMip.PackedMips packed = AirMip.Pack(mips);

        foreach (uint w in packed.Words)
            Assert.AreEqual(0u, w, "an all-air world must pack to all-zero words");
    }

    [Test]
    public void Pack_SizeIsThirtyTwoTimesSmaller()
    {
        AirMipData mips = AirMip.Build(AllAirL0(), L0Dims, 4);
        AirMip.PackedMips packed = AirMip.Pack(mips);

        int unpackedBytes = 0;
        for (int k = 0; k < mips.NumLevels; k++) unpackedBytes += mips.Levels[k].Length * 4;

        // 1 bit vs 32 bits per cell, plus word-rounding slack per level.
        Assert.Less(packed.ByteSize * 30, unpackedBytes,
            $"packed ({packed.ByteSize} B) should be ~32x smaller than unpacked ({unpackedBytes} B)");
    }

    [Test]
    public void Pack_OneSolidBrick_RoundTripsExactly()
    {
        uint[] l0 = AllAirL0();
        l0[L0Index(new int3(40, 20, 72))] = 2u; // uniform-solid handle

        AirMipData mips = AirMip.Build(l0, L0Dims, 4);
        AirMip.PackedMips packed = AirMip.Pack(mips);

        AssertFullRoundTrip(mips, packed);
    }

    [Test]
    public void Pack_DenseBrick_RoundTripsExactly()
    {
        uint[] l0 = AllAirL0();
        l0[L0Index(new int3(10, 6, 18))] = 0x80000000u | 1234u; // dense handle

        AirMipData mips = AirMip.Build(l0, L0Dims, 4);
        AirMip.PackedMips packed = AirMip.Pack(mips);

        AssertFullRoundTrip(mips, packed);
    }

    [Test]
    public void Pack_RandomField_RoundTripsExactly()
    {
        var rng = new System.Random(20260819);
        uint[] l0 = AllAirL0();

        for (int i = 0; i < 3000; i++)
        {
            int3 b = new int3(rng.Next(0, 256), rng.Next(0, 128), rng.Next(0, 256));
            l0[L0Index(b)] = rng.NextDouble() < 0.5 ? (uint)(2 + rng.Next(6)) : (0x80000000u | (uint)rng.Next(100000));
        }

        AirMipData mips = AirMip.Build(l0, L0Dims, 4);
        AirMip.PackedMips packed = AirMip.Pack(mips);

        AssertFullRoundTrip(mips, packed);
    }

    [Test]
    [Category("Slow")][Category("Nightly")]   // task 184b: test-suite tier
    public void Pack_WordBoundaryCells_RoundTripExactly()
    {
        // Cells at indices 31/32/63/64 straddle word boundaries - the classic
        // off-by-one location for a packing bug.
        uint[] l0 = AllAirL0();
        AirMipData baseMips = AirMip.Build(l0, L0Dims, 4);
        int3 d1 = baseMips.DimsOfLevel(1);

        foreach (int flat in new[] { 0, 1, 30, 31, 32, 33, 62, 63, 64, 65 })
        {
            int cx = flat % d1.x;
            int cy = (flat / d1.x) % d1.y;
            int cz = flat / (d1.x * d1.y);
            int3 brick = new int3(cx, cy, cz) * 2; // an L0 brick inside that L1 cell
            l0[L0Index(brick)] = 2u;
        }

        AirMipData mips = AirMip.Build(l0, L0Dims, 4);
        AirMip.PackedMips packed = AirMip.Pack(mips);
        AssertFullRoundTrip(mips, packed);
    }

    private static void AssertFullRoundTrip(AirMipData mips, AirMip.PackedMips packed)
    {
        Assert.AreEqual(mips.NumLevels, packed.NumLevels, "level count must match");

        for (int k = 1; k <= mips.NumLevels; k++)
        {
            uint[] level = mips.Level(k);
            for (int i = 0; i < level.Length; i++)
            {
                bool expected = level[i] != 0u;
                bool actual = AirMip.IsCellOccupiedPacked(packed, k, i);
                if (expected != actual)
                    Assert.Fail($"L{k} cell flat={i}: unpacked={level[i]} (occupied={expected}) but packed says occupied={actual}");
            }
        }
    }

    [Test]
    public void PackRegion_DirtyRangeUpload_MatchesFullPack_AndLazyDummyLegacyBuffer()
    {
        bool prevLegacy = TerrainClipmap.UseLegacyAirMipUpload;
        TerrainClipmap.UseLegacyAirMipUpload = false;
        var box = new int3(4, 2, 4);
        using var pool = new BrickDataPool(4096);
        var store = new ChunkStore(pool, new ChunkHandleAllocator(64));
        using var clip = new TerrainClipmap(box, pool.Capacity);
        try
        {
            Assert.AreEqual(1, clip.AirMipBuffer(1).count, "dummy 1-uint legacy buffer when !UseLegacyAirMipUpload");
            Assert.AreEqual(4, clip.AirMipLevelCount);
            Assert.AreEqual(box * 16 >> 1, clip.Mips.DimsOfLevel(1), "Mips metadata dims remain valid for RaymarchFeature");
            clip.EnableAirMipPackedShadow();

            // Uploading an all-air chunk changes 0 packed words -> 0 bytes uploaded.
            var airC = new int3(0, 0, 0);
            store.InsertChunk(new Chunk { coord = airC, isUniform = true, uniformMaterial = Materials.Air });
            clip.MarkDirty(airC);
            clip.FlushAllDirty(store, pool);
            Assert.AreEqual(0, clip.LastAirMipPackedUploadBytes, "all-air chunk uploads 0 packed air-mip bytes");

            // Uploading a solid chunk uploads only the dirty word slice (< full packed buffer).
            var solidA = new int3(1, 0, 2);
            store.InsertChunk(new Chunk { coord = solidA, isUniform = true, uniformMaterial = Materials.Stone });
            clip.MarkDirty(solidA);
            clip.FlushAllDirty(store, pool);
            Assert.Greater(clip.LastAirMipPackedUploadBytes, 0);
            Assert.Less(clip.LastAirMipPackedUploadBytes, clip.Packed.ByteSize, "dirty slice upload must be smaller than full buffer");

            // Add another chunk, then evict the first one back to air: shadow must match full BuildFromStore + Pack word for word.
            var solidB = new int3(3, 1, 1);
            store.InsertChunk(new Chunk { coord = solidB, isUniform = true, uniformMaterial = Materials.Stone });
            clip.MarkDirty(solidB);
            clip.FlushAllDirty(store, pool);

            store.EvictChunk(solidA);
            clip.MarkDirty(solidA);
            clip.FlushAllDirty(store, pool);

            var expected = AirMip.PackFromStore(store, clip.WindowDimsBricks, TerrainClipmap.NUM_AIR_MIP_LEVELS);
            var gpuShadow = new uint[clip.Packed.WordCount];
            clip.ReadAirMipPackedForValidation(gpuShadow);
            Assert.AreEqual(expected.WordCount, gpuShadow.Length);
            for (int i = 0; i < expected.WordCount; i++)
                Assert.AreEqual(expected.Words[i], gpuShadow[i], $"packed word {i} mismatch after incremental dirty-slice uploads");

            // Window shift falls back to full upload on next upload pass.
            clip.SetWindowOrigin(new int3(1, 0, 0));
            var shiftedC = new int3(4, 0, 1);
            store.InsertChunk(new Chunk { coord = shiftedC, isUniform = true, uniformMaterial = Materials.Stone });
            clip.MarkDirty(shiftedC);
            clip.FlushAllDirty(store, pool);
            Assert.AreEqual(clip.Packed.ByteSize, clip.LastAirMipPackedUploadBytes, "window shift triggers full upload fallback");
        }
        finally
        {
            TerrainClipmap.UseLegacyAirMipUpload = prevLegacy;
        }
    }

    [Test]
    public void BuildL0FromStore_LoopsRelativeToWindowOrigin()
    {
        using var pool = new BrickDataPool(1024);
        var store = new ChunkStore(pool, new ChunkHandleAllocator(32));
        var origin = new int3(8, 0, 4);
        store.SetWindowOrigin(origin);
        var targetChunk = origin + new int3(1, 0, 2);
        store.InsertChunk(new Chunk { coord = targetChunk, isUniform = true, uniformMaterial = Materials.Stone });

        var windowBricks = new int3(64, 32, 64); // 4x2x4 chunks
        AirMipData mips = AirMip.BuildFromStore(store, windowBricks, 4);
        int3 cell = (targetChunk * 16) >> 1;
        Assert.AreEqual(1u, mips.Level(1)[AirMip.FlatIndex(cell, mips.DimsOfLevel(1))],
            "chunk inside shifted WindowOrigin must appear in BuildFromStore");
    }
}