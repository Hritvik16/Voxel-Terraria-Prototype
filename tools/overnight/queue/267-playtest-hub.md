# 267-playtest-hub
Model: opus
Approval: OWNER 2026-11-26 (chat): "queue a task to make playground easy for dev playtesting. I want to be able to test all features
in an easy seamless way." Gameplay/tooling task, no engine format or frozen-API change. Not a performance task (no timing arms).

## Why
Today `./run-play.sh` drops the owner on the full tg2 island. Features are spread out and keyed across F1-F6 + ~40 letter keys
(see the KEYS block in run-play.sh); some need Creative (F6), some need a time of day, some need flying to an unknown spot.
The owner wants to try EVERY feature quickly, without knowing keys or coordinates.

## Do
1. **Inventory first.** List every player-facing feature in play from `run-play.sh`'s KEYS block, `TASKS.md` (the `-*demo` flags each
   name the feature's test shots) and `Playground.RegisterDefaultToys`: movement (walk, double jump, dash, climb, slide, glide, grapple,
   wall run/jump, swim), survival dig/place/inventory/cube sizes/tool tiers, creative brushes, vents/fluids/sand, bomb/chaos/shoot,
   reactions, ores, rivers/lakes/see-through liquids, trees, towns, torches + torch flood at night, day clock, far band, shells, dev map.
   Write it as a table in the HANDOFF (feature | how to reach it today | how to reach it after this task).
2. **A Playtest menu** (F7, and a button on the F6 menu): one panel, grouped by category, every row one click:
   - **Go to** stations: each teleports to the NEAREST real instance found from the world's own data (map/site records the generator
     already has: forest, town/village, river ford, waterfall/drop, lake shore, summit to glide from, cliff to climb, cave, ore seam,
     lava if any), lands on a dry safe column (task 32d's rule), faces the subject, and sets the time of day where it matters (torches ->
     night). No hand-typed coordinates (owner rule: no terrain-specific engineering; must work on another `-worldseed`). Prove it on
     seed 42 AND seed 7.
   - **Test yard** next to the start pose (R): built through the normal edit path (`IEditService` / `ChunkStore.SetVoxel`, CPU is the
     sole writer), never by generator changes: a water pool + a lava/reaction tray, a 6 m climbing wall, a grapple pillar, a sand pile
     and a dig block showing each material tier. Placed on the nearest flat area by the same data rule. Rebuild button.
   - **Toggles**: Survival / Creative, give all items + tools, god mode (no damage, infinite stamina), fly, clock pause / noon /
     golden hour / midnight, and the existing feature switches (shells, far band, torch flood, sun cache) as live rows where they are
     live already. Each row shows its key if it has one.
   - **Feature hints**: when a station is chosen, a short 1-2 line card (what to try, which keys), auto-hiding after ~8 s.
3. `run-play.sh`: `PLAYTEST=1 ./run-play.sh` (or `-playtest`) starts at the test yard with the menu open once; plain play is unchanged.
   Rigs and capture runs never build the yard or show the menu (identity/hash gates untouched).

## Acceptance
- EditMode: tests for the station finder (finds each kind on seed 42 and 7, or reports "none in this world" without crashing; landing
  column is dry and not inside rock) and for the yard builder (exact voxels written through the edit path; rebuild is idempotent).
  Fast suite before and after; green.
- Screenshots (HANDOFF lists paths; look at each): the menu open; every station's arrival view on seed 42 (one still each, midday unless
  the station sets night, sun behind the camera); the test yard from two angles. A contact sheet + the full-size viewer.html pattern.
- Memory (PREAMBLE rule 11): process peak and GPU body pool peak/refusals with `-playtest` vs without, from the launches the shots
  already do. Budget: refusals not up, peak +50 MB.
- TASKS.md paragraph; run-play.sh KEYS block gains the F7 line.

## Rules
Do not change frozen APIs, the D.1 delta format, generator code or rig behaviour. If a station kind has no generator data to find it
from, list it as "not findable yet" in the HANDOFF rather than hard-coding a spot. Commit in steps by path.
`## For the doc`: the feature table, the contact sheet path, the memory rows.
