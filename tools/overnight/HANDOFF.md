STOP_FOR_OWNER
269b: NOT rebaselined. With the sun cache ON, jungle_eye noon p50 is 60.1 -> 68.3 ms, over its tolerance (5.3). Your pre-written rule
says stop. PERF_BUDGET.json and BUDGET_COUNT are unchanged. **Which one?**
- **A (recommended):** accept the new baseline from the two valid checks anyway, with jungle noon's floor set to their spread (13.8 ms).
  The big gains get locked in. Against: it also accepts a jungle number that may be a real +8 ms.
- **B:** find the jungle cause first: one performance task on that pose, cache ON vs OFF in one launch, repeated. Old baseline stays.
- **C:** run three fresh checks on an idle, plugged-in Mac (~6 h) and apply the same rule again.
Note for A: `budget_median.py --rebaseline` writes it (run command below); it accepts a SKIPWARM note but no input or owner pause.

# 269b perf budget rebaseline, sun cache ON: measured, not accepted

## Old -> new (median of 2 valid warm checks; newest baseline 2026-11-22 -> 2026-11-27)
| pose | p50 ms | p95 ms | frames > 33 ms % | p50 runs | verdict |
|---|---|---|---|---|---|
| forest_eye 16 deg | 124.0 -> 83.9 | 208.8 -> 119.7 | 100 -> 99.7 | 90.1 / 77.7 | faster |
| walk_near 16 deg | 32.1 -> 33.7 | 85.2 -> 65.5 | 48.6 -> 52.6 | 36.4 / 31.0 | within (+1.6, tol 5.0) |
| **jungle_eye noon** | **60.1 -> 68.3** | 98.8 -> 96.9 | 79.1 -> 94.2 | 61.4 / 75.2 | **SLOWER (+8.2, tol 5.3)** |
| torch_camp night | 45.6 -> 47.5 | 78.1 -> 78.2 | 74.2 -> 81.2 | 47.9 / 47.0 | within (+1.9) |
| walk_near noon (control) | 31.1 -> 34.7 | 69.4 -> 62.1 | 47.2 -> 56.9 | 34.8 / 34.6 | info (+3.6) |
| forest_eye noon (control) | 84.2 -> 78.5 | 134.4 -> 112.6 | 100 -> 98.1 | 84.1 / 72.9 | info (-5.7) |

Sun step (ms): forest 57.8 -> 15.4, walk 10.7 -> 7.8, jungle 16.2 -> 14.0. Torch flood at night 7.4 -> 9.1 (WARN, tol 3.0).

| memory | old -> new | runs |
|---|---|---|
| process peak MB (hard 3,000) | 2553.9 -> 2601.6 (tol 141) | 2585.8 / 2617.4 |
| GPU refusals at walk_near (hard 0) | 0 -> 0 | 0 / 0 |
| GPU refusals, max (jungle) | 4,073 -> 4,135 (tol 668) | 4,853 / 3,417 |
| GPU body pool peak | 254,400 -> 254,400 (full) | |
| CPU pool peak / valve | 496,310 -> 493,848 / 484,500 -> 484,500 | |

## Reading of the jungle number
- The two runs differ by 13.8 ms with the same build, more than the +8.2 shift. Earlier launches of this pose also spread
  (61.2 / 75.5 / 79.9, tasks 255/258). So +8.2 is not shown to be real, and not shown to be noise.
- It is not attributed to the sun cache: the check has no cache OFF arm there, its sun step went down 2.2, and the rise is in
  "rest" (43.2 -> 59.0). Task 264's same-launch A/B had jungle noon faster with the cache (72.4 -> 66.0). Code from 262-268 is also
  in the new build. Cause unknown.
- Single-run flags: run 1 BUDGET FAIL on refusals (+780, tol 668); run 2 FAIL on jungle p50/p95 and torch flood.

## Runs (warm steady state; run 1 warm-up in `Logs/budget/2026-11-27_051547/warmup.out`; runs 2, 3 followed back to back)
- Run 1 `Logs/budget/2026-11-27_051547` (05:15-06:56), run 2 `_065617` (06:56-09:13; forest first launch had input, rerun clean;
  only note SKIPWARM). Both on AC power.
- Run 3 `_091348` (09:13-12:13): UNUSABLE, input in forest and jungle even on rerun, and the Mac went to battery. Not in the median.
- Median tables: `Screenshots/269b/median_2clean_runs.txt` (used), `median_3runs_NOT_CLEAN.txt` (reference only).
- A command (from repo root): `python3 -I tools/overnight/budget_median.py --run Logs/budget/2026-11-27_051547 --run
  Logs/budget/2026-11-27_065617 --rebaseline "<owner, date>" --count-file tools/overnight/BUDGET_COUNT`

## What changed
- `tools/overnight/budget_compare.py`: it could not read the FULL line's flood state since task 262 appended `reusesub` (every day pose
  = PROBLEM). Fixed; run 1's table in its own `check.txt` still shows the old PROBLEM lines, the median re-parses the logs.
- `TASKS.md` paragraph; median tables; this file. Commit: "269b: ..." (see git log).
- Fast suite after the runs: PASS 1147 FAIL 0 SKIP 24 (`Logs/overnight/269b/fast.out`). Driver `Logs/overnight/269b/drive.sh`.
- No product code, drawing or content change (rules 11-14: nothing added). An earlier session ran the checks and ended before the
  commit and handoff; this one verified the numbers from the logs and did not re-run them.

## Left / next
- Your A / B / C. 270 and 271 do not require this task.
- `run-budget-check.sh` does not detect battery power; check the `power before/after` lines.
- The 268 look questions (accent, minimap, bars, session start; `Screenshots/268/q1..q4`) are still waiting.

## For the doc
- Verdict: not rebaselined, one pose over tolerance (jungle noon 60.1 -> 68.3 ms; runs 61.4 / 75.2).
- Forest at 16 deg: p50 124.0 -> 83.9 ms, p95 208.8 -> 119.7, sun step 57.8 -> 15.4.
- walk_near 32.1 -> 33.7 ms p50 (target 33.3), p95 85.2 -> 65.5; refusals there 0 -> 0.
- Process peak 2553.9 -> 2601.6 MB (limit 3,000). Source: `Screenshots/269b/median_2clean_runs.txt`.
- No image: a timing task, nothing visible changed.
