STOP_FOR_OWNER: `SUITE=all` is 37m55s (PASS 1227), not <= 15 min. Since 184b (20m46s on Nov 7) the suite gained 164+ cases (~+790 s of NEW slow tests from tasks 190-253) and the terrain made old generator tests slower. 184c's cuts are in and work (-391 s like-for-like). Reaching 15 min means moving ~23 tests (every test >= 25 s) out of `all`. Which way?
- **(A) RECOMMENDED: `all` = the owner-waiting tier <= 15 min. The 23 tests >= 25 s go to Nightly, and the queue runs `SUITE=nightly` unattended once a night (and before any merge, as now).** Nothing is weakened or deleted: every test still runs each night, but a red one is found up to a day later, not before the commit. -> `all` ~14.9 min.
- (B) Move only the top 10 (>= 45 s, mostly report sheets + oracles) to Nightly -> `all` ~22 min. Accept a 22-min budget.
- (C) Accept ~38 min for `all` (run only before merges / generator changes, as CLAUDE.md says), keep everything in it.
- (D) A follow-up test-code task, same rules as 184c: parallelize the top oracles' managed loops (C8's 300 receivers x 360 frames; RiverSeaLava's tiles; the tree sheets). Estimate -200 to -350 s (unproven); does not reach 15 min alone; combine with (A)/(B).

# 259-test-suite-184c-resume: DONE (184c's patch applied + fixed, proofs re-run, commit 56f0be9). Budget still missed -> question above

## What changed (commit `56f0be9`, test code + runner only, no product code)
- 184c's saved patch applied (`git apply --exclude=TASKS.md`); its TASKS paragraph re-added by hand ("Task 184c / 259").
  Untracked `TestPar.cs` + `ParallelEquivalenceTests.cs` (both test assemblies) KEPT: the patched tests and Nightly checks use them.
- (a) FluidAtRest.RiverSeaLava / LakeShore / LakeLevel / OreRule.FourSeeds: seed 42 -> Nightly; `all` keeps 31337 only (data in TASKS).
  TRADEOFF (owner-visible): LakeLevel(42) has 28x the exact lake checks of 31337; only Nightly checks it now.
- (c) `TestPar`: MaterialRule.FourSeeds, Cover.FourSeeds, OreRule.FourSeeds, FluidPocket.Sites, MaterialRuleChunk.Shells run their sampling loops
  on worker threads; each row writes only its own result; asserts are replayed on the main thread in row order; merged in row order.
  Chunk generation stays on the main thread. Checked against the single-writer rule: no shared writes, no locks.
- My fixes: (1) worker scratch was flattened (`b*SlotCount+slot`, `layer*5+harsh`) in MaterialRule / Cover / OreRule. A bad index would
  have aliased into a neighbour's bin where the serial 2D table threw. Now 2D like the serial code. (2) Tagged `Slow` (>2 s, 184b rule):
  CrownCore.Oracle_BruteForce 14.7 s, ShellSkyExit.RaysGrazing 3.8 s, Cover.CoverOff 3.1 s.
- 184c's "M5b" name is confusing: 184b's M5b ("start cells skip the depth guard") is 184c's M5c. 184c's own M5b ("drop the step term")
  SURVIVES on 42 and 31337 (`Logs/overnight/184c/mut_M5b.out`). It is weaker than the guarded rule, not a 184c regression (assert path unchanged).

## Evidence
- Mutants on the committed code (`Logs/overnight/259/mutants.out`): M6 (scree rule off) FAILS MaterialRule "canyon floor slot flat"; M3 (top = air)
  FAILS both MaterialRuleChunk tests; M5c FAILS OreRule(31337) "rule ore with open sky beside it near a start". Leftover MUTATION lines 0.
