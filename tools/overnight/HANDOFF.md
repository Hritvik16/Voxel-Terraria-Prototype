STOP_FOR_OWNER -- the task's stop rule "a visible look change other than far-shadow softening". The cache works now: 0 leaks and 0 false
shadows in the lookup checks at every pose, after the 2 bugs below were fixed. But the ON stills have HARDER NEAR SHADOW EDGES: a 1-2 face band
along each crown shadow's edge on the floor is lit with ON, where OFF shows a soft half-shade. dapples 50 deg: 0.7 % of pixels brighter, 0.04 %
darker. Likely cause (est., not measured): C.10's soft term now only runs over the cells the capped ray walks. 8.18's table says exactly that
("soft C.10 on those cells"). A face the cache calls lit runs no leg, so it loses OFF's penumbra.
**Question:** (a) accept the harder edges as 8.18 specifies (recommended: dapples stay sharp, no leaks); or (b) a follow-up that also runs the
near leg (with C.10) for lit faces whose taps touch a shadow texel (more legs; I have not costed it).

# 256-suncache-247c-gpu-step1: BUILT + 2 bugs fixed; OFF by default (play unchanged). Commit `b6f8886`. HEAVY (a new pass).
The previous session hit the usage limit at 22:20 with the code done. This session ran the proof, found 2 bugs, and fixed them.
## What changed
- Code by the previous session (TASKS.md paragraph): `CSSunCacheBuild/Clear`, `SunCache.cs`, `RaymarchFeature.SunCache.cs`, lookup + near zone,
  `SunCacheGpuTwin`, `SunCacheGpuTests`, capture arms (`suncache_off`, `_sc0`, `-suncachedemo`).
- **Bug 1 (`Raymarch.compute` ScBuildLine):** steep lines enter the box through its ceiling-clipped top. At y ~9,000 voxels the 1e-4 entry
  nudge is below float32 resolution, so the entry cell floored ONTO the ceiling row. The loop then ended at once: 0 steps, CLEAR, lit.
  Result: no tree shadows at noon, cliff1 and the dapples lit. Fix: clamp the entry cell to the clipped box (as the oracle does).
  The twin could not catch this: it builds lines with the oracle's BuildLine. Pin + float32 repro `Shader_LineEntryClampedToTheClippedBox`.
- **Bug 2 (`SunCache.BeginFrame`):** F (the shell occluders) refreshed only on rotation, and rotation needs the sun clock running. So an F built
  while an arrival's shells streamed in stayed open (cliff1). Fix: with the clock stopped, F's held tiles go stale every 64 frames
  (8.18 sec. 2.4). Test `Manager_StoppedClock_FRefreshesOnItsPeriod_NMapsDoNot`.
- `-suncachediag 1` (`PlaygroundCapture.SunCacheDiag.cs`): GPU words vs CPU lines, twin lookup over read-back words vs an exact CPU ray, a cold
  rebuild window, and a clock-running window. `KernelHealth` list += the 2 kernels; 2 pins updated (4th TraceShadowRay; reuse mask under the cache).
## Evidence (stills-only launches, no timing; reports `Screenshots/256/costsplit*.txt`)
- GPU words agreeing with the CPU march: walk_near noon N0 0/496 -> 495/496; cliff1 N0 0/558 -> 557/558.
  Lookup leaks at cliff1: 40 of 97 faces -> 0. forest_eye, jungle_eye, walk_near, dapples: 0 leaks, 0 false shadows.
- ON vs OFF, pixels brighter by > 16 levels: forest_eye noon 13.4 % -> 0.74 %; dapples 45 % -> 2.45 %; cliff1 30 deg 18.5 % -> 0.10 %
  (needed the F fix: `costsplit_fcheck.txt`). walk_near 16 deg / noon: 0.00 %. jungle_eye noon 0.27 %.
- Edit demo (50 deg sun, forest_eye): 3 leaf voxels cut 5.5 m away; 474 dirty lines rebuilt in the edit's frame (1 box);
  +0 / +1 differ only at the cut face.
- Build counters (`[scdiag]`), clock at play's 20-min day: forest_eye 16 deg 19.9 k lines/frame, 1.21 M steps/frame (budget 32,768 hit in 8 of
  128 frames); jungle_eye 21.2 k, 1.11 M; cliff1 25.4 k, 1.38 M. 8.18 estimated 14.7 k lines/frame.
  Steps/line forest: N0 76, N1 54, N2 35, N3 20, F 28. Cold rebuild after a teleport: 18-26 k lines/frame (budget-capped), ~23-32 frames.
