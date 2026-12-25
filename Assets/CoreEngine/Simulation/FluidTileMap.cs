// ==========================================
// Assets/CoreEngine/Simulation/FluidTileMap.cs
//
// §7.2's ACTIVE SET, made sparse. The CPU half of DESIGN_NOTE_7_2.
//
// WHY THIS EXISTS. FluidGpuSimulation allocated ONE dense per-cell buffer set
// for its whole region -- 16 B/cell, measured. For §7.4's radius to gate
// anything the region must exceed the radius, and the shipped
// FLUID_ACTIVE_RADIUS_VOXELS = 1280 needs a 2048^3 region: 8.6e9 cells,
// 137 GB. So the radius was inert by construction at every size that can exist.
//
// The saving is NOT from tiling the radius -- a sphere of r=1280 is ~8.8e9
// voxels however it is sliced. It is from SPARSITY: only tiles that actually
// contain fluid are instantiated, so memory becomes O(fluid present) and stops
// being O(r^3) entirely. The radius then does its real job, bounding
// SIMULATION cost by gating which tiles stay resident.
//
// THE SHAPE IS DELIBERATELY THE ONE THIS PROJECT ALREADY PROVES: a toroidal
// directory over a bounded window (ChunkStore's ring) plus a hard-capped pool
// of fixed-size units (BrickDataPool), with units freed the instant they hold
// nothing -- §3.10's Volatile rule, immediate, never the lazy §4.5 coalescer.
//
// PURE CPU, NO GPU TYPES, ON PURPOSE. Everything here is testable without a
// device, which is the only reason the aliasing and lifetime rules below can be
// mutation-checked at all.

using System;
using Unity.Mathematics;

namespace VoxelEngine.Simulation
{
    public sealed class FluidTileMap
    {
        public const int NO_TILE = -1;

        /// Tile edge in voxels. MUST divide CHUNK_EDGE_VOXELS (128).
        ///
        /// THIS IS A CORRECTNESS PROPERTY, NOT A CONVENIENCE. Chunk boundaries
        /// sit at multiples of 128; a tile spanning [kT, (k+1)T) with T | 128
        /// therefore lies wholly inside ONE chunk, so residency is decidable per
        /// tile. The old fixed region straddled chunks by design, and that is
        /// exactly the shape that silently destroyed 7 water voxels of 52 in
        /// Phase 5d with StaleOpsDropped reading 0. This removes the CLASS of
        /// that bug; §9.4's per-op guard still handles the TIMING case, because
        /// an op is decided a frame or more before it is applied.
        public readonly int TileEdge;
        public readonly int TileShift;
        public readonly int TileCells;

        /// Ring size in TILES, per axis. Powers of two. Since task 270b3 NOTHING IS
        /// STORED BY RING (the directory is the hash below); it is RadiusFitsRing's bound.
        ///
        /// §6.2: a non-power-of-two does not fail loudly, it ALIASES SILENTLY.
        /// That exact bug ("phantom terrain") has already happened once here.
        public readonly int3 RingDimsTiles;
        public readonly int TileCapacity;

        /// Buckets of the open-addressed tile directory: a power of two >= 4 x the
        /// pool (load <= 0.25, so a chain always meets an empty bucket), at least
        /// 4,096 = 64 KB. The 128^3 ring it replaced was 8 MB on the GPU, 32 MB on
        /// the CPU and 8 MB of upload scratch.
        public readonly int HashSize;
        public int HashMask => _hashMask;

        /// Monotonic version incremented whenever tile residency changes
        /// (Acquire, Release). Lets FluidGpuSimulation skip uploading
        /// the tile directory on ticks where residency did not change.
        public long TileDirectoryVersion { get; private set; }

        private readonly int _hashMask;
        private readonly int4[] _hashTable;     // .xyz = tile coord, .w = slot or NO_TILE
        private readonly int3[] _slotCoord;     // slot -> its tile coord
        private readonly bool[] _slotOccupied;  // slot -> true iff currently resident
        private readonly int[] _slotLive;       // slot -> live fluid cells (the §3.10 count)
        private readonly long[] _slotLastActive; // slot -> Clock of the last op/wake in it (AwakeOnly)
        private readonly int[] _freeSlots;
        private int _freeCount;

