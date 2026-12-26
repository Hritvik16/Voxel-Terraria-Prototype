# Session handoff: Voxel Terraria is closed (2026-12-25)

## For the owner
The project is finished. The final code is on `main`, tagged `final-2026-12-25`. Nothing is running and nothing is queued.

## Final state
- Tests: 1439 passed, 0 failed, 51 skipped (`BENCHMARK_REPORT/data/tests.txt`).
- Benchmark, average of two warm runs on the final version: open ground 35.2 ms, torch camp 51.3, jungle 66.7,
  dense forest 96.6; peak memory 2.3 GB (`BENCHMARK_REPORT/data/run1.txt`, `run2.txt`).
- Against 27 November: memory better (was 2.6 GB), dense forest slower (was 83.9 ms), torch camp slightly slower
  (was 47.5 ms). Cause not investigated. The budget check itself reports FAIL on jungle (both runs) and torch camp (run 2).
- Project report: `BENCHMARK_REPORT/index.html`, also at https://hritvik16.github.io/reports/voxel-terraria/.

## If anyone picks this up
Start with `README.md`, then `KNOWN_ISSUES.md`. Unfinished signpost work is on `wip/waymarks-276`.
The first thing to investigate is what made dense forest slower after 27 November.
