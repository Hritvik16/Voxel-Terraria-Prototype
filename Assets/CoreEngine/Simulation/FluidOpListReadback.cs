// ==========================================
// Assets/CoreEngine/Simulation/FluidOpListReadback.cs
//
// Phase 5b, file 2 of §13's ordered list: "reads the bounded write-op list back
// via AsyncGPUReadback, applies each op through THE SAME SetVoxel used by
// mining/building (§8.3), marks chunks dirty."
//
// -------------------------------------------------------------------------
// THIS IS THE ONLY GPU->CPU STATE PATH IN THE ENGINE (§3.9)
// -------------------------------------------------------------------------
// §7.2: "CPU reads the op-list back via AsyncGPUReadback (bounded size, not a
// full state cube) and applies every op through the exact same SetVoxel path
// used by mining and building (§8.3). No second terrain-write mechanism exists
// anywhere in the engine."
//
// Applied through ChunkStore.SetVoxel, which is the concrete §8.3 path and the
// engine's single terrain writer -- NOT through a private array, and not by
// touching the clipmap. SetVoxel marks the chunk dirty itself, so the clipmap
// upload and the delta save both follow for free (§3.7, §4.2).
//
// -------------------------------------------------------------------------
// THE BOUNDEDNESS ASSERTION (§13's named failure signature)
// -------------------------------------------------------------------------
// §13 Phase 5b: "The op-list is genuinely bounded, not accidentally the size of
// the full active-slot count -- instrument and log its size per frame; assert it
// correlates with CHANGED cells, not total active cells." The failure signature
// is "Op-list size scales with total active slots instead of changed cells ->
// the Commit kernel is appending unconditionally instead of only on actual
// moves." OpsLastFrame / ActiveSlotsLastFrame are recorded here per frame and
// the acceptance rig asserts on their ratio; the emission gate itself lives in
// CSCommit, which appends only after every claim validity check has passed.
//
// -------------------------------------------------------------------------
// LATENCY IS EXPECTED AND BOUNDED, NOT A BUG (§7.2, §8.2)
// -------------------------------------------------------------------------
// The applied fluid state lags the GPU's decision by the readback pipeline
// delay, typically 1-3 frames. That is the deliberate, mitigated trade §7.2
// names. This class records the measured lag in FramesInFlight so §13's
// "fluid moves visibly lag by more than a couple of frames" diagnostic is a
// number rather than an impression -- at this phase the raw latency IS the only
// available diagnostic, because §8.2's speed clamp does not exist until Phase 6.

using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VoxelEngine.Memory;

namespace VoxelEngine.Simulation
{
    public sealed class FluidOpListReadback : IDisposable
    {
        private readonly FluidGpuSimulation _sim;
        private readonly ChunkStore _store;

        private struct InFlight
        {
            // TWO requests, not four. With four concurrent AsyncGPUReadback
            // requests per frame the FIRST one issued came back with hasError
            // and no logged reason -- consistently, and regardless of which
            // buffer it targeted (it still failed when it and the wake-count
            // request read the SAME buffer). Cutting the request count is what
            // this addresses; the underlying per-request failure is documented
            // in the report as unexplained rather than claimed as understood.
            /// ONE request per frame. The op count rides in element 0's header
            /// so there is no second, small buffer to read -- that small read is
            /// exactly what kept failing.
            public AsyncGPUReadbackRequest OpsReq;
            public int IssuedFrame;
            public int ActiveSlotsAtIssue;
            /// 1-based index of this request across the whole run. The stray
            /// error is one per run, every run; whether it is ALWAYS the first
            /// request is the difference between a startup race and something
            /// that can bite mid-play, and nothing recorded that before.
            public long Seq;
        }

        private readonly Queue<InFlight> _inFlight = new Queue<InFlight>();


