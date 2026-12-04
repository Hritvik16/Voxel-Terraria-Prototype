// ==========================================
// Assets/ContentModules/Config/EngineConfig.cs
//
// PHASE 4 REVISION. §0.1 invariant 8: "Every hard limit is defined once, in
// EngineConfig, and read everywhere."
//
// ---------------------------------------------------------------------------
// WINDOW_CHUNKS_Y: 16, NOT 2. THIS REVERSES AN EARLIER DECISION ON EVIDENCE.
// ---------------------------------------------------------------------------
// The first Phase 4 draft dropped this to 2, reasoning that
// WorldGenConstants.MAX_TERRAIN_HEIGHT is 120 and MIN_TERRAIN_HEIGHT is 1, so
// every generated voxel lives inside the cy=0 chunk layer and 14 of 16
// vertical slots are provably empty. That reasoning about the GAME is still
// correct. The reasoning about the CODEBASE was not: 53 EditMode tests failed
// immediately with
//     Insert of chunk int3(0,2,0) would overwrite live chunk int3(0,0,0)
//         in ring slot 0 without eviction
// because the raymarch oracle tests build their own synthetic worlds --
// RaymarchOccupancyTests.TallWindowBricks is 64x256x64 bricks, SIXTEEN chunks
// tall -- and insert them into a ChunkStore whose ring dims come from HERE.
// At WINDOW_CHUNKS_Y=2 the chunk-Y mask is (& 1) and cy=2 aliases onto cy=0.
//
// Two separate facts, kept distinct:
//   - The tests were never actually independent of this constant. They worked
//     only because 16 >= every synthetic window they declare. That latent
//     coupling is a real bug and ChunkStore.ConfigureWindow now exists to fix
//     it (see that method), but fixing it means editing 15 ChunkStore
//     construction sites across 7 test files.
//   - Reverting to 16 costs ~301 MB of clipmap that is 94% guaranteed-empty.
//     That is genuinely wasteful and it is a real cost on an 8 GB M1 Air. It
//     also still fits: §11.3 budgets 3,000 MB total and the full resident set
//     lands near 1,500 MB.
//
// The RUNTIME cost of Y=16 is separately recovered: StreamManager now streams
// only chunk layers that can contain content (cy in [0, MAX_GENERATED_CHUNK_Y]),
// not the full window height. Without that, load radius 15 would queue
// 31x31x16 = 15,376 chunks at startup instead of 961, and a slab crossing
// would be 8.0 MB of clipmap instead of 0.5 MB. So Y=16 now costs ADDRESS
// SPACE only, not work per frame.
//
// TO GET THE 301 MB BACK LATER (a real follow-up, not a maybe):
//   1. Give every test store its own window via ChunkStore.ConfigureWindow,
//      called from each test's fill helper with (windowBricks / 16).
//      Sites: RaymarchOccupancyTests 44/246, RaymarchMipTests 43/258,
//      RaymarchMipReseedTests 36/246/465, RaymarchDenseSkipTests 32/196,
//      RaymarchMacroSkipTests 28/378, RaymarchTests 17, MemoryModelTests 17,
//      LODDownsamplerTests 292, CascadeTierPoolTests 14.
//   2. Confirm all 156 pre-existing tests still green.
//   3. THEN set WINDOW_CHUNKS_Y = 2 and re-run.
// Doing 3 before 1 is what produced this note.
//
// STATUS OF EACH NEW NUMBER (kept distinct, per the project's evidence rules):
//   MAX_CLIPMAP_UPLOAD_BYTES_PER_FRAME - SPEC-MANDATED (§0.2), not measured.
//   WINDOW_CHUNKS_Y                    - constrained by the test harness above.
//   HYSTERESIS_RING_CHUNKS             - ASSUMPTION, flagged, Phase 4 measures.
//   MAX_CHUNK_LOADS_PER_FRAME          - ASSUMPTION, flagged, Phase 4 measures.
//   BRICK_POOL_HIGH_WATER_FRACTION     - ASSUMPTION, flagged, Phase 6 gate.
public static class EngineConfig
{
    // ---- Spatial units (§2.3, power-of-two chain; NEVER tune these) ----
    public const int BRICK_EDGE = 8;
    public const int CHUNK_EDGE_BRICKS = 16;

    // ---- Resident window (§3.3, §4.3) ----
    // Both MUST be powers of two: ChunkStore/TerrainClipmap/CascadeTierPool all
    // address toroidally via (coord & (dim-1)) per §3.3/§3.7. A non-power-of-two
    // does not fail loudly, it aliases silently -- the exact bug class
    // PHASE_3_COMPLETION.md §6.2 (phantom terrain) came from. ChunkStore's
    // constructor asserts on it rather than trusting this comment.
    public const int WINDOW_CHUNKS_XZ = 32;
    public const int WINDOW_CHUNKS_Y = 16;   // see header -- 2 is correct for the
                                             // game and wrong for the test harness

