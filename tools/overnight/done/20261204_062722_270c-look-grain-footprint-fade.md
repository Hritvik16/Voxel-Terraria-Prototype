# 270c-look-grain-footprint-fade
Model: opus
Requires: 270b-look-skyfill-settles
Approval: OWNER 2026-11-28 (chat): "go with all your suggestions" = Q-270 P2 after P1.
Look task. Image-stability metrics + memory rows, NOT frame timing.
## Do
1. Prove the share first: the `grain0` capture arm 270 could not run (read 270's HANDOFF "Not done"; `Builds/Playground.app` may hold an
   inert grain switch from that attempt -- rebuild with BUILD=1). Still camera, town 16 deg + forest_eye: play vs grain0 vs j0.
2. If grain0 removes a real share of the FSR-3 jitter residual: fade the per-voxel white-noise grain (`CSMainBody` `grainAmt`) to 0 as the
   voxel's screen footprint drops below ~1.5 render pixels (t x 2tan(fov/2)/rows; C# already has voxPerPxPerVox). Switch `-grainfade 0` = old.
   Near voxels must keep their grain exactly (compare a near crop byte-for-byte or by metric).
## Outcomes written BEFORE running
- grain0 removes >= 30 % of still flicker at town 16 deg -> build the fade, default ON in play if near grain is unchanged and flicker drops.
- grain0 removes < 30 % -> do not build; report the measured share and what is left (FSR 3 residual on geometry edges), STOP_FOR_OWNER.
## Acceptance
Fast suite green; memory rows vs OFF; flip viewer play vs fade (full size) incl. a near-ground crop proving the grain look is kept. TASKS.md.
## For the doc
Share table, 2 captioned pictures, verdict.
