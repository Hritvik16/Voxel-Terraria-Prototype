275 roads-step3-crossings: DONE. Paths now cross water: stepping stones of the biome's rock where the deepest water is <= 0.6 m, otherwise a plank bridge of the biome's kit wood. Behind `-roads 1`; OFF is byte-identical.

## What changed (commit 6e9eca7)
- New `Assets/TerrainGen/Crossings.cs`. Planned once per world, after the pocket plane (`WorldMap.EnsureCrossings`), so ponds and pond streams count as water too.
  Every column a path piece's centre line steps through is sampled (texel 1). An exact prefilter (`MaybeWet`) skips columns no water can reach.
  Wet = water over the ground, or a river lip. A run is a stretch of wet columns (dry gaps <= 2 m join it). Runs within 2 m of each other are ONE crossing (union-find); this is the dedup.
- Stones: a stone at least every 1 m, on wet columns only, each 0.1-0.2 m above its OWN water (so they follow a slope or a lip step), buried under the bed.
- Bridge: a deck at the crossing's highest water + 0.4 m, 2.5 m wide, with rails (posts every 1.5 m, a 0.9 m top rail) and piers every 3 m down under the deepest bed.
  Each end runs on until the bank reaches the deck. On a low bank, the end ramps down 1:2 over dry ground.
- These are generated voxels laid over the terrain, like the buildings. Water, river bed and routes are unchanged (tested voxel by voxel).
  Engine: `OverlayBuildings(.., spec.Roads)` -> `OverlayCrossings` (LOD 0 + shells); `PointVoxel` (point query, FarQuery); `TownTop` (column top).
  The data is about 2 KB, stored in the road plane's free header slots [5..7]; older planes read as "no crossings".
- `-crossings 0` = capture/cost arm only (roads on, crossings off). `OverrideTownPlane` is for tests only. `TASKS.md`: one paragraph (Task 275).

## Evidence
- `SUITE=all`: before PASS 1312 FAIL 0 SKIP 40 (`Logs/overnight/275/suite_all_before.out`), after PASS 1326 FAIL 0 SKIP 41 (`Logs/overnight/275/suite_all.out`; wall 19m49s).
- `CrossingTests` (fast, synthetic adversarial rivers): perpendicular shallow; the threshold (6 voxels -> stones, 7 -> bridge); oblique deep crossing over a bend in the water (one deck);
  a path running ALONG a river and grazing its edge 5 times (10 runs -> 5 crossings); deep + wide (11 m); a slope with a lip step (stones at each level, deck over the highest);
  two paths 1.5 m apart (one crossing); low banks (ramps); shells.
- `CrossingChunkTests` (seeds 42 + 7, real worlds): prefilter exact (0 of 11,410 / 7,933 skipped samples wet); every wet centre column is under planks or within 1.2 m of a stone (0 missed);
  LOD 0 = Claim; only claimed voxels change; inert with roads OFF; FarQuery = chunk; shell 0 = Generate; shells 1-3 show the deck. Logs: `Logs/TerrainGen/roads275/crossings_<seed>.txt`.
- Counts (the player log matches the Editor): seed 42: 26 crossings = 4 fords (17 stones) + 22 bridges (183.8 m of deck, longest 16.7 m); 271's 2 m samples counted 36.
  Seed 7: 20 = 4 + 16 (longest deck 26.2 m); 271 counted 31. Deck ends: 42 + 28 land on the bank, 2 + 6 ramp down, 0 left hanging.
- Plan time: 72 ms in the player (IL2CPP); ~1.1 s in the Editor (Mono).
- Memory (rule 11), seed 42, first pose. `-roads 1` vs `-roads 1 -crossings 0`: peak 2149.9 vs 2176.8 MB (-27, noise); GPU body peak 251,809 vs 251,671 (+138); refusals 0 / 0;
  CPU pool peak 493,076 vs 494,263; valve 484,500 both; the crossing plan leaves the managed heap at 216.1 MB (used +2.9 MB, transient). Within budget, not HEAVY.
  (`Screenshots/275/lookreview_iso_xon.txt` / `_xoff.txt`)
- FINDING, not this task: `-roads 1` vs `-roads 0` costs a REPEATABLE +72 MB peak at this pose (2215.5 vs 2143.7, and 2223.3 vs 2151.4 in the ABBA repeat).
  The town + road plan grows the managed heap 138.5 -> 170.5 MB (`Logs/overnight/275/player_iso_xon.log`). That is steps 1-2's planning garbage. Worth a trim before roads go ON by default (owner/supervisor to queue).
- Pass card (P2): no GPU pass added or changed. P4: no trees or bodies changed beyond the +138 bodies above. Slice (rule 14): world-gen content, no draw slice; under 0.1 MB.
- Earlier interrupted attempt: `Logs/overnight/275/draft/` is that attempt's unused drafts. Not used, not committed.

## For the owner: design choices the plan did not cover (simplest reversible pick; say if you want another)
1. A river channel's middle is always >= 0.75 m deep by construction, so every path through a river gets a BRIDGE. The 4 fords per seed come from paths that graze a shallow river edge.
   Real stone fords across a river would need a shallower bed at the crossing. That changes the river bed, which this task was told not to do.
2. The deck stands low: 0.2 m of air over the water, 2.5 m wide, 0.9 m rails, piers every 3 m. Low banks get a 1:2 ramp.
3. Distance: the stones disappear from shell 2 and the decks from shell 4 (like the paths). The far band has no crossings (like buildings).
4. In snow the stones are basalt (dark), from the building kit's stone per biome.

## Next step
- Task 276 (roads step 4, waymarks) is queued next.

## For the doc
- Crossings: seed 42: 36 (271's 2 m samples) -> 26 deduplicated = 4 stepping-stone fords + 22 plank bridges; seed 7: 31 -> 20 = 4 + 16 (`Logs/TerrainGen/roads275/crossings_42.txt`, `_7.txt`).
- Deck: 183.8 m on seed 42 (longest 16.7 m); ends: 42 land on the bank, 2 ramp down, 0 hang.
- Cost: plan 72 ms in the player; memory peak 2176.8 -> 2149.9 MB (crossings OFF -> ON, noise); GPU bodies +138, refusals 0 -> 0 (`Screenshots/275/lookreview_iso_*.txt`).
- Images (all midday, sun behind the camera; flip viewer `Screenshots/275/viewer.html`, Space = OFF/ON):
  - `Screenshots/275/sheet275.jpg`: left = today, right = crossings. Row 1: the 16.7 m plank bridge from its side (rails, posts, piers in the river). Row 2: standing on the path, looking along the deck to the far bank.
    Row 3: a stepping-stone ford in snow (5 basalt stones along the shallow edge the path grazes). Row 4: 150 m overhead, the path running on across the stream below the waterfall.
  - `Screenshots/275/bridge_side_on.png`: the bridge in the middle of the frame. Look at the rails and the piers standing in the water.
  - `Screenshots/275/ford_on.png`: the dark stones in the lower middle, just above the waterline.
