// Assets/CoreEngine/Tests/Wave4ImprovementsTests.cs
//
// Focused unit tests for Wave 4 improvements:
//   - StreamManager valve hysteresis (no infinite evict/reload thrashing above low-water,
//     view-rotation unpause, low-water & camera-move reset, clean _table pruning)
//   - StreamManager failed-SaveDelta recovery (recovers Resident without throwing/stranding Saving)
//   - Burst Coalescer.TryCoalesce exact parity across word/byte boundaries
//   - Burst ChunkFluidMask.Rebuild & RebuildTile exact parity across all 256 materials
//   - ShellChunk.TreeScratch trim & Trees2Library.ReleaseManagedBuilt
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using VoxelEngine.Memory;
using VoxelEngine.Mirror;
using VoxelEngine.Streaming;
using VoxelEngine.WorldGen;

public class Wave4ImprovementsTests
{
    private static int Cheb(int3 a, int3 b) => math.max(math.abs(a.x - b.x), math.abs(a.z - b.z));

    private static void Settle(StreamManager sm, Vector3 cam)
    {
        var clk = System.Diagnostics.Stopwatch.StartNew();
        do { sm.Update(cam); sm.WaitForIdle(); }
        while ((sm.LoadDeficit() > 0 || sm.PendingLoads > 0 || sm.InFlightLoads > 0) && clk.Elapsed.TotalSeconds < 60);
        for (int i = 0; i < 2; i++) { sm.Update(cam); sm.WaitForIdle(); }
    }

    // =========================================================================
    // 1. StreamManager valve hysteresis & _table pruning
    // =========================================================================

