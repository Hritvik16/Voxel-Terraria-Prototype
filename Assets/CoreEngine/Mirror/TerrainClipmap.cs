// ==========================================
// Assets/CoreEngine/Mirror/TerrainClipmap.cs
//
// PHASE 4 REVISION. Two changes, one of them a layout change to a GPU buffer.
//
// ---------------------------------------------------------------------------
// 1. GPU CLIPMAP IS NOW CHUNK-MAJOR (was brick-linear). THIS IS THE ONE
//    STRUCTURAL CHANGE IN THIS PHASE AND IT NEEDS REVIEWING AS SUCH.
// ---------------------------------------------------------------------------
// §3.7 requires that a boundary crossing rewrite "only the newly-entered slab
// of brick entries ... not the whole grid", capped by
// MAX_CLIPMAP_UPLOAD_BYTES_PER_FRAME (§0.2). With the old brick-linear index
//     flat = x + dimX*(y + dimY*z)
// that is not achievable, and the arithmetic is worth writing down because it
// is the entire justification for touching a frozen-ish buffer layout:
//
//   A chunk owns bricks spanning 16 in x, 16 in y, 16 in z. Under a linear
//   index with x fastest, its only CONTIGUOUS runs are 16 entries (64 bytes)
//   long, one per (y,z) pair -- 256 disjoint runs per chunk. An X-slab
//   crossing dirties 64 chunks => ~16,000 scattered SetData ranges per frame.
//   Call overhead alone puts that in the tens of ms, and the spec's own
//   ~8 MB/frame figure assumed the slab was contiguous, which it never was.
//
// Chunk-major makes each chunk exactly one contiguous 16 KB run:
//     flat = chunkSlot * 4096 + localBrickIndex
//     chunkSlot      = wrappedChunk.x + dimsChunks.x*(wrappedChunk.y + dimsChunks.y*wrappedChunk.z)
//     localBrickIndex= CoordMath.LocalBrickIndex(brickCoord & 15)   (C.1, unchanged)
// so one chunk = ONE SetData, and a 64-chunk slab = 64 calls / 1.0 MB, under
// the §0.2 cap in a single frame. It is also strictly better for traversal
// locality: a ray inside a chunk now walks one 16 KB region instead of
// striding across a 33 MB buffer.
//
// CALLERS THAT MUST MATCH THIS LAYOUT (all updated in this drop):
//   - Raymarch.compute            ReadClipmap
//   - RaymarchStripped.compute    ReadClipmap
//   - RaymarchMemoryProbe.compute ReadClipmap
//   - ClipmapValidator            (byte-compares CPU vs GPU -- would fail loudly)
// The AIR-MIP pyramid is deliberately NOT affected: it is built from
// _clipmapLocal, which stays brick-linear on the CPU. AirMip.cs,
// AirMip.Packed.cs, AirMipValidator and all their tests are untouched.
//
// ---------------------------------------------------------------------------
// 2. UPLOADS ARE INCREMENTAL AND BUDGETED
// ---------------------------------------------------------------------------
// Phase 3 re-uploaded the ENTIRE brick pool (BrickDataBuffer.SetData(RawData)
// = 384 MB) and the ENTIRE clipmap on every dirty flush -- ~920 MB per flush
// including cascades, measured at 446 ms + 3,033 ms in PHASE_3_COMPLETION.md
// §4. Under streaming that fires ~5x/second. Now:
//   - clipmap: one contiguous 16 KB write per dirty chunk
//   - brick bodies: only the pool slots the dirty chunks actually reference,
//     sorted and coalesced into runs (freshly generated chunks allocate
//     consecutive slots, so this is typically a handful of runs)
//   - air-mip: packed pyramid only (~0.16 MB at WINDOW_CHUNKS_Y=2). The legacy
//     four-buffer form is now uploaded ONLY when UseLegacyAirMipUpload is set,
//     because its level-1 buffer alone is 4.2 MB -- over the §0.2 cap by
//     itself, for a path whose certified default is off.
//
// §3.7's "missing invariant" (8.4) is honoured: chunks within
// UPLOAD_EXEMPT_RADIUS_CHUNKS of the camera, or freshly edited, upload THIS
// FRAME unconditionally, exempt from the byte cap. Only prefetched chunks
// ahead of the player are subject to the spread.
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using VoxelEngine.Memory;

public partial class TerrainClipmap : IDisposable, IChunkDirtySink
{
    public static TerrainClipmap Active { get; private set; }

    public GraphicsBuffer ClipmapBuffer { get; private set; }
    public GraphicsBuffer BrickDataBuffer { get; private set; }

    private readonly int3 _windowDimsChunks;
    private readonly int3 _windowDimsBricks;
    private readonly int3 _brickMask;
    private readonly int3 _chunkMask;
    private readonly uint[] _clipmapLocal;      // brick-linear, CPU only, feeds AirMip
    private readonly uint[] _chunkStaging = new uint[EngineConfig.BRICKS_PER_CHUNK];

    private readonly HashSet<int3> _dirtyChunks = new HashSet<int3>();

    // --- Out-of-box skips (task 32). A RESIDENT dirty chunk outside the
    // current mirror box is not uploaded: its toroidal slot belongs to the
    // in-box chunk it aliases. It is parked here instead of forgotten, so that
    // if the box comes back to it BEFORE it is evicted it is re-dirtied (the
    // admission path re-dirties it only after an evict + reload). Normally
    // empty: a stray is a save-capped eviction (KNOWN_ISSUES, task 21/26).
    private readonly HashSet<int3> _parkedOutOfBox = new HashSet<int3>();
    private readonly List<int3> _parkedScratch = new List<int3>();

    // --- Slot owners (task 93e, 8.15 row D2). With the shells on, the box can
    // be SMALLER than the resident area (16^3 inside a 21 x 21 load radius), so
    // a recentre leaves slots holding a chunk that has just left the box but is
    // still resident -- no eviction ever clears them. Each slot remembers the
    // chunk last written into it; on a recentre every box position whose slot
    // is held by another chunk is marked dirty: resident -> uploaded, not
    // resident -> cleared (the eviction path's owner test passes, the position
    // owns its slot). Without it a walk back across a chunk edge draws the
    // other chunk there (LOST: resident, clean, wrong slot) and a position not
    // yet generated draws it too (CountStaleSlots). Off (default) = the old
    // path, untouched: today's box is wider than the evict radius.
    private readonly int3[] _slotOwner;
    private readonly bool[] _slotHeld;
    public bool RecentreDirtiesStaleSlots { get; set; }
    /// Box positions marked dirty by recentres (RecentreDirtiesStaleSlots).
    public long RecentreDirtiedTotal { get; private set; }
    /// Resident dirty chunks skipped because they were outside the mirror box,
    /// summed over every UploadDirty pass. Per pass: UploadStats.skippedOutOfBox.
    public long SkippedOutOfBoxTotal { get; private set; }