    // Chunks of slack past the load radius before a chunk is eligible for
    // distance eviction. Prevents thrash when the player hovers on a boundary:
    // without it, a chunk evicts and re-admits every time the camera jitters
    // across one plane.
    // ASSUMPTION, NOT MEASURED. 2 chunks = 25.6m of slack. §4.3 calls for "the
    // 128m LOD0 radius plus a hysteresis ring" without sizing the ring. Phase 4
    // reports admit/evict churn per traversal; if that number is non-trivial at
    // steady speed, raise this.
    public const int HYSTERESIS_RING_CHUNKS = 2;

    // ---- GPU MIRROR window height (NEW) ----
    // The store's ring and the GPU mirror do NOT need the same height, and
    // conflating them is what cost the first run its frame rate.
    //
    // WINDOW_CHUNKS_Y must stay 16 because the raymarch oracle tests build
    // synthetic worlds up to 16 chunks tall in their own ChunkStore. The GPU
    // mirror has no such caller: it only ever has to cover chunk layers that
    // generation can actually produce (cy=0 today, MAX_GENERATED_CHUNK_Y).
    //
    // Splitting them recovers the memory AND the per-frame cost that made
    // WINDOW_CHUNKS_Y=2 attractive, with none of the test breakage:
    //   clipmap        512x256x512 x4B = 268 MB  ->  512x64x512 x4B = 67 MB
    //   air-mip L1     256x128x256 = 8.4M cells  ->  256x32x256 = 2.1M cells
    //   cascade tier-1 33.6 MB                   ->  8.4 MB
    // The air-mip figure is the important one: AirMip.Pack rescans every cell
    // of every level on each upload, which under streaming is most frames.
    //
    // WHY 4 AND NOT 2 -- A REAL LIMITATION, FLAGGED:
    // The shader's window bounds guard terminates any ray whose CURRENT voxel
    // is outside the window, including in Y. So the mirror's height is also a
    // hard CAMERA ALTITUDE CEILING: above it every ray starts out of bounds and
    // the screen goes black. 4 chunks = 512 voxels = 51.2m. Terrain tops out at
    // 12m and the acceptance rig flies at y=12, so this is safe for Phase 4 --
    // but it is NOT a shippable ceiling for a game with flight.
    // The proper fix is to advance a ray to the window entry plane instead of
    // killing it, which is a new shader path and deliberately NOT bundled into
    // this run. Raise this constant if you need altitude before then; the cost
    // is linear.
    public const int MIRROR_CHUNKS_Y = 4;

    /// Camera altitude ceiling implied by MIRROR_CHUNKS_Y, in metres.
    public const float MIRROR_CEILING_METRES = MIRROR_CHUNKS_Y * 12.8f;

    // ---- Cascade throttle (NEW) ----
    // Cascade tiers re-run LODDownsampler.DownsampleChunkToTier per dirty chunk.
    // PHASE_3_COMPLETION.md §4 measured that whole pass at 3,033 ms for 484
    // chunks x 2 tiers, i.e. ~3ms per chunk-tier -- so an unbudgeted flush of a
    // streaming frame's worth of admissions is tens of ms before any GPU work.
    // Chunks not processed this frame stay dirty and are picked up next frame;
    // the visible effect is distant terrain resolving a few frames late.
    public const int MAX_CASCADE_CHUNKS_PER_FRAME = 2;

    // Wall-clock ceiling on the cascade pass, applied per tier on top of the
    // chunk cap -- whichever binds first wins, and at least one chunk always
    // processes so the queue drains.
    //
    // Measured need: with the chunk cap alone, cascades ran p50=22.5ms
    // p99=71.5ms of main-thread time per frame -- the ENTIRE upload budget
    // overrun once the terrain clipmap's own phases dropped to ~zero.
    // DownsampleChunkToTier is simply more expensive per chunk in the Editor
    // than the 3ms Phase 3's standalone numbers suggested, and a count cap
    // cannot express "stop when the frame is spent".
    public const float MAX_CASCADE_MS_PER_TIER = 2.0f;

    // ---- Upload throttle (§0.2, §3.7's anti-stutter guarantee) ----
    // §0.2: "~3MB (forces multi-frame spread)", "Raise only if... never (this
    // is the anti-stutter guarantee)". Treated as immovable.
    //
    // Worked example against THIS config, so the spread is not theoretical: one
    // X-slab crossing admits 1 x (content layers) x WINDOW_CHUNKS_XZ chunks.
    // With content confined to cy=0 that is 1 x 1 x 32 = 32 chunks, each 4096
    // bricks x 4B = 16 KB of clipmap entries => 0.5 MB, comfortably inside one
    // frame. If generation ever produces more vertical layers this scales
    // linearly: at all 16 layers it would be 8.0 MB, exactly the figure §3.7
    // flags as mandatory-to-spread across 2-3 frames. The budget below is what
    // enforces that automatically rather than by anyone remembering to.
    public const int MAX_CLIPMAP_UPLOAD_BYTES_PER_FRAME = 3 * 1024 * 1024;