- P5, sun rays and steps per frame at forest_eye 16 deg, OFF -> ON: rays 150 k -> 310 k (+106 %, FLAG: the cache looks up every pixel every
  frame, no reuse); tier-0 steps 9.10 M -> 4.21 M; OFF also had 2.29 M shell iterations, ON has none (F replaces them).
  ON adds 1.21 M build steps. Total sun work 11.4 M -> 5.4 M steps (-52 %).
  Near legs ON: forest 3.8 k/frame (24 steps/leg, 0.1 % capped); jungle 21.5 k (98.8 % capped -> cache answer); cliff1 9.0 k (88.9 % capped).
- Est. build cost: 1.21 M steps x 5.9 ms/M (8.18's divergent-ray rate) = <= 7 ms, est. Coherent lines are likely cheaper (~3-4 ms, guess).
  The timed answer comes from the budget check.
- Tests: own 23/23. Fast suite **PASS 1131 FAIL 0 SKIP 24** (`Logs/overnight/256/fast.out`; 260 had 1120).
- Memory (rule 11): cache GPU 15.12 MiB (512x512x15 R32 + keys + jobs), allocated only with ON. Process peak, no diag: 2,556.8 / 2,564.1 MB.
  260 (OFF only) had 2,564.2, so ~+0. Run with diag: 2,609.5 (capture-only readback + twin ~30 MB).
  GPU body pool refused 0 at walk_near / cliff1 / forest_eye. jungle_eye refused 2,592; it refused 2,283-4,059 in earlier cache-free runs,
  and the cache takes no bodies. CPU pool peak 497,637, 0 `[valve]`.
- Pass card (P2): CSSunCacheBuild, fixed size, every frame, ~20-25 k lines x 20-76 DDA steps through the tier-0 mirror (F: ShellMarch);
  lookup = 4-8 texel taps + 1 capped ray per pixel at render rows; +15.1 MiB GPU. Step: sun (AMENDMENT_8_17); it replaces part of that step's
  share. Arm `suncache_off`. Slice (rule 14): tier A sun slice, est. -30 ms at forest_eye 16 deg if steps convert at par (guess); 0 MB of the
  3,000 MB cap beyond 15 MiB GPU.
## Images (not committed; supervisor archives) -- Screenshots/256/sheets/
- `forest_eye_off_on_diff.png`: rows 16 deg / noon; panels OFF | ON | |diff| x4. Noon ON now has the crown shadows on the ground as OFF does.
  The diff panel is faint speckle on leaves plus a few shadow-edge faces.
- `dapples_off_on_diff.png`: floor < 10 m, 50 deg. The dapples stay sharp in ON. The diff panel's bright band along the big shadow's edge is
  the harder edge (the owner question). `dapples_edge_crop.png`: OFF (left) | ON (right), the shadow edge at full res, x3.
- `others_off_on_diff.png`: walk_near 16 deg (identical), jungle_eye noon, cliff1 30 deg. `cliff1_off_on_after_frefresh.png`: cliff1 OFF | ON
  after the F fix: the ground under the cliff is shaded in both. `edit_demo.png`: before | +1, then +8 OFF | ON.
## Next
- Owner: (a) or (b) above. Then the budget check (HEAVY) and the timed ABBA in 8.18 (forest 16 deg sun step <= 16 ms -> default-ON proposal).
## For the doc
- No tree shadows at noon with the cache ON -> fixed: leaks at cliff1 40 -> 0; ON-brighter pixels at forest noon 13.4 % -> 0.74 %, dapples
  45 % -> 2.45 %, cliff1 18.5 % -> 0.10 % (`Screenshots/256/costsplit.txt`, `costsplit_fcheck.txt`).
- Sun work at forest_eye 16 deg, OFF -> ON: 11.4 M -> 5.4 M steps/frame incl. 1.21 M build steps; rays 150 k -> 310 k (one per pixel).
- Build: ~20-25 k lines/frame, 1.1-1.4 M steps/frame with the clock running; est. <= 7 ms.
- Memory: +15.1 MiB GPU, process peak ~unchanged (2,557-2,564 MB vs 2,564), refusals unchanged.
- Images: `sheets/forest_eye_off_on_diff.png` (OFF | ON | diff at 16 deg and noon: the crown shadows match after the fix);
  `sheets/dapples_off_on_diff.png` (floor dapples sharp in both; the diff band at the shadow edge is the open question).
