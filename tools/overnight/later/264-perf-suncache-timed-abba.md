# 264-perf-suncache-timed-abba
Model: opus
Requires: 262-jitter-proof-reuse-r3
Approval: OWNER 2026-11-22, Q-256 answer (a): accept the harder near-shadow edges as 8.18 specifies; then the timed ABBA (8.18 sec. 6, "the one timed check").
NEEDS AN IDLE MAC: release with `tools/overnight/release-when-idle.sh later/264-perf-suncache-timed-abba.md 45` after 262 is done. Performance task.

## Do
1. One warm-up launch (discarded), then ABBA cost split `-suncache 0 / 1` at forest_eye 16 deg + noon, walk_near 16 deg, jungle_eye noon, torch_camp night, 432 rows, play flags.
   Report the sun step, the sky-fill step, frame p50 / p95, the cache's build cost, `[hist]` and the memory rows (rule 11; cache 15.1 MiB).
2. Also widen the memory tolerances in PERF_BUDGET.json to the measured launch spread via `tools/overnight/budget_median.py` (261: process peak spread 141 MB vs tol 50; refusals
   spread 668 vs ~407). Data-derived only; supervisor said "going ahead unless you object" in the doc and the owner did not object.
## Outcomes written BEFORE running
- Forest 16 deg sun step <= 16 ms and walk_near not slower than OFF -> propose default ON to the owner (pictures + the harder-edge crop beside it).
- Forest sun step stays > 25 ms -> STOP, report why (the 8.18 stop rule); the cache stays off.
- In between -> report the table; owner decides.
## Rules
Commit the report by path. `## For the doc`: the ABBA table, the verdict, the memory rows.