    // Chunks uploaded per frame, independent of the byte cap.
    //
    // The byte cap alone was not a throttle: 3 MB / 16 KB = 192 chunks/frame,
    // and the real cost per chunk is CPU (a 4096-entry staging loop, an air-mip
    // region rebuild, a packed-mirror region update, a SetData), not the bus
    // traffic §0.2's cap was written to bound. Both limits now apply and
    // whichever binds first wins.
    // 16 chunks = 256 KB/frame, comfortably inside the byte cap, and matches
    // MAX_CHUNK_LOADS_PER_FRAME so admission and upload drain at the same rate.
    public const int MAX_CLIPMAP_CHUNKS_PER_FRAME = 16;

    // §3.7's "missing invariant" (8.4): chunks the player is standing in,
    // adjacent to, or has just edited upload THIS FRAME, exempt from the cap.
    // Only prefetched chunks ahead of the player are subject to the spread.
    public const int UPLOAD_EXEMPT_RADIUS_CHUNKS = 1;

    // ---- Streaming throughput (§4.3) ----
    // Cap on chunks promoted Loading->Resident per frame. Bounds the main
    // thread's drain cost: generation happens off-thread, but pool allocation,
    // store insertion and dirty-marking are single-writer main-thread work
    // (§3.2), so the drain is what must stay inside the frame budget.
    // ASSUMPTION, NOT MEASURED. At 60 m/s a boundary is crossed every ~0.21s
    // (§4.3), admitting 32 chunks per crossing => ~152 chunks/s => ~2.5
    // chunks/frame at 60fps. 16 gives ~6x burst headroom. Phase 4 reports
    // actual per-frame drain counts and ms; tune there.
    public const int MAX_CHUNK_LOADS_PER_FRAME = 16;

    // Cap on delta saves started per frame during eviction. The file write is
    // atomic and small, but the baseline REGENERATION that produces the diff is
    // a full chunk generate -- that is what this bounds.
    public const int MAX_CHUNK_SAVES_PER_FRAME = 4;

    // Task 123: out-of-range chunks still INSIDE the store window are queued on
    // a chunk crossing and evicted at most this many per frame (task 115: a
    // crossing evicted a ~256-chunk slab in one frame, up to 1,157). A clean
    // eviction is ~6-7 us (115's CSV: 1,050 evictions = 7.6 ms of slide), so 32
    // is ~0.2 ms a frame; a walk's slab drains in ~8 frames, well before the
    // next crossing (~2 s apart). Queued chunks are bounded by the window
    // (out-of-window ones still go at once), so a slower drain cannot grow
    // without bound. The slice when ON: `-evictslice N` sets
    // StreamManager.EvictSlicePerFrame, whose default is 0 = the whole slab in
    // the crossing frame (OFF). Task 123's walk A/B: slide > 5 ms frames 15 -> 0
    // per walk, but crossing frames and p99 did not improve (their cost is the
    // GPU wait, not the eviction), so it stays OFF.
    public const int EVICT_SLICE_PER_FRAME = 32;

    // ---- Edit summaries (Amendment 8.15 §5 "Live", task 93a) ----
    // A resident chunk a player edited is re-summarised into the shells that
    // cover it at most once per EDIT_SUMMARY_MIN_INTERVAL_S (8.15 §5: "at most
    // once a second"), and at most EDIT_SUMMARIES_PER_FRAME start per frame:
    // the main thread copies the chunk's bricks (<= 2 MB) for each. More are
    // REFUSED and counted (ShellStreamer.SummariesRefused) and retried the next
    // frame. EDIT_SUMMARY_SCRATCH builds may be in flight (each scratch ~4.3 MB,
    // allocated on the first edit with shells on). ASSUMPTION, NOT MEASURED.
    public const int EDIT_SUMMARIES_PER_FRAME = 1;
    public const int EDIT_SUMMARY_SCRATCH = 2;
    public const double EDIT_SUMMARY_MIN_INTERVAL_S = 1.0;
    // Saved summaries (8.15 E2, task 108, D.5 `summary/`): disk reads of summary
    // files per frame (ShellStreamer coverage + the far band's warm-up together;
    // each is one small file plus, once per session, D.1's 4-byte trailer), and
    // the LRU of loaded summaries (the guardrail: > ~20 MB gives the number).
    // ASSUMPTION, NOT MEASURED.
    public const int SAVED_SUMMARY_LOADS_PER_FRAME = 8;
    public const long SAVED_SUMMARY_LRU_BYTES = 16L * 1024 * 1024;
    // Saved-summary builds in flight off the main thread (task 113): one scratch
    // (~4.3 MB, allocated on demand) each; MAX_CHUNK_SAVES_PER_FRAME so a frame's
    // evictions never wait. One more finishes the oldest first. ASSUMPTION, NOT MEASURED.
    public const int SAVED_SUMMARY_SCRATCH = MAX_CHUNK_SAVES_PER_FRAME;