        private readonly int3 _ringMask;
        private readonly int _shiftY, _shiftZ;

        /// Direct view of the tombstone-free hash table for zero-copy GPU upload.
        internal int4[] HashTableData => _hashTable;

        public int ResidentTiles { get; private set; }
        public int PeakResidentTiles { get; private set; }
        public long TilesAcquiredTotal { get; private set; }
        public long TilesReleasedTotal { get; private set; }

        /// Times a tile could not be created because the pool was full.
        /// A GUARDED NO-OP, never an invalid write: the fluid stays where it is
        /// and the terrain byte is untouched, exactly as §7.7 requires of
        /// promotion underflow. Counted because a silent one is how the
        /// scratch-pool leak hid for eight days.
        public int PoolExhaustionsTotal { get; private set; }

        public FluidTileMap(int tileEdge, int3 ringDimsTiles, int tileCapacity)
        {
            RequirePow2(tileEdge, nameof(tileEdge));
            RequirePow2(ringDimsTiles.x, "ringDimsTiles.x");
            RequirePow2(ringDimsTiles.y, "ringDimsTiles.y");
            RequirePow2(ringDimsTiles.z, "ringDimsTiles.z");
            if (tileCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(tileCapacity));
            if ((EngineConfig.CHUNK_EDGE_VOXELS % tileEdge) != 0)
                throw new ArgumentException(
                    $"tileEdge {tileEdge} must divide CHUNK_EDGE_VOXELS " +
                    $"{EngineConfig.CHUNK_EDGE_VOXELS}: a tile that straddles a chunk boundary " +
                    "reintroduces the Phase 5d residency-edge bug by construction.",
                    nameof(tileEdge));

            TileEdge = tileEdge;
            TileShift = Log2(tileEdge);
            TileCells = tileEdge * tileEdge * tileEdge;
            RingDimsTiles = ringDimsTiles;
            TileCapacity = tileCapacity;

            _ringMask = ringDimsTiles - 1;
            _shiftY = Log2(ringDimsTiles.x);
            _shiftZ = _shiftY + Log2(ringDimsTiles.y);

            HashSize = NextPow2(Math.Max(4096, tileCapacity * 4));
            _hashMask = HashSize - 1;
            _hashTable = new int4[HashSize];
            var emptyEntry = new int4(0, 0, 0, NO_TILE);
            for (int i = 0; i < HashSize; i++) _hashTable[i] = emptyEntry;

            _slotCoord = new int3[tileCapacity];
            _slotOccupied = new bool[tileCapacity];
            _slotLive = new int[tileCapacity];
            _slotLastActive = new long[tileCapacity];
            _freeSlots = new int[tileCapacity];
            for (int i = 0; i < tileCapacity; i++) _freeSlots[i] = tileCapacity - 1 - i;
            _freeCount = tileCapacity;
        }

        // =====================================================================
        // Addressing -- bitwise only (§0: no float division, no modulo)
        // =====================================================================

        /// Unsigned 32-bit spatial hash matching FluidCA.compute's HashTileCoord
        /// bit-for-bit across positive and negative coordinates.
        public static uint HashTileCoord(int3 c)
        {
            uint h = unchecked((uint)c.x * 73856093u)
                   ^ unchecked((uint)c.y * 19349663u)
                   ^ unchecked((uint)c.z * 83492791u);
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            h ^= h >> 15;
            return h;
        }

        public int3 TileOf(int3 voxel) => new int3(
            voxel.x >> TileShift, voxel.y >> TileShift, voxel.z >> TileShift);

        public int RingIndex(int3 tileCoord)
        {
            int3 w = tileCoord & _ringMask;
            return w.x | (w.y << _shiftY) | (w.z << _shiftZ);
        }