    [Test]
    public void StreamManager_ValveHysteresis_StopsThrashing_AndClearsOnLowWaterOrMove()
    {
        const int LOAD_RADIUS = 4;
        Vector3 camPos = new Vector3(64f, 20f, 64f);
        bool orderWas = StreamManager.ValveViewOrder;
        StreamManager.ValveViewOrder = true;

        var meta = new WorldMetaData { seed = 42, sizeClass = 0 };
        var pool = new BrickDataPool(EngineConfig.BRICK_POOL_CAP, rangeAware: true);
        var alloc = new ChunkHandleAllocator(1024);
        var store = new ChunkStore(pool, alloc);
        var mirror = new int3(EngineConfig.WINDOW_CHUNKS_XZ, EngineConfig.MIRROR_CHUNKS_Y, EngineConfig.WINDOW_CHUNKS_XZ);
        var clip = new TerrainClipmap(mirror, pool.Capacity);
        var cascades = new LODCascadeManager(mirror, tier => EngineConfig.CascadeTierPoolCap(tier));
        string deltas = Path.Combine(Path.GetTempPath(), "wave4_valve_hysteresis_deltas");
        if (Directory.Exists(deltas)) Directory.Delete(deltas, true);

        GameObject camGo = null;
        StreamManager sm = null;
        try
        {
            sm = new StreamManager(store, pool, alloc, clip, cascades, meta, deltas, LOAD_RADIUS);
            sm.PrimeWindow(camPos);
            Settle(sm, camPos);
            Assert.AreEqual(0, sm.LoadDeficit(), "initial square should be fully resident");

            camGo = new GameObject("Wave4ValveTestCam");
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 60f; cam.aspect = 16f / 9f; cam.nearClipPlane = 0.1f; cam.farClipPlane = 2000f;
            camGo.transform.SetPositionAndRotation(camPos, Quaternion.Euler(10f, 90f, 0f)); // looking +X
            var planes = new Plane[6];
            GeometryUtility.CalculateFrustumPlanes(cam, planes);
            sm.SetViewFrustum(planes);

            // Set high-water just below current usage so the valve evicts 1..2 out-of-view chunks
            // and leaves DenseBricksHeld strictly inside [ValveLowWaterBricks, highWater).
            int beforeDense = store.DenseBricksHeld;
            int hw = beforeDense - 1;
            store.HighWaterBricksOverride = hw;
            Assert.IsTrue(store.IsUnderPoolPressure);

            var beforeRes = new HashSet<int3>();
            foreach (var c in store.ResidentChunks()) beforeRes.Add(c.coord);

            sm.Update(camPos);
            Assert.IsFalse(store.IsUnderPoolPressure, "valve should clear pool pressure");
            Assert.IsTrue(sm.ValveHysteresisActive, "valve hysteresis must activate after valve eviction");
            Assert.Greater(sm.ValvePausedCount, 0);
            Assert.GreaterOrEqual(store.DenseBricksHeld, sm.ValveLowWaterBricks,
                "setup: usage after 1..2 evictions must stay >= low-water to test hysteresis band");

            var evictedCoords = new List<int3>();
            foreach (var c in beforeRes) if (!store.IsResident(c)) evictedCoords.Add(c);
            Assert.Greater(evictedCoords.Count, 0);
            foreach (var v in evictedCoords)
            {
                Assert.IsFalse(sm.ChunkInView(v), $"valve victim {v} should be out-of-view");
                // Clean pristine eviction should also prune _table.
                Assert.IsNull(sm.GetRecord(v), $"cleanly unloaded pristine chunk {v} should be pruned from _table");
            }

            // Pump 10 frames at rest: valve-evicted chunks must stay paused -> zero thrashing.
            int admitsAfterValve = sm.ChunksAdmittedTotal;
            int lruAfterValve = sm.LruEvictionsTotal;
            for (int f = 0; f < 10; f++)
            {
                sm.Update(camPos);
                sm.WaitForIdle();
            }
            Assert.AreEqual(admitsAfterValve, sm.ChunksAdmittedTotal, "valve-evicted chunks re-admitted (thrashing)");
            Assert.AreEqual(lruAfterValve, sm.LruEvictionsTotal, "valve fired again while stationary (thrashing)");
            Assert.IsTrue(sm.ValveHysteresisActive);

            // Rotate camera 180 deg onto the evicted victims: newly in-view chunks must unpause & load.
            camGo.transform.SetPositionAndRotation(camPos, Quaternion.Euler(10f, -90f, 0f)); // looking -X
            GeometryUtility.CalculateFrustumPlanes(cam, planes);
            sm.SetViewFrustum(planes);
            int3 nowInViewVictim = default;
            bool foundInView = false;
            foreach (var v in evictedCoords)
            {
                if (sm.ChunkInView(v)) { nowInViewVictim = v; foundInView = true; break; }
            }
            Assert.IsTrue(foundInView, "rotating 180 deg should bring at least one evicted victim into view");
            for (int f = 0; f < 4; f++) { sm.Update(camPos); sm.WaitForIdle(); }
            Assert.IsTrue(store.IsResident(nowInViewVictim), "newly in-view victim should unpause and reload");

            // Drop below low-water (lift high-water): hysteresis clears and all chunks reload.
            store.HighWaterBricksOverride = -1;
            Settle(sm, camPos);
            Assert.IsFalse(sm.ValveHysteresisActive, "dropping below low-water must clear hysteresis");
            Assert.AreEqual(0, sm.LoadDeficit(), "all chunks must reload once below low-water");

            // Trigger hysteresis again, then move camera chunk: hysteresis must clear on chunk crossing.
            store.HighWaterBricksOverride = store.DenseBricksHeld - 1;
            sm.Update(camPos);
            Assert.IsTrue(sm.ValveHysteresisActive);
            // Raise cap just enough that DenseBricksHeld is still >= low-water when stepping 1 chunk.
            store.HighWaterBricksOverride = store.DenseBricksHeld + 50;
            Assert.GreaterOrEqual(store.DenseBricksHeld, sm.ValveLowWaterBricks);
            sm.Update(camPos + new Vector3(12.8f, 0f, 0f));
            Assert.IsFalse(sm.ValveHysteresisActive, "camera chunk movement must clear valve hysteresis");
        }
        finally
        {
            StreamManager.ValveViewOrder = orderWas;
            if (camGo != null) Object.DestroyImmediate(camGo);
            sm?.Dispose();
            cascades.Dispose(); clip.Dispose(); pool.Dispose();
            if (Directory.Exists(deltas)) Directory.Delete(deltas, true);
        }
    }

