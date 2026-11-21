STOP_FOR_OWNER -- Q-252b: the 8.18 kill test landed ON the kill line. Kill 8.18, or go on to 247c? **Recommendation: (b) go to 247c.**
Forest_eye 16 deg: `suncontact - sun_off` = **16.4 ms** (13.4 in launch A, 19.5 in launch B). The kill line is 15, so by the letter this is KILL,
but only by 1.4 ms, and the two launches are 6 ms apart. `suncontactnear - sun_off` = **~27 ms**, far from the GO line of 8, so this is not a GO.
Why (b): the kill rule assumed "the cost is the kernel, not the ray length". The counters say the opposite. Sun steps fell 9.30 M -> 3.75 M per frame
(-60 %) while rays DOUBLED (154 k -> 310 k: no 1-in-4 reuse), and the sun step fell from 64-70 ms to ~16. 57 % of the remaining steps are task 80's
shell-hit ray (82 m+), and 247d replaces that. Today's forest sun step is 64-70 ms, not the 54.7 that 8.18 sec. 4 assumed. With the realistic
near zone (legs 1 in 4, only where the cache says shade), the lookup should cost ~18-20 ms. The build cost is NOT measured (8.18 guess: part of 8-16 ms).
So the cache should still save ~30-40 ms at forest 16 deg (frame ~140 -> ~100-110). That is still far from the 50 ms forest target, so F3 and the rest split are needed anyway.
(a) KILL per the table: next F3 solid crown cores + the "rest" split. (b) go: queue 247c (`-suncache 1`, OFF by default, near legs reused 1 in 4)
and make its proof include the build cost. (c) other.

# 252b-suncache-kill-timing: DONE (two capture-only cost arms + warm ABBA timing); result = at the kill line -> Q-252b

## What changed (commit e53a595 + this HANDOFF fix-up, on engine-phase)
- `Raymarch.compute`: `_SunContactArm` (0 everywhere except the two arms), `gSunCellCap` (a per-thread cap that `TraceShadowRay` reads; set only around
  the far-shading primary's sun ray, then cleared), `_SunContactTex` + inline point sampler (8 dummy taps), task 133's continuation skipped on the arms.
- `RaymarchFeature.cs`: `SunContactArm` static (no flag). A 1x1 white texture (4 B) is imported into the render graph and bound on every far-shading primary dispatch.
- `PlaygroundCapture.CostSplit.cs`: arms `suncontact` (1) / `suncontactnear` (2). Both force sun reuse 1 in 1 and `-sunres 1`. The run line prints
  `suncontact N`. `-raystats` gives each arm's first pass a counter window.
- Tests `SunContactArmTests` (4 pins). `TASKS.md` Task 252b. Text reports: `Screenshots/252b/{report.md,costsplit_A.txt,costsplit_B.txt,input_per_run.txt,drive.sh}`.
## Evidence
- Fast suite **PASS 1133 FAIL 0 SKIP 25** (`Logs/overnight/252b/tests_fast.out`). Own tests 4/4. Dev-kernel build: 0 shader errors.
  Player: "[kernels] this build has every Raymarch kernel", `CSMainFarShadeDiag` verified running.
- Warm-up `Logs/tg2world_20261121_043034.txt` (discarded). Launch A `Logs/costsplit_2026-11-21_043614.txt` (both poses, 6 arm blocks, raystats).
  Launch B `Logs/costsplit_2026-11-21_060256.txt` (forest only; it started ~2 min after A ended). Added because A's first suncontact block straddled
  a 35 ms FULL step (noise 34 ms), and that block alone decided KILL vs owner call.
- Idle: `Logs/budget/hididle` was > 7,000 s through the build, the warm-up and A (no owner input). In B, one input (~06:43) fell in run 7, a FULL run
  between the sun_off blocks. I left that run out (not quoted); no arm run was touched. ioreg's HIDIdleTime resets when the player window opens, so it
  is not usable here (as in 238).
- Drift: inside A, every arm and FULL dropped 12-35 ms part-way with no input. Shells were still filling at both poses (missing 4,134 / 1,337 at the
  start), which is the likely cause (not proven). The ABBA symmetric means cancel linear drift only, so the 6 ms spread between A and B is the honest noise.
- Stills (pass 1, `Screenshots/252b/forest_eye_4arms.png`, 2x2): top-left FULL (dark trunks, shaded ground), top-right sun_off (everything lit),
  bottom-left suncontact (nearly all lit, only contact shade in the crowns), bottom-right suncontactnear (the near trees' shadows are back). No broken frames.
## Memory (rule 11): capture-only arms in the same launch as FULL; the only new memory is the 4 B texture
- A: process peak 2,567.7 MB; GPU body pool peak 245,704, refused 0; CPU pool peak 494,478 (valve 484,500). B: 2,534.7 MB; 245,704 / 0; 495,821.
- Pass card (rule 12): no new pass. In play the arm is 0, which costs one uniform branch per traced pixel. HEAVY: no. Slice (rule 14): none (capture only).
## Next step
- Owner: Q-252b. If (b): queue 247c with the build-cost measurement and the near legs reused 1 in 4. If (a): mark 8.18 killed, and queue F3 + the rest split.
- Named, not queued (measure-only): a re-time after the shells have filled (`-shellwait` long), to remove A's drift.

## For the doc
- forest_eye 16 deg, p50 ms (warm, 432 rows): FULL ~138-143 (once settled), sun_off 70.9-73.0 (98.5 before A's step), suncontact 85.5-96.6 (110.6
  in the straddling block), suncontactnear 98.4-98.7. **suncontact - sun_off = 16.4 ms (13.4 / 19.5; kill line 15)**, **suncontactnear - sun_off ~27 ms
  (go line 8)**, today's sun step FULL - sun_off = 64-70 ms. (`Screenshots/252b/report.md`, `costsplit_A.txt`, `costsplit_B.txt`)
- walk_near 16 deg (A): FULL 44.5-48.8 -> 31.8-33.3 after the step; sun_off 32.0 / 24.2; suncontact 38.7 / 30.0; suncontactnear 43.3 / 37.5.
  suncontact - sun_off ~6, suncontactnear - sun_off ~9-11, and suncontactnear is FASTER than FULL by 2.7-5.4 ms.
- Sun ray work at forest_eye per frame: steps 9.30 M (FULL) -> 3.75 M (contact, -60 %) / 8.14 M (near); rays 154 k -> 310 k (every face, every frame).
- Decision row: KILL by the letter (16.4 > 15, inside the noise); GO not met. **Owner call: Q-252b, recommended (b) go to 247c.**
- Image: `Screenshots/252b/forest_eye_4arms.png`: the four arms at forest_eye (FULL / sun_off on top, suncontact / suncontactnear below). It shows what
  each arm drew, not a product change: nothing in play changes.