    // --- Upload epochs. ADDITIVE (Phase 5c); nothing existing reads these.
    // "Is this chunk dirty?" cannot answer "has the GPU seen my edit yet?" for
    // a chunk that is edited EVERY frame -- it is dirty at every tick, was
    // uploaded between them, and a dirtiness test starves forever. The wake
    // queue needs "an upload has happened SINCE I asked", which is what an
    // epoch answers and a boolean cannot. See FluidWakeQueue.
    private static readonly double MsPerTick = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    private sealed class ChunkDistanceComparer : IComparer<int3>
    {
        public int3 Camera;
        public int Compare(int3 a, int3 b) => ChebyshevXZ(a, Camera).CompareTo(ChebyshevXZ(b, Camera));
    }

    private long _uploadEpoch;
    private readonly Dictionary<int3, long> _lastUploadEpoch = new Dictionary<int3, long>();
    private readonly List<int3> _dirtyOrdered = new List<int3>();
    private readonly ChunkDistanceComparer _dirtyComparer = new ChunkDistanceComparer();
    private readonly List<int> _dirtyBrickSlots = new List<int>();

    // --- TAA (task 06). ADDITIVE; nothing else reads these. Chunks whose GPU
    // copy was rewritten since the renderer last cleared the list, nearest
    // first (the dirty set is uploaded nearest-first), at most
    // UploadedChunksCap. Recorded only while the renderer asks for it, so with
    // TAA off the list never grows.
    public static bool RecordUploadedChunks;
    public const int UploadedChunksCap = 16;
    public readonly List<int3> UploadedChunks = new List<int3>();

    private int3 _windowOrigin;

    public static bool UseLockBufferForAirMip = false;
    /// Legacy 4-buffer air-mip upload. Off: the packed path is the certified
    /// default (Amendment 8.9 §6) and the legacy buffers are A/B scaffolding.
    public static bool UseLegacyAirMipUpload = false;

    public const int NUM_AIR_MIP_LEVELS = 4;
    private AirMipData _mips;
    private GraphicsBuffer[] _airMipBuffers;
    private GraphicsBuffer _airMipDummy;
    public AirMipData Mips => _mips;
    public GraphicsBuffer AirMipBuffer(int oneBasedLevel)
    {
        if (UseLegacyAirMipUpload)
        {
            EnsureLegacyAirMipData();
            EnsureLegacyAirMipBuffers();
            return _airMipBuffers[oneBasedLevel - 1];
        }
        return _airMipBuffers != null ? _airMipBuffers[oneBasedLevel - 1] : _airMipDummy;
    }
    public int AirMipLevelCount => _mips != null ? _mips.NumLevels : 0;

    private AirMip.PackedMips _packed;
    private int[] _packedDirtyMin;
    private int[] _packedDirtyMax;
    private int _packedDirtyMinWord = int.MaxValue;
    private int _packedDirtyMaxWord = -1;
    private bool _packedFullUpload;
    private uint[] _shadowAirMipPacked;
    public GraphicsBuffer AirMipPackedBuffer { get; private set; }
    public AirMip.PackedMips Packed => _packed;
    public int LastAirMipPackedUploadBytes { get; private set; }
    /// Test hook (-nographics): mirror every AirMipPackedBuffer write into a CPU array.
    public void EnableAirMipPackedShadow()
    {
        if (_packed == null) return;
        _shadowAirMipPacked = new uint[_packed.Words.Length];
        Array.Copy(_packed.Words, _shadowAirMipPacked, _packed.Words.Length);
    }
    public void ReadAirMipPackedForValidation(uint[] dst)
    {
        if (_shadowAirMipPacked != null) Array.Copy(_shadowAirMipPacked, dst, dst.Length);
        else AirMipPackedBuffer.GetData(dst);
    }

    public int3 WindowDimsBricks => _windowDimsBricks;
    public int3 WindowDimsChunks => _windowDimsChunks;
    public int3 WindowOrigin => _windowOrigin;
    /// Window origin expressed in BRICKS -- what the shader's bounds guard needs.
    public int3 WindowOriginBricks => _windowOrigin * EngineConfig.CHUNK_EDGE_BRICKS;

    public struct UploadStats
    {
        public int chunksUploaded;
        public int chunksDeferred;
        public int brickRuns;
        /// Dense body SLOTS uploaded this frame, before run-coalescing.
        /// brickRuns/brickSlots is the fragmentation ratio: 1.0 means every
        /// slot became its own SetData call (the free-list is fully scattered),
        /// near 0 means slots are consecutive and collapse into few runs.
        /// Reported because "brick bodies" is the dominant upload phase and
        /// per-call overhead vs bytes-moved are different problems with
        /// different fixes.
        public int brickSlots;
        public int bytesUploaded;
        public int dirtyRemaining;
        /// Evicted chunks whose clear was skipped because a resident chunk
        /// now owns their toroidal slot (the lost-update fix, 2026-09-25).
        public int evictClearsSkipped;
        /// Resident dirty chunks NOT uploaded because they lie outside the
        /// current mirror box (task 32): writing one would overwrite the
        /// in-box chunk sharing its toroidal slot. Expected 0.
        public int skippedOutOfBox;
        /// Out-of-box chunks written to the fluid terrain directory (task 93e).
        public int fluidDirChunks;

        // PER-PHASE TIMING. The previous run reported a single upload_ms of
        // 44.9ms median against a 1.0ms budget and gave no way to attribute it.
        // "Where did the 44ms go" is not answerable by adding more Stopwatches
        // around the same call -- it needs the call broken into its parts.
        public double stagingMs;      // building the 4096-entry chunk staging array
        public double clipmapSetMs;   // ClipmapBuffer writes
        public double mipRebuildMs;   // AirMip.RebuildRegion
        public double packRegionMs;   // AirMip.PackRegion
        public double brickSetMs;     // BrickDataBuffer writes (dense bodies)
        public double packUploadMs;   // AirMipPackedBuffer write
        /// Ordering the dirty set before the admission loop.
        ///
        /// UNTIMED UNTIL NOW, AND THAT IS WHY THE FLUID BLOWOUT LOOKED
        /// UNATTRIBUTABLE. The AddRange + Sort sits after the Stopwatch starts
        /// but before the first phaseStart assignment, so it counted toward the
        /// rig's upload_ms while landing in no phase at all. A combined-load
        /// run measured upload_ms p50 = 7.02 ms with every named phase summing
        /// to 0.10 ms; this is the gap.
        public double sortMs;
        /// Size of the dirty set at the START of the pass -- what the sort
        /// actually ordered, which is NOT the same as chunksUploaded once the
        /// per-frame chunk cap starts deferring.
        public int dirtySetSize;
        public int setDataCalls;      // count of GPU write calls issued
        /// Task 216: out-of-view chunks written as air this pass to make GPU bodies for an
        /// in-view one (TerrainClipmap.ViewEvict.cs), and their entry bytes (in bytesUploaded).
        public int viewEvicted;
        public int viewEvictBytes;
    }

