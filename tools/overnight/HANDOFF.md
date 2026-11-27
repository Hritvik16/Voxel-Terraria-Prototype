# 267 playtest hub: DONE. F7 Playtest menu (+ F6 button): 14 go-to stations from world data, test yard, toggles; `PLAYTEST=1 ./run-play.sh`.

## What changed (commits 28bb491, 2d048b4, 53d6e73, 570cf4e on engine-phase)
- `Assets/CoreEngine/Gameplay/PlaytestStations.cs`: nearest instance per kind from the map / record sites / tree plane / stamps / fluid
  pockets / ore cells (no coordinates), stand on a dry exact column on the sun side, `TryLand` (task 32d rule + within 2 m of map ground).
  Resume fix: towns/villages are now viewed from just OUTSIDE the site edge (the first town still faced a house wall at arm's length).
- `PlaytestYard.cs`: 16 x 12 m pad beside the start (pool, lava | water tray with sand + snow, 6 m wall + 2 torches, 12 m pillar, sand
  pile, 8 dig cubes loam -> bedrock), written through EditService, idempotent rebuild. Resume fix: the slab under the 0.2 m floor is
  fill-only (writes air/fluid, leaves solid ground): 855,677 -> 228,354 voxels written.
- `PlaytestMenu.cs`, `Playground.Playtest.cs`, `Playground.PlaytestDemo.cs`; hooks in Playground/Vitals/FlyCamera/SettingsMenu; run-play.sh
  `PLAYTEST=1` + KEYS F7 line; TASKS.md paragraph; `tools/playtest267-sheet.py`. Sun cache row uses `SetSunCacheLive` (269's note).
- Only play-settings runs add the menu; rigs / capture runs never build the yard (identity gates untouched). No generator / frozen API change.

## Evidence
- Fast suite before PASS 1145 FAIL 0 SKIP 24 (`Logs/overnight/267/fast_before.out`), after the same (`fast_after.out`).
- Own tests (SUITE=all filter, `own3.out`): seeds 42 and 7 each 14/14 kinds found, every stand = column top, dry, lands with body room,
  town/village stands outside every site, ore seam has ore; yard: exact voxels via the edit path, rebuild writes 0, a dug hole refills.
- Launch `BUILD=1 ./run-play.sh EXTRA="-playtestdemo"` (`Logs/overnight/267/player_on3.log`): all 14 stations landed, 0 "NOT landed".
- Not shot: the `PLAYTEST=1` start itself (it is YardGo(Front) + Open, the same calls the demo shoots). Seed 7 is proven by tests, not stills.

## Feature table (feature | before | now)
- walk/jump/double jump/glide | keys, find a summit | GO TO Summit (glide off) + card | climb | find a cliff | GO TO Cliff, yard 6 m wall
- grapple | find a roof/wall | yard 12 m pillar, Town | swim/dive | find water | yard pool, Lake shore, Sea shore, River ford
- dig/place, tool tiers, cube sizes | Survival keys | yard dig cubes (one per pick tier), Give all (emberstone pick + every block)
- creative brushes, vents/fluids/sand, bomb/chaos/shoot | F6 Creative + keys | PLAYER Creative row; yard tray / sand pile; keys on the card
- reactions | pour by hand | yard lava | water tray (sand, snow in the lava) | ores | dig blind | GO TO Ore seam (cliff vein)
- rivers / see-through liquids / waterfalls | fly around | GO TO River ford, Waterfall / drop, Lake shore | trees | GO TO Forest
- towns / villages | dev map + fly | GO TO Town, Village | caves | unknown | GO TO Cave mouth | odd fluids | unknown | Lava / Oil-honey-acid / Quicksand
- torches + torch flood at night | place + L | yard "Torches at night"; FEATURES Torch light flood/point | clock | N/M/L/P | CLOCK row
- far band C, sun cache F6, shells F6 (boot) | keys/F6 | FEATURES live rows (shells shown as boot-time) | god mode / fly | none / Tab | PLAYER row
- dev map (O), dash/slide/wall run/jump: keys only (help F2 / card text); not findable yet: none (all 14 kinds exist on seeds 42 and 7)

## Memory (rule 11), seed 42, STEP 14 line 90 s after the start pose (yard built in ON)
- process peak: ON 2,610.4 MB vs OFF 2,609.9 / 2,630.5 MB (two OFF launches) -> about 0, budget +50 met. Process now: 2,366 vs 2,280 / 2,292.
- GPU body pool peak 254,400 (full) in all; refused ON 350 vs OFF 437 / 605 -> not up. CPU pool peak 492,034 vs 492,179 / 490,674.
- Before the fill-only fix (`player_on2.log`): 855,677 voxels, peak 2,688.9 MB (one launch; spread is 141 MB, but the 3.7x write cut is real).
- Logs: `player_on3.log` / `player_off2.log` / `player_off3.log` in `Logs/overnight/267/`.
- Rules 12/14: no GPU pass added or changed (IMGUI panel only while open); content = 228k yard voxels, only when the yard is asked for.
  Slice: dev tooling, takes from no tier A slice. Not HEAVY.

## Left / next
- Lava pond still (`st_11_LavaPond.png`) was taken 10 s after a 23 s stream wait 1.9 km out: coarse far terrain behind the lava strip.
- `Assets/Scenes/Playground.unity` shows id-only churn from the scene builder: NOT committed (not this task's).
- `tools/overnight/blocked/267-playtest-hub.patch` is applied and committed; the supervisor can delete it. Old stills: `Screenshots/267_old`, `267_run2`.

## For the doc
- Stations: 14 / 14 kinds found on seed 42 AND seed 7 (tests), 14 / 14 landed in play (`Logs/overnight/267/player_on3.log`).
- Yard: 855,677 -> 228,354 voxels written (fill-only slab), built in 202 ms, rebuild of an untouched yard writes 0.
- Memory ON vs OFF: peak 2,610 vs 2,610 / 2,631 MB; GPU refusals 350 vs 437 / 605; CPU pool peak 492,034 vs 492,179 / 490,674.
- `Screenshots/267/playtest267_sheet.png` -- contact sheet: row 1 the menu, yard front / above / midnight torches; then the arrival card
  and every station (town and village from outside, forest with the yard in the distance, ford, waterfall, lake, sea, summit, cliff,
  cave mouth, ore seam over water, lava, oil pond, quicksand). Full size: `Screenshots/267/viewer.html` (left/right, Z zoom).
- `Screenshots/267/menu.png` -- the Playtest panel: GO TO rows with distances, TEST YARD, PLAYER (God mode ON lit), CLOCK, FEATURES.
- `Screenshots/267/yard_above.png` -- the yard from above: dig-cube row (left), lava | water tray and pool (right), sand pile (front).
