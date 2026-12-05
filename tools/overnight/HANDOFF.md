271c roads step 2 (square + gravel streets, buildings along the streets): DONE behind `-roads 1`, default OFF. Commits b4a2967 (code, tests, TASKS.md), 2a2c6cf (join-angle test fix).

## What changed
- `WorldMap.WithRoads`: `RoadPlan.Build(.., layout: true)` (271's prototype layout) and the town plane is now built from the layout's buildings (`Towns.Build(.., given)`, same programs 17/9/6/2).
  `Roads.Append` adds the streets + lanes (piece [4] = kind | half width << 8; 271b's pieces are unchanged) and one SQUARE box piece per square. A square wears inward only (0-0.3 m), so the buildings on its edge stay off the gravel.
- `Roads.Hit`: new answer HIT_GRAVEL (street, lane or square wins over a path). Each piece drops out where the footprint is wider than its half width. `GroundRules.STREET_BIT`: skin = Gravel, the soil band under it = biome soil, no dip.
  Only water beats a street. FINDING: town pads on slopes take the Steep slot because the 6 m slope probe reads the natural map, not the flat pad. So a street ignores the steep slot (a > 0.3 m voxel step still shows rock).
- JOIN (271's known risk). The first launch showed L-shaped joins: the lane met the street square-on, then turned 90 deg onto the street (`Screenshots/271c/first_lanes/`).
  Fix: a lane now meets its street at 45 deg, inward of the nearest point. A lane-only arm is trimmed just past its join, so no stub runs out to the edge.
  Also added: a connector lane for a path ending within 10 m of another path's entry (0 on seeds 42/7), and outpost huts keep clear of the outpost's path.
- OFF builds no road plane (byte-identical). `SetRoads(false)` switches to `WorldMap.PlainPlane()`: the road plane moves the buildings, so it no longer reads as the plain plane.
- Efficient by construction: one road plane per world (managed, start-up, road plan 56 ms; town plan + layout 233 -> 267 ms). Streets ride the existing town-plane section and grid: +34 pieces, 10 boxes, no buffer, pass or GPU byte.
  Per column: the same single grid-cell read.

## Evidence
- SUITE=all before PASS 1309 FAIL 0 SKIP 39 (`Logs/overnight/271c/suite_all_before.out`); after PASS 1312 FAIL 0 SKIP 40 (`suite_all_after.out`). After that run, only RoadTests.cs changed (the angle measure); its filter run passed 2/2 (`filter7.out`).
- `RoadTests.Streets_Gravel_Joins_Buildings(42|7)` (`Logs/TerrainGen/roads271c/streets_<seed>.txt`):
  - Every town, frontier and village gets its full program ON, and every town and frontier has its hall on the square.
  - Building columns on a road surface: 0 of 104,448 (seed 42).
  - Street, lane and square columns in the discs: 5,094 (seed 42) / 4,482 (seed 7) are gravel at the pad height.
  - Joins: 12 / 8 real path ends reach the gravel with 0 gaps. The turn is median 13 deg, max 45 / 14 deg, 0 over 45.
- `RoadChunkTests.Streets_SquareHall_ChunksPointShellsAgree` (`roads271c/chunks.txt`): LOD 0 square chunk has 16,384 gravel voxels (0 OFF), the hall chunk 85,066 hall voxels = the kit (7,950 equal OFF).
  FarQuery = chunk on 49,152 voxels; shell 0 = Generate; shells 1-3 show gravel on 9,494/9,494, 2,350/2,350 and 575/575 square columns. 271b's tests pass unchanged; the centre-line test skips 25 path points under a lane end.
- Launches: `Logs/overnight/271c/shots.sh` (seed 42, -tod 12, 5 poses, 60 s wait), `look_off.out` / `look_on.out`, `player_*.log`. The ON arm ran twice (the first try is in `first_lanes/`). Rule 11 rows:
  | row | -roads 0 | -roads 1 (final) |
  |---|---|---|
  | process peak | 2,203.0 MB | 2,159.6 MB (-43; first try 2,186.0) |
  | GPU body pool peak / refused | 199,483 / 0 | 199,600 / 0 |
  | CPU pool peak / valve | 492,442 / 484,500 | 492,308 / 484,500 |
  | town plane | 3,728 B | 145,816 B (+142 KB section) |
  Shell refusals: r0 on every shell, both arms. Inside budget. Not interleaved, so the -43 MB is noise, not a saving.
- P2: no pass. P4: buildings 102 -> 104 (seed 42: outpost #26 0 -> 2, because the ring rule had refused its route corridor), 96 -> 96 (seed 7). Trees: same as 271b (paths only).
  Slice (rule 14): world-gen content, no draw slice, takes nothing from tier A. Not HEAVY.
- Looked at all 10 final shots and the 5 first-try ON shots (described under "For the doc").

## Unfinished / next
- A 0.1 m lip where a path's worn dip meets the flush gravel (visible in `town_join_on.png`). It is the same step as the path's own edge; left as is.
- Finding, not changed (it would change OFF): town pads on slopes still take the Steep slot outside the streets.
- The pale patch in the village shot is in OFF too (`village_off.png`), so it is not from this task.
- Next: step 3 (crossings), then step 4 (waymarks). The owner decides ON after step 4.

## For the doc
- Buildings per settlement OFF -> ON: seed 42 is 102 -> 104 in total. Towns 17/17, frontier 9/9 and villages 6/6 are unchanged, all now on street frontage; outpost #26 goes 0 -> 2. Seed 7 is 96 -> 96 (`Logs/TerrainGen/roads271c/streets_42.txt`).
- Roads (seed 42): 10 squares (24/20/12 m) and 0.83 km of gravel streets + lanes on top of the 13.4 km paths; road plan 56 ms at start-up (`Logs/overnight/271c/player_on.log` [Roads]).
- Joins: 12 path ends reach the gravel with 0 gaps; the turn is median 13 deg, max 45. The first try's square-on lanes made 90 deg L-turns.
- Memory `-roads 0 -> 1`: peak 2,203 -> 2,160 MB; GPU pool peak 199,483 -> 199,600, refused 0 -> 0; CPU pool peak 492,442 -> 492,308, valve unchanged. Town plane +142 KB.
- `Screenshots/271c/town_overhead150_on.png` vs `_off.png`: 150 m over the first town. ON has the gravel square in the middle, a main street N-S and a side street W, with houses lined along them and the big hall on the square's right side.
  Both dirt paths (top, bottom-left) join the street ends by short diagonal gravel lanes. OFF has the old rings of houses around a central hall and no paths.
- `Screenshots/271c/town_join_on.png` vs `first_lanes/town_join_on.png`: eye level just outside the town. The red-earth path meets a gravel lane. In the final version the lane runs diagonally into the town; in the first try it turned right square-on.
- `Screenshots/271c/town_street_on.png`: standing in the main street, looking at the square. The gravel street runs between houses whose doors face it; the square opens up ahead.
- `square_hall_on.png`: across the square to the hall. `village_on.png`: a village from 8 m up; the path comes in from the left and joins its one street by a diagonal lane.
- Flip viewer `Screenshots/271c/viewer.html`: Space flips ON/OFF, F shows the first try.