    // ---- Chunk generation concurrency (§0.1 invariant 8) ----
    // Worker threads generating chunks off the main thread. This WAS hardcoded
    // in StreamManager as max(2, ProcessorCount - 1), which is both a hard limit
    // living outside EngineConfig (invariant 8 says every limit is defined once,
    // here) and, on this machine, the direct cause of the frame stutter.
    //
    // MEASURED TRADE, rig runs 2026-08-28_173314 / _174620 / _175449, all with
    // macOS App Nap disabled and everything else identical:
    //
    //     workers   Gate C frame p99   load deficit p50
    //        7          961 ms                0
    //        4          846 ms               19
    //        2          326 ms              202
    //
    // Both move monotonically and in OPPOSITE directions. On a 4P+4E M1, seven
    // generation threads at normal priority oversubscribe the four performance
    // cores that the main and render threads also need, so the main thread is
    // descheduled -- Unity's own counters report a healthy ~21ms frame while
    // Time.unscaledDeltaTime records 1000ms+, because cpuMainThreadFrameTime
    // measures main-thread WORK, not wall time lost to not being scheduled.
    //
    // Thread priority is NOT an available lever: ThreadPriority.BelowNormal was
    // measured and changed nothing (Mono does not map it on macOS), which is why
    // count is the knob.
    //
    // 0 = derive as before (ProcessorCount - 1). Set a positive value to pin it.
    // Left at 0 because choosing between stutter and terrain popping is a
    // gameplay decision, not one to bake in from a benchmark.
    public const int CHUNK_GEN_WORKER_THREADS = 0;

    // ---- Brick Data Pool (§3.4, §3.6 LRU valve) ----
    // LOWERED 750,000 -> 500,000. RE-DERIVATION AGAINST MEASURED PEAK (§0.2).
    //
    // §0.2 says "raise only if Phase 6 shows normal building evicts too
    // aggressively"; this LOWERS it, which the table permits. Every unit of
    // capacity is paid TWICE -- 512 B of CPU array in BrickDataPool plus 512 B
    // of GPU mirror in TerrainClipmap.BrickDataBuffer, which is sized from
    // pool.Capacity -- so 750,000 cost 366 MB CPU + 366 MB GPU.
    //
    // MEASURED, via BrickDataPool.PeakUsed over a full acceptance run:
    //   Gate C peak 315,958   Gate E peak 336,731   (44.9% of the old cap)
    //   an earlier run measured 330,309 -- so the peak is stable near ~337k.
    // Phase 3's 151,470 figure in the old comment was a 22x22 world and is no
    // longer the relevant number; the streaming window is larger now.
    //
    // DERIVATION: §3.6's LRU valve fires at BRICK_POOL_HIGH_WATER_FRACTION
    // (0.85) of cap. The cap must keep the measured peak clear of that line or
    // the valve starts evicting chunks the player still wants:
    //     500,000 x 0.85 = 425,000 high-water
    //     425,000 / 336,731 = 26.2% headroom above the worst measured peak
    //     peak utilisation becomes 67.3% of cap
    // Saves 250,000 x 512 B = 122 MB CPU + 122 MB GPU = 244 MB.
    //
    // Valve BEHAVIOUR is unchanged in kind: it still fires only above 425,000,
    // which no measured run approaches. Overflow here is graceful (LRU evict),
    // unlike the cascade pools below, which throw -- hence the tighter relative
    // margin is acceptable here and deliberately not used there.
    public const int BRICK_POOL_CAP = 500000;

