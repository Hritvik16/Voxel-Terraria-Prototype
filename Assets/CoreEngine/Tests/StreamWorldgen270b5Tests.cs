// Assets/CoreEngine/Tests/StreamWorldgen270b5Tests.cs
//
// Task 270b5: the pieces of agy/improvements wave 4 (88d9fa4) taken into the
// engine, minus the valve hysteresis (not taken: it breaks 8.15's NEAR 128 m).
// Tests 2-5 are Gemini's (Wave4ImprovementsTests), kept where they assert
// something real; 1 and 7 are new.
//   1. ChunkStore's compact resident list (wave 1): consistent across insert /
//      re-insert / evict / resize, and an evict inside a foreach fails LOUDLY.
//   2. Failed delta save: the chunk stays Resident + deltaDirty (no §4.4 throw,
//      no record stranded in Saving), and the retry saves and evicts.
//   3. Burst Coalescer = the byte loop it replaced, across word boundaries.
//   4. Burst ChunkFluidMask = MaterialRules.IsMobile for all 256 materials.
//   5. Shell tree scratch trims and the next shell is byte-identical.
//   7. Trees2Library.ReleaseManagedBuilt keeps the unmanaged library.
// (6 was Trees2's pre-filter, NOT taken: in today's world the blend reach,
// 2.26, exceeds every column's `border`, max 1.53 over the whole map, so it
// could never reject -- Logs/overnight/270b5/prefilter_band.txt.)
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

public class StreamWorldgen270b5Tests
{
    private static void Settle(StreamManager sm, Vector3 cam)
    {
        var clk = System.Diagnostics.Stopwatch.StartNew();
        do { sm.Update(cam); sm.WaitForIdle(); }
        while ((sm.LoadDeficit() > 0 || sm.PendingLoads > 0 || sm.InFlightLoads > 0) && clk.Elapsed.TotalSeconds < 60);
        for (int i = 0; i < 2; i++) { sm.Update(cam); sm.WaitForIdle(); }
    }

    // =========================================================================
    // 1. Compact resident list
    // =========================================================================

    [Test]
    public void ResidentList_StaysConsistent_AcrossInsertReinsertEvictAndResize()
    {
        var pool = new BrickDataPool(100);
        var alloc = new ChunkHandleAllocator(10);
        try
        {
            var store = new ChunkStore(pool, alloc, new int3(4, 2, 4));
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

            var replacement = new Chunk { coord = coords[2], isUniform = true, uniformMaterial = Materials.Sand };
            store.InsertChunk(replacement);
            AssertResidentMatches(store, expected, "after same-coord re-insert");
            bool found = false;
            foreach (Chunk ch in store.ResidentChunks())
                if (ch.coord.Equals(coords[2])) found = ReferenceEquals(ch, replacement);
            Assert.IsTrue(found, "re-insert must replace the list entry");

            Assert.AreEqual(0, store.EvictChunk(new int3(99, 0, 99)));
            AssertResidentMatches(store, expected, "after evicting an absent coord");

            foreach (int idx in new[] { 0, 3, 7, 1, 5, 2, 6, 4 })   // first, middle, last: every swap-remove branch
            {
                store.EvictChunk(coords[idx]);
                expected.Remove(coords[idx]);
                AssertResidentMatches(store, expected, $"after evicting {coords[idx]}");
            }

            store.ConfigureWindow(new int3(2, 2, 2));
            var c0 = new int3(0, 0, 0); var c1 = new int3(1, 1, 1);
            store.InsertChunk(new Chunk { coord = c0, isUniform = true, uniformMaterial = Materials.Air });
            store.InsertChunk(new Chunk { coord = c1, isUniform = true, uniformMaterial = Materials.Air });
            expected.Add(c0); expected.Add(c1);
            AssertResidentMatches(store, expected, "after ConfigureWindow + inserts");

            // The live list: evicting inside a foreach must throw, never skip silently.
            Assert.Throws<System.InvalidOperationException>(() =>
            {
                foreach (Chunk ch in store.ResidentChunks()) store.EvictChunk(ch.coord);
            }, "an evict inside a foreach over ResidentChunks() must fail loudly (copy the coords first)");
        }
        finally { pool.Dispose(); }
    }

