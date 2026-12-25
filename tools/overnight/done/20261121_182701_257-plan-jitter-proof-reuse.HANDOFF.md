STOP_FOR_OWNER: the FSR 3 jitter breaks BOTH temporal histories, the sun reuse and sky fill. They cost +33 ms and +24 ms at forest_eye
16 deg (the whole jitter cost is ~65 ms of a 165 ms frame). Approve a fix? Plan: `PLAN_JITTER_PROOF_REUSE.md`.
- **R1 (RECOMMENDED first): a bug fix.** When a pixel looks up last frame's value, it searches the 4 pixels around where its surface
  point was. That search assumes last frame's rays went through pixel centres, but they went through the jittered positions, so it
  often picks the wrong neighbours and misses. Fix: subtract last frame's jitter first (one value per frame; 0 MB, no new pass, same
  exact values as today, so no look change). It also helps while walking, because camera motion shifts the samples the same way.
- **R3 (only if R1 leaves forest_eye below ~98 % hits):** the remaining misses take an agreeing same-plane neighbour's value for one
  frame. Their rays go to a small separate pass (the pattern tasks 227/232 already use). +1 small pass, ~256 KB. Look risk: a newly
  seen tiny face shows its neighbour's shade for one frame.
- (R2, fallback) a per-face hash cache, ~12 MB per history. (R4/R5 rejected: fewer jitter phases = jagged edges and still-camera only;
  shading from the un-jittered pixel = leaking edges.)

# 257-plan-jitter-proof-reuse: DONE (cause named by counters + 5-arm cost split; design written, not built). Commit `2d5fae3`

## What changed (capture-only; play kernels untouched)
- `Raymarch.compute`: a `[hist]` counter word per pixel (RS_HIST_* bits) into RayStats header [2..7] (spare until now), *Diag kernels only
  (inside `#ifdef VE_SHELL_DIAG`), 0 new bytes. Sun: temporal lookups / key hits. Sky fill: lookups / key / prior / traced inline. `hk` hoisted.
- `RayStatsReport.HistLine` prints them. `PlaygroundCapture.CostSplit.cs`: stacked arms `j0_sunoff`, `j0_skyfill0`. The raystats window now also
  runs on the first pass of `fsr3_j0` / `j0_*`. Test `RayStatsReportTests.HistoryCounters_TwinTheShader_AndReportRates`. TASKS.md paragraph.
- `PLAN_JITTER_PROOF_REUSE.md` (repo root), `Screenshots/257/drive.sh`, `Screenshots/257/costsplit.txt`.

## Evidence (WARM STEADY STATE; warm-up `Logs/tg2world_20261121_170642.txt` discarded; launch 17:12-18:18 `Logs/overnight/257/costsplit_A.txt`)
- Build: ALL kernels (`DEV_KERNELS=1`: the counters live only in *Diag). 254 used a play build, so compare FULL only within one launch.
- Owner input 0 in all 16 runs (`python3 -I Screenshots/238/perrun.py Logs/overnight/257/idlewatch.txt 2026-11-21_171220`).
- Arms, forest_eye p50 (FULL 164.6, 6 runs, range 11.6): fsr3_j0 101.4 (+64.8), sun_off 96.7 (+66.2), skyfill0 141.1 (+18.2),
  j0_sunoff 68.5 (+93.2), j0_skyfill0 106.9 (+57.5). Sun cost: 66.2 with jitter vs 32.9 without (+33.3). Sky fill 2 vs the vertical probe:
  +18.2 with jitter vs -5.5 without (+23.7). Together that is 57.0 of 64.8; the rest is inside the stacked arms' noise (9.7).
- Hit counters (32-frame window, static pose): sun key 66.6 % FULL / 100.0 % j0. Sky key/prior/inline 75.1/15.2/9.7 % (26.5 k orphan
  rays/frame) vs 100/0/0. walk_near FULL 99.8 % on both (a big near wall: the faces are many pixels wide).
- Rays/frame FULL -> j0: sun 154.9 k -> 103.8 k, sky 44.4 k -> 17.9 k. Steps differ by only 4.6 M of ~34 M: the ms come from the SIMD lockstep
  wait (a group traces if any lane misses), not from the ray count. By band, jitter's extra rays: 0-10 m +9 % sun / +12 % sky; 40-82 m x3 / x4.
- Decision table: neither history alone explains >= 40 ms (row 3). The counters are the per-kernel split row 3 asks for, and they name
  BOTH. One fix site pattern covers both, because they share the probe code.
- Stills: `Screenshots/257/stills/forest_eye_full_clean.png`: the forest_eye pose (trunks 5-40 m, canopy beyond). Nothing broken, not in rock.
- Fast suite PASS 1116 FAIL 0 SKIP 24 (`Logs/overnight/257/fast.out`); filter run 8/8 (`filter.out`).
- Memory (rule 11, capture-only change): process peak 2,639.8 MB (all-kernels build; 254's play build was 2,521.1, not comparable).
  GPU body pool peak 245,704 / 254,400, refused 0. CPU pool peak 495,391 (valve 484,500), 0 `[valve]` lines. Play builds are unchanged.
- Slice (rule 14): no drawing changed. R1 would take nothing; R3 adds one small dispatch to the sun / sky steps' own share.

## For task 256 (sun cache) and 252b
- The near zone (<= 12.8 m; a voxel >= ~3 render px) is not the broken part: +9 % misses in 0-10 m, walk_near 99.8 %. 256 need not wait for R1.
  It should print `[hist]` for its near zone.
- 252b assumed working reuse. At forest_eye 16 deg the sun costs 66.2 ms today but 32.9 with working reuse. The cache's guess (~9-18 ms)
  saves ~48-57 ms vs today, but only ~15-24 ms after R1/R3. Sky fill's 23.7 ms is not touched by the cache.

## Next
Owner approves R1 -> a build task: `-reusejit 0|1` + capture arm `reusejit_off`, `[hist]` FULL vs j0 vs R1, one cost split. R3 only if hits < ~98 %.

## For the doc
- Sun reuse key hits at forest_eye: 66.6 % with FSR 3 jitter vs 100 % without. Sky fill: 75.1 % key + 9.7 % traced inline (26.5 k rays/frame) vs 100 %.
- forest_eye 16 deg p50: FULL 164.6 ms -> no jitter 101.4 (+64.8); sun 66.2 ms with jitter vs 32.9 without (+33.3); sky fill +23.7 ms from jitter.
- Cause: the history search assumes last frame's rays went through pixel centres. Subtracting last frame's jitter (R1) is a 0-byte fix.
- Chosen design row: R1 first, R3 if needed (owner to approve). (`PLAN_JITTER_PROOF_REUSE.md`, `Logs/overnight/257/costsplit_A.txt`)
- No image: nothing visible changed. `Screenshots/257/stills/forest_eye_full_clean.png` = the measured pose (trunks 5-40 m, canopy beyond).