    /// V2 (design doc §15): the dense-brick pool for a VERTICALLY STREAMED
    /// sizeClass 2 world. Its band holds the surface chunk AND the layers above
    /// and below it (V0 projected ~1.1-1.5 M dense bricks for a 7-layer band
    /// under R1 geology). The GPU mirrors the pool one-for-one, so this costs
    /// 512 B x cap TWICE. MEASURED (run-tg2world.sh, 2026-09-26): peak
    /// 753,458 dense bricks (a mountainside pose); phys_footprint 2.80-2.94 GB
    /// at a 1.2 M cap. 1.0 M puts that peak under the §3.6 valve's 850k line
    /// and returns ~200 MB of the owner's 3 GB. The flat world keeps
    /// BRICK_POOL_CAP.
    /// 2026-10-01: the striped strata became thick depth layers (DetailField);
    /// the mountain poses' peak fell to 458-499k dense bricks
    /// (Logs/tg2world_20261001_171115.txt). 750k puts the §3.6 valve line
    /// (0.85 x cap = 637k) ~138k bricks above that peak -- headroom for player
    /// building and digging inside the loaded band -- and returns another
    /// ~256 MB (250k x 512 B x 2).
    /// Task 93g (Amendment 8.15 row D4, §2 item 4): since 93f the GPU keeps its
    /// own body pool, so this cap is CPU only (512 B a brick). Cap = measured
    /// peak x 1.5 (8.15: players build and blast, not 8.14's x 1.25), rounded up
    /// to 10 k. Peaks (BrickDataPool.PeakUsed, 21 x 21 columns = the 128 m load
    /// radius, shells on): task 55 379,527; task 93g walk circle 358,892
    /// (Logs/tg2world_20261016_235314.txt), 93f's four poses 330,792. 379,527 x
    /// 1.5 = 569,291 -> 570,000 (-88 MB CPU); §3.6's valve line 0.85 x cap =
    /// 484,500, 105 k bricks above the worst peak. Look-ahead (8.15 row L1) adds
    /// residency: re-check this cap then.
    public const int TG2_BRICK_POOL_CAP = 570000;
    /// Task 93f (Amendment 8.15 row D3, §2 item 3): with the shells on, the GPU
    /// body buffer is its own pool (TerrainClipmap.GpuPool.cs) holding only the
    /// drawn tier-0 box + the fluid terrain directory, cap = measured PeakUsed of
    /// a 16^3 box x 1.25. The box, not the preset, sets it: Low/Medium/High all
    /// draw 16^3 (ShellLayout.MirrorBox); a larger box (Ultra's 32 x 8 x 32,
    /// `-smallmirror 0`) scales it by its chunk count (GpuBrickCapFor).
    /// Measured (High, 16^3, poses eye_level_3 / glide_400m / cliff_foot_1 /
    /// peak_from_2km_ground, 2026-10-16): PeakUsed 203,450 at eye_level_3
    /// -> x 1.25 = 254,313, rounded up (124 MB of GPU). Ultra's box is the
    /// chunk-count scaling, NOT measured (8.14's estimate was 474 k).
    public const int TG2_GPU_BRICK_CAP_16CUBE = 254400;
    public static int GpuBrickCapFor(int boxX, int boxY, int boxZ)
        => (int)(((long)TG2_GPU_BRICK_CAP_16CUBE * boxX * boxY * boxZ + 4095) / 4096);
    /// GPU mirror height for a vertically streamed world: 8 layers strictly
    /// contain the loaded band (StreamManager.V_LOAD_LAYERS = 3 -> 7 layers).
    public const int TG2_MIRROR_CHUNKS_Y = 8;
    /// Load radius for the TerrainGen world (the flat world derives 13 from its
    /// window). MEASURED 2026-09-26: with palette D's distinct strata, a 27x27
    /// band's dense-brick demand passed the 1.0 M pool's 850k valve line, the
    /// valve evicted what streaming loaded (2,830 chunks missing at a mountain
    /// pose) and the churn lifted phys_footprint to 3.3 GB. 10 (21x21, -40%
    /// chunks) keeps voxel detail to 128 m; the far band draws beyond it.
    public const int TG2_LOAD_RADIUS_CHUNKS = 10;

    /// Per-tier cascade pool capacities, sized against measured peaks.
    ///
    /// These used to be LODCascadeManager.DefaultTierPoolCapacity =
    /// BRICK_POOL_CAP / 4 for EVERY tier -- 187,500 each -- whose own comment
    /// conceded "/4 is STILL a guess, not a measured number". That guess cost
    /// 92 MB CPU + 92 MB GPU per tier, 366 MB across the two.
    ///
    /// MEASURED (BrickDataPool.PeakUsed, worst of both gates in one run):
    ///   tier 1 peak 112,566 of 187,500 = 60.0%
    ///   tier 2 peak  27,067 of 187,500 = 13.5%
    ///
    /// A cascade pool has NO valve -- BrickDataPool.Alloc throws when it runs
    /// dry, and LODCascadeManager's comment names that exception as the signal
    /// to raise the number. Exhaustion is therefore fatal rather than graceful,
    /// so these carry MORE relative headroom than BRICK_POOL_CAP, not less:
    ///   tier 1: 160,000 -> 42.1% above peak. Saves 27,500 x 512 B x2 =  27 MB
    ///   tier 2:  48,000 -> 77.3% above peak. Saves 139,500 x 512 B x2 = 136 MB
    /// Tier 2 is the outlier because it is the coarsest tier: an 8x downsample
    /// yields far fewer dense bricks, which is why 13.5% utilisation was never
    /// noticed behind a shared /4 constant.
    /// V2: cascade tiers for the vertically streamed world cover an 8-layer
    /// mirror instead of the flat world's one content layer. A cascade pool has
    /// no valve (exhaustion throws), so FIRST SIZING is 2x the flat world's
    /// measured-and-padded caps; the run's PeakUsed sets the real number.
    /// SET FROM PeakUsed (task 53, engine plan step 6; peaks from task 49, tg2
    /// map v4, -memledger; worst of poses / walk / coast poolprobe):
    ///   tier 1 peak 82,641 (poses) x 1.25 = 103,301 -> 104,000 (was 320,000)
    ///   tier 2 peak 16,437 (poses) x 1.25 =  20,546 ->  21,000 (was  96,000)
    /// No alignment rule: BrickDataPool takes any count, the GPU body buffer is
    /// cap x 128 uints. Saves (216,000 + 75,000) x 512 B x 2 (CPU + GPU) = 284 MB.
    /// RAISED (task 145, owner Q93 (a), same rule: measured peak x 1.25).
    /// Task 122's biome blend dithers rock/soil per 0.8 m cell under biome
    /// borders, so every tier-1/2 brick in a blend band is mixed material all
    /// the way down; task 140 measured (tg2 v4, MODE=stream MOTION=walk,
    /// shells OFF, pools uncapped at 260,000 / 80,000):
    ///   tier 1 peak 176,516 x 1.25 = 220,645 -> 221,000 (was 104,000)
    ///   tier 2 peak  32,505 x 1.25 =  40,631 ->  41,000 (was  21,000)
    /// Costs 137,000 x 512 B x 2 (CPU + GPU) = +140 MB, only where these pools
    /// exist (shells OFF; default play has shells ON and allocates none).
    /// Exhaustion still THROWS ("BrickDataPool exhausted") out of the chunk
    /// admission that overflowed; if that line ever appears, raise these.
    public static int Tg2CascadeTierPoolCap(int tier)
    {
        switch (tier)
        {
            case 1: return 221000;
            case 2: return 41000;
            default: return 2 * CascadeTierPoolCap(tier);
        }
    }