    private static void AssertResidentMatches(ChunkStore store, HashSet<int3> expected, string phase)
    {
        Assert.AreEqual(expected.Count, store.ResidentCount, $"{phase}: ResidentCount");
        Assert.AreEqual(expected.Count, store.ResidentChunks().Count, $"{phase}: list count");
        var seen = new HashSet<int3>();
        foreach (Chunk ch in store.ResidentChunks())
        {
            Assert.IsNotNull(ch, $"{phase}: null chunk");
            Assert.IsTrue(seen.Add(ch.coord), $"{phase}: duplicate {ch.coord}");
            Assert.IsTrue(expected.Contains(ch.coord), $"{phase}: unexpected {ch.coord}");
            Assert.AreSame(ch, store.GetChunk(ch.coord), $"{phase}: list disagrees with GetChunk");
        }
        Assert.AreEqual(expected.Count, seen.Count, $"{phase}: enumerated count");
    }

    // =========================================================================
    // 2. Failed delta save (Gemini's test; the expected end state is the same)
    // =========================================================================

    [Test]
    public void FailedSaveDelta_StaysResidentAndDirty_ThenRetriesCleanly()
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
        string deltas = Path.Combine(Path.GetTempPath(), "t270b5_failed_save_delta_test");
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

            int3 editVoxel = target * EngineConfig.CHUNK_EDGE_VOXELS + new int3(10, 10, 10);
            byte editedMat = store.GetVoxel(editVoxel) == Materials.Stone ? Materials.MossyStone : Materials.Stone;
            store.SetVoxel(editVoxel, editedMat);
            Assert.IsTrue(store.GetChunk(target).deltaDirty);

            // A directory at `<delta>.tmp` makes DeltaCodec.WriteAtomic fail deterministically.
            string deltaPath = DeltaCodec.PathFor(deltas, target);
            blockingTmpDir = deltaPath + ".tmp";
            Directory.CreateDirectory(blockingTmpDir);
            LogAssert.Expect(LogType.Error, new Regex(@"\[StreamManager\] Delta save failed"));

            Vector3 farCam = camPos + new Vector3(12.8f * (LOAD_RADIUS + EngineConfig.HYSTERESIS_RING_CHUNKS + 4), 0f, 0f);
            Assert.DoesNotThrow(() => sm.Update(farCam), "a failed save must not throw out of Update (§4.4 Saving -> Unloaded without the rename)");

            Assert.GreaterOrEqual(sm.DeltaSaveFailuresTotal, 1, "save failure must be counted");
            Assert.IsTrue(store.IsResident(target), "failed-save chunk must stay resident (edits not lost)");
            Assert.IsTrue(store.GetChunk(target).deltaDirty, "deltaDirty must stay set for the retry");
            var rec = sm.GetRecord(target);
            Assert.IsNotNull(rec);
            Assert.AreEqual(ChunkState.Resident, rec.state, "record must stay Resident, never strand in Saving");
            Assert.IsTrue(sm.EvictionDeferred, "the out-of-range failed save must wait for a retry");
            Assert.AreEqual(editedMat, store.GetVoxel(editVoxel), "in-memory edit intact");

            Directory.Delete(blockingTmpDir, true);
            blockingTmpDir = null;
            int savedBefore = sm.ChunksSavedTotal;
            sm.Update(farCam);

            Assert.IsFalse(store.IsResident(target), "chunk evicts once the save succeeds");
            Assert.GreaterOrEqual(sm.ChunksSavedTotal, savedBefore + 1, "the retry saves the delta");
            Assert.IsTrue(File.Exists(deltaPath), "delta on disk after the retry");
            Assert.AreEqual(0, sm.ScratchExhaustionWarnings, "no scratch leak report on save recovery");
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
    // 3. Burst Coalescer parity (Gemini's)
    // =========================================================================

    [Test]
    public void Coalescer_Burst_MatchesReferenceAcrossWordAndByteBoundaries()
    {
        using var pool = new BrickDataPool(64);
        var chunk = new Chunk { coord = int3.zero, isUniform = false, bricks = new BrickHandle[EngineConfig.BRICKS_PER_CHUNK] };
        for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++) chunk.bricks[i].data = Materials.Stone;

