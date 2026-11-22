# 261-perf-rebaseline-median
Model: opus
Approval: SUPERVISOR 2026-11-21 ("going ahead unless you object", G-258 (C)): 255 and 258 (both clean) show one launch per pose is not enough:
jungle_eye noon 61.2 / 75.5 / 79.9, forest_eye FULL moved +27 ms between 255 and 258 with the same play code. Nothing ON in play changed since the
2026-11-18 baseline except 170/242 (night). `main` stays as merged (no rollback).
NEEDS AN IDLE MAC (release with `tools/overnight/release-when-idle.sh later/261-perf-rebaseline-median.md 45` on the current tip (256 is OFF by default and blocked on an owner look question; the baseline is for play as it is), so the
baseline includes R1 and the sun cache's OFF twin). Performance task (rule 10 allows timing).

## Do
1. `tools/overnight/run-budget-check.sh` three times back to back (warm-up once, discarded), WARM STEADY STATE, 0 owner input per launch (else rerun it).
2. Per pose and step take the MEDIAN of the 3 launches and report the spread (max - min). A pose whose spread > its tolerance gets tolerance = spread
   (data-derived, not tuned). Write the proposal as a table (old baseline, median, spread, new tolerance).
3. Apply with `--rebaseline "supervisor 2026-11-21, G-258 (C)"` only if it accepts; set BUDGET_COUNT 0.
## Outcomes written BEFORE running
- Medians within old tolerances -> rebaseline, done. Medians above old baseline by > tol on jungle/night -> rebaseline AND list the pose in the doc as
  "real cost", no rollback (the owner decides rollback only on request).
- Any launch NOT CLEAN -> rerun that launch once; second time -> report, stop.
## Rules
Commit the report and PERF_BUDGET.json by path. `## For the doc`: table above, memory (rule 11), one still (jungle_eye noon).
