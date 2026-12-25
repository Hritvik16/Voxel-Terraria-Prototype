# 243-forest-solid-crown-cores

Model: opus

Approval: owner, 2026-11-19, Q-AT D4 (forest plan approved: capture first, then one lever per task) and "queue something for overnight". This is lever F3
of `PERF_SLICE_BUDGETS.md` sec. 6, the one lever whose confirming capture needs NO timing and NO idle Mac. Branch `engine-phase`.
Slice (rule 14): tier A forest at 16 deg, guess -10..-25 ms; memory should FALL (fully solid bricks take no GPU body, 201a).

## Do
1. Read `PERF_SLICE_BUDGETS.md` sec. 6 (F3 row) and `PLAN_PATH_TO_33MS.md`. Write a report-only EditMode TerrainGen test (`ReportOnly.Require()`, run with
   `REPORTS=1`) that prints the brick fill histogram (0.8 m bricks, % of voxels filled) of LEAF bricks in forest_eye's 82 m footprint, for the current
   trees and for the owner's approved dense trees (Q-AJ). Take maps from `SharedMaps.Get(spec)`; never Dispose or write them.
2. Implement F3 behind a generator switch, OFF by default: fill each crown's interior solid, leaving the outer 1-2 voxels of leaf ragged. The rule must be
   derived from the crown's own shape (data-derived, not tuned to this seed's forest; prove it on an adversarial case: a tiny crown, a very large crown,
   a thin crown that is all skin). Map v4 only; v3 byte-identical. Terrain-generator change, so `SUITE=all` before commit.
3. Report, from launches this task already does, with the switch ON vs OFF: leaf bricks fully solid (count and %), sealed bricks, GPU body pool peak and
   refusals, CPU pool, process peak (rule 11). Default budget: refusals not up, peak +50 MB. No frame-time arms (rule 10).
4. Pictures for the owner to approve by eye: forest_eye at noon and at 16 deg, from outside the crown, from under it, and inside one; switch OFF vs ON
   full size, plus a 4x difference. Captions say what to look at. This is a LOOK change (the owner approved the tree look in Q-AJ): do NOT make it the
   default; put the question "approve solid crown cores as default?" in `## For the doc`.

## Acceptance
Fast suite and `SUITE=all` green; memory table vs OFF; pictures; the histogram. Commit. Report in the doc tab's words, newest first.