        /// The slot holding this tile, or NO_TILE.
        ///
        /// THE IDENTITY CHECK IS NOT OPTIONAL. An entry is only yours if it
        /// records your coordinate; without that, two tiles with one hash
        /// answer to the same bucket and the second silently reads the first's
        /// cells. That is §6.2's aliasing bug, in a different buffer.
        public int TryGetSlot(int3 tileCoord)
        {
            int idx = (int)(HashTileCoord(tileCoord) & (uint)_hashMask);
            for (int probe = 0; probe < HashSize; probe++)
            {
                int4 e = _hashTable[idx];
                if (e.w == NO_TILE) return NO_TILE;
                if (e.x == tileCoord.x && e.y == tileCoord.y && e.z == tileCoord.z) return e.w;
                idx = (idx + 1) & _hashMask;
            }
            return NO_TILE;
        }

        public int SlotForVoxel(int3 voxel) => TryGetSlot(TileOf(voxel));

        /// Linear cell index for a world voxel, or -1 if its tile is absent.
        /// Layout matches the GPU's exactly: slot-major, then z, y, x within.
        public int CellIndex(int3 voxel)
        {
            int slot = SlotForVoxel(voxel);
            if (slot == NO_TILE) return -1;
            int m = TileEdge - 1;
            int lx = voxel.x & m, ly = voxel.y & m, lz = voxel.z & m;
            int local = lx | (ly << TileShift) | (lz << (TileShift + TileShift));
            return slot * TileCells + local;
        }

        /// Cell index -> world voxel. The inverse of CellIndex, and the CPU
        /// mirror of the shader's RegionVoxel.
        ///
        /// THE TWO DIRECTIONS MUST AGREE EXACTLY. A wake request is produced on
        /// the CPU and consumed on the GPU; if the mappings disagree by even one
        /// axis, the request names a different cell than the one that asked for
        /// it -- silently, because both indices are valid.
        public int3 VoxelOfCell(int cellIndex)
        {
            int slot = cellIndex / TileCells;
            int local = cellIndex - slot * TileCells;
            int m = TileEdge - 1;
            int3 inTile = new int3(local & m, (local >> TileShift) & m,
                                   local >> (TileShift + TileShift));
            return (_slotCoord[slot] << TileShift) + inTile;
        }

        // =====================================================================
        // Lifetime
        // =====================================================================

        /// Creates the tile if absent, returning its slot, or NO_TILE when the
        /// pool is full. Idempotent for an existing tile.
        public int Acquire(int3 tileCoord)
        {
            int idx = (int)(HashTileCoord(tileCoord) & (uint)_hashMask);
            int emptyIdx = -1;
            for (int probe = 0; probe < HashSize; probe++)
            {
                int4 e = _hashTable[idx];
                if (e.w == NO_TILE) { emptyIdx = idx; break; }
                if (e.x == tileCoord.x && e.y == tileCoord.y && e.z == tileCoord.z) return e.w;
                idx = (idx + 1) & _hashMask;
            }
            if (emptyIdx < 0 || _freeCount == 0) { PoolExhaustionsTotal++; return NO_TILE; }

            int slot = _freeSlots[--_freeCount];
            _slotCoord[slot] = tileCoord;
            _slotOccupied[slot] = true;
            _slotLive[slot] = 0;
            _slotLastActive[slot] = Clock;
            if (_unsettled.Remove(tileCoord)) { UnsettledReadmittedTotal++; SeedRequested = true; }
            _hashTable[emptyIdx] = new int4(tileCoord.x, tileCoord.y, tileCoord.z, slot);
            ResidentTiles++;
            TilesAcquiredTotal++;
            TileDirectoryVersion++;
            if (ResidentTiles > PeakResidentTiles) PeakResidentTiles = ResidentTiles;
            return slot;
        }

