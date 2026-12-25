# Known issues and rig rules (detail)

Moved out of CLAUDE.md on 2026-10-01 (owner: lighter sessions). Verbatim, nothing
dropped. CLAUDE.md keeps a one-line index; READ THIS FILE before touching
streaming, rendering, fluids, memory or any rig, and before quoting a number.

## RIG SELECTION RULE: terrain-identity gates vs live fluid

**Do not run the acceptance rig's identity/hash gates with a live fluid load
and treat the failures as bugs. They are expected, they are documented here,
and the assertions must NOT be loosened to make them pass.**

Gates C and D verify persistence by hashing a chunk's content, doing something
(reload, a 500 m round trip, a dig and refill), and asserting the content is
IDENTICAL afterwards. That assertion presumes **no legitimate writer is
changing terrain during the run**. Fluid is exactly such a writer: water flows
into the chunk between the two hashes, so the content genuinely did change and
the hash genuinely does differ. The gate is reporting the truth; it is the
question that no longer applies.

Measured with an 8,000-voxel tiled load (`run-acceptance-fluid.sh`), these fail
and are expected to:

- `no reloaded chunk changed content (N of 9 hash-mismatched)`
- `edits survived a 500m round trip: 0x… == 0x…`
- `no brick that was UNIFORM before the dig failed to coalesce back` — the
  tunnel refilled with water, so those bricks legitimately are not uniform air

**This is a rig-selection rule, not a defect and not a TODO.** Run the
terrain-only rig (`run-acceptance-rig.sh`) for persistence and identity
evidence; run the combined-load rig (`run-acceptance-fluid.sh`) for frame-time
and upload-pressure evidence under fluid. Do not merge the two by weakening an
assertion — a fluid-aware identity gate would be a **new gate with a different
contract** (hash only chunks fluid never touched, or snapshot-and-compare with
fluid paused), and designing one is a deliberate decision, not a cleanup task.

Anything that IS a real failure under combined load will be something other
than these three. §4.3's upload budget, for instance, fails under fluid for a
real and separate reason — see the LOD-cascade finding in
`docs/archive/FLUID_PERFORMANCE_AB_RESULTS.md` §3.


## Known open issues (act on these, don't rediscover them)

- **PLAYER CRASH (SIGSEGV, null read) IN THE BURST `ShellFillJob` ON A SHELL WORKER WITH `-crowncore 2` (task 243, 2026-11-19; quit-path cause FIXED 270b1, the mid-run crash still open).**
  3 of 3 launches of the keepBricks `-crowncore 2` builds crashed (2 just after their last shot, 1 between two poses: `oak_under` -> `oak_inside`);
  0 of 2 launches of the first `-crowncore 2` build (which also filled pure-interior bricks) and 0 of 3 OFF launches did. Same instruction every time
  (`lib_burst_generated` offset 367396, `KERN_INVALID_ADDRESS at 0x0`, threads ShellGen0/1/2, caller `FillShellChunk` <- `GenerateShellChunk` <-
  `ShellStreamer.WorkerLoop`; `~/Library/Logs/DiagnosticReports/Voxel Terraria 1 Byte BrickMap-2026-11-19-22{0410,1629,3305}.ips`). NOT reproduced
  in EditMode with safety checks (450 shell chunks, shells 1-3, round the oak and forest_eye, mode 2: no exception). `ShellFillJob` reads no tree
  data, so the content only changes what it floods / flattens; suspect a latent shell-fill bug that this content reaches (or a race on the shell
  workers). Do not use `-crowncore 2` in play until this is found. Default (`-crowncore 0`) is untouched.
  **UPDATE (task 270b1, 2026-12-03): one real cause found and FIXED -- the quit path.** A default player (270b capture, build before this fix) crashed
  the same way while quitting: `Voxel Terraria 1 Byte BrickMap-2026-12-03-143747.ips`, SIGSEGV on ShellGen2 in `ShellVoxelJob` <- `GenerateShellChunkRaw`
  <- `ShellStreamer.WorkerLoop`, with the main thread in `Phase4Bootstrapper.OnDestroy` -> `ShellStreamer.Dispose` -> `Thread.Join`: `Streamer.Dispose` had
  already freed the TerrainGen source the shell workers were reading. Fixed: Shells are disposed before Streamer; `StreamManager` / `LODCascadeManager`
  Dispose join their workers without a timeout before freeing (ShutdownOrderTests). Three launches since then quit normally with 81 / 82 / 98 chunk loads in flight,
  no crash report. **Not proven to be 243's crash:** it fits its 2 crashes "just after the last shot" (the quit), but not the third, between two poses
  (`oak_under` -> `oak_inside`), and the job differs (`ShellFillJob`). So `-crowncore 2` stays out of play until it is rerun on a build with this fix.
  **Task 253 (2026-11-21): NOT only `-crowncore 2`.** Same frame (`ShellFillJob` <- `FillShellChunk`, null read, ShellGen1/2) in 2 of 4
  `-solidprops` launches (level 1 at its end, level 3 mid-run; `Logs/overnight/253/*.ips`), and in task 250's `-fringe 0` (= default content)
  launch at 00:38 (`DiagnosticReports/Retired/...-2026-11-21-003830.ips`). So the latent bug is reachable by default content; more shell
  content raises the rate. Needs its own bug task.
- **NIGHT TORCH SCENE PEAKED AT ~6.0 GB; PLAY'S TORCH FILL AT ~3.4-3.6 GB (found task 230, 2026-11-17; DIAGNOSED + FIXED task 236, `-tfupload 0` = old).**
  Not the flood's CPU memory (union + caches + scratch ~48 MB; Unity's "allocated" flat; an EditMode flood of 3.8 M voxels = +16-29 MB).
  `footprint` samples: the growth was **IOAccelerator (Metal)**. `TorchFloodPool.Upload` issued ONE `GraphicsBuffer.SetData` per dirty data
  run (gaps < 64 units merged): up to 239 calls per upload, and on Metal **each call cost ~4 MB of GPU memory (about the whole data buffer,
  whatever it wrote)**, held until the GPU finished the frame. The capture's synchronous `Rebuild` ran 14 merges' uploads (903 calls) in ONE
  frame: +3.5 GB. Play's per-frame `Tick` fill (28 torches placed at once) did up to 81 calls per frame: footprint 3,445 / 3,603 MB.
  FIX (task 236, `-tfupload 1` default): one SetData per buffer per Upload over the dirty span (`TorchFloodPool.DirtySpan`; the words
  between already equal the CPU copy), and the synchronous Flush uploads once at its end. Night launch peak 5,985 -> 2,538 MB; play fill
  3,445 -> 2,422 MB; CPU union hash identical, GPU == CPU (VerifyGpu) both ways. LESSON for any GPU buffer: count SetData calls per frame,
  not bytes. Diagnostic `-tfmemmarks` (`[tfmem]` lines: footprint per frame that moved >= 32 MB, marks inside Rebuild/Flush/Upload).
  Capture caveat: `-costarms tf_tick,tf_on` makes tf_on REUSE tf_tick's pool (no Rebuild): put tf_on first.

- **A CLICK ON THE PLAYER WINDOW TURNS A CAPTURE RUN'S CAMERA (task 205, 2026-11-14; fixed for `-worldsurvey` only).**
  Once a click captures the mouse, `PlaygroundFlyCamera.Update` writes its own yaw / pitch into the camera EVERY frame, overriding the
  capture's `SetPositionAndRotation`. With the queue running while the owner uses the Mac, 205's first launch shot 6 of 20 frames at the
  wrong view (and the dash oracle followed the wrong camera). The world survey now disables the fly camera; other capture modes
  (look review, cost split, ...) still have the trap. Tell: arms of one pose that show different views, or numbers that move far from
  an earlier run at the same pose. Also (fixed in 205): the survey pre-applies its LAST arm before each pose; an arm ending in
  `_df1`/`_rh0`-style suffixes there used to reach `ApplyCompareArm` and kill the survey (no shots, player idles) -- `_dfN` is stripped now.
- **IL2CPP (THE PLAYER) MIS-TYPES A VALUE CARRIED ACROSS A `?:` INSIDE AN EXPRESSION (task 203, 2026-11-14; worked around, NOT a bug in our logic).**
  `w = (uint)byteField | (uint)a << 8 | ... | (flag ? 1u << 31 : 0u)` compiled in IL2CPP to a C++ temp typed `uint8_t` (the type of the
  FIRST operand) held across the branch: everything above bit 7 was lost in the PLAYER only. Mono (EditMode) and Burst were right, so every
  EditMode test passed while the player drew 0-radius fluid pockets. Rule for managed (non-Burst) code that runs in the player: no `?:` in the
  middle of a bit-packing or arithmetic expression whose first operand is narrower than the result -- compute the conditional part in its own
  statement. How it was found: the `[FluidPockets] plane ... plane fnv` log line (task 203) must equal the EditMode value for the same seed.
  The generated C++ is `Library/Bee/artifacts/MacStandalonePlayerBuildProgram/il2cppOutput/cpp/<Assembly>*.cpp` (grep the method name;
  the tell is `G_B<n>_0 = ((uint8_t)(...))` before a `goto`). No other FluidPockets / LandSig / Towns / Trees method shows it (checked 2026-11-14).
- **GPU BODY POOL FULL AT EVERY POSE SINCE 195a (task 201a, 2026-11-14; FIXED: sealed bricks take no GPU body, `-gpuseal 0` = old).**
  - Cause (accounting, `-gpupoolprobe 1`, `Screenshots/201a/table201a.txt`): demand 194-321 k bodies vs the 254,400 cap; 26-37 % of the mapped bodies were bricks no ray can reach (all-opaque in an opaque 1-voxel shell: buried rock, ore lumps, strata seams); trees +~55 k at the forest pose, towns ~0; full without trees/towns too (`-trees 0 -towns 0`: town_eye, redwood refuse). One-value dense bodies: 0 (tg2 already collapses them). Byte-identical duplicates 8-39 % (water surfaces at sea poses): NOT used, the next lever if needed.
  - Fix: `TerrainClipmap.Sealed.cs` stages INNER sealed bricks (1..14, shell inside the chunk) as a uniform handle, no body, recomputed at every upload (exactness argument in its header; `SealedBrickTests` oracle). 5 poses after: refused NOW 0 everywhere, no new refusals at any pose (before: +2.4 k to +7.5 k per pose, 21.9 k by the end), free 31-113 k bodies; identity: no-upscaler stills seal ON vs OFF 0 px at forest / town_eye / redwood (`-gpusealcmp 1`, residency held).
  - Task 207 (retry only what fits, default ON, `-retryfit 0` = old): the retry no longer re-queues the whole refused set per freed slot. Same build, same 3 poses, OFF -> ON: refusals over the run 2,806 -> 685, retried chunks refused again 2,180 -> 41 (`Logs/overnight/207/look_b{2,1}.out`). The pool is still full while a pose settles (jungle_high +552 refusals ON); 197's hand-over still covers what stays refused, and the lake-shore water face (197) still shows in some frames (a hand-over effect, not the retry's).
  - Left: 132 refusals during the launch's start-up load (before the first pose; pool peak 254,399 then). Chunk-border sealed bricks (another 17-58 k bodies) are not cut: their shell crosses into the neighbour chunk, whose GPU state (refused = air) can expose them.
- **THE CPU POOL VALVE EVICTED CHUNKS THE PLAYER CAN SEE (task 197, 2026-11-13; FIXED task 208, `-valveview 0` = old).**
  - Cause: §3.6's valve is LRU by admission frame, and admission runs nearest first, so the "coldest" chunks were the near ones. 23 % of the
    victims were in view (OFF launch: 19,488 of 83,149 valve evictions). They reloaded at once, and in between 197's hand-over drew shell 1's
    coarse copy (the blue water / grey rock faces at jungle_high and walk2) or nothing inside shell 1's hole.
  - Fix: out of view first, then in view beyond the load radius, then in view near (last resort, counted); farthest first, LRU breaks ties.
    ON: 0 in-view victims over 78,139 valve evictions.
  - NOT FIXED, found by it: the GPU body pool now stays FULL at every pose (254.4 k in use vs 203-251 k with the old order). The old valve freed
    GPU bodies by dropping in-view chunks. GPU refusals 857 -> 1,190, and 31-138 chunks stay refused at the shot (drawn by the hand-over).
    The valve still churns ~12 k evictions per pose: the load set is bigger than the valve line, and evicted far chunks reload.
  - Task 216 (owner Q-AI (a)), DEFAULT ON since task 218b (`-gpuviewevict 0` = 207's path): the GPU body pool drops out-of-view, farther
    box chunks for a refused in-view / 5x5 chunk (TASKS.md "Task 216"; tests `GpuViewEvictTests`). 218b's launch pair (today's defaults, trees ON,
    jungle_high / walk1 / walk2, `Logs/overnight/218b/`): refusals over the run 81 -> 70 at walk1/walk2 (61 -> 58 at jungle_high, where it
    acted once), refused in view at the shot 23 -> 22 / 8 -> 6, 12-13 in-view chunks mapped by it (17 victims, 8,183 bodies). SMALL effect, and
    why: most chunks still refused at the shot lie on the box's FAR EDGE (Chebyshev 7-8 from the camera chunk), where almost no out-of-view chunk
    is farther, so it rightly finds no victim. Pool still full at every pose; the hand-over still draws what stays refused.
