// ==========================================
// Assets/CoreEngine/Memory/ChunkStore.cs
//
// PHASE 4 REVISION. §12's freeze commitment applies: "when a phase passes, its
// public interface freezes -- IWorldQuery.GetVoxel, IEditService.SetVoxel ...
// Bug fixes and additive hooks to a passed system's internals are normal and
// expected -- the rule forbids REDESIGN, not EDITING."
//
// GetVoxel and SetVoxel below are UNCHANGED in signature and behaviour, byte
// for byte in their hot paths. Everything Phase 4 needs is additive: a window
// origin, a configurable window size, residency queries, and an eviction path.
//
// ---------------------------------------------------------------------------
// WHY THE INDEX MATH DID NOT NEED TO CHANGE (the important part)
// ---------------------------------------------------------------------------
// The obvious expectation is that a sliding window forces GetFlatIndex to
// become origin-relative. It does not, and understanding why matters because
// the SHADER's equivalent read genuinely DOES need the origin.
//
// §3.3 indexes the ring by `(ChunkCoord - windowOrigin) & windowMask` per axis.
// For power-of-two window dims the subtraction is a no-op under the mask --
// (c - o) & m and c & m differ only by a constant rotation of the ring, and
// both map each world coord to exactly one slot. So the raw `coord & mask` this
// file already used is a valid ring index for ANY origin.
//
// What the origin is actually needed for is deciding whether a coord is INSIDE
// the window at all, because masking alone silently aliases everything outside
// it back in. On the CPU that aliasing is already caught: GetChunk verifies
// `c.coord.Equals(chunkCoord)` before returning. The GPU has no such identity
// check -- a clipmap entry is 4 bytes with no coord in it -- which is exactly
// why PHASE_3_COMPLETION.md §6.2's phantom terrain existed, and why the shader
// needs `_WindowOriginBricks` while this file does not.
//
// Recording that asymmetry explicitly, because "the CPU didn't need the fix so
// the GPU probably doesn't either" is a very easy and very expensive wrong
// conclusion to reach here.
//
// ---------------------------------------------------------------------------
// ConfigureWindow (NEW) -- fixing a latent coupling the Phase 4 run exposed
// ---------------------------------------------------------------------------
// This store used to take its ring dimensions from EngineConfig unconditionally.
// That made every caller's window size implicitly global, including callers
// that declare their own -- the raymarch oracle tests build synthetic worlds up
// to 64x256x64 bricks (16 chunks tall) and simply assumed the global was at
// least that big. It always was, so nothing ever failed, until
// WINDOW_CHUNKS_Y was lowered to 2 and 53 tests died at once on
// `Insert of chunk int3(0,2,0) would overwrite live chunk int3(0,0,0)`.
//
// That is the same shape as the bug ClipmapValidator's own header records:
// several files each holding a private copy of the window size and only
// accidentally agreeing. ConfigureWindow lets a caller state its window
// explicitly instead of inheriting one.
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using VoxelEngine.Memory;

public class ChunkStore : IWorldQuery, IEditService, IVoxelResidency
{
    /// Preallocated so eviction's run-detection allocates nothing on the
    /// streaming path (§0.1 invariant 3).
    private readonly System.Collections.Generic.List<int> _evictScratch =
        new System.Collections.Generic.List<int>(EngineConfig.BRICKS_PER_CHUNK);

    private Chunk[] _residentWindow;
    // Task 270b5 (from agy/improvements): every resident chunk in one compact
    // list (swap-remove on evict), so a walk over the residents costs
    // ResidentCount, not every ring slot (16,384 at 32x16x32), and allocates no
    // iterator. _residentListIndex[ring slot] = the chunk's index in the list.
    private int[] _residentListIndex;
    private readonly List<Chunk> _residentList = new List<Chunk>();
    private int3 _windowMask;
    private int3 _windowDims;

    private readonly BrickDataPool _brickPool;
    private readonly ChunkHandleAllocator _handleAllocator;