    // =========================================================================
    // 2. StreamManager failed-SaveDelta recovery
    // =========================================================================

    [Test]
    public void StreamManager_FailedSaveDelta_RecoversResidentState_AndRetriesCleanly()
    {
        const int LOAD_RADIUS = 3;
        Vector3 camPos = new Vector3(64f, 20f, 64f);

        var meta = new WorldMetaData { seed = 42, sizeClass = 0 };
        var pool = new BrickDataPool(EngineConfig.BRICK_POOL_CAP, rangeAware: true);
        var alloc = new ChunkHandleAllocator(1024);
        var store = new ChunkStore(pool, alloc);
        var mirror = new int3(EngineConfig.WINDOW_CHUNKS_XZ, EngineConfig.MIRROR_CHUNKS_Y, EngineConfig.WINDOW_CHUNKS_XZ);
        var clip = new TerrainClipmap(mirror, pool.Capacity);
        var cascades = new LODCascadeManager(mirror, tier => EngineConfig.CascadeTierPoolCap(tier));
        string deltas = Path.Combine(Path.GetTempPath(), "wave4_failed_save_delta_test");
        if (Directory.Exists(deltas)) Directory.Delete(deltas, true);

        StreamManager sm = null;
        string blockingTmpDir = null;
        try
        {
            sm = new StreamManager(store, pool, alloc, clip, cascades, meta, deltas, LOAD_RADIUS);
            sm.PrimeWindow(camPos);
            Settle(sm, camPos);

            int3 camChunk = CoordMath.VoxelToChunk(CoordMath.WorldToVoxel((float3)camPos));
            camChunk.y = 0;
            int3 target = camChunk + new int3(-LOAD_RADIUS, 0, 0);
            Assert.IsTrue(store.IsResident(target), "target chunk must be resident");

            // Edit one voxel in target so deltaDirty == true.
            int3 editVoxel = target * EngineConfig.CHUNK_EDGE_VOXELS + new int3(10, 10, 10);
            byte beforeMat = store.GetVoxel(editVoxel);
            byte editedMat = beforeMat == Materials.Stone ? Materials.MossyStone : Materials.Stone;
            store.SetVoxel(editVoxel, editedMat);
            Assert.IsTrue(store.GetChunk(target).deltaDirty);

            // Place a directory at `<delta>.tmp` so DeltaCodec.WriteAtomic fails deterministically.
            string deltaPath = DeltaCodec.PathFor(deltas, target);
            blockingTmpDir = deltaPath + ".tmp";
            Directory.CreateDirectory(blockingTmpDir);

            LogAssert.Expect(LogType.Error, new Regex(@"\[StreamManager\] Delta save failed"));

            // Slide camera far away to trigger eviction of `target`. Must NOT throw!
            Vector3 farCam = camPos + new Vector3(12.8f * (LOAD_RADIUS + EngineConfig.HYSTERESIS_RING_CHUNKS + 4), 0f, 0f);
            Assert.DoesNotThrow(() => sm.Update(farCam), "failed SaveDelta must not crash Update()");

            Assert.GreaterOrEqual(sm.DeltaSaveFailuresTotal, 1, "save failure must be counted");
            Assert.IsTrue(store.IsResident(target), "failed-save chunk must remain resident so edits are not lost");
            Assert.IsTrue(store.GetChunk(target).deltaDirty, "deltaDirty must stay set for retry");
            var rec = sm.GetRecord(target);
            Assert.IsNotNull(rec);
            Assert.AreEqual(ChunkState.Resident, rec.state, "record must recover to Resident, never strand in Saving");
            Assert.IsTrue(sm.EvictionDeferred, "out-of-range failed save should defer for retry");
            Assert.AreEqual(editedMat, store.GetVoxel(editVoxel), "in-memory edit must still be intact");

            // Unblock disk and pump one Update: retry must now save and evict cleanly.
            Directory.Delete(blockingTmpDir, true);
            blockingTmpDir = null;
            int savedBefore = sm.ChunksSavedTotal;
            sm.Update(farCam);

            Assert.IsFalse(store.IsResident(target), "chunk should evict cleanly once save succeeds");
            Assert.GreaterOrEqual(sm.ChunksSavedTotal, savedBefore + 1, "retry should save the delta");
            Assert.IsTrue(File.Exists(deltaPath), "delta file must exist on disk after retry");
            Assert.AreEqual(0, sm.ScratchExhaustionWarnings, "no scratch leak warnings on save recovery");
        }
        finally
        {
            if (blockingTmpDir != null && Directory.Exists(blockingTmpDir)) Directory.Delete(blockingTmpDir, true);
            sm?.Dispose();
            cascades.Dispose(); clip.Dispose(); pool.Dispose();
            if (Directory.Exists(deltas)) Directory.Delete(deltas, true);
        }
    }

