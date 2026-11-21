# 253-solid-prop-memory-card: DONE (WORLD_FILL_BUDGET E4) -- 3.4-9.6 GPU bodies per 2-5 m prop, tier-0 steps DOWN; limit = density 2 (pool)

## What changed (commit 56e0ed1 + this HANDOFF fix-up, on engine-phase)
- `Assets/TerrainGen/Props.cs` (new): boulders (1-2 noisy BLOBs, the biome's rock) and fallen logs (a CAPSULE resting on the ground at both
  ends + optional branch stub, the biome's wood), one per 3.2 m prop cell, hash-picked 1 / 4 / 16 in 16 cells (levels nest). Local rules only:
  tree density plane != 0 (no sea / routes / features / sheer), dry, above sea, no stamp, slope <= 45 deg, logs on even ground, no town site.
- `TerrainSpec.solidProps` / `SolidProps`; `-solidprops 0|1|2|3` (DEFAULT 0). THE STAMP PATH = the tree gather: props are `Tree` entries
  (`shape` 0x40) appended LAST by `GatherTrees` / `PointTree`, primitives in the last (leaf) pass, so they fill only air the trees left and LOD 0,
  shells 1-3 and FarQuery agree. `TreeScratch.counts[2]` = props (`ShellChunk.TreeCount` stays trees only). `TerrainGenChunkSource.Props.cs`:
  flag, scratch sizes, `[props]` launch line, `PropsAround` (Burst, for tests). Shells 4+ / far band: none. No new pass, nothing stored per prop.
- Tests `SolidPropsTests` (3): OFF byte-identical (FNV `0xE514954A82BAAD25`, pinned from the code BEFORE the change, 11 chunks), bodies-per-prop
  table + only-air + nesting (Slow), point path + shells 1-3 agree (Slow). Runner `Screenshots/253/run.sh`, `props.py` -> `props.txt`.
- Docs: `WORLD_FILL_BUDGET.md` sec. 0 note, new 1b.7, sec. 2 row, **sec. 4 limit set from data**, sec. 5 E4 done; `TASKS.md` Task 253;
  `KNOWN_ISSUES.md` ShellFillJob entry extended.
## Evidence
- SUITE=all before **PASS 1228 FAIL 0 SKIP 39** (`Logs/overnight/253/tests_all_before.out`); after **PASS 1231 FAIL 0 SKIP 38** (`tests_all_after.out`; +3 = the new tests, the hash test no longer skipped).
- Bodies per prop (`Screenshots/253/bodies.txt`): forest_eye L2 boulder 3.8 / log 5.6 new GPU bodies; L3 3.4 / 4.9; savanna L2 6.7 / 8.4.
  ~2/3 of a prop's 13-22 bricks were already dense (ground surface). Sealed share 0 % (2-3 m props have no all-solid 10^3 brick box).
- Agreement (`agree.txt`): FarQuery = chunk on 95,942 points (41,942 prop voxels); shells 1/2/3 0 differ (9,788 / 1,612 / 202 prop voxels).
- Launches (16 deg, 432 rows, -raystats 1, 4 arms; `Logs/overnight/253/launch_p*.out`, reports copied to `Screenshots/253/costsplit_p*.txt`):
  forest_eye tier-0 steps 23.00 -> 22.68 / 21.66 / 21.31 M (-1.4 / -5.8 / -7.3 %), -46 / -83 / -55 k per 1 % of screen changed (leaf +305 k).
  props_close -0.26 / -0.38 / -1.68 M. walk_near unchanged (no props in its view). GPU in use 245,704 -> 246,412 / 248,583 / **254,321 (full),
  refused 0 / 0 / 4**. CPU pool peak 492-495 k at the valve, 0 `[valve]` lines. Process peak 2,509 / 2,641 / 2,585 / 2,561 MB.
- Crash: p1 (at its end) and the first p3 (mid forest_eye) died in the Burst `ShellFillJob` (null read, `Logs/overnight/253/*.ips`). Same frame as
  KNOWN_ISSUES' task-243 entry AND task 250's fringe-OFF launch (00:38), so it is pre-existing, reachable by default content. p3 re-run clean.
  The p3 re-run waited out the owner pause (09:03-10:03) before it launched; nothing ran during the pause.
- Stills looked at: `props_close_p0` (bare forest floor), `props_close_p2` (boulders + logs on the ground; one log runs THROUGH a birch trunk:
  props do not know the trees, trunk wins), `forest_eye_off_vs_2.jpg`, `forest_eye_p3` (stress carpet of props, no holes, nothing floating).
## Memory (rule 11) / pass card (rule 12) / slice (rule 14)
- Efficient design: props are a pure function of the cell (no instance list), reuse the tree gather (no new pass, no per-frame work), fill air
  only. Cost = their surface voxels: GPU +708 / +2,879 / +8,617+ bodies; refusals 0 / 0 / 4 (L3 over budget -> limit set at L2). Process peak
  +76 MB at L2 vs OFF: over the +50 default by the letter, but no order by density (L1 +132, L3 +52) and inside 248's 2,511-2,630 spread with
  fixed-cap pools; props add only gather scratch (KB). Read as noise, not proven. Default is OFF, so play is unchanged.
- No new GPU pass; HEAVY: no. P4: props are new content (counts above); tree counts unchanged. Slice: solid props take from D2's placement
  reserve: **4 MB / <= 7,800 GPU bodies per mirror box** (not 40 MB: the dense forest leaves only 8,696 free), ~0 ms (est.).
## Unfinished / next
- Owner, later (not blocking): sec. 4's old 40 k-body guess cannot be met in the dense forest; houses + props need a bigger GPU pool or fewer
  forest bodies. Named, not queued: a bug task for the ShellFillJob null read (now seen with default content); logs avoiding tree trunks.

## For the doc
- Bodies per 2-5 m solid prop: **3.4-9.6 new GPU bodies** (boulder 3.4-6.7, log 4.9-9.6; ~16 guessed), sealed 0 %. (`Screenshots/253/bodies.txt`)
- forest_eye 16 deg tier-0 steps: 23.00 -> 21.66 M at density 2 (**-5.8 %**), -46..-83 k per 1 % of screen: solid props make rays cheaper.
- GPU bodies in use at forest_eye: 245,704 -> 248,583 (density 2, refused 0) -> **254,321 full, 4 refused (density 3)**. (`Screenshots/253/props.txt`)
- **Limit set (sec. 4): <= 7,800 new solid-prop GPU bodies per mirror box = density 2 (~20-24 small props per 1,000 m2), or ~5-9 houses.**
- Image `Screenshots/253/forest_eye_off_vs_2.jpg`: left `-solidprops 0`, right density 2, same pose and sun. Look at the forest floor in the lower
  half: granite boulders and dark fallen logs on the grass, resting on the ground, nothing floating.
- Image `Screenshots/253/forest_eye_p3.png`: density 3 (the stress level that filled the pool), the floor carpeted with props.