    // Window origin in CHUNK coords: the minimum corner of the resident box.
    // Mutated ONLY by StreamManager (§3.2 single-writer). Starts at zero so
    // Phase 2/3 scenes, which never move the window, behave identically.
    private int3 _windowOrigin;

    // Live count of resident chunks. Maintained incrementally rather than by
    // scanning every slot, since the pool-pressure valve (§3.6) and the rig's
    // per-frame reporting both want it every frame.
    private int _residentCount;

    // Dense bricks currently held by resident chunks. Tracked here rather than
    // derived from BrickDataPool because the pool's free-stack depth also counts
    // bricks held by cascade pools and by scratch pools used for baseline
    // regeneration -- mixing those would make the §3.6 high-water test fire
    // against the wrong number.
    private int _denseBricksHeld;

    public int3 WindowOrigin => _windowOrigin;
    public int3 WindowDims => _windowDims;
    public int ResidentCount => _residentCount;
    public int DenseBricksHeld => _denseBricksHeld;
    /// The brick bodies (read-only use: the shell streamer's edit-summary snapshot copies from it).
    public BrickDataPool BrickPool => _brickPool;

    /// Amendment 8.15 §5 "Live" (task 93a): null = no edit marks (shells off;
    /// SetVoxel is then exactly as before). Set: SetVoxel marks the edited brick
    /// in Chunk.editMask and tells the sink once per chunk (IChunkEditSink).
    public IChunkEditSink EditSink;
    /// > 0 while an EDIT OP is being applied to resident chunks (EditOps.Record,
    /// StreamManager's catch-up): ops are already in the shells (tasks 81/82),
    /// so those writes are not marked. Main thread, like SetVoxel.
    public int EditMarksMuted;

    /// Inclusive-min, EXCLUSIVE-max chunk bounds of the resident window.
    public int3 WindowMinChunk => _windowOrigin;
    public int3 WindowMaxChunkExclusive => _windowOrigin + _windowDims;

    public ChunkStore(BrickDataPool brickPool, ChunkHandleAllocator handleAllocator)
        : this(brickPool, handleAllocator,
               new int3(EngineConfig.WINDOW_CHUNKS_XZ, EngineConfig.WINDOW_CHUNKS_Y, EngineConfig.WINDOW_CHUNKS_XZ))
    { }

    public ChunkStore(BrickDataPool brickPool, ChunkHandleAllocator handleAllocator, int3 windowChunks)
    {
        _brickPool = brickPool;
        _handleAllocator = handleAllocator;
        AllocateWindow(windowChunks);
        _windowOrigin = int3.zero;
    }

    /// Resize the ring. Legal only while the store is EMPTY -- resizing with
    /// chunks resident would silently re-map every occupied slot, which is the
    /// aliasing failure this class exists to prevent.
    ///
    /// Intended for callers that declare their own window (the raymarch oracle
    /// tests' synthetic worlds, chiefly) so they stop inheriting
    /// EngineConfig's. Production code should pass the window to the
    /// constructor instead.
    public void ConfigureWindow(int3 windowChunks)
    {
        if (_residentCount != 0)
            throw new InvalidOperationException(
                $"[ChunkStore] ConfigureWindow called with {_residentCount} chunks resident. " +
                "Resizing the ring re-maps every occupied slot; configure the window before inserting.");

        AllocateWindow(windowChunks);
    }

    private void AllocateWindow(int3 windowChunks)
    {
        // Window dimensions must be powers of two for bitwise masking (§3.3,
        // §4.3). Asserted rather than assumed: a non-power-of-two does not fail
        // loudly, it aliases silently, and silent aliasing in the ring is the
        // same failure shape as §6.2's phantom terrain.
        RequirePowerOfTwo(windowChunks.x, "windowChunks.x");
        RequirePowerOfTwo(windowChunks.y, "windowChunks.y");
        RequirePowerOfTwo(windowChunks.z, "windowChunks.z");

        _windowDims = windowChunks;
        _windowMask = windowChunks - new int3(1, 1, 1);
        int slots = windowChunks.x * windowChunks.y * windowChunks.z;
        _residentWindow = new Chunk[slots];
        _residentListIndex = new int[slots];
        _residentList.Clear();
        _residentCount = 0;
        _denseBricksHeld = 0;
    }

