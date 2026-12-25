# 275-roads-step3-crossings
Model: opus
Requires: 271c-roads-step2-square-streets
Approval: OWNER 2026-11-28 (chat, on task 271's plan): "go with all your suggestions". Step 3 of that plan. Queued by the supervisor
2026-12-05 (owner going to sleep: "continue the voxel queue").
Terrain-generator task: `SUITE=all` before and after.
## Do
Step 3 of 271's plan: river crossings on the paths, behind the same `-roads 1` (default OFF; OFF byte-identical).
At river cells: stepping stones of biome rock where the water is <= 0.6 m deep; otherwise a plank bridge (kit wood).
Dedup crossings: 271's counts (36 on seed 42, 31 on seed 7) are 2 m samples, so a path running beside a river counted more than once.
Do not change the water, the river bed outside the crossing parts, or the routes. LOD 0 / point query / far query / shells must agree.
Fix must be derived from the river data and proven on an adversarial case (oblique crossing, path running along a river, deep wide
water, water near 0.6 m, river on a slope or waterfall lip), not tuned to these seeds. If a design choice appears that the plan does
not cover and that changes the look noticeably, pick the simplest reversible one and list it for the owner.
## Acceptance
SUITE=all green; memory rows vs OFF (rule 11); crossing counts per kind on seeds 42 and 7; pictures at eye level, midday, sun behind the
camera: a stepping-stone ford, a plank bridge, and a 150 m overhead; off vs on flip viewer. DONE unless a test or budget fails.
## For the doc
Counts, cost rows, 3 captioned pictures.
