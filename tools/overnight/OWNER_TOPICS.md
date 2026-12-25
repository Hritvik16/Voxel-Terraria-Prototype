# Owner discussion topics (owner, chat 2026-11-13) -- NOT queued; discuss first

Doc: "Queue decisions" tab "Talks to have" (https://claude.ai/artifact/DrfR6aQJHYmhnQ2Syu33Hq#a374ceba-3968).
Each topic gets a short brief with pictures before the talk (a planning-only task that writes a Claude Doc is allowed,
SUPERVISOR.md "Writing a task file"). Order of work stays look -> perf -> placement (2026-11-05).

1. Trees / flora (LOOK). Owner dislikes current trees: "look like a child drew them, not natural", no space between leaves.
   Explore realistic tree algorithms (space colonization, L-systems...) and real trees as reference; per-biome unique trees.
2. Builds / villages / towns / cities (PLACEMENT). More terrain-agnostic: flatten only each building's footprint; buildings
   joined by roads/paths = village; more buildings + rules = city. Towns/villages across the map with routes between them,
   instead of or in addition to tying terrain to difficulty. Much more building variety (WFC, other procedural methods).
3. Performance (STAGE 2). Owner fears stable 30 fps on the M1 Air needs serious graphics cuts, which they don't want; also
   high res doesn't yet feel "cinematic". Brief: biggest per-frame costs, look-keeping options, look-costing options, honest
   feasibility; what "cinematic" means (reference pictures).
4. Polish (LOOK): reflections in water, metallic shine, reflections on ores.
5. Stamp rundown: ANSWERED in the doc tab (Stamps.cs kinds + chances, 3 singletons, ledges, cavern mushrooms).
6. What's left before character creation + gameplay loop: object placement and everything else to finish first.

## Decided 2026-11-13 (chat), topic 3 performance
P1 (a) the M1 Air is the MINIMUM machine (30 fps on a lower preset; full look for stronger machines). P2 (a) split the
drawing into separate render steps now, before reflections / more light (design doc first). P3 (a) a frame budget per
feature. P4 cinematic references: modded Minecraft shader packs, Lay of the Land (Tooley; 0.1 m cubes; YouTube devlog).
-> task 199 (plan only: presets, budget, render-steps design, look techniques, owner questions).

## Decided 2026-11-13 (chat), topic 1 trees
T1: 0.1 m cubes, closer to REAL trees (banyan, massive redwood); 5-6+ types as the biomes need; recognizable but each
unique. T2: wants to SEE example end products before picking a method. T3 (a) 2-3 species per biome. T4 (a) trees first,
bushes/grass/flowers later. -> task 200 (examples only, behind a gallery flag; world unchanged; questions after).

## Q-AA answered 2026-11-13 (doc): (a) pools ON -> task 201. Owner: "fine for now but these need to be more like ponds"
-> a LOOK talk item (what makes a pond: outline, shallow edge, reeds/plants, size range) before any shape change.

## Decided 2026-11-13 (chat), topics 2, 4, 6 and ponds
- Towns (PLACEMENT stage; no build task yet -- goes into the game-design doc 202, then a towns plan):
  V1 (a) flatten only under each building; slopes get foundations / steps / stilts / terraces.
  V2 (a) streets first: paths grow from the route along easy ground, buildings line them; city = more rules (square,
  districts, walls, castle on high ground). V3 (a) buildings made by rules (footprint -> floors -> roof -> biome materials
  -> details), WFC for facades / interiors; fits any ground (cliff buildings). V4 (a) keep the danger map; routes become
  the roads between towns; towns are safe stops; land off the roads stays wild.
- Reflections: R1 (a) water reflects sky AND land. R2: ores + metals, ice, polished stone shine; "wet rock" DROPPED
  (owner: water is real 10 cm cubes) unless rain comes. -> added to task 199.
- Ponds W1: (a) irregular natural outlines -> task 203; (e) fed by streams -> task 204 (plan; flowing fluid touches the
  sim). FOR ALL FLUID POCKETS, every fluid.
- G1 (a): game-design doc now -> task 202 (plan). Checklist before characters (look -> perf -> placement -> characters)
  stood without objection.

## Added 2026-11-21 (owner, Q-250 answer)
- Foliage in general (grass stubs, ground cover, bushes, undergrowth): "Not yet. We need to plan and think about foliage like this in
  general." Task 250's voxel grass stubs stay OFF; no fringe look pass is queued. Prepare a short brief with pictures (250's stills,
  what each kind of foliage costs in memory / GPU bodies, how it ties to the trees talk) before the talk.
