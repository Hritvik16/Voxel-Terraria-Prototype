STOP_FOR_OWNER
271 towns + roads PLAN: done, prototype as map renders (test-side, nothing in the world). **4 look questions, Q-R1..Q-R4 below; (a) is recommended for each.**

## Questions (each with its picture)
- **Q-R1 path and street colour.** (a) paths are 3 m of worn dirt in the biome's own soil (forest Loam brown, jungle Mud, savanna RedEarth, desert PackedSand,
  snow PackedIce, badlands Hardpan), and streets + square are Gravel in every biome; (b) Gravel everywhere; (c) biome soil everywhere.
  Picture `Screenshots/271/pair_town_42.png`. Left = today. Right = the plan: the dark brown path comes in from the SW and N, the light streets and square are in the middle.
- **Q-R2 square size.** (a) keep the prototype's: town 24 m, frontier town 20 m, village 12 m; (b) smaller, 16 / 14 / 10 m; (c) a 32 m town square (room for a well or market later).
  Pictures `pair_town_42.png` and `pair_village_42.png` (right half, the light square in the middle; the red hall faces it).
- **Q-R3 waymarks where a spur leaves a route.** You said "junctions + entries". A village's spur leaving a route is also a junction: seed 42 has
  4 route x route junctions + 8 spur turn-offs + 17 settlement entries. (a) a cairn at route x route junctions, and a SIGNPOST (pointing to the village) at turn-offs;
  (b) a cairn at both; (c) route x route only, turn-offs unmarked. Picture `pair_island_42.png` (right half: white dots = route x route, yellow = turn-offs, magenta = entry signposts).
- **Q-R4 waymark style.** (a) cairn 0.8 m wide x 1.2 m tall of stacked biome rock; signpost a 2.2 m wood post with 1 board per direction; (b) bigger cairns (2 m, visible from far);
  (c) signposts only. No picture yet: the kit parts are step 4 (a QA shot comes with them).

## The plan (build order; every step behind `-roads 1`, default OFF until you approve the look)
1. **Paths in the world.** Move `RoadPlan` into `Assets/TerrainGen/Roads.cs`; it runs in `WorldMap.EnsureTowns` (managed, once per world, 0.2-0.25 s).
   The segments go into a new section of the TOWN PLANE, which already reaches every consumer (LOD 0, shells, point query, far band), plus a 64 m grid index.
   Carve: a new GroundRules "path" slot (material, Q-R1) out to 1.5 m +-0.3 m worn-edge noise, plus a 1-voxel (0.1 m) dip on the middle 2 m (in `Towns.Apply`).
   Slopes: route lines are already eased (pass slope 22 deg). Spurs avoid Climb (x5 cost). On > 30 deg the steep slot wins, so the path shows as bare rock there (2 % of seed 42's path).
   Trees: a tree whose trunk is within 2.5 m of a path centre line is dropped (per tree, not per 8 m cell, so no wide cut lanes). 48-73 % of the path runs through tree cells.
   Water: no path material under water. River crossings are fords (step 3).
2. **Square + streets** (this prototype's layout): Gravel streets / square, buildings re-placed along the streets, the same programs (Q-T2).
3. **Crossings:** at river cells, stepping stones of biome rock where the water is <= 0.6 m deep; otherwise a plank bridge (kit wood).
   Seed 42: 36 sampled river crossings, seed 7: 31. These are 2 m samples, so a path running beside a river counts more than once. Step 3 dedups them.
4. **Waymarks** (Q-R3 / Q-R4): 2 new kit shapes in the building section, under 50 voxels each, ~30 per island.
5. **More building shapes** (Q-T3, after streets). Interiors and biome looks later.
**Cost (rule 11, est.; measured from step 1's launch):** CPU: about 2 k segments x 5 ints + the grid, under 0.2 MB. GPU: 0 MB and no new pass (generated voxels,
existing GenMats). Bricks: a path recolours or dips surface bricks that already have a body, so pool refusals are not expected to rise. Streaming: one grid lookup per
column. Slice (rule 14): world-gen content, no draw slice. P4: buildings 102 -> 104 (seed 42), 96 -> 96 (seed 7); fewer trees along paths (counted in step 1).
**Tests for step 1:** OFF byte-identical (FNV pins as in TownTests). LOD 0 / shell / point agree on path voxels. The ridge+river test below. Forest: no trunk within 2.5 m.
Steep: no path material on a > 30 deg cell. `SUITE=all`.
**Risks:** streets are axis-aligned (the kit has 4 rotations), so a path meets them at an angle at the disc edge.
Seed 7 keeps 2 parallel ways ~60 m apart: kept on purpose, your "several options" route rule.
The far band (8 m map) shows no path. Cairn count depends on Q-R3.

## What changed
Commit `51a34da`: `Assets/TerrainGen/Tests/RoadPlanTests.cs` (new; `RoadPlan` + 2 tests). TASKS.md paragraph. `Screenshots/271/table271.txt`, `marks_42.txt`, `marks_7.txt`.
No generator file was touched, so `SUITE=all` was not needed. Fast suite PASS 1148 FAIL 0 SKIP 24 (`Logs/overnight/271/suite_fast.out`). Filter runs: `Logs/overnight/271/filter*.out`.
Prototype fixes found on the way (all now in the plan's rules):
- spur points landing exactly on a disc edge recorded no entry;
- a spur climbed a ridge rather than take a 100 m detour (now Climb x5);
- diagonal steps and smoothing grazed ridge corners;
- braided routes made 9 fake junctions (now snap 30 m + hysteresis + no chords);
- route ends in one easy area were not joined (seed 7 had 4 separate networks; now 1).
**No in-world eye-level shot:** carving in-world IS step 1 (generator code, GroundRules slot, tree rejection, agreement tests, SUITE=all, a launch), so it was not "cheap".
Today's eye-level town for comparison: `Screenshots/195a/town_eye_default.png`.

## For the doc
- Path network (prototype): seed 42 13.4 km, seed 7 9.2 km; 14 of 14 settlements on ONE network on both seeds (before the area-link fix seed 7 had 4 pieces) -- `Screenshots/271/table271.txt`
- Buildings kept: 102 -> 104 (seed 42), 96 -> 96 (seed 7); all 17 / 9 / 6 per town / frontier / village on street frontage
- Waymarks: seed 42 4 junction cairns + 8 turn-offs + 17 entry signposts; seed 7 1 + 13 + 13
- Path steeper than 30 deg: 2 % (seed 42), 0 % (seed 7); through tree cells 48 % / 73 %
- Memory (est.): < 0.2 MB CPU, 0 MB GPU, no new pass
- `Screenshots/271/pair_island_42.png` -- left = today (cyan = route corridors); right = the paths (brown), white / yellow / magenta dots = junction cairns / turn-offs / entry signposts
- `Screenshots/271/pair_town_42.png` -- 150 m around the first town, left = today's rings of houses, right = square + main street N-S + side street W, buildings face the streets, the red hall on the square
- `Screenshots/271/pair_village_42.png` -- a village: right half, the SW path fords the river (blue) before the entry signpost; one street, a 12 m square
