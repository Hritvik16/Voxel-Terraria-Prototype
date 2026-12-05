271b roads step 1 (paths in the world): DONE behind `-roads 1`, default OFF (the owner decides ON after step 4). Code d34b417 (+ this handoff/logs commit).

## What changed
- `Assets/TerrainGen/Roads.cs`: `RoadPlan` moved from `RoadPlanTests` unchanged. New `Roads`: `Append` inserts a ROAD SECTION into the town plane
  (pieces <= 25.6 m as 5 ints, plus a CSR grid of 51.2 m cells; 2^9, the plan's "64 m" rounded to a power of two). `Apply` runs in ShapeField.Sample after Towns.Apply.
  `NoTree` is used by `Trees.Build` and `Trees2.Site`. `WorldMap.EnsureTowns` builds it when `spec.Roads`; `EnsureRoads()` is for tests.
- `GroundRules`: `PATH_BIT` + `PathWins`. A path keeps its soil unless the slot is steep/bare, the 6 m slope is > 30 deg, or the column is under water. Skin + soil = `Soil(biome)` (Q-R1 (a)).
- Engine: `-roads 1` (`RoadsArg`; FarField's own map too), `SetRoads(bool)`, `[Roads]` log line, test helper `AllTreesIn` (`TerrainGenChunkSource.Roads.cs`).
- Additions beyond the plan text: the 0.1 m dip is skipped where it would sink the column under a nearby water surface.
  The path bit is set only with the material rules on. A > 0.3 m voxel step still shows rock (`DetailField.SHEER_STEP`, an existing rule; 6 of 10,610 centre points on seed 42).
- Efficient by construction: the paths ride the town plane, which already reaches every generator. That adds one 140 KB int array and no new buffer, pass or GPU byte.
  A column reads ONE grid cell: integer squared distances, and cells off the paths return at once. The network is built once per world (48-670 ms, managed, start-up).
  The path drops out at cover texel > 1.5 m (shells 4+, far band), so the coarse levels gain no detail. Trees are rejected per trunk, so no lanes are cut.

## Evidence
- Tests (all Slow, each < 25 s): `RoadTests.Off_ByteIdentical_SectionInert(42|7)`: TownTests' FNV pins hold with the road plane in the view.
  Towns on + roads off reads the section like the plain plane (16,310 / 15,206 site columns). Roads on changed 0 off-path columns (11,270 / 7,917).
  `RoadTests.CentreLine_SteepRiverSoil`: seed 42 sampled 11,518 points 1 m apart on every centre line. 10,610 are path soil (10,608 dipped 0.1 m).
  117 are over 30 deg and carry no path material. 126 are under water and equal OFF byte for byte. Seed 7: 7,494 path, 141 under water, 0 steep.
  `RoadChunkTests.Paths_ChunksPointShellsAgree`: LOD 0 has 2,826 path ground voxels, all soil. FarQuery matches the chunk on 8,478 voxels. Shell 0 = Generate.
  Shells 1/2/3 show the soil on 2062/2062, 1130/1130 and 270/270 path columns (OFF: 1747 / 767 / 0).
  `Paths_TrunksClear_TreesDropped`: 0 trunks within 2.5 m. The ridge + river spur rule stays `RoadPlanTests.Spur_Adversarial_RidgeGap_RiverFord` (passes).
  Logs: `Logs/TerrainGen/roads271b/*.txt`.
- SUITE=all: PASS 1309 FAIL 0 SKIP 39 (`Logs/overnight/271b/suite_all.out`). No baseline SUITE=all was run before the change (it was mid-task on resume); the last fast suite was 1211/0 (270c).
- Launch: 2 launches, seed 42, -tod 12, 4 fixed poses, 60 s wait (`Logs/overnight/271b/shots.sh`, `look_off.out` / `look_on.out`, `player_*.log`).
  | rule 11 row | -roads 0 | -roads 1 |
  |---|---|---|
  | process peak | 2,175.4 MB | 2,220.9 MB (+45.5, inside +50 budget) |
  | GPU body pool peak / refused | 203,983 / 0 | 204,045 / 0 |
  | CPU pool peak / valve | 476,553 / 484,500 | 476,565 / 484,500 |
  The +45 MB is most likely run-to-run noise: the section is 140 KB and no buffer was added. It was not interleaved, so not proven.
- Flag (not measured, rule 10): shell chunk generation printed 75-80 ms per chunk (off) vs 99-106 ms (on), and ON stored fewer shell 3 chunks in the 60 s waits.
  ON ran second on a fanless chip (order effect, the same as tasks 27/28). The per-column work is one grid read. Check it at the next performance milestone with an ABBA pair.
- P2: no pass added or changed. P4: buildings 102 -> 102. Trees in the 388 road cells (seed 42): 1,868 -> 1,771. 111 trunks within 2.5 m were dropped; neighbours filled 14.
  Slice (rule 14): world-gen content, no draw slice, takes nothing from tier A. Not HEAVY.
- Looked at all 8 shots. Forest: a red-earth path runs from mid-frame into the savanna trees; the foreground sand is not on the path.
  Ford: the right bank turns from dark mud to the path's red earth down to the waterline, and the water is unchanged.
  Town entry: almost no visible change; the path soil there is nearly the same orange as the ground around it.
  Overhead: two thin brown lanes leave the town disc, N through the forest (a clear cut line between trees) and S across the meadow. Both stop at the disc edge (streets are step 2).

## Unfinished / next
- Step 2 (271c, queued): square + streets. The forest pose is savanna, not a dense forest (it was picked by tree density on spur pieces). The town entry pose shows little.
  A better entry shot comes with step 2's streets. Not queued (measure-only): an ABBA shell-generation timing of `-roads 1`.

## For the doc
- Path network in the world (seed 42): 13.4 km, 1,456 pieces, a 140 KB section in the town plane, built in 48-670 ms at start-up (`Logs/overnight/271b/player_on.log` [Roads]).
- Memory `-roads 0 -> 1`: peak 2,175 -> 2,221 MB (+46, budget +50). GPU pool peak 203,983 -> 204,045, refused 0 -> 0. CPU pool peak 476,553 -> 476,565.
- Trees dropped (seed 42): 111 trunks within 2.5 m of a path; net 1,868 -> 1,771 in the 388 road grid cells (`Logs/TerrainGen/roads271b/trees.txt`).
- Path rules on seed 42's centre lines: 92 % soil path. 1 % over 30 deg shows its own ground (no path), and 1 % under water is untouched.
- `Screenshots/271b/town_overhead_on.png`: about 140 m over the first town, sun behind. Look top centre for the thin brown lane cut N through the trees.
  Bottom left has the second path S across the meadow. Both end at the town disc; flip with `_off` in the viewer.
- `Screenshots/271b/path_forest_on.png` vs `_off.png`: savanna at eye level. The red-earth path is mid-frame, running away from the camera toward the trees; it is absent in `_off`.
- `Screenshots/271b/path_ford_on.png` vs `_off.png`: a river bank at eye level. In `_on` the right half of the bank is path red earth down to the water; `_off` shows dark mud there.
  The water and the bed are unchanged. Full-size flip viewer: `Screenshots/271b/viewer.html` (Space flips on/off).