- Byte-identity (`Logs/overnight/259/equiv.out`, PASS 3): Nightly `*_SerialEqualsParallel` serial fnv == parallel fnv: ores181/table_31337
  29D5C3FBF5DB30AD, c2c3/shares177 9F7AEF9A572D9D83, 180b/table180b F5237205BF07C623. Sites + Shells equivalence passed in 184c
  (`Logs/overnight/184c/equiv*.out`), and their code is unchanged since.
- `SUITE=all` PASS 1227 FAIL 0 SKIP 38 wall 37m55s (`Logs/overnight/259/all.out`, XML beside it). The first ~10 min ran while macOS
  indexing (mediaanalysisd + Spotlight, ~340 % CPU) was busy, so some inflation is possible.
  Fast PASS 1115 FAIL 0 wall 4m15s (`fast2.out`); first run 4m25s. Fast's test bodies take 157 s; ~95 s is fixture set-up (5 fixtures at ~9 s each).
- Like-for-like vs task 252's all (today, serial code, 43m00s, root 2567 s): (a) -272 s, (c) -130 s (MaterialRule 80->29, Cover 79->34,
  OreRule 72->42; Sites 134->132 and Shells 45->42 barely move: their time is in chunk generation, not the loops); +83 s new SolidProps tests.

## Slowest tests in `all` now (s; why slow; cutting it from `all` loses)
| s | test | why slow | moving it to Nightly loses |
|---|---|---|---|
| 211 | SunCacheOracle.C8_MovingCameraAndSun | managed CPU oracle, 300 receivers x 360 frames x 2 | sun-cache staleness/sentinel check before commit |
| 136 | FluidPocket.Streams_Seed42 | generates + settles real chunks around stream sites | streams-at-rest proof (point == shells) |
| 132 | FluidPocket.Sites_Adversarial | 12 pocket cases, each generates chunks, ON/OFF, settles, shells | pockets at rest / paths agree |
| 97 | Tree.Look_FillSkyUniqueness_Sheets | 2 seeds x look arms, builds tree sheets + images | a tree-look report (mostly numbers + sheets) |
| 95 | FluidAtRest.RiverSeaLava(31337) | v4 map + ~1-2 min of tiles settled | river/sea/lava at rest on the volcano seed |
| 62 | Tree.FourSeeds_Rules_Sheets | 4 seeds of placement rules + 30-tree sheets | floating/embedded tree check |
| 58 | FluidPocket.FourSeeds_Plane_Table | 4 seeds of plane determinism + table | pocket plane keep-outs |
| 58 | Town.Flatten_OffPins_OutsideIdentical | whole world on 32 m grid + 2 m site grids, 2 seeds | towns-off pin hash, flatten outside identical |
| 53 | SolidProps.World_PropsOn_PointAndShells | new (253): world chunks + shells, props ON | props point == shells |
| 45 | StampFit.Ledges_FlatShelf_FourSeeds | 4 seeds of ledge stamps | ledge shelf rule |

## Unfinished / next
- Owner picks A/B/C/D. For (A), the supervisor can queue: move the 23 tests >= 25 s to Nightly + a nightly `SUITE=nightly` queue task.
- `tools/overnight/blocked/184c-*` (patch, task file, wrong HANDOFF) can be archived: the patch is now committed.

## For the doc
- `SUITE=all` wall: 184b 20m46s -> 252 (today, before) 43m00s -> after 37m55s (PASS 1227, `Logs/overnight/259/all.out`). Target 15 min NOT met.
- Fast wall: 252-era ~4m25s -> 4m15s (PASS 1115, `Logs/overnight/259/fast2.out`). Target 3 min NOT met (95 s is fixture set-up).
- Moved to Nightly: seed 42 of FluidAtRest.RiverSeaLava / LakeShore / LakeLevel / OreRule (-272 s); worker threads: -130 s, byte-identical.
- The suite grew: +164 cases, ~+790 s of new slow tests since Nov 7. To hit 15 min, the 23 tests >= 25 s would have to move to Nightly.
- No images: test-suite task, nothing visible changed.
