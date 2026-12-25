# 244-sun-steps-counter

Model: opus

Approval: owner, 2026-11-19, Q-AT D4 and "queue something for overnight". Prepares levers F4 and F6 of `PERF_SLICE_BUDGETS.md` sec. 6: sec. 4 / P5 of the
admission rule needs a rays/steps-per-frame counter, and `PERF_SLICE_BUDGETS.md` says the F4 decision needs "a sun-steps-per-ray counter at forest_eye vs
walk_near". Capture-only code; no timing, no idle Mac needed.

## Do
Add a capture-only counter (a switch that is OFF in play and rigs; allocated only when on) that records, per frame at a fixed pose: primary / sun / sky
rays traced, steps taken, and the average and p95 steps per ray, split by distance band (0-10, 10-40, 40-82 m). Print it in the capture report.
Read the GPU buffer asynchronously (no stall, see the HUD readback bug in KNOWN_ISSUES). It must not change any pixel (hash-identical with the switch
off AND on). Pass card per rule 12 (it is a capture-only pass: say so, GPU bytes added, `-costarms`-style switch).
Run it ONCE at forest_eye (noon and 16 deg) and walk_near (16 deg), `-quality high -renderrows 432`. Report the counts and the steps-per-ray table, and say
which row of F4/F6 the numbers support. Counts only: do NOT quote any frame time from these launches.

## Acceptance
Fast suite green; image hash identical on vs off; the table; memory vs OFF (rule 11). Commit. Doc report newest first.
