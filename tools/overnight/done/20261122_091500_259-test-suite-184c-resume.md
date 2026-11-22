# 259-test-suite-184c-resume
Model: opus
Approval: SUPERVISOR 2026-11-21. Task 184c (supervisor 2026-11-07 "(a)+(c) unless the owner objects"; owner rule: `SUITE=all` <= 15 min,
"70 mins of waiting is insane") was TERMINATED (rc=143) on 2026-11-19 15:00 after ~2 h, near its end. Its work survives:
- `tools/overnight/blocked/184c-test-suite-last-5-minutes.patch` (20 test files + `run-editmode-tests.sh` + TASKS.md). Applies cleanly to
  today's HEAD EXCEPT TASKS.md (`git apply --exclude=TASKS.md`; re-add its TASKS paragraph by hand).
- Untracked leftovers of the same run: `Assets/{CoreEngine,TerrainGen}/Tests/ParallelEquivalenceTests.cs` and `TestPar.cs` (+ .meta).
- Its logs: `Logs/overnight/184c/` (mutants M3/M5b/M5c/M6, equivalence runs, final_all1 = PASS 1187 wall 35m24s, final_fast1 = PASS 1109
  wall 6m43s). NOTE `tools/overnight/blocked/184c-*.HANDOFF.md` holds task 170's text (copied by mistake): ignore it.
The task file itself: `tools/overnight/blocked/184c-test-suite-last-5-minutes.md` (read it: (a) adversarial seed only in `all`, (c) parallel
loops byte-identical to serial, mutation proofs, target `all` <= 15 min).

## Do
1. Apply the patch (minus TASKS.md) and keep the untracked files only if the patch's tests reference them (else delete them and say so).
   Read what was changed; check it against 184c's rules (byte-identical parallel results, single-writer: workers write only their own scratch,
   nothing weakened). Fix what is unfinished.
2. Mutation proofs: reuse 184c's `Logs/overnight/184c/mut_*.out` if the code they ran is what you commit; re-run only what changed.
3. `SUITE=all` once and fast once at the end (the suite's wall time is the measure; this is not frame timing, no idle Mac needed).
4. If `all` > 15 min (likely: 184c's run read 35m24s), list the 5-10 slowest tests with the reason each is slow and what cutting it would
   lose, and STOP_FOR_OWNER with options (do not weaken a test). Commit what passes first.
## For the doc
all / fast wall before (184b: all 20m46s, fast 2m34s; 184c's run: 35m24s / 6m43s) -> after; what moved to Nightly; the slow-test table.