        // ---- Instrumentation (§13's boundedness gate) ----
        public int OpsLastFrame { get; private set; }
        public int WakeCellsLastFrame { get; private set; }
        public long OpsTotal { get; private set; }
        public int PeakOpsInAFrame { get; private set; }
        public int FramesInFlight { get; private set; }
        public int MaxFramesInFlightSeen { get; private set; }
        public long AppliedVoxelWrites { get; private set; }
        /// SPLIT FROM A SINGLE CONFLATED COUNTER. These two failures look
        /// identical in the report if they share a slot -- "the append buffer
        /// filled" and "the readback never landed" both showed up as
        /// OverflowFramesTotal, which made a run with ZERO ops and a run with
        /// TOO MANY ops indistinguishable. They are opposite problems and
        /// diagnosing either while they share a counter is impossible.
        public int ReadbackErrorsTotal { get; private set; }
        public int AppendOverflowFramesTotal { get; private set; }
        /// Last readback error's stage, for §10.4-style triage.
        public string LastReadbackError { get; private set; } = "none";
        /// FULL detail of the FIRST error only, captured once and never
        /// overwritten. "Exactly one error per run" has been true of every
        /// combined-load run; a last-write-wins string cannot tell you whether
        /// that one was request #1 or request #4000.
        public string FirstReadbackErrorDetail { get; private set; } = "none";
        /// Total readback requests issued this run, for the same reason.
        public long RequestsIssuedTotal { get; private set; }
        /// Ops dropped because terrain changed under them between decision and
        /// application. Expected to be non-zero in edit scenarios; a large value
        /// in a quiet scenario would mean the CA is deciding against stale state.
        public long StaleOpsDropped { get; private set; }
        /// Task 94: applied MOVE ops that fell more than one voxel (gravity fall).
        public long FastFallOpsApplied { get; private set; }
        /// Ops refused because a half of the move lay in a chunk that is not
        /// resident. NOT a mass loss -- the material stays exactly where it was,
        /// which is the point. A non-zero value here means fluid is live next to
        /// a streaming edge; see Phase 5d.
        public long OpsDroppedNonResident { get; private set; }
        public int SkippedIssuesTotal { get; private set; }

        // ---- TICK-PERIOD DECOMPOSITION (owner decision 11, 2026-09-24) ----
        // INSTRUMENTATION ONLY -- nothing below changes when a tick runs. One CA
        // tick costs (issue -> readback lands) + (lands -> fully drained) +
        // (drained -> next issue) frames; these split a measured ticks/s into
        // those three so the cause is read off a number, not guessed.
        public long TicksLanded { get; private set; }
        public long LandLatencyFramesTotal { get; private set; }
        public long DrainFramesTotal { get; private set; }
        public long IssueGapFramesTotal { get; private set; }
        public long IssueGapsCounted { get; private set; }
        public long OpsInLandedBatchesTotal { get; private set; }
        /// Histogram of issue -> landed latency in frames; the last bucket is ">= 15".
        public readonly long[] LandLatencyHistogram = new long[16];
        private int _landedFrame = -1, _drainedFrame = -1;

        /// §7.2 states the readback lag is "typically 1-3 frames". Nothing was
        /// ENFORCING that: IssueReadback queued unconditionally every frame, and
        /// with four requests per frame the queue reached 6 frames deep = 24
        /// concurrent AsyncGPUReadback requests, at which point the oldest
        /// request started coming back with hasError and no logged reason.
        /// Capping the queue at the spec's own bound both fixes that and makes
        /// the stated 1-3 frames a property of the code rather than a hope.
        /// Skipping an issue costs one frame of fluid motion, never a voxel.
        /// ONE outstanding op-list, and this is a CORRECTNESS bound, not a
        /// throughput knob.
        ///
        /// The CA reads terrain from the clipmap to decide moves (§7.3's
        /// Air-Only rule). Its own committed moves only reach terrain after the
        /// CPU applies the op-list and re-uploads. If a second tick runs before
        /// that lands, it decides against terrain that does not yet contain its
        /// own previous decisions -- and the same source gets committed twice.
        /// Measured directly: at 3 outstanding op-lists, sand_column reported
        /// conserved count GPU 25 vs CPU 24, a GAIN of one grain. At 1 it
        /// matches.
        ///
        /// This is §3.9's frame order taken literally -- "terrain upload (dirty,
        /// from LAST FRAME'S APPLIED OPS + edits) -> fluid Clear/Intent+Claim/
        /// Commit" -- which only reads as one CA tick per applied op-list.
        /// The cost is that the CA ticks once per readback round-trip rather
        /// than once per frame. That is a real throughput limit and it is the
        /// honest reading of the design; raising it trades conservation for
        /// tick rate, which §7.3 does not permit.
        public const int MaxFramesInFlightDefault = 1;

        /// Settable ONLY so the validation rig can reproduce the conservation
        /// GAIN on demand (-inflight N) and so a test can prove the ledger still
        /// catches it. Nothing on a shipped path may raise this.
        /// FluidReadbackInvariantTests pins the default at 1.
        public static int MaxFramesInFlight { get; set; } = MaxFramesInFlightDefault;