    private static void RequirePowerOfTwo(int value, string name)
    {
        if (value <= 0 || (value & (value - 1)) != 0)
            throw new InvalidOperationException(
                $"[ChunkStore] {name} = {value} is not a power of two. §3.3/§4.3 require power-of-two " +
                "window dimensions: the resident ring is addressed by (coord & (dim-1)) per axis, and a " +
                "non-power-of-two makes that mask alias coords onto wrong slots silently rather than failing.");
    }

    // =========================================================================
    // Ring addressing
    // =========================================================================

    private int GetFlatIndex(int3 chunkCoord)
    {
        // Toroidal ring-buffer masking per axis (§3.3). Origin-independent by
        // construction -- see the file header for why this is correct under a
        // sliding window and why the GPU's equivalent read is not.
        int3 wrapped = chunkCoord & _windowMask;
        return wrapped.x + _windowDims.x * (wrapped.y + _windowDims.y * wrapped.z);
    }

    /// Is this chunk coord inside the current window box? This is the check
    /// masking alone cannot do. StreamManager uses it to decide admission and
    /// eviction; the acceptance rig uses it to distinguish "unloaded" from
    /// "air", which GetVoxel deliberately cannot (see GetVoxel's note).
    public bool IsInWindow(int3 chunkCoord)
    {
        int3 rel = chunkCoord - _windowOrigin;
        return rel.x >= 0 && rel.x < _windowDims.x
            && rel.y >= 0 && rel.y < _windowDims.y
            && rel.z >= 0 && rel.z < _windowDims.z;
    }

    public bool IsResident(int3 chunkCoord) => GetChunk(chunkCoord) != null;

    /// StreamManager only (§3.2). Moving the origin does not touch any slot:
    /// chunks now outside the box keep occupying their ring slots until they are
    /// explicitly evicted, and GetChunk's identity check keeps them unreachable
    /// from any coord that isn't theirs in the meantime. That is intentional --
    /// it lets StreamManager slide the window first and then drain evictions
    /// across several frames under MAX_CHUNK_SAVES_PER_FRAME, rather than being
    /// forced to do all the freeing in the crossing frame.
    public void SetWindowOrigin(int3 newOrigin) => _windowOrigin = newOrigin;

    // =========================================================================
    // Residency
    // =========================================================================

    public void InsertChunk(Chunk chunk)
    {
        int flat = GetFlatIndex(chunk.coord);

        // A slot occupied by a DIFFERENT chunk means either an insert over a
        // live chunk without evicting it (the memory-creep failure signature
        // §13 Phase 4 names), or a window too small for the caller's world.
        // Both are silent data corruption if allowed through.
        Chunk existing = _residentWindow[flat];
        if (existing != null && !existing.coord.Equals(chunk.coord))
            throw new InvalidOperationException(
                $"[ChunkStore] Insert of chunk {chunk.coord} would overwrite live chunk {existing.coord} " +
                $"in ring slot {flat} (window {_windowDims}). Either a chunk left residency without going " +
                "through EvictChunk (§4.5), or this store's window is smaller than the world being " +
                "inserted -- if the caller has its own window size, pass it to the constructor or " +
                "ConfigureWindow instead of inheriting EngineConfig's.");

        if (existing == null)
        {
            _residentCount++;
            _residentListIndex[flat] = _residentList.Count;
            _residentList.Add(chunk);
        }
        else
        {
            _denseBricksHeld -= CountDenseBricks(existing); // same coord: re-insert, old accounting drops
            _residentList[_residentListIndex[flat]] = chunk;
        }

        _residentWindow[flat] = chunk;
        _denseBricksHeld += CountDenseBricks(chunk);

        // §7.2's wake signal, built at the ONE point a fully-formed chunk enters
        // residency. Generation and delta-apply both arrive here, and delta
        // decode writes straight into the chunk's bricks rather than through
        // SetVoxel, so hooking the writer alone would miss every reloaded edit.
        // Rebuilding here also means the mask is derived rather than persisted,
        // which keeps the frozen D.1 delta format untouched.
        RebuildFluidTileMask(chunk);

        // Task 93a: a chunk that arrives edited (D.1 records -> editMask, on the
        // loading worker) is summarised like one edited in place.
        if (EditSink != null && chunk.editMask != null)
        {
            chunk.editPending = true;
            EditSink.ChunkEdited(chunk.coord);
        }
    }

