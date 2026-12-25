// Assets/CoreEngine/Mirror/TerrainClipmap.GpuPool.cs
//
// GPU BRICK-BODY POOL (task 93f, Amendment 8.15 row D3 / §2 item 3 / §10 row 2;
// owner Q2 (a): "§3.7 layout change approved"). A LAYOUT change, not an API change.
//
// §3.7 made BrickDataBuffer "a mirror of the CPU pool's bodies": sized to the CPU
// BrickDataPool's capacity (750 k on tg2 = 366 MB) and indexed by the CPU handle.
// With the shells on, only the drawn tier-0 box (16^3 after 93e) and the fluid
// terrain directory need a GPU copy, so the GPU gets its own body pool:
//
//   _gpuOfCpu[cpuSlot]  -> GPU slot, -1 = none     (the CPU-handle -> GPU-slot table)
//   _gpuRefs[cpuSlot]   -> holders that wrote it   (a box slot, or a fluid dir entry)
//   _held[holder]       -> the CPU slots that holder's last write referenced
//
// A HOLDER is a mirror box slot (ChunkSlot) or a fluid terrain directory entry
// (chunkSlots + e): exactly the places whose GPU handles point at bodies. Each
// write of a holder ACQUIRES its new dense set (refs++, a GPU slot from the free
// stack when refs was 0) and RELEASES its previous set (refs--, slot back to the
// free stack at 0). Slots kept by both keep their GPU slot. Invariant: every
// handle a holder wrote on the GPU points at _gpuOfCpu of a CPU slot in its list,
// and _gpuOfCpu only changes when refs is 0 -- so no live GPU entry is ever
// re-pointed. The staged handles the shader reads (ClipmapBuffer,
// FluidDirHandles) carry the GPU slot in bits [29:0], flags [31:30] kept; every
// GPU reader (Raymarch / RaymarchStripped / RaymarchMemoryProbe / FluidCA:
// `BrickDataBuffer[(handle & 0x3FFFFFFF) * 128 + ..]`) is therefore unchanged.
// The CPU copies (_clipmapLocal for the air mips and the fluid CA twin,
// _fdHandles) keep CPU handles.
//
// FULL POOL: the chunk is REFUSED and counted (GpuPoolRefusedTotal), never a
// silent overwrite: its holder is cleared to air, it is reported missing to the
// shell hand-over (IsGpuRefused -> FarField.UpdateResidency drops its column, so
// shell 1 draws it, like task 32's out-of-box skip), and it is re-dirtied once a
// GPU slot has been freed. A refused fluid-dir chunk stays unpublished (the fluid
// sim waits, FluidDirHolds false).
//
// Off (cap 0, shells off / rigs / `-gpupool 0`): nothing here is allocated, the
// handles go through unchanged and BrickDataBuffer is CPU-pool sized: the old
// layout, byte for byte.
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using VoxelEngine.Memory;

public partial class TerrainClipmap
{
    public bool GpuPoolEnabled => _gpuOfCpu != null;
    /// GPU body slots (BrickDataBuffer = cap x 512 B). 0 = the old layout.
    public int GpuPoolCapacity { get; private set; }
    public int GpuPoolInUse => GpuPoolEnabled ? GpuPoolCapacity - _gpuFreeTop : 0;
    public int GpuPoolPeakUsed { get; private set; }
    /// Chunk writes refused because the GPU pool could not hold their bricks.
    public long GpuPoolRefusedTotal { get; private set; }
    /// Chunks refused and not yet retried (held as air, drawn by their shell).
    public int GpuPoolRefusedNow => _gpuRefused.Count;
    public long GpuPoolTableBytes => GpuPoolEnabled ? (long)_gpuOfCpu.Length * 4 + (long)_gpuRefs.Length * 2 : 0;