        /// §8.5's FRAME BUDGET, applied to the op-list apply.
        ///
        /// PumpAndApply used to drain a whole batch in one shot. Measured last
        /// session: p50 ~0.0006 ms (the median frame applies nothing, because
        /// the readback lands on only some frames) but p99 0.52 / 1.84 / 6.71 /
        /// 21.98 ms across the 500 / 2,000 / 8,000 / 32,000 volume ladder. At
        /// 8,000 live voxels the burst alone is longer than a whole 60 fps
        /// frame, on the main thread. The cost is not the average, it is that
        /// the work arrives all at once.
        ///
        /// Same shape as DestructionReducer's budget (§8.5): bound the work per
        /// frame, carry the remainder to the next one. NOTHING IS DROPPED --
        /// carried ops are re-validated when they are finally applied, exactly
        /// as they would have been had they applied immediately, so an op whose
        /// chunk was evicted while it waited hits §9.4's residency guard and is
        /// counted as OpsDroppedNonResident like any other. That is the
        /// existing contract, not a new rule.
        /// 4096 -> 1024 ON 2026-09-11, MEASURED AT REAL SCALE.
        ///
        /// The earlier sweep that left this open ran at 8,000 and 32,000 live
        /// voxels and concluded 1024-vs-4096 was "not decidable from the
        /// numbers" -- a smoothness-versus-throughput judgement. That sweep
        /// was a 10x smaller scenario than the engine now runs.
        ///
        /// Re-measured on the late-game siege (~320,000 live, 200s), cooled
        /// 300s, A/B/B/A so the arms are position-balanced against thermal
        /// drift (4096 took positions 1 and 4, 1024 took 2 and 3):
        ///
        ///     budget   p50 mean   p99 mean
        ///     1024       8.04       30.29
        ///     4096       8.30       43.77
        ///                -3.1%      -30.8%
        ///
        /// Within-arm p99 spread was 1.83 ms (1024) and 3.51 ms (4096), so a
        /// 13.5 ms gap is far outside the noise. AT THIS SCALE IT IS NOT A
        /// TRADEOFF: 1024 wins on p99 AND on p50, which is not what the small
        /// scenario predicted.
        ///
        /// WHAT 1024 COSTS, stated so it is not rediscovered as a surprise:
        /// applied throughput is ~16% lower (6.46M vs 7.67M voxel writes over
        /// the run) and the opening apply backlog is larger and drains slower
        /// (26,884 avg in the first 30s, clear by ~60s, against 7,301 clear by
        /// 30s). Live volume consequently overshoots the pour's target band
        /// early on, because fluid whose moves have not been applied yet stays
        /// live. No gate failed in any arm and the frozen-fluid census stayed
        /// 0.0% in all four.
        public const int MaxOpsAppliedPerFrameDefault = 1024;

        /// Settable so a rig can restore the old unbounded behaviour
        /// (int.MaxValue) and demonstrate the burst returning. Nothing on a
        /// shipped path may raise it.
        public static int MaxOpsAppliedPerFrame { get; set; } = MaxOpsAppliedPerFrameDefault;

        /// Task 97, option B (FLUID_TICK_DIAGNOSIS.md section 3, ADAPTIVE DRAIN):
        /// a landed batch of at most this many ops is applied WHOLE in the frame
        /// it lands, instead of 1024 per frame; bigger batches keep the slicing
        /// above, unchanged (OpDrainCursor.BudgetFor). This cuts the tick period
        /// by the drain (3.7 -> 1 frame at ~3,100 ops/tick, section 1), which is
        /// what lets FluidTickScheduler.DefaultRateHz rise. 4096 = the
        /// diagnosis's figure; the measured apply cost is in ApplyMs*.
        public const int WholeBatchMaxOpsDefault = 4096;

        /// PER INSTANCE and OFF (0) unless the owner sets it: Playground sets
        /// WholeBatchMaxOpsDefault (`-drainwhole N`, 0 = off); the stand-alone
        /// rigs keep the pure 1024 slicing, so their histories stay comparable.
        public int WholeBatchMaxOps { get; set; }

        /// Batches over the per-frame budget that option B applied in one frame
        /// (each would have carried forward without it).
        public long WholeBatchesApplied { get; private set; }

        /// Main-thread time of PumpAndApply's drain, on frames that applied at
        /// least one op (Stopwatch; the cost option B moves into one frame).
        public long ApplyFrames { get; private set; }
        public double ApplyMsTotal { get; private set; }
        public double ApplyMsMax { get; private set; }
        /// 0.1 ms bins, the last one = 25.5 ms and over.
        public readonly long[] ApplyMsHistogram = new long[256];
        private readonly System.Diagnostics.Stopwatch _applyWatch = new System.Diagnostics.Stopwatch();

        /// The apply time at percentile `p` (0..1) of ApplyMsHistogram, the
        /// upper edge of its bin; 0 when nothing was applied.
        public double ApplyMsPercentile(double p)
        {
            if (ApplyFrames == 0) return 0.0;
            long want = (long)Math.Ceiling(p * ApplyFrames), n = 0;
            for (int i = 0; i < ApplyMsHistogram.Length; i++)
                if ((n += ApplyMsHistogram[i]) >= want) return (i + 1) * 0.1;
            return ApplyMsHistogram.Length * 0.1;
        }