        public bool Release(int3 tileCoord)
        {
            int idx = (int)(HashTileCoord(tileCoord) & (uint)_hashMask);
            int found = -1;
            int slot = NO_TILE;
            for (int probe = 0; probe < HashSize; probe++)
            {
                int4 e = _hashTable[idx];
                if (e.w == NO_TILE) return false;
                if (e.x == tileCoord.x && e.y == tileCoord.y && e.z == tileCoord.z)
                {
                    found = idx;
                    slot = e.w;
                    break;
                }
                idx = (idx + 1) & _hashMask;
            }
            if (found < 0) return false;

            if (AwakeOnly && !IsQuiet(slot)) RememberUnsettled(tileCoord);

            // Backward-shift deletion: every later entry of the cluster whose own
            // chain passes over the hole moves into it. It keeps linear-probing clusters tombstone-free
            // so probe lengths stay tiny across hours of churn and _hashTable
            // uploads straight to the GPU without a rebuild pass.
            int hole = found;
            int cur = (hole + 1) & _hashMask;
            while (_hashTable[cur].w != NO_TILE)
            {
                int4 entry = _hashTable[cur];
                int home = (int)(HashTileCoord(entry.xyz) & (uint)_hashMask);
                if (((hole - home) & _hashMask) < ((cur - home) & _hashMask))
                {
                    _hashTable[hole] = entry;
                    hole = cur;
                }
                cur = (cur + 1) & _hashMask;
            }
            _hashTable[hole] = new int4(0, 0, 0, NO_TILE);

            _slotOccupied[slot] = false;
            _slotLive[slot] = 0;
            _freeSlots[_freeCount++] = slot;
            ResidentTiles--;
            TilesReleasedTotal++;
            TileDirectoryVersion++;
            return true;
        }

        // =====================================================================
        // AWAKE-ONLY RESIDENCY (task 54, engine plan step 5; BUGS #3)
        // =====================================================================
        //
        // WHY. Under the mask policy (FluidTileResidency's scan) EVERY tile that
        // holds a fluid-capable voxel inside the wake radius is resident. At a
        // tg2 coast that is ~4,700 tiles of resting sea and beach sand against a
        // 1,024-tile pool: the pool is full of fluid that never moves, and the
        // tiles the player disturbs lose. §7.4 says dormant fluid is "zero GPU
        // slots, zero sim cost"; DESIGN_NOTE_7_2 §4.4 says a tile is freed when
        // its live count reaches zero. AwakeOnly makes the tile pool follow that:
        //
        //   ADMIT   only from a wake (an edit, an applied op's neighbourhood, a
        //           flow reaching a tile face) or from the unsettled memory below
        //           -- never because generated water or sand is merely present.
        //   RELEASE a tile QUIET for QuietTicks: no op and no wake touched it, so
        //           every slot in it has slept (CSSweep frees a slot after
        //           FLUID_SLEEP_TICKS evaluated ticks without a descent; a
        //           viscous one is evaluated every TickInterval ticks, hence the
        //           product). No GPU readback is needed to know it is empty.
        //   REMEMBER a tile released while NOT quiet (radius, orphan, displaced):
        //           it may hold fluid that stopped mid-flow (force-demote beyond
        //           the sleep radius). DESIGN_NOTE_7_2 §9's "a sparse set does
        //           not know where dormant fluid is" -- here it only has to know
        //           where DISTURBED fluid was left, which is this set. Refresh
        //           re-admits it inside the wake radius and Acquire asks the sim
        //           for its recentre seed, which wakes the cells with air below.
        //
        // BOOKKEEPING ONLY: no struct layout, no shader, no tick-rate change.

        /// The policy switch. False = the mask policy every proven rig uses.
        public bool AwakeOnly { get; set; }

        /// Ticks without an op or wake before a resident tile counts as settled.
        /// Set from FluidGpuSimulation.QuietTicksFor (sleep ticks x the slowest
        /// material's interval, plus the readback lag).
        public int QuietTicks { get; set; } = 64;

        /// The CA tick count, advanced by FluidGpuSimulation.Tick.
        public long Clock { get; set; }

        /// Set when a remembered-unsettled tile is re-acquired; the sim consumes
        /// it to run its recentre seed over the (small) awake set.
        public bool SeedRequested { get; set; }

