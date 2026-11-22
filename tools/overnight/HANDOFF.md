# 263-test-suite-nightly-tier: DONE -- `SUITE=all` 37m55s -> 14m33s (green); `SUITE=nightly` green except 2 PRE-EXISTING reds -> follow-up task 265. Commit `8930a73`.

## What changed (commit `8930a73`; test attributes, the runner and docs only; no play/shader/terrain code)
- The 23 cases >= 25 s in 259's `SUITE=all` (`Logs/overnight/259/TestResults_all.xml`; 22 at >= 25.2 s, plus CoarseColumns at 24.6 s, the 23rd in 259's count)
  now carry `[Category("Nightly")]`, with a "task 263" comment. They are still Slow. For the 4 per-seed tests (FluidAtRest.RiverSeaLava, LakeShore, LakeLevel,
  OreRule.FourSeeds) the last seed, 31337, went Nightly too, so all four seeds of each now run only at night. Nothing deleted, no assert changed.
- `run-editmode-tests.sh`: `all` = !Nightly, `nightly` = ONLY Nightly (`-testCategory Nightly`), `everything` = no filter (copies the results to `TestResults_everything.xml`).
  Every tier except `everything` prints "left out N of M cases", counted against the newest `TestResults_everything.xml`, else all + nightly unioned (FILTER runs skip it).
- CLAUDE.md Commands: `everything` before a merge, `all` on a generator change, plus one line each for the nightly and everything commands. PREAMBLE rule 3: one added clause.
- `tools/overnight/later/NIGHTLY-suite-nightly.md`: a reusable task (Sonnet) that runs `SUITE=nightly`, reports, and changes no code. It treats the 2 known reds as "known (265)".
  The supervisor releases it once a night, after that night's timing tasks.
- `tools/overnight/queue/265-nightly-reds-shell-checks.md` (Requires 263): bug-fix follow-up for the 2 reds (bisect, fix, re-pin only with a named cause).
- TASKS.md paragraph "Task 263".

## Evidence
- `SUITE=all`: PASS 1220 FAIL 0 SKIP 38, wall **14m33s** (target <= 15 min met; `Logs/overnight/263/all.out`, XML beside it). Unity root 838 s.
  Case diff vs 259's run: exactly the 23 tagged cases gone, plus 16 new cases (HistJitterReuse, SunCacheGpu, RayStats from 256/262, all < 2 s) -> 1227 - 23 + 16 = 1220. Same total.
  Slowest left in `all`: StampFit.CaveMouth 22.4 s, Route.V4_FourSeeds 22.2, Town.FourSeeds 20.0, SolidProps.BodiesPerProp 19.7, StampFit.GeyserBasin 19.2.
- `SUITE=nightly`: PASS 110 FAIL 2 SKIP 10, wall **90m24s** (`Logs/overnight/263/nightly.out`, XML beside it). 1380 cases across both tiers (1258 all + 122 nightly).
  That is far longer than the "~25 min" I first guessed: the 23 moved tests (~23 min) were added to 184b's Nightly set (51m16s on Nov 7), and that set has slowed since.
  So `SUITE=everything` (the merge gate) is now ~105 min.
- **The 2 reds are NOT caused by the tiering.** Run alone with FILTER they fail the same way in 29 s (`Logs/overnight/263/alone.out`). Both were already Nightly (184b),
  and Nightly was last green on 2026-11-07 (`Logs/overnight/184b/nightly_only.out`). Since then nothing ran them, while several world changes went default-ON.
  - `ShellChunkTests.ShellVoxels_AreTheGeneratorsVoxelAtTheirCentre_Shells1to7`: shell 1 chunk (97,22,97), 21 coarse voxels differ from D; first (66,9,30) D 145 vs shell 150.
    This is a correctness check (far shell == generator), so it may be a real far/near mismatch.
  - `ShellFillTests.Fill_BytesAsGolden_FastAndReference`: "chunk 1 161 34 150 not in GOLDEN" (last re-pinned by 179). It is expected to move when the world changes on purpose.
  I fixed neither: this task is test tiering only, and re-pinning without a named cause would loosen the check. That is task 265's job.

## Unfinished / next
- Task 265 (queued): find which commit broke each test, then fix, or re-pin the golden with a named cause. Until it is done, NIGHTLY reports those two as known.
- Supervisor: release `later/NIGHTLY-suite-nightly.md` after each night's timing tasks. It holds the Unity lock for ~90 min.
- If ~90 min a night or ~105 min for the merge gate is too long, the owner can choose 259's option (D) (parallelize the top oracles) later. Not needed for `all`.
- Efficiency rules 11/12/14: not applicable (no content, data or drawing changed).

## For the doc
- `SUITE=all` (the owner-waiting tier): 37m55s -> **14m33s**, PASS 1227 -> 1220 (-23 moved, +16 new fast cases), FAIL 0 (`Logs/overnight/263/all.out`).
- `SUITE=nightly` (only Nightly, 122 cases): **90m24s**, PASS 110 FAIL 2 SKIP 10 (`Logs/overnight/263/nightly.out`). The 2 reds were already there before this task (red alone, last green Nov 7) -> task 265.
- Case counts per tier: all 1258 (1220 pass + 38 skip), nightly 122, everything 1380.
- New commands: `SUITE=all` on a generator change, `SUITE=nightly` once a night in the queue (after the timing tasks), `SUITE=everything` before a merge to `main` (~105 min).
- No images: a test-suite task, nothing visible changed.