        // The carry-forward buffer. One batch at most: CanIssue refuses to let
        // the caller tick again until it is drained, so this is bounded by
        // MaxOpsPerFrame and cannot grow without limit however far behind the
        // CPU falls. Falling behind slows the CA down; it never loses an op.
        private FluidWriteOp[] _pending = new FluidWriteOp[0];
        /// The index arithmetic lives in OpDrainCursor so EditMode can pin the
        /// exactly-once and ordering guarantees; see that file's header.
        private OpDrainCursor _cursor;

        // Per-ApplyRange generation-stamped direct-mapped filter for wake probes.
        // Adjacent ops in a 4,096-op batch (and Dst/Src of the same op) share
        // ~80-95% of their 3x3x3 neighbourhoods; filtering duplicates here avoids
        // repeated HashSet + tile-directory probes with O(1) reset and zero GC.
        private const int WakeCacheSize = 4096;
        private const int WakeCacheMask = WakeCacheSize - 1;
        private readonly int3[] _wakeCacheCoord = new int3[WakeCacheSize];
        private readonly uint[] _wakeCacheGen = new uint[WakeCacheSize];
        private uint _wakeGen;

        // Zero-GC per-ApplyRange coalescing caches for SunCache (chunk boxes) and
        // TorchFloodPool (per-brick opacity boxes). Eliminates whole-chunk 15-slice
        // SunCache invalidation on fluid uploads and deduplicates per-voxel torch
        // flood notifications into one box per touched brick.
        private const int ScCacheSize = 16;
        private const int ScCacheMask = ScCacheSize - 1;
        private readonly int3[] _scChunkKey = new int3[ScCacheSize];
        private readonly int3[] _scChunkLo = new int3[ScCacheSize];
        private readonly int3[] _scChunkHi = new int3[ScCacheSize];
        private readonly uint[] _scChunkGen = new uint[ScCacheSize];
        private readonly int[] _scTouched = new int[ScCacheSize];

        private const int TfCacheSize = 64;
        private const int TfCacheMask = TfCacheSize - 1;
        private readonly int3[] _tfBrickKey = new int3[TfCacheSize];
        private readonly int3[] _tfBrickLo = new int3[TfCacheSize];
        private readonly int3[] _tfBrickHi = new int3[TfCacheSize];
        private readonly uint[] _tfBrickGen = new uint[TfCacheSize];
        private readonly int[] _tfTouched = new int[TfCacheSize];

        /// Ops waiting to be applied on a later frame.
        public int PendingOps => _cursor.Remaining;
        public int MaxPendingSeen { get; private set; }
        /// Times a batch could not be finished in the frame it landed.
        public long BatchesCarriedForward { get; private set; }
        /// Frames on which the budget actually bit.
        public long BudgetLimitedFrames { get; private set; }

        /// BACK-PRESSURE. The caller must not run another CA tick while this is
        /// false. Ring-buffering the op-list alone did NOT fix the readback
        /// errors, and this is why: the ring advanced once per TICK while the
        /// queue drained once per COMPLETION, so a skipped issue desynchronised
        /// them and the ring wrapped onto a slot whose readback was still
        /// outstanding. Gating the whole tick -- not just the issue -- keeps
        /// ring advance and queue depth in lockstep, which is the actual
        /// invariant: a slot is reused only after its own readback has landed.
        /// Extended for the frame budget: a tick is also refused while ops are
        /// still queued from the LAST batch. Without this the CA would keep
        /// producing while the CPU drained, and the carry-forward buffer would
        /// grow without bound -- which is how "never drop an op" turns into an
        /// allocation leak. Throttling the producer is the bounded answer, and
        /// it is the same back-pressure this property already existed to apply.
        public bool CanIssue => _inFlight.Count < MaxFramesInFlight && PendingOps == 0;

        /// Invoked for every voxel the op-list applies. EXISTS BECAUSE
        /// ChunkStore.SetVoxel marks the CHUNK dirty but TerrainClipmap keeps a
        /// separate _dirtyChunks set that only StreamManager feeds -- so in a
        /// scene without a StreamManager the upload silently early-returns and
        /// the GPU reads stale terrain forever. The owner of the clipmap hooks
        /// this to close that gap; in the shipped streaming path StreamManager
        /// already does the equivalent.
        public Action<int3> OnVoxelApplied;

        public FluidOpListReadback(FluidGpuSimulation sim, ChunkStore store)
        {
            _sim = sim ?? throw new ArgumentNullException(nameof(sim));
            _store = store ?? throw new ArgumentNullException(nameof(store));

        }

        /// Issue this frame's readback. Call AFTER FluidGpuSimulation.Tick, and
        /// off the critical path -- §3.9's frame order puts it after the
        /// raymarch, applied next frame.
        public void IssueReadback(int activeSlotsHint)
        {
            if (!CanIssue) { SkippedIssuesTotal++; return; }

            if (_sim.CurrentRing < 0) return;

            RequestsIssuedTotal++;
            if (_drainedFrame >= 0)
            {
                IssueGapFramesTotal += Time.frameCount - _drainedFrame;
                IssueGapsCounted++;
                _drainedFrame = -1;
            }
            _inFlight.Enqueue(new InFlight
            {
                OpsReq = AsyncGPUReadback.Request(_sim.OpsBuffer),
                IssuedFrame = Time.frameCount,
                ActiveSlotsAtIssue = activeSlotsHint,
                Seq = RequestsIssuedTotal,
            });
        }