    public static int CascadeTierPoolCap(int tier)
    {
        switch (tier)
        {
            case 1: return 160000;
            case 2: return 48000;
            default: return System.Math.Max(1024, BRICK_POOL_CAP / 4);
        }
    }

    // §3.6's valve: past this fraction of cap, StreamManager LRU-evicts the
    // coldest resident chunk to make room, so "the triggering edit always
    // succeeds -- you push the eviction radius inward, never fail."
    // ASSUMPTION, NOT MEASURED. 0.85 leaves ~112k bricks of slack, ~74% of the
    // entire measured Phase 3 world, so a single edit burst cannot outrun the
    // valve between frames. §3.6 states real pool sizes and whether eviction is
    // visually acceptable are "a Phase 6 test, not an assumption" -- this number
    // is explicitly on loan until then.
    public const float BRICK_POOL_HIGH_WATER_FRACTION = 0.85f;

    // ---- Lighting (§3.8, §6.5, Phase 7) ----
    // §0.2's table: MAX_ACTIVE_LIGHTS, v1 starting value 32, enforced in §3.8
    // and §6.5, "raise only if Phase 7 measurement if v1 content wants more
    // simultaneous lights". Shipped AT the spec value; this phase measured
    // against it and did not move it.
    //
    // WHAT IT IS FOR (§3.8, and the reason it is a hard limit rather than a
    // guideline): "a naive 'sum all lights in range per pixel' loop is 2M
    // pixels x N lights -- 64 torches in a cave ~= 133M attenuation
    // calcs/frame, breaching the GPU budget underground." The cap is the
    // simplest possible fix and is sufficient because v1 lights are genuinely
    // sparse. Per-brick clustering (MAX_LIGHTS_PER_BRICK, 8) is explicitly
    // v1.5 and is NOT built here.
    //
    // THE DEGRADATION RULE IS PART OF THE LIMIT, NOT AN EXTRA. §3.8: "placing
    // more than the cap should degrade gracefully -- FURTHEST-FROM-PLAYER
    // LIGHTS DROP FIRST -- not silently ignore new torches." That selection
    // lives in LightSourceBuffer.SelectActive and is pinned by a test whose
    // mutation check inverts the comparator.
    //
    // MEMORY: 32 x 32 B (A.6) = 1,024 B. §11.3 budgets ~1 MB for this row, so
    // the cap is three orders of magnitude inside its own budget line -- which
    // is worth stating because it means memory is NOT the reason for the cap
    // and nobody should re-derive it as if it were. The cost is per-pixel ALU.
    public const int MAX_ACTIVE_LIGHTS = 32;

