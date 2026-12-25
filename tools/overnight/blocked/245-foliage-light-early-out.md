# 245-foliage-light-early-out

Model: opus

Approval: owner, 2026-11-19, Q-AT D4 ("approve forest plan: one lever per task"); F3 (task 243) did not pay and 244's counters support F4 at low sun
(forest sun rays take 2.1x the steps of forest noon; 21-46 % stop on a leaf; 47 % of those steps are the shell continuation). Queued so the queue is not idle;
the owner may still answer Q-243 / Q-244 differently -- this task touches neither the crown fill nor the counters' meaning.

Lever F4 of `PERF_SLICE_BUDGETS.md` sec. 6: a sun / sky-fill ray that enters a leaf brick filled above a threshold counts as blocked (or accumulates a leaf
transmittance and stops near 0), so it stops marching through foliage.

Do:
1. Read `PERF_SLICE_BUDGETS.md` sec. 6 (F4 row), `tools/overnight/blocked/244-sun-steps-counter.HANDOFF.md` (the table), `PREAMBLE.md` rules 11-14.
2. Per-brick leaf density value, CPU-derived (single-writer invariant), as a SIDE BUFFER written at GPU-body upload (not a change to the Appendix A brick layout).
   The threshold and any transmittance curve come from the data (brick fill histogram of leaf bricks, `Logs/TerrainGen/trees243/histogram.txt`), not from
   tuning to one pose. Adversarial cases: a sparse brick, a full brick, a brick of one material with thin leaves, trunk next to leaves.
3. Shader: early-out for sun and sky-fill rays in the near march AND the shell continuation (244: 47 % of steps are there). Behind `-foliageout 0|1`, DEFAULT OFF.
   Play kernels must stay under 31 Metal buffer slots (see KNOWN_ISSUES top entry from 244); check with the kernel health test.
4. Tests: EditMode for the density value (oracle vs brute force), `SUITE=all`. Memory table ON vs OFF per rule 11 (+~0.25 MB expected; refusals not up, peak +50 MB).
5. Use 244's counters (`-raystats 1`) for ON vs OFF steps per ray at forest_eye 16 deg and noon, and walk_near noon (counts, NOT frame times; rule 10).
6. Full-size pictures, OFF | ON | 4x diff, forest_eye 16 deg and noon, oak_under, with a `viewer.html`; captions say what to look at (dappled light under crowns, crown shadow edges).
7. HANDOFF: pass card (rule 12), slice (rule 14), "For the doc" block, and the question "make foliage light early-out the default?" with your recommendation.
   If the side buffer turns out to need a layout change, STOP_FOR_OWNER with the amendment question instead of changing the layout.
No frame-time arms; the timing follows in task 238 / 239 on an idle Mac.