        /// Apply whatever has landed. Returns the number of ops applied.
        /// Pump calls since the op-list last CAME BACK from the GPU. §8.2's
        /// "timestamp on the last applied batch", in the unit that matters: one
        /// pump per frame, so this is frames-since-the-readback-returned.
        ///
        /// IT COUNTS RETURNED BATCHES, NOT WRITTEN VOXELS, and the difference is
        /// the whole point. A first version reset only when a voxel was actually
        /// applied, which meant the counter climbed without bound whenever fluid
        /// was merely SETTLED -- the integrated rig measured 336 "stale" frames
        /// beside a pond that was simply at rest. Feeding that to the speed
        /// clamp would throttle a player to 20 m/s during ordinary play with no
        /// fluid anywhere near them. An empty op-list is a healthy readback
        /// saying nothing moved; a STALL is the readback not coming back at all,
        /// which is what §8.2 is actually protecting against.
        ///
        /// SweptCCD.SpeedClampMps consumes this. §8.2: "A speed clamp (to ~20
        /// m/s) engages if op-list readback stalls beyond ~2-3 frames". Until
        /// §8.6's buoyancy existed there was nothing to clamp, which is why this
        /// was not added in Phase 5.
        public int FramesSinceLastApplied { get; private set; }

        public int PumpAndApply()
        {
            int applied = 0;
            FramesSinceLastApplied++;
            FramesInFlight = _inFlight.Count;
            if (FramesInFlight > MaxFramesInFlightSeen) MaxFramesInFlightSeen = FramesInFlight;

            while (_inFlight.Count > 0)
            {
                InFlight f = _inFlight.Peek();
                if (f.OpsReq.hasError)
                {
                    // §9's contract: never crash. A failed readback costs one
                    // frame of fluid motion, never a voxel -- the terrain bytes
                    // are untouched and the slots simply retry next tick.
                    LastReadbackError = "ops";
                    if (ReadbackErrorsTotal == 0)
                        FirstReadbackErrorDetail =
                            $"seq={f.Seq}/{RequestsIssuedTotal} issuedFrame={f.IssuedFrame} " +
                            $"nowFrame={Time.frameCount} ageFrames={Time.frameCount - f.IssuedFrame} " +
                            $"inFlight={_inFlight.Count} ring={_sim.CurrentRing} " +
                            $"opsTotalSoFar={OpsTotal}";
                    _inFlight.Dequeue();
                    ReadbackErrorsTotal++;
                    continue;
                }
                if (!f.OpsReq.done) break;

                // Do not take another batch while one is still draining --
                // order across batches must hold, and the carry buffer holds
                // exactly one batch by design.
                if (PendingOps > 0) break;

                _inFlight.Dequeue();
                // A BATCH CAME BACK. That is what "not stale" means -- see the
                // property's comment. An empty op-list is a HEALTHY readback
                // reporting that nothing moved, not a stalled one.
                FramesSinceLastApplied = 0;
                StagePending(f);
                int lat = Time.frameCount - f.IssuedFrame;
                TicksLanded++;
                LandLatencyFramesTotal += lat;
                LandLatencyHistogram[Math.Min(Math.Max(lat, 0), LandLatencyHistogram.Length - 1)]++;
                OpsInLandedBatchesTotal += OpsLastFrame;
                _landedFrame = Time.frameCount;
            }

            bool any = !_cursor.IsEmpty;
            if (any) _applyWatch.Restart();
            applied += DrainPending(OpDrainCursor.BudgetFor(_cursor.Count, MaxOpsAppliedPerFrame, WholeBatchMaxOps));
            if (any)
            {
                double ms = _applyWatch.Elapsed.TotalMilliseconds;
                ApplyFrames++;
                ApplyMsTotal += ms;
                if (ms > ApplyMsMax) ApplyMsMax = ms;
                ApplyMsHistogram[Math.Min((int)(ms * 10.0), ApplyMsHistogram.Length - 1)]++;
            }
            if (_landedFrame >= 0 && PendingOps == 0)
            {
                // Frames spent draining, counting the landing frame itself.
                DrainFramesTotal += Time.frameCount - _landedFrame + 1;
                _drainedFrame = Time.frameCount;
                _landedFrame = -1;
            }
            return applied;
        }