    // §6.5's fallback ladder, as ONE number so switching rungs is a number
    // change and not a code change (§0.1 invariant 8). §6.5 defines the rungs
    // and states plainly that stepping down one is the spec's own designed
    // outcome -- "the feature ships if the gate passes; the game ships
    // regardless because the fallback rungs exist."
    //
    //   0  full        soft penumbra everywhere (C.10)
    //   1  half-res    shadow rays beyond LOD1 at half resolution with
    //                  neighbour reuse; near-player shadows untouched, sharp
    //   2  hard        binary occlusion only, no penumbra tracking
    //   3  off         no shadow rays; sun becomes flat N.L plus ambient
    //
    // All four are compiled into Raymarch.compute behind this one value, so a
    // single binary can be measured at every rung in one session -- which is
    // what AMENDMENT_8_12_PHASE7_GATE.md's counterbalanced arms require, and
    // what FPS_INVESTIGATION_RESULTS.md §3.2 shows a CROSS-session comparison
    // cannot deliver (the untouched arm drifted 27.15 -> 24.5 FPS on a code
    // path the change could not touch).
    //
    // DEFAULT: 0. The default is deliberately the FULL feature, not a
    // pre-emptive downgrade -- §6.5 says "measurement decides, not intuition",
    // and shipping a rung before the measurement exists would be intuition.
    // The shipping rung is a visual-quality judgement and is the owner's; see
    // PHASE_7_COMPLETION.md's FLAG list.
    public const int SHADOW_QUALITY_LEVEL = 0;

    /// Named rungs, so no caller writes a bare integer.
    public const int SHADOW_LEVEL_FULL_PENUMBRA = 0;
    public const int SHADOW_LEVEL_HALFRES_DISTANT = 1;
    public const int SHADOW_LEVEL_HARD_ONLY = 2;
    public const int SHADOW_LEVEL_OFF = 3;

    // ---- Fluid simulation (§7, Phase 5a) ----
    // §0.2 lists MAX_ACTIVE_FLUID at "~500,000 near-player (pool hard cap
    // higher)". It was carried at 500,000 from Phase 5a until 2026-09-11 as a
    // SPEC-MANDATED, never-measured number.
    //
    // RAISED TO 750,000 ON 2026-09-11, and the basis is worth stating exactly
    // because it is NOT the basis §0.2 names. §0.2's "raise only if" reads
    // "Phase 5 shows near-player scope insufficient" -- a NECESSITY test. What
    // was measured is AFFORDABILITY. Both halves, honestly:
    //
    //   MEASURED, cooled, counterbalanced (FLUID_TILE_CAP_RESULTS.md §13):
    //     750,000 costs nothing. p50 8.01 ms against a 7.31-8.49 baseline
    //     band, slot memory +7 MB (28 B/slot), peak tile demand 613 -- LOWER
    //     than the baseline's 679-729 -- and 8/8 gates green.
    //     A control rung (ceiling raised, volume held FLAT) isolated this: the
    //     ceiling itself is free. 1,500,000 is NOT: +32% p50, reproduced to
    //     0.1%, and it consumes up to 97% of the tile pool.
    //
    //   MEASURED, and the reason to bother: the old 500,000 clamp IS
    //     reachable. The chaos ladder hits it at 2x oversubscription and the
    //     un-slotted voxels "hang as static cubes in mid-air" -- the SAME
    //     artifact the 512-tile pool produced, which took two sessions to
    //     find and fix. Fixing the tile cap and leaving this one only moved
    //     the artifact's threshold.
    //
    //   NOT ESTABLISHED: that ordinary heavy play needs it. The late-game
    //     siege -- the most demanding realistic scenario built -- peaks at
    //     320,781 live, 64% of the OLD cap. §0.2's necessity condition was
    //     therefore not demonstrated, and this was shipped as a deliberate
    //     decision to pre-provision headroom, not as a measurement outcome.
    //
    // DO NOT raise to 1,500,000 without re-opening the tile cap: demand there
    // reached 838-990 against FLUID_TILE_POOL_CAPACITY's 1024.
    public const int MAX_ACTIVE_FLUID = 750000;

    // §7.2's sparse tile pool: how many 32^3 fluid tiles may be resident at
    // once. MEASURED, unlike most of this block -- see
    // FLUID_TILE_CAP_RESULTS.md for the nine cooled runs behind it.
    //
    // WAS 512, AND 512 WAS TOO SMALL. A tile costs one pool slot however
    // little fluid it holds, so wide-and-thin spreads exhaust the POOL long
    // before they come near MAX_ACTIVE_FLUID. Measured peak demand: ~680 in
    // the late-game siege, ~880 on a deliberately wide synthetic lattice, and
    // 733 in the older explosion-scatter scenario. At 512 the overflow was
    // VISIBLE -- §7.7 refuses cleanly, so the fluid simply never moves and
    // hangs in the air as a raw cube. 1024 clears real demand with ~35%
    // headroom and took that artifact to 0.0% of sampled mobile voxels.
    //
    // (Figures below are the 16 B/cell of that time; task 270b3 packed it to
    // 8.375 B = 0.26 MiB per tile, 268 MiB at 1024 and 125.6 at the play pool's 480.)
    // THE COST IS MEMORY, AND IT IS PAID UP FRONT: the per-cell buffers are
    // 16 B/cell x 32,768 cells = 0.5 MiB PER TILE, allocated at this cap
    // whether or not any fluid exists. 512 -> 1024 is 264 -> 520 MB on an
    // 8 GB machine. Frame time did not move (nine cooled counterbalanced runs;
    // between-cap spread 0.47 ms and non-monotonic, against 1.44-1.81 ms of
    // within-cap scatter).
    //
    // DO NOT raise this to 2048 "for headroom". 2048 is 1,032 MB and buys
    // nothing: a pool only has to exceed demand, and demand is ~680.
    public const int FLUID_TILE_POOL_CAPACITY = 1024;

