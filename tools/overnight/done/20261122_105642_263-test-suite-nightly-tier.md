# 263-test-suite-nightly-tier
Model: opus
Approval: OWNER 2026-11-22, Q-259 answer (A): the 23 checks >= 25 s move to `[Category("Nightly")]`; `SUITE=all` becomes the owner-waiting tier (~15 min);
a new `SUITE=nightly` runs the Nightly set. Nothing is deleted or weakened.
Not a timing task. Test code and runner scripts only: NO play/shader/terrain code changes.
Spec: `done/*_259-test-suite-184c-resume.HANDOFF.md` (the table of the 23 tests, their seconds, and what each guards; 184c's rules; seed 42 already Nightly for 4 tests).

## Do
1. Tag the 23 tests >= 25 s `[Category("Nightly")]` (list in 259's handoff). `run-editmode-tests.sh`: `SUITE=all` excludes Nightly, `SUITE=nightly` runs ONLY Nightly,
   `SUITE=everything` runs both (the merge-to-main gate uses this). Print the counts and which tier left out how many (as the fast suite already does).
2. Update CLAUDE.md's Commands section and `tools/overnight/PREAMBLE.md` rule 3 (before a merge to `main`: `SUITE=everything`; generator change: `SUITE=all`; the queue
   runs `SUITE=nightly` once a night after the timing tasks). One line each, no prose rewrite.
3. Run once: `SUITE=all` (record wall time, target <= 15 min; if it is over by > 2 min, list the next 3 tests to move and STOP_FOR_OWNER only if that needs a choice)
   and `SUITE=nightly` (all pass; wall time). Both must be green with the same total case count as 259's run (PASS 1227 + whatever was added since).
4. Queue file `tools/overnight/later/NIGHTLY-suite-nightly.md` (a ready task: run `SUITE=nightly`, report, no code), released by the supervisor after timing tasks.
## Outcomes written BEFORE running
- `all` <= 15 min and `nightly` green -> done. `all` still > 17 min -> move the next-slowest tests by the same rule and say which.
- A test that fails only in the new tiering (order/shared-state) -> fix the test setup, never loosen an assertion.
## Rules
Commit by path. `## For the doc`: the two wall times, the case counts per tier, the new commands.