    /// Use LockBufferForWrite/UnlockBufferAfterWrite instead of SetData for the
    /// per-chunk partial writes.
    ///
    /// WHY THIS IS A TOGGLE AND NOT JUST A CHANGE: SetData with an offset is a
    /// plausible but UNPROVEN suspect for the ~1,000ms/frame that shows up on
    /// the RENDER thread and not in any main-thread Stopwatch. Unity may service
    /// a partial write to an in-flight buffer by renaming the whole allocation --
    /// which for a 384MB BrickDataBuffer would be catastrophic and would land
    /// exactly where the unexplained time is. LockBufferForWrite is the API
    /// intended for partial updates and should avoid that.
    ///
    /// Leaving it switchable so the acceptance rig can A/B it and MEASURE the
    /// difference rather than shipping a fix on a hypothesis. The same pattern
    /// already exists in this file for air-mips (UseLockBufferForAirMip).
    ///
    /// DEFAULT IS false (SetData) BECAUSE THAT IS THE STANDING §3.7 DECISION.
    /// PHASE_1_COMPLETION.md §4 already ran this exact comparison and selected
    /// SetData -- not on a demonstrated win (the ranges overlapped almost
    /// entirely: SetData 16.2-32.9ms, LockBufferForWrite 5.7-32.9ms) but
    /// because the harness was confounded by concurrent render-encoder work
    /// and the result was inconclusive in both directions. That document is
    /// explicit that re-opening the choice requires a properly isolated
    /// re-test, not a flip on a hunch, and the comment above says as much
    /// itself -- LockBufferForWrite is called "a plausible but UNPROVEN
    /// suspect". Shipping true as the default was exactly the flip §4 warned
    /// against. The toggle stays so the rig can still A/B it; the DEFAULT
    /// tracks the decision on record until a measurement overturns it.
    public static bool UseLockBufferForUploads = false;

    /// Skips all GPU writes while leaving every CPU-side structure updated.
    /// Diagnostic only -- lets the rig measure frame time with uploads removed
    /// and nothing else changed, which is the only clean way to separate upload
    /// cost from raymarch cost when the time is hiding on the render thread.
    public static bool SuppressGpuUploads = false;

