// ==========================================
// Assets/CoreEngine/Tests/Wave5SunTorchFar270b6Tests.cs
//
// TASK 270b6: agy/improvements wave 5 (b806dcd), the reviewed subset. The sun cache's live-slot and fluid-box
// tests sit beside the cache's other state-machine tests (SunCacheGpuTests, "Task 270b6"). Here:
//   - FluidWriteCoalescer: every fluid write lands in a box of its own chunk / brick, collisions lose nothing
//   - TorchFloodPool: the notify early-outs (no torch, no torch box over the chunk) and the per-brick hook
//   - TorchFlood compact flat scratch: exact against LightFloodReference, no power-of-two padding (Gemini's test)
//   - FarField: residency upload skipped when unchanged, GpuBytes counts Resident (Gemini's test)
//   - FarField borrowed map planes: bit-identical to owned copies; disposing the far band leaves the source's
//     planes alive (Gemini's test; Nightly: it builds a world map, 25 s)
// ==========================================
using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using VoxelEngine.Memory;
using VoxelEngine.Rendering;
using VoxelEngine.Simulation;
using VoxelEngine.Streaming;
using VoxelEngine.WorldGen;

public class Wave5SunTorchFar270b6Tests
{
    // =====================================================================
    // FluidWriteCoalescer
    // =====================================================================

    [Test]
    public void FluidWriteCoalescer_EveryWriteInABoxOfItsChunkAndBrick_CollisionsLoseNothing()
    {
        var sun = new List<(int3 c, int3 lo, int3 hi)>();
        var torch = new List<(int3 lo, int3 hi)>();
        var co = new FluidWriteCoalescer { SunSink = (c, lo, hi) => sun.Add((c, lo, hi)), TorchSink = (lo, hi) => torch.Add((lo, hi)) };
        var rng = new System.Random(270);
        for (int apply = 0; apply < 3; apply++)
        {
            sun.Clear(); torch.Clear();
            co.Begin(true, true);
            var writes = new List<int3>();
            // 40 chunks (> 16 slots) and many bricks (> 64 slots): collisions are certain
            for (int i = 0; i < 3000; i++)
            {
                var v = new int3(rng.Next(-640, 640), rng.Next(-128, 256), rng.Next(-640, 640));
                if (i % 3 == 0 && writes.Count > 0) v = writes[rng.Next(writes.Count)] + new int3(rng.Next(-2, 3), 0, rng.Next(-2, 3));   // runs
                writes.Add(v);
                co.SunVoxel(v, v >> 7);
                co.TorchVoxel(v);
            }
            co.Flush();
            foreach (var (c, lo, hi) in sun)
            {
                Assert.IsTrue(math.all(lo >= c << 7) && math.all(hi <= (c << 7) + 128) && math.all(lo < hi), $"sun box {lo}..{hi} inside chunk {c}");
            }
            foreach (var (lo, hi) in torch) Assert.IsTrue((lo >> 3).Equals(hi >> 3) && math.all(lo <= hi), $"torch box {lo}..{hi} inside one brick");
            foreach (var v in writes)
            {
                bool inSun = false, inTorch = false;
                foreach (var (c, lo, hi) in sun) if (c.Equals(v >> 7) && math.all(v >= lo) && math.all(v < hi)) { inSun = true; break; }
                foreach (var (lo, hi) in torch) if (math.all(v >= lo) && math.all(v <= hi)) { inTorch = true; break; }
                Assert.IsTrue(inSun, $"write {v} reached the sun cache");
                Assert.IsTrue(inTorch, $"write {v} reached the torch flood");
            }
            Assert.Less(torch.Count, writes.Count, "coalesced: fewer torch calls than writes");
        }
        // an apply with no writes hands nothing on; a listener that is off is not fed
        sun.Clear(); torch.Clear();
        co.Begin(false, false);
        co.Flush();
        Assert.AreEqual(0, sun.Count + torch.Count);
        Assert.IsFalse(co.Sun); Assert.IsFalse(co.Torch);
    }

    // =====================================================================
    // TorchFloodPool notify early-outs
    // =====================================================================

