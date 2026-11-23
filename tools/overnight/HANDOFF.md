# 265-nightly-reds-shell-checks: DONE -- both reds were stale TESTS since 186, no shell bug; nightly green. Commit `2fc1f7c`

## What broke them (bisected by OFF flags, EditMode `EXTRA=` args)
- Last green Nightly: 184b, 2026-11-07 14:01. Task 186 (`063fe27`, same day 16:52) put the material rules ON by default. Nightly
  tests were outside fast/all, so it went unseen for 15 days.
- All of 186-214's default-ON switches off (`-matrules 0 -ores 0 -fluidpockets 0 -stampfit 0 -landsig 0 -trees 0 -towns 0`)
  -> both green (`Logs/overnight/265/alloff.out`). Rules alone on -> both red (`rules_on.out`). So 186 turned both red.
  Later default-ON changes added more diffs.

## 1. ShellVoxels_AreTheGeneratorsVoxelAtTheirCentre_Shells1to7 (test reference out of date, shell correct)
- D 145 = Gravel (snow SUBSOIL), shell 150 = PackedIce (snow SKIN). Task 182's documented SHELL EXPOSURE (GroundRules header):
  a coarse voxel above max(2^k, h - the lowest coarse neighbour) is bared and wears the skin. `ShellRefJob` never computed `mrExpose`.
  After adding it, the 8 diffs with rules only on went to 0 (`rules_on_fix1.out`). That is also the adversarial check: without it, 8 differ.
- At the default world, 13 diffs were left: D SilverSchist vs shell Copper (rule ores, 195: the reference lacked the ore cell plane).
  Then shell 3 PineNeedles (trees overlay, 195a), then shell 6 BlueSlate = the snow building stone (towns overlay, 195a).
- Fix (test only, `ShellChunkTests.cs`): the reference reads every map plane `ShellColumnJob` reads (shore, pockets + streams, landsig,
  town, ore cell) and computes the exposure the same way `Expose` does. The test runs with trees + buildings OFF, because both are
  overlays drawn over D (tasks 180/190) and their own tests cover them. `SetTowns(false)` keeps the town plane, so the town pads'
  flatten is still checked in D. Afterwards: 0 differ at all 9 cases (shells 1-7 + 2 below; `[74]` lines in `default_fix4.out`'s run).
  The assert is still exact (0 differ), not loosened.

## 2. Fill_BytesAsGolden_FastAndReference (re-pin, every moved line named)
- `Logs/overnight/265/steps.sh` hashes the 85 chunks at each cumulative default-ON step (`golden_steps.txt`, `hashes_*.txt`):
  all off == 179's GOLDEN (0 of 85 lines differ). Lines changed vs the previous step: 186 rules 71, 187a stamp fit 19, 190a no
  variant spray 45, 190b landform signatures 40 (the CHUNK SET moved: e.g. 1 161 35 150 -> 1 161 34 150, the reported red),
  195 ores 37, 195a trees + towns 23, 201 pockets 9, 203 outlines 6, 209 pond shores 2, 209b streams 6, 214 world trees 15.
  Every one is an intended world change. GOLDEN = the tip (S8). After the re-pin, fast == reference: `[93b2d] 85 chunks x 2 paths: 0 differ`.

## Evidence
- Filter run after the fix: PASS 2 FAIL 0 (`Logs/overnight/265/both_after.out`).
- `SUITE=nightly`: before (263) PASS 110 FAIL 2 -> **PASS 112 FAIL 0 SKIP 10**, 91m01s (`Logs/overnight/265/nightly.out`).
- No product code changed, so the fast suite was not rerun (task rule: "fast suite too if product code changed").
- Rules 11/12/14: no content, drawing or memory change, so there is no memory cost, pass card or slice to report. No launches.

## Unfinished / next
- Nothing open. A suggestion for the supervisor: this went 15 days unseen because Nightly only runs once a night and nobody reads
  it. Its FAIL line could go into the morning summary (no task queued: process choice).

## For the doc
- Nightly suite: **PASS 110 FAIL 2 -> PASS 112 FAIL 0** (`Logs/overnight/265/nightly.out`, 91 min).
- Cause: task 186 (material rules ON, 2026-11-07) turned both red. With every default-ON switch since then off, both are green.
  It was not a shell bug: both tests had not been updated to today's world.
- ShellVoxels: diffs 21 (shell 1) -> 0 at all 9 cases. The reference now has 182's shell exposure (8 diffs), the rule-ore plane
  (13), and runs with trees and buildings off (overlays; shells 3 and 6).
- GOLDEN: all off == 179's pin (0 of 85 lines). The tip moved lines by step: 186 71, 187a 19, 190a 45, 190b 40 (chunk set moved),
  195 37, 195a 23, 201-209b 23, 214 15 (`Logs/overnight/265/golden_steps.txt`). Fast == reference holds (0 differ).
- No images: test-only fix, nothing visible changed.
