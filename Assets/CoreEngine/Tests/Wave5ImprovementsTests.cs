// ==========================================
// Assets/CoreEngine/Tests/Wave5ImprovementsTests.cs
//
// Wave 5 unit tests covering:
//   - SunCache dead prev/next slot skipping, zero-alloc LiveSlots, and coalesced NotifyEditedBox
//   - RaymarchFeature.SunCache zero-alloc uniform / delegate / kernel caching pins
//   - FarField borrowed WorldMap native planes (zero-copy, lifetime-safe, bit-identical)
//   - FarField UpdateResidency dirty-check and GpuBytes accounting (RiverFlow + Resident)
//   - TorchFlood compact flat-index scratch (-2.1 MiB at reach 12 m) exact parity with LightFloodReference
//   - TorchFlood GpuGrowCap / multi-torch batch growth reducing Send.Whole reallocations
// ==========================================
using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using VoxelEngine.Memory;
using VoxelEngine.Rendering;
using VoxelEngine.Streaming;
using VoxelEngine.WorldGen;

public class Wave5ImprovementsTests
{
    // =====================================================================
    // 1. SunCache: dead prev/next skip, zero-alloc LiveSlots, NotifyEditedBox
    // =====================================================================

    [Test]
    public void SunCache_LiveSlots_SkipsPausedNextAndDeadPrev_ZeroAlloc()
    {
        var sc = new SunCache { demandAll = true, demandAllVox = 64f, lineBudget = 1 << 22 };
        float3 cam = new float3(96f, 40f, 96f);
        float3 fwd = new float3(0, 0, 1), right = new float3(1, 0, 0), up = new float3(0, 1, 0);
        int3 lo = int3.zero, hi = new int3(192, 80, 192);
        Func<float, float3> dirAt = SunCycle.DirectionAt;

        // Paused sun clock: only `cur` is live; `next` is skipped.
        float hours = 10f;
        for (int f = 1; f <= 3; f++)
        {
            sc.BeginFrame(f, hours, dirAt, cam, fwd, right, up, 1f, 0.6f, lo, hi, lo);
            sc.Build();
        }
        for (int k = 0; k < SunCache.MAPS; k++)
        {
            int n = sc.LiveSlots(k, out int s0, out int s1, out int s2);
            Assert.AreEqual(1, n, $"paused map {k}: only cur is live");
            Assert.AreEqual(sc.maps[k].cur, s0);
            Assert.AreEqual(-1, s1);
            Assert.AreEqual(-1, s2);
        }

        // Coalesced fluid box edit + chunk upload must emit dirty rects on `cur` only (not staleChunks, not `next`).
        SunCache.Active = sc;
        try
        {
            long stale0 = sc.staleChunks;
            SunCache.NotifyEditedBox(new int3(0, 0, 0), new int3(88, 30, 88), new int3(92, 34, 92));
            SunCache.NotifyChunkUploaded(new int3(0, 0, 0));
            sc.BeginFrame(4, hours, dirAt, cam, fwd, right, up, 1f, 0.6f, lo, hi, lo);
            sc.Build();
            Assert.AreEqual(stale0, sc.staleChunks, "NotifyEditedBox prevents whole-chunk stale invalidation");
            Assert.Greater(sc.Jobs.Count, 0, "dirty box produced line jobs");
            foreach (var j in sc.Jobs)
            {
                int slice = (int)(j.x & 0xFFu);
                int map = slice / SunCache.SLOTS;
                int slot = slice % SunCache.SLOTS;
                Assert.AreEqual(sc.maps[map].cur, slot, "paused clock dirty rect must not touch next/prev");
            }
        }
        finally { SunCache.Active = null; }

        // Moving clock across map 0's period: rotation populates `prev`, and while Alpha < 1 all 3 slots are live.
        int frame = 5;
        float rate = 0.0005f;
        for (int i = 0; i < SunCache.Period(0) + 2; i++, frame++)
        {
            hours += rate;
            sc.BeginFrame(frame, hours, dirAt, cam, fwd, right, up, 1f, 0.6f, lo, hi, lo);
            sc.Build();
        }
        Assert.GreaterOrEqual(sc.maps[0].prev, 0, "map 0 rotated and has a prev slot");
        Assert.Less(sc.Alpha(0), 1f, "right after rotation Alpha < 1");
        Assert.AreEqual(3, sc.LiveSlots(0, out int a0, out int a1, out int a2), "moving with Alpha < 1: prev, cur, next all live");
        Assert.AreEqual(sc.maps[0].prev, a0);
        Assert.AreEqual(sc.maps[0].cur, a1);
        Assert.AreEqual(sc.maps[0].next, a2);

        // Pause the clock (decay _hoursPerFrame to 0 without rotating) and advance frame past Period(0) so Alpha >= 1.
        int heldFrame = frame;
        for (int i = 0; i < 200; i++)
            sc.BeginFrame(heldFrame, hours, dirAt, cam, fwd, right, up, 1f, 0.6f, lo, hi, lo);
        sc.BeginFrame(sc.maps[0].swapFrame + SunCache.Period(0), hours, dirAt, cam, fwd, right, up, 1f, 0.6f, lo, hi, lo);
        Assert.GreaterOrEqual(sc.maps[0].prev, 0, "prev slot still assigned");
        Assert.GreaterOrEqual(sc.Alpha(0), 1f, "Alpha reached 1 (prev weight is 0)");
        int liveAfter = sc.LiveSlots(0, out int b0, out int b1, out int b2);
        Assert.AreEqual(1, liveAfter, "dead prev (Alpha >= 1) and paused next are both skipped");
        Assert.AreEqual(sc.maps[0].cur, b0);
        Assert.AreEqual(-1, b1);
        Assert.AreEqual(-1, b2);

        // Zero-alloc verification on LiveSlots.
        int sink = 0;
        for (int i = 0; i < 64; i++) sink += sc.LiveSlots(i % SunCache.MAPS, out _, out _, out _);
        long alloc0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) sink += sc.LiveSlots(i % SunCache.MAPS, out _, out _, out _);
        long alloc1 = GC.GetAllocatedBytesForCurrentThread();
        Assert.AreEqual(0L, alloc1 - alloc0, "LiveSlots must allocate 0 bytes");
        Assert.Greater(sink, 0);
    }

    [Test]
    public void RaymarchFeature_SunCache_ZeroAllocCachesPresent()
    {
        string src = File.ReadAllText("Assets/CoreEngine/Rendering/RaymarchFeature.SunCache.cs");
        StringAssert.Contains("_scSV4", src);
        StringAssert.Contains("_scUV4", src);
        StringAssert.Contains("_scVV4", src);
        StringAssert.Contains("_scAV4", src);
        StringAssert.Contains("_scSelV4", src);
        StringAssert.Contains("_scDirAt", src);
        StringAssert.Contains("_scKernelClear", src);
        StringAssert.Contains("_scKernelBuild", src);
        StringAssert.DoesNotContain("ScV4(", src);
    }

    // =====================================================================
    // 2. FarField: UpdateResidency dirty-check, GpuBytes, borrowed map planes
    // =====================================================================

    [Test]
    public void FarField_UpdateResidency_DirtyChecksAndGpuBytesIncludesResident()
    {
        using var pool = new BrickDataPool(256);
        var store = new ChunkStore(pool, new ChunkHandleAllocator(64));
        using var far = new FarField(new WorldMetaData { seed = 42, sizeClass = 1 }, new Vector3(128f, 60f, 128f));

        long baseBytes = (long)FarField.LEVELS * (FarField.LEVEL_TEXELS + FarField.MIP_TEXELS_PER_LEVEL) * 4
                       + (long)FarField.STRIP_MAX * FarField.EDGE * 4;
        Assert.AreEqual(baseBytes + (long)far.Resident.count * 4, far.GpuBytes, "GpuBytes includes Resident buffer");

        far.UpdateResidency(store, int3.zero, new int3(4, 1, 4));
        Assert.AreEqual(1L, far.ResidencyUploads, "first call uploads");
        Assert.AreEqual(0u, far.ResidentWord(0));

        // Repeated calls with identical residency must skip Resident.SetData.
        for (int i = 0; i < 4; i++)
            far.UpdateResidency(store, int3.zero, new int3(4, 1, 4));
        Assert.AreEqual(1L, far.ResidencyUploads, "unchanged residency bitmap must skip GPU upload");

        // Admitting a chunk changes the bitmap -> triggers one upload, then stabilizes again.
        store.InsertChunk(new Chunk { coord = new int3(1, 0, 1), isUniform = true, uniformMaterial = Materials.Stone });
        far.UpdateResidency(store, int3.zero, new int3(4, 1, 4));
        Assert.AreEqual(2L, far.ResidencyUploads, "admitted chunk triggers upload");
        Assert.AreNotEqual(0u, far.ResidentWord(0));

        far.UpdateResidency(store, int3.zero, new int3(4, 1, 4));
        Assert.AreEqual(2L, far.ResidencyUploads, "steady state skips upload again");

        // Evicting the chunk flips the bit back -> triggers one upload.
        store.EvictChunk(new int3(1, 0, 1));
        far.UpdateResidency(store, int3.zero, new int3(4, 1, 4));
        Assert.AreEqual(3L, far.ResidencyUploads, "evicted chunk triggers upload");
        Assert.AreEqual(0u, far.ResidentWord(0));
    }

    [Test]
    public void FarField_BorrowedMapPlanes_ZeroCopyLifetimeSafeAndBitIdentical()
    {
        using var src = new TerrainGenChunkSource(42u);
        var meta = new WorldMetaData { seed = 42, sizeClass = TerrainGenChunkSource.SIZE_CLASS };
        float mid = src.Spec.worldSizeVoxels * 0.5f * 0.1f;
        var cam = new Vector3(mid, (src.Spec.seaLevelY + 200) * 0.1f, mid);

        FarField borrowed = null, owned = null;
        try
        {
            FarField.ShadowTexels = true;
            borrowed = new FarField(meta, cam, src.Map, null, null, src);
            owned = new FarField(meta, cam, src.Map, null, null, null);
        }
        finally { FarField.ShadowTexels = false; }

        try
        {
            Assert.IsFalse(borrowed.OwnsMapPlanes, "FarField with sharedTg2Source borrows planes");
            Assert.IsTrue(owned.OwnsMapPlanes, "standalone FarField owns its plane copies");

            long baseBytes = (long)FarField.LEVELS * (FarField.LEVEL_TEXELS + FarField.MIP_TEXELS_PER_LEVEL) * 4
                           + (long)FarField.STRIP_MAX * FarField.EDGE * 4;
            long expectedGpu = baseBytes
                             + (borrowed.RiverFlow != null ? (long)borrowed.RiverFlow.count * 4 : 0L)
                             + (long)borrowed.Resident.count * 4;
            Assert.AreEqual(expectedGpu, borrowed.GpuBytes, "GpuBytes includes RiverFlow and Resident");

            Assert.AreEqual(owned.Shadow.Length, borrowed.Shadow.Length);
            int diff = 0;
            for (int i = 0; i < owned.Shadow.Length; i++)
                if (owned.Shadow[i] != borrowed.Shadow[i]) diff++;
            Assert.AreEqual(0, diff, "borrowed-plane FarField must match owned-plane FarField texel-for-texel");

            // Disposing borrowed FarField must NOT dispose TerrainGenChunkSource's native planes.
            borrowed.Dispose();
            borrowed = null;
            Assert.IsTrue(src.MapHeightPlane.IsCreated, "borrowed height plane stays valid after FarField.Dispose()");
            Assert.IsTrue(src.MapRoughPlane.IsCreated, "borrowed rough plane stays valid after FarField.Dispose()");
            Assert.IsTrue(src.MapWaterPlane.IsCreated, "borrowed water plane stays valid after FarField.Dispose()");
            Assert.IsTrue(src.MapWaterClassPlane.IsCreated, "borrowed waterClass plane stays valid after FarField.Dispose()");
            Assert.IsTrue(src.GenToEngineTable.IsCreated, "borrowed genToEngine table stays valid after FarField.Dispose()");
        }
        finally
        {
            borrowed?.Dispose();
            owned?.Dispose();
        }
    }

    // =====================================================================
    // 3. TorchFlood: compact flat-index scratch & GPU grow spike reduction
    // =====================================================================

    [Test]
    public void TorchFlood_CompactFlatScratch_EliminatesPaddingAndMatchesLightFloodReference()
    {
        using var brickPool = new BrickDataPool(80000);
        var store = new ChunkStore(brickPool, new ChunkHandleAllocator(512));
        for (int cz = 0; cz < 3; cz++)
        for (int cy = 0; cy < 3; cy++)
        for (int cx = 0; cx < 3; cx++)
            store.InsertChunk(new Chunk { coord = new int3(cx, cy, cz), isUniform = true, uniformMaterial = cy == 0 ? Materials.Stone : (byte)0 });

        var edits = new EditService();
        edits.AttachWorld(store, store, store, null);
        var ops = new EditOps(EditOpLog.InMemory(505u), edits, store);

        // Obstacles: low wall, diagonal partition (splits 0.2 m cells -> escapes), and a torch on a post.
        var t1 = new int3(192, 143, 192);
        for (int y = 128; y < 143; y++) ops.Record(new EditOp(EditOpKind.Box, new int3(t1.x, y, t1.z), 0, Materials.Stone));
        ops.Record(new EditOp(EditOpKind.Box, t1, 0, Materials.Torch));
        for (int z = 175; z <= 210; z++)
        for (int y = 128; y <= 146; y++)
            ops.Record(new EditOp(EditOpKind.Box, new int3(204, y, z), 0, Materials.Stone));
        for (int k = 0; k < 20; k++)
        for (int y = 128; y <= 144; y++)
            ops.Record(new EditOp(EditOpKind.Box, new int3(172 + k, y, 172 + k), 0, Materials.Stone));
        var t2 = new int3(184, 134, 198);
        for (int y = 128; y < 134; y++) ops.Record(new EditOp(EditOpKind.Box, new int3(t2.x, y, t2.z), 0, Materials.Stone));
        ops.Record(new EditOp(EditOpKind.Box, t2, 0, Materials.TorchBlue));

        // Verify compact flat scratch sizing at reach 12 m (db = 33..34, previously 64^3 = 262,144).
        uint seed = LightFloodReference.SeedForMaterial(Materials.Torch, 12f);
        int top = LightFloodReference.MaxChannel(seed);
        LightFloodReference.TorchBox(t1, top, out int3 boxLo, out int3 boxDims);
        int3 db = boxDims >> 3;
        Assert.GreaterOrEqual(math.cmax(db), 33, "12 m torch box crosses power-of-2 boundary > 32");
        using (var scratch = new TorchFloodScratch())
        {
            TorchFloodBuild.Snapshot(store, boxLo, db, scratch);
            int expectedP = db.x * db.y * db.z;
            Assert.AreEqual(expectedP, scratch.P, "scratch uses compact flat brick count, not 64^3");
            Assert.LessOrEqual(scratch.P, 39304, "compact flat brick count <= 34^3");
            Assert.Less(10L * scratch.P, 500_000L, "brick grid arrays < 0.5 MB (saved > 2.1 MiB vs 2.5 MiB)");
        }

        // Verify exact parity of TorchFloodPool (compact flat scratch) vs LightFloodReference oracle.
        using var flood = new TorchFloodPool(store, 12f, false) { MirrorTwin = true };
        flood.SetTorches(new[] { (t1, Materials.Torch), (t2, Materials.TorchBlue) });
        flood.Flush();
        Assert.IsNull(flood.VerifyMirror(), "mirror twin matches CPU union");

        using var oracle = new LightFloodReference(store);
        oracle.AddTorch(t1, LightFloodReference.SeedForMaterial(Materials.Torch, 12f));
        oracle.AddTorch(t2, LightFloodReference.SeedForMaterial(Materials.TorchBlue, 12f));
        var oracleEncoded = TorchFloodPool.Encode(oracle, store);

        string diff = TorchFloodPool.Diff(flood.Current, oracleEncoded);
        Assert.IsNull(diff, $"compact flat scratch must match LightFloodReference exactly: {diff}");
        Assert.Greater(flood.AirBricks + flood.MixedBricks, 0);
        Assert.Greater(flood.Escapes, 0, "diagonal partition exercised escape encoding");
    }

    [Test]
    public void TorchFlood_GpuGrowCap_AndCampGrowth_MinimizeWholeSends()
    {
        // Zero-torch / tiny pool stays small.
        Assert.AreEqual(4096, TorchFloodPool.GpuGrowCap(0, 1, 4096, 0));
        Assert.AreEqual(4096, TorchFloodPool.GpuGrowCap(0, 4096, 4096, 4096));
        // Geometric growth below 4 MiB (1M words), 1.5x above, aligned to GROW_GRANULE.
        Assert.AreEqual(131072, TorchFloodPool.GpuGrowCap(65536, 70000, 65536, 0));
        Assert.AreEqual(262144, TorchFloodPool.GpuGrowCap(131072, 140000, 196608, 0));
        Assert.AreEqual(1572864, TorchFloodPool.GpuGrowCap(1048576, 1100000, 1310720, 0));

        // Multi-torch camp streamed with small MergeBatch must not reallocate + Send.Whole repeatedly.
        using var brickPool = new BrickDataPool(80000);
        var store = new ChunkStore(brickPool, new ChunkHandleAllocator(512));
        for (int cz = 0; cz < 3; cz++)
        for (int cy = 0; cy < 2; cy++)
        for (int cx = 0; cx < 3; cx++)
            store.InsertChunk(new Chunk { coord = new int3(cx, cy, cz), isUniform = true, uniformMaterial = cy == 0 ? Materials.Stone : (byte)0 });

        var torches = new List<(int3, byte)>();
        for (int iz = 0; iz < 4; iz++)
        for (int ix = 0; ix < 4; ix++)
        {
            var t = new int3(96 + ix * 48, 136, 96 + iz * 48);
            store.SetVoxel(t, Materials.Torch);
            torches.Add((t, Materials.Torch));
        }

        using var flood = new TorchFloodPool(store, 6f, false) { MirrorTwin = true, MergeBatch = 256 };
        flood.SetTorches(torches);
        int guard = 0;
        do { flood.StepBudgeted(); } while (flood.Busy && guard++ < 100000);
        flood.Flush();

        Assert.IsNull(flood.VerifyMirror(), "mirror twin matches CPU union after batched camp growth");
        Assert.LessOrEqual(flood.GpuGrows, 4, $"16-torch camp should need <= 4 GPU buffer grows (got {flood.GpuGrows})");
        Assert.Greater(flood.ScatterSends, 0, "subsequent merges used scatter instead of Send.Whole");
    }
}
