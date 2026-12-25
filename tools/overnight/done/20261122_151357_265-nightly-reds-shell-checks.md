# 265-nightly-reds-shell-checks
Model: opus
Requires: 263-test-suite-nightly-tier
Approval: follow-up of task 263 (bug fix, no owner decision): two Nightly tests are red ALONE on the tip (not a tiering effect). Nightly was last green
on 2026-11-07 (184b, `Logs/overnight/184b/nightly_only.out`); since then several world changes went default-ON (190a, 190b, 195, 195a, 201, 209b, 214, ...).
Bug fix only. NO performance-changing code; no new design.

## The two reds (`Logs/overnight/263/nightly.out`, `alone.out`, 29 s with FILTER)
- `ShellChunkTests.ShellVoxels_AreTheGeneratorsVoxelAtTheirCentre_Shells1to7`: shell 1 chunk int3(97,22,97): 21 coarse voxels differ from D at their sample;
  first (66,9,30) D 145 shell 150. This is a CORRECTNESS check (shell == generator voxel): a real far/near mismatch until shown otherwise.
- `ShellFillTests.Fill_BytesAsGolden_FastAndReference`: "chunk 1 161 34 150 not in GOLDEN" (pinned last by 179; any intended world change moves it).
## Do
1. Find which commit turned each red (bisect by the tasks' OFF flags where one exists, e.g. `-trees2 0`, `-fluidpockets 0`, `-ores 0`, before checking out old commits).
2. ShellVoxels: name what material 145 / 150 are and why shell 1 disagrees with D there; fix the shell path (or the test's sampling, only if the test is
   provably wrong) -- never loosen the assert to "<= N differ".
3. GOLDEN: re-pin ONLY after step 1 names the intended world change(s) that moved it, and fast == reference still holds; list lines changed (as 178c/179 did).
4. `SUITE=nightly` once at the end (~90 min), green. Fast suite too if product code changed.
## Outcomes written BEFORE running
- A named default-ON change explains both -> fix + re-pin, done.
- ShellVoxels points to a real shell bug in a frozen system -> fix inside it (bug fix, not a contract change); if it needs a contract change, STOP_FOR_OWNER.
## Rules
Commit by path. `## For the doc`: which commit broke each, the fix, nightly counts before -> after.