    public Chunk GetChunk(int3 chunkCoord)
    {
        int flatIndex = GetFlatIndex(chunkCoord);
        Chunk c = _residentWindow[flatIndex];

        // The identity check is what makes toroidal masking safe on the CPU.
        // Do not remove it as an "optimization": without it, any coord outside
        // the window silently reads a different chunk's data.
        if (c != null && c.coord.Equals(chunkCoord))
        {
            return c;
        }
        return null;
    }

    /// §4.5 eviction: free the inlined BrickHandle[4096] array and return the
    /// chunk's dense bricks to the Brick Data free-list.
    ///
    /// Returns the number of dense bricks reclaimed, so StreamManager can report
    /// it and the rig can assert the pool returns to its pre-traversal level
    /// ("memory flat over 10 minutes -- any creep is a leak", §13).
    ///
    /// Does NOT save the delta. Saving is a separate, earlier step in the state
    /// machine (Resident->Saving->Unloaded); folding it in here would let a
    /// caller skip it by calling the wrong method.
    public int EvictChunk(int3 chunkCoord)
    {
        Chunk chunk = GetChunk(chunkCoord);
        if (chunk == null) return 0;

        int freed = 0;

        if (!chunk.isUniform && chunk.bricks != null)
        {
            // FREE AS RUNS, not ~460 single-slot inserts. A chunk admitted as
            // one contiguous range must come back as one, or the run structure
            // this design depends on is shredded on the first eviction. Collect,
            // sort, emit maximal consecutive spans.
            _evictScratch.Clear();
            for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++)
            {
                uint data = chunk.bricks[i].data;
                if ((data & 0x80000000u) != 0) _evictScratch.Add((int)(data & 0x3FFFFFFFu));
            }
            freed = _evictScratch.Count;
            if (freed > 0)
            {
                _evictScratch.Sort();
                int runStart = _evictScratch[0], runLen = 1;
                for (int i = 1; i < _evictScratch.Count; i++)
                {
                    if (_evictScratch[i] == runStart + runLen) { runLen++; continue; }
                    _brickPool.FreeRange(runStart, runLen);
                    runStart = _evictScratch[i]; runLen = 1;
                }
                _brickPool.FreeRange(runStart, runLen);
            }

            // Handle array goes back to the pooled allocator, which clears it on
            // return (guarding against the handle-ghosting §3.3 warns about when
            // arrays are recycled).
            _handleAllocator.Free(chunk.bricks);
            chunk.bricks = null;
        }