    private int[] _gpuOfCpu;
    private ushort[] _gpuRefs;
    private int[] _gpuFree;            // stack; pops 0, 1, 2, ... from a fresh pool (runs coalesce)
    private int _gpuFreeTop;
    private List<int>[] _held;         // per holder
    private int _chunkSlotCount;
    private readonly HashSet<int3> _gpuRefused = new HashSet<int3>();
    private readonly List<int3> _gpuRefusedScratch = new List<int3>();
    // Task 207: GPU bodies each refused chunk asked for at its refusal (its dense, non-sealed bricks),
    // and the re-queued chunks still waiting in the dirty queue with the bodies they were promised.
    private readonly Dictionary<int3, int> _gpuRefusedNeed = new Dictionary<int3, int>();
    private readonly Dictionary<int3, int> _gpuRetryPending = new Dictionary<int3, int>();
    private readonly List<int3> _gpuPendingScratch = new List<int3>();
    private int _lastRefusedNeed;
    private int _gpuFreeAtRefusal;     // RetryOnlyWhatFits = false only (the old trigger)
    /// Task 207: false = the old retry (one freed slot re-queues the whole refused set); `-retryfit 0`,
    /// for before pictures. Default true.
    public static bool RetryOnlyWhatFits = true;
    private int _retryAvailSeen = -1;
    private int3 _retryCamSeen;
    private int3 _retryCam;
    private System.Comparison<int3> _retryOrder;
    /// Task 207: refused chunks put back in the dirty queue (only when their bodies fit), all time.
    public long GpuPoolRetriesTotal { get; private set; }
    /// Task 207: re-queued chunks whose upload is still queued (promised GPU bodies, not yet landed).
    /// Task 207: retried chunks refused AGAIN by their re-upload (the churn: a retry without a slot).
    public long GpuPoolReRefusedTotal { get; private set; }
    public int GpuPoolRetryPending { get { PurgeRetryPending(); return _gpuRetryPending.Count; } }
    private readonly List<int> _acqNew = new List<int>();
    private readonly List<bool> _acqKept = new List<bool>();
    private readonly List<long> _bodyPairs = new List<long>();   // (gpu << 32) | cpu, sorted by gpu

    private void InitGpuPool(int chunkSlots, int cpuCapacity, int gpuCap)
    {
        _chunkSlotCount = chunkSlots;
        if (gpuCap <= 0) return;
        GpuPoolCapacity = gpuCap;
        _gpuOfCpu = new int[cpuCapacity];
        for (int i = 0; i < cpuCapacity; i++) _gpuOfCpu[i] = -1;
        _gpuRefs = new ushort[cpuCapacity];
        _gpuFree = new int[gpuCap];
        for (int i = 0; i < gpuCap; i++) _gpuFree[i] = gpuCap - 1 - i;
        _gpuFreeTop = gpuCap;
        _held = new List<int>[chunkSlots + FluidDirMaxEntries];
    }

    /// The handle the GPU holds for a CPU handle: unchanged when uniform or the
    /// pool is off; dense -> GPU slot in [29:0]; dense but unmapped -> 0xFFFFFFFF
    /// (never written by an upload, so a validator sees it as a mismatch).
    public uint GpuHandleOf(uint cpuHandle)
    {
        if (_gpuOfCpu == null || (cpuHandle & 0x80000000u) == 0) return cpuHandle;
        int g = _gpuOfCpu[(int)(cpuHandle & 0x3FFFFFFFu)];
        return g < 0 ? 0xFFFFFFFFu : (cpuHandle & 0xC0000000u) | (uint)g;
    }

    /// GPU slot of a CPU pool slot, -1 if unmapped; the CPU slot itself when off.
    public int GpuSlotOf(int cpuSlot) => _gpuOfCpu == null ? cpuSlot : _gpuOfCpu[cpuSlot];

    /// Resident chunk refused by a full GPU pool: tier 0 draws air there and the
    /// shell hand-over treats its column as missing.
    public bool IsGpuRefused(int3 chunkCoord) => _gpuRefused.Count > 0 && _gpuRefused.Contains(chunkCoord);

    /// The refused chunks now (task 194: capture diagnostics; read-only view).
    public IReadOnlyCollection<int3> GpuRefusedChunks => _gpuRefused;

    /// Writes holder `h`'s new dense set (the chunk's bricks; null / uniform =
    /// none) and releases its previous one. False = refused (pool full): the
    /// holder then holds nothing and must be written as air.
    /// Task 201a: `sealedMask` (4096 bits, null = none) = bricks staged as a uniform
    /// handle (TerrainClipmap.Sealed.cs): they take no GPU body.
    private bool AcquireHolder(int h, Chunk chunk, ulong[] sealedMask = null)
    {
        if (_gpuOfCpu == null) return true;
        _acqNew.Clear(); _acqKept.Clear();
        if (chunk != null && !chunk.isUniform && chunk.bricks != null)
        {
            BrickHandle[] bricks = chunk.bricks;
            for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++)
                if ((bricks[i].data & 0x80000000u) != 0 && !MaskBit(sealedMask, i)) _acqNew.Add((int)(bricks[i].data & 0x3FFFFFFFu));
        }