        /// Copies a landed batch into the carry-forward buffer.
        ///
        /// IT MUST COPY. The NativeArray from GetData is only valid while the
        /// request is alive, and the whole point of carrying forward is to
        /// apply some of it after the request is gone. Reading it next frame
        /// would be a use-after-free that happens to usually work.
        private void StagePending(InFlight f)
        {
            NativeArray<FluidWriteOp> all = f.OpsReq.GetData<FluidWriteOp>();
            int opCount = all.Length > 0 ? all[0].dx : 0;   // element 0 is the header

            if (opCount >= _sim.MaxOpsPerFrame)
            {
                // The append buffer filled. Ops beyond the cap were dropped by
                // the GPU, which is a MOTION loss, not a mass loss: the terrain
                // bytes for those moves were never written, so every drop is
                // still exactly where it was. Counted rather than hidden.
                AppendOverflowFramesTotal++;
                opCount = Math.Min(opCount, _sim.MaxOpsPerFrame);
            }

            OpsLastFrame = opCount;
            WakeCellsLastFrame = 0;
            OpsTotal += opCount;
            if (opCount > PeakOpsInAFrame) PeakOpsInAFrame = opCount;

            int staged = Math.Min(opCount, Math.Max(0, all.Length - 1));
            if (_pending.Length < staged) _pending = new FluidWriteOp[Math.Max(staged, 1024)];
            // +1 skips the header, so index i of _pending is op i of the batch
            // and ORDER IS PRESERVED EXACTLY -- the drain walks it front to
            // back and never reorders, which is what keeps two writes to the
            // same voxel resolving the way the CA intended.
            for (int i = 0; i < staged; i++) _pending[i] = all[i + 1];
            _cursor.Stage(staged);
            if (PendingOps > MaxPendingSeen) MaxPendingSeen = PendingOps;
        }

        /// Applies at most `budget` ops from the front of the carry buffer.
        private int DrainPending(int budget)
        {
            if (_cursor.IsEmpty) return 0;
            bool carries = _cursor.WouldCarry(budget);
            bool firstSlice = _cursor.Head == 0;
            bool overBudget = _cursor.Remaining > MaxOpsAppliedPerFrame;
            if (!_cursor.Take(budget, out int from, out int to)) return 0;
            if (carries) { BudgetLimitedFrames++; if (firstSlice) BatchesCarriedForward++; }
            else if (firstSlice && overBudget) WholeBatchesApplied++;
            return ApplyRange(from, to);
        }