        int flat = GetFlatIndex(chunkCoord);
        int idx = _residentListIndex[flat], lastIdx = _residentList.Count - 1;
        if (idx != lastIdx)
        {
            Chunk moved = _residentList[lastIdx];
            _residentList[idx] = moved;
            _residentListIndex[GetFlatIndex(moved.coord)] = idx;
        }
        _residentList.RemoveAt(lastIdx);
        _residentWindow[flat] = null;
        _residentCount--;
        _denseBricksHeld -= freed;
        return freed;
    }

    /// Iterates every resident chunk. Used by the coalesce scheduler, the LRU
    /// scan, and the rig's census. The order is NOT spatial (nor, since task
    /// 270b5, the ring order: admission order with swap-removes) -- callers
    /// needing distance ordering, or any fixed order, must sort.
    /// A read-only view of the LIVE list: evicting or inserting inside a foreach
    /// over it throws (List's version check) -- copy the coords first, as every
    /// caller that evicts already does.
    public ResidentView ResidentChunks() => new ResidentView(_residentList);

    /// Zero-allocation foreach (List's struct enumerator); IEnumerable for LINQ / copies.
    public readonly struct ResidentView : IEnumerable<Chunk>
    {
        private readonly List<Chunk> _list;
        internal ResidentView(List<Chunk> list) { _list = list; }
        public int Count => _list.Count;
        public Chunk this[int i] => _list[i];
        public List<Chunk>.Enumerator GetEnumerator() => _list.GetEnumerator();
        IEnumerator<Chunk> IEnumerable<Chunk>.GetEnumerator() => _list.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _list.GetEnumerator();
    }

    // =========================================================================
    // Pool pressure (§3.6's LRU valve)
    // =========================================================================

    /// True once dense-brick usage passes the high-water mark, meaning
    /// StreamManager should LRU-evict the coldest resident chunk BEFORE
    /// servicing the next edit. §3.6: "the triggering edit always succeeds --
    /// you push the eviction radius inward, never fail."
    public bool IsUnderPoolPressure => _denseBricksHeld >= (HighWaterBricksOverride >= 0
        ? HighWaterBricksOverride : EngineConfig.BrickPoolHighWaterBricks);

    /// V2: a store over a pool LARGER than EngineConfig.BRICK_POOL_CAP (the
    /// vertically streamed sizeClass 2 world) states its own §3.6 high-water
    /// mark; otherwise the valve would fire at the flat world's threshold.
    /// -1 (default): EngineConfig's, exactly as before.
    public int HighWaterBricksOverride = -1;

    public float PoolUtilisation => _brickPool.Capacity > 0
        ? _denseBricksHeld / (float)_brickPool.Capacity
        : 0f;

    private static int CountDenseBricks(Chunk chunk)
    {
        if (chunk.isUniform || chunk.bricks == null) return 0;
        int n = 0;
        for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++)
            if ((chunk.bricks[i].data & 0x80000000u) != 0) n++;
        return n;
    }

    // =========================================================================
    // FROZEN API (§12) -- GetVoxel / SetVoxel. Behaviour unchanged from Phase 1.
    // =========================================================================

    public byte GetVoxel(int3 worldVoxelCoord)
    {
        int3 chunkCoord = CoordMath.VoxelToChunk(worldVoxelCoord);
        Chunk chunk = GetChunk(chunkCoord);

        // 1. Chunk uniform check
        //
        // A null chunk returns air, and that is DELIBERATELY ambiguous with real
        // air: the raymarcher, the CPU oracle and physics all want "there is
        // nothing solid here", and an unloaded chunk satisfies that. Callers
        // that must distinguish "unloaded" from "air" -- the acceptance rig's
        // false-miss hunt, chiefly, which would otherwise score every
        // out-of-window ray as a defect -- ask IsResident/IsInWindow instead.
        // Changing this return would be a redesign of a frozen API (§12).
        if (chunk == null) return 0;
        if (chunk.isUniform) return chunk.uniformMaterial;

        int3 localBrick = CoordMath.LocalBrickIndex3D(CoordMath.VoxelToBrick(worldVoxelCoord));
        int brickFlatIndex = CoordMath.LocalBrickIndex(localBrick);

        uint handleData = chunk.bricks[brickFlatIndex].data;
        bool isDense = (handleData & 0x80000000) != 0;

        // 2. Brick uniform check
        if (!isDense)
        {
            return (byte)(handleData & 0xFF);
        }

        // 3. Dense body read
        int poolIndex = (int)(handleData & 0x3FFFFFFF);
        int3 localVoxel = CoordMath.LocalVoxelIndex3D(worldVoxelCoord);
        int voxelFlatIndex = CoordMath.LocalVoxelIndex(localVoxel);

        return _brickPool.RawData[(poolIndex * 512) + voxelFlatIndex];
    }

    public void SetVoxel(int3 worldVoxelCoord, byte material)
    {
        int3 chunkCoord = CoordMath.VoxelToChunk(worldVoxelCoord);
        Chunk chunk = GetChunk(chunkCoord);

        if (chunk == null) return; // Cannot edit unloaded chunks

        // 1. Chunk uniform check and expansion
        if (chunk.isUniform)
        {
            if (chunk.uniformMaterial == material) return; // No-op fast path

            chunk.isUniform = false;
            chunk.bricks = _handleAllocator.Alloc();

            for (int i = 0; i < 4096; i++)
            {
                chunk.bricks[i].data = chunk.uniformMaterial;
            }
        }

        int3 localBrick = CoordMath.LocalBrickIndex3D(CoordMath.VoxelToBrick(worldVoxelCoord));
        int brickFlatIndex = CoordMath.LocalBrickIndex(localBrick);

        uint handleData = chunk.bricks[brickFlatIndex].data;
        bool isDense = (handleData & 0x80000000) != 0;

        // 2. Brick uniform check and expansion
        if (!isDense)
        {
            byte brickMaterial = (byte)(handleData & 0xFF);
            if (brickMaterial == material) return; // No-op fast path

            // ALLOCATE NEAR THIS CHUNK'S OWN BRICKS.
            //
            // This is the path §0.3 review identified as the hole in the
            // contiguity argument: a brick that coalesced to uniform (§4.5)
            // while its chunk stayed resident is re-densified HERE by an
            // ordinary dig, and a plain Alloc() would hand back a slot from the
            // bottom of the pool, nowhere near the rest of this chunk. Measured
            // over 4000 resident-edit cycles, unhinted allocation degrades
            // contiguity to runs/slots 0.4899 -- worse than the 0.224 that
            // shipped before any of this work. Hinting from a neighbouring
            // dense brick of the SAME chunk holds it at 0.0205.
            //
            // The scan is bounded and cheap: it walks outward from this brick
            // and stops at the first dense neighbour, which in a populated
            // chunk is almost always within a few steps. Falls back to plain
            // Alloc() when the chunk has no dense brick yet (nothing to be near).
            int hint = -1;
            for (int d = 1; d <= 64 && hint < 0; d++)
            {
                int lo = brickFlatIndex - d, hi = brickFlatIndex + d;
                if (lo >= 0 && (chunk.bricks[lo].data & 0x80000000u) != 0)
                    hint = (int)(chunk.bricks[lo].data & 0x3FFFFFFFu);
                else if (hi < EngineConfig.BRICKS_PER_CHUNK &&
                         (chunk.bricks[hi].data & 0x80000000u) != 0)
                    hint = (int)(chunk.bricks[hi].data & 0x3FFFFFFFu);
            }
            int poolIndex = hint >= 0 ? _brickPool.AllocNear(hint) : _brickPool.Alloc();
            int startOffset = poolIndex * 512;

            NativeArray<byte> rawData = _brickPool.RawData;
            for (int i = 0; i < 512; i++)
            {
                rawData[startOffset + i] = brickMaterial;
            }

            chunk.bricks[brickFlatIndex].data = 0x80000000 | (uint)poolIndex;
            handleData = chunk.bricks[brickFlatIndex].data;

            // Dense-brick accounting for the §3.6 valve. Incremented here
            // because this is the only place SetVoxel can force a brick dense.
            _denseBricksHeld++;
        }

        // 3. Write Voxel
        int poolIdx = (int)(handleData & 0x3FFFFFFF);
        int3 localVoxel = CoordMath.LocalVoxelIndex3D(worldVoxelCoord);
        int voxelFlatIndex = CoordMath.LocalVoxelIndex(localVoxel);

        NativeArray<byte> finalData = _brickPool.RawData;
        int flat = (poolIdx * 512) + voxelFlatIndex;
        byte previous = finalData[flat];
        finalData[flat] = material;

        // 3b. §7.2's wake signal (DESIGN_NOTE_7_2 §9). THIS IS THE ONLY TERRAIN
        // WRITER, which is what makes one hook here sufficient -- delta-apply
        // and every edit path funnel through it.
        //
        // ASYMMETRIC ON PURPOSE. Setting is exact and costs one OR. Clearing
        // correctly needs a scan of the tile's 64 bricks, and a pour writes Air
        // to vacated cells constantly, so doing it here would put a brick scan
        // on the hot path. The suspicion is recorded instead and resolved off
        // the write path -- safe, because a stale SET costs one acquire-and-free
        // while a missed set is fluid that never wakes again.
        if (MaterialRules.IsMobile(material))
            chunk.fluidTileMask |= ChunkFluidMask.BitFor(worldVoxelCoord);
        else if (MaterialRules.IsMobile(previous))
            chunk.fluidTileDirty |= ChunkFluidMask.BitFor(worldVoxelCoord);

        // 4. Mark dirty for clipmap upload and delta save
        chunk.dirty = true;
        chunk.deltaDirty = true;

        // 5. Task 93a: a player edit the shells must summarise (8.15 §5 "Live").
        // An op write (muted) marks no brick, but a chunk already summarised is
        // re-summarised: the op may have changed its edited bricks.
        if (EditSink != null) MarkEdited(chunk, brickFlatIndex, EditMarksMuted == 0);
    }

    /// Marks brick `brickFlatIndex` of `chunk` edited (if `mark`); tells the sink on
    /// the first change since its last snapshot (Chunk.editPending).
    private void MarkEdited(Chunk chunk, int brickFlatIndex, bool mark)
    {
        if (mark)
        {
            var m = chunk.editMask ??= new ulong[EngineConfig.BRICKS_PER_CHUNK >> 6];
            m[brickFlatIndex >> 6] |= 1UL << (brickFlatIndex & 63);
        }
        else if (chunk.editMask == null) return;
        if (chunk.editPending) return;
        chunk.editPending = true;
        EditSink.ChunkEdited(chunk.coord);
    }

    /// Recomputes a chunk's fluid-tile mask from its actual contents.
    ///
    /// Called after generation and after a delta is applied -- the two points
    /// where a chunk's voxels arrive wholesale rather than one at a time. The
    /// mask is derived state, so this is what makes an evicted-and-reloaded
    /// chunk correct without persisting anything into the frozen D.1 format.
    public void RebuildFluidTileMask(Chunk chunk)
    {
        if (chunk == null) return;
        chunk.fluidTileMask = ChunkFluidMask.Rebuild(chunk, _brickPool);
        chunk.fluidTileDirty = 0UL;
    }

    /// Resolves suspected-stale SET bits, at most `budget` tiles per call.
    ///
    /// OFF THE WRITE PATH AND BUDGETED, because clearing one tile scans up to 64
    /// bricks and a draining pour dirties tiles faster than it is worth chasing.
    /// Falling behind is harmless in the safe direction: the bit stays set, the
    /// tile is acquired and immediately freed by §3.10's empty-release.
    public int ResolveDirtyFluidTiles(Chunk chunk, int budget = 4)
    {
        if (chunk == null || chunk.fluidTileDirty == 0UL) return 0;

        int done = 0;
        for (int bit = 0; bit < ChunkFluidMask.TILES_PER_CHUNK && done < budget; bit++)
        {
            ulong b = 1UL << bit;
            if ((chunk.fluidTileDirty & b) == 0UL) continue;

            int3 tile = new int3(bit & 3, (bit >> 2) & 3, (bit >> 4) & 3);
            chunk.fluidTileMask = ChunkFluidMask.RebuildTile(chunk, _brickPool, tile,
                                                             chunk.fluidTileMask);
            chunk.fluidTileDirty &= ~b;
            done++;
        }
        return done;
    }

    /// Coalescing (§4.5) frees dense bricks outside SetVoxel, so it reports back
    /// here rather than letting the valve's accounting drift.
    public void NotifyDenseBricksFreed(int count) => _denseBricksHeld -= count;

    /// A chunk that coalesced all the way to uniform hands its handle array back
    /// here. Coalescer deliberately does not do this itself -- its own comment
    /// says "the calling streaming/eviction system is responsible for returning
    /// chunk.bricks back to the ChunkHandleAllocator to avoid tight coupling",
    /// and this is that caller.
    public void ReleaseHandleArray(Chunk chunk)
    {
        if (chunk.bricks == null) return;
        _handleAllocator.Free(chunk.bricks);
        chunk.bricks = null;
    }
}