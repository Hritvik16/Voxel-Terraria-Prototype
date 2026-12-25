# 269b-perf-budget-rebaseline-suncache
Model: sonnet
Requires: 269-suncache-default-on
Approval: OWNER 2026-11-26, Q-264 (a) includes "then a budget --rebaseline run, because every sun / sky-fill number moves".
NEEDS AN IDLE MAC (released by `release-when-idle.sh ... 45`). Performance task.
## Do
`tools/overnight/run-budget-check.sh --rebaseline` the 261 way (warm-up discarded, median of 3 warm checks), now with play's sun cache ON.
Report every pose's p50 / p95 / over-33 % and memory rows old -> new; flag any pose that got slower.
## Outcomes written BEFORE running
- forest_eye and walk_near faster or equal, memory inside tolerance -> accept the new baseline, commit PERF_BUDGET.json.
- Any pose slower beyond its tolerance, or refusals up at walk_near -> do NOT rebaseline; STOP_FOR_OWNER with the table.
## For the doc
The old -> new table (newest first), the verdict.
