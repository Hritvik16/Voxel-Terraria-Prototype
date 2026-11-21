# 254-perf-fsr3-jitter-arm: DONE -- FSR 3's sub-pixel jitter costs ~58 ms at forest_eye 16 deg (decision ROW 1: make the temporal reuse jitter-proof)

## What changed
- `Assets/Game/PlaygroundCapture.CostSplit.cs`: ONE capture-only cost arm `fsr3_j0` (`CostApply`: `RaymarchFeature.Fsr3ZeroJitter = arm == "fsr3_j0"`,
  so FULL and every other arm reset it to play's jittered FSR 3) + a header line. No product behaviour change. Commit `f1bded0`.
- Driver `Screenshots/254/drive.sh` (238's, one launch), report `Screenshots/254/report.md`, report copy `Screenshots/254/costsplit.txt`,
  `TASKS.md` Task 254 paragraph. Commit: see `git log` (the "254: report" commit after `f1bded0`).

## Evidence
- Fast suite **PASS 1133 FAIL 0 SKIP 25** (`Logs/overnight/254/tests_fast.out`), run once before the commit.
- WARM STEADY STATE: warm-up `MODE=stream MOTION=walk ./run-tg2world.sh` 11:19-11:23 (`Logs/tg2world_20261121_111900.txt`, discarded); launch
  11:23-12:07 straight after (`Logs/costsplit_2026-11-21_112423.txt`). Play's player (DEV_KERNELS=0), 238's flags, `-costarms fsr3_j0,ups_none,reuse16`.
- Owner idle: 0 input events in every run (hididle 6,230 -> 8,857 s; `Logs/overnight/254/idlewatch.txt`), so no arm was rerun. AC power, no hold.
- forest_eye 16 deg, 432 rows, p50: FULL **155.6** (4 runs, range 5.9) | `fsr3_j0` **97.6** (saved **+58.5**, noise 4.3) | `ups_none` **91.1**
  (+63.5, 1.4) | `reuse16` **147.9** (+5.9, 3.0). Jitter = 58.5 of `ups_none`'s 63.5; the rest (~5) is the FSR 3 pass (146: 5.6).
- FULL is ~18 ms above 238's 138 at the same pose/flags (later code, e.g. 253's prop/tree work); savings are vs bracketing FULLs of this launch.
- Stills looked at: `Screenshots/254/forest_eye_full_clean.jpg` vs `Screenshots/254/forest_eye_fsr3_j0_clean.jpg`: same frame (pines, meadow,
  mountain, sun shadows under the trees); j0 has slightly harder, stair-stepped leaf/trunk edges, no shadow or colour change.

## Memory (rule 11) / pass card (rule 12) / slice (rule 14)
- Capture-only arm, allocates nothing, adds no pass. Launch ledger: process peak 2,521.1 MB; GPU body pool peak 245,704 / 254,400, refused 0;
  CPU brick pool peak 496,183 (valve 484,500), 0 `[valve]` lines. No OFF launch needed (nothing in play changed). HEAVY: no. Slice: n/a.

## Unfinished / next
- **Decision row 1 applies** (the task file's table): next is a DESIGN task "make the temporal reuse jitter-proof (key on the un-jittered
  pixel / reproject)", which the owner approves first -- not queued (design work). Up to ~58 ms at forest_eye 16 deg is at stake.
- Not yet known: WHICH history the jitter breaks. Prime suspect the keyed temporal sun reuse (`reuse16` saving only 5.9 fits); sky fill's
  4x4 history is the other candidate. The design task should open with one launch `-costarms fsr3_j0,sun_off,skyfill0` (plus a combined
  j0 + sun_off arm if cheap) to name the history before building the fix.

## For the doc
Task 254: is FSR 3's per-frame jitter the 59 ms mystery at forest_eye (sun 16 deg)? **Yes, almost all of it.** Warm, one launch, owner idle.

| arm (forest_eye, 16 deg, 432 rows) | p50 ms | saved vs FULL |
|---|---|---|
| FULL (play's frame) | 155.6 | -- |
| `fsr3_j0` (FSR 3 kept, jitter OFF) | 97.6 | **+58.5** |
| `ups_none` (no FSR 3 at all) | 91.1 | +63.5 |
| `reuse16` (sun reuse 1 in 16) | 147.9 | +5.9 |

Chosen row: **1** -- the jitter defeats a temporal history (most likely the sun reuse). Next: an owner-approved design to make it jitter-proof.
Report: `Screenshots/254/report.md`; log `Logs/costsplit_2026-11-21_112423.txt`.
- `Screenshots/254/forest_eye_fsr3_j0_clean.jpg` -- forest_eye with jitter OFF: the same frame as FULL; look at the leaf edges against the sky (top
  centre) -- slightly harder and more stair-stepped, which is the shimmer the jitter exists to smooth.
- `Screenshots/254/forest_eye_full_clean.jpg` -- the same pose, play's FULL frame, for the flip comparison.
