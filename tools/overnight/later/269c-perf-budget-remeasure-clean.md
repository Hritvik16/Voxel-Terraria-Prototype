# 269c-perf-budget-remeasure-clean
Model: sonnet
Requires: 270b-look-skyfill-settles 270c-look-grain-footprint-fade
Approval: OWNER 2026-11-28 (chat): "go with all your suggestions" = Q-269b (c): re-run on an idle, plugged-in Mac, no other worker.
NEEDS AN IDLE MAC (released by `release-when-idle.sh later/269c-... 45`). Performance task. Runs AFTER 270b/270c so their sky-fill and
grain changes are in the baseline.
## Before starting
- On AC power (`pmset -g batt` says AC); if on battery, wait (re-check every 5 min, up to 2 h, then STOP_FOR_OWNER "plug in").
- No other worker: no `node`, `vite` or Chromium headless process running (check with `ps -axo comm`, never an inline `pgrep -f`).
  If one is, wait for it to end (up to 2 h), then STOP_FOR_OWNER.
## Do
Exactly 269b's run (read `tools/overnight/blocked/269b-perf-budget-rebaseline-suncache.md` + its HANDOFF): `run-budget-check.sh --rebaseline`
the 261 way (warm-up discarded, median of 3 warm checks), play's settings as they are now. Old -> new table for every pose.
## Outcomes written BEFORE running
- No pose slower beyond its tolerance, refusals not up at walk_near -> accept the new baseline, commit PERF_BUDGET.json.
- Jungle noon (or any pose) still slower beyond tolerance on a clean Mac -> do NOT rebaseline; STOP_FOR_OWNER with the table and the
  per-run spread (is it noise or real?).
## For the doc
Old -> new table (newest first), the verdict, the power + idle log.
