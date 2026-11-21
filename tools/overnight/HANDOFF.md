# 255-perf-budget-check-after-merge: DONE -- BUDGET NOT CLEAN (forest_eye dirty twice: owner input); the CLEAN launches still hold FAIL rows (jungle_eye noon, night sky fill)

## What changed
- No code. Commit `fb02a4f`. Committed the check's text output: `Logs/budget/2026-11-21_120922/` (check.txt = the table, costsplit_*.txt, input_*.txt, idlewatch).
- `BUDGET_COUNT` untouched by the script (NOT CLEAN sets nothing): still 2.

## Evidence (warm steady state: warm-up `Logs/tg2world_20261121_121039.txt`, discarded; launches back to back 12:15-15:06; AC power, no hold)
- Full check, no `--rebaseline`, 177 min. Clean: walk, jungle_rerun, night. DIRTY: forest (22 input counts on forest_eye) and forest_rerun (4) ->
  NOT CLEAN. jungle's first launch was dirty too (4); its rerun was clean and is the one in the table.
- Pose table, p50 ms (worst first), vs `PERF_BUDGET.json` (2026-11-18 baseline):
  | pose | FULL p50 (delta) | p95 (delta) | sun | sky fill | flood | status |
  |---|---|---|---|---|---|---|
  | forest_eye_16 (DIRTY) | 132.1 (-3.3) | 217.2 (+19.0 FAIL) | 62.1 (+7.4 WARN) | 17.2 (-8.3) | 0 | not trusted |
  | jungle_eye_noon | 75.5 (+5.5 FAIL, tol 5) | 119.4 (+19.5 FAIL) | 19.9 (+4.4 FAIL) | 0.8 | 0 | FAIL |
  | torch_camp_night | 45.1 (-7.6 PASS) | 78.3 (+1.8) | -0.1 | 5.7 (+4.8 FAIL) | 7.8 (-0.6 PASS) | FAIL (sky fill) |
  | walk_near_16 | 41.3 (+5.9 WARN, noise 28.8) | 100.3 (+13.4 WARN) | 11.5 (-1.4) | 1.9 (+2.4 WARN) | 0 | WARN (shells 11.5, +4.5) |
- The task's suspects 170/242 (torch flood) are CLEARED: night flood step 7.8 (-0.6), night FULL 45.1 (-7.6 better), memory peak -62.6 MB.
- jungle FAIL is weak evidence: the dirty first jungle launch (4 input counts, same build, 30 min earlier) read FULL 61.2 / sun 12.9, i.e.
  BELOW baseline; the rerun read 75.5 / 19.9. A 14 ms launch-to-launch spread at one pose is larger than the 5 ms tolerance (streaming
  deficit 929 at that pose; the rerun ran ~2.5 h into continuous launches). Per-run noise inside each launch was small (range 2.5 / 2.9).
- night sky fill +4.8 is tight (noise 0.2) but is measured against the point-light FULL (59.9 vs skyfill0 54.1); play's flood path FULL improved.
- Memory (rule 11), same launches: process peak 2,558.5 MB (baseline 2,621.1; hard 3,000 PASS); GPU body pool peak 254,399 / 254,400;
  refusals walk 0 / forest 0 / jungle 3,938 / night 0 (baseline max 4,472); CPU brick pool peak 494,353 (valve 484,500).
- Still looked at: `Screenshots/255/torch_camp_tf_on_clean.jpg` -- night mountain path, ~10 torches lit with warm pools on the slope, distant
  valley dark blue, no holes or floating geometry.

## Unfinished / next (supervisor)
- Task outcome table says NOT CLEAN -> supervisor re-gates. NOTE: re-gating forest alone CANNOT reach PASS -- clean launches carry FAIL rows.
  Recommend: one full re-run of the check at a verified idle time (all four launches). If jungle_eye noon and night sky fill FAIL again, that is
  the FAIL branch (owner: fix forward vs roll `main` back to 412e04e); if jungle comes back near 61-70, it was launch spread.
- Not a rule-13 counter change (NOT CLEAN).

## For the doc
Task 255: budget check after the engine-phase merge. **Verdict: NOT CLEAN** (owner input during forest_eye, both tries). Torch flood (170/242): no regression.

| pose (worst first) | FULL p50 ms (vs baseline) | moved |
|---|---|---|
| forest_eye 16 deg (input, not trusted) | 132.1 (-3.3) | p95 +19.0, sun +7.4 |
| jungle_eye noon | 75.5 (+5.5, FAIL) | sun +4.4; first (dirty) launch read 61.2 |
| torch_camp night | 45.1 (-7.6, better) | sky fill +4.8 (vs point lights); flood -0.6 |
| walk_near 16 deg | 41.3 (+5.9, WARN, noisy) | shells +4.5 |

Memory peak 2,558.5 MB (-62.6 vs baseline, under 3,000); GPU refusals max 3,938 (-534). Report: `Logs/budget/2026-11-21_120922/check.txt`.
- `Screenshots/255/torch_camp_tf_on_clean.jpg` -- torch_camp at night with play's torch flood: look at the warm light pools on the slope
  around each torch (left half and bottom centre); this pose is the one the merged torch changes could have slowed, and it got faster.
