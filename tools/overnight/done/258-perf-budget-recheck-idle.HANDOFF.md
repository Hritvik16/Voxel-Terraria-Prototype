STOP_FOR_OWNER: the budget re-check is CLEAN (0 owner input in all 4 launches) and reads **BUDGET FAIL** again. jungle_eye noon FULL
fails a second time (75.5 -> 79.9 ms, baseline 70.0, tol 5). Per 258's pre-written outcome, it counts as real. `main` stays as merged.
**You decide:** (A) fix forward, or (B) roll `main` back to `412e04e`. Before you choose, please read "Is it code?" below. Since the
baseline (2026-11-18), nothing that is ON by default in day play has changed. The same code also moved forest_eye by +27 ms between
255 and 258. My recommendation is (C): accept that one launch is not enough for these poses. Re-baseline from 2-3 clean launches, or
widen tolerance to the measured spread. Then go after the real cost, which is already known: the FSR 3 jitter breaking the sun and
sky histories (257, R1).

# 258-perf-budget-recheck-idle: BUDGET FAIL (clean). Table `Logs/budget/2026-11-21_182743/check.txt` (101 min, 18:27-20:09)
## What ran
- `tools/overnight/run-budget-check.sh` (full, no rebaseline). Play build, warm-up `Logs/tg2world_20261121_182901.txt` (discarded), then
  walk / forest / jungle / night back to back. WARM STEADY STATE. `input_*.txt` were all empty (0 events), with no rerun and no pause.
- Play code since 255 (`git log fb02a4f..HEAD -- Assets/`): only 2d5fae3 (257). Its counters sit in `VE_SHELL_DIAG` *Diag kernels.
  In play kernels `rsHist` is always 0, so the 6 `InterlockedAdd` ifs fold away; `hk` was only hoisted. 56f0be9 changed tests only.
## Table, p50 ms (255 clean -> 258 clean; baseline PERF_BUDGET.json 2026-11-18), worst first
| row | 255 | 258 | base | 258 status |
|---|---|---|---|---|
| forest_eye_16 FULL p50 | 132.1 | 159.3 | 135.4 | WARN +23.9 (noisy, noise 9.5) |
| forest_eye_16 sun | 62.1 | 65.6 | 54.7 | **FAIL +10.9** (tol 8.2) |
| forest_eye_16 FULL p95 | 217.2 | 201.5 | 198.2 | PASS (255: FAIL) |
| forest_eye_16 sky fill | 17.2 | 26.9 | 25.5 | PASS |
| jungle_eye_noon FULL p50 | 75.5 | 79.9 | 70.0 | **FAIL +9.9** (255 dirty: 61.2) |
| jungle_eye_noon FULL p95 | 119.4 | 108.8 | 99.9 | WARN +8.9 |
| jungle_eye_noon sun | 19.9 | 17.4 | 15.5 | WARN +1.9 (255: FAIL) |
| torch_camp_night FULL p50 | 45.1 | 57.7 | 52.7 | WARN +5.0 |
| torch_camp_night FULL p95 | 78.3 | 89.4 | 76.5 | **FAIL +12.9** (new) |
| torch_camp_night sky fill | 5.7 | 4.7 | 0.9 | WARN +3.8 (noisy 17.3; 255: FAIL) |
| torch_camp_night flood | 7.8 | 9.5 | 8.4 | PASS |
| walk_near_16 FULL p50 | 41.3 | 38.3 | 35.4 | WARN (noisy 17.0); shells 11.5 -> 7.8 PASS |
| forest_eye_noon (control) | 94.8 | 113.6 | 99.2 | info |
| walk_near_noon (control) | 44.1 | 33.5 | 34.1 | info |
- Streaming deficit: forest 576, jungle 938 (255: 929), walk 0, night 0. jungle and forest time under an unfinished load by design.
## Is it code? (no bisect, names only, per the task)
- Between 255 and 258, no play code changed, yet forest FULL moved +27.2, forest noon control +18.8, night p50 +12.6 and jungle +4.4.
  Across three launches (61.2 / 75.5 / 79.9) jungle spreads 19 ms. Launch-to-launch spread is larger than every tolerance (5-8 ms).
- jungle FULL p50 (all steps). Since 412e04e^ the rendering/streaming changes in play are 193/194a (sky fill 2), 197, 201/201a, 205/215
  (dashfix), 207, 208, 209b, 216/218b (view eviction), 218, 225, 226, 227, 229. **Since the 2026-11-18 baseline (92bacb1), none are
  default-ON for day play.** 243/245/250/253 are DEFAULT OFF, 244/248/257 are capture-only, 249/251 are a CPU twin only.
- forest sun step: 227/232 (sky fill/sun records), 228 (`-sunfar`, off), 251 (twin only). Nothing ON since the baseline.
- night FULL p95 / sky fill: 170 + 242 (torch flood trim + scatter upload, ON since 11-19). These are the only play changes since the baseline.
## Memory (rule 11, same launches)
- Process peak 2,579.1 MB (walk 2,554.8 / forest 2,562.8 / jungle 2,542.6 / night 2,579.1), down from 2,621.1 at baseline. Under 3,000.
- GPU body pool peak 254,400/254,400. Refusals: jungle 4,059 (baseline 4,472), 0 elsewhere, 0 at walk_near. CPU pool peak 495,468 (valve 484,500).
## Unfinished / next
- BUDGET_COUNT left at 2 (FAIL does not reset it). PERF_BUDGET.json is untouched. I added no follow-up task: what comes next is your call.
- If (C): a rebaseline task that takes the median of 2-3 clean launches per pose, then 257's R1 (approve it in its own HANDOFF).

## For the doc
**Verdict: BUDGET FAIL, clean** (0 owner input in all 4 launches). The same rows went red as in 255, but no code ON in play changed since the baseline.
- jungle_eye noon FULL p50: 255 75.5 -> 258 **79.9 ms** (baseline 70.0, tol 5) FAIL. 255's dirty launch read 61.2.
- forest_eye 16 deg FULL p50: 132.1 -> **159.3 ms** (baseline 135.4). The code was the same, so this is a 27 ms launch spread. Its sun step reads 62.1 -> 65.6 (FAIL +10.9).
- torch_camp night FULL p95: 78.3 -> **89.4 ms** (baseline 76.5) FAIL. Sky fill 5.7 -> 4.7 (WARN, noisy).
- walk_near 16 deg FULL p50: 41.3 -> 38.3 ms (WARN, noisy). Shells 11.5 -> 7.8 PASS.
- Memory peak: 2,579 MB (baseline 2,621). Jungle GPU refusals 4,059 (baseline 4,472).
- Table: `Logs/budget/2026-11-21_182743/check.txt` (committed). 255's table: `Logs/budget/2026-11-21_120922/check.txt`.
- Image: `Screenshots/235/jungle_jungle_eye_full_clean.png`. This is the jungle_eye noon pose (eye 5772.8, 530.4, 5001.2), from the 235 baseline,
  because the budget check takes no stills. Look at the dozens of tall trunks with canopies 20-40 m up across the whole frame: that depth of
  trees is why this pose costs 70-80 ms. Nothing is broken or in rock.