    // THE PLAYGROUND / tg2 / play POOL (task 55, engine plan step 5b; plan §2's
    // ~250 MB fluid budget; owner Q39 (a)). Since task 54 the Playground admits
    // tiles for AWAKE fluid only, so resting sea and lakes no longer fill the
    // pool: the coast poolprobe peaked at 32 tiles, not 1,024. 480 tiles x
    // 0.5 MiB = 240 MiB GPU, the largest whole-tile count under 250 MB. No
    // alignment rule: FluidTileMap and FluidGpuSimulation take any count (the
    // dispatch grid folds rows past 60,000 groups; regionDims stay pow2).
    // A full pool still behaves as task 54 built it: nearest tiles win, a
    // refused tile is counted and stays remembered until there is room.
    // EVERY FLUID RIG KEEPS FLUID_TILE_POOL_CAPACITY (1,024), so their numbers
    // stay comparable; the Phase 6 brush-guard scene (also a Playground) is
    // pinned to 1,024 by its builder.
    public const int PLAYGROUND_FLUID_TILE_POOL_CAPACITY = 480;

    // §7.4's near-player active radius, in VOXELS (0.1 m each) => 128 m, chosen
    // to match C.5's LOD0 boundary so simulated fluid and full-resolution
    // terrain have the same reach. A slot whose home leaves this radius is
    // force-demoted (§7.7) -- freed, byte left in place, indistinguishable from
    // natural sleep.
    // ASSUMPTION, NOT MEASURED. Phase 5b's GPU-lane cost measurement is the
    // gate that has any business tuning it.
    // UNITS: VOXELS. A voxel is 0.1 m, so 1280 voxels = 128 METRES.
    //
    // STATED THIS LOUDLY BECAUSE IT HAS ALREADY CAUSED A WRONG RESULT. The
    // demo scene once carried 128 -- which is 128 VOXELS, 12.8 m, a TENTH of
    // this -- and a session mistook the two for each other, measured the
    // resulting speedup, and reported it as a performance win rather than as
    // a 10x reduction in simulated fluid radius. Never retype this value;
    // reference the constant, and write reductions as a visible fraction of
    // it (e.g. `/ 10`) so the relationship survives review.
    public const int FLUID_ACTIVE_RADIUS_VOXELS = 1280;

    // §7.6 sleep: consecutive ticks a slot may fail to move before its slot is
    // freed. The byte stays (§3.10 -- material truth is the terrain byte), so
    // this frees simulation cost, never mass.
    //
    // ASSUMPTION, NOT MEASURED. It is safe to keep small ONLY because an
    // applied move wakes its neighbourhood (§7.6 "any adjacent edit
    // re-promotes"): a drop stalled above a draining column is re-promoted the
    // tick the cell under it vacates, so the counter measures "genuinely
    // settled", not "waiting its turn". Raising it costs sim time on settled
    // pools; lowering it below ~4 starts freezing fluid that is merely
    // contended, which reads as fluid sticking to walls.
    public const int FLUID_SLEEP_TICKS = 8;

    // ---- Derived helpers (single source of truth; never re-derive inline) ----
    public const int CHUNK_EDGE_VOXELS = CHUNK_EDGE_BRICKS * BRICK_EDGE;   // 128
    public const int BRICKS_PER_CHUNK = CHUNK_EDGE_BRICKS * CHUNK_EDGE_BRICKS * CHUNK_EDGE_BRICKS; // 4096
    public const int BRICK_BODY_BYTES = BRICK_EDGE * BRICK_EDGE * BRICK_EDGE; // 512

    // Clipmap bytes contributed by one chunk. Used by the upload throttle to
    // decide how many chunks fit under MAX_CLIPMAP_UPLOAD_BYTES_PER_FRAME.
    public const int CLIPMAP_BYTES_PER_CHUNK = BRICKS_PER_CHUNK * 4;       // 16384

    public static int BrickPoolHighWaterBricks =>
        (int)(BRICK_POOL_CAP * BRICK_POOL_HIGH_WATER_FRACTION);

    /// §3.6's valve line for any brick pool cap (the tg2 world's, or a
    /// `-cpubrickcap` override): the same 0.85 fraction as the flat world's.
    public static int HighWaterBricksFor(int cap) =>
        (int)(cap * BRICK_POOL_HIGH_WATER_FRACTION);
}