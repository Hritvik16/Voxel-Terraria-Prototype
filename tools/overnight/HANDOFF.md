# 266 NIGHTLY suite: ALL GREEN. PASS 112 FAIL 0 SKIP 10, wall 91m25s, tip 310ca96 (2026-11-22 night).

- No code, test or script changes. Report: `Logs/overnight/nightly/20261122.out` (XML copy beside it, not committed: green run).
- No `FAILED:` lines. The two known reds (265) did not appear: both were fixed by 265.
- Left out: 1258 of 1380 cases (everything not Nightly).
- Slip: my first command launched the fast suite without SUITE=nightly; I killed it (pid 21899) while it was still waiting on the lock, before Unity started. Nothing ran and no file was touched. Then ran the correct nightly command.
- Next: nothing. Task file stays in `later/` for the next night.

## For the doc
- Nightly suite: PASS 112, FAIL 0, SKIP 10, wall 91m25s, tip 310ca96.
- Failures: none. Images: none (test run).
