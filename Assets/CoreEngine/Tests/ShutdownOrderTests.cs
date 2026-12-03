// Assets/CoreEngine/Tests/ShutdownOrderTests.cs
//
// Task 270b1: Dispose joins every worker BEFORE it frees what the workers read.
//
// The old code freed the sampler tables / TerrainGen source first and then waited
// at most 100 ms (200 ms in the cascades), so a worker mid-chunk read freed native
// memory while the player quit. A real worker's timing is not repeatable, so each
// test adds ONE worker that is certainly still busy when Dispose runs: it sleeps
// past the old timeout, generates a chunk as a real worker does, and records whether
// the memory Dispose frees was still there.
using System;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using VoxelEngine.Memory;
using VoxelEngine.Mirror;
using VoxelEngine.Streaming;
using VoxelEngine.WorldGen;

public class ShutdownOrderTests
{
    private const BindingFlags PRIV = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int BUSY_MS = 500;

    private static T Field<T>(object o, string name)
    {
        var f = o.GetType().GetField(name, PRIV);
        Assert.IsNotNull(f, $"{o.GetType().Name}.{name} was renamed: update this test");
        return (T)f.GetValue(o);
    }

    private static void SetField(object o, string name, object v) => o.GetType().GetField(name, PRIV).SetValue(o, v);

