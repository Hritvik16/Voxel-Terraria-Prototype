# 258-perf-budget-recheck-idle
Model: opus
Approval: SUPERVISOR 2026-11-21, task 255's own outcome row "NOT CLEAN (owner input) -> the supervisor re-gates it" and its HANDOFF
recommendation: forest alone cannot reach PASS (the clean launches carry FAIL rows), so re-run the WHOLE check at a verified idle time.
NEEDS AN IDLE MAC: parked in `later/`, released by `tools/overnight/release-when-idle.sh` after 45 min without input.
Performance task (rule 10 allows timing). Same check as 255 (`tools/overnight/done/*255-perf-budget-check-after-merge.md`), on today's tip.

## Context (255, `Logs/budget/2026-11-21_120922/check.txt`)
NOT CLEAN: owner input during both forest_eye launches. Clean launches still read FAIL: jungle_eye noon FULL 75.5 (+5.5, tol 5; sun +4.4),
but its dirty first launch 30 min earlier read 61.2 (launch spread 14 ms > tolerance; deficit 929 at that pose); torch_camp night sky fill +4.8
(vs the point-light FULL). walk_near WARN (shells +4.5, noisy). Torch flood 170/242 cleared.

## Outcomes written BEFORE running
- PASS -> the script sets BUDGET_COUNT 0. Nothing else.
- WARN -> name the pose/step; the supervisor queues one split task.
- FAIL on the same rows as 255 (jungle_eye noon and/or night sky fill) -> it is real: STOP_FOR_OWNER with the table; `main` stays as merged,
  owner decides fix forward vs roll back to 412e04e. Add, per FAILing row, which commit range could have moved it (git log since 412e04e^ of
  the files that row's step touches) -- names only, no bisect.
- jungle back near 61-70 -> 255's jungle row was launch spread: say so, quote both.
- NOT CLEAN again -> report; the supervisor asks the owner for a fixed idle window instead of re-gating a third time.

## Do
1. If anything landed in play since 255 (`git log fb02a4f..HEAD -- Assets/`): list it. Then `tools/overnight/run-budget-check.sh` (full, no
   `--rebaseline`; it builds, warms up, runs the four launches, holds the unity lock).
2. Report the table, the verdict, per-pose deltas vs `PERF_BUDGET.json`, input counts per launch, memory (rule 11) from the same launches.
## Rules
No code changes. Commit only the report. `## For the doc`: verdict, pose table (worst first) next to 255's numbers, one still (jungle_eye noon).
