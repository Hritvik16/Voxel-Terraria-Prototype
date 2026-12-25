# NIGHTLY-suite-nightly
Model: sonnet
Approval: OWNER 2026-11-22, Q-259 answer (A) (task 263): every test >= 25 s and the extra seeds live in `[Category("Nightly")]`; the queue runs them once a night.
RELEASE: the supervisor copies this file into `tools/overnight/queue/` once a night, AFTER that night's timing tasks (it does not time anything, but it
heats the chip and holds the Unity lock for ~90 min; 263: 90m24s). It is reusable: when it lands in `done/`, the copy here in `later/` stays for the next night.
Not a timing task, not a code task: NO code, test or script changes.

## Do
1. `SUITE=nightly ./run-editmode-tests.sh > Logs/overnight/nightly/<YYYYMMDD>.out 2>&1` (detached + polled, PREAMBLE rule 5; ~90 min).
2. Read the PASS/FAIL/SKIP line, the "left out" line and any `FAILED:` lines. Copy `TestResults_nightly.xml` beside the .out.
3. For each failure: the test, its first message line, and `git log -1 --format='%h %s' -- <the test's file>` plus the commits since the last green nightly
   (`git log --oneline <last green tip>..HEAD -- Assets/`) so the owner sees which task likely broke it.
## Outcomes written BEFORE running
- All green -> HANDOFF one line: counts + wall + tip commit. Done.
- Known reds until task 265 is done: `ShellVoxels_AreTheGeneratorsVoxelAtTheirCentre_Shells1to7` and `Fill_BytesAsGolden_FastAndReference` (red since before 263).
  Those two alone with the same messages -> report "known (265)", no STOP.
- Any other red -> `STOP_FOR_OWNER` at the top of HANDOFF with the failure table; do NOT fix, loosen or retag a test (fixing is its own task).
- No XML (compile error / runner never ran) -> STOP_FOR_OWNER with the `error CS` lines or the log tail.
## Rules
Commit only the .out text report by path (never the XML of a green run). `## For the doc`: counts, wall time, tip commit, failures (or "none").
