STOP_FOR_OWNER (pre-written outcome row 2: hits < ~98 %). R1 is built and correct, but it fixes only a small share. forest_eye sun
hits went 66.9 -> 68.6 % and the ms did not move. Most misses are NOT a wrong search window. They are faces smaller than a pixel
(foliage, ground seen at a grazing angle, 10 m+): no previous sample landed on them, so no window can find them.
**Question for the owner:** build R3? In R3 a miss takes an agreeing same-plane neighbour's value for one frame, and its ray moves to a
small separate pass (+1 dispatch, ~256 KB). Look risk: a newly seen sub-pixel face shows its neighbour's shade for one frame (FSR
accumulation hides most of it). The alternative is to drop R3 and let the sun cache (256 / 8.18) carry the sun cost. As instructed,
I did NOT build R3. R1 stays ON: it is exact (no look change) and lifts walk_near to 100 %.

# 260-jitter-proof-reuse-r1: DONE (R1 built, default ON; outcome row 2 -> owner). Commit `d14063b`
## What changed
- `Raymarch.compute`: `float2 _HistPrevJitter` (the jitter of the frame that wrote the history, render px), subtracted from `ppf`
  in all 3 probes: SunHistFetch, SkyHistFetch, task 56's reuse block. With 0, every lookup is bit-identical to the old one.
- `RaymarchFeature.cs`: `ReuseJit` (`-reusejit 0|1`, default 1). `_histJitLast` = this frame's `LastTaaJitter`, or 0 on a frame
  without TAA/upscaler. It is bound next to `_PrevViewProj`. `SunLowReference.HistPpf/HistPrevJitter` hold the CPU twin.
- `PlaygroundCapture.CostSplit.cs`: capture arm `reusejit_off`, which gets a `-raystats` window. Test `HistJitterReuseTests` (4 tests).
  TASKS.md paragraph. Driver `Screenshots/260/drive.sh`. Report copy `Screenshots/260/costsplit.txt`.
## Evidence (WARM STEADY STATE: warm-up `Logs/tg2world_20261121_205333.txt` discarded; launch 20:59-21:39 `Logs/overnight/260/costsplit_A.txt`)
- Owner input 0 in all 8 runs (`perrun.py` on `Logs/overnight/260/idlewatch.txt`). This was an all-kernels build (the counters live in *Diag), as in 257.
- Hits, forest_eye 16 deg. Sun key: FULL (R1) **68.6 %**, reusejit_off 66.9 / 66.6 %, j0 100 %. Sky key/prior/inline: R1 **77.4/14.3/8.3 %**
  (22.7 k orphans/frame), off 75.5/15.1/9.5 % (26.0 k), j0 100/0/0. walk_near: R1 100.0 %, off 99.8 %, j0 100 %.
- Extra sun rays vs j0, by band (0-10 / 10-40 / 40-82 / 82+ m), off -> R1: 1.5k->0.6k, 20.0k->17.4k, 16.2k->15.8k, 12.7k->12.7k
  (total 50.5k -> 46.6k, -8 %). Sky: 0.5k->0.2k, 8.9k->6.6k, 6.9k->6.2k, 9.7k->9.7k (26.0k -> 22.7k, -12 %).
  **Which pixels still miss:** 10-40 m (87 % of that band's misses remain; 23 % of the screen there is leaf) and everything beyond 40 m.
  These are sub-pixel faces and foliage depth gaps, where the jittered ray hits a different voxel than any of last frame's samples.
- Cost split p50 ms, forest_eye: FULL 148.6 (3 runs 158.5/142.6/146.1, range 15.9), reusejit_off 150.6 (148.0/152.0), fsr3_j0 97.5.
  R1 saved -0.1 ms vs its bracketing FULLs, inside noise. That is row 3 too: a few hits more, no ms. The SIMD lockstep wait stays,
  because almost every group still has a missing lane.
- Still-camera identity: with jitter 0 the shader subtracts exactly (0, 0), so the result is identical by construction (pinned by
  `ZeroJitter_NewLookupIsTheOldOne`). The j0 windows read 100.0 % as before. No separate pixel diff was taken.
- Tests: filter 25/25. Synthetic sweep, faces 0.6-3 px: old 90.1 % -> new 92.0 %; the nearest sample is always found and never worse.
  Fast suite **PASS 1120 FAIL 0 SKIP 24** (`Logs/overnight/260/fast.out`). Before: 257's PASS 1116 at the same play code (+4 = the new tests).
- Memory (rule 11): 0 bytes by construction (one float2 uniform). Process peak 2,564.2 MB (257's all-kernels build: 2,639.8).
  GPU body pool peak 245,704/254,400, refused 0. CPU pool peak 495,814 (valve 484,500), 0 `[valve]` lines.
- Pass card (rule 12): no pass added. The 3 existing probes do one float2 subtract each. No rays or steps were added; sun and sky rays went DOWN 8 % / 12 %.
- Slice (rule 14): takes nothing. It lives inside the sun and sky-fill steps' existing shares.
- Stills looked at: `Screenshots/260/stills/forest_eye_full_clean.png` and `..._reusejit_off_clean.png`. Same forest_eye frame (trunks
  5-40 m, canopy, mountain beyond, low morning sun). I saw no difference between them, nothing broken, not in rock.
## Next
- Owner: R3 yes/no. If yes, a build task: R3 behind its own switch + arm, `[hist]` + one cost split. If no, the sun cache (256) carries the sun.
  Sky fill's ~24 ms jitter cost then has no lever left.
- No follow-up queued. BUDGET_COUNT is unchanged (no drawing change).

## For the doc
- Sun reuse key hits at forest_eye 16 deg: **66.9 % -> 68.6 %** (no jitter: 100 %). Sky fill key hits: 75.5 % -> 77.4 %. Sky rays traced
  inline: 26.0 k -> 22.7 k per frame. walk_near: 99.8 % -> 100 %.
- forest_eye p50: FULL (R1 on) **148.6 ms**, R1 off 150.6 ms, no jitter 97.5 ms. R1 saved nothing measurable (noise 15.9 ms).
- R1 fixed 63 % of the jitter misses at 0-10 m, but only 13 % at 10-40 m and ~0 beyond. The rest are faces smaller than a pixel.
- Memory: 0 bytes added; process peak 2,564 MB.
- Image: `Screenshots/260/stills/forest_eye_full_clean.png`, the forest_eye pose with R1 on (low 16 deg morning sun). Look at the trunks
  and canopy in the middle of the frame. They look the same as `forest_eye_reusejit_off_clean.png` (R1 off), because the fix changes no pixels.