        /// Bound on the unsettled memory, so a long session cannot grow it
        /// without limit. 12 B per entry; beyond this a tile is forgotten (its
        /// fluid stays terrain, as it would after a save).
        public const int UNSETTLED_CAP = 65536;
        private readonly System.Collections.Generic.HashSet<int3> _unsettled =
            new System.Collections.Generic.HashSet<int3>();
        public int UnsettledCount => _unsettled.Count;
        public long UnsettledRememberedTotal { get; private set; }
        public long UnsettledReadmittedTotal { get; private set; }
        public long UnsettledDroppedTotal { get; private set; }

        /// Snapshot of the remembered tiles (callers acquire while iterating).
        public void CopyUnsettled(System.Collections.Generic.List<int3> into)
        {
            into.Clear();
            foreach (int3 c in _unsettled) into.Add(c);
        }

        public void ForgetUnsettled(int3 tileCoord) => _unsettled.Remove(tileCoord);

        private void RememberUnsettled(int3 tileCoord)
        {
            if (_unsettled.Contains(tileCoord)) return;
            if (_unsettled.Count >= UNSETTLED_CAP) { UnsettledDroppedTotal++; return; }
            _unsettled.Add(tileCoord);
            UnsettledRememberedTotal++;
        }

        /// Stamps the tile holding `voxel` as active now, if it is resident.
        public void NoteActivity(int3 voxel)
        {
            int slot = SlotForVoxel(voxel);
            if (slot != NO_TILE) _slotLastActive[slot] = Clock;
        }

        /// Stamps an already-resolved resident slot as active now (avoids a repeat lookup).
        public void NoteActivitySlot(int slot)
        {
            if (slot >= 0 && slot < TileCapacity) _slotLastActive[slot] = Clock;
        }

        public bool IsQuiet(int slot) => Clock - _slotLastActive[slot] >= QuietTicks;

        /// Releases every resident tile that has been quiet for QuietTicks.
        /// Quiet tiles are settled, so they are NOT remembered. O(TileCapacity).
        public int ReleaseQuietTiles()
        {
            int freed = 0;
            for (int s = 0; s < TileCapacity; s++)
            {
                if (!_slotOccupied[s] || !IsQuiet(s)) continue;
                if (Release(_slotCoord[s])) freed++;
            }
            return freed;
        }

        // =====================================================================
        // §3.10's Volatile rule, applied to tiles
        // =====================================================================

        public int LiveCells(int slot) => _slotLive[slot];
        public int3 CoordOfSlot(int slot) => _slotCoord[slot];

        public void SetLiveCells(int slot, int live) => _slotLive[slot] = live;

        /// Frees every tile holding no live fluid, IMMEDIATELY.
        ///
        /// §3.10 verbatim: "when its active-fluid count drops to zero, its body
        /// is returned to the free-list immediately -- not on the background
        /// sweep." The eviction spiral that rule prevents is precisely what a
        /// lazily-freed tile pool would reintroduce: a waterfall through open air
        /// would strand hundreds of empty tiles and push real fluid out of the
        /// pool to house air the water already left.
        public int ReleaseEmptyTiles()
        {
            int freed = 0;
            for (int s = 0; s < TileCapacity; s++)
            {
                if (!_slotOccupied[s] || _slotLive[s] != 0) continue;
                if (Release(_slotCoord[s])) freed++;
            }
            return freed;
        }

        /// Frees every resident tile whose centre is beyond `sleepRadiusVoxels`
        /// of `centreVoxel` -- §7.4's departure half, at tile granularity.
        public int ReleaseBeyond(int3 centreVoxel, int sleepRadiusVoxels)
        {
            int freed = 0;
            int half = TileEdge >> 1;
            for (int s = 0; s < TileCapacity; s++)
            {
                if (!_slotOccupied[s]) continue;
                int3 tc = _slotCoord[s];
                int3 c = (tc << TileShift) + new int3(half, half, half);
                if (FluidActiveRegion.BeyondSleepRadius(c, centreVoxel, sleepRadiusVoxels)
                    && Release(tc)) freed++;
            }
            return freed;
        }