- **JUNGLE_HIGH FOOTPRINT 9-10 GB: THE MEMORY WATCHDOG KILLED THE PLAYER (task 216, 2026-11-16; DIAGNOSED + FIXED task 218, 2026-11-16).** Today's defaults, high preset,
  `-worldsurvey 1 -mapversion 4 -wsarms native_sf0 -lookwait 45 -mirrorprobe 1`, first pose jungle_high (5772.8,566.3,5024.2): both 216 launches passed
  8,192 MB about 6 min after start and `tools/mem-watchdog.sh` killed them (9,088 / 9,782 MB; `Logs/overnight/216/killed/`).
  - Isolation (task 218, `Logs/overnight/218/`): `-trees2 0` peak 3,120 MB (`t0.mem`); trees ON 2.4 -> 10 GB in ~2 min (`on.mem`, watchdog 07:33:56). `footprint`
    categories: **Untagged** (native heap) 978 -> 5,114 MB, graphics flat at 1.17 GB (`on2.fp20/35/60.txt`). `-memwatch 4000` (task 218's diagnostic) printed its
    10 s line until t 284 s and then nothing: the MAIN THREAD sat in one frame, right after the first shot's settle frames = the survey's `-mirrorprobe`
    `GenProbeLines`: ONE `FarQuery.GetVoxels` over every resident uniform-air chunk x 1,024 points (~0.7-1.3 M points).
  - Cause: the point path (`PointTree`) re-gathered the trees for EVERY voxel column, and with world trees `GatherLib` took ~23 KB of `Allocator.Temp`
    scratch a call. FarQuery's `PointJob` is ONE `IJobParallelFor`, and Unity gives a parallel-for's Temp back only when the WHOLE job ends
    (`TempAllocThreadProbeTests`: 4,000 batches x 64 KB = +235 MB; `job.Run()` per call = +1 MB; `Logs/TerrainGen/temp218/probe.txt`).
  - FIX (task 218): `GatherLib` scratch = `UnsafeUtility.Malloc` / `Free` (Persistent, freed before it returns); `PointTree` gathers once per CHUNK COLUMN
    (128-aligned, `& ~127`: Generate's own footprint) into `PointColumn` lists that are Malloc'd and freed at the end of each batch. Test
    `PointTreeMemoryTests` (16,384 air points in distinct columns): +332 MB / 4,060 ms -> +0 MB / 377 ms. Player, same flags + forest pose: peak 2,560 MB,
    all 4 poses shot (`Logs/overnight/218/look_fix.out`). Any other `Allocator.Temp` inside an IJobParallelFor's Execute has the same pile-up.

- **WHITE DASHES ON STEEP FACES = sun-lit 1-voxel treads lit by their own face where FarSlopeNormal's test fails (task 198, 2026-11-14; FIXED by DEFAULT task 215, 2026-11-15: `-dashfix 2` (task 205, top faces only) is the default in play, rigs and capture; `-dashfix 0` = the old call).**
  - Task 215 check (one launch, 205's flags, arms `_df0` vs default): predicted dash px still dashing: cliff_snow 1,296 -> native 6 / dyn 12 -> 1; forest_breaks 374 -> native 0 / dyn 15 -> 0; cave_mouth unchanged (0.16 % px). `Logs/overnight/215/look.out`, `Screenshots/215/sheet215.png`, `zoom215.png`.
  - The treads are REAL voxels (CPU oracle on the generator's shell cells: every dash over a sun-lit tread is one; 0 inside-starts). Past 50 m `CubeLight` averages a staircase's top/side light, so treads are invisible -- EXCEPT where `CubeFilterWeight` is 0 because `FarSlopeNormal` returns false (`p.y < lo - tv || p.y > hi + tv`: the 3D wall (ledges, bench lips, cliff relief) is > 1 far texel outside the 2.5D column bracket). There a sub-pixel tread hit at 1 ray/pixel takes full top-face sun: a 1-px white dash.
  - Evidence: forest_breaks windows with 3,786 / 1,186 sun-lit tread px where the test holds show 0 dashes; dash px over sun-lit treads predicted 66 / 66 (forest) and 122 / 125 (cliff_snow). `Logs/overnight/198/look_a6.out`, `Screenshots/198/viewer.html`. Fix options in HANDOFF 198.
- **THE *Diag FAR-SHADING KERNEL NEVER LOADED IN A PLAYER: every cost-split counter window read 0 (found task 244, 2026-11-20; FIXED task 244).** `CSMainFarShadeDiag` had 32 Metal buffer slots (cap 31, indices 0-30; likely since task 193's sky-fill history, logged since task 206's KernelHealth): Player.log `'buffer' attribute parameter is out of bounds`, then `[kernels] FAILED: Raymarch.CSMainFarShadeDiag did not load` (already in Logs/overnight/219 and 221). So every ShadowStats counter line ([sun], [nearsh], far / shell counters, `-raystats`) read 0 and the far-shading debug views drew magenta in player builds since then; counter numbers read in a PLAYER build since then are void (the earliest kept logs showing it: tasks 219, 221). Fix: the *Diag twins fold `_UseLODCascade` to 0 like task 206's flood twins (29 slots) and RaymarchFeature draws them only while the cascade is off (always with shells on).

- **DEBUG VIEWS 1-14 AND THE DEBUG PIXEL DID NOT WORK IN A PLAYER BUILD (found task 198, 2026-11-14; FIXED task 206). The torch flood's far-shading kernel was broken the same way (play's kernel with the flood on, since task 193).** Metal compiles a kernel at its first dispatch; three kernels failed there (Player.log `program_source:..: error`, then `Metal: Failed to create compute library`): `CSMainFarShade` (debug views / debug pixel) on `as_type cast from 'bool' to 'float'` (HLSLcc's code for SkyHistFetch's early return inside an unrolled loop, task 193), `CSMainFarShadeFlood` and `CSMainFlood` on that AND on 33 Metal buffer slots (cap 31, indices 0-30: "'buffer' attribute parameter is out of bounds"; task 193's SkyHistR/W took them from 31 to 33). The dispatch then did nothing and the frame kept the last image: launch A (`Logs/overnight/206/look_A.out`) shot debug views 1-3 = beauty (0 px differ) and a whole second pose = the first pose's last frame. 198's "more uavs (9) than the maximum supported (8)" did not appear in task 206's logs. FIX (task 206): non-diet-2 kernels read the height pyramid through a read-only alias `HeightMipRO` (9 -> 8 UAVs) and walk SkyHistFetch's probes backwards (same answer, `KernelHealthTests`); the flood twins fold `_UseLODCascade` to 0 (29 slots) and RaymarchFeature draws them only while the cascade is off (always while the shells draw). All 17 other kernels' Metal source, incl. every diet-2 play kernel, is byte-identical (`Screenshots/206/msl206.txt`). LOUD now: `ComputeShader.IsSupported` said TRUE for the broken kernels and the errors never reach `Application.logMessageReceived`, so `KernelHealth` uses a GPU heartbeat: DebugBuffer[0..2] = NaN before an unverified kernel's dispatch, read back; NaN = it never ran -> one `[kernels] FAILED` error, frames painted MAGENTA, `RaymarchFeature.KernelFailFrames`. Not covered: the diet-2 kernels (no DebugOut, code frozen) -- `run-look-review.sh` still greps Player.log for `program_source` errors. The magenta paint itself has not run in a player (no broken kernel left to trip it); its input, NaN on a broken kernel, was read in launch A.

- **TREES (`-trees 1`) OVERFLOWED THE SHELL 1-2 BRICK POOLS (task 180, 2026-11-06; FIXED task 188, 2026-11-12, compact 2-value shell bricks).**
  - Cause: canopies add dense bricks (a second surface), 92 % of them two-valued (leaf/wood + air), each a full 512 B body. Jungle pose: shell 1 / 2 at 120 / 117 % of PoolCap (180's FULL; it was the jungle pose, not the forest one).
  - Fix: `ShellBrickPack` (<= 2-value bricks = 17 uints, 7 per body, handle bit 30). Jungle ON 120 / 117 % -> 49 / 63 %; adversarial solid cover <= 94 % (shell 3) on both poses (`Logs/TerrainGen/trees188/`). `-shellpack 0` = the old storage.
  - Still open: shell 3's PAGE table (PageCap 320) runs 69-84 % at these poses with or without trees; shell 3 ADV bodies 89-94 %. Trees stay default OFF (owner decides).

- **THE GPU FLUID CA READS ITS TERRAIN FROM THE TIER-0 GPU MIRROR BOX (found task 93e, 2026-10-16; FIXED 2026-10-16 by the FLUID TERRAIN DIRECTORY, owner Q55 (b) -- see the last sub-bullet; the 16^3 box is now the default with `-shells 1`).**
  - `FluidCA.compute` `SampleVoxel` reads `ClipmapBuffer` / `BrickDataBuffer` and returns AIR outside the box. The fluid active radius is 128 m (`FLUID_ACTIVE_RADIUS_VOXELS`).
  - Today's tg2 box (32 x 8 x 32, +-192 m) covers that. Task 93e's 16^3 box (`-smallmirror 1`, opt-in) covers only >= 89.6 m.
  - So awake fluid between the box edge and 128 m would see rock and water as air. The CPU apply re-validates every op (`FluidOpListReadback.ApplyRange`), so the world is not corrupted. But that fluid stops flowing (stale ops dropped).
  - Amendment 8.15 §1.2 lists the fluid CA as NEAR (128 m, every preset); it did not account for this read path.
  - Any smaller GPU box needs either the owner's OK to give the fluid CA box reach, or a separate terrain source for fluid outside the box.
  - **FIX (task 93e second run, Q55 (b)): `TerrainClipmap.FluidDir.cs`.** Resident chunks OUTSIDE the box that a resident fluid tile (+1 voxel) touches
    (`FluidGpuSimulation.PublishFluidChunks` each tick) get an entry in a second lookup: index by STORE-ring slot (pow2, `&` mask) -> entry,
    entry coords (alias check), 4,096 handles per entry; dense bodies at their CPU pool index in `BrickDataBuffer`. Written FROM the CPU in
    `UploadDirty` under the same budget; an index slot is published after its handles and cleared at once on unwant / evict / entering the box.
    `SampleVoxel` reads it outside the box (`_FluidDirRing.w` = 0: the old AIR path). The wake gate waits for the entry (`FluidDirHolds`).
    64 entries (1 MB) at start, grows to 1,024 (16 MB, refusals counted). `-fluiddir 0` = without it (fluid past the box freezes again).
    Evidence: `FluidTerrainDirTests` (water at ~106 m, outside the real 16^3 box, flows move for move as with the CPU's terrain and as inside the box);
    `MODE=fluidprobe EXTRA="-shells 1 -shellworkers 3 -fluidfar 110"`: a pool 111 m away, out of the box: 0 ops in 20 s with `-fluiddir 0`,
    10,212 of 13,671 voxels moved out of the box with it (`Logs/overnight/93e2-fluid-{before,after}.out`). **Task 93f (D3, GPU brick pool)
    must map these entries' dense bodies too** (they are read at their CPU pool index today).
- **SHELLS (`-shells 1`) COST +10-15 ms AT STEADY STATE AND NEVER FILL WHILE WALKING (task 93b, 2026-10-15, NOT FIXED -- cost: the primary shell march (93b4; read caches -0.6 to -2.4 ms; task 99's sky-ray exit -4.7 / -2.6 ms, ON; 93b5's air-brick mask halves its iterations but saves at most ~2 ms; exact one-leap version -2.1 / +0.8 ms, off); fill: throughput fixed by 93b2, brick caps fixed by 93b2 part two (fill on shells 1-2), walking now short on WORKERS; fill cost cut to ~5-15 ms/chunk by 93b2d; `Screenshots/93b/perf93b.txt`).** Play settings (fsr3 540, quality, far band + shadows + far shading), warm, ABBA. Steady (cost split, streaming pinned): p50 52.4 -> 67.6 ms (walk_near), 35.9 -> 46.3 (walk_open); filling longer (420 s) changes nothing. Paired arms (93b; the split is WRONG, see FAR-BAND HALF below): shell march ~+3 ms over tiers 1-2; the far band drawn AFTER the shells (`tFar = tShellEnd`, task 85) costs ~+11 ms more than after the tiers (far_off saves 13-19 ms ON vs 2-6 OFF). **FAR-BAND HALF, task 93b3 (2026-10-16; `Screenshots/93b3/split/`, `Logs/costsplit_2026-10-16_194728.txt`, one ON launch, `-keeptiers 1`, battery 21 -> 13%): the far band costs ~0 after the shells; the +12-15 ms is the SHELL MARCH.** 93b's `far_off` arm binds a 1-element dummy as `FarResident`, and `ShellMarch` reads it for the tier-0 hand-over (`ShellTier0Holds` / `ShellTier0Missing`): with it every primary shell march ends ABSENT at its first tier-0 voxel, so `far_off` turned the shells off too. Clean arms (saved p50 ms, walk_near / walk_open): `farprim_off` (far march 0 steps, residency bound) -0.1 / +0.9; `fshadow_off` +0.1 / -0.1; `fshade_off` -0.1 / +1.2; `shells_off` (tiers 1-2) +15.5 / +12.2; `tiers_farprim` +15.8 / +15.3; `far_off` +16.0 / +19.2. Far counters (ShadowStats 40-47, far-shading kernel): after the shells 0.8 far steps per far ray (walk_open; every far start = a shell ABSENT end, mean 51 m), after the tiers 19-20 steps per ray. Shell-march heat (`-costsplit` `_shellheat.png`, debug view 13): walk_open distant terrain 49-96+ iterations per pixel, sky 25-48 (ends ABSENT at ~51 m); walk_near only a top-right patch reaches the shells (red, >= 96) yet the shells still cost +15.5 ms there. **SPLIT, task 93b4 (2026-10-16, AC power, warm; `Screenshots/93b4/`, `Logs/costsplit_2026-10-16_223720.txt`): the PRIMARY shell march (`ShellMarch(rayStart, ...)` in CSMainBody) is the cost; the shell-hit sun shadow is small; nothing else runs per pixel.** Saved p50 ms (walk_near / walk_open): `shellmarch_off` (primary shell march + the far march after it skipped) +13.7 / +19.1; `shellshadow_off` +3.0 (26 shadow rays a frame: noise, FULL range 3.9) / +2.4 (31.8 k rays x 16.6 iterations); `shells_off` +15.5 / +11.3. Counters (ShadowStats 48-59, far-shading kernel): walk_near 5.8% of pixels (the top-right sky) run the march at 94 iterations each (2.85 M a frame, 5.5 per pixel; SIMD lanes wait on them); walk_open 62% at 40.7 (no hit, ends ABSENT ~51 m) / 105.9 (hit) iterations, 30.3 per pixel. Iterations by step: AIR BRICKS of paged chunks 75% / 43%, uniform air chunks 13% / 34%, tier-0 leaps 10% / 17%, cells 1% / 6%. So the cost is the ITERATION COUNT (no empty-space skipping inside a paged shell chunk), not the per-iteration reads. FIX (93b4, byte-identical: 0 px differ, no-upscaler stills): one-entry resolve + page caches in `ShellMarch` (`SHELL_CACHE_ON`; CPU twin `ShellRayReference.March(useCache)`, `ShellMarchCacheTests`): directory reads per iteration 0.90 -> 0.20 / 0.89 -> 0.46; p50 66.3 -> 63.7 (walk_near, noise 1.6) / 47.9 -> 47.3 ms (walk_open, noise 0.2) (`Logs/costsplit_2026-10-16_233425.txt`, ABBA in one launch). The rest needs design (owner question in 93b4's HANDOFF: an air-brick mask for shell chunks). **AIR-BRICK MASK, task 93b5 (owner Q58 (a), 2026-10-17, AC power, warm; `Screenshots/93b5/`): iterations down as estimated, frame time NOT -- the iteration count is not the lever it looked like.** A 64-bit mask per shell page (bit = a 4x4x4-brick group holds a non-air brick; `ShellStore` header AIR-BRICK MASK, the page buffer's tail, 33 KB High / 62 KB Ultra), built on every Store (generated, op/summary redraws, fill), exact by test (`ShellAirMaskTests`: page scan, 3,063 rays mask on = off field for field, a mutation caught). `ShellMarch` uses it EXACTLY: in an empty group it takes the same one-brick `LeapSpanReseedClosedForm` calls in an inner loop with no reads (one closed-form leap over the group rounds t differently). 0 px differ (no-upscaler stills, both poses). Shell iterations per pixel 5.53 -> 2.49 (walk_near, -55%) / 30.33 -> 21.68 (walk_open, -29%), but p50 mask on vs off: +2.8 / +0.6 ms SLOWER (`Logs/costsplit_2026-10-17_023103.txt`, noise 0.1) and +1.3 / +1.3 (`..._025258.txt`, noise 1.2-1.7); p99 worse too. The inner loop still does every brick leap (1.56 M / 4.31 M a frame) and splits SIMD lanes between two loops. Diagnostic `shellgroup` arm (one closed-form leap per empty group, NOT bit-exact, capture only): 63.9 / 46.0 vs off 65.4 / 48.0 ms = -1.5 / -2.0 ms, 0 px differ in the same stills. So even the whole air-brick share is worth ~2 ms of the shells' +12-15: most of the march's cost is not its air-brick steps. **EXACT GROUP LEAP, task 93b5 (b) (Queue decisions Q59, 2026-10-17, AC power, warm; warm-up `Logs/tg2world_20261017_040606.txt`, `Logs/costsplit_2026-10-17_041222.txt`, `Screenshots/93b5b/`):** the inner loop is replaced by ONE leap per empty group, made exact by an EXIT-PLANE leap (`ShellLeap`: t = (plane - start) x tDelta from the plane itself; an axis crosses exactly the planes whose t <= the exit t, corrected against that t, no eps; normal = the first axis whose crossed plane has that t), so a leap's state depends on its exit t alone (`ShellAirMaskTests`: one group leap = its brick leaps on 20,000 rays incl. 5,624 edge/corner exits; 3,063 rays mask on = off field for field; GPU raw stills mask on vs off 0 px at both poses). Shell iterations per pixel (today -> mask) 5.53 -> 2.56 / 30.33 -> 21.89. But the exit-plane leap ALONE (no mask, arm `shellleap_new`) costs +5.0 / +6.1 ms p50, and vs today's march the mask + that leap is 63.5 vs 65.7 ms (-2.1, noise 2.8, p99 189 vs 106) at walk_near and 49.0 vs 48.2 (+0.8, noise 1.2) at walk_open; the new t also moves 440 px (0.021%, scattered 1-7 level speckles on the distant sea, walk_open; walk_near 0) vs today. So mask use stays OFF (`-shellmask 1`), and mask off keeps the OLD leap byte for byte (`SHELL_PLANE_LEAP`); owner question in 93b5's HANDOFF. The CPU side (3 workers) costs ~0. Shells 1-2 (and 3 at walk_open) go FULL (page cap) at both walk poses with 200-1,140 chunks unstored. Moving (MODE=walk 5 m/s): shell 1 holds only ~76-208 chunks, shells 2-7 none, the whole walk; 2,347 shell chunks generated in 3 min, 1 over-budget frame -> NOT the upload cap. **FILL HALF, task 93b2 (2026-10-16; `Screenshots/93b2/`): TWO causes, counted per shell (`ShellStreamer.Counters.cs`; `-walkshellwait S` waits at the start pose first).** (1) THROUGHPUT, FIXED: ~90% of a shell chunk's generation was its column pass, which depends on (shell, x, z) only and ran once per LAYER (13 per shell-1 column; task 30's tier-0 bug). Column reuse + column affinity (`ShellStreamer` header COLUMN AFFINITY; `-shellcolreuse 0` = old): generated in one launch 3,598 -> 9,948; walk's end held s1 207 -> 1,049, s2 125 -> 351, s3 146 -> 639, s4 0 -> 141 (`Logs/tg2world_20261016_{033121,034216}.txt`). Not churn at the hole edge, not drops (dropped on arrival 10-20 per launch), not recentres. (2) BRICK POOL CAPS, NOT FIXED (owner): at the walk's start pose shell 1 is FULL on BRICKS (not pages) at 1,130-1,338 of 2,168 chunks (~55%), shell 2 at 510-610 of ~2,000 (~28%); unfilled shells 1-2 are 67% mixed chunks (caves below the surface) vs 26% in filled shell 3. And shell 1 alone takes ~77% of 3 workers while walking, so shell 3 still drains. Target >= 90% of the band NOT met; see 93b2's HANDOFF. **PART TWO (owner Q54 (a), 2026-10-16): task 83's cave fill now runs on shells 1-2 too (`FIRST_FILL_SHELL` = 1; `-shellfillfrom 3` = the old bytes, diagnostic).** Same build, 3 min walk, counts only (`Logs/tg2world_20261016_{144656,144009,145541}.txt` = A2 fill-from-3, B2/B3 fill-from-1): (2) CAPS FIXED -- start pose: shell 1 complete in 52-53 s (2,170/2,170, 68% of its brick cap) vs FULL at 1,339; shell 2 1,963-1,990/2,001 at the walk's start (82% of its cap) vs FULL at 612; FULL refusals over the launch s1 14 -> 0, s2 13 -> 0. WALKING, NOT FIXED and now WORSE for shells 2-3: walk's end s1 948 -> 766-769, s2 322 -> 135-147, s3 644 -> 416-467, s4 142 -> 6-40. Cause: the fill costs +24-25 ms per shell-1 chunk on a worker at the start pose, +44-54 ms over the launch (column + voxel 19-20 / 41-44 ms), shell 2 +27-29 ms; most of it is the MOUTH pass (Editor, shell 1: generator 91, fill without mouths 107, with mouths 148 ms, `Logs/Shells/fill83_prefilter.txt`). Shell 1 never goes FULL any more, so nothing rations it: it takes ~80% of the 3 workers while walking (28 chunks/s) and shell 2 gets NONE (B3: 0 shell-2 chunks generated in the 3 min walk). Not a cap, not churn: WORKER THROUGHPUT (owner question in 93b2's HANDOFF). Memory ON: +387 MB peak (2,940 MB), Metal +340 MB, tiers 1-2 still allocated. **FILL COST, task 93b2d (owner Q56 (a), 2026-10-16; `Screenshots/93b2d/`): FIXED to <= ~10 ms per shell-1/2 chunk, same bytes.** The fill timed per phase (`ShellChunk.FillMs`, `ShellStreamer.CountersReport` lines `f1..`): the cost was NOT the mouth sub-sampling (0.7-7 ms) but the mouth CANDIDATE SCAN (24-41 ms per filled chunk on a worker; `TouchesSeed` on every solid fill-zone voxel of 2M) plus the flood's seed scan (2-5 ms). Both scans now start each column at `ScanLo` (below it no seed can touch: the column's and its side neighbours' open height, halo/top seeds, op boxes); `-shellfillfast 0` = the old scans. Fill per filled chunk, whole launch, same build, ABBA on battery (A2 after a 14 min idle gap): s1 52.1 / 45.4 -> 9.3 / 9.5 ms, s2 40.8 / 35.2 -> 8.8 / 9.3, s3 47.3 / 36.7 -> 14.1 / 15.1. Walk's end held A -> B: s1 938-1,001 -> 1,216-1,303, s2 390-471 -> 677-701, s3 602-654 -> 650-654, s4 135-312 -> 257-338; start pose s1 complete 33-42 -> 23-24 s, s2 70-92 -> 61-65 s (`Logs/tg2world_20261016_{183836,184518,185200,191249}.txt`). TARGET >= 90% STILL NOT MET (s1 ~58%, s2 ~32%, s3 ~39%): shell 3 gets NO worker during the walk in any arm (its chunks cost 17 + 104-113 ms column + voxel), shell 1 takes the workers (10,700 generated, 8,700 evicted as the box moves). **93b RE-RUN (2026-10-17, after 93b2/93b2d/93b3/93b4/93b5/93d-g, mask off):** steady still +12.7 ms (walk_near 53.3 -> 66.0) / +13.9 ms (walk_open 34.1 -> 48.0), noise 0.0-0.9; shells 1-3 now FILL at the pinned pose (7/38/89 s), so filled or not the cost is the same. Shells not drawn (tier 0 + far band, tiers 1-2 no longer allocated) = 50/30 ms, 3-4 ms UNDER today's play: the shell march costs ~16-18 ms, tiers 1-2 ~4 ms. Moving (walk): ON 42.3 = OFF 42.0 ms p50, >33 ms 79% both; shell 1 holds ~1,000-1,860 of 2,170 and shell 2 ~400-800 (was ~76 / 0), shells 3-7 still 0 while walking. Peak memory ON 2,422 vs OFF 2,380 MB, Metal 1,304 vs 1,179 MB; GPU body pool peak 243,847 of 254,400 (96%). `Screenshots/93b/rerun/perf93b_rerun.txt`. **SKY-RAY EXIT, task 99 (owner Q61 (a), 2026-10-17, AC power, warm; warm-up `Logs/tg2world_20261017_101838.txt`, `Logs/costsplit_2026-10-17_102453.txt`, `Screenshots/99/`): FIXED a part, ON by default.** A rising shell ray whose voxel is at or above `ShellStreamer.SolidTopY` (running max, never lowered, of the top of every non-air brick a `ShellStore.Store` was given, redraws included) -- and, for a primary ray with the far band on, 2 voxels over the far band's max height (`FarMarch`'s first test then stops it at once from any later t) -- ends there as a no-hit (`ShellSkyY`, `SHELL_END_SKY`; CPU twin `ShellRayReference.March(skyY)`, `ShellSkyExitTests`). Exact: no-upscaler stills ON vs OFF 0 px at both poses. ABBA in one launch, p50 (p99) ms: walk_near 63.6 (111) -> 58.9 (106), -4.7, noise 0.9; walk_open 46.6 (88) -> 44.0 (81), -2.6, noise 0.6. Iterations per SKY ray (no shell or far hit): 94.3 -> 82.2 (walk_near) / 39.7 -> 29.9 (walk_open); 100% / 89% of sky rays end by the exit. Bound in play: shell top 1,100.8 m, far max 1,100.0 m (the world ceiling), so walk_near's rays (eye ~956 m) still climb ~145 m first. `-shellskyexit 0` = the old march. What is left of the shells' cost: walk_open's HIT rays (105.9 iterations each, 6% of pixels) and the sky rays' climb to the bound (air chunks 47% / tier-0 leaps 17-20% of iterations). **COLUMN SKY LEAP, task 116 (owner Q66 (a), 2026-10-22, AC power, warm; warm-up `Logs/tg2world_20261022_202312.txt`, `Logs/costsplit_2026-10-22_202941.txt`, walks `Logs/tg2world_20261022_{203606,204059,204554,205047}.txt`, `Screenshots/116/`): exact, NOT faster, so OFF (`-shellcolleap 1`); the shell-march line closes (PERF_30FPS_PLAN step 1's rule).** Per page 16 bytes of column tops (highest non-air brick per 4x4-brick column); a rising ray above its column's top leaps to the column's (or chunk's) edge. 0 px (raw stills). Shell iterations per sky ray 82.2 -> 29.5 (walk_near), per pixel 30.3 -> 19.0 (walk_open); air bricks 75 -> 31% / 48 -> 33% of primary iterations. Frame p50 leap ON vs OFF (F X X F): walk_near 65.4 vs 63.6 pooled (X passes 61.9 / 66.0), walk_open 45.5 vs 45.7; MODE=walk 3 min ABBA ON 41.91 / 41.51 vs OFF 41.50 / 41.89 ms, p95 77.9 / 74.9 vs 73.4 / 73.9, > 33 ms 79.2 / 78.8 vs 79.5 / 80.4%. Third time (93b5, 93b5 (b), 116) a large cut in shell iterations bought ~0 ms: the march's cost is not its step count. **PLAY DEFAULT, task 93c (owner Q63 (a), 2026-10-17): play (`./run-play.sh`) now STARTS with the shells ON (3 workers; F6 "LOD shells" / `-shells 0`), without 93b's third run.** Standing-still frames in play are expected ~8-11 ms slower than the old default (estimate: 93b re-run's +12.7 / +13.9 minus task 99's -4.7 / -2.6; NOT measured), equal while walking; checked at the next performance milestone (`later/102-shell-march-cost.md`). Rigs/capture runs unchanged (shells only with `-shells 1`). **PROBES, task 130 (2026-10-23, battery, warm; `Logs/costsplit_2026-10-23_162359.txt`, `Screenshots/130/perf130.txt`): the same march ALONE in a small kernel (`CSShellProbe`, arm `shellsplit`) costs 8.1 / 9.5 ms vs 18.2 / ~21 ms inside CSMainFarShade (walk_near / walk_open): ~55% is the big kernel's context (H1), ~45% the march itself; a second warm-cache march adds 11.3 / 12.6 ms (execution-bound, not cache misses); SIMD efficiency 0.91 / 0.93 (not divergence). Plan rule -> R1 (shell pre-pass), owner Q84.** **SHELL PRE-PASS (R1), task 132 (owner Q85 (a), 2026-10-23, AC power, warm; warm-up `Logs/tg2world_20261023_175145.txt`, `Logs/costsplit_2026-10-23_175808.txt`, walks `Logs/tg2world_20261023_{180502,180940,181427,181906}.txt`, `Screenshots/132/`): FIXED a part, ON by default (`-shellprepass 0` = one pass).** CSMainFarShade runs twice around `CSShellPrepass` (the primary shell march alone): pass 1 draws every 8x8 group with no shell ray, pass 2 the others with the pre-pass's result (Raymarch.compute `ShellPre`, 20 B/px = 9.9 MiB at 960x540). Exact: raw stills ON vs OFF 0 px at both poses. ABBA p50 (p99) ms: walk_near 73.8 (128) -> 69.6 (123), -4.2, noise 1.5; walk_open 48.8 (90) -> 41.8 (64), -6.9, noise 0.5. MODE=walk (performance preset, noon) p50 12.73 -> 12.46, p99 37.1 -> 33.8, > 33 ms 1.63 -> 1.14%. About half of 130's ~10 ms context share came back (pass 2 re-runs tier 0 for the non-shell lanes of handed groups); the march's own half is R6's. **KERNEL DIET (R6), task 134 (owner Q86 (a) / Q72 (b), 2026-10-24, AC power, warm; warm-up `Logs/tg2world_20261024_140957.txt`, `Logs/costsplit_2026-10-24_141618.txt`, `Screenshots/134/`): FIXED a part, ON by default (`-shelldiet 0` = the *Diag kernels, the code before).** The play kernels CSMainFarShade / CSShellPrepass compile without counters, diagnostic fields, shell debug views, `_DebugShellSkip` arms, the air-brick mask, plane leap and column sky leap (all kept in the `*Diag` twins, dispatched for counter windows / debug views / those flags); `ShellByDistance` per distance band. Exact: raw stills 0 px at both poses and cliff1. ABBA p50 (p99) ms: walk_near 69.0 (124) -> 62.1 (110), -7.1, noise 2.2; walk_open 41.8 (60) -> 36.3 (58), -5.5, noise 0.3. Dead OFF-by-default code was NOT free: it cost ~6 ms through the kernel's register / code footprint (H1).
- **OWNER PAUSE (`tools/heavy.sh pause|resume|status`, tasks 14/14b, 2026-10-03) DRAINS, it does not freeze.** The current lock holder runs to completion; every new `unity_lock_acquire` waits (no timeout) until `resume`, then the usual 45 s clear check. It takes effect at the next LOCK ACQUISITION or, since task 16, at the next LAUNCH of a script that takes the lock once and loops (`run-lavalight-ab`, `run-upscale-ab`, `run-roofskip-ab`, `run-perf60`, `run-looksweep`, `run-overhaul-batch`, `run-flyfast`, `run-farband`, `run-phase7-lighting-ab`): each calls `unity_hold_wait` before every player launch / build step / sub-rig, KEEPING the lock while it waits (`resume` touches it), and before the `sleep 60` / `COOL` settle, so the settle follows the pause. Those in-loop waits skip the 45 s clear check (the script owns the lock). Proven 2026-10-03 on `ORDER="S S" MINUTES=1 ./run-perf60.sh` (`Logs/overnight/16_perf60_pause.out`): launch 1 finished, `held by owner pause -- waiting`, listed under "waiting on the pause", ran arm 2 after `resume`. A NEW looping script must do the same or it drains to its end; per-launch callers (`run-tg2world.sh` loops) stop at the next launch. A run that printed `NOTE: owner paused during this run` may have contaminated timings (Mac likely in use) -- rerun that arm. Nothing frees RAM early any more (the owner dropped `--kill`).
- **SAVE-CAPPED EVICTIONS ARE NEVER RETRIED UNTIL THE CAMERA MOVES A CHUNK -> stray resident chunks alias into the GPU mirror box (task 21, 2026-10-04; FIXED by task 26, 2026-10-04 -- see the last sub-bullet).** `MAPV=4 MODE=poses`: the validator reports `MIRROR lost 12232 / 5249 / 0` and `stale 2 / 2 / 1` at `peak_from_2km_ground` / `summit_view` / `glide_400m`, and 0/0/0 from `coast_from_sea_30m` on. The counts and the stale example coordinates are identical in all 3 v4 runs (B2 run, `Logs/overnight/21_arm1_v4.out`, `21_arm3_v4.out`), so this is deterministic, not timing. Map v3 shows 0 on every pose (`21_arm2_v3.out`, `21_arm4_v3.out`). The pattern is the 4-per-frame save cap: resident count is 3096 / 3092 / 3088 / 3087 = the 21x21x7 box + 9 / 5 / 1 / 0. Each teleport evicts 4 more. Cause (read from the code, not instrumented):
  - `StreamManager.EvictOutOfRange` runs only on camera-chunk change. It `continue`s past out-of-range `deltaDirty` chunks once `MAX_CHUNK_SAVES_PER_FRAME` (4) saves are done, and nothing retries them while the camera holds still.
  - Any `SetVoxel` sets `deltaDirty`, so fluid moving near the start pose is the likely source. On v4 that leaves more than 4 such chunks.
  - `TerrainClipmap.UploadDirty` writes a resident chunk into its toroidal slot without checking that the chunk is inside the mirror box. A stray chunk therefore overwrites an in-box chunk ("lost") or fills a non-resident box position ("stale").
  - Golden screenshots of the two poses show no visible hole.
  - **FIX (task 26, commit d4165c9):** `EvictOutOfRange` sets `_evictDeferred` when the save cap skips a chunk, and `Update` re-runs it against `_lastCameraChunk` every frame while that is set (the cap stays 4/frame; that frame skips the drained-queue re-sweep, which runs on the next one). `DeferredEvictionTests` (flat world, 10 dirty chunks, teleport + hold: 4 + 4 + 2 saves). v4 poses after the fix: `MIRROR 0/0/0` on all 18 poses, resident <= 3087 (`Logs/overnight/26/poses1.out`, `poses2.out`; an earlier second run had the dev map open from pose 2 on (someone at the Mac) and was discarded, `Logs/overnight/26/invalid_devmap_open/`). Shots pixel-identical to task 24's run on 59/61 (the 2 minimap shots are known noise). The defensive in-box check followed in task 32 (next sub-bullet).
  - **DEFENSIVE CHECK (task 32, commit 3cb76d1):** `TerrainClipmap.UploadDirty` now tests a RESIDENT dirty chunk against the current mirror box (`InMirrorBox`: `(coord - origin) & ~mask == 0` per axis, integer only) before staging it. Outside: not uploaded, removed from the dirty set, counted (`UploadStats.skippedOutOfBox`, cumulative `SkippedOutOfBoxTotal`; printed on the poses `MIRROR` line as `outOfBox`, the flysweep MIRROR CHECK, the stream-probe TSV's last column and the acceptance report), and PARKED. Re-entry: the admission path re-dirties a chunk only after evict + reload (`DrainCompletions` -> `MarkDirty`), and a stray is always outside the load range (box contains the load square and the band), so it is awaiting eviction; if the box comes back to it BEFORE that eviction, the parked set re-dirties it at the start of the next `UploadDirty` (evicted parked chunks are forgotten -- the eviction marks them dirty itself). Evicted chunks keep the existing clear path and its owner test. `UploadDirtyBoxTests` (3 cases). Remaining gap, NOT changed: a CLEAN resident chunk that leaves the box and comes back before eviction is never re-uploaded (its slot holds whatever the in-box chunk wrote); only deltaDirty chunks can be strays (clean ones evict at once), so this needs a teleport-and-back inside the save-cap window. Also: `ClipmapValidator.ValidateRegion` walks every resident chunk, so a stray would show as `lost` -- read it beside `outOfBox`.
- **BLACK BAR OVER THE SEA AT `coast_from_sea_30m` = `FarStartT`'s CHUNK DDA STALLS ON A -x CROSSING (task 18 located it, task 19 PINNED it 2026-10-04; FIXED by task 22, 2026-10-04 -- see the last sub-bullet).**
  - Seen in every `-world tg2` poses run since 2026-09-26 (v3 and v4). The dark arcs below the bar are a SEPARATE thing: voxel LOD tier seams (view 6).
  - **Mechanism (measured, task 19 pixel probe, `-coastprobe`, `Logs/tg2world_20261004_001514.txt`):**
    - `FarStartT` (`Raymarch.compute`) re-derives the chunk from a float point after a fixed `t += 1e-3` nudge: `cc = floor((O.xz + D.xz*t)/128)`.
    - At x = 40000 voxels a float32 step is 0.0039 voxels, but the nudge moves x by only |D.x|*1e-3 = 0.00043. So after a -x face the point rounds back onto the face (39936.0) and floor() returns the same chunk. The loop repeats to its 96 cap and returns tLimit.
    - Reproduced step for step in a float32 model (t sticks at 147.40, p.x = 39936.0).
    - Rays with D.x > 0 land on the next chunk's minimum and work.
  - **Numbers (bar pixel (500,720) vs control (1400,720)):**
    - Both pixel mappings were checked against the GPU's own rayDir (dot 0.999999; Y-flipped; dispatch 960x540).
    - Bar pixel: `FarStartT` = 230.9 m, which equals the voxel march's end (currentDist). With no limit it returns 1e8 m, i.e. "none found". The far march starts at ray Y 5057 vox, under the sea top (texel 5121), and hits immediately: normal (0,0,-1), a water SIDE face.
    - Control pixel: 154.0 m (the strip entry), ray Y 5176. It hits the top face (0,1,0) at 189.0 m.
    - Residency is CORRECT: the CPU words 27..31 and the shader's `FarResident` words are all 0. The column the ray crosses at z chunk 44 reads `FarChunkResident` 0. The CPU origin/dims passed to `UpdateResidency` = (296,38,15)/(32,8,32) = the shader's `_WindowOriginBricksPacked` (4736,608,240) >> 4.
  - **Extent follows the camera's chunk and WORLD -x:**
    - Rays exit the camera's chunk through its -x face before the strip when |D.x/D.z| > 64/1376. Predicted bar edge at x 916; measured 915-916.
    - Same pose +12.8 m in x (camera again mid-chunk): the same edge, 915.
    - Yawed 180 deg: the bar moves to screen RIGHT (world -x), starting at x 1006-1007 (predicted 1006). Shots: `FarBand/2026-10-04_002102_world/`; composite `Logs/overnight/19_coast/coast_three_poses_noon.png`.
  - **FIXED (task 22):** `FarStartT` now steps the INTEGER chunk cell (Amanatides-Woo), clamped into the window; leaving the window returns tLimit. Probe `Logs/tg2world_20261004_063855.txt`: bar pixel (500,720) `FarStartT` 230.9 -> 155.1 m, far hit normal (0,1,0) at 190.4 m. Dark run (R<12,G<20,B<35) in rows 700-740: 916 px before, 0-2 px after, in all three coast poses.
    - Also fixed by the same change: a black slab over the lake in `eye_level_2` and `minimap_check_noon` (now blue water). Full poses run `Logs/tg2world_20261004_064339.txt`: 52 of 61 shots are pixel-identical to the pre-fix v4 run `2026-10-04_021148_world`; no new seam or hole.
    - `FarMarch`'s `tn = tExit + 1e-3*cs` CANNOT hard-stall: it sets `t = tn` and `tExit = max(..., t)`, so t grows >= 0.008 voxels per step. A crossing that rounds back costs extra steps instead, about 0.24/|D.axis| of them at cs = 8, x ~ 40000. That only matters for near-grazing rays. Not changed. The probe pixels took 13-17 far steps.
  - **Images** (all in `~/Library/Application Support/DefaultCompany/Voxel Terraria 1 Byte BrickMap/FarBand/2026-10-03_181049_world/`):
    - `coast_from_sea_30m_noon.png`: the black bar is left of centre, about 2/3 down, over the sea. The two thin dark arcs below it are the tier seams.
    - `coast_from_sea_30m_noon_farshadowoff.png`: the same frame with far shadows off. The bar is unchanged.
    - `coast_from_sea_30m_golden_band.png` (view 9): the bar's rows are green (F0). Blue (voxel) starts at row 754 across the whole width.
    - `coast_from_sea_30m_golden_view10.png` (far step heat): the blue rectangle at the bar's position = an immediate far hit. The rest of the sea is yellow.
    - `coast_from_sea_30m_golden_view11.png` (voxel stop): all green or blue, with no magenta or red. The voxel march was not capped over resident terrain.
    - `coast_from_sea_30m_golden_view6.png` (voxel tier): the red/green and green/blue boundaries lie exactly on the two dark arcs of the noon shot.
- **STREAMING REQUIREMENT (worst case, derived 2026-10-03, task 16b). It REPLACES
  B1's "no more than 5% worse than v3" pass line (owner removed it 2026-10-03).**
  Code: `StreamingRequirement.cs` (pure, live constants), pinned by
  `StreamingRequirementTests`. `MODE=stream ./run-tg2world.sh` prints it as
  report section 7: `REQUIRED x/s, CAPACITY y/s -> MET / NOT MET (short by fx)`,
  plus latency and main-thread lines. `tools/streamprobe-table.py` tabulates them.
  **Today: NOT MET on every line, and the latency line CANNOT be met at any
  throughput. The latency line is a design choice for the owner, not engine speed.**
  - **Constants.**
    - Chunk edge E = 12.8 m: `CHUNK_EDGE_VOXELS` = 128 (`EngineConfig.cs:465`), x 0.1 m (`CoordMath.cs:12`).
    - Load radius r = 10 (`EngineConfig.cs:268` `TG2_LOAD_RADIUS_CHUNKS`). Side 21. Chebyshev square round the camera's chunk (`StreamManager.cs:696-740`).
    - Band L = 7 layers = 2 x `V_LOAD_LAYERS` 3 + 1 (`StreamManager.cs:235`). Y recentre moves `V_STREAM_LAG` + 1 = 2 layers at once (`StreamManager.cs:236`, `CentredBand` :275; a fast fall uses it, `FALL_SPEED_CENTRED` 4 m/s, :306).
    - Window 32 x 16 x 32 (`EngineConfig.cs:70-71`); evict radius 12 = r + `HYSTERESIS_RING_CHUNKS` 2 (`EngineConfig.cs:82`); max evict radius 15 (`StreamManager.cs:432`). GPU mirror 32 x 8 x 32 (`EngineConfig.cs:261`).
    - **R_d (where voxels hand over to the far band) = the residency edge**: `FarStartT` hands a ray to the far band at the first NON-resident chunk column (`Raymarch.compute:1977-2003`). So R_d = r x E = 128 m (to 140.8 m, by where the camera is in its chunk).
    - **Recentre rule: no request-side hysteresis in X/Z.** A chunk is requested in the Update of the frame the camera crosses a chunk plane (`StreamManager.cs:596-604`), so up to one frame late. Its near face is then exactly r x E = 128 m away, i.e. already ON R_d.
    - Prefetch margin M = (request radius - R_d) x E = **0**.
    - Hysteresis exists only for EVICTION. The window's 3 spare chunks (15 - 12) are unused by requests.
  - **The worst case, factor by factor.**
    - v = 60 m/s: the brief's Decided "late-game flight". Nothing in the game is faster: terminal fall 55 m/s (`PlayerConfig.cs:86`) + 5.2 m/s run (:53). The dev fly camera (up to 120 x4, `PlaygroundFlyCamera.cs:22-25`) is a tool.
    - Heading: an X or Z plane crossing adds side x L = 147 chunks; a Y layer adds side^2 = 441. Rate = ((|vx|+|vz|) x 147 + |vy| x 441) / E. By Cauchy-Schwarz the max is v/E x sqrt(2 x 147^2 + 441^2): a diagonal DIVE about 65 deg down a mountainside (tg2 has 70 deg slopes; a fast fall takes the centred band).
    - Terrain: skimming the ground, so every chunk is full cost (no uniform/air fast path).
    - Latency-worst heading: along an axis (closing speed v on the face).
  - **Requirement table** (r 10, L 7, E 12.8, v 60, 60 Hz):
    | line | formula | number |
    |---|---|---|
    | A_max, worst heading | v/E x sqrt(2(side L)^2 + side^4) | **2,285 chunks/s** |
    | level diagonal only | sqrt2 v side L / E | 974 /s |
    | straight dive only | v side^2 / E | 2,067 /s |
    | brief's estimate (axis, level) | v side L / E | 689 /s (= its "~700") |
    | burst per crossing | side L; (2 side - 1) L; 2 side^2 | 147; 287 corner; 882 per Y recentre |
    | L_min, request -> on GPU p99 | M / v - 1 frame | **0 s: M = 0, unmeetable** |
    | per-chunk gen time at W workers | <= W / A_max | 3.1 ms (7 workers), 1.75 ms (4 P-cores) |
    | main thread | A_max / 60 x admit ms <= 16.7 ms | 38.1 admits/frame |
    | unload | = A_max | 38.1 evictions/frame |
    | cold start / teleport | band / A_max | 3,087 chunks -> 1.35 s. **PROPOSED** target 2 s (behind a fade); met by construction if A_max is |
  - **The gap** (existing data: task 10 + B1, 21 arms; non-uniform chunks; 7 workers;
    capacity = 7 x 1000 / (gen + downsample ms)):
    | mode | gen+down p50 / p99 ms | capacity p50 / p99 /s | short of 2,285 by | worst-case speed sustained |
    |---|---|---|---|---|
    | fly 56 m/s (worst observed) | 984 / 3,230 | 7.1 / 2.2 | 322x / 1,053x | 0.19 m/s |
    | walk, slow mode, v3 | 437 / 1,154 | 16.0 / 6.1 | 143x / 377x | 0.42 m/s |
    | walk, slow mode, v4 (4 of 4 runs) | 462 / 1,010 | 15.2 / 6.9 | 150x / 330x | 0.40 m/s |
    | walk, fast mode, v3 (3 of 7 v3 runs) | 241 / 754 | 29.0 / 9.3 | 79x / 246x | 0.76 m/s |
    | isolated (main thread, workers idle) x 7, ideal | 49-65 p50 | ~121 | 19x | 3.2 m/s (7.4 m/s level) |
    - Measured admitted rate (incl. 37-86% uniform chunks): 20-53 chunks/s.
    - Latency: request -> on GPU p99 8.8 s (fly 56) to 33.6 s (walk) vs a 0 s budget.
    - Main thread: 38.1 x admit p50 0.86-1.97 ms = 33-75 ms per frame (2-4.5x over 16.7 ms). Admission cap `MAX_CHUNK_LOADS_PER_FRAME` = 16 (`EngineConfig.cs:177`), 2.4x under.
    - Upload: `MAX_CLIPMAP_CHUNKS_PER_FRAME` = 16 (`EngineConfig.cs:161`), 2.4x under. Mean ~260 KB per uploaded chunk -> ~9.9 MB/frame vs the 3 MB cap (`:150`), 3.3x (estimate: bytes/frame are not linear in chunks).
    - Unload: ~0.12 ms p50 / 0.52 ms p99 per evicted chunk (estimate: frames with >= 20 evictions and no admission; includes slide + pending rebuild). x 38.1 = 4.5 / 20 ms: fits at p50, not at p99.
    - **Stage that limits: generation**, by 19x even with perfect 7-thread scaling of the isolated cost. Admission and upload are 2-4x short behind it.
    - **Why a worker chunk costs 3x the isolated one (task 20, 2026-10-04): shared-resource CONTENTION, not oversubscription.** `-genworkers N` (diagnostic, default unchanged), walk, v3, 2 launches per N in ABBA order, AC, no owner pause. Same-chunk paired gen p50 (1,245 chunks common to all 8 launches): N=1 70/82 ms (= the isolated 56-70 ms), N=2 122/148, N=4 167/185, N=7 164/187. Capacity (section 7) 12.0/9.9, 13.2/10.5, 19.0/16.9, 33.2/29.2 /s -- still rising at 7, so no oversubscription up to 7. The cost rise is all between 1 and 4 workers; 4 -> 7 adds threads at flat cost. Mechanism (GC stop-the-world, memory bandwidth, P-cores shared with main+render, descheduling) NOT separated: follow-up 25 (thread CPU time vs wall). Slow mode (gen p50 416-503 ms at 7) did not occur in these 8 launches; in history it was 3 consecutive launches (2026-10-03 20:15-21:57), not alternating, unrelated to charging, with the isolated cost normal -- an external/system condition is the likeliest, unproven. Logs `Logs/tg2world_20261004_0033..0120*.txt`, `Logs/overnight/20_pair.out` (script `tools/streamprobe-pair.py`).
    - **Attribution (task 25, 2026-10-04): mostly SLOWER WHILE RUNNING, then descheduling at 7; NOT GC.** The streamprobe now records each worker's thread CPU time (`clock_gettime_nsec_np(CLOCK_THREAD_CPUTIME_ID)`) and GC counts. 6 launches N=1,4,7,7,4,1, v3 walk, AC, no pause; 971 chunks paired. Thread CPU p50: N=1 70/61 ms, N=4 131/139, N=7 136/135 -> CPU itself x2.1 from 1 to 4, flat to 7. Wall/CPU p50: N=1 1.01/1.00, N=4 1.06/1.25, N=7 1.39/1.33 (wall-CPU p50 43-54 ms at 7). GC: 13-16 collections per 180 s at every N (Boehm, incremental), forced full pause 3-10 ms, 1-2.6% of chunks span one -> negligible. The slow state is a ~2.2x per-thread speed step that also appears at N=1 halfway through the walk (CPU deciles 55 -> 160-195 ms in both N=1 launches; chunks slow at N=1 do NOT slow further at N=4). So it is not cache/bandwidth sharing between workers. The two candidates left are efficiency-core placement and thermal frequency (M1 MacBook Air, fanless); they are not separated yet (follow-up 27). Capacity flat 4 -> 7 (35.5/37.8/36.2 /s; N=4 B 20.0) = ~4.3 cores' worth. Logs `Logs/overnight/25_{driver,pair,modes}.out`.
    - **The N=1 slow state is triggered by HEAT (task 27, 2026-10-04).** 4 launches at N=1, v3 walk, AC, no owner pause, order W C C W (W = right after a `-genworkers 7` launch, C = after 600 s with no heavy process). Cold: no slow episode in 180 s in either launch (content-normalised speed factor p50 1.04 / 1.00, CPU p50 54.5 / 52.9 ms, 2,240 / 2,382 chunks). Warm: slow from walk +45 s (W1, factor 1.66, CPU 85.3 ms, 1,331 chunks) and episodes from +60 s, sustained from +135 s (W2, factor 1.21, 62.7 ms, 1,778 chunks). Episodes come and go (W1 slow +60-90 s, fast +105-120 s, slow +135 s). Both warm launches were slow at +60 s and +135 s, so extra load at those walk positions may tip a warm chip over. A cold chip never slows there. `pmset -g therm` recorded no warning level at any point. NOT separated: whether the slow state is a P-core frequency cap or the scheduler moving the thread to an efficiency core. ~2.2x fits E-core speed better, but this is inference. The task 25/20 capacity figures were measured warm (back-to-back launches). Logs `Logs/overnight/27_{driver,onset,pair}.out`, `tools/streamprobe-onset.py`.
    - **At N=4 the slow state comes even when cold (task 28, 2026-10-04).** Same W C C W design as task 27 with the measured arms at `-genworkers 4`, v3 walk, AC, no owner pause, no `pmset` thermal warning. Paired over the 1,852 chunks common to these 4 and task 27's two cold N=1 launches (CPU p50 55.4 / 53.8 ms, factor 1.04 / 1.00). Cold N=4 (C1 / C2): CPU p50 126.5 / 105.2 ms, factor 2.17 / 1.82; fast-ish for the first ~45 s of the walk (bin CPU p50 65-92 ms, ~1.3x the N=1 figure), then slow from ~100 s after launch (walk +45 s) to the end (bin CPU p50 104-157 ms); capacity 39.4 / 50.2 chunks/s (50-70/s in the first 30 s, 23-34/s in the slow middle). Warm N=4 (W1 / W2): slow from walk +0 s, factor 2.89 / 2.55, CPU p50 152.6 / 135.8 ms, capacity 18.0 / 36.9 /s. W1 (straight after the build) was also descheduled (wall/CPU 1.51, CPU share of wall 54%; the other N=4 arms 1.03-1.09), cause not found -- probably post-build background load; W1 is the least trustworthy arm. So four workers heat the chip themselves within ~100 s: quote a multi-worker capacity at thermal steady state (~23-37 /s at N=4 on this Mac), not the cold first minute. NOT separated: in both cold arms ~100 s since launch and walk +45 s coincide (task 27's warm N=1 W1 also tipped at walk +45 s). Peak memory 3,135-3,234 MB, over the 3 GB cap. Logs `Logs/overnight/28_{driver,onset,pair}.out`.
    - **Where a chunk's cost goes (task 23, 2026-10-04, from task 20's TSVs, no new runs).** The column pass (`ColumnJob`: S + MaxStep + `PrepareColumn` over 128^2 columns) is ~0.60 of `Generate` (air-fast-path chunks paired with the same column's non-uniform chunks: p50 0.60-0.63 at 1 and 7 workers); voxel pass + copy ~0.40; worker downsample ~0.21 of `Generate` on top. The column pass depends only on (x, z) but runs once PER LAYER: ~5 times per chunk column at 7 workers (6,388 runs / 1,275 columns). Also: the 64-128 m ring is drawn at tier 1 (0.2 m), not tier 2 (`LODConfig.cs:64`). Coarse-first estimate and the column-sharing alternative: `PLAN_COARSE_FIRST_GEN.md` (owner-gated).
    - Section 7 confirmed on 2 walk launches, AC, no owner pause (one build, 2026-10-03 20:16). v3 (`Logs/tg2world_20261003_201553.txt`): capacity 16.2 / 7.5 /s, short 141x / 303x; latency p99 34.1 s; main thread 41.0 ms. v4 (`Logs/tg2world_20261003_202723.txt`): 13.9 / 6.8 /s, short 164x / 334x; 35.4 s; 37.8 ms.
  - **The latency line needs a design change.**
    - Because R_d IS the load radius, every newly requested chunk is already inside R_d. Even walking fails it.
    - Any budget needs request radius > detail radius. Examples: at 60 m/s, request 10 / detail 7, or request 13 / detail 10 (the most today's window allows: `MaxLoadRadiusChunks(32)` = 13). Either gives M = 38.4 m -> L_min = 0.62 s.
    - Request 13 also raises A_max to 3,640/s (side 27). Detail 7 at speed keeps 2,285/s.
    - Both need the far hand-over decoupled from residency, or a speed-dependent detail radius.
  - **Speed-dependent detail radius EXISTS, OFF by default (task 24, 2026-10-04; owner Q13 (a)).** `-detailspeed 1` / Playground F5.
    - R_d(v) = 128 m - v (0.62 s + 1 frame), clamped to [64 m, 128 m] (`StreamingRequirement.DetailRadiusM`): walk 5 -> 124.8 m, fly 14 -> 119.1, fly 56 -> 92.4, 60 -> 89.8 m (7.0 chunks). The budget is then 0.62 s at any v up to the floor (100.5 m/s). v = XZ path speed over a 0.5 s window (`DetailSpeedFilter`); a still camera reads exactly 0 -> no clamp.
    - Shader: camera-centred XZ square; the voxel march stops at it, `FarStartT` gets min(currentDist, tDetail), `FarMarch` skips a resident column only for t < tDetail. All under `#ifdef VE_DETAIL_SPEED` in its own kernel `CSMainDetail`, dispatched only while the radius is active. Residency/requests/eviction unchanged. Not combined with `-checker`.
    - **Codegen trap:** with the same branches compiled into CSMain (uniform = 0), flag-OFF poses still differed (rivers_oblique 2,132 px on a far-ring boundary). Hence the separate kernel. Second trap: the dispatch treated ANY kernel != 0 as the half-width checkerboard (fixed: `primaryChecker`).
    - Evidence: flag OFF and flag ON at still poses: 59/61 v4 pose shots pixel-identical to the 06:45 task-22 run (the 2 minimap_check shots vary between runs of identical code). Warm steady state, 12 stream arms ABBA, v4, AC, no owner pause (`Logs/overnight/24/table.md`): latency NOT MET everywhere against the new 0.62 s budget (p99 3.3-3.8 s fly 56 = 5.3-6.1x; 10.4-12.2 s fly 14; 35-37 s walk); the deficit inside the R_d square is ~the whole square (fly 56: 1,537-1,563). Frame p50 ON vs OFF: walk 12.6/11.9 vs 12.6/12.6 ms, fly 14 8.5/8.5 vs 13.6/12.7, fly 56 9.2/9.6 vs 11.2/10.8. Fly-14 capacity ON 17.8/18.1 vs OFF 31.4/27.7 /s -- NOT explained (fly 56 and walk show no such drop).
- **STREAMING BASELINE v3 (2026-10-02, task 10; measured 2026-10-03).** The
  numbers every surface-rebuild step (B1 on) is compared against. (Since task 16b
  the PASS LINE is the STREAMING REQUIREMENT entry above, not a % vs this table.)
  `MODE=stream ./run-tg2world.sh` (`MOTION=walk|fly`, `EXTRA="-movespeed 14"`):
  `-streamprobe` (`PlaygroundCapture.StreamProbe.cs`) with `StreamTrace` (opt-in,
  observe-only, per-chunk timeline). Side-by-side table:
  `python3 tools/streamprobe-table.py <StreamProbe run dirs>`. Release standalone,
  Performance preset (480), AC power, 7 workers, load radius 10 chunks (+-128 m),
  7-layer band = 3,087 chunks. Cells are p50 / p95 / max. A range means the spread
  across launches: walk 2, fly14 2, fly56 3.

  | stage | walk 5 m/s | fly 14 m/s | fly 56 m/s |
  |---|---|---|---|
  | frame ms | 9.9-10.1 / 20.6-20.7 / 91-235 | 6.9 / 14.6-15.2 / 68-269 | 6.4-6.6 / 12.1-12.2 / 172-262 |
  | 1 gen 1 solid chunk, worker ms | 349-354 / 644-708 / 1.3-2.0 s | 481-486 / 1120-1140 / 4.2-8.8 s | 895-1118 / 2429-2650 / 3.6-3.9 s |
  | 1 same, isolated (main thread, workers idle) ms | 62-65 p50 | 58-67 p50 | 59-73 p50 |
  | 1 chunks admitted / s | 24-25 | 20 | 7-11 |
  | 1 request -> dispatch (pending queue) s | 11.0-12.6 / 27 / 51 | 7.4-9.3 / 17-18 / 36 | 1.7-2.5 / 3.4-4.4 / 6-9 |
  | 2 admit 1 chunk, main ms | 1.07-1.11 / 4.4-4.5 / 10-16 | 1.00-1.07 / 4.1-4.3 / 9-13 | 0.90-0.98 / 3.6-4.4 / 9-12 |
  | 3 admitted -> in mirror ms | 2.9 / 9.2-9.8 / 155-195 | 2.9-3.0 / 10-12 / 316-329 | 3.5-3.8 / 10-11.5 / 24-715 |
  | 3 upload pass ms / frame | 0.32-0.34 / 1.32-1.37 / 10.7 | 0.27-0.28 / 1.25-1.39 / 10.5 | 0.37-0.38 / 1.34-1.87 / 10.3 |
  | 3 bytes / frame (cap 3.0 MB) | 0 / 1.48 MB / 3.41 MB | 0 / 0.84 MB / 2.2 MB | 0 / 0-0.62 MB / 2.4 MB |
  | 4 request -> in mirror s | 11.7-13.2 / 27.6-27.8 / 51 | 8.2-9.6 / 17.5-18.6 / 38 | 2.8-3.0 / 5.8-6.1 / 10-13 |
  | 4 LATE: inside 64 m before arriving, for s | 3.8-4.1 / 10.4-10.7 / 18-22 | 3.4-3.6 / 16.5-17.8 / 29-30 | 1.3-1.5 / 4.8-5.1 / 8-11 |
  | 5 deficit (of 3,087) | 2650-2690 / 2933-2952 | 2912-2915 / 3013-3028 | 3075-3081 / 3087 |
  | fill of a fresh band at a still pose, s | 35-40 | 25-35 | 24-49 |

  **The bottleneck is stage 1, generation throughput. The upload is not it.**
  - Even WALKING outruns generation. Walk A's deficit climbs 136 -> ~2,900 within 60 s.
  - The workers are saturated (busy >= 102%, a lower bound).
  - A solid chunk costs 58-73 ms alone, but 350 ms (walk) to ~1 s (fly) on a
    worker under load, i.e. 5-17x contention. The cause is NOT isolated: 7 workers
    on 4P+4E cores plus the main and render threads, the E-core/QoS class, or memory
    bandwidth.
  - Stages 2-3 are cheap. Admission is ~1 ms per chunk, of which the cascade
    repack + write is 0.95 ms and the scratch->pool copy 0.01 ms. A chunk reaches the
    mirror in the same frame (0 frames p95). The upload pass is 0.3 / 1.3 ms.
  - 1-2 frames per walk exceed the 3 MB cap (3.41 MB). These are exempt-radius
    chunks, by §3.7's 8.4 invariant.
  - fly56's short request->mirror time is survivor bias: 269k requests were dropped
    because the camera moved on.
  - "Deficit" and "missing" count air and deep chunks too. The probe cannot say which
    of them would be visible. At the moving shot: walk A 19 and walk B 198 missing
    inside 64 m.

  **LOD hand-offs.** From the code (`LODConfig`, `FarField`): tier 0 (0.1 m) <= 64 m,
  tier 1 <= 128 m, tier 2 <= 290 m. Voxel DATA exists only inside the +-128 m XZ load
  square and the 89.6 m band. Beyond that the far band draws, F0..F4 at 0.8-12.8 m
  texels, rings ~352 m x 2^L.
  - Walk still vs moving (`StreamProbe/2026-10-03_071515_streamwalk_*`, `crops_horizon.png`):
    - The tier 0->1 boundary sits at the visible horizon in both: a BOUNDARY BY DESIGN.
    - Mid-walk, the left half of the near horizon becomes far F1, with a straight
      vertical edge where the still frame had voxels: SLOW LOADING.
  - So the owner sees both, and the moving pop is the deficit.
  - **The fly pose draws NO voxels even fully loaded: a DESIGNED BOUNDARY, not a bug
    (task 13, 2026-10-03).** The eye sits on a cliff lip (ground 805.8 m right below).
    The view NE looks down onto a plain at ~752 m, 53 m lower, which is BELOW THE
    BAND: band 62..68 = 793.6 m floor at the 63 m pose. `MODE=flysweep ./run-tg2world.sh`
    (`-flysweep`, `PlaygroundCapture.FlySweep.cs`, `FlySweep/2026-10-03_105638_*`)
    swept eye height 2/8/16/32/48/63 m x pitch 8/30. Voxel % of the frame:
    0 everywhere except 16 m/30 deg 1.5, 8 m/30 deg 6.7, 2 m/30 deg 20.4 and
    2 m/8 deg 1.5; that is only the near lip and the higher sides.
    - Evidence for the boundary, per probe ray (shader debug pixel vs CPU oracles):
      - Shader steps <= 44 of 1024; no iteration cap.
      - The march leaves through the band floor and finds no hit. The CPU store
        (`ChunkStore.GetVoxel`) holds no solid voxel on the same ray.
      - The world map's surface on every probe ray is at 750-754 m: "in band False".
      - Mirror check: lost 0, lag 0, stale 0.
    - Why the band misses the plain:
      - Vertically, `BandHolds` (`StreamManager.cs:348`) must keep the eye's layer and
        the one below, so the 752 m plain (layer 58) can enter the band only with the
        eye below ~832 m.
      - Below that height, `BandScore` (`:354`, distance-weighted, ignores view
        direction) chose 60..66 (768 m floor) over a band reaching layer 58.
    - Horizontally, the 8 deg centre ray meets the ground 397-1504 m out, beyond
      the +-128 m load square. That boundary is designed too.
    - Owner's call: a view-aware band score or a taller band (memory) would change
      it. Task 10's fly numbers stay valid as a streaming baseline; its fly still
      just shows far band only.
    - Capture-mode trap hit again: a new `-flag` missing from `Playground.cs`'s
      three capture lists leaves the walk player driving the camera (it was at
      796.2 m inside rock: black beauty, 100% "voxel" debug views).

  Unified-memory "upload" (walk, frames that uploaded, sums of phase p50 / p95):
  - Format conversion 0.12 / 1.03 ms: the staging table, `AirMip.RebuildRegion`, `PackRegion`.
  - SetData copies 0.11 / 0.59 ms.
  - So ~55-65% is conversion, ~35-45% copy. Metal's work after SetData is unmeasured.

- **NEAR-TERRAIN SHIMMER BASELINE, BEFORE TAA (measured 2026-10-02, task 05).**
  `MODE=shimmer ./run-tg2world.sh` (`-nearshimmer -renderpreset quality`: 960x540
  gate, noon, temporal shadows ON, shadow level 0) -> `Logs/nearshimmer_<run>.txt`.
  Per pose: |luma change| between the base frame and four QUARTER-GATE-PIXEL
  nudges (an offset in the camera's projection matrix -- the jitter TAA itself
  applies; a 0.03 deg camera rotation never reached the frame, the first try's
  nudged frames were byte-identical), split by CPU-DDA depth through the
  ChunkStore: near < 50 m, mid 50-200 m, far = no voxel hit in 200 m, sky masked
  out via the band view. Threshold 24/255 as `tools/farshimmer-report.py`.
  BASELINE (`Logs/nearshimmer_20261002_113842.txt`, mean |dL| / % > 24):

  | pose | near | mid | far | all non-sky |
  |---|---|---|---|---|
  | eye_level_1 | 1.98 / 1.46 | 1.18 / 0.08 | 1.37 / 0.62 | 1.73 / 1.05 |
  | eye_level_2 | 8.09 / 12.92 | 7.54 / 9.06 | 11.06 / 16.21 | 9.26 / 13.25 |
  | eye_level_3 | 2.63 / 3.91 | (0% of frame) | 10.71 / 14.60 | 8.98 / 12.30 |
  | slope_walk | 3.87 / 5.07 | 3.18 / 1.62 | 2.38 / 2.01 | 3.58 / 3.74 |
  | MEAN of poses | 4.14 / 5.84 | 3.96 / 3.59 | 6.38 / 8.36 | 5.89 / 7.59 |

  REPEATABILITY: three runs (two on the same build) agree to +-0.01 on every
  value; the noise floor (base vs the unmoved repeat) is 0.00 everywhere --
  without TAA a still frame is reproduced exactly. With TAA ON the floor will
  not be 0 (jitter phase); read the nudge numbers against it. slope_walk is
  confirmed on the voxels (centre ray 68.7 m, cliff 30-80 m away); eye_level_1
  is 47% near terrain but dim (low |dL|); eye_level_3 is 86% beyond 200 m (a
  far-band frame). Shots: `FarBand/2026-10-02_114151_nearshimmer/`.
  UNEXPLAINED, NOT FOLLOWED UP: in the FIRST run (rotation nudges, no slope
  search, so eye_level_1 -> eye_level_2 was a direct jump) eye_level_2 looked
  into a wall 0.5-1.4 m away, in the frame AND in the CPU store's depth
  (`FarBand/2026-10-02_111820_nearshimmer/eye_level_2_base.png`); every later
  run at the same eye sees an open valley (median hit 51 m). If it recurs it is
  stale CPU-store content after a jump. Re-run with `EXTRA=-noslope`.
  NOT REPRODUCED (task 05c, 2026-10-02): two `-noslope` runs (direct
  eye_level_1 -> eye_level_2 jump), one freshly built
  (`Logs/nearshimmer_20261002_132001.txt`, shots `FarBand/2026-10-02_132546_nearshimmer/`)
  and one on the same build (`Logs/nearshimmer_20261002_133003.txt`, shots
  `FarBand/2026-10-02_133144_nearshimmer/`): eye_level_2 is an open valley in
  both, median hit 51.4 m, depth bands identical to the baseline; the
  screenshots match each other and show a cliff on the left and the valley
  and river beyond. The first run also differed at eye_level_1 (<50 m 56.1% /
  50-200 m 1.7%, against 46.6 / 15.7 in every later run), and it ran
  uncommitted pre-`4d0d03c` code, so a difference in the code is a likelier
  cause than the order of the jumps. Closed unless the wall shows up again.

- **TAA EXISTS, OFF BY DEFAULT on the preset path (task 06, 2026-10-02). Risk checks done in
  task 07 (results below). Task 52 (2026-10-10, owner Q38 (a), after comparing tasks 48/50/51):
  interactive play now starts with FSR 3 dyn (`UpscalerSelect`), whose resolve replaces this one;
  `-taa 1`, `-checker 1` or `-renderpreset` keep the old preset path, `-upscaler taa` is TAA at
  540/720 rows. Rigs and capture modes are unchanged.** `-taa 1` or Playground F4
  (`RaymarchFeature.Taa`); `-taasharpen <percent>` (default 25). Raymarch.compute's
  TAA block: Halton(2,3) 8-frame jitter of the primary ray, reprojection of the
  exact hit point (far band and sky too) through the previous UNJITTERED
  view-projection, a 4-tap history fetch that keeps only taps with the same
  surface (distance within 2% + 2 voxels, widened by the local depth slope) and
  drops a tap whose voxel is the same but whose material changed, YCoCg 3x3
  variance clip, new-frame weight 0.1 still -> 0.4 at 8 px of motion,
  luma-weighted blend, then a 0.25 cross sharpen clamped to its neighbours. The
  history is reset by a resize, a non-Beauty view, a teleport (> 20 m), the sun
  moving > ~1 deg in a frame, or a look / shadow-rung / tonemap change. Chunks
  that `TerrainClipmap` re-uploaded this frame (nearest 16) take no history at
  all: that is CHUNK granularity (12.8 m), so a live-fluid chunk never
  accumulates. Buffers: W*H*56 B (29 MB at 960x540) plus one scratch target.
  OFF is untouched: `MODE=poses` 55/56 shots md5-identical to the previous
  commit (`FarBand/2026-10-02_150159_world` vs `_143337_world`); the 56th is the
  minimap's underground slice, which is still streaming at capture. ON, same
  build (`Logs/nearshimmer_20261002_154753.txt` vs `_155606.txt`, mean |dL| / % > 24):
  near 4.14 / 5.84 -> 2.67 / 1.57, far 6.38 / 8.36 -> 3.55 / 2.50, all
  5.89 / 7.59 -> 3.04 / 1.76. BUT the still-camera FLOOR is no longer 0: 0.73-3.18
  mean |dL| per pose (the residual of the 8-frame jitter cycle at weight 0.1), so
  a still TAA frame is not exactly reproducible and part of every ON nudge
  number is that floor. Stills (`FarBand/2026-10-02_152951_world/eye_level_*`):
  sub-pixel speckle on distant slopes and snow becomes smooth texture, near
  blocks keep their edges but are visibly softer; no ghosting or holes.
  **TASK 07 RISK CHECKS (2026-10-02), ON vs OFF, same binary per pair.**
  `-taarisk` (`MODE=taarisk ./run-tg2world.sh`, `EXTRA="-taa 0|1"`,
  `TAAWORLD=` for the default world) captures consecutive frames;
  `tools/taarisk-report.py OFF ON OUT` writes numbers and OFF-over-ON sheets.
  (1) FLUID, PASS: arena chaos burst (water/sand/lava) falling and settling,
  three runs of 8 frames: no trails or doubled edges (`Screenshots/TaaRisk/arena/
  fluid_*`). Live-fluid chunks take no history, so TAA is effectively off there.
  In tg2, fluid at y ~695 m looked frozen; task 09 found it DOES move, just
  slowly (see "FLUID IN TG2 DOES SIMULATE" below).
  (2) EDIT, PASS: a 2 m dig is fully clean in the first frame that shows it;
  ghost index f0 0.07 ON vs 0.02 OFF, ON's floor 0.05 (`arena/edit_hole_crop.png`).
  (3) FAST TURNS / 60 m/s FLIGHT, PASS (soft, no smear trails): spin 1.5 and 6
  deg/frame, edges 0.58-0.61x OFF in motion vs 0.48-0.50x still. Flight ON-vs-OFF
  numbers are CONFOUNDED by streaming: same poses, but near chunks landed on
  different frames in the two runs (both show the same unloaded block).
  (4) LIGHT, FIXED + RESIDUAL: below the old ~1 deg/frame sun reset, the history
  lagged the light: at 0.5 and 0.9 deg/frame ON was +2.6..+4 luma brighter
  than OFF while the sun set, edges 0.32-0.38x. The held time scrubber (3 h/s)
  moves ~0.73 deg/frame at 60 fps, so it was in that band. The reset is now 0.25
  deg/frame (`TaaSunResetDot`); 0.5/0.9 now reset (bias -0.04, edges 1.04x). The
  RESIDUAL: 0.2 deg/frame still lags (+2.8..+3.1 luma, edges 0.40-0.44x).
  The shipped 120 s day is ~0.1 deg/frame at 30 fps. Fixing it needs a
  light-aware history rejection: a tuning/design call, not done.
  (5) FAR SEAMS, PASS: `-farseams` beauty shots at 150/300/1000 m, settled and
  in flight: no new seams or streaks; dL 1.3-3.0 (the jitter floor).
  (6) SHIMMER, same build: OFF 5.89 / 7.59 (= task 05) -> ON 3.01 / 1.66 all;
  near 4.14 / 5.84 -> 2.66 / 1.52 (`Logs/nearshimmer_20261002_172129.txt` /
  `_173032.txt`).
  (7) COST, NOT RESOLVED AGAINST THE ~1.5 ms BUDGET: `MODE=walk MINUTES=3` (the
  Performance preset, 480 px internal), 12 arms ABBAAB + BAABBA. OFF 13.43
  ms, ON 15.41 ms (means of arm means). Paired ON-OFF: +4.21 +7.00 -0.23 +2.94
  -2.14 +0.05 = +1.97 ms, SE 1.37. Medians: +1.2 ms of arm medians, +0.8 ms
  per window. So 0.8-2 ms, and the walk circle's own window spread (8-26 ms)
  hides the rest. At the 960 Quality gate the TAA passes cover 4x the pixels;
  not measured. Logs `Logs/overnight/07_cost_arm*_taa*.out`.
  **TASK 08 CHECKERBOARD (2026-10-03), `-checker 1` (implies TAA), OFF by
  default** (and `-checker 1` keeps play on the preset path, not task 52's FSR 3 default). Kernel `CSMainChecker` (CSMain's body with a compile-time
  `checker = true`) runs at half width, tracing pixels with ((x + y) & 1) ==
  parity, which flips every frame. TaaResolve: a traced pixel resolves as before
  but uses only traced neighbours (itself + diagonals; +-2 for the depth slope);
  a missing pixel borrows the reprojection of the cross neighbour whose history
  matches, takes that history clipped to the 4 neighbours' box, and otherwise
  (disocclusion, dirty chunk, reset) uses the edge-directed neighbour average,
  which never feeds the history. The jitter is held 2 frames (else each half
  sees only odd or only even Halton indices: a half-pixel bias); the
  temporal-shadow turn advances every 2nd frame and its history lookup tries the
  horizontal neighbour (each ping-pong buffer only ever holds one checker half).
  A RUNTIME uniform inside CSMain moved TAA-off images by a few silhouette
  pixels (Metal recompiled the float maths), hence the separate kernel.
  OFF: `MODE=poses` 55/56 md5-identical to `FarBand/2026-10-02_150159_world`
  (`_195352_world`; the 56th is the minimap underground slice, as in task 06).
  COST, `MODE=walk MINUTES=3 EXTRA="... -renderpreset quality"` (960x540, the
  owner's minimum), ABBAAB + ABBA: TAA-only 30.81 ms mean of 30 s windows (worst
  39.74, 419 frames > 33 ms per 1000), TAA+checker 19.61 ms (worst 25.09, best
  15.34, 13 per 1000). Paired: -11.19 -11.13 -11.55 -11.17 = **-11.26 ms**. 16.7 ms
  is NOT reached: mean 2.9 ms over, worst window 8.4 ms over. Arms 6-8 excluded:
  the laptop was on battery and hit 1% (Low Power Sleep at 21:44, then
  hibernate); arm 6 (checker, ~1% battery) ran at TAA-only speed with half
  the rays. Summary `Logs/overnight/08_cost_summary.txt`. ALL RIGS IN THIS
  SESSION AND TASK 07 RAN ON BATTERY -- check `pmset -g batt` before a cost arm.
  GUARD (2026-10-03, task 12): `run-tg2world.sh` and `run-acceptance-rig.sh` now
  log `power start:/end: ... source=... charge=...` (`tools/power-status.sh`)
  and run under `caffeinate -dimsu -w <script pid>`; `MODE=walk|orbit` prints
  `WARNING: ON BATTERY` (still runs). Read that line before quoting a cost arm.
  Caffeinate does NOT stop battery-critical hibernation -- keep the Mac on AC.
  QUALITY vs TAA-only, same binary: shimmer all 3.01/1.74 -> 3.31/2.34, near
  2.68/1.70 -> 2.80/1.89, far 3.30/2.14 -> 4.18/3.61 (OFF 5.89/7.59);
  `Logs/nearshimmer_20261002_202848.txt` / `_203508.txt`. No checker pattern
  in stills (gate-scale 2x2 checker energy / gradient 0.14-0.23 in both); 10-25%
  less edge energy (softer), still frames 0.74-0.82x TAA-only's edges. Edit:
  ghost f0 0.10 vs 0.11. Fluid: no trails; live-fluid chunks are visibly softer
  (half their pixels are filled every frame). Spin: no trails; at 6 deg/frame
  the sea/sky horizon shows small alternating-pixel teeth. Sun 0.2 deg/frame:
  bias +0.1 luma vs TAA-only (no extra lag). Sheets `Screenshots/Checker/`.

- **THE TG2 WORLD IS OVER THE 3 GB CAP BEFORE THE PLAYER BUILDS ANYTHING (found
  2026-09-26, NOT FIXED).** Peak phys_footprint 3,218-3,814 MB across four runs
  (`Logs/tg2world_*_mem.txt`). On mountain ground untouched terrain holds
  ~849k of the 1.0 M brick-pool slots and the LRU valve is already firing
  (deficit 322-870). Player building is NOT the risk -- §3.6's valve caps that
  by design; the risk is that generated terrain leaves no headroom and that the
  pools are sized past 3 GB in total. Measured lever not yet enabled:
  `TerrainSpec.brickGeologyDepth` at 3 m cuts mountain dense bricks ~45%
  (`Logs/TerrainGen/v2_mountain_dense.txt`). **No breakdown of the remaining
  ~2.9 GB exists -- measure one before changing anything.**
- **TG2 AT WALKING HEIGHT (first measured 2026-10-01, `MODE=walk
  ./run-tg2world.sh`: `-motion walk`, a 150 m circle round the spawn at 1.6 m
  eye height, 5 m/s, Performance preset, 5 min).** 30 s windows 10.0-13.8 ms
  except a 3.0-3.5 min stretch at 17.8-21.3 ms with 53 frames/1000 over 33 ms
  (`Logs/tg2world_20261001_151146.txt`). Peak memory 3,328 MB =
  **1,638 MB IOAccelerator (Metal buffers) + 1,460 MB Untagged (Unity native
  heap, where the CPU brick pool lives) + ~230 MB the rest**
  (`..._mem_peak_breakdown.txt`). `MODE=poses` uses the default render path
  (32-82 ms on the ground) and is not the walking number.
  **Per-owner ledger (`EXTRA=-memledger`, `MemoryLedger.cs`, run
  `Logs/tg2world_20261001_162217.txt`, peak 3,259 MB):** GPU -- mirror 635 MB,
  **fluid sim 549 MB (the Playground demo's 750k slots + 1,024 tiles)**,
  cascades 221 MB, far band 27 MB (1,436 of 1,586 MB IOAccelerator attributed);
  native -- CPU brick pool 488 MB, cascades 211 MB, far band 12 MB; managed
  arrays 260 MB (clipmap 148, cascades 46, fluid 43); managed heap 359 MB.
  **Pools are allocated at CAPACITY**, so fewer dense bricks (e.g. 3 m brick
  geology) saves memory only if the pool cap is then lowered to the measured
  need.
  **Striped strata replaced by thick depth layers (2026-10-01, owner):**
  mountain-pose dense bricks 849k -> 458-499k, deficit 870/322 -> 0, LRU
  evictions 26,656 -> 0 (`Logs/tg2world_20261001_171115.txt`); walk
  10.1-14.8 ms, worst window 11.3 frames/1000 > 33 ms. Footprint UNCHANGED
  (3,260 MB) as predicted -- the pool is still 1.0 M slots. Next lever: lower
  the pool cap to the measured need plus building headroom.
  **Pool lowered 1.0 M -> 750k (2026-10-01):** mountain poses still deficit 0,
  no evictions; walk steady state 2,931-3,005 MB (was ~3,250-3,330), with a
  one-off 3,141 MB spike during the initial fill (`Logs/tg2world_20261001_182253_mem.txt`).
  That run's frame times are CONTAMINATED: load average 46, a WebKit process at
  112% CPU; even all-air poses slowed. Re-measure on a quiet machine.
  **480 vs 960 internal, quiet machine, ABBA walk arms (2026-10-01,
  `Logs/tg2world_20261001_18{3250,3741,4224,4713}.txt`, 750k pool):**
  Performance (480) 12.0 / 12.2 ms mean of 30 s windows (10.0-15.8), <= 8.1
  frames/1000 over 33 ms; Quality (960) 31.5 / 33.9 ms (24.9-43.4), 135-980
  frames/1000 over 33 ms. 960 costs ~2.7x 480. The owner set 960 as the
  minimum internal resolution (game-design brief) -- at 960 the M1 walks at
  ~30 FPS, not 60.
  **Where the 960 walk's ~32 ms goes (2026-10-01, one arm each, -frametiming):**
  shadows off 22 ms (shadows ~10 ms), fluid off 29.5 ms (~2.5 ms); from 480 vs
  960 ~5 ms is fixed and ~27 ms scales with pixels traced. The 2.0-min window
  is the worst in every arm: a heavy spot on the walk circle, not drift. TAA +
  checkerboard proposal (owner approval pending):
  https://claude.ai/code/artifact/6745ee4a-4af7-482f-b07d-822e46270918
- **TERRAIN-AWARE BAND PLACEMENT (2026-10-01; owner: near cliffs drawn by the
  far band -- streaks, stepped edges).** The 7-layer band no longer just centres
  on the eye: `StreamManager.PlaceBand` scores the map's surface per chunk column
  within the load radius and shifts the band (centre in [cy-3, cy+2], camera
  layer and the one below always kept) toward the visible ground; centred
  underground (> 8 m under the surface) or falling > 4 m/s; switches need a
  1.25x better score. Same memory, same mirror box. `-centredband` restores the
  V2 rule for A/B; `VerticalStreamingTests` covers both. QA: the cliff that
  needed it (cliff_foot_2, band 46 -> 48) is all voxels in
  `FarBand/2026-10-01_213438_world`. A/B (`-centredband`,
  `FarBand/2026-10-01_234258_world`, repeat of `_231459`): cliff_foot_1/3 band 44
  both ways; cliff_foot_2 band 46 (deficit 308 at golden, dense 359539) vs 48
  (deficit 0, dense 442074) -- but every PNG, cliff_foot_2 golden and _band
  included, is BYTE-IDENTICAL (md5) to the AFTER run: the frame is ~99% voxels
  either way (a thin sky strip top-left, no far band, no streaks), so this pose
  does NOT show the fix; a pose whose visible cliff tops out above layer 49 is
  needed. TASK 04 (2026-10-02) tried one, `cliff_rise_2` (appended last, so the
  older poses keep their order): the cliff_foot_2 site. Its map top is 649.3 m.
  The centred band's top is 640.0 m and the shifted band's maximum top is 665.6 m.
  Try 1 stepped 40 m straight back to get a clear sight line. The ground
  there is 32 m higher (eye 624.2 m, layer 48), so the centred band is
  48 as well. No A/B is possible there, so BEFORE was not run
  (`FarBand/2026-10-02_092640_world`; band view ~90% voxels). Try 2 kept the
  eye in the foot's layer 46 and searched 8 directions x 0-60 m. No spot
  within 100 m of the top had a clear sight line to it, so the pose fell
  back to the foot, aimed at the top. AFTER `_095000` band 48, deficit 0,
  dense 442074. BEFORE (`-centredband`) `_100905` band 46, deficit 0, dense
  374876. All three cliff_rise_2 PNGs and the cliff_foot_2 golden PNGs are
  BYTE-IDENTICAL (md5) across the two runs. The frame is a dark-rock voxel
  slope (~85%) up to a convex crest, with sky above. The crest is below 640 m, and
  there is no far band, no streaks and no steps. So at this site, the cliff
  above layer 49 cannot be seen from the foot's layer. The shift loads 67k
  more dense bricks that nobody sees. The first AFTER run's cliff_foot_2
  golden read resident 685 / deficit 2462 (the ring was still filling after
  the jump; noon 3087/0). The first shot after a jump depends on timing.
  Pose dropped by the owner's call (2026-10-02, task 05a); the counts are the evidence.
  Cliffs rising > ~64 m above the
  eye still fall back to the far band -- its walls took the top texel's colour
  (streaks). FIXED 2026-10-02 (shader only, `Raymarch.compute`
  `FarWallMaterial`): a far SIDE face > 15 voxels (1.5 m) below its column
  top is shaded with the biome's layer-0 stone (grass/loam -> granite,
  sand/packed sand -> orange sandstone, snow/packed ice -> silver schist,
  jungle grass/mud -> karst limestone; BeachSand and rocks keep themselves);
  the top 1.5 m keeps the surface material (grass lips). Evidence
  (`FarBand/2026-10-02_001850_world` vs `_234258`): every `_band` view,
  cliff_foot_1/2/3 and ledge_view byte-identical; changed pixels in
  eye_level_2 golden 0.8% (green-dominant 3736 -> 487: the ridge's steep far
  face is now dark rock, crest grass kept), eye_level_3 0.19%, peak_from_2km
  0.06%. Only steep steps change: at F0 (0.8 m texels) a 30° slope steps
  ~0.5 m per column, inside the lip, so gentle far slopes keep their colour.
  Walk (Performance, `Logs/tg2world_20261002_003414.txt`): 30 s windows mean
  11.0 ms vs 12.2 ms at 184713 -- unchanged within noise.
  Pose QA lesson: cliff poses need the EXACT ground (texel 1); the 0.8 m sample
  put the eye inside rock (two pure-black frames).
  SLOPE RULE (task 03, 2026-10-02) -- NOT CHANGED, owner question open. The
  bake (`FarField` fill job) already applies the voxel rule:
  `DetailField.TopMaterial` with `MaxStep` at texel spacing, rock above 1.5.
  `FarSlopeRockReport` (opt-in, FARSLOPE=1) measured 3000 land texels per
  level on seed 42: the share of steep VOXEL columns (1-voxel step > 1.5,
  detail included) in a texel's footprint is 1-3% at texel slope 0.5-0.7
  (~30°), 20% at 1.0, crosses 50% at ~1.35 on F0, F1 and F2, and is 80%+ above
  1.9. The bake's 1.5 agrees with the voxel majority on 93% of texels; the best
  threshold (1.3-1.4) gains under 1 point. So green on a 30° far flank is what
  the voxels there show too. Turning it to rock means changing the VOXEL rule
  as well (~60% of land is steeper than 30°), which is an art/terrain decision.
- **The placeholder player can run up ~70° slopes** (3-voxel step-up on every
  blocked move, no slope rule, `PlayerMotor.MoveAxisWithStepUp`). **FIXED IN PLAY
  by task 93f1** (gameplay step 5): `Step(dt, in MotorInput)` auto-steps only when
  the next 0.5 m rises <= 30 deg, slides on steeper ground, climbs faces >= 60 deg
  with stamina (`ClimbSlopeTests`). The LEGACY `Step` (rigs) is unchanged: it still
  steps up anywhere, and its settle loop (repeated 0.1 m float subtractions) stalls
  on long ramps when the feet sit exactly on a row with no skin (after Teleport):
  a 45 deg ramp stops at 0.5 m. The abilities path settles in whole rows + skin.
- **Phantom geometry: `ClipmapValidator.CountStaleSlots`** (commit `d60d986`)
  counts mirror positions with no resident chunk that still draw. First use: 1
  stale slot at one pose, still dirty (queued clear), 0 elsewhere. Not closed.

- **THE STANDARD GROUND `-sustained -motion orbit` PASSES THROUGH ROCK (found
  2026-09-25, NOT FIXED -- owner's call, it feeds historical comparisons).** The
  orbit runs at the arena pose's height (eye y = 5.7 m) on a 60 m radius; the
  terrain there reaches 12 m, so part of every arm is inside hills. Evidence:
  arms whose end-pose shot is pure black and whose shadow counters read "every
  pixel traced, 1.0 steps per ray". Arms end in or out of rock depending on
  frame pacing, which is a large part of that scenario's rep spread (3.8-5.8 ms
  measured). For an in-air comparison use `-orbitheight 8` (13.7 m, above the
  tallest terrain): its rep spread was <= 0.05 ms. `run-farband.sh`'s `low8`.
  **Decided 2026-09-25 (owner delegated):** the historical rig stays exactly as
  it is, so old comparisons stay valid; every NEW budget or frame-time claim
  also reports the lifted `-orbitheight 8` arm, and that arm is the one quoted.
- **Burst vs the EDITOR's Mono are NOT byte-identical for float code (found
  2026-09-25).** Probe: today's `ColumnSampleJob` differs on 1 of 262,144 columns
  (`BurstMonoIdentityProbeTests`); TerrainGen's S shows 1-3 ULP differences in
  plain multiply-add chains (`Logs/TerrainGen/determinism_diag.txt`). The
  existing "Burst == Mono" benchmark runs in the IL2CPP player, not the Editor.
  TerrainGen's gate is therefore Burst self-consistency (one compiled path for
  every authoritative evaluation), with the Editor-Mono rate reported.
  **FIXED for the world map (task 45, 2026-10-10, engine plan step 1):** the whole
  map build (regions, features, easy areas, erosion, fine map, hydrology, record,
  routes, Offsets.For) now runs in ONE Burst job (`MapJob.cs`, job in the
  `TerrainGen.Burst` assembly; Strict/High) in the Editor AND the player, and throws
  if it ever runs managed. seed 42 v4 Height FNV: Editor `639552DD962C4B28` ==
  player `639552DD962C4B28` (`Logs/tg2world_20261010_005419.txt`), pinned by
  `WorldMapBurstTests`. Still Mono-vs-IL2CPP: managed callers of `ShapeField.Sample`
  outside jobs (StreamManager's spawn sample, FarBand capture probes) -- not the map.
  The text below is the history.
  **The PLAYER'S WORLD MAP IS NOT THE EDITOR'S (found 2026-10-08, task 32c; FIXED task 45).**
  seed 42 v4 `WorldMap.Height` FNV: IL2CPP player `B387F054A29997D4`, Editor/tests
  `BD4343C5D13F55BF`; cell (613,259) 1169.15 vs 1160.16 voxels. Erosion amplifies the
  float differences. So EditMode map tests and `PlayMetricsReport` check a map that
  differs in detail from the one the player draws -- e.g. a cap-rock ledge at
  cliff_foot_1 exists only in the player's map. Owner's call whether to make the map
  build bit-exact (Burst, one compiled path) or accept it.

- **EVERY PLAYGROUND PROBE HAS BEEN MEASURING INSIDE A HOLE. This is the biggest
  measurement defect found in this project so far.** `TeleportToArena` -- where
  every Playground-based capture mode starts -- puts the camera inside the dug-out
  arena facing a near wall, so most of the frame is occluded and rays die within a
  few voxels: **7.7 ms**. `-movespeed 12` then flies 360 m in 30 s and spends most
  of the run off the island over empty sky: **3.1 ms**. A player standing on open
  ground looking at the landscape measures **26.5 ms**. Both poses are
  photographed in `Screenshots/StageK/`. Consequence: **the DIFFERENCES reported
  by historical A/B arms remain valid (they compared like with like), but every
  ABSOLUTE frame time and every "fits the budget" conclusion in every document
  here is suspect until re-measured.** Use `-sustained -motion orbit` for anything
  that feeds a budget claim. **NOT FIXED** -- rewriting the historical rigs would
  invalidate load-bearing comparisons in `PHASE_4_COMPLETION.md` and
  `FLUID_*_RESULTS.md`, which is the owner's call. Full analysis in
  `PHASE_7_COMPLETION.md` §K.
- **TIER-0 CLIPMAP LOST UPDATES AFTER A TELEPORT OR FAST FLIGHT (found and
  FIXED 2026-09-25).** `TerrainClipmap.UploadDirty` uploads nearest-first; an
  evicted chunk and its replacement share a toroidal slot, so the replacement
  uploaded and THEN the eviction's clear wiped it: 57-94 resident chunks with
  empty GPU slots ("LOST 83,138" in the validator), seen as chunk-shaped holes
  and as a tier 0 -> 1 "pop" (the coarse tiers still held the chunk). The
  eviction clear now skips a slot a resident chunk owns. The Phase 4 rig never
  saw it because it traverses continuously and never teleports; `-lodpop`'s
  `MirrorDiagnostics` (after a teleport) is the check. Verified 0 LOST.
- **EVERY PHASE 4 ACCEPTANCE RUN AFTER PHASE 7 RENDERED BLACK (found and FIXED
  2026-09-25).** Phase 7's `LightBuffer` was bound only when a LightingDriver
  existed; the acceptance scene has none, Metal SKIPS a dispatch with an unset
  buffer ("Property (LightBuffer) ... is not set" in the player log), so the
  frame was black and "frame total" measured an empty frame (1.3 ms). Its CPU/
  buffer gates stayed valid. A dummy is bound now. **Always open the rig's
  screenshots** -- 53 PASS / 0 FAIL came with four pure-black PNGs.
- **THE PLAYGROUND HUD STALLED THE GPU PIPELINE EVERY ~7.5 FRAMES (found
  2026-09-25, FIXED in bf9aaba: async readback; >100 ms frames 646 -> 16).** The fluid panel
  calls `ReadSlotCounters` (a blocking `GraphicsBuffer.GetData`) every 15
  countdown ticks, and the countdown runs from `OnGUI`, which Unity calls
  twice a frame -- so every 7-8 frames the CPU waits for the whole GPU queue.
  Near the ground (~45 ms GPU frames) that is a ~150 ms hitch followed by two
  ~10 ms catch-up frames: THE DEMO'S STUTTER. `-flyfast` at 60 m/s, far band
  off, HUD on vs `-nohud`: frames > 100 ms 646 -> 19, p99 160 -> 83 ms, mean
  47.2 -> 45.6 (`Logs/flyfast_20260925_105003.txt`). Every `-sustained` arm
  defaults to HUD ON, so the per-frame TAIL of any arm before bf9aaba (not its
  A/B deltas) carries this.
- **THE INTERACTIVE PLAYGROUND NO LONGER RENDERS THE WAY THE RIGS DO (2026-09-26).**
  `RenderPreset.Default` is Performance: URP FSR 1.0 from 480x270 plus temporal
  shadow reuse (`-tshadow`), applied ONLY when no capture flag is present
  (`Playground.IsCaptureRun`). Every rig still runs the shipped 960 gate
  unless it passes `-renderpreset`/`-upscale`, so historical comparisons stay
  like for like -- but a number from a rig is NOT what a player sees, and vice
  versa. `run-perf60.sh` arms PP/PB/PPd measure the presets' own path. An
  upscaling preset swaps in an EMPTY URP volume profile (SampleSceneProfile's
  Bloom/Vignette/tonemap otherwise tints the frame grey once post is on for
  FSR). Measured: Performance 15.1-15.6 ms, 16.8 ms pitched at the ground,
  Balanced 19.7 ms, vs 55.2 ms shipped (`Logs/perf60_20260926_031103.txt`).
- **TEMPORAL SHADOW REUSE SHOWED THE NEIGHBOURS' SHADOWS -- the owner's "shadow dots"
  (BUGS #1; found and FIXED task 56, 2026-10-10).** Play has `-tshadow` ON (every preset,
  and FSR 3 keeps it). The history was looked up at the hit voxel's CENTRE (inside the
  solid: on a top face seen from walking height it projects ~1.5 voxels nearer, onto the
  neighbour's face) and accepted on a 2%/2-voxel depth window the neighbour passes, so the
  3 of 4 tiles not tracing that frame showed a lattice of 8x8-pixel squares at a low sun.
  Now: the pixel's surface point is reprojected and the history is keyed by the shadow-
  origin cell (`ShadowOriginKey`). `./run-shadow-dots.sh` (`-shadowdots`) checks the
  sunVis view against ShadowRayReference per pixel: golden hour, -tshadow 1, false-dark
  1.1-5.4% -> 0.01-0.53%, identical to -tshadow 0. The left-over 0.4-0.5% false-dark and
  the ~0.3-0.6% false-lit (both modes, slope2/shore) are the oracle-vs-shader gaps already
  stated in PHASE_7_COMPLETION.md (dense-brick-only penumbra), not looked into further.
- **WHILE THE CAMERA MOVES, 8-10% OF FRAMES EXCEED 33 ms (found 2026-09-26, NOT
  FIXED).** Present at every preset. Not the fluid (`-nofluid`), not the HUD
  (`-nohud`). The one valid still-camera arm had the same mean and ~0 such
  frames, so translation (streaming) is the lead suspect, unproven. Only the
  per-30 s count exists today (`framesOver33` in sustained.tsv); isolate
  further (per-frame capture; far band off; streaming budget) before fixing.
  **`-motion spin`/`static` stay at the ARENA pose (orbitheight moves only the
  orbit centre), and the fluid demo buries that camera: 3 of 4 such arms ended
  pure black at "4 ms". Check the end-pose shot of any non-orbit arm.**
- **`FarField.GenToEngine` IS NOW THE CHUNK MATERIAL TABLE, not only the far
  band's.** V1 (`TerrainGenChunkSource`, sizeClass 2) maps every voxel through
  it. It had no case for `GenMat.Air` (the far band never passes one), so air
  became Stone and every generated chunk was solid to its top -- caught by
  `TerrainGenChunkSourceTests`. Any new GenMat needs a mapping there.
- **A SHORT COOLED ARM IS NO LONGER SUFFICIENT EVIDENCE FOR AN FPS CLAIM.** Use
  `-sustained`, which runs continuously for N minutes and reports rolling 30 s
  windows -- the curve is the result, not the endpoint. Thermal throttling was
  tested directly and is NOT a factor on this machine: 20 continuous minutes made
  it **5% faster**, `pmset -g therm` nominal across 12 samples. (`pmset`/
  `powermetrics` are OS utilities, not GPU profilers, and are not covered by the
  no-Xcode rule.)
- **§6.5's shadow fallback ladder does NOT work as a budget mechanism.** Measured
  at a representative pose: rung 0 (full soft) 25.9 ms, rung 1 28.1 ms (worse than
  rung 0), rung 2 (hard only) 25.1 ms, rung 3 (off) 16.5 ms. **Rungs 0/1/2 are
  within 3 ms of each other because the cost is TRACING THE RAY, not the soft
  edge.** Do not plan on stepping down a rung to recover frame time -- only "off"
  recovers anything. The lever that does work is internal resolution (Amdt 8.9):
  gate 560x315 holds 61 FPS with full shadows where 960x540 gets 37.7.
- **`ArgValue`/`ArgInt`/`ArgFloat` in `PlaygroundCapture` take the LAST match, and
  that is deliberate -- do not "fix" it back to first-match.** Runner scripts pass
  a default first and the per-arm override second (`--args -shadowlevel 0 "$@"`).
  First-match silently ignored the override, so an arm ran the DEFAULT while its
  label, log line and report all claimed otherwise. That produced a wrong
  "shadows cost nothing" reading that had to be retracted, and a gate-520 arm that
  was really gate 960.

- **EMISSIVE + MOBILE MATERIALS MUST NOT REGISTER AS POINT LIGHTS.** Lava is
  `IsFluid | IsEmissive`. §6.6's enqueue runs on every `SetVoxel`, so before
  2026-09-13 a lava flow registered thousands of lights and the §3.8 selection
  sorted all of them every frame -- **43.46 ms/frame against 9.32 ms
  pre-Phase-7**. `LightSourceBuffer.Register` now refuses mobile materials, and
  selection is partial (O(n x cap)) so no future emissive can make it quadratic
  again. §3.8's "a handful of placed torches, not a lit city" is a statement
  about PLACED torches -- do not apply it to every emissive material.
- **A CAMERA POSE CAN SIT INSIDE ROCK AND STILL "MEASURE" SOMETHING.** Found three
  times on 2026-09-24: Phase7CycleRig Gate 1's falloff poses (fixed, now a
  checked precondition), its `04_torch_through_wall` shot (not fixed), and
  Stage H1's lava-cavern "wide" pose (`cave + (-40,4,0)`; the carved spheres end
  at x = -34). A black frame reads as a very dark scene. Any new pose inside
  carved geometry should assert the camera voxel is air.
- **`-stutterprobe` flies in a straight line and leaves the world** -- see the
  measuring-inside-a-hole entry above; its absolute numbers are not
  representative. It also **does not pin the time of day** and the Playground clock runs
  (`dayLengthSeconds` 120). Its arms average over a day-night cycle, so shadow
  rays are skipped for part of every run. Fine for before/after comparisons
  where every arm shares it; **never** quote a rung cost from it -- use
  `-lightingab`, which pins golden hour.

- **`ShaderCompileCheck.CheckAll` CAN REPORT A GREEN SHADER THAT DOES NOT
  BUILD.** Found 2026-09-12: it printed `Raymarch.compute: OK (0 message(s))`
  and `DONE totalErrors=0` for a file the standalone build then refused with
  `undeclared identifier 'WaveActiveAnyTrue' ... (on metal)`. `ShaderUtil`'s
  message list comes from the **Editor's import-time compile**, which does not
  cover the player's Metal target. **Always also grep the build log for
  `Shader error`** — `run-phase7-rig.sh` does, and that grep is what caught it.
  Running `ShaderCompileCheck` remains worthwhile; treating it as sufficient is
  not.
- **SM6.0 wave intrinsics are NOT available to compute shaders here.**
  `WaveActiveAnyTrue`/`QuadReadLaneAt` fail on the legacy compiler ("undeclared
  identifier ... on metal") and, under `#pragma use_dxc`, fail again with
  "Subgroups are only supported in Metal 2.0 and up". Phase 7 uses a
  `groupshared` + `GroupMemoryBarrierWithGroupSync` equivalent instead. Raising
  the Metal/MSL floor would change every shader and the shipping macOS minimum,
  and is an owner decision — `PHASE_7_COMPLETION.md` §10 flag 7. **Do not
  re-attempt `use_dxc` without deciding that first**: it also changes the
  compiler for the whole shader, which would make every historical frame-time
  comparison carry a codegen confound.
- **FLAGGED FOR THE OWNER, NOT CHANGED: `run-acceptance-rig.sh` measures
  WINDOWED.** Neither the script, nor `Phase4AcceptanceRig.cs`, nor
  `Phase4Bootstrapper.cs` ever calls `Screen.SetResolution` or sets fullscreen
  (verified by grep 2026-09-12). `docs/archive/FPS_INVESTIGATION_RESULTS.md` §0.1 — written
  later — demonstrates windowed capture on this machine is worthless (69.6 vs
  26.9 FPS for identical back-to-back runs of the same binary, and "fluid ON"
  measuring *faster* than "fluid OFF"). That sits awkwardly beside Measurement
  discipline's "the ONLY trusted frame-time source is
  `./run-acceptance-rig.sh`'s output". **Nothing was changed**: making that rig
  fullscreen would silently invalidate every historical Gate C comparison in
  `PHASE_4_COMPLETION.md`, which is the owner's call, not a cleanup. The rule
  is left exactly as written; this note exists so the next session does not have
  to rediscover the tension.

- **The world/render-range mismatch REVERSED, and is now the opposite problem.**
  This entry used to read "the world is still Phase 3's original island... no
  larger sizeClass was ever added". That is STALE: `Content.cs` added
  `sizeClass 1` (additive per §D.2, sizeClass 0 untouched) scaling the island
  9.09x to a **954.5m coast radius, ~1909m across**. The window is no longer
  wider than the island — the island is now **6.6x wider than the renderer can
  draw**, because max render distance is 290m (`LODConfig.TIER_OUTER_RANGE_M`,
  itself derived from the window's corner half-diagonal). Flying up to see the
  island end-to-end shows a hard flat cutoff against sky. This is NOT a
  streaming or pool bug and not fixable by adding LOD tiers: the cascade is not
  a clipmap cascade — tiers 1/2 cover the SAME extent as tier 0, sampled
  coarser (`CascadeTierPool.cs:83-103`, and `Raymarch.compute:562-565` says so
  in a comment). Full analysis and four costed options in
  `AMENDMENT_8_11_RENDER_RANGE.md` (draft, not adopted).
- **Gate C is red on ONE upload-budget check: steady-state p99 (§4.3).**
  Measured 0.98-1.63ms against the 1.0ms budget, variable enough that whole
  runs pass (one run measured Gate C at 0.981ms and 51 PASS / 0 FAIL).
  **The peak-bytes/frame half of this is GREEN and has been since 2c0b999** --
  the byte-projection fix charges dense bodies and the packed air-mip to the
  budget before admitting a chunk, and every run since measures 2.74-3.00 MB
  against the 3.145 MB cap. Do not go looking for a peak-bytes failure.
  PROFILED 2026-08-31, read PHASE_4_COMPLETION.md §3.1 before touching this:
  the 2.09ms staging figure that used to motivate "optimise staging" is STALE
  (it predates the cascade leak fix). Current per-phase p99 is brick bodies
  0.29-1.15, staging 0.26-0.76, everything else under 0.25, and there is no
  dominant hotspot. Free-list defragmentation was tried against the measured
  fragmentation (runs/slots 0.224) and made the timing WORSE while improving
  fragmentation -- reverted, do not retry it. The write mechanism is settled
  and load-bearing; §0.2 forbids raising MAX_CLIPMAP_UPLOAD_BYTES_PER_FRAME.

- **`run-phase6-brushguard.sh` has been red since Playground was tiled, and it
  is the RIG that is stale, not the product.** 15 PASS / 15 FAIL as of
  2026-09-12 (was 16/14). Every failure
  runs through `Fluid.InRegion` or `Fluid.SphereFitsInRegion` — dense-path
  predicates. Under tiling `InRegion(v)` answers "is v in a RESIDENT TILE"
  (true only where fluid already is) and `SphereFitsInRegion` tests a 64³ box
  at world origin. `Playground.cs`'s own doc comment on
  `SphereFitsInWakeRadius` spells both traps out. The guard being tested is
  fine: mobile brushes outside §7.4's wake radius ARE refused, with a status
  line. Confirmed NOT caused by the 1024 tile cap — re-running with the cap
  reverted to 512 gives the identical 16/14. Fixing it means rewriting the
  rig's arena predicate in terms of the wake radius. Full analysis in
  `docs/archive/FLUID_TILE_CAP_RESULTS.md` §12.2.
  **The 15th failure appeared 2026-09-12 and is the same class, not new
  breakage:** restoring Playground's demo radius to the shipped 1280 voxels
  (128 m, up from a 128-voxel / 12.8 m value) means the point the rig flies to
  as "outside the arena" is now INSIDE the simulated region, so fluid there
  correctly simulates instead of freezing — and the assertion that expects the
  frozen bug.png signature therefore fails. The product behaves better; the
  rig's premise is stale.
- **`run-fluid-tiled.sh`'s two memory-budget assertions were REBASED on
  2026-09-11** when the tile cap went 512 -> 1024 (active set 264 -> 520 MB).
  Budget is now "< 544 MB" and the dense/tiled ratio bound is ">= 100x"
  (measured 252x, was 496x). Rebased with the cap/demand arithmetic recorded
  in the source next to the assertions, NOT loosened to pass: the old >400x
  bound required cap <= 639 while measured peak demand reached 779, so the
  assertion and the measurement were in direct conflict. The claim asserted is
  unchanged -- "orders of magnitude below the dense region" -- and the
  design's load-bearing claim, that the footprint does not move WITH THE
  RADIUS, is a separate assertion and was never in question. Rig is 19/19
  again. Background in `docs/archive/FLUID_TILE_CAP_RESULTS.md` §12.1.
- **"POOL FULL" / "live 750,000" ON THE PLAYGROUND HUD IN TG2 (task 39, 2026-10-09; FIXED in part).**
  `MODE=poolprobe MAPV=4 ./run-tg2world.sh` (`EXTRA="-poolfix 0"` = the old behaviour) walks
  start -> lake shore -> sea coast and places water; reports + stills in `Screenshots/Task39/`.
  - **What fills the 1,024-tile pool: the COAST, not lakes.** At the lake 488 tiles are wanted
    (the pool has room). At the coast 3,845 are wanted inside 128 m: tg2 BEACH SAND (material
    142, a falling solid) on every beach tile, plus sea water (320 all-water interior tiles).
  - **FIXED -- the near tiles lost.** Admission followed the chunk scan order, so at the coast
    tiles 128 m away stayed resident while tiles 46-50 m away (and the tile of water the player
    had just placed) were refused. Placed water froze: 1,029 voxels unmoved for 480 frames, and
    the vent's water hung in mid-air. Now `FluidTileResidency.Refresh` keeps the NEAREST tiles
    (displacing a strictly farther one) and `FluidGpuSimulation.RequestWake` does the same for a
    wake (`TryDisplaceForWake`). At the coast the frontier is now 61.2 / 61.2 m and the placed
    box flows (1,029 -> 722 in 8 s).
  - **The HUD counter was not a tile count.** About 97% of `PoolExhaustionsTotal` is per-VOXEL
    wake retries: op neighbourhoods and the vent re-asking every frame (+300k in 8 s at the
    coast). The HUD now shows the last pass's refused TILES; the cumulative count is in grey.
  - **"live 750,000" was the slot HIGH-WATER mark** (Counters[0]), which never comes down. It is
    real in the sense that the cap was hit. Disturbing a tg2 lake (the placement's re-centre
    seed) took the high-water from 26k to 673k. The probe finds 85k-90k lake water cells with AIR
    diagonally below them, i.e. stepped, not-at-rest lake surfaces: each seed makes the lake
    flow. The HUD now prints live (= high-water - free list) and the high-water separately.
  - **NOT FIXED, owner/next task:** (1) the pool is ~4x too small for a coast at a 128 m radius
    (bigger pool, beach sand static, or a smaller radius are owner calls; 0.5 MiB per tile).
    (2) Stepped tg2 lake surfaces wake ~500k slots when touched (terrain generator).
    (3) At the coast the WAKE QUEUE (capacity = maxOpsPerFrame) is full of op wakes, so the
    placed box's own 1,029 wakes were dropped and it flowed slowly.
  - **TASK 54 (2026-10-10): tiles only for AWAKE fluid** (`FluidTileMap.AwakeOnly`, on in
    Playground; `-awakeonly 0` = the mask policy above, a measurement seam). Resting sea, lakes
    and sand take no tile; a tile is admitted by a wake or an applied op (plus the tiles across
    any face the op touches) and released after `QuietTicks` (488) ticks with no op or wake. A
    tile released while still active is remembered and re-admitted (with the recentre seed)
    when the player returns. Coast poolprobe, same build: refused tiles 2,037,814 -> 0, pool
    peak 1024 -> 32, placed box's wakes dropped 1,029 -> 0, box 1029 -> 3 voxels in 480 frames
    (was 416 left). Items (1) and (3) above are closed in Playground; the 1,024-tile pool is
    still ALLOCATED (512 MB) -- resizing it is the open follow-up. NEW VISIBLE CONSEQUENCE: a
    generated water surface with an open side (stepped sea/lake, item (2)) now stands as a
    vertical water face until touched (§5.5 static water) instead of spilling on approach.
    The older rigs (fluid-tiled, siege, chaos, acceptance...) still run the mask policy.
  - **TASK 55 (2026-10-10): Playground/tg2/play pool RESIZED 1,024 -> 480 tiles**
    (`EngineConfig.PLAYGROUND_FLUID_TILE_POOL_CAPACITY`, plan §2's ~250 MB; owner Q39 (a)).
    Ledger fluid GPU 548.8 -> 276.8 MB; coast/lake poolprobe peak 32 of 480, 0 refusals. Every
    fluid rig (and the brush-guard Playground scene) keeps FLUID_TILE_POOL_CAPACITY = 1,024.
    Watch: under the MASK policy fluid-tiled's 220-pocket scatter peaks 551 tiles; an awake-only
    blast that wide would hit 480 (nearest win, refusals counted -- the overflow is visible).
- **FLUID IN TG2 DOES SIMULATE: task 07's "never moved" was a misreading (task
  09, 2026-10-03; no engine change).** `-fluidprobe` (`MODE=fluidprobe
  ./run-tg2world.sh`; `PROBEWORLD=` for the default-world control) repeats task
  07's placement and logs each stage. Water: 1029 voxels in a 7x21x7 box. Lava:
  784 voxels. Camera at (4600, 695.4, 4000).
  - **Every stage works in tg2.** The chunk's fluid-tile mask is set. The tiles
    are acquired (4 -> 12 of 1024, 0 pool exhaustions). The box is inside the
    mirror window (origin brick y 800, 128 bricks tall, so voxel y 6400-7423).
    The wake requests are dispatched, with 0 rejections and 0 released stale.
    The readback applies 52k ops, with 0 stale and 0 non-resident.
  - **CPU store**, voxels still in the box (tg2 vs default-world control):
    - water: 374 vs 345 at +45 frames, 0 vs 0 at +180.
    - lava: 296 vs 244 at +225, 184 vs 123 at +400.
  - **Why it looked frozen.** The CA ticks once per readback round trip:
    0.16 ticks/frame in tg2, 0.20 in the control. That is
    `docs/archive/FLUID_TICK_DIAGNOSIS.md`'s known 6-7 frames per tick (owner decision 11,
    still open). Lava also acts only every 6th tick (§7.4), so in 225 frames it
    takes ~6 steps (~0.6 m).
  - Task 07's own stills agree:
    - `fluid_b0` (+53 frames): the water column is mid-fall and sparse.
    - `fluid_c0` (+240 frames): the water is gone into the hole, and the lava
      column hangs only slightly lower.
    - The arena looked alive only because the chaos burst and vents pour
      continuously.
  - Logs: `Logs/tg2world_20261003_055038.txt` (tg2) and `_055801.txt`
    (control). Nothing to fix here beyond decision 11.
  - **Task 91 (2026-10-15): decision 11 is superseded** in Playground (play, tg2 and
    every capture mode): the CA ticks at a fixed 4.5 Hz (`FluidTickScheduler`), lava at
    0.75 Hz, independent of frame rate; the fluid probe prints `FLUID RATE` with the
    SHORTFALL (ticks a too-low frame rate could not deliver). `-fluidhz 0` = old.
  - **Task 97 (2026-10-17): option B + R 6.5 Hz.** A landed batch of <= 4096 ops applies whole
    (`-drainwhole N`, 0 = off; Playground only). Arena pour: 6.49-6.50 ticks/s, SHORTFALL 0 at caps 30
    and 20. COST: the whole batch lands on one frame's main thread -- apply p99 5.3 -> 12.0 ms, max
    5.9 -> 21.9 ms in a 9,261-voxel pour at 20 FPS (per-tick spike ~6.5 times a second while it pours);
    such a pour still falls short at 20 FPS (5.82 ticks/s, was 4.17). Strip captures drop a tick each
    at 6.5 Hz (rate arms use `-stripnoshots`). `Screenshots/97/rates.txt`.
  - **Task 93 (2026-10-15): "tg2 water frozen" again was the PROBE SITE, not the engine.** On map
    v4 the ground 8-20 m ahead of eye_level_1 is above the eye, so the probe fell back to a
    guessed site INSIDE the hillside: water box 1029/1029 and lava box 784/784 voxels were solid
    rock before placement, so every fluid voxel was walled in (`intent.no_destination` = all).
    The probe now logs that census and turns in 45 degree steps to the first site whose boxes
    are all air (seed 42: +90 deg). Water then leaves the box: 461 in box at +1 s, 0 at +8 s;
    lava 784 -> 130 by +20 s (`Logs/tg2world_20261015_152136.txt`).

## Former CLAUDE.md index lines (verbatim, moved 2026-10-30, task 154)

CLAUDE.md's index is now one short line per entry. These were its long index lines
before the diet, kept word for word (the entries above hold the full text):

- GPU FLUID CA READS TERRAIN FROM THE TIER-0 MIRROR BOX (task 93e; FIXED, Q55 (b)): the fluid terrain directory serves chunks outside the 16^3 box; fluid at 128 m on every preset; 93f (D3) must map its bodies.
- SHELLS COST +10-15 ms STEADY, NEVER FILL WHILE WALKING (task 93b, NOT FIXED): 93b3: NOT the far band (~0 ms; 93b's far_off arm also cut the shell march) -- the shell march costs the +12-15 ms; 93b4 split it: the PRIMARY march (+13.7 / +19.1 ms), shell shadow ~2.4 ms, iterations are 43-75% air-brick steps, read caches saved 0.6-2.4 ms (byte-identical); 93b5's air-brick mask (one exact group leap, `-shellmask 1`, OFF) cuts iterations 54% / 28% for -2.1 / +0.8 ms (its exit-plane leap alone costs +5-6 ms; owner Q in 93b5's HANDOFF); walking fill: 93b2 fixed the throughput half (column pass once per column) and part two the caps (fill on shells 1-2: start pose complete, 0 FULL); 93b2d cut the fill 35-52 -> ~9 ms/chunk (walk's end s1 ~58%, s2 ~32%, s3 ~39%) -- still short on WORKERS: shell 3 gets none while walking. 93c (shells default) held. 93b re-run (2026-10-17): steady still +12.7 / +13.9 ms with shells 1-3 filled (march ~16-18 ms vs tiers 1-2 ~4 ms); moving ON = OFF (42 ms); 93c held again. Task 99's sky-ray exit (exact, ON): -4.7 / -2.6 ms p50; 93b re-runs next. Task 116's column sky leap (exact, OFF): sky-ray iterations -64%, frame ~0 ms. Task 132's shell pre-pass (R1, exact, ON): -4.2 / -6.9 ms p50. Task 134's kernel diet (R6, exact, ON): -7.1 / -5.5 ms p50. Task 93c (owner Q63 (a), 2026-10-17): play now STARTS with shells ON without 93b's re-run; the gap is checked at the next performance milestone.
- STRAY RESIDENT CHUNKS ALIAS INTO THE MIRROR (task 21; FIXED task 26, 2026-10-04): save-capped evictions (4/frame) were retried only when the camera changed chunk; now retried every frame while any is deferred. v4 poses MIRROR 0/0/0. Task 32 (3cb76d1): `UploadDirty` skips, counts (`skippedOutOfBox`, poses `outOfBox`) and parks resident chunks outside the mirror box.
- BLACK BAR OVER THE SEA at `coast_from_sea_30m` (PINNED task 19, FIXED task 22 2026-10-04: integer-cell DDA in `FarStartT`): `FarStartT`'s chunk DDA stalls after a -x face crossing (a fixed 1e-3 t-nudge is below one float step at x ~ 40000 voxels, so floor() keeps the same chunk), returns tLimit, and the far march starts under the sea -> water side face. Residency bits are correct. The dark arcs below it are voxel LOD tier seams.
- STREAMING REQUIREMENT, WORST CASE (task 16b, 2026-10-03; replaces the 5% pass line): 60 m/s diagonal dive, every chunk full cost -> 2,285 chunks/s, 38 admits/frame; capacity today 2-29/s (79-1,053x short, generation limits); the latency budget is ZERO because voxels hand over to the far band at the residency edge (request point = R_d) -- owner must choose a prefetch margin / detail radius at speed. `StreamingRequirement.cs`, `-streamprobe` section 7. Task 24: `-detailspeed 1` (OFF by default, kernel `CSMainDetail`) gives a 0.62 s budget; still NOT MET (fly 56 p99 3.3-3.8 s).
- STREAMING BASELINE v3 (2026-10-02, task 10): `MODE=stream ./run-tg2world.sh`; generation throughput is the bottleneck (walk deficit ~2,700/3,087, chunk 350 ms on a worker vs 62 ms alone), upload ~1 ms; the fly pose draws no voxels BY DESIGN: its visible plain is below the 7-layer band (task 13, `MODE=flysweep`).
- TAA EXISTS, OFF on the preset path (`-taa 1` / F4; play defaults to FSR 3 dyn since task 52, which replaces our resolve): task 07 risk checks -- fluid/edit/turns/seams pass, sun reset lowered to 0.25 deg/frame (0.2 deg/frame still lags ~3 luma), cost 0.8-2 ms at 480 px (budget ~1.5 ms not resolved).
- CHECKERBOARD EXISTS, OFF (`-checker 1`, implies TAA and keeps the preset path, no FSR 3; task 08): walk at 960 30.8 -> 19.6 ms (-11.3 ms paired), 16.7 ms NOT reached (2.9 ms over); softer, horizon teeth in fast spins. Cost arms on battery at ~1% were wrong -- check `pmset -g batt`.
- POOL FULL / live 750,000 in tg2 (task 39; task 54 FIXED in Playground: tiles only for awake fluid, `-awakeonly 0` = old): coast refusals 2.0 M -> 0, pool peak 1024 -> 32, placed box's wakes no longer dropped; pool resized 1,024 -> 480 tiles in Playground (task 55; fluid GPU 549 -> 277 MB; rigs keep 1,024); stepped generated water now stands as a wall until touched; `MODE=poolprobe`.
- FLUID IN TG2 DOES SIMULATE (task 09): "frozen" = 6-frame CA tick (decision 11, SUPERSEDED task 91: fixed rate, `FluidTickScheduler`, `-fluidhz`; task 97: 6.5 Hz with option B's adaptive drain, `-drainwhole`) + lava every 6th tick; `MODE=fluidprobe`.
- ROUTE TEST GREEN SINCE TASK 179 (C5, 2026-11-06; was RED BY KNOWN CAUSE since task 176): all four seeds PASS, seed 31337 Sheer 1.5 -> 0.0 m (ford 1.9 %), seed 42 Sheer 0.0 m (`Logs/TerrainGen/routes/b8_routes.txt`). The ford bank is now carved: the shaped river's water stands under its floodplain, its bank is cut at 27 deg from the edge, and its section has 1.5 voxels of water at the edge rising into the bank (was a 3-voxel drop there). On the way, 179's first carve cap (2 m) left 1 m walls where a river is incised 3 m (seed 42, 5.0 m Sheer at (4002, 5419) m): the cap now follows the river's incision. HISTORY (task 176 -> 178b): Slow `RouteTests.V4_FourSeeds_RoutesJoinTheEasyAreas` fails on ONE seed: "seed 31337: 1.5 m of Sheer on the voxel ground" = the known river-ford bank (every sample has 3-4 wet neighbours, e.g. a 0.9 m bank step at (2475, 3128) m; fixed by WORLD_GEN_LOOK_PLAN C5, rivers carve banks). Seed 42 PASSES since 178b (Sheer 0.0 m, Walk+Scramble 97.7 %, in sight 85.3 %; `Logs/overnight/178b_b8_routes.txt`): 178's scree apron had put 3.4 m of Sheer on route 0-1 at (3777, 5278) m (176d), and 178b makes the cliff relief skip route cells (`MapView.route`, fade-in over 16 m). Seed 42's older "next waypoint in sight 61.9 % < 65 %" (seen at 177/178) was gone from 176d on: sight reads only the map, and 176d's biome Size 2 moved the routes (biome -> danger -> routes); on the new routes it is 85.3 %. Do NOT loosen the gate; fast suite unaffected.
- SEED 2026 FOSSIL STAMP BESIDE THE SEA (found 2026-11-06, task 179; FIXED by task 185 -- `Stamps.NearSea`, no opening within 2.5 cells of a sea cell, `FluidAtRestTests.Sea_AtRest_StampFit_Seed2026` green; stamp fit is the DEFAULT since task 187a, so only `-stampfit 0` still shows it; not a river issue): `FluidAtRestTests.RiverSeaLava_AreAtRest(2026)` (seed 2026 added by 179 for the rivers) finds 2,096 sea voxels with CARVED air beside them at tile (190, 545) (~(1520, 4360) m): a `GenMat.Bone` stamp's opening (open1 5115-5237) cuts into the coast below sea level. Identical with `-rivershape 0` (3,093 carved-air faces in both arms, task 179's diagnostic), so it predates 179; stamps keep openings away from rivers and lakes (KEEP_OUT, NearLake) but not from the SEA. The test reports seed 2026's sea and gates its river, lake, lava and geyser. Fix: a sea keep-out for stamp openings (a stamp-rule change; queue it).