        /// Applies _pending[from, to). Every guard below is UNCHANGED from
        /// when this drained a whole batch in one call -- the budget decides
        /// HOW MANY ops run this frame, never WHICH ops are valid. A carried
        /// op is re-validated at the moment it applies, which is the same rule
        /// as before; waiting a frame simply gives terrain more chance to have
        /// moved under it, and that is what the guards are for.
        private int ApplyRange(int from, int to)
        {
            int appliedOps = 0;
            uint wakeGen = ++_wakeGen;
            if (wakeGen == 0u)
            {
                Array.Clear(_wakeCacheGen, 0, WakeCacheSize);
                Array.Clear(_scChunkGen, 0, ScCacheSize);
                Array.Clear(_tfBrickGen, 0, TfCacheSize);
                wakeGen = _wakeGen = 1u;
            }
            bool scActive = VoxelEngine.Rendering.SunCache.Active != null;
            bool tfActive = VoxelEngine.Rendering.TorchFloodPool.HasActiveTorches;
            int scTouched = 0, tfTouched = 0;
            {
                for (int i = from; i < to; i++)
                {
                    FluidWriteOp op = _pending[i];

                    // RE-VALIDATE AGAINST CURRENT TERRAIN BEFORE APPLYING.
                    // The op was decided on the GPU 1+ frames ago; an edit may
                    // have landed on either cell since. Applying a stale move
                    // half is how place_block/mine_drop drifted by one drop.
                    // Both halves apply, or neither does.
                    // RESIDENCY IS PART OF VALIDITY, NOT JUST MATERIAL.
                    //
                    // MEASURED BUG (Phase 5d, fixed here): with the CA's region
                    // straddling a chunk boundary and ONE side evicted, this
                    // path destroyed mass silently -- 7 water voxels of 52, with
                    // StaleOpsDropped staying 0 because nothing looked stale.
                    //
                    // The mechanism is that ChunkStore.GetVoxel returns Air for
                    // a NON-RESIDENT chunk, and its own comment says that is
                    // "DELIBERATELY ambiguous with real air" and that callers
                    // needing the distinction must ask IsResident/IsInWindow.
                    // This path never asked. So for an op whose Dst was in an
                    // evicted chunk:
                    //     GetVoxel(Dst) == Air == ExpectedAtDst  -> looked valid
                    //     SetVoxel(Dst, m)                       -> silent no-op
                    //     SetVoxel(Src, 0)                       -> succeeded
                    // and the material existed nowhere afterwards. The CA can
                    // generate exactly that op because SampleVoxel also returns
                    // AIR outside the window, and AIR reads as "free to move
                    // into".
                    //
                    // BOTH halves are checked, because the mirror case gains
                    // mass: a non-resident SRC means the vacate is the half that
                    // silently no-ops while the write lands. This op is
                    // documented directly above as "both halves apply, or
                    // neither does", and residency is part of being able to.
                    //
                    // This is a GUARD, not §7.4's moving active radius. Fluid
                    // that cannot move into unloaded space simply stays where it
                    // is -- which is the behaviour Phase 5d defined as correct
                    // BEFORE measuring, and what already happens when the whole
                    // region is evicted.
                    int3 dstChunk = CoordMath.VoxelToChunk(op.Dst);
                    if (!_store.IsResident(dstChunk))
                    { OpsDroppedNonResident++; continue; }
                    int3 srcChunk = dstChunk;
                    if (op.HasSrc)
                    {
                        srcChunk = CoordMath.VoxelToChunk(op.Src);
                        if (!srcChunk.Equals(dstChunk) && !_store.IsResident(srcChunk))
                        { OpsDroppedNonResident++; continue; }
                    }

                    if (_store.GetVoxel(op.Dst) != op.ExpectedAtDst) { StaleOpsDropped++; continue; }
                    if (op.HasSrc && _store.GetVoxel(op.Src) != op.NewMaterial)
                    { StaleOpsDropped++; continue; }

                    // THE single terrain write path (§8.3). ChunkStore.SetVoxel
                    // marks the chunk dirty and delta-dirty itself, so the
                    // clipmap upload (§3.7) and the save (§4.2) both follow.
                    _store.SetVoxel(op.Dst, op.NewMaterial);
                    if (scActive) RecordSunCacheVoxel(op.Dst, dstChunk, wakeGen, ref scTouched);
                    if (tfActive && (op.ExpectedAtDst == 0) != (op.NewMaterial == 0))
                        RecordTorchFloodVoxel(op.Dst, wakeGen, ref tfTouched);   // task 165: air opened/closed (coalesced per brick)
                    OnVoxelApplied?.Invoke(op.Dst);
                    AppliedVoxelWrites++;
                    if (op.HasSrc)
                    {
                        // A §2.7 density SWAP hands src the lighter fluid that
                        // was at dst (validated above as ExpectedAtDst); a move
                        // vacates it. Both halves or neither, as always.
                        byte srcNew = op.IsSwap ? op.ExpectedAtDst : (byte)0;
                        _store.SetVoxel(op.Src, srcNew);
                        if (scActive) RecordSunCacheVoxel(op.Src, srcChunk, wakeGen, ref scTouched);
                        if (tfActive && (op.NewMaterial == 0) != (srcNew == 0))
                            RecordTorchFloodVoxel(op.Src, wakeGen, ref tfTouched);   // task 165 (coalesced per brick)
                        OnVoxelApplied?.Invoke(op.Src);
                        AppliedVoxelWrites++;
                    }
                    // AwakeOnly tile bookkeeping (task 54): no-op otherwise.
                    _sim.NoteOpApplied(op.Dst);
                    if (op.HasSrc) _sim.NoteOpApplied(op.Src);
                    if (op.HasSrc && !op.IsSwap && op.Src.y - op.Dst.y > 1)
                    {
                        FastFallOpsApplied++;
                        _sim.NoteFallAhead(op.Dst);
                    }
                    bool wake = op.Wake;

                    // §8.3's wake scan, run for the SAME reason an edit runs it:
                    // an applied op IS an edit as far as the neighbourhood is
                    // concerned (§7.6) -- but ONLY when the GPU flagged this op
                    // as descending. Waking on a lateral move re-promotes
                    // sleeping neighbours with a fresh budget and sustains the
                    // shuffle forever (PHASE_5A_COMPLETION.md §5.2).
                    if (wake)
                    {
                        WakeNeighbourhoodDedup(op.Dst, wakeGen);
                        if (op.HasSrc) WakeNeighbourhoodDedup(op.Src, wakeGen);
                    }
                    appliedOps++;
                }
            }
            for (int i = 0; i < scTouched; i++)
            {
                int s = _scTouched[i];
                VoxelEngine.Rendering.SunCache.NotifyEditedBox(_scChunkKey[s], _scChunkLo[s], _scChunkHi[s]);
            }
            for (int i = 0; i < tfTouched; i++)
            {
                int s = _tfTouched[i];
                VoxelEngine.Rendering.TorchFloodPool.NotifyBrickBox(_tfBrickLo[s], _tfBrickHi[s]);
            }

            return appliedOps;
        }