    [Test]
    public void TorchFloodPool_Notify_OnlyWhereATorchBoxCoversTheChunk_BrickBoxSameAsVoxels()
    {
        bool prevEnabled = TorchFloodPool.Enabled;
        using var brickPool = new BrickDataPool(64);
        var store = new ChunkStore(brickPool, new ChunkHandleAllocator(8));
        store.InsertChunk(new Chunk { coord = int3.zero, isUniform = true, uniformMaterial = Materials.Air });
        try
        {
            TorchFloodPool.Shutdown();
            TorchFloodPool.Enabled = true;
            var pool = TorchFloodPool.Instance; pool.Gpu = false;
            Assert.IsFalse(TorchFloodPool.HasActiveTorches);
            TorchFloodPool.NotifyVoxelChanged(new int3(10, 10, 10));
            TorchFloodPool.NotifyBox(new int3(0, 0, 0), new int3(20, 20, 20));
            TorchFloodPool.NotifyBrickBox(new int3(8, 8, 8), new int3(9, 9, 9));
            Assert.IsFalse(pool.Busy, "no torch: nothing queued");

            pool.ResetAll(store);
            pool.SetTorches(new[] { (new int3(20, 20, 20), Materials.Torch) });
            pool.Flush();
            Assert.IsTrue(TorchFloodPool.HasActiveTorches);
            Assert.IsFalse(pool.Busy);
            var far = new int3(5 * 128 + 3, 3, 3);   // chunk (5, 0, 0): no torch box reaches it
            TorchFloodPool.NotifyVoxelChanged(far);
            TorchFloodPool.NotifyBox(far, far + 9);
            TorchFloodPool.NotifyBrickBox(far, far);
            Assert.IsFalse(pool.Busy, "outside every torch box: nothing queued");

            TorchFloodPool.NotifyBrickBox(new int3(24, 16, 16), new int3(25, 17, 16));
            Assert.IsTrue(pool.Busy, "inside the torch's box: queued");
            pool.Flush();
            int refl = pool.EditRefloods;
            Assert.Greater(refl, 0, "the brick box re-floods the torch it can change");
        }
        finally
        {
            TorchFloodPool.Enabled = prevEnabled;
            TorchFloodPool.Shutdown();
        }
    }

    // =====================================================================
    // TorchFlood compact flat scratch (Gemini's test)
    // =====================================================================

    [Test]
    public void TorchFlood_CompactFlatScratch_NoPadding_MatchesLightFloodReference()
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

        // a torch on a post, a low wall, a diagonal partition (splits 0.2 m cells -> escapes), a second torch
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

        // the scratch is sized to the box's brick count (was the next power of two cubed: 64^3 at db 33-34)
        uint seed = LightFloodReference.SeedForMaterial(Materials.Torch, 12f);
        LightFloodReference.TorchBox(t1, LightFloodReference.MaxChannel(seed), out int3 boxLo, out int3 boxDims);
        int3 db = boxDims >> 3;
        using (var scratch = new TorchFloodScratch())
        {
            TorchFloodBuild.Snapshot(store, boxLo, db, scratch);
            Assert.AreEqual(db.x * db.y * db.z, scratch.P, "the flat brick count");
            int s = 0; while ((1 << s) < math.cmax(db)) s++;
            Debug.Log($"[270b6] torch box db {db}: flat {scratch.P} bricks vs padded {1 << (3 * s)}; grid arrays {10L * scratch.P / 1024} KiB vs {10L * (1 << (3 * s)) / 1024} KiB");
            Assert.LessOrEqual(scratch.P, 1 << (3 * s));
        }