    /// gpuBrickCap > 0 (task 93f, 8.15 row D3): BrickDataBuffer is its own pool of
    /// that many bodies, mapped from the CPU pool's slots (TerrainClipmap.GpuPool.cs).
    /// 0 = the old layout: CPU-pool sized, indexed by the CPU handle.
    public TerrainClipmap(int3 windowChunks, int brickPoolCapacity, int gpuBrickCap = 0)
    {
        _windowDimsChunks = windowChunks;
        _windowDimsBricks = windowChunks * EngineConfig.CHUNK_EDGE_BRICKS;
        _brickMask = _windowDimsBricks - new int3(1, 1, 1);
        _chunkMask = windowChunks - new int3(1, 1, 1);

        int totalBricks = _windowDimsBricks.x * _windowDimsBricks.y * _windowDimsBricks.z;

        // LockBufferForWrite usage must be declared at creation. Requesting it
        // unconditionally costs nothing when unused and avoids a second buffer
        // shape to reason about.
        ClipmapBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
            GraphicsBuffer.UsageFlags.LockBufferForWrite, totalBricks, 4);
        BrickDataBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
            GraphicsBuffer.UsageFlags.LockBufferForWrite, (gpuBrickCap > 0 ? gpuBrickCap : brickPoolCapacity) * 128, 4);
        _clipmapLocal = new uint[totalBricks];
        int chunkSlots = windowChunks.x * windowChunks.y * windowChunks.z;
        InitGpuPool(chunkSlots, brickPoolCapacity, gpuBrickCap);
        FoliageDensity.RegisterTier0(BrickDataBuffer.count / 128);   // task 245 (-foliageout 1 only)
        _slotOwner = new int3[chunkSlots];
        _slotHeld = new bool[chunkSlots];

        // ZERO THE GPU CLIPMAP. This line's absence was the "memory corruption".
        //
        // Incremental upload only ever writes chunks that get LOADED, and a
        // fresh GraphicsBuffer contains whatever was in GPU memory. The window
        // is 32x32 chunks while the load radius covers 27x27, so every slot in
        // the surrounding ring held garbage -- some of it decoding as DENSE
        // handles pointing at arbitrary brick bodies. Rendered as thin plates of
        // random material near y=120..127 voxels, which at distance appear as
        // slabs floating above the horizon.
        //
        // Phase 3 never hit this because its UploadDirty did a full
        // SetData(_clipmapLocal) on every flush, which incidentally zeroed
        // everything. Making the upload incremental removed that side effect and
        // nothing replaced it. _clipmapLocal is already all-zero (uniform air),
        // so one upload at construction establishes the invariant that every
        // slot the shader can address holds a value the CPU agrees with.
        ClipmapBuffer.SetData(_clipmapLocal);

        // Single 1-uint (4 B) dummy buffer keeps RaymarchFeature bindings valid without
        // allocating dead 9.14-36.56 MiB legacy air-mip buffers when !UseLegacyAirMipUpload.
        _airMipDummy = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
        _airMipDummy.SetData(new uint[1]);

        // _clipmapLocal starts all-zero (uniform air), so packed mips start all-zero too.
        // Avoid allocating unpacked _mips.Levels (9.14-36.56 MiB) or scanning L0 at startup;
        // _mips keeps LevelDims metadata so RaymarchFeature.Mips.DimsOfLevel works unchanged.
        _packed = AirMip.CreateEmptyPacked(_windowDimsBricks, NUM_AIR_MIP_LEVELS);
        _packedDirtyMin = new int[_packed.NumLevels];
        _packedDirtyMax = new int[_packed.NumLevels];
        ResetPackedDirtyRange();
        _mips = new AirMipData(_windowDimsBricks, _packed.LevelDims, new uint[_packed.NumLevels][]);

        AirMipPackedBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
            GraphicsBuffer.UsageFlags.LockBufferForWrite, _packed.Words.Length, 4);
        AirMipPackedBuffer.SetData(_packed.Words);

        if (UseLegacyAirMipUpload)
        {
            EnsureLegacyAirMipData();
            EnsureLegacyAirMipBuffers();
        }
        Active = this;
    }

    public void SetWindowOrigin(int3 originChunks)
    {
        bool moved = !originChunks.Equals(_windowOrigin);
        _windowOrigin = originChunks;
        if (moved)
        {
            _packedFullUpload = true;
            if (RecentreDirtiesStaleSlots) DirtyForeignSlots();
        }
    }

    /// Slot owners (task 93e): every box position whose slot holds another chunk.
    private void DirtyForeignSlots()
    {
        for (int z = 0; z < _windowDimsChunks.z; z++)
        for (int y = 0; y < _windowDimsChunks.y; y++)
        for (int x = 0; x < _windowDimsChunks.x; x++)
        {
            int3 c = _windowOrigin + new int3(x, y, z);
            int s = ChunkSlot(c);
            if (_slotHeld[s] && !_slotOwner[s].Equals(c) && _dirtyChunks.Add(c)) RecentreDirtiedTotal++;
        }
    }
    /// CALL count vs DISTINCT-CHUNK count, split.
    ///
    /// §4.3's upload budget blew out ~10x under fluid load, and "too many
    /// calls" and "too many bytes" are opposite problems with opposite fixes.
    /// _dirtyChunks is a HashSet, so marking one chunk a thousand times in a
    /// tick already collapses to one entry -- but that is a code reading, and
    /// a code reading is not a measurement. These two counters make the
    /// coalescing ratio an observed number instead of an assumption.
    public long MarkDirtyCallsTotal { get; private set; }
    /// Calls that hit a chunk ALREADY in the dirty set, i.e. the ones
    /// coalescing is saving. calls - coalesced = distinct chunks marked.
    public long MarkDirtyCoalescedTotal { get; private set; }

    public void MarkDirty(int3 chunkCoord)
    {
        MarkDirtyCallsTotal++;
        if (!_dirtyChunks.Add(chunkCoord)) MarkDirtyCoalescedTotal++;
    }

    // --- Dirty-set introspection. Not decoration: without it a clipmap
    // mismatch is undiagnosable, because "GPU is stale" has two causes that
    // need OPPOSITE fixes:
    //   still dirty  -> upload LAG. The write is queued; the budget or the
    //                   frame ordering delayed it. Benign, or a budget tune.
    //   not dirty    -> LOST UPDATE. Something changed the CPU chunk without
    //                   marking it, or the mark was consumed without the write
    //                   landing. A real bug, and the one that corrupts frames.
    // The first acceptance run reported 15 mismatches and could not tell these
    // apart, which is why it produced no actionable finding.
    public bool IsDirty(int3 chunkCoord) => _dirtyChunks.Contains(chunkCoord);

    /// Task 168e (capture `-costringpair`): every held mirror slot's chunk marked dirty, so the whole
    /// mirror (entries + bodies + air-mip) re-uploads through whichever upload path is on. Same bytes.
    public int DebugDirtyAllHeld()
    {
        int n = 0;
        for (int s = 0; s < _slotHeld.Length; s++) if (_slotHeld[s] && _dirtyChunks.Add(_slotOwner[s])) n++;
        return n;
    }

    /// Monotonic counter, incremented once per UploadDirty pass. A caller that
    /// records this when it makes a request can later ask whether the chunk it
    /// cares about has been uploaded since.
    public long UploadEpoch => _uploadEpoch;

    /// The epoch at which this chunk's contents last reached the GPU, or -1 if
    /// it never has. Any upload strictly after an edit necessarily CONTAINS
    /// that edit, because UploadDirty copies the chunk's current CPU state.
    public long LastUploadEpoch(int3 chunkCoord)
        => _lastUploadEpoch.TryGetValue(chunkCoord, out long e) ? e : -1L;
    public int DirtyCount => _dirtyChunks.Count;

    /// Forces every pending chunk out regardless of the per-frame byte budget.
    /// Test/diagnostic use only -- it deliberately violates §0.2's anti-stutter
    /// cap, which is exactly why it must never be called from a timing path.
    public UploadStats FlushAllDirty(ChunkStore store, BrickDataPool cpuPool)
        => UploadDirty(store, cpuPool, int.MaxValue, int3.zero, int.MaxValue);

    // =========================================================================
    // Indexing
    // =========================================================================

    /// Ring slot for a chunk. Origin-independent for the same reason
    /// ChunkStore.GetFlatIndex is: under a power-of-two mask, subtracting the
    /// origin only rotates the ring. The origin matters for BOUNDS, not index.
    private int ChunkSlot(int3 chunkCoord)
    {
        int3 w = chunkCoord & _chunkMask;
        return w.x + _windowDimsChunks.x * (w.y + _windowDimsChunks.y * w.z);
    }

    /// Brick-linear index into the CPU-side mirror that feeds AirMip. NOT the
    /// GPU layout -- keep the two straight, they are deliberately different.
    /// Inside the CURRENT mirror box [origin, origin + dims) on all three axes.
    /// Integer and bitwise: dims are powers of two, so an offset is in range
    /// exactly when no bit above the mask is set (a negative offset sets them all).
    private bool InMirrorBox(int3 chunkCoord)
    {
        int3 d = chunkCoord - _windowOrigin;
        return ((d.x & ~_chunkMask.x) | (d.y & ~_chunkMask.y) | (d.z & ~_chunkMask.z)) == 0;
    }

    /// InMirrorBox for ClipmapValidator (task 93e): a resident chunk outside the
    /// box is not mirrored, by design, and is not a lost update.
    public bool ContainsChunk(int3 chunkCoord) => InMirrorBox(chunkCoord);

    private int BrickLinearIndex(int3 worldBrick)
    {
        int3 w = worldBrick & _brickMask;
        return w.x + (w.y * _windowDimsBricks.x) + (w.z * _windowDimsBricks.x * _windowDimsBricks.y);
    }

    // =========================================================================
    // Upload
    // =========================================================================

    /// Phase 2/3 compatibility overload: unbudgeted, uploads everything dirty.
    /// Used by the Phase 2/3 bootstrappers, which populate a static world once
    /// and are not subject to a per-frame budget.
    public void UploadDirty(ChunkStore store, BrickDataPool cpuPool)
        => UploadDirty(store, cpuPool, int.MaxValue, int3.zero, int.MaxValue);

    public UploadStats UploadDirty(ChunkStore store, BrickDataPool cpuPool,
        int byteBudget, int3 cameraChunk, int exemptRadiusChunks)
    {
        // Task 168e: a pass's staged writes go to the GPU in one flush, at this pass's place in the stream.
        try { return UploadDirtyPass(store, cpuPool, byteBudget, cameraChunk, exemptRadiusChunks); }
        finally { if (UploadRing.On) UploadRing.Shared.Flush(); }
    }

    private UploadStats UploadDirtyPass(ChunkStore store, BrickDataPool cpuPool,
        int byteBudget, int3 cameraChunk, int exemptRadiusChunks)
    {
        var stats = new UploadStats();
        // One pass = one epoch, advanced BEFORE the early-out so a pass with
        // nothing to do still moves time forward for anyone waiting on it.
        _uploadEpoch++;

        // Fluid terrain directory (task 93e, TerrainClipmap.FluidDir.cs): drop
        // stale entries, give newly wanted out-of-box chunks one (marked dirty).
        SyncFluidDir(store);
        // Chunks a full GPU body pool refused (task 93f): back in as far as the free slots reach (task 207).
        RetryGpuRefused(store, cameraChunk, ref stats);

        // Parked out-of-box chunks: back in the box and still resident -> dirty
        // again; evicted -> forget (the eviction marked it dirty itself).
        if (_parkedOutOfBox.Count > 0)
        {
            _parkedScratch.Clear();
            _parkedScratch.AddRange(_parkedOutOfBox);
            foreach (int3 c in _parkedScratch)
            {
                if (store.GetChunk(c) == null) { _parkedOutOfBox.Remove(c); _lastUploadEpoch.Remove(c); }
                else if (InMirrorBox(c)) { _parkedOutOfBox.Remove(c); _dirtyChunks.Add(c); }
            }
        }

        LastAirMipPackedUploadBytes = 0;
        if (_dirtyChunks.Count == 0 && stats.viewEvicted == 0) return stats;   // task 216: a retry's victims need their air mips sent

        long phaseStart = System.Diagnostics.Stopwatch.GetTimestamp();

        // Exempt chunks first (§3.7's 8.4 invariant), then the rest nearest-first
        // so the spread admits what the player is closest to seeing.
        stats.dirtySetSize = _dirtyChunks.Count;
        _dirtyOrdered.Clear();
        _dirtyOrdered.AddRange(_dirtyChunks);
        _dirtyComparer.Camera = cameraChunk;
        _dirtyOrdered.Sort(_dirtyComparer);
        stats.sortMs = (System.Diagnostics.Stopwatch.GetTimestamp() - phaseStart) * MsPerTick;

        _dirtyBrickSlots.Clear();
        int bytes = stats.viewEvictBytes;   // task 216: the retry's victims (0 without view eviction)
        int nonExemptAdmitted = 0;   // task 168e: the ring's progress rule below

        // §0.2's cap has to bound EVERY byte this frame puts on the bus. It did
        // not: only the clipmap-ENTRY term was tested in the loop below, while
        // the two larger payloads -- the dense 512B brick bodies flushed by
        // UploadDirtyBrickBodies, and this packed air-mip SetData -- are added
        // to `bytes` AFTER the loop has already made every admission decision.
        // Both bypassed the budget completely, which is why Gate C measured a
        // ~3.28MB peak against the 3.145MB cap while the entry term alone was
        // bounded to 256KB by MAX_CLIPMAP_CHUNKS_PER_FRAME and could never have
        // breached it on its own. Charged up front so a chunk is admitted only
        // when its FULL cost fits.
        int packedReserve = (_packed != null && !SuppressGpuUploads)
            ? _packed.Words.Length * 4
            : 0;

        // The BYTE cap alone was not a throttle. 3 MB / 16 KB per chunk = 192
        // chunks per frame, and each chunk costs a 4096-iteration staging loop,
        // an AirMip.RebuildRegion, a PackRegion and a SetData -- CPU work that
        // dwarfs the bus traffic the byte cap was written to bound. §0.2's cap
        // protects the bus; this one protects the frame.
        int chunkCap = byteBudget == int.MaxValue
            ? int.MaxValue
            : EngineConfig.MAX_CLIPMAP_CHUNKS_PER_FRAME;

        foreach (int3 chunkCoord in _dirtyOrdered)
        {
            Chunk chunk = store.GetChunk(chunkCoord);

            // A RESIDENT chunk outside the mirror box must not reach its slot:
            // the slot is (chunkCoord & mask), which it shares with the in-box
            // chunk the shader reads there. Uploading it overwrote that chunk
            // ("lost") or drew it at a non-resident box position ("stale") --
            // KNOWN_ISSUES' stray-resident-chunk entry. Skip, park, count.
            // Evicted chunks keep the clear path below (its owner test covers them).
            // Exception (task 93e): a chunk the fluid CA needs goes to the fluid
            // terrain directory instead, under the same budget below.
            int fluidEntry = -1;
            if (chunk != null && !InMirrorBox(chunkCoord) && (fluidEntry = FluidDirEntryOf(chunkCoord)) < 0)
            {
                _dirtyChunks.Remove(chunkCoord);
                _parkedOutOfBox.Add(chunkCoord);
                stats.skippedOutOfBox++;
                SkippedOutOfBoxTotal++;
                continue;
            }

            bool exempt = ChebyshevXZ(chunkCoord, cameraChunk) <= exemptRadiusChunks;

            // Deferred chunks stay in _dirtyChunks and upload on a later frame
            // -- that IS §3.7's multi-frame spread, not a dropped write, and the
            // rig's "no LOST UPDATES" check covers the difference.
            //
            // Exempt chunks are still unconditional (§3.7's 8.4 invariant: what
            // the player stands in or just edited uploads THIS frame). They are
            // therefore still able to carry the total past the cap on their own;
            // bounding them would mean breaking that invariant, which is not a
            // trade this fix is allowed to make.
            if (!exempt)
            {
                int committed = bytes
                              + _dirtyBrickSlots.Count * EngineConfig.BRICK_BODY_BYTES
                              + packedReserve;
                int chunkCost = EngineConfig.CLIPMAP_BYTES_PER_CHUNK
                              + ProjectedBodyBytes(chunk, chunkCoord, fluidEntry);
                // Task 168e: under the upload ring's 1 MiB cap a dense chunk (up to 16 KB + 4096 x 512 B)
                // can cost more than the cap minus the ~585 KB air-mip reserve, so it was deferred EVERY
                // pass and never landed while the camera stood still (cost split, pinned walk_open:
                // 24,455 px of stale terrain, 119 chunks still dirty after 40 s). With the ring on, the first
                // non-exempt chunk of a pass always goes: every deferral lands a pass later. At the default
                // 3 MiB budget the largest chunk always fits an empty pass, so ring OFF is unchanged.
                bool overBytes = committed + chunkCost > byteBudget;
                if (overBytes && nonExemptAdmitted == 0 && UploadRing.On) overBytes = false;
                if (overBytes
                    || stats.chunksUploaded >= chunkCap)
                { stats.chunksDeferred++; continue; }
                nonExemptAdmitted++;
            }

            if (fluidEntry >= 0)
            {
                _dirtyChunks.Remove(chunkCoord);
                if (!UploadFluidDirChunk(chunk, chunkCoord, fluidEntry)) { Refuse(chunkCoord); continue; }
                _lastUploadEpoch[chunkCoord] = _uploadEpoch;
                stats.chunksUploaded++;
                stats.fluidDirChunks++;
                bytes += EngineConfig.CLIPMAP_BYTES_PER_CHUNK;
                continue;
            }

            phaseStart = System.Diagnostics.Stopwatch.GetTimestamp();
            int3 baseBrickCoord = chunkCoord * EngineConfig.CHUNK_EDGE_BRICKS;

            // A dirty chunk that is NO LONGER RESIDENT has been evicted, and it
            // must be CLEARED, not skipped.
            //
            // This was the terrain-holes bug. Skipping left the GPU holding that
            // chunk's 4096 handles, still pointing at pool slots that
            // ChunkStore.EvictChunk had already returned to the free-list and
            // that a different chunk had since been given. Worse, the air-mip
            // still described the region, so rays either leapt through solid
            // terrain (holes) or hit freed bodies (garbage geometry).
            //
            // It is reachable, not theoretical: the window spans
            // camChunk-16..camChunk+15 while eviction fires beyond radius 15, so
            // evicted slots sit INSIDE the window bounds where the shader's
            // guard lets the read through.
            //
            // Clearing to uniform air is correct rather than merely safe: an
            // unloaded chunk reads as air on the CPU too (see ChunkStore's
            // GetVoxel note), so the two mirrors agree.
            bool evicted = chunk == null;
            if (evicted) ForgetRefused(chunkCoord);

            // THE LOST-UPDATE BUG (2026-09-25, -lodpop's validator: 57-94 clean
            // resident chunks wrong on the GPU, "LOST 83,138"). The dirty set is
            // uploaded NEAREST-FIRST, and an evicted chunk shares its toroidal
            // slot with the chunk that replaced it. The replacement (near)
            // uploaded, then the eviction's clear (far) ran on the SAME slot and
            // wiped it -- leaving a resident, un-dirty chunk with an empty GPU
            // slot and an empty air-mip: a chunk-shaped hole, which the coarse
            // cascade tiers (correct) papered over beyond 64 m. That is the
            // owner's tier 0 -> 1 "pop" in motion. An evicted chunk may clear
            // its slot only if no RESIDENT chunk owns that slot now; if one
            // does, that chunk's own upload is (or was) the slot's content.
            if (evicted)
            {
                int3 owner = _windowOrigin + ((chunkCoord - _windowOrigin) & _chunkMask);
                if (!owner.Equals(chunkCoord) && store.GetChunk(owner) != null)
                {
                    _dirtyChunks.Remove(chunkCoord);
                    _lastUploadEpoch.Remove(chunkCoord);
                    stats.evictClearsSkipped++;
                    continue;
                }
            }

            // GPU body pool (task 93f): this slot's dense bricks get GPU slots, its
            // previous ones are released. Pool full -> refused: a new/aliased chunk is
            // written as air and drawn by its shell (IsGpuRefused); an already-held chunk
            // being edited/re-uploaded keeps its previous GPU slots intact instead of
            // being blanked to air on a shortfall, and retries when slots free up.
            int slot = ChunkSlot(chunkCoord);
            bool sameOwner = !evicted && _slotHeld[slot] && _slotOwner[slot].Equals(chunkCoord);
            bool refused = false;
            // Task 201a: sealed bricks (no ray reaches them) are staged uniform and take no GPU body.
            int nSealed = 0;
            if (SealActive && !evicted && cpuPool != null) { _sealPool = cpuPool; nSealed = ComputeSealed(chunk, cpuPool); }
            ulong[] sealedMask = nSealed > 0 ? _sealScratch : null;
            bool mapped = AcquireHolder(slot, chunk, sealedMask, preserveOnRefusal: sameOwner);
            if (!mapped && !evicted)
            {
                // Task 216: an in-view (or 5x5) chunk refused -> out-of-view, farther box chunks give
                // up their bodies first (TerrainClipmap.ViewEvict.cs). Off / no view: false at once.
                int ve0 = stats.viewEvictBytes;
                if (TryEvictForView(chunkCoord, cameraChunk, _lastRefusedShortfall, ref stats))
                {
                    bytes += stats.viewEvictBytes - ve0;
                    mapped = AcquireHolder(slot, chunk, sealedMask, preserveOnRefusal: sameOwner);
                    if (mapped) GpuViewEvictSavedTotal++;
                }
            }
            if (!mapped && sameOwner)
            {
                Refuse(chunkCoord);
                _dirtyChunks.Remove(chunkCoord);
                stats.stagingMs += (System.Diagnostics.Stopwatch.GetTimestamp() - phaseStart) * MsPerTick;
                continue;
            }
            if (!mapped) { refused = true; Refuse(chunkCoord); }
            else if (!evicted) ForgetRefused(chunkCoord);
            bool air = evicted || refused;
            if (air) sealedMask = null;
            if (SealActive || _sealedOfSlot != null) SetSlotSealed(slot, air ? 0 : nSealed);   // OFF uploads clear a slot's old mask

            for (int z = 0; z < 16; z++)
            for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                int3 localBrick = new int3(x, y, z);
                int local = CoordMath.LocalBrickIndex(localBrick);

                uint handle;
                if (air) handle = 0u;                            // uniform air
                else if (chunk.isUniform) handle = chunk.uniformMaterial;
                else handle = chunk.bricks[local].data;

                _clipmapLocal[BrickLinearIndex(baseBrickCoord + localBrick)] = handle;
                if ((handle & 0x80000000u) != 0 && MaskBit(sealedMask, local))
                {
                    _chunkStaging[local] = SealedUniformHandle(handle, cpuPool);   // task 201a: no body
                    continue;
                }
                _chunkStaging[local] = GpuHandleOf(handle);

                if ((handle & 0x80000000u) != 0)
                    _dirtyBrickSlots.Add((int)(handle & 0x3FFFFFFFu));
            }

            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            stats.stagingMs += (now - phaseStart) * MsPerTick;
            phaseStart = now;

            // ONE contiguous write per chunk -- the whole point of chunk-major.
            WriteClipmapChunk(slot * EngineConfig.BRICKS_PER_CHUNK, ref stats);
            MarkHeightDirty(chunkCoord);   // task 168: the roof pyramid rebuilds this ring column
            if (_slotHeld[slot] && !_slotOwner[slot].Equals(chunkCoord) && FluidDirEntryOf(_slotOwner[slot]) < 0)
                _lastUploadEpoch.Remove(_slotOwner[slot]);
            _slotOwner[slot] = chunkCoord;
            _slotHeld[slot] = !air;

            now = System.Diagnostics.Stopwatch.GetTimestamp();
            stats.clipmapSetMs += (now - phaseStart) * MsPerTick;
            phaseStart = now;

            int3 regionMax = baseBrickCoord + new int3(15, 15, 15);
            if (UseLegacyAirMipUpload)
            {
                EnsureLegacyAirMipData();
                AirMip.RebuildRegion(_clipmapLocal, _mips, baseBrickCoord, regionMax);
                now = System.Diagnostics.Stopwatch.GetTimestamp();
                stats.mipRebuildMs += (now - phaseStart) * MsPerTick;
                phaseStart = now;
                AirMip.PackRegion(_packed, _mips, baseBrickCoord, regionMax,
                    _packedDirtyMin, _packedDirtyMax, ref _packedDirtyMinWord, ref _packedDirtyMaxWord);
                now = System.Diagnostics.Stopwatch.GetTimestamp();
                stats.packRegionMs += (now - phaseStart) * MsPerTick;
            }
            else
            {
                AirMip.RebuildPackedRegion(_clipmapLocal, _windowDimsBricks, _packed, baseBrickCoord, regionMax,
                    _packedDirtyMin, _packedDirtyMax, ref _packedDirtyMinWord, ref _packedDirtyMaxWord);
                now = System.Diagnostics.Stopwatch.GetTimestamp();
                stats.packRegionMs += (now - phaseStart) * MsPerTick;
            }
            phaseStart = now;

            _dirtyChunks.Remove(chunkCoord);
            if (evicted) _lastUploadEpoch.Remove(chunkCoord);
            else _lastUploadEpoch[chunkCoord] = _uploadEpoch;
            if (RecordUploadedChunks && UploadedChunks.Count < UploadedChunksCap) UploadedChunks.Add(chunkCoord);
            VoxelEngine.Rendering.SunCache.NotifyChunkUploaded(chunkCoord);   // task 256: no-op unless -suncache 1 draws
            stats.chunksUploaded++;
            bytes += EngineConfig.CLIPMAP_BYTES_PER_CHUNK;
        }

        phaseStart = System.Diagnostics.Stopwatch.GetTimestamp();
        bytes += UploadDirtyBrickBodies(cpuPool, ref stats);
        // Bodies first, then the index that makes the directory entries readable.
        FlushFluidDirIndex();
        long afterBricks = System.Diagnostics.Stopwatch.GetTimestamp();
        stats.brickSetMs = (afterBricks - phaseStart) * MsPerTick;
        phaseStart = afterBricks;

        if (stats.chunksUploaded > 0 || stats.viewEvicted > 0)
        {
            if (UseLegacyAirMipUpload)
            {
                EnsureLegacyAirMipData();
                EnsureLegacyAirMipBuffers();
                for (int k = 0; k < _mips.NumLevels; k++) UploadAirMipLevel(k);
            }

            int packedBytes = UploadAirMipPackedDirty(ref stats);
            LastAirMipPackedUploadBytes = packedBytes;
            bytes += packedBytes;
        }

        stats.packUploadMs = (System.Diagnostics.Stopwatch.GetTimestamp() - phaseStart) * MsPerTick;
        stats.bytesUploaded = bytes;
        stats.dirtyRemaining = _dirtyChunks.Count;
        return stats;
    }

    private void WriteClipmapChunk(int dstElement, ref UploadStats stats)
    {
        if (_shadowClip != null) Array.Copy(_chunkStaging, 0, _shadowClip, dstElement, EngineConfig.BRICKS_PER_CHUNK);
        if (SuppressGpuUploads) return;
        stats.setDataCalls++;
        if (UploadShadow.Enabled) UploadShadow.Record(ClipmapBuffer, "clipmap", _chunkStaging, 0, dstElement, EngineConfig.BRICKS_PER_CHUNK);

        if (UploadRing.On) UploadRing.Shared.Write(ClipmapBuffer, _chunkStaging, 0, dstElement, EngineConfig.BRICKS_PER_CHUNK);   // task 168e
        else if (UseLockBufferForUploads)
        {
            var na = ClipmapBuffer.LockBufferForWrite<uint>(dstElement, EngineConfig.BRICKS_PER_CHUNK);
            na.CopyFrom(_chunkStaging);
            ClipmapBuffer.UnlockBufferAfterWrite<uint>(EngineConfig.BRICKS_PER_CHUNK);
        }
        else
        {
            ClipmapBuffer.SetData(_chunkStaging, 0, dstElement, EngineConfig.BRICKS_PER_CHUNK);
        }
    }

    private void WriteBrickRun(NativeArray<uint> src, int firstUint, int countUints, ref UploadStats stats)
        => WriteBrickRunAt(src, firstUint, firstUint, countUints, ref stats);

    /// srcFirst = CPU pool uint offset, dstFirst = BrickDataBuffer uint offset
    /// (equal in the old layout; the GPU slot's with the GPU body pool, task 93f).
    private void WriteBrickRunAt(NativeArray<uint> src, int srcFirst, int dstFirst, int countUints, ref UploadStats stats)
    {
        if (_shadowBodies != null) NativeArray<uint>.Copy(src, srcFirst, _shadowBodies, dstFirst, countUints);
        if (SuppressGpuUploads) return;
        stats.setDataCalls++;
        if (FoliageDensity.Enabled) FoliageDensity.WriteTier0(src, srcFirst, dstFirst, countUints);   // task 245: the side buffer, from these words
        if (UploadShadow.Enabled) UploadShadow.Record(BrickDataBuffer, "bodies", src, srcFirst, dstFirst, countUints);

        if (UploadRing.On) UploadRing.Shared.Write(BrickDataBuffer, src, srcFirst, dstFirst, countUints);   // task 168e
        else if (UseLockBufferForUploads)
        {
            var na = BrickDataBuffer.LockBufferForWrite<uint>(dstFirst, countUints);
            NativeArray<uint>.Copy(src, srcFirst, na, 0, countUints);
            BrickDataBuffer.UnlockBufferAfterWrite<uint>(countUints);
        }
        else
        {
            BrickDataBuffer.SetData(src, srcFirst, dstFirst, countUints);
        }
    }

    /// Uploads only the dense bodies the dirty chunks reference. Sorts the
    /// slot indices and coalesces consecutive ones into single ranges: a
    /// freshly generated chunk allocates its slots consecutively (BrickDataPool
    /// hands out a descending free-stack, so sequential Allocs are sequential
    /// indices), which collapses hundreds of slots into a few runs.
    /// Bytes of dense brick BODY that uploading this chunk would add, counted
    /// read-only so a deferred chunk mutates nothing. An evicted chunk uploads
    /// as uniform air and a uniform chunk owns no bodies, so both cost zero and
    /// skip the scan entirely. The count is an upper bound on what
    /// UploadDirtyBrickBodies will actually write (its run-coalescing collapses
    /// duplicates), which is the conservative direction for a cap.
    private int ProjectedBodyBytes(Chunk chunk, int3 chunkCoord, int fluidEntry)
    {
        if (chunk == null || chunk.isUniform) return 0;
        if (fluidEntry < 0 && SealActive && _gpuRetryPending.TryGetValue(chunkCoord, out int retryNeed))
            return retryNeed * EngineConfig.BRICK_BODY_BYTES;

        int dense = CountDenseBricks(chunk);
        if (fluidEntry < 0 && SealActive && _sealedCountOfSlot != null)
        {
            int slot = ChunkSlot(chunkCoord);
            if (_slotHeld[slot] && _slotOwner[slot].Equals(chunkCoord))
                dense = math.max(0, dense - _sealedCountOfSlot[slot]);
        }
        return dense * EngineConfig.BRICK_BODY_BYTES;
    }

    private static int CountDenseBricks(Chunk chunk)
    {
        if (chunk == null || chunk.isUniform || chunk.bricks == null) return 0;
        int dense = 0;
        BrickHandle[] bricks = chunk.bricks;
        for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++)
            if ((bricks[i].data & 0x80000000u) != 0) dense++;
        return dense;
    }

    private int UploadDirtyBrickBodies(BrickDataPool cpuPool, ref UploadStats stats)
    {
        if (_dirtyBrickSlots.Count == 0) return 0;

        // Reinterpret the byte pool as uints so source and destination strides
        // agree with the buffer's 4-byte element size. 512 bytes = 128 uints.
        NativeArray<uint> asUints = cpuPool.RawData.Reinterpret<uint>(sizeof(byte));
        if (GpuPoolEnabled) return UploadDirtyBrickBodiesMapped(asUints, ref stats);

        _dirtyBrickSlots.Sort();
        stats.brickSlots = _dirtyBrickSlots.Count;

        int bytes = 0;
        int i = 0;
        while (i < _dirtyBrickSlots.Count)
        {
            int runStart = _dirtyBrickSlots[i];
            int runEnd = runStart;
            i++;
            while (i < _dirtyBrickSlots.Count &&
                   (_dirtyBrickSlots[i] == runEnd || _dirtyBrickSlots[i] == runEnd + 1))
            {
                runEnd = _dirtyBrickSlots[i];
                i++;
            }

            int firstUint = runStart * 128;
            int countUints = (runEnd - runStart + 1) * 128;
            WriteBrickRun(asUints, firstUint, countUints, ref stats);

            stats.brickRuns++;
            bytes += countUints * 4;
        }

        _dirtyBrickSlots.Clear();
        return bytes;
    }

    private static int ChebyshevXZ(int3 a, int3 b)
        => math.max(math.abs(a.x - b.x), math.abs(a.z - b.z));

    private void ResetPackedDirtyRange()
    {
        _packedDirtyMinWord = int.MaxValue;
        _packedDirtyMaxWord = -1;
        if (_packedDirtyMin == null) return;
        for (int k = 0; k < _packedDirtyMin.Length; k++)
        {
            _packedDirtyMin[k] = int.MaxValue;
            _packedDirtyMax[k] = -1;
        }
    }

    private void UpdateAirMipRegion(int3 baseBrick, int3 regionMax)
    {
        if (UseLegacyAirMipUpload)
        {
            EnsureLegacyAirMipData();
            AirMip.RebuildRegion(_clipmapLocal, _mips, baseBrick, regionMax);
            AirMip.PackRegion(_packed, _mips, baseBrick, regionMax,
                _packedDirtyMin, _packedDirtyMax, ref _packedDirtyMinWord, ref _packedDirtyMaxWord);
        }
        else
        {
            AirMip.RebuildPackedRegion(_clipmapLocal, _windowDimsBricks, _packed, baseBrick, regionMax,
                _packedDirtyMin, _packedDirtyMax, ref _packedDirtyMinWord, ref _packedDirtyMaxWord);
        }
    }

    private int UploadAirMipPackedDirty(ref UploadStats stats)
    {
        if (_packed == null) return 0;
        if (SuppressGpuUploads)
        {
            _packedFullUpload = true;
            return 0;
        }
        int uploadedWords = 0;
        if (_packedFullUpload)
        {
            WriteAirMipPackedRange(0, _packed.Words.Length, ref stats);
            uploadedWords = _packed.Words.Length;
            _packedFullUpload = false;
            ResetPackedDirtyRange();
            return uploadedWords * 4;
        }
        if (_packedDirtyMinWord > _packedDirtyMaxWord) return 0;

        // Upload only the dirty word slice(s), coalescing adjacent levels within 64 words (256 B).
        const int COALESCE_GAP = 64;
        int runStart = -1, runEnd = -1;
        for (int k = 0; k < _packed.NumLevels; k++)
        {
            int lo = _packedDirtyMin[k], hi = _packedDirtyMax[k];
            if (lo > hi) continue;
            if (runStart < 0) { runStart = lo; runEnd = hi; }
            else if (lo - runEnd <= COALESCE_GAP) { runEnd = hi; }
            else
            {
                int count = runEnd - runStart + 1;
                WriteAirMipPackedRange(runStart, count, ref stats);
                uploadedWords += count;
                runStart = lo; runEnd = hi;
            }
        }
        if (runStart >= 0)
        {
            int count = runEnd - runStart + 1;
            WriteAirMipPackedRange(runStart, count, ref stats);
            uploadedWords += count;
        }
        ResetPackedDirtyRange();
        return uploadedWords * 4;
    }

    private void WriteAirMipPackedRange(int firstWord, int wordCount, ref UploadStats stats)
    {
        if (_shadowAirMipPacked != null)
            Array.Copy(_packed.Words, firstWord, _shadowAirMipPacked, firstWord, wordCount);
        if (UploadShadow.Enabled)
            UploadShadow.Record(AirMipPackedBuffer, "airmip packed", _packed.Words, firstWord, firstWord, wordCount);
        if (UploadRing.On)
            UploadRing.Shared.Write(AirMipPackedBuffer, _packed.Words, firstWord, firstWord, wordCount);   // task 168e
        else if (UseLockBufferForAirMip)
        {
            var na = AirMipPackedBuffer.LockBufferForWrite<uint>(firstWord, wordCount);
            NativeArray<uint>.Copy(_packed.Words, firstWord, na, 0, wordCount);
            AirMipPackedBuffer.UnlockBufferAfterWrite<uint>(wordCount);
        }
        else
        {
            AirMipPackedBuffer.SetData(_packed.Words, firstWord, firstWord, wordCount);
        }
        stats.setDataCalls++;
    }

    /// Lazily populates unpacked _mips.Levels when UseLegacyAirMipUpload is enabled.
    private void EnsureLegacyAirMipData()
    {
        if (_mips != null && _mips.NumLevels > 0 && _mips.Levels[0] != null) return;
        _mips = AirMip.Build(_clipmapLocal, _windowDimsBricks, NUM_AIR_MIP_LEVELS);
    }

    /// Lazily allocates and uploads legacy _airMipBuffers[0..3] when UseLegacyAirMipUpload is enabled.
    private void EnsureLegacyAirMipBuffers()
    {
        if (_airMipBuffers != null) return;
        EnsureLegacyAirMipData();
        _airMipBuffers = new GraphicsBuffer[_mips.NumLevels];
        for (int k = 0; k < _mips.NumLevels; k++)
        {
            int count = _mips.Levels[k].Length;
            _airMipBuffers[k] = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                GraphicsBuffer.UsageFlags.LockBufferForWrite, count, 4);
            UploadAirMipLevel(k);
        }
    }

    /// Full rebuild + upload. Construction / full-rebuild fallback only -- the per-frame path uses
    /// dirty-slice uploads via UpdateAirMipRegion + UploadAirMipPackedDirty.
    private void RebuildAndUploadPacked()
    {
        EnsureLegacyAirMipData();
        _packed = AirMip.Pack(_mips);

        if (AirMipPackedBuffer == null || AirMipPackedBuffer.count != _packed.Words.Length)
        {
            UploadShadow.Forget(AirMipPackedBuffer);
            AirMipPackedBuffer?.Release();
            AirMipPackedBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                GraphicsBuffer.UsageFlags.LockBufferForWrite, _packed.Words.Length, 4);
        }
        AirMipPackedBuffer.SetData(_packed.Words);
        if (_shadowAirMipPacked != null && _shadowAirMipPacked.Length == _packed.Words.Length)
            Array.Copy(_packed.Words, _shadowAirMipPacked, _packed.Words.Length);
        _packedFullUpload = false;
        ResetPackedDirtyRange();
    }

    private void UploadAirMipLevel(int k)
    {
        uint[] level = _mips.Levels[k];
        if (UseLockBufferForAirMip)
        {
            var native = _airMipBuffers[k].LockBufferForWrite<uint>(0, level.Length);
            native.CopyFrom(level);
            _airMipBuffers[k].UnlockBufferAfterWrite<uint>(level.Length);
        }
        else
        {
            _airMipBuffers[k].SetData(level);
        }
    }

    /// Exposed for ClipmapValidator, which must reproduce the GPU index exactly
    /// rather than keeping its own copy of the formula -- the failure mode its
    /// own header already records ("each had their own copy of the window size,
    /// and only the first two happened to agree").
    public int GpuIndexOf(int3 chunkCoord, int3 localBrick)
        => ChunkSlot(chunkCoord) * EngineConfig.BRICKS_PER_CHUNK + CoordMath.LocalBrickIndex(localBrick);

    /// The CPU copy of a clipmap entry (the brick-linear mirror that feeds
    /// AirMip). Written in the same loop as the GPU staging, so tests that run
    /// without a GPU (-nographics) can read what a slot was given. Aliases like
    /// the GPU slot does: any chunk sharing the toroidal slot reads the same entry.
    public uint CpuMirrorHandle(int3 chunkCoord, int3 localBrick)
        => _clipmapLocal[BrickLinearIndex(chunkCoord * EngineConfig.CHUNK_EDGE_BRICKS + localBrick)];

    public void Dispose()
    {
        if (Active == this) Active = null;
        UploadRing.FlushShared();
        UploadShadow.Forget(ClipmapBuffer);
        UploadShadow.Forget(BrickDataBuffer);
        UploadShadow.Forget(AirMipPackedBuffer);
        ClipmapBuffer?.Release();
        BrickDataBuffer?.Release();
        DisposeFluidDir();
        AirMipPackedBuffer?.Release();
        AirMipPackedBuffer = null;
        _airMipDummy?.Release();
        _airMipDummy = null;
        if (_airMipBuffers != null)
        {
            for (int k = 0; k < _airMipBuffers.Length; k++) _airMipBuffers[k]?.Release();
            _airMipBuffers = null;
        }
    }
}