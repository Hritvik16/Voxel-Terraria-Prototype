// Assets/CoreEngine/Mirror/ShellStreamer.cs
//
// Amendment 8.14 (engine step 11a, task 77): fills the coarse shells 1..n-1
// of a ShellLayout around the camera from GenerateShellChunk (row 12) on
// dedicated worker threads, and uploads them on the main thread inside the
// remainder of the shared 3 MiB/frame upload cap (row 14). Step 11b (task 80):
// Raymarch.compute draws them (ShaderParams below); `Active` is the streamer
// the renderer reads, set by whoever owns it (Phase4Bootstrapper).
//
// WHAT THE GPU MAY SEE (task 80): the shader trusts a directory entry only for
// a chunk inside the PUBLISHED box -- the box as of the last directory flush
// that went up. A box moves in Slide (evicting what left it) before anything
// is stored; the directory is flushed right after, and if that flush does not
// fit the budget no chunk is stored this frame, so freed bricks and pages are
// never rewritten while a GPU entry still points at them, and a stale entry
// can never alias a chunk of the new box (the ring holds the box once, pow2).
//
// WHAT EACH SHELL STORES (8.14 §1-§2; ShellLayout's header has the rules):
// the chunks within +-R of the camera's chunk (in that shell's own chunks),
// clamped to the world (x, z in [0, worldSize), y in [0, the shell's content
// top layer]), minus the hole +-H the finer shell covers (all three axes).
// A chunk leaving that set is evicted the frame the camera's chunk changes.
//
// ORDER (task 85, owner Q47 (a), 2026-10-12: "near terrain loads first"):
// NEAREST ON SCREEN FIRST, across all shells. The key (OrderKey) is the
// distance from the camera to the chunk's nearest point, but not less than the
// shell's inner hand-over distance (nothing of it is drawn nearer), times
// 1 - VEL_BIAS x cos(angle between the chunk and the camera's velocity) (§4.3
// prefetch). Ties: the plain distance. A shell-1 chunk at 40 m goes before a
// shell-5 chunk at 1.5 km; a coarser shell still fills its band, after the
// nearer bands. This replaces 8.14 §3's coarsest-first (Q2 (a)): shells are
// HOLLOW, so a missing fine chunk is a hole (far band), not a blockier view.
// Keys are recomputed for every shell whenever any shell's camera chunk
// changes, so the lists merge on one consistent key.
//
// REDRAW (task 82, engine step 13b; 8.14 row 9, the plan's E5 "redrawn in the
// shells at once"): each Update reads the ops the log gained since the last
// one. Every chunk such an op touches that a shell HOLDS (or is uploading) is
// queued for a redraw: generated again with the current snapshot, ahead of the
// missing chunks, and re-stored through ShellStore's gap-free replace, inside
// the same budget. There is no CPU copy of stored bricks (row 1), so a redraw
// regenerates; it is byte-identical to a fresh GenerateShellChunk with the op
// by construction (EditOpRedrawTests). A chunk generating, or generated and
// waiting for budget, when an op lands is caught up before it is stored
// (ApplyToShell over the ops it missed: the same sequential apply, so the same
// bytes) -- except in a filled shell (k >= 3, task 83), where it is stored as
// generated and redrawn, since an op cannot be applied on top of the fill. A redraw a full shell has no room for evicts the old copy and stores
// the new one fresh (the slot reads the coarser shell for those frames).
//
// COLUMN AFFINITY (task 93b2): a shell chunk's column pass (~90% of its
// generation; it reads x and z, never y) is kept in its scratch, and
// GenerateShellChunk skips it when the scratch's next chunk is in the same
// shell and chunk column (task 30's fix for tier 0, in the shells). So a
// scratch that comes back is handed the NEAREST missing layer of ITS column
// first (FollowUp: tier 0's column batch, one layer per hand-over), and the
// global pick passes over chunks of columns another scratch owns (they are
// that scratch's follow-ups). Across columns the order is still the header's
// ORDER. Without it a 13-layer shell-1 column ran the pass 13 times, and while
// walking the workers fell 3-5x behind the box (task 93b2's counts).
//
// EDIT SUMMARIES (task 93a, Amendment 8.15 §5 "Live"): resident 0.1 m chunks a
// player edited (D.1 / SetVoxel, not ops) are summarised into the shells that
// cover them and those shell chunks redrawn through the same path
// (ShellStreamer.EditSummaries.cs).
//
// THREADING (single-writer, CLAUDE.md): workers only write the ShellChunk
// scratch handed to them; every ShellStore mutation, every GPU write and every
// set below is main-thread only. Hand-over is the same BlockingCollection /
// ConcurrentQueue pair StreamManager uses -- no lock in this file.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Unity.Mathematics;
using UnityEngine;
using VoxelEngine.Memory;
using VoxelEngine.WorldGen;

namespace VoxelEngine.Mirror
{
    public sealed partial class ShellStreamer : IDisposable
    {
        /// The streamer the raymarch draws (task 80); null = no shells.
        public static ShellStreamer Active;

        public ShellLayout Layout { get; }
        /// One directory / page / brick buffer for all shells (ShellStore's header).
        public ShellStore.SharedBuffers Gpu { get; }
        public int FirstShell { get; }
        public int LastShell { get; }
        /// Tests: generate inline in Update (no threads), SyncChunksPerUpdate per call.
        public bool Synchronous { get; }
        /// The save's edit-op log (8.14 row 9, task 81), or null. Set once by the owner
        /// before the first Update; workers apply its current Snapshot to each chunk.
        /// Ops recorded later redraw the chunks they touch (task 82, header REDRAW).
        public VoxelEngine.Streaming.EditOpLog Ops;
        public int SyncChunksPerUpdate = 16;
        /// Tests (task 93b2's walking twin): > 0 = a Synchronous Update generates
        /// until this much MODELLED worker time is spent: SyncColumnCost per column
        /// pass run, SyncVoxelCost per chunk that is not uniform air. The excess
        /// carries to the next Update. 0 = SyncChunksPerUpdate alone.
        public float SyncCostBudget, SyncColumnCost, SyncVoxelCost;
        private float _syncDebt;
        /// Task 93b2: header COLUMN AFFINITY. Off = the pre-93b2 dispatch (same bytes).
        public bool ColumnAffinity = true;

        // Stats (main thread).
        public long Requested, Generated, DroppedStale, OverBudgetFrames, GenErrors;
        /// Task 82: chunks queued for an op redraw, redraws stored, chunks caught up on arrival.
        public long RedrawsQueued, Redrawn, OpsCaughtUp;
        /// Task 93b2: chunks that arrived missing an op that touches them and were sent
        /// to a redraw instead (filled chunks: every shell since task 93b2; CatchUp).
        public long OpsRedrawnOnArrival;
        /// Redraws not yet stored (queued, generating or uploading).
        public int RedrawsPending => _redrawQ.Count + _redrawOut;
        public double GenMsTotal;            // worker-side, summed
        public int LastBytes { get; private set; }

        private readonly TerrainGenChunkSource _src;
        /// Task 224: the synchronous path's reused generation scratch (main thread only; workers make their own).
        private TerrainGenChunkSource.ShellScratch _syncScratch;
        private readonly ShellStore[] _stores;
        private readonly int3[] _cc;          // camera chunk per shell
        private readonly bool[] _ccValid;
        private readonly int3[] _lo, _hi;     // stored box (inclusive), world-clamped
        private readonly int3[] _pubLo, _pubHi, _pubCc;   // the box the GPU directory matches
        private readonly bool[] _pubValid;
        private static readonly double MsPerTick = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        /// A missing chunk and its request-order key (header ORDER).
        private struct Cand { public int3 C; public float Key, Dist; public bool Dead; }
        private readonly List<Cand>[] _cand;  // missing chunks, FARTHEST first (pop from the end)
        private readonly int[] _candLive;     // live (non-tombstoned) entries per shell
        private bool _lastAirMask, _lastColLeap, _lastHeightBound;
        private readonly Dictionary<TerrainGenChunkSource.ShellChunk, ShellBrickPack.PreClassified> _preClass
            = new Dictionary<TerrainGenChunkSource.ShellChunk, ShellBrickPack.PreClassified>();
        private static readonly Comparison<Cand> FarthestFirst = (a, b) =>
        {
            int r = b.Key.CompareTo(a.Key);
            return r != 0 ? r : b.Dist.CompareTo(a.Dist);
        };
        /// §4.3 prefetch: a chunk straight ahead of the motion counts this much nearer.
        public const float VEL_BIAS = 0.25f;
        private float3 _lastCam, _vel;        // metres; _vel = smoothed motion per Update
        private bool _haveLastCam;
        private readonly HashSet<long> _inFlight = new HashSet<long>();
        // Op redraws (task 82): (shell, chunk) keys, FIFO; _redrawSet dedups the queue.
        private readonly Queue<long> _redrawQ = new Queue<long>();
        private readonly HashSet<long> _redrawSet = new HashSet<long>();
        private int _redrawOut;                       // redraw chunks generating or waiting to store
        private int _opsSeen;                         // ops of the log already turned into redraws
        // Refused chunks (pool or pages full, row 15) -> the dense bricks they
        // need. Retried only once the shell has that much room again: a full
        // coarse shell must not keep the workers regenerating its refusals
        // while the finer shells wait (found in the task 77 player run).
        private readonly Dictionary<long, int>[] _refused;
        private readonly List<long> _pruneScratch = new List<long>();
        // A shell that just refused a chunk is FULL until it has room for one
        // that size again: its other missing chunks wait (each would cost a
        // generation only to be refused) and the finer shells get the workers.
        private readonly int[] _fullNeed;
        private readonly List<TerrainGenChunkSource.ShellChunk> _free = new List<TerrainGenChunkSource.ShellChunk>();
        // Header COLUMN AFFINITY: scratches back from a column with layers left
        // (FollowUp), each scratch's column key, and how many scratches own a column.
        private readonly List<TerrainGenChunkSource.ShellChunk> _follow = new List<TerrainGenChunkSource.ShellChunk>();
        private readonly Dictionary<TerrainGenChunkSource.ShellChunk, long> _scratchCol = new Dictionary<TerrainGenChunkSource.ShellChunk, long>();
        private readonly Dictionary<long, int> _colOwned = new Dictionary<long, int>();
        /// The global pick passes over at most this many owned-column chunks per shell.
        private const int MAX_OWNED_SKIP = 512;
        private readonly List<TerrainGenChunkSource.ShellChunk> _all = new List<TerrainGenChunkSource.ShellChunk>();
        private readonly Queue<TerrainGenChunkSource.ShellChunk> _pending = new Queue<TerrainGenChunkSource.ShellChunk>();
        private readonly BlockingCollection<TerrainGenChunkSource.ShellChunk> _jobs;
        private readonly ConcurrentQueue<(TerrainGenChunkSource.ShellChunk sc, double ms, bool ok)> _done
            = new ConcurrentQueue<(TerrainGenChunkSource.ShellChunk, double, bool)>();
        private readonly Thread[] _threads;
        private readonly int _worldMaxVoxel;

        public ShellStreamer(ShellLayout layout, TerrainGenChunkSource src, int workers,
                             bool synchronous = false, int firstShell = 1, int lastShell = -1, int syncScratch = 3)
        {
            Layout = layout; _src = src; Synchronous = synchronous;
            FirstShell = math.max(1, firstShell);
            LastShell = lastShell < 0 ? layout.ShellCount - 1 : math.min(lastShell, layout.ShellCount - 1);
            _worldMaxVoxel = src.Spec.worldSizeVoxels - 1;
            int n = layout.ShellCount;
            _stores = new ShellStore[n];
            _cc = new int3[n]; _ccValid = new bool[n]; _lo = new int3[n]; _hi = new int3[n];
            _pubLo = new int3[n]; _pubHi = new int3[n]; _pubCc = new int3[n]; _pubValid = new bool[n];
            _cand = new List<Cand>[n]; _candLive = new int[n]; _refused = new Dictionary<long, int>[n]; _fullNeed = new int[n];
            _lastAirMask = RaymarchFeature.ShellAirMask;
            _lastColLeap = RaymarchFeature.ShellColumnLeap;
            _lastHeightBound = RaymarchFeature.ShellHeightBound;
            int dirN = 0, pageN = 0, brickN = 0, heightN = 0;
            for (int k = FirstShell; k <= LastShell; k++)
            {
                var s = layout[k];
                dirN += s.RingSlots; pageN += s.PageCap; brickN += s.PoolCap; heightN += s.Ring.x * s.Ring.z;
            }
            Gpu = new ShellStore.SharedBuffers(dirN, pageN, brickN, heightN);
            FoliageDensity.RegisterShells(brickN);   // task 245 (-foliageout 1 only)
            dirN = 0; pageN = 0; brickN = 0; heightN = 0;
            for (int k = FirstShell; k <= LastShell; k++)
            {
                var s = layout[k];
                _stores[k] = new ShellStore(k, s.Ring, s.PoolCap, s.PageCap, Gpu, dirN, pageN, brickN, heightN)
                {
                    BuildAirMask = _lastAirMask,
                    BuildColumnTops = _lastColLeap,
                    BuildHeightTable = _lastHeightBound
                };
                dirN += s.RingSlots; pageN += s.PageCap; brickN += s.PoolCap; heightN += s.Ring.x * s.Ring.z;
                _cand[k] = new List<Cand>(); _refused[k] = new Dictionary<long, int>();
            }
            workers = math.max(1, workers);
            // + 2: results waiting for upload budget. Task 93b2: x 2 per worker, as
            // a follow-up scratch waits a main-thread Update between its layers.
            int scratch = synchronous ? math.max(1, syncScratch) : 2 * workers + 2;
            for (int i = 0; i < scratch; i++)
            {
                var sc = new TerrainGenChunkSource.ShellChunk();
                _all.Add(sc); _free.Add(sc);
                _preClass[sc] = new ShellBrickPack.PreClassified();
            }
            if (!synchronous)
            {
                _jobs = new BlockingCollection<TerrainGenChunkSource.ShellChunk>();
                _threads = new Thread[workers];
                for (int i = 0; i < workers; i++)
                {
                    _threads[i] = new Thread(WorkerLoop) { IsBackground = true, Name = $"ShellGen{i}" };
                    _threads[i].Start();
                }
            }
        }

        public ShellStore Store(int k) => _stores[k];
        /// Task 99 (the sky-ray exit, Raymarch.compute _ShellTopY): the max of every store's
        /// SolidTopY (never lowered); int.MinValue = no shell has stored anything but air.
        public int SolidTopY
        {
            get
            {
                int y = int.MinValue;
                for (int k = FirstShell; k <= LastShell; k++) y = math.max(y, _stores[k].SolidTopY);
                return y;
            }
        }
        public int InFlight => _inFlight.Count;
        /// Chunks of shell k generating or waiting to be stored (task 85's capture timing).
        public int InFlightIn(int k)
        {
            int n = 0;
            foreach (long key in _inFlight) if ((int)(key >> 60) == k) n++;
            return n;
        }
        public int Pending => _pending.Count;

        private static long Key(int k, int3 c) =>
            ((long)k << 60) | ((long)(c.x & 0xFFFFF) << 40) | ((long)(c.y & 0xFFFFF) << 20) | (long)(c.z & 0xFFFFF);
        /// Key's chunk back (20-bit fields, sign-extended by the arithmetic shifts).
        private static int3 KeyCoord(long key) =>
            new int3((int)(key >> 40 << 44 >> 44), (int)(key >> 20 << 44 >> 44), (int)(key << 44 >> 44));

        /// The camera's chunk in shell k, from its position in metres (integer
        /// voxel first, then shifts: no float division, §6.2).
        public static int3 CameraChunk(float3 camMetres, int k)
        {
            int3 v = (int3)math.floor(camMetres * 10f);
            return v >> (7 + k);
        }

        public void Box(int k, out int3 lo, out int3 hi, out int3 cc) { lo = _lo[k]; hi = _hi[k]; cc = _cc[k]; }

        /// Does shell k store chunk c for the current camera?
        public bool Wanted(int k, int3 c)
        {
            if (math.any(c < _lo[k]) || math.any(c > _hi[k])) return false;
            int H = Layout[k].Hole;
            return H < 0 || math.cmax(math.abs(c - _cc[k])) > H;
        }

        /// Chunks still missing (not stored, not refused) in shell k.
        public int Missing(int k) => _candLive == null ? 0 : _candLive[k];
        public bool IsRefused(int k, int3 c) => _refused[k].ContainsKey(Key(k, c));
        public bool IsInFlight(int k, int3 c) => _inFlight.Contains(Key(k, c));

        public bool Idle
        {
            get
            {
                if (_inFlight.Count > 0 || _pending.Count > 0 || _redrawQ.Count > 0 || SummariesBusy) return false;
                for (int k = FirstShell; k <= LastShell; k++)
                {
                    if (_stores[k].DirectoryDirty) return false;
                    if (ShellFull(k) || _candLive[k] == 0) continue;
                    foreach (var c in _cand[k]) if (!c.Dead && !_stores[k].Holds(c.C) && !Blocked(k, Key(k, c.C))) return false;
                }
                return true;
            }
        }

        private void SyncShellFeatureFlags()
        {
            bool wantMask = RaymarchFeature.ShellAirMask;
            bool wantCol = RaymarchFeature.ShellColumnLeap;
            bool wantHeight = RaymarchFeature.ShellHeightBound;
            if (wantMask == _lastAirMask && wantCol == _lastColLeap && wantHeight == _lastHeightBound) return;
            bool needRedrawPages = (wantMask && !_lastAirMask) || (wantCol && !_lastColLeap);
            _lastAirMask = wantMask;
            _lastColLeap = wantCol;
            _lastHeightBound = wantHeight;
            for (int k = FirstShell; k <= LastShell; k++)
            {
                var st = _stores[k];
                st.BuildAirMask = wantMask;
                st.BuildColumnTops = wantCol;
                st.BuildHeightTable = wantHeight;
                if (!needRedrawPages) continue;
                for (int slot = 0; slot < st.SlotCount; slot++)
                    if (st.SlotTagged(slot, out int3 tag) && (st.DirectoryEntry(slot) & ShellStore.PAGE) != 0 && Wanted(k, tag))
                        QueueRedraw(Key(k, tag));
            }
        }

        /// One frame: move the boxes, evict, finish uploads in progress, store
        /// finished chunks, dispatch generation, flush directories -- every GPU
        /// byte inside `budgetBytes`.
        public void Update(float3 camMetres, int budgetBytes)
        {
            SyncShellFeatureFlags();
            int budget = math.max(0, budgetBytes);
            int start = budget;
            TrackVelocity(camMetres);
            bool slid = false;
            for (int k = FirstShell; k <= LastShell; k++) slid |= Slide(k, camMetres);
            if (slid) Rekey(camMetres);
            // Publish the evictions before any freed brick or page is reused
            // (header: WHAT THE GPU MAY SEE). Over budget: store nothing now.
            bool published = true;
            for (int k = FirstShell; k <= LastShell; k++) published &= Publish(k, ref budget);
            if (!published)
            {
                OverBudgetFrames++;
                LastBytes = start - budget;
                return;
            }
            UpdateSummaries(slid);
            QueueRedraws();

            // Chunks part-way up (ShellStore's multi-frame upload) first.
            for (int k = FirstShell; k <= LastShell; k++)
            {
                var st = _stores[k];
                if (!st.JobActive) continue;
                long key = Key(k, st.JobCoord);
                if (!Wanted(k, st.JobCoord)) { st.AbortJob(); _inFlight.Remove(key); DroppedStale++; Counters(k).Aborted++; continue; }
                if (st.Continue(ref budget)) { _inFlight.Remove(key); CountStored(k, st.JobCoord); }
            }
            // Then finished chunks, oldest first. A chunk that cannot start
            // (budget, or its shell is still uploading another) waits in order.
            while (_pending.Count > 0)
            {
                var sc = _pending.Peek();
                if (!Upload(sc, ref budget)) break;
                _pending.Dequeue(); Recycle(sc);
            }
            while (_done.TryDequeue(out var r))
            {
                if (!r.ok)
                {
                    GenErrors++; _inFlight.Remove(Key(r.sc.Shell, r.sc.Coord));
                    if (r.sc.Redraw) { _redrawOut--; r.sc.Redraw = false; }
                    Disown(r.sc); Recycle(r.sc); continue;
                }
                Generated++; GenMsTotal += r.ms; CountGenerated(r.sc, _preClass[r.sc]);
                if (_pending.Count > 0 || !Upload(r.sc, ref budget)) { _pending.Enqueue(r.sc); continue; }
                Recycle(r.sc);
            }
            if (_pending.Count > 0) OverBudgetFrames++;

            int made = 0;
            float avail = SyncCostBudget - _syncDebt;
            while ((!Synchronous || (made < SyncChunksPerUpdate && (SyncCostBudget <= 0f || avail > 0f)))
                   && NextJob(out var sc, out int k, out int3 c, out bool redraw))
            {
                sc.Shell = k; sc.Coord = c; sc.Redraw = redraw;
                sc.Summaries = _sumSnap.Count > 0 ? _sumSnap : null;   // task 93a: the summaries as of dispatch
                _preClass[sc].Valid = false;
                if (redraw) _redrawOut++;
                _inFlight.Add(Key(k, c)); Requested++; CountRequest(k, c);
                if (!Synchronous) { _jobs.Add(sc); continue; }
                // Tests: generate here; it is stored from _done on the next Update.
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                if (_syncScratch == null) _syncScratch = new TerrainGenChunkSource.ShellScratch();
                _src.GenerateShellChunk(k, c, sc, Ops?.Snapshot, sc.Summaries, _syncScratch);
                ShellStore.PreClassify(sc, k, _preClass[sc]);
                _done.Enqueue((sc, (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * MsPerTick, true));
                made++;
                avail -= (sc.ColumnReused ? 0f : SyncColumnCost) + (sc.IsUniformAir ? 0f : SyncVoxelCost);
            }
            if (Synchronous && SyncCostBudget > 0f) _syncDebt = math.max(0f, -avail);
            ReleaseIdleFollowUps();
            for (int k = FirstShell; k <= LastShell; k++) Publish(k, ref budget);
            LastBytes = start - budget;
        }

        /// Flush shell k's directory; when it is on the GPU, the current box is the published one.
        /// Task 153: the column heights go up in the same flush, built for that box.
        private bool Publish(int k, ref int budget)
        {
            if (_ccValid[k]) _stores[k].SetHeightBox(_lo[k], _hi[k], _cc[k], Layout[k].Hole);
            if (!_stores[k].FlushDirectory(ref budget)) return false;
            if (_ccValid[k]) { _pubLo[k] = _lo[k]; _pubHi[k] = _hi[k]; _pubCc[k] = _cc[k]; _pubValid[k] = true; }
            return true;
        }

        /// Task 197: does shell k's PUBLISHED directory (what the shader reads) cover shell-k chunk c --
        /// inside the published box and outside its hole? The tier-0 hand-over gives a column whose
        /// chunk is not resident (evicted by the pool valve, or still streaming) to the shells only then.
        public bool PublishedHolds(int k, int3 c)
        {
            if (!_pubValid[k]) return false;
            if (math.any(c < _pubLo[k]) || math.any(c > _pubHi[k])) return false;
            int H = Layout[k].Hole;
            return H < 0 || math.cmax(math.abs(c - _pubCc[k])) > H;
        }

        /// The box the GPU directory of shell k matches (false: nothing published yet).
        public bool PublishedBox(int k, out int3 lo, out int3 hi, out int3 cc)
        {
            lo = _pubLo[k]; hi = _pubHi[k]; cc = _pubCc[k];
            return _pubValid[k];
        }

        /// Raymarch.compute's shell constants (8.14 row 1: count and bounds from a
        /// constant buffer, arrays sized for 8). Per shell k, all as floats (every
        /// value is an integer below 2^24, exact):
        ///   ring[k]   = (ring x, y, z, directory base)
        ///   lo[k]     = (published box min, page base);  hi[k] = (box max, brick base)
        ///   cam[k]    = (camera chunk, hole H; -1 = no hole)
        ///   bounds[k] = (inner, outer hand-over distance in 0.1 m voxels, voxel size in 0.1 m voxels,
        ///                the store's column-height table offset from Gpu.HeightBase, task 153)
        /// A shell with nothing published gets an empty box (lo > hi): every chunk ABSENT.
        public void ShaderParams(Vector4[] ring, Vector4[] lo, Vector4[] hi, Vector4[] cam, Vector4[] bounds)
        {
            for (int k = 0; k < ShellLayout.MAX_SHELLS; k++)
            {
                ring[k] = new Vector4(1, 1, 1, 0); lo[k] = new Vector4(1, 1, 1, 0); hi[k] = new Vector4(0, 0, 0, 0);
                cam[k] = new Vector4(0, 0, 0, -1); bounds[k] = Vector4.zero;
                if (k >= Layout.ShellCount) continue;
                var s = Layout[k];
                bounds[k] = new Vector4(s.InnerM * 10f, s.OuterM * 10f, 1 << k, 0f);
                if (k < FirstShell || k > LastShell) continue;
                var st = _stores[k];
                bounds[k].w = st.HeightOffset;   // task 153 (small: exact as a float)
                ring[k] = new Vector4(st.Ring.x, st.Ring.y, st.Ring.z, st.DirBase);
                if (!PublishedBox(k, out int3 l, out int3 h, out int3 c)) continue;
                lo[k] = new Vector4(l.x, l.y, l.z, st.PageBase);
                hi[k] = new Vector4(h.x, h.y, h.z, st.BrickBase);
                cam[k] = new Vector4(c.x, c.y, c.z, s.Hole);
            }
        }

        /// Hand a finished chunk to its store. True = consumed (stored, started,
        /// refused or no longer wanted: `sc` may be reused); false = try later.
        private bool Upload(TerrainGenChunkSource.ShellChunk sc, ref int budget)
        {
            int k = sc.Shell; long key = Key(k, sc.Coord);
            bool held = _stores[k].Holds(sc.Coord);
            if (!Wanted(k, sc.Coord) || (held && !sc.Redraw))
            {
                _inFlight.Remove(key); DroppedStale++; Counters(k).DroppedArrival++;
                if (sc.Redraw) { _redrawOut--; sc.Redraw = false; }
                return true;
            }
            bool redrawAfter = CatchUp(sc);
            bool alias = !held && _stores[k].SlotTagged(_stores[k].Slot(sc.Coord), out int3 prev) && !prev.Equals(sc.Coord);
            var pre = _preClass[sc];
            var res = _stores[k].Store(sc, ref budget, replace: held, pre: pre);
            if (alias && (res == ShellStore.StoreResult.Stored || res == ShellStore.StoreResult.InProgress)) Counters(k).EvictAlias++;
            if (res == ShellStore.StoreResult.Refused && held)
            {
                Counters(k).EvictNoRoom++;
                // No room for the new copy beside the old one: drop the old one
                // (published before anything reuses it -- Update's first Publish)
                // and store the new one fresh next frame.
                _stores[k].Evict(sc.Coord);
                return false;
            }
            if (sc.Redraw && res != ShellStore.StoreResult.OverBudget && res != ShellStore.StoreResult.Busy)
            {
                _redrawOut--; sc.Redraw = false;
                if (res != ShellStore.StoreResult.Refused) Redrawn++;
            }
            switch (res)
            {
                case ShellStore.StoreResult.OverBudget:
                case ShellStore.StoreResult.Busy: return false;
                case ShellStore.StoreResult.InProgress:   // stays in flight until Continue finishes it
                    if (redrawAfter) QueueRedraw(key);
                    return true;
                case ShellStore.StoreResult.Refused:
                    _inFlight.Remove(key); Counters(k).Refused++;
                    int dense;
                    if (pre != null && pre.Valid && pre.ClassifiedDisabled == ShellBrickPack.Disabled) dense = pre.Bodies;
                    else ShellStore.UploadBytes(sc, out dense, out _, out _);
                    _refused[k][key] = dense;
                    _fullNeed[k] = math.max(1, dense);
                    return true;
                default:
                    _inFlight.Remove(key); CountStored(k, sc.Coord);
                    if (redrawAfter) QueueRedraw(key);
                    return true;
            }
        }

        private void QueueRedraw(long key)
        {
            if (_redrawSet.Add(key)) { _redrawQ.Enqueue(key); RedrawsQueued++; }
        }

        /// A scratch back on the main thread: one that owns a column waits in
        /// _follow for that column's next layer (header COLUMN AFFINITY).
        private void Recycle(TerrainGenChunkSource.ShellChunk sc)
        {
            if (ColumnAffinity && _scratchCol.ContainsKey(sc)) _follow.Add(sc);
            else { sc.TrimTreeScratch(); _free.Add(sc); }
        }

        private static long ColKey(int k, int3 c) => Key(k, new int3(c.x, 0, c.z));

        private void Own(TerrainGenChunkSource.ShellChunk sc, long col)
        {
            if (_scratchCol.TryGetValue(sc, out long old))
            {
                if (old == col) return;
                Disown(sc);
            }
            _scratchCol[sc] = col;
            _colOwned[col] = _colOwned.TryGetValue(col, out int n) ? n + 1 : 1;
        }

        private void Disown(TerrainGenChunkSource.ShellChunk sc)
        {
            if (!_scratchCol.TryGetValue(sc, out long old)) return;
            _scratchCol.Remove(sc);
            int n = _colOwned[old] - 1;
            if (n <= 0) _colOwned.Remove(old); else _colOwned[old] = n;
        }

        /// Follow-up scratches whose column has nothing left this Update go back to _free.
        private void ReleaseIdleFollowUps()
        {
            for (int i = _follow.Count - 1; i >= 0; i--)
            {
                var sc = _follow[i];
                if (FollowUpPeek(sc)) continue;
                _follow.RemoveAt(i); Disown(sc); sc.TrimTreeScratch(); _free.Add(sc);
            }
        }

        /// Is a chunk of shell k a valid request now (wanted, missing, not in flight, not refused)?
        private bool Requestable(int k, int3 c) =>
            Wanted(k, c) && !_stores[k].Holds(c) && !_inFlight.Contains(Key(k, c)) && !Blocked(k, Key(k, c));

        /// O(1) removal from _cand[k] preserving exact sorted order of live elements:
        /// marks index i dead and pops any contiguous dead tail entries.
        private void RemoveCand(int k, int i)
        {
            var list = _cand[k];
            if (!list[i].Dead)
            {
                var e = list[i];
                e.Dead = true;
                list[i] = e;
                _candLive[k]--;
            }
            while (list.Count > 0 && list[list.Count - 1].Dead)
                list.RemoveAt(list.Count - 1);
        }

        /// Does the column `sc` owns have a requestable layer left?
        private bool FollowUpPeek(TerrainGenChunkSource.ShellChunk sc)
        {
            long col = _scratchCol[sc];
            int k = (int)(col >> 60); int3 cc = KeyCoord(col);
            if (ShellFull(k) || _candLive[k] == 0) return false;
            var list = _cand[k];
            for (int i = list.Count - 1; i >= 0; i--)
                if (!list[i].Dead && list[i].C.x == cc.x && list[i].C.z == cc.z && Requestable(k, list[i].C)) return true;
            return false;
        }

        /// The nearest requestable layer of the column `sc` owns, taken off its list.
        private bool FollowUp(TerrainGenChunkSource.ShellChunk sc, out int k, out int3 c)
        {
            long col = _scratchCol[sc];
            k = (int)(col >> 60); int3 cc = KeyCoord(col); c = default;
            if (ShellFull(k) || _candLive[k] == 0) return false;
            var list = _cand[k];
            for (int i = list.Count - 1; i >= 0; i = math.min(i - 1, list.Count - 1))
            {
                var e = list[i];
                if (e.Dead || e.C.x != cc.x || e.C.z != cc.z) continue;
                RemoveCand(k, i);
                if (!Requestable(k, e.C)) continue;
                c = e.C;
                return true;
            }
            return false;
        }

        /// The next chunk to generate and the scratch for it: a queued redraw, then
        /// a follow-up (header COLUMN AFFINITY), then the nearest missing chunk.
        private bool NextJob(out TerrainGenChunkSource.ShellChunk sc, out int k, out int3 c, out bool redraw)
        {
            sc = null; redraw = false; k = -1; c = default;
            if (_free.Count == 0 && _follow.Count == 0) return false;
            if (NextRedraw(out k, out c))
            {
                redraw = true;
                sc = TakeScratch(k, c);
                return true;
            }
            while (_follow.Count > 0)
            {
                sc = _follow[_follow.Count - 1];
                _follow.RemoveAt(_follow.Count - 1);
                if (FollowUp(sc, out k, out c)) { Counters(k).FollowUps++; return true; }
                Disown(sc); sc.TrimTreeScratch(); _free.Add(sc);
            }
            sc = null;
            if (_free.Count == 0 || !NextCandidate(out k, out c)) return false;
            sc = TakeScratch(k, c);
            return true;
        }

        /// A scratch for chunk c of shell k: a free one already holding its column
        /// (no column pass), else any free one, else a follow-up's (it gives up its
        /// column). The scratch then owns c's column (affinity on).
        private TerrainGenChunkSource.ShellChunk TakeScratch(int k, int3 c)
        {
            TerrainGenChunkSource.ShellChunk sc = null;
            if (_free.Count > 0)
            {
                int pick = _free.Count - 1;
                for (int i = _free.Count - 1; i >= 0; i--)
                    if (_free[i].ColumnHolds(k, c.x, c.z)) { pick = i; break; }
                sc = _free[pick]; _free.RemoveAt(pick);
            }
            else
            {
                sc = _follow[_follow.Count - 1]; _follow.RemoveAt(_follow.Count - 1);
                Disown(sc);
            }
            if (ColumnAffinity) Own(sc, ColKey(k, c));
            return sc;
        }

        /// Ops the chunk missed (recorded after its worker read the snapshot) go on
        /// now, main thread, before it is stored: the same sequential ApplyToShell
        /// generation does, so the same bytes.
        /// Task 83: a FILLED shell chunk (k >= 3) cannot take an op on top of its
        /// fill (an op opening a sealed cave would find it filled), so one a missed
        /// op touches is stored as generated and REDRAWN (returns true): the redraw
        /// is a fresh GenerateShellChunk with the op, byte for byte.
        /// Task 93a: so is one holding an edit summary (the summary goes after the
        /// ops: an op on top of it would not be the fresh generation's bytes).
        private bool CatchUp(TerrainGenChunkSource.ShellChunk sc)
        {
            var snap = Ops?.Snapshot;
            if (snap == null || sc.OpsApplied >= snap.Count) return false;
            if ((_src.ShellFill && _src.FillsShell(sc.Shell)) || sc.SummariesApplied > 0)
            {
                for (int i = sc.OpsApplied; i < snap.Count; i++)
                    if (VoxelEngine.Streaming.EditOpApply.TouchesChunk(snap.Ops[i], sc.Coord, sc.Shell)) { OpsRedrawnOnArrival++; return true; }
                sc.OpsApplied = snap.Count;   // none of them reaches it
                return false;
            }
            VoxelEngine.Streaming.EditOpApply.ApplyToShell(sc, snap.Ops, sc.OpsApplied, snap.Count);
            sc.OpsApplied = snap.Count;
            if (_preClass.TryGetValue(sc, out var pre)) ShellStore.PreClassify(sc, sc.Shell, pre);
            OpsCaughtUp++;
            return false;
        }

        /// The ops the log gained since the last Update -> redraws of the chunks
        /// they touch that a shell holds or is uploading (the header's REDRAW).
        /// Chunks generating or waiting are caught up instead (CatchUp).
        private void QueueRedraws()
        {
            if (Ops == null) return;
            var snap = Ops.Snapshot;
            if (snap.Count < _opsSeen) _opsSeen = snap.Count;   // the log was cleared
            for (int i = _opsSeen; i < snap.Count; i++)
            {
                var op = snap.Ops[i];
                VoxelEngine.Streaming.EditOpApply.Bounds(op, out int3 lo, out int3 hi);
                for (int k = FirstShell; k <= LastShell; k++)
                {
                    int shift = 7 + k;
                    int3 c0 = math.max(lo >> shift, _lo[k]), c1 = math.min(hi >> shift, _hi[k]);
                    var st = _stores[k];
                    for (int z = c0.z; z <= c1.z; z++)
                    for (int y = c0.y; y <= c1.y; y++)
                    for (int x = c0.x; x <= c1.x; x++)
                    {
                        var c = new int3(x, y, z);
                        if (!Wanted(k, c)) continue;
                        bool uploading = st.JobActive && st.JobCoord.Equals(c);   // staged before the op
                        if (!st.Holds(c) && !uploading) continue;   // missing / generating: generation or CatchUp has it
                        long key = Key(k, c);
                        if (_inFlight.Contains(key) && !uploading) continue;   // a redraw generating: CatchUp has it
                        if (_redrawSet.Add(key)) { _redrawQ.Enqueue(key); RedrawsQueued++; }
                    }
                }
            }
            _opsSeen = snap.Count;
        }

        /// The next queued redraw that can generate now. One still in flight (its
        /// pre-op copy is uploading) waits in the queue; one no longer held is
        /// dropped (the missing-chunk path regenerates it with the op).
        private bool NextRedraw(out int k, out int3 c)
        {
            for (int n = _redrawQ.Count; n > 0; n--)
            {
                long key = _redrawQ.Dequeue();
                k = (int)(key >> 60); c = KeyCoord(key);
                if (_inFlight.Contains(key)) { _redrawQ.Enqueue(key); continue; }
                _redrawSet.Remove(key);
                if (!Wanted(k, c) || !_stores[k].Holds(c)) continue;
                return true;
            }
            k = -1; c = default;
            return false;
        }

        private bool NextCandidate(out int k, out int3 c, out bool redraw)
        {
            redraw = NextRedraw(out k, out c);
            if (redraw) return true;
            return NextCandidate(out k, out c);
        }

        /// The nearest-on-screen missing chunk over all shells (header ORDER): each
        /// list is sorted on the same key, so this is a merge of their ends.
        private bool NextCandidate(out int k, out int3 c)
        {
            int best = -1, bestAt = -1; Cand bc = default;
            bool skipOwned = ColumnAffinity && _colOwned.Count > 0;
            for (int j = FirstShell; j <= LastShell; j++)
            {
                if (ShellFull(j) || _candLive[j] == 0) continue;
                var list = _cand[j];
                int skipped = 0;
                for (int i = list.Count - 1; i >= 0; i = math.min(i - 1, list.Count - 1))
                {
                    var top = list[i];
                    if (top.Dead) continue;
                    if (!Requestable(j, top.C)) { RemoveCand(j, i); continue; }
                    // A chunk of a column another scratch owns is that scratch's follow-up.
                    if (skipOwned && skipped < MAX_OWNED_SKIP && _colOwned.ContainsKey(ColKey(j, top.C))) { skipped++; continue; }
                    if (best < 0 || FarthestFirst(top, bc) > 0) { best = j; bc = top; bestAt = i; }
                    break;
                }
            }
            if (best < 0) { k = -1; c = default; return false; }
            RemoveCand(best, bestAt);
            k = best; c = bc.C;
            return true;
        }

        /// Tests (task 85): pop the next `max` requests in the order Update would
        /// dispatch them, without generating anything.
        public int TakeRequestOrder(List<(int k, int3 c)> into, int max)
        {
            int n = 0;
            while (n < max && NextCandidate(out int k, out int3 c)) { into.Add((k, c)); n++; }
            return n;
        }

        /// The request-order key of chunk c of shell k (header ORDER), in 0.1 m voxels:
        /// max(distance to its nearest point, the shell's inner hand-over distance),
        /// times 1 - VEL_BIAS x cos(angle to velDir) (velDir zero: no bias). `dist` = the plain distance.
        public static float OrderKey(ShellLayout layout, int k, int3 c, float3 camVox, float3 velDir, out float dist)
        {
            int edge = 128 << k;
            float3 lo = (float3)(c << (7 + k)), hi = lo + edge;
            dist = math.length(math.max(math.max(lo - camVox, camVox - hi), 0f));
            float key = math.max(dist, layout[k].InnerM * 10f);
            if (math.lengthsq(velDir) > 0f)
            {
                float3 d = lo + 0.5f * edge - camVox;
                float len = math.length(d);
                if (len > 0f) key *= 1f - VEL_BIAS * math.dot(d / len, velDir);
            }
            return key;
        }

        /// The camera's smoothed motion per Update (metres). A jump over 50 m is a
        /// teleport, not motion: it resets.
        private void TrackVelocity(float3 camMetres)
        {
            if (_haveLastCam)
            {
                float3 d = camMetres - _lastCam;
                _vel = math.lengthsq(d) > 2500f ? float3.zero : math.lerp(_vel, d, 0.25f);
            }
            _lastCam = camMetres; _haveLastCam = true;
        }

        /// Recompute every list's keys at the current camera and re-sort (farthest first).
        private void Rekey(float3 camMetres)
        {
            float3 camVox = camMetres * 10f;
            // Below ~1 m/s (at 60 Updates/s) there is no heading to prefer.
            float3 velDir = math.lengthsq(_vel) > 0.0004f ? math.normalize(_vel) : float3.zero;
            for (int k = FirstShell; k <= LastShell; k++)
            {
                var list = _cand[k];
                int w = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    var e = list[i];
                    if (e.Dead) continue;
                    e.Key = OrderKey(Layout, k, e.C, camVox, velDir, out e.Dist);
                    list[w++] = e;
                }
                if (w < list.Count) list.RemoveRange(w, list.Count - w);
                _candLive[k] = w;
                list.Sort(FarthestFirst);
            }
        }

        public bool ShellFull(int k)
        {
            if (_fullNeed[k] == 0) return false;
            var st = _stores[k];
            if (st.FreePages > 0 && st.FreeBricks >= _fullNeed[k]) { _fullNeed[k] = 0; return false; }
            return true;
        }

        /// A refused chunk stays out until its shell can hold it.
        private bool Blocked(int k, long key)
        {
            if (!_refused[k].TryGetValue(key, out int dense)) return false;
            var st = _stores[k];
            if (st.FreePages > 0 && st.FreeBricks >= dense) { _refused[k].Remove(key); return false; }
            return true;
        }

        /// Recompute shell k's box when the camera changes chunk there: evict
        /// what left it, list what is missing (Update's Rekey sorts it). True = it moved.
        private bool Slide(int k, float3 camMetres)
        {
            int3 cc = CameraChunk(camMetres, k);
            if (_ccValid[k] && cc.Equals(_cc[k])) return false;
            var s = Layout[k];
            int shift = 7 + k;
            int3 wmax = new int3(_worldMaxVoxel >> shift, _src.ShellTopLayer(k), _worldMaxVoxel >> shift);
            int3 lo = math.max(cc - s.Reach, int3.zero), hi = math.min(cc + s.Reach, wmax);
            // The vertical ring may be shorter than 2R+1 (shells 4+); the world's
            // content layers fit it (asserted below), else keep the layers nearest the eye.
            if (hi.y - lo.y + 1 > s.Ring.y)
            {
                lo.y = math.clamp(cc.y - s.Ring.y / 2, lo.y, hi.y - s.Ring.y + 1);
                hi.y = lo.y + s.Ring.y - 1;
            }
            _cc[k] = cc; _ccValid[k] = true; _lo[k] = lo; _hi[k] = hi;
            _pruneScratch.Clear();
            foreach (var kv in _refused[k])
                if (!Wanted(k, KeyCoord(kv.Key)))
                    _pruneScratch.Add(kv.Key);
            foreach (long key in _pruneScratch) _refused[k].Remove(key);

            var st = _stores[k];
            for (int slot = 0; slot < st.SlotCount; slot++)
                if (st.SlotTagged(slot, out int3 tag) && !Wanted(k, tag))
                {
                    CountEvicted(k, slot, hole: math.all(tag >= lo) && math.all(tag <= hi));
                    st.EvictSlot(slot);
                }

            var list = _cand[k];
            list.Clear();
            for (int z = lo.z; z <= hi.z; z++)
            for (int y = lo.y; y <= hi.y; y++)
            for (int x = lo.x; x <= hi.x; x++)
            {
                var c = new int3(x, y, z);
                if (Wanted(k, c) && !st.Holds(c)) list.Add(new Cand { C = c });
            }
            _candLive[k] = list.Count;
            return true;
        }

        private void WorkerLoop()
        {
            // Task 224: this worker's generation scratch (~0.46 MB), owned by this thread alone for its lifetime and
            // reused by every shell chunk it builds (TerrainGenChunkSource.ShellScratch).
            var scratch = new TerrainGenChunkSource.ShellScratch();
            try
            {
                foreach (var sc in _jobs.GetConsumingEnumerable())
                {
                    long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    bool ok = true;
                    try
                    {
                        _src.GenerateShellChunk(sc.Shell, sc.Coord, sc, Ops?.Snapshot, sc.Summaries, scratch);   // sets sc.OpsApplied
                        ShellStore.PreClassify(sc, sc.Shell, _preClass[sc]);
                    }
                    catch (Exception e) { ok = false; UnityEngine.Debug.LogError($"[ShellStreamer] shell {sc.Shell} chunk {sc.Coord}: {e}"); }
                    _done.Enqueue((sc, (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * MsPerTick, ok));
                }
            }
            catch (InvalidOperationException) { }   // CompleteAdding during shutdown
            finally { scratch.Dispose(); }
        }

        public void Dispose()
        {
            if (_jobs != null)
            {
                _jobs.CompleteAdding();
                foreach (var t in _threads) t.Join();
                _jobs.Dispose();
            }
            foreach (var pre in _preClass.Values) pre.Dispose();
            _preClass.Clear();
            foreach (var sc in _all) sc.Dispose();
            _all.Clear();
            _syncScratch?.Dispose(); _syncScratch = null;
            DisposeSummaries();
            for (int k = 0; k < _stores.Length; k++) { _stores[k]?.Dispose(); _stores[k] = null; }
            Gpu?.Dispose();
            if (Active == this) Active = null;
        }
    }
}