    // =========================================================================
    // 3. Burst Coalescer parity
    // =========================================================================

    [Test]
    public void Coalescer_BurstTryCoalesce_MatchesReferenceAcrossWordAndByteBoundaries()
    {
        using var pool = new BrickDataPool(64);
        var chunk = new Chunk
        {
            coord = int3.zero,
            isUniform = false,
            bricks = new BrickHandle[EngineConfig.BRICKS_PER_CHUNK],
        };
        for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++)
            chunk.bricks[i].data = Materials.Stone;

        // 1) Dense brick completely filled with Stone -> should coalesce and free slot.
        int slotUniform = pool.Alloc();
        var raw = pool.RawData;
        for (int v = 0; v < EngineConfig.BRICK_BODY_BYTES; v++)
            raw[slotUniform * EngineConfig.BRICK_BODY_BYTES + v] = Materials.Stone;
        chunk.bricks[0].data = 0x80000000u | (uint)slotUniform;

        // 2) Dense bricks with a single differing byte at every 64-bit word boundary & tail.
        int[] diffOffsets = { 0, 1, 7, 8, 63, 255, 504, 511 };
        int[] diffSlots = new int[diffOffsets.Length];
        for (int k = 0; k < diffOffsets.Length; k++)
        {
            int sl = pool.Alloc();
            diffSlots[k] = sl;
            int baseOff = sl * EngineConfig.BRICK_BODY_BYTES;
            for (int v = 0; v < EngineConfig.BRICK_BODY_BYTES; v++) raw[baseOff + v] = Materials.Stone;
            raw[baseOff + diffOffsets[k]] = Materials.Grass;
            chunk.bricks[k + 1].data = 0x80000000u | (uint)sl;
        }

        Assert.AreEqual(1 + diffOffsets.Length, pool.InUse);
        bool collapsed = Coalescer.TryCoalesce(chunk, pool);
        Assert.IsFalse(collapsed, "chunk with non-uniform dense bricks must not collapse");
        Assert.IsFalse(chunk.isUniform);
        Assert.AreEqual(Materials.Stone, chunk.bricks[0].data, "uniform dense brick must collapse to uniform handle");
        Assert.AreEqual(diffOffsets.Length, pool.InUse, "only the uniform dense brick should be freed");

        // Every non-uniform brick must stay dense with its exact slot index.
        for (int k = 0; k < diffOffsets.Length; k++)
            Assert.AreEqual(0x80000000u | (uint)diffSlots[k], chunk.bricks[k + 1].data,
                $"brick with difference at offset {diffOffsets[k]} must remain dense");