        /// Squared distance from `centreVoxel` to the NEAREST voxel of a tile --
        /// the metric FluidTileResidency admits by. Integer (§0).
        public long TileDistSq(int3 tileCoord, int3 centreVoxel)
        {
            int3 lo = tileCoord << TileShift, hi = lo + (TileEdge - 1);
            int3 d = math.max(math.max(lo - centreVoxel, centreVoxel - hi), 0);
            return (long)d.x * d.x + (long)d.y * d.y + (long)d.z * d.z;
        }

        /// The resident tile farthest from `centreVoxel` (TileDistSq), or false
        /// if none is resident. O(TileCapacity) over the slots.
        public bool TryFarthestResident(int3 centreVoxel, out int3 coord, out long distSq)
        {
            coord = default; distSq = -1;
            for (int s = 0; s < TileCapacity; s++)
            {
                if (!_slotOccupied[s]) continue;
                int3 c = _slotCoord[s];
                long d2 = TileDistSq(c, centreVoxel);
                if (d2 > distSq) { distSq = d2; coord = c; }
            }
            return distSq >= 0;
        }

        /// Zero-allocation snapshot of every resident tile coord into `dst`.
        /// O(TileCapacity) over the slot table rather than scanning a 2M-entry ring.
        public void FillResidentTileCoords(System.Collections.Generic.List<int3> dst)
        {
            dst.Clear();
            if (ResidentTiles == 0) return;
            for (int s = 0; s < TileCapacity; s++)
                if (_slotOccupied[s]) dst.Add(_slotCoord[s]);
        }

        /// The coords of every resident tile, snapshotted.
        ///
        /// SNAPSHOTTED ON PURPOSE: callers release while iterating, and Release
        /// mutates the directory the enumeration would be walking.
        public System.Collections.Generic.List<int3> ResidentTileCoords()
        {
            var list = new System.Collections.Generic.List<int3>(ResidentTiles);
            FillResidentTileCoords(list);
            return list;
        }

        /// Would two tiles inside the wake radius collide on one ring entry?
        ///
        /// The ring is only safe while the resident set spans fewer tiles than
        /// the ring does. That holds by construction when the ring covers the
        /// radius, and this makes the invariant checkable instead of assumed --
        /// the §6.2 bug was exactly an aliasing assumption nobody could test.
        /// (Task 270b3: the hash directory cannot alias, so this is now only the
        /// bound the rigs assert, and the old shader would have needed.)
        public bool RadiusFitsRing(int wakeRadiusVoxels)
        {
            int spanTiles = ((2 * wakeRadiusVoxels) >> TileShift) + 2;
            return spanTiles <= math.cmin(RingDimsTiles);
        }

        /// GPU bytes of the four per-cell buffers: claim and slotAt 4 B, reacted
        /// 1 bit, wakeMark 2 bits (whole words; 16 B a cell until task 270b3).
        public static long CellBytes(long cells) => cells * 8 + ((cells + 31) >> 5) * 4 + ((cells + 15) >> 4) * 4;

        /// Bytes the GPU must allocate for this configuration: the directory
        /// plus the per-cell buffers for the whole tile pool. The number the
        /// design exists to bound, computed from the actual configuration
        /// rather than estimated.
        public long GpuBytes() => (long)HashSize * 16 + CellBytes((long)TileCapacity * TileCells);

        // =====================================================================

        private static int NextPow2(int v)
        {
            int p = 1;
            while (p < v) p <<= 1;
            return p;
        }

        private static void RequirePow2(int v, string name)
        {
            if (v <= 0 || (v & (v - 1)) != 0)
                throw new ArgumentException(
                    $"{name} must be a power of two (got {v}). §6.2: a non-power-of-two does " +
                    "not fail loudly, it aliases silently.", name);
        }

        private static int Log2(int v)
        {
            int n = 0;
            while ((1 << n) < v) n++;
            return n;
        }
    }
}