    [Test, Timeout(60000)]
    public void StreamManagerDispose_WaitsForABusyWorker_BeforeFreeingWhatItReads()
    {
        var meta = new WorldMetaData { seed = 42, sizeClass = 0 };
        var pool = new BrickDataPool(400000, rangeAware: true);
        var alloc = new ChunkHandleAllocator(1024);
        var store = new ChunkStore(pool, alloc);
        var mirror = new int3(EngineConfig.WINDOW_CHUNKS_XZ, EngineConfig.MIRROR_CHUNKS_Y, EngineConfig.WINDOW_CHUNKS_XZ);
        var clip = new TerrainClipmap(mirror, pool.Capacity);
        var cascades = new LODCascadeManager(mirror, tier => EngineConfig.CascadeTierPoolCap(tier));
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shutdown_order_deltas");
        var workPool = new BrickDataPool(EngineConfig.BRICKS_PER_CHUNK);
        StreamManager sm = null;
        Thread busy = null;
        try
        {
            sm = new StreamManager(store, pool, alloc, clip, cascades, meta, dir, 2);
            var gen = typeof(StreamManager).GetMethod("GenerateBaseline", PRIV);
            Assert.IsNotNull(gen, "StreamManager.GenerateBaseline was renamed: update this test");

            Exception error = null;
            bool done = false, alive = false;
            var bag = (System.Collections.IEnumerable)typeof(StreamManager).GetField("_scratchPool", PRIV).GetValue(sm);
            BrickDataPool scratch = null;
            foreach (object ctx in bag) { scratch = (BrickDataPool)ctx.GetType().GetField("pool").GetValue(ctx); break; }
            Assert.IsNotNull(scratch);
            var self = sm;
            var workAlloc = new ChunkHandleAllocator(2);
            busy = new Thread(() =>
            {
                try
                {
                    Thread.Sleep(BUSY_MS);
                    var args = new object[gen.GetParameters().Length];
                    args[0] = int3.zero; args[1] = new Chunk(); args[2] = workAlloc; args[3] = workPool;
                    gen.Invoke(self, args);
                    alive = scratch.RawData.IsCreated;
                }
                catch (Exception e) { error = (e as TargetInvocationException)?.InnerException ?? e; }
                done = true;
            }) { IsBackground = true };

            var threads = Field<Thread[]>(sm, "_workerThreads");
            var more = new Thread[threads.Length + 1];
            threads.CopyTo(more, 0);
            more[threads.Length] = busy;
            SetField(sm, "_workerThreads", more);
            busy.Start();
            sm.Dispose();
            bool doneAtReturn = done;
            busy.Join();
            Assert.IsNull(error, $"the busy worker failed: {error}");
            Assert.IsTrue(alive, "Dispose freed a scratch pool while a worker was still running");
            Assert.IsFalse(scratch.RawData.IsCreated, "the scratch pools are freed afterwards");
            Assert.IsTrue(doneAtReturn, "Dispose returned while a worker was still running");
            foreach (var t in threads) Assert.IsFalse(t.IsAlive, $"{t.Name} outlived Dispose");
            Assert.DoesNotThrow(() => sm.Dispose(), "a second Dispose must be a no-op");
        }
        finally
        {
            busy?.Join();
            try { sm?.Dispose(); } catch (ObjectDisposedException) { }   // a failed assertion above must be the reported one
            workPool.Dispose();
            cascades.Dispose(); clip.Dispose(); pool.Dispose();
            try { if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true); } catch { }
        }
    }

    [Test, Timeout(60000)]
    public void StreamManagerDispose_FreesEveryScratchPool_QueuedInFlightAndLanded()
    {
        var meta = new WorldMetaData { seed = 42, sizeClass = 0 };
        var pool = new BrickDataPool(400000, rangeAware: true);
        var alloc = new ChunkHandleAllocator(1024);
        var store = new ChunkStore(pool, alloc);
        var mirror = new int3(EngineConfig.WINDOW_CHUNKS_XZ, EngineConfig.MIRROR_CHUNKS_Y, EngineConfig.WINDOW_CHUNKS_XZ);
        var clip = new TerrainClipmap(mirror, pool.Capacity);
        var cascades = new LODCascadeManager(mirror, tier => EngineConfig.CascadeTierPoolCap(tier));
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "shutdown_scratch_deltas");
        StreamManager sm = null;
        try
        {
            sm = new StreamManager(store, pool, alloc, clip, cascades, meta, dir, 2);
            // Every scratch pool, read while they all still sit in the bag.
            var bag = (System.Collections.IEnumerable)typeof(StreamManager).GetField("_scratchPool", PRIV).GetValue(sm);
            var pools = new System.Collections.Generic.List<BrickDataPool>();
            foreach (object ctx in bag) pools.Add((BrickDataPool)ctx.GetType().GetField("pool").GetValue(ctx));
            Assert.Greater(pools.Count, 0);

            sm.Update(new Vector3(0f, 10f, 0f));       // the scratches are now queued, in flight or landed
            Assert.Greater(sm.InFlightLoads + sm.PendingLoads, 0, "nothing was dispatched: this test proves nothing");
            sm.Dispose();
            int leaked = 0;
            foreach (var p in pools) if (p.RawData.IsCreated) { leaked++; p.Dispose(); }
            Assert.AreEqual(0, leaked, $"scratch pools never freed (of {pools.Count})");
        }
        finally
        {
            try { sm?.Dispose(); } catch (ObjectDisposedException) { }   // a failed assertion above must be the reported one
            cascades.Dispose(); clip.Dispose(); pool.Dispose();
            try { if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true); } catch { }
        }
    }

    [Test, Timeout(60000)]
    public void CascadeDispose_WaitsForABusyRebuild_BeforeFreeingItsContexts()
    {
        var pool = new BrickDataPool(20000, rangeAware: true);
        var alloc = new ChunkHandleAllocator(8);
        var store = new ChunkStore(pool, alloc, new int3(4, 4, 4));
        var c = new int3(1, 0, 1);
        store.InsertChunk(new Chunk { coord = c, isUniform = true, uniformMaterial = Materials.Air });
        store.SetVoxel(new int3(130, 5, 130), Materials.Stone);
        bool saved = LODCascadeManager.AsyncRebuildEnabled;
        LODCascadeManager m = null;
        Thread busy = null;
        try
        {
            LODCascadeManager.AsyncRebuildEnabled = true;
            m = new LODCascadeManager(new int3(4, 4, 4), t => 20000);
            m.MarkDirty(c);
            m.UploadDirty(store, pool);                 // starts the rebuild thread
            var real = Field<Thread>(m, "_asyncThread");
            Assert.IsNotNull(real, "the async path never started");
            var contexts = Field<System.Collections.IList>(m, "_allContexts");
            var ctxPool = (BrickDataPool)contexts[0].GetType().GetField("pool").GetValue(contexts[0]);

            bool alive = false, done = false;
            busy = new Thread(() =>
            {
                real.Join();
                Thread.Sleep(BUSY_MS);
                alive = ctxPool.RawData.IsCreated;
                done = true;
            }) { IsBackground = true };
            SetField(m, "_asyncThread", busy);
            busy.Start();

            m.Dispose();
            bool doneAtReturn = done;
            busy.Join();
            Assert.IsTrue(alive, "Dispose freed a context's brick pool while the rebuild thread still used it");
            Assert.IsTrue(doneAtReturn, "Dispose returned while the rebuild thread was still running");
            Assert.IsFalse(ctxPool.RawData.IsCreated, "the contexts are freed afterwards");
            m = null;
        }
        finally
        {
            LODCascadeManager.AsyncRebuildEnabled = saved;
            busy?.Join();
            try { m?.Dispose(); } catch (ObjectDisposedException) { }
            pool.Dispose();
        }
    }
}