        // 1. Keep what is already mapped (refs++), count what needs a new slot.
        int need = 0;
        for (int i = 0; i < _acqNew.Count; i++)
        {
            int c = _acqNew[i];
            bool kept = _gpuRefs[c] > 0;
            if (kept) _gpuRefs[c]++; else need++;
            _acqKept.Add(kept);
        }
        // 2. Fit check BEFORE touching the previous set (task 270b4, from agy/improvements): slots
        // only the previous set holds (refs == 1 after step 1) are what releasing it frees.
        int willFree = 0;
        List<int> prev = _held[h];
        if (prev != null)
            for (int i = 0; i < prev.Count; i++) if (_gpuRefs[prev[i]] == 1) willFree++;
        // 3. Refused: undo step 1 and release the previous set (the holder must be written as air,
        // header FULL POOL). Same end state as the old release-then-check order. NOT taken from
        // agy/improvements: keeping a refused holder's old set mapped ("preserveOnRefusal"). An edit
        // can free one of those CPU slots and another chunk then reuses it, keeps the SAME GPU slot
        // (refs > 0) and writes its own body there, so the kept handles draw a different chunk's
        // bricks, not merely the pre-edit ones (GpuRetryFitTests.Refused_EditBurstAtFullPool_*).
        if (need > _gpuFreeTop + willFree)
        {
            for (int i = 0; i < _acqNew.Count; i++) if (_acqKept[i]) Unref(_acqNew[i]);
            ReleaseHolder(h);
            _lastRefusedNeed = _acqNew.Count;   // task 207: the holder holds nothing now, so a retry needs all of them
            return false;
        }
        // 4. Commit: release the previous set (its slots are free for the loop below), map the rest.
        ReleaseHolder(h);
        for (int i = 0; i < _acqNew.Count; i++)
        {
            if (_acqKept[i]) continue;
            int c = _acqNew[i];
            if (_gpuRefs[c]++ == 0) _gpuOfCpu[c] = _gpuFree[--_gpuFreeTop];   // a chunk lists a CPU slot once; guard anyway
        }
        if (_acqNew.Count > 0)
        {
            List<int> l = _held[h] ??= new List<int>(_acqNew.Count);
            l.AddRange(_acqNew);
        }
        int used = GpuPoolCapacity - _gpuFreeTop;
        if (used > GpuPoolPeakUsed) GpuPoolPeakUsed = used;
        return true;
    }

    private void ReleaseHolder(int h)
    {
        if (_gpuOfCpu == null) return;
        List<int> l = _held[h];
        if (l == null || l.Count == 0) return;
        for (int i = 0; i < l.Count; i++) Unref(l[i]);
        l.Clear();
    }

    private void Unref(int c)
    {
        if (--_gpuRefs[c] != 0) return;
        _gpuFree[_gpuFreeTop++] = _gpuOfCpu[c];
        _gpuOfCpu[c] = -1;
    }

    private void Refuse(int3 c)
    {
        if (_gpuRetryPending.Remove(c)) GpuPoolReRefusedTotal++;
        _gpuRefused.Add(c);
        _gpuRefusedNeed[c] = _lastRefusedNeed;
        GpuPoolRefusedTotal++;
        _gpuFreeAtRefusal = _gpuFreeTop;
    }

    /// c left the refused set through its own upload (landed or evicted).
    private void ForgetRefused(int3 c)
    {
        if (_gpuRefused.Remove(c)) _gpuRefusedNeed.Remove(c);
    }

    /// Start of UploadDirty: refused chunks go back in the dirty queue only as far as the
    /// free GPU bodies reach (task 207, owner Q-AB (a)). Before, ONE freed slot cleared the
    /// WHOLE refused set: up to ~1,250 re-uploads then waited in the budgeted queue holding
    /// the refusal's air, most were refused again, and the churn never settled (task 197).
    /// Now: nearest to the camera first, a chunk is re-queued (and leaves the refused set)
    /// only if the bodies it asked for at its refusal fit in what is free minus what earlier
    /// re-queued, still-queued chunks were promised; a chunk that does not fit stays refused
    /// (197's hand-over keeps drawing it) and a farther, smaller one may still go.
    /// Evicted chunks are forgotten (their clear runs anyway); a refused chunk now outside the
    /// box (and not a fluid-dir chunk) needs no body: it is re-queued to park, as before.
    /// Runs only when the free count, the promises or the camera chunk changed.
    private void RetryGpuRefused(ChunkStore store, int3 cameraChunk, ref UploadStats stats)
    {
        int promised = PurgeRetryPending();   // every pass: a promise ends once its upload ran
        if (_gpuRefused.Count == 0) return;
        if (!RetryOnlyWhatFits) { RetryAllRefused(store); return; }

        // Task 216: with view eviction the retry also runs when the view moved (new victims, new
        // requesters), and requesters (in view / 5x5) are ranked before the rest. Off = 207's retry.
        // Task 270b4 (PendingDirtyDemand, from agy/improvements, made distance-aware): bodies the
        // queued, non-refused dirty chunks will take, by their distance. A refused chunk is re-queued
        // only if its need fits after the queued chunks AT ITS DISTANCE OR NEARER (the upload pass
        // serves those first, so they would take the slots and refuse it again: the churn 207 counts
        // as re-refusals). Farther queued chunks never hold it back, so a refused chunk is not starved
        // by a long queue behind it (Gemini's version subtracted the whole queue).
        bool view = ViewEvictActive;
        int avail = _gpuFreeTop - promised;
        int demand = PendingDirtyDemand(store, cameraChunk);
        if (avail == _retryAvailSeen && demand == _retryDemandSeen && cameraChunk.Equals(_retryCamSeen) && (!view || _viewVersion == _retryViewSeen)) return;
        _retryAvailSeen = avail; _retryDemandSeen = demand; _retryCamSeen = cameraChunk; _retryViewSeen = view ? _viewVersion : -1;
        if (avail <= 0 && !view) return;

        _gpuRefusedScratch.Clear();
        _retryOthers.Clear();
        if (view)
        {
            foreach (int3 c in _gpuRefused)
                if (IsViewRequester(c, cameraChunk)) _gpuRefusedScratch.Add(c); else if (avail > 0) _retryOthers.Add(c);
            if (_gpuRefusedScratch.Count == 0 && _retryOthers.Count == 0) return;
        }
        else _gpuRefusedScratch.AddRange(_gpuRefused);
        _retryCam = cameraChunk;
        _retryOrder ??= (a, b) =>
        {
            int d = ChebyshevXZ(a, _retryCam).CompareTo(ChebyshevXZ(b, _retryCam));
            if (d != 0) return d;
            if (a.y != b.y) return a.y.CompareTo(b.y);
            if (a.z != b.z) return a.z.CompareTo(b.z);
            return a.x.CompareTo(b.x);
        };
        _gpuRefusedScratch.Sort(_retryOrder);
        int nRequesters = view ? _gpuRefusedScratch.Count : 0;
        if (_retryOthers.Count > 0) { _retryOthers.Sort(_retryOrder); _gpuRefusedScratch.AddRange(_retryOthers); }

        int promisedNow = 0, freedNow = 0;
        for (int i = 0; i < _gpuRefusedScratch.Count; i++)
        {
            int3 c = _gpuRefusedScratch[i];
            if (store.GetChunk(c) == null) { ForgetRefused(c); continue; }
            if (!InMirrorBox(c) && FluidDirEntryOf(c) < 0) { ForgetRefused(c); _dirtyChunks.Add(c); continue; }
            int need = _gpuRefusedNeed.TryGetValue(c, out int n) ? n : 0;
            if (_dirtyChunks.Contains(c)) { avail -= need; continue; }   // queued by an edit: its upload decides
            int ahead = demand == 0 ? 0 : _demandAtOrNearer[math.min(ChebyshevXZ(c, cameraChunk), DemandBuckets - 1)];
            if (need > avail - ahead)
            {
                // Task 216: a requester may make room from out-of-view, farther box chunks.
                if (i >= nRequesters || !InMirrorBox(c)) continue;       // stays refused, still handed over
                int f0 = _gpuFreeTop;
                if (!TryEvictForView(c, cameraChunk, need - (avail - ahead), ref stats)) continue;
                freedNow += _gpuFreeTop - f0;
                avail += _gpuFreeTop - f0;
                if (need > avail - ahead) continue;                       // freed less than counted (shared bodies)
                GpuViewEvictSavedTotal++;
            }
            avail -= need;
            ForgetRefused(c);
            _dirtyChunks.Add(c);
            _gpuRetryPending[c] = need;
            promisedNow += need;
            GpuPoolRetriesTotal++;
        }
        // = the next pass's (free - promised) while nothing changes: it then skips the sort.
        _retryAvailSeen += freedNow - promisedNow;
    }
    private readonly List<int3> _retryOthers = new List<int3>();   // task 216: non-requesters, after the requesters

    // Task 270b4: PendingDirtyDemand's output and cache.
    private const int DemandBuckets = 64;                     // Chebyshev XZ distances; farther ones count at 63
    private readonly int[] _demandAtOrNearer = new int[DemandBuckets];   // prefix sums: bodies queued at distance <= d
    private int _retryDemandSeen = -1;
    // Dense bricks of each chunk as of its last MarkDirty (content only changes through MarkDirty's callers:
    // SetVoxel's dirty sink, streaming inserts/evictions), so a queued chunk's 4,096-entry scan runs once per
    // mark, not once per pass. Entries die with MarkDirty or when PendingDirtyDemand finds them stale.
    private readonly Dictionary<int3, int> _denseOfDirty = new Dictionary<int3, int>();

    private void ForgetDenseCount(int3 c) { if (_denseOfDirty.Count > 0) _denseOfDirty.Remove(c); }

    /// Fills _demandAtOrNearer: per Chebyshev XZ distance from the camera, the GPU bodies the queued
    /// dirty chunks that will map a holder (resident, in the box or the fluid directory, not refused,
    /// not a retry with its own promise) need beyond what their holder already has. Sealed bricks are
    /// unknown until the upload stages them, so this over-counts them: a refused chunk waits a pass
    /// longer, it is never re-refused for it. Returns the total (0 = nothing queued needs bodies).
    private int PendingDirtyDemand(ChunkStore store, int3 cam)
    {
        System.Array.Clear(_demandAtOrNearer, 0, DemandBuckets);
        if (_dirtyChunks.Count <= _gpuRetryPending.Count) { if (_denseOfDirty.Count > 0) _denseOfDirty.Clear(); return 0; }
        if (_denseOfDirty.Count > 2 * _dirtyChunks.Count + 64)   // drop entries of chunks no longer queued
        {
            _gpuPendingScratch.Clear();
            foreach (var kv in _denseOfDirty) if (!_dirtyChunks.Contains(kv.Key)) _gpuPendingScratch.Add(kv.Key);
            for (int i = 0; i < _gpuPendingScratch.Count; i++) _denseOfDirty.Remove(_gpuPendingScratch[i]);
        }
        int total = 0;
        foreach (int3 c in _dirtyChunks)
        {
            if (_gpuRetryPending.ContainsKey(c) || _gpuRefused.Contains(c)) continue;
            Chunk ch = store.GetChunk(c);
            if (ch == null || ch.isUniform || ch.bricks == null) continue;
            int holder;
            if (InMirrorBox(c))
            {
                int s = ChunkSlot(c);
                holder = _slotHeld[s] && _slotOwner[s].Equals(c) ? s : -1;
            }
            else
            {
                int e = FluidDirEntryOf(c);
                if (e < 0) continue;   // parks, takes nothing
                holder = _chunkSlotCount + e;
            }
            if (!_denseOfDirty.TryGetValue(c, out int dense)) { dense = CountDenseBricks(ch); _denseOfDirty[c] = dense; }
            int already = 0;
            if (holder >= 0)
            {
                if (_held[holder] != null) already = _held[holder].Count;
                if (holder < _chunkSlotCount && SealActive && _sealedCountOfSlot != null) already += _sealedCountOfSlot[holder];
            }
            int net = dense - already;
            if (net <= 0) continue;
            _demandAtOrNearer[math.min(ChebyshevXZ(c, cam), DemandBuckets - 1)] += net;
            total += net;
        }
        for (int d = 1; d < DemandBuckets; d++) _demandAtOrNearer[d] += _demandAtOrNearer[d - 1];
        return total;
    }

    private static int CountDenseBricks(Chunk chunk)
    {
        int dense = 0;
        BrickHandle[] bricks = chunk.bricks;
        for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++)
            if ((bricks[i].data & 0x80000000u) != 0) dense++;
        return dense;
    }

    /// Ends the promises of re-queued chunks whose upload already ran (landed, refused again,
    /// parked, evicted: no longer dirty); returns the GPU bodies still promised.
    private int PurgeRetryPending()
    {
        if (_gpuRetryPending.Count == 0) return 0;
        int promised = 0;
        _gpuPendingScratch.Clear();
        foreach (var kv in _gpuRetryPending)
            if (!_dirtyChunks.Contains(kv.Key)) _gpuPendingScratch.Add(kv.Key);
            else promised += kv.Value;
        for (int i = 0; i < _gpuPendingScratch.Count; i++) _gpuRetryPending.Remove(_gpuPendingScratch[i]);
        return promised;
    }

    /// The pre-207 retry (`_rf0` arm only): one freed slot re-queues every refused chunk.
    private void RetryAllRefused(ChunkStore store)
    {
        _retryAvailSeen = -1;
        if (_gpuFreeTop <= _gpuFreeAtRefusal) return;
        _gpuRefusedScratch.Clear();
        _gpuRefusedScratch.AddRange(_gpuRefused);
        _gpuRefused.Clear();
        _gpuRefusedNeed.Clear();
        foreach (int3 c in _gpuRefusedScratch)
            if (store.GetChunk(c) != null) { _dirtyChunks.Add(c); _gpuRetryPending[c] = 0; GpuPoolRetriesTotal++; }   // tracked for the re-refusal count
        _gpuFreeAtRefusal = _gpuFreeTop;
    }

    /// Uploads the bodies of _dirtyBrickSlots (CPU slots) at their GPU slots,
    /// coalescing pairs consecutive on BOTH sides into one write.
    private int UploadDirtyBrickBodiesMapped(NativeArray<uint> asUints, ref UploadStats stats)
    {
        _bodyPairs.Clear();
        for (int i = 0; i < _dirtyBrickSlots.Count; i++)
        {
            int c = _dirtyBrickSlots[i];
            int g = _gpuOfCpu[c];
            if (g >= 0) _bodyPairs.Add(((long)g << 32) | (uint)c);
        }
        _bodyPairs.Sort();
        stats.brickSlots = _bodyPairs.Count;

        int bytes = 0, k = 0;
        while (k < _bodyPairs.Count)
        {
            int g0 = (int)(_bodyPairs[k] >> 32), c0 = (int)(uint)_bodyPairs[k];
            int n = 1;
            k++;
            while (k < _bodyPairs.Count)
            {
                int g = (int)(_bodyPairs[k] >> 32), c = (int)(uint)_bodyPairs[k];
                if (g == g0 + n - 1 && c == c0 + n - 1) { k++; continue; }   // duplicate
                if (g != g0 + n || c != c0 + n) break;
                n++; k++;
            }
            WriteBrickRunAt(asUints, c0 * 128, g0 * 128, n * 128, ref stats);
            stats.brickRuns++;
            bytes += n * 128 * 4;
        }
        _dirtyBrickSlots.Clear();
        return bytes;
    }

    // --- CPU SHADOW of the two GPU buffers (tests: the suite runs -nographics and
    // GraphicsBuffer.GetData reads zeros there). Off unless EnableCpuShadow.
    private uint[] _shadowClip, _shadowBodies;

    /// Test hook: keep a managed copy of every ClipmapBuffer / BrickDataBuffer write,
    /// which ClipmapValidator then reads instead of the GPU.
    public void EnableCpuShadow()
    {
        _shadowClip = new uint[ClipmapBuffer.count];
        _shadowBodies = new uint[BrickDataBuffer.count];
    }

    /// Test hook: overwrite one word of a body in the shadow (an injected mismatch).
    public void DebugPokeShadowBody(int gpuSlot, int word, uint value) => _shadowBodies[gpuSlot * 128 + word] = value;

    /// Test hook: swap two CPU slots' GPU slots in the table without uploading (a table mix-up).
    public void DebugSwapTable(int cpuA, int cpuB)
        => (_gpuOfCpu[cpuA], _gpuOfCpu[cpuB]) = (_gpuOfCpu[cpuB], _gpuOfCpu[cpuA]);

    /// What the GPU clipmap holds (the shadow when enabled), for the validator.
    public void ReadClipmapForValidation(uint[] dst)
    {
        if (_shadowClip != null) System.Array.Copy(_shadowClip, dst, dst.Length);
        else ClipmapBuffer.GetData(dst);
    }

    /// What BrickDataBuffer holds in [firstUint, firstUint + count), for the validator.
    public void ReadBodiesForValidation(uint[] dst, int firstUint, int count)
    {
        if (_shadowBodies != null) System.Array.Copy(_shadowBodies, firstUint, dst, 0, count);
        else BrickDataBuffer.GetData(dst, 0, firstUint, count);
    }
}