        using var flood = new TorchFloodPool(store, 12f, false) { MirrorTwin = true };
        flood.SetTorches(new[] { (t1, Materials.Torch), (t2, Materials.TorchBlue) });
        flood.Flush();
        Assert.IsNull(flood.VerifyMirror(), "mirror twin matches the CPU union");
        using var oracle = new LightFloodReference(store);
        oracle.AddTorch(t1, LightFloodReference.SeedForMaterial(Materials.Torch, 12f));
        oracle.AddTorch(t2, LightFloodReference.SeedForMaterial(Materials.TorchBlue, 12f));
        string diff = TorchFloodPool.Diff(flood.Current, TorchFloodPool.Encode(oracle, store));
        Assert.IsNull(diff, $"the flat scratch floods exactly as the reference: {diff}");
        Assert.Greater(flood.AirBricks + flood.MixedBricks, 0);
        Assert.Greater(flood.Escapes, 0, "the diagonal partition exercised the escape encoding");
    }

    // =====================================================================
    // FarField
    // =====================================================================

    [Test]
    public void FarField_UpdateResidency_SkipsUnchangedUpload_GpuBytesCountsResident()
    {
        using var pool = new BrickDataPool(256);
        var store = new ChunkStore(pool, new ChunkHandleAllocator(64));
        using var far = new FarField(new WorldMetaData { seed = 42, sizeClass = 1 }, new Vector3(128f, 60f, 128f));
        long baseBytes = (long)FarField.LEVELS * (FarField.LEVEL_TEXELS + FarField.MIP_TEXELS_PER_LEVEL) * 4 + (long)FarField.STRIP_MAX * FarField.EDGE * 4;
        Assert.AreEqual(baseBytes + (far.RiverFlow != null ? (long)far.RiverFlow.count * 4 : 0L) + (long)far.Resident.count * 4, far.GpuBytes);

        far.UpdateResidency(store, int3.zero, new int3(4, 1, 4));
        Assert.AreEqual(1L, far.ResidencyUploads, "the first call uploads");
        Assert.AreEqual(0u, far.ResidentWord(0));
        for (int i = 0; i < 4; i++) far.UpdateResidency(store, int3.zero, new int3(4, 1, 4));
        Assert.AreEqual(1L, far.ResidencyUploads, "an unchanged bitmap is not uploaded again");

        store.InsertChunk(new Chunk { coord = new int3(1, 0, 1), isUniform = true, uniformMaterial = Materials.Stone });
        far.UpdateResidency(store, int3.zero, new int3(4, 1, 4));
        Assert.AreEqual(2L, far.ResidencyUploads, "an admitted chunk uploads");
        Assert.AreNotEqual(0u, far.ResidentWord(0));
        far.UpdateResidency(store, int3.zero, new int3(4, 1, 4));
        Assert.AreEqual(2L, far.ResidencyUploads);

        store.EvictChunk(new int3(1, 0, 1));
        far.UpdateResidency(store, int3.zero, new int3(4, 1, 4));
        Assert.AreEqual(3L, far.ResidencyUploads, "an evicted chunk uploads");
        Assert.AreEqual(0u, far.ResidentWord(0));

        // a different window size with the same (empty) bits still uploads: the buffer's length changed
        far.UpdateResidency(store, int3.zero, new int3(8, 1, 8));
        Assert.AreEqual(4L, far.ResidencyUploads);
    }

    [Test, Category("Slow"), Category("Nightly")]   // 25 s (a world map build): task 263's nightly tier
    public void FarField_BorrowedMapPlanes_BitIdentical_SourceKeepsThem()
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
            Assert.IsFalse(borrowed.OwnsMapPlanes, "with its chunk source the far band borrows the planes");
            Assert.IsTrue(owned.OwnsMapPlanes, "without it, it copies them as before");
            Assert.AreEqual(owned.Shadow.Length, borrowed.Shadow.Length);
            int diff = 0;
            for (int i = 0; i < owned.Shadow.Length; i++) if (owned.Shadow[i] != borrowed.Shadow[i]) diff++;
            Assert.AreEqual(0, diff, "borrowed planes give the owned planes' texels, every one");

            borrowed.Dispose(); borrowed = null;
            Assert.IsTrue(src.MapHeightPlane.IsCreated && src.MapRoughPlane.IsCreated && src.MapWaterPlane.IsCreated &&
                          src.MapWaterClassPlane.IsCreated && src.MapFlowDirPlane.IsCreated && src.MapRouteMaskPlane.IsCreated &&
                          src.MapShoreFieldPlane.IsCreated && src.MapLandSigPlane.IsCreated && src.MapTownPlane.IsCreated &&
                          src.MapPocketPlane.IsCreated && src.GenToEngineTable.IsCreated,
                          "disposing the far band leaves the source's planes alive");
            long planes = src.MapHeightPlane.Length * 4L + src.MapRoughPlane.Length * 4L + src.MapWaterPlane.Length * 4L + src.MapWaterClassPlane.Length
                        + src.MapFlowDirPlane.Length * 2L + src.MapRouteMaskPlane.Length + src.MapShoreFieldPlane.Length * 2L + src.MapLandSigPlane.Length
                        + src.MapTownPlane.Length * 4L + src.MapPocketPlane.Length * 4L + 256;
            Debug.Log($"[270b6] far band borrows {planes / 1048576.0:F2} MiB of map planes (was a second copy)");
        }
        finally { borrowed?.Dispose(); owned?.Dispose(); }
    }
}