        int slotUniform = pool.Alloc();
        var raw = pool.RawData;
        for (int v = 0; v < EngineConfig.BRICK_BODY_BYTES; v++) raw[slotUniform * EngineConfig.BRICK_BODY_BYTES + v] = Materials.Stone;
        chunk.bricks[0].data = 0x80000000u | (uint)slotUniform;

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
        Assert.IsFalse(Coalescer.TryCoalesce(chunk, pool), "non-uniform dense bricks: no collapse");
        Assert.IsFalse(chunk.isUniform);
        Assert.AreEqual(Materials.Stone, chunk.bricks[0].data, "the uniform dense brick collapses to a uniform handle");
        Assert.AreEqual(diffOffsets.Length, pool.InUse, "only the uniform dense brick is freed");
        for (int k = 0; k < diffOffsets.Length; k++)
            Assert.AreEqual(0x80000000u | (uint)diffSlots[k], chunk.bricks[k + 1].data, $"offset {diffOffsets[k]} must stay dense");

        for (int k = 0; k < diffOffsets.Length; k++) raw[diffSlots[k] * EngineConfig.BRICK_BODY_BYTES + diffOffsets[k]] = Materials.Stone;
        Assert.IsTrue(Coalescer.TryCoalesce(chunk, pool), "all Stone: the chunk collapses");
        Assert.IsTrue(chunk.isUniform);
        Assert.AreEqual(Materials.Stone, chunk.uniformMaterial);
        Assert.AreEqual(0, pool.InUse, "every dense slot returned");
        Assert.IsTrue(Coalescer.TryCoalesce(chunk, pool), "already uniform stays true");
    }

    // =========================================================================
    // 4. Burst ChunkFluidMask parity (Gemini's)
    // =========================================================================

    [Test]
    public void ChunkFluidMask_Burst_MatchesMaterialRulesForAll256Materials()
    {
        using var pool = new BrickDataPool(16);
        var chunk = new Chunk { coord = int3.zero, isUniform = false, bricks = new BrickHandle[EngineConfig.BRICKS_PER_CHUNK] };
        for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++) chunk.bricks[i].data = Materials.Air;

        int slot = pool.Alloc();
        int3 brick = new int3(9, 5, 13);   // tile (2, 1, 3)
        int3 tile = brick >> 2;
        ulong expectedBit = 1UL << ChunkFluidMask.TileBit(tile);
        chunk.bricks[CoordMath.LocalBrickIndex(brick)].data = 0x80000000u | (uint)slot;

        var raw = pool.RawData;
        int baseOff = slot * EngineConfig.BRICK_BODY_BYTES;
        for (int m = 0; m < 256; m++)
        {
            bool mobile = MaterialRules.IsMobile((byte)m);
            foreach (int off in new[] { 0, 257, 511 })
            {
                for (int v = 0; v < EngineConfig.BRICK_BODY_BYTES; v++) raw[baseOff + v] = Materials.Stone;
                raw[baseOff + off] = (byte)m;
                Assert.AreEqual(mobile ? expectedBit : 0UL, ChunkFluidMask.Rebuild(chunk, pool), $"Rebuild, material {m} at {off}");
                Assert.AreEqual(mobile ? expectedBit : 0UL, ChunkFluidMask.RebuildTile(chunk, pool, tile, mobile ? 0UL : expectedBit),
                                $"RebuildTile, material {m} at {off}");
            }
            // The same material as a UNIFORM brick handle.
            chunk.bricks[CoordMath.LocalBrickIndex(brick)].data = (uint)m;
            Assert.AreEqual(mobile ? expectedBit : 0UL, ChunkFluidMask.Rebuild(chunk, pool), $"uniform brick, material {m}");
            chunk.bricks[CoordMath.LocalBrickIndex(brick)].data = 0x80000000u | (uint)slot;
        }
        // No pool + a dense brick: the safe direction (report fluid).
        Assert.AreEqual(expectedBit, ChunkFluidMask.Rebuild(chunk, null));
        Assert.AreEqual(expectedBit, ChunkFluidMask.RebuildTile(chunk, null, tile, 0UL));
    }

    // =========================================================================
    // 5. Shell tree scratch trim (Gemini's, minus the ReleaseManagedBuilt part: see 7)
    // =========================================================================

    [Test]
    [Category("Slow")]
    public void ShellChunk_TreeScratch_TrimsAfterLargeShell_AndNextShellIsExact()
    {
        long expectedVoxBytes = (long)EngineConfig.CHUNK_EDGE_VOXELS * EngineConfig.CHUNK_EDGE_VOXELS * EngineConfig.CHUNK_EDGE_VOXELS
            + EngineConfig.BRICKS_PER_CHUNK * (1 + Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<bool>())
            + TerrainGenChunkSource.VOXSTATS_LEN * sizeof(int);
        Assert.AreEqual(expectedVoxBytes, TerrainGenChunkSource.ColumnPass.VoxelScratchBytes, "VoxelScratchBytes counts all VOXSTATS_LEN ints");

        byte[] sample = { 1, 2, 3, 4, 5, 6, 7, 8 };
        Assert.AreEqual(0x3FCA88C5u, WorldMeta.Crc32(sample, 0, sample.Length), "CRC32 (reflected 0xEDB88320) of 1..8, table built in the static constructor");

        using var src = new TerrainGenChunkSource(42);
        using var sc = new TerrainGenChunkSource.ShellChunk();
        using var scRef = new TerrainGenChunkSource.ShellChunk();

        int shell4Y = math.max(0, src.Spec.seaLevelY >> (7 + 4));
        int3 shell4Coord = new int3(2, shell4Y, 2);
        src.GenerateShellChunk(4, shell4Coord, sc);
        long peakBytes = sc.TreeScratchBytes;
        Assert.Greater(peakBytes, TerrainGenChunkSource.ShellChunk.TREE_SCRATCH_TRIM_BYTES, "shell 4 grows the tree scratch past the trim line");

        Assert.IsTrue(sc.TrimTreeScratch(), "an oversized ShellChunk trims");
        Assert.Less(sc.TreeScratchBytes, peakBytes / 4, "trimmed substantially");
        Assert.AreEqual(0, sc.TreeCount, "counts reset");
        Assert.IsFalse(sc.TrimTreeScratch(), "a second trim is a no-op");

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
            for (int i = 0; i < sc.Mats.Length; i++)
                if (scRef.Mats[i] != sc.Mats[i]) Assert.Fail($"shell 1 voxel {i} differs after the trim");
        }

        src.GenerateShellChunk(4, shell4Coord, sc);
        Assert.Greater(sc.TreeScratchBytes, TerrainGenChunkSource.ShellChunk.TREE_SCRATCH_TRIM_BYTES);
        int shell6Y = math.max(0, src.Spec.seaLevelY >> (7 + 6));
        src.GenerateShellChunk(6, new int3(0, shell6Y, 0), sc);
        Assert.LessOrEqual(sc.TreeScratchBytes, TerrainGenChunkSource.ShellChunk.TREE_SCRATCH_TRIM_BYTES,
            "Ensure() trims an oversized scratch when the next shell needs at most half");
    }

    // =========================================================================
    // 7. Trees2Library.ReleaseManagedBuilt
    // =========================================================================

    [Test]
    public void Trees2Library_ReleaseManagedBuilt_KeepsTheUnmanagedLibrary()
    {
        Trees2Library.Acquire();
        try
        {
            Assert.AreEqual(1, Trees2Shared.Lib.Data.ready, "library ready");
            long bytes = Trees2Library.Bytes;
            Trees2Library.ReleaseManagedBuilt();
            Assert.IsNull(Trees2Library.Built, "the managed ProtoBuild[] copies are released");
            Assert.AreEqual(1, Trees2Shared.Lib.Data.ready, "the unmanaged library stays ready");
            Assert.AreEqual(bytes, Trees2Library.Bytes, "library bytes unchanged");
        }
        finally
        {
            Trees2Library.Release();
            // Another holder (a shared source) keeps the library: rebuild it so `Built` is back for
            // the tests that read it (Trees2Tests). Toggling the crown-core mode rebuilds in place.
            if (Trees2Shared.Lib.Data.ready != 0 && Trees2Library.Built == null)
            {
                byte mode = Trees2Library.CoreMode;
                Trees2Library.SetCoreMode((byte)(mode == 0 ? 1 : 0));
                Trees2Library.SetCoreMode(mode);
            }
        }
    }
}
