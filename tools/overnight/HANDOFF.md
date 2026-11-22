# 261-perf-rebaseline-median: DONE -- PERF_BUDGET.json rebaselined on the MEDIAN of 3 warm checks; BUDGET_COUNT 0. Commit `d3ba315`.
(256 is still STOP_FOR_OWNER: its question is unchanged, see 256's TASKS.md paragraph. The sun cache is OFF in play and in this baseline.)

## What changed
- `tools/overnight/budget_median.py` (new): reads N `run-budget-check.sh` folders and takes per pose x number the median and the spread (max - min).
  It prints the PROPOSAL table. `--rebaseline` writes the median as `baseline` (old one kept in `previous_baselines[0]`) and adds `tolerance_by_pose`.
- `tools/overnight/budget_compare.py`: `compare()` uses max(global tolerance, `tolerance_by_pose` floor) per pose row. Nothing else changed.
- PERF_BUDGET.json: median baseline (2026-11-22), floors where spread > the old tolerance (worst-case rows only): walk_near_16 shells 3.6,
  jungle_eye_noon FULL p50 5.3 + sky fill 5.3, torch_camp_night sky fill 4.3 ms. Memory and refusal tolerances are unchanged (global).
- TASKS.md paragraph. No Unity code changed, so no EditMode run (same tip as 256's fast suite: PASS 1131 FAIL 0 SKIP 24).

## Evidence (WARM STEADY STATE; warm-up `Logs/tg2world_20261122_024509.txt`, discarded)
Run 1 `Logs/budget/2026-11-22_024304` (build + warm-up), run 2 `_042342`, run 3 `_055748`. Runs 2 and 3 used SKIP_BUILD=1 SKIPWARM=1 straight
after run 1. Every launch was clean except run 3's jungle: owner input during jungle_eye (18 moments) and an owner pause. It reran once and was CLEAN.
That rerun started after the owner's 47-min pause (07:21-08:08), so the chip had cooled. Its FULL 58.7 ms is the lowest of the three, but the median (60.1) does not use it.
Report: `Logs/overnight/261/median_proposal.txt` (the table plus budget_compare's rows on the median vs the old baseline).

| pose (worst) | number | old base | runs | median | spread | old tol | new tol |
|---|---|---|---|---|---|---|---|
| walk_near_16 | FULL p50 | 35.4 | 32.1/32.0/32.5 | 32.1 | 0.5 | 5.0 | - |
| walk_near_16 | shells | 7.0 | 10.5/9.5/6.9 | 9.5 | 3.6 | 3.0 | 3.6 |
| forest_eye_16 | FULL p50 | 135.4 | 123.5/124.0/125.3 | 124.0 | 1.8 | 6.8 | - |
| forest_eye_16 | sun / sky fill | 54.7 / 25.5 | 57.8,57.8,57.2 / 16.6,18.6,19.9 | 57.8 / 18.6 | 0.6 / 3.3 | 8.2 / 3.8 | - |
| jungle_eye_noon | FULL p50 | 70.0 | 60.1/64.0/58.7 | 60.1 | 5.3 | 5.0 | 5.3 |
| jungle_eye_noon | sky fill | -0.8 | 3.1/-2.2/0.7 | 0.7 | 5.3 | 3.0 | 5.3 |
| torch_camp_night | FULL p50 (tf_on) | 52.7 | 45.6/43.3/46.5 | 45.6 | 3.2 | 5.0 | - |
| torch_camp_night | sky fill | 0.9 | 7.0/2.7/4.6 | 4.6 | 4.3 | 3.0 | 4.3 |
| torch_camp_night | flood | 8.4 | 8.4/7.1/7.4 | 7.4 | 1.3 | 3.0 | - |
Median verdict vs the old baseline: WARN, nothing over a hard limit. Real cost (rule: list, no rollback): **torch_camp_night sky fill +3.7 ms**
(over tol 3.0, but within its own 4.3 ms spread, so borderline). Everything else is within tolerance or better: all four worst FULL p50s are lower than on 2026-11-18.
The 2026-11-21 checks (255/258) were 6-35 ms higher with the same play code. They ran in the daytime; these ran at 03:00-08:50 (cause not isolated).

## Open (supervisor / owner)
- **Memory rows are noisier than their tolerances**: GPU refusals (jungle) 4,073/4,498/3,830 = spread 668 vs tol ~407; process peak
  2,653.7/2,512.9/2,553.9 MB = spread 141 vs tol 50 (night alone 2,383-2,654). Run 2's own logs FAIL against the new median on refusals only.
  The task scoped the spread rule to poses, so these tolerances are unchanged. Widening the 50 MB (rule 11's default) needs the owner's call.
- HEAVY: none (no drawing change).

## For the doc
- FULL p50, worst-case poses, old baseline -> median of 3 (ms): walk_near_16 35.4 -> 32.1; forest_eye_16 135.4 -> 124.0;
  jungle_eye_noon 70.0 -> 60.1 (spread 5.3); torch_camp_night 52.7 -> 45.6. Source: `Logs/overnight/261/median_proposal.txt`.
- Real cost listed: torch_camp_night sky fill 0.9 -> 4.6 ms (+3.7, its spread 4.3).
- Memory (rule 11), medians: process peak 2,621.1 -> 2,553.9 MB (spread 141); GPU body pool peak 254,400 (cap, jungle);
  refusals max 4,472 -> 4,073 (spread 668), 0 at walk_near; CPU pool peak 496,310, valve 484,500 (no change).
- Still: `Screenshots/261/jungle_eye_full_clean.png`. jungle_eye at noon, FULL play arm, run 1. Tall trunks under a dense canopy, sun dapples
  on the grass floor, sky through the gaps. No holes or floating pieces.