        private void RecordSunCacheVoxel(int3 v, int3 chunk, uint gen, ref int touchedCount)
        {
            uint h = unchecked((uint)chunk.x * 73856093u)
                   ^ unchecked((uint)chunk.y * 19349663u)
                   ^ unchecked((uint)chunk.z * 83492791u);
            int slot = (int)((h ^ (h >> 16)) & ScCacheMask);
            if (_scChunkGen[slot] == gen)
            {
                if (_scChunkKey[slot].Equals(chunk))
                {
                    _scChunkLo[slot] = math.min(_scChunkLo[slot], v);
                    _scChunkHi[slot] = math.max(_scChunkHi[slot], v + 1);
                    return;
                }
                VoxelEngine.Rendering.SunCache.NotifyEditedBox(_scChunkKey[slot], _scChunkLo[slot], _scChunkHi[slot]);
                _scChunkKey[slot] = chunk;
                _scChunkLo[slot] = v;
                _scChunkHi[slot] = v + 1;
                return;
            }
            _scChunkGen[slot] = gen;
            _scChunkKey[slot] = chunk;
            _scChunkLo[slot] = v;
            _scChunkHi[slot] = v + 1;
            _scTouched[touchedCount++] = slot;
        }

        private void RecordTorchFloodVoxel(int3 v, uint gen, ref int touchedCount)
        {
            int3 b = v >> 3;
            uint h = unchecked((uint)b.x * 73856093u)
                   ^ unchecked((uint)b.y * 19349663u)
                   ^ unchecked((uint)b.z * 83492791u);
            int slot = (int)((h ^ (h >> 16)) & TfCacheMask);
            if (_tfBrickGen[slot] == gen)
            {
                if (_tfBrickKey[slot].Equals(b))
                {
                    _tfBrickLo[slot] = math.min(_tfBrickLo[slot], v);
                    _tfBrickHi[slot] = math.max(_tfBrickHi[slot], v);
                    return;
                }
                VoxelEngine.Rendering.TorchFloodPool.NotifyBrickBox(_tfBrickLo[slot], _tfBrickHi[slot]);
                _tfBrickKey[slot] = b;
                _tfBrickLo[slot] = v;
                _tfBrickHi[slot] = v;
                return;
            }
            _tfBrickGen[slot] = gen;
            _tfBrickKey[slot] = b;
            _tfBrickLo[slot] = v;
            _tfBrickHi[slot] = v;
            _tfTouched[touchedCount++] = slot;
        }

        private void WakeNeighbourhoodDedup(int3 center, uint gen)
        {
            for (int dz = -1; dz <= 1; dz++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int3 v = center + new int3(dx, dy, dz);
                uint h = unchecked((uint)v.x * 73856093u)
                       ^ unchecked((uint)v.y * 19349663u)
                       ^ unchecked((uint)v.z * 83492791u);
                int slot = (int)((h ^ (h >> 16)) & WakeCacheMask);
                if (_wakeCacheGen[slot] == gen && _wakeCacheCoord[slot].Equals(v))
                    continue;
                _wakeCacheGen[slot] = gen;
                _wakeCacheCoord[slot] = v;
                _sim.RequestWake(v);
            }
        }

        /// Blocks until every outstanding readback has landed and been applied.
        /// For the acceptance rig only -- it needs a settled state to compare
        /// against the CPU oracle, and §7.8 compares steady states, not frames.
        /// Never call this from a shipped frame; it defeats the whole point of
        /// an ASYNC readback.
        public int DrainBlocking()
        {
            // Anything the per-frame budget carried over must go first, or
            // "blocking drain" would leave the oldest ops queued behind the
            // newest batch and break the ordering it is here to settle.
            int applied = DrainPending(int.MaxValue);
            while (_inFlight.Count > 0)
            {
                InFlight f = _inFlight.Peek();
                f.OpsReq.WaitForCompletion();
                _inFlight.Dequeue();
                if (!f.OpsReq.hasError)
                {
                    // UNBUDGETED HERE, DELIBERATELY. DrainBlocking exists so a
                    // rig can compare a SETTLED state against the CPU oracle
                    // (§7.8); leaving ops carried over would make "settled"
                    // mean "settled except for a few thousand ops still
                    // queued", which is exactly the ambiguity it exists to
                    // remove. It is already documented as never for a shipped
                    // frame.
                    StagePending(f);
                    applied += DrainPending(int.MaxValue);
                }
                else
                {
                    if (ReadbackErrorsTotal == 0)
                        FirstReadbackErrorDetail =
                            $"DRAINBLOCKING seq={f.Seq}/{RequestsIssuedTotal} " +
                            $"issuedFrame={f.IssuedFrame} nowFrame={Time.frameCount}";
                    LastReadbackError = "ops(drain)";
                    ReadbackErrorsTotal++;
                }
            }
            return applied;
        }

        public void Dispose()
        {
            foreach (var f in _inFlight) f.OpsReq.WaitForCompletion();
            _inFlight.Clear();

        }
    }
}