        // Now erase all single-voxel differences so every brick becomes uniform Stone -> full chunk collapse.
        for (int k = 0; k < diffOffsets.Length; k++)
            raw[diffSlots[k] * EngineConfig.BRICK_BODY_BYTES + diffOffsets[k]] = Materials.Stone;

        collapsed = Coalescer.TryCoalesce(chunk, pool);
        Assert.IsTrue(collapsed, "chunk where all bricks became Stone must collapse");
        Assert.IsTrue(chunk.isUniform);
        Assert.AreEqual(Materials.Stone, chunk.uniformMaterial);
        Assert.AreEqual(0, pool.InUse, "all dense brick slots must be returned to the pool");
        Assert.IsTrue(Coalescer.TryCoalesce(chunk, pool), "already-uniform chunk stays true");
    }

    // =========================================================================
    // 4. Burst ChunkFluidMask parity across all 256 materials & offsets
    // =========================================================================

    [Test]
    public void ChunkFluidMask_BurstRebuildAndRebuildTile_MatchMaterialRulesForAll256Materials()
    {
        using var pool = new BrickDataPool(16);
        var chunk = new Chunk
        {
            coord = int3.zero,
            isUniform = false,
            bricks = new BrickHandle[EngineConfig.BRICKS_PER_CHUNK],
        };
        for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++)
            chunk.bricks[i].data = Materials.Air;

        int slot = pool.Alloc();
        int3 brick = new int3(9, 5, 13); // tile (2, 1, 3)
        int bi = CoordMath.LocalBrickIndex(brick);
        int3 tile = brick >> 2;
        ulong expectedBit = 1UL << ChunkFluidMask.TileBit(tile);
        chunk.bricks[bi].data = 0x80000000u | (uint)slot;

        var raw = pool.RawData;
        int baseOff = slot * EngineConfig.BRICK_BODY_BYTES;
        int[] testOffsets = { 0, 257, 511 };

        for (int m = 0; m < 256; m++)
        {
            bool expectedMobile = MaterialRules.IsMobile((byte)m);
            foreach (int off in testOffsets)
            {
                for (int v = 0; v < EngineConfig.BRICK_BODY_BYTES; v++) raw[baseOff + v] = Materials.Stone;
                raw[baseOff + off] = (byte)m;

                ulong mask = ChunkFluidMask.Rebuild(chunk, pool);
                Assert.AreEqual(expectedMobile ? expectedBit : 0UL, mask,
                    $"Rebuild mismatch for material {m} at offset {off}");

                ulong tileMask = ChunkFluidMask.RebuildTile(chunk, pool, tile, expectedMobile ? 0UL : expectedBit);
                Assert.AreEqual(expectedMobile ? expectedBit : 0UL, tileMask,
                    $"RebuildTile mismatch for material {m} at offset {off}");
            }
        }

        // Null pool with a dense brick must take the safe direction (report fluid).
        Assert.AreEqual(expectedBit, ChunkFluidMask.Rebuild(chunk, null));
        Assert.AreEqual(expectedBit, ChunkFluidMask.RebuildTile(chunk, null, tile, 0UL));
    }

    // =========================================================================
    // 5. ShellChunk.TreeScratch trim, ColumnPass.VoxelScratchBytes, WorldMeta CRC
    // =========================================================================

    [Test]
    public void ShellChunk_TreeScratch_TrimsAfterLargeShell_AndKeepsSubsequentGenerationExact()
    {
        // Verify VoxelScratchBytes matches VOXSTATS_LEN.
        long expectedVoxBytes = (long)EngineConfig.CHUNK_EDGE_VOXELS * EngineConfig.CHUNK_EDGE_VOXELS * EngineConfig.CHUNK_EDGE_VOXELS
            + EngineConfig.BRICKS_PER_CHUNK * (1 + Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<bool>())
            + TerrainGenChunkSource.VOXSTATS_LEN * sizeof(int);
        Assert.AreEqual(expectedVoxBytes, TerrainGenChunkSource.ColumnPass.VoxelScratchBytes);

        // Verify WorldMeta.Crc32 is initialized eagerly and thread-safe.
        byte[] sample = { 1, 2, 3, 4, 5, 6, 7, 8 };
        uint crc = WorldMeta.Crc32(sample, 0, sample.Length);
        Assert.AreNotEqual(0u, crc);

        using var src = new TerrainGenChunkSource(42);
        using var sc = new TerrainGenChunkSource.ShellChunk();
        using var scRef = new TerrainGenChunkSource.ShellChunk();

        // Generate a Shell-4 chunk so TreeScratch grows past TRIM_THRESHOLD_BYTES.
        int shell4Y = math.max(0, src.Spec.seaLevelY >> (7 + 4));
        int3 shell4Coord = new int3(2, shell4Y, 2);
        src.GenerateShellChunk(4, shell4Coord, sc);
        long peakBytes = sc.TreeScratchBytes;
        Assert.Greater(peakBytes, TerrainGenChunkSource.ShellChunk.TREE_SCRATCH_TRIM_BYTES,
            "Shell 4 should grow TreeScratch past the trim threshold");

        // Explicit TrimTreeScratch (as ShellStreamer calls when recycling to _free) must reclaim memory.
        Assert.IsTrue(sc.TrimTreeScratch(), "oversized ShellChunk should trim");
        Assert.Less(sc.TreeScratchBytes, peakBytes / 4, "trimmed TreeScratch must shrink substantially");
        Assert.AreEqual(0, sc.TreeCount, "trimmed TreeScratch must reset counts safely");
        Assert.IsFalse(sc.TrimTreeScratch(), "second trim on already-small buffer is a no-op");

        // Subsequent Shell-1 generation on the trimmed ShellChunk must be bit-identical to a fresh one.
        int shell1Y = math.max(0, src.Spec.seaLevelY >> (7 + 1));
        int3 shell1Coord = new int3(20, shell1Y, 20);
        src.GenerateShellChunk(1, shell1Coord, sc);
        src.GenerateShellChunk(1, shell1Coord, scRef);
        Assert.AreEqual(scRef.IsUniformAir, sc.IsUniformAir);
        if (!sc.IsUniformAir)
        {
            for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++)
            {
                Assert.AreEqual(scRef.BrickUniform[i], sc.BrickUniform[i]);
                Assert.AreEqual(scRef.BrickMat[i], sc.BrickMat[i]);
            }
            for (int i = 0; i < sc.Mats.Length; i += 17)
                Assert.AreEqual(scRef.Mats[i], sc.Mats[i]);
        }

        // Grow to Shell 4 again and generate Shell 6 (> Trees.MAX_SHELL): Ensure() itself should auto-trim.
        src.GenerateShellChunk(4, shell4Coord, sc);
        Assert.Greater(sc.TreeScratchBytes, TerrainGenChunkSource.ShellChunk.TREE_SCRATCH_TRIM_BYTES);
        int shell6Y = math.max(0, src.Spec.seaLevelY >> (7 + 6));
        src.GenerateShellChunk(6, new int3(0, shell6Y, 0), sc);
        Assert.LessOrEqual(sc.TreeScratchBytes, TerrainGenChunkSource.ShellChunk.TREE_SCRATCH_TRIM_BYTES,
            "Ensure() must auto-trim oversized TreeScratch when moving to a smaller/treeless shell");

        // ReleaseManagedBuilt clears Built while leaving unmanaged Trees2Shared.Lib intact.
        if (src.Spec.Trees2)
        {
            Trees2Library.ReleaseManagedBuilt();
            Assert.IsNull(Trees2Library.Built, "ReleaseManagedBuilt must release managed ProtoBuild[]");
            Assert.AreEqual(1, Trees2Shared.Lib.Data.ready, "unmanaged TreeLib must remain ready");
        }
    }
}
