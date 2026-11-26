# 271-plan-towns-roads
Model: opus
Approval: OWNER 2026-11-26, answers Q-T1..Q-T4 all (a):
- Q-T1 (a): a worn dirt path 3 m wide along each route between settlements, widening to a street inside towns; carved into terrain
  (owner OK given by answering); "small terrain change, no new GPU cost".
- Q-T2 (a): keep the sizes (town 17 buildings in a 64 m circle, village 6, outpost 2); add a central square + 1-2 streets per town.
- Q-T3 (a): streets and square first, THEN more building shapes (today only hall, house, hut). Interiors and biome looks later.
- Q-T4 (a): small waymarks (stone cairns, a signpost) only at route junctions and where a route enters a settlement; none on straights.
Planning task: a plan + prototype pictures, then STOP_FOR_OWNER. Terrain-generator work: `SUITE=all` before/after if any generator code
is touched (a prototype behind a flag default OFF is allowed; nothing default-ON in this task).

## Do
1. Read the current site planner / routes / town layout code (tasks 184, 187, 195a and their TASKS.md paragraphs) and write the plan:
   how the path is derived from the existing route records (no hand-placed coordinates; owner rule: exact + data-derived, proven on an
   adversarial case: steep slope, river crossing, a route through a forest), how it is carved (material only, or a 0.1-0.2 m dip;
   slope limits; bridges/fords where it meets water), how the square and streets are laid out from the town's footprint and buildings
   re-placed along them, where waymarks go, the build order of steps, each step's memory/streaming cost (rule 11), and tests.
2. Prototype step 1 (paths + square/streets layout as MAP RENDERS, and if cheap, carved in-world behind `-roads 1` default OFF):
   seed 42 and seed 7 island maps with paths, a 150 m town view and an eye-level street view, off vs on.
## Acceptance
Plan in the HANDOFF (steps, costs, tests, risks). Pictures listed with captions that say what to look at. SUITE=all green if generator
code changed. STOP_FOR_OWNER: 2-4 specific look questions (path width/colour, square size, waymark style), each with its picture.
## For the doc
The plan summary, the off/on pictures, the questions.
