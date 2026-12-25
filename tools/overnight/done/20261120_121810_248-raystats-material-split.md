# 248-raystats-material-split

Model: opus

Approval: SUPERVISOR 2026-11-20, experiment E1 of `WORLD_FILL_BUDGET.md` sec. 5 (task 246; owner question Q-246e recommends it; queued now because it is
capture-only and changes nothing in play -- never-idle rule). The owner uses the Mac all day: counts only, NO frame times (rule 10).

Do exactly E1 as written in `WORLD_FILL_BUDGET.md` sec. 5 ("E1 -- 246a-raystats-material-split"): add a primary-hit material class to RayStats
(leaf / wood / ground / other; 4 more counters per distance band, only under `VE_SHELL_DIAG` like task 244, play kernels unchanged and still under 31
Metal buffer slots -- check `KernelHealth`), print porous vs solid screen coverage per band, re-run 246's 4 tree arms at forest_eye 16 deg (4 launches,
counts), and re-derive the solid-content rate of sec. 1b.3 from direct coverage instead of decomposition. Tests: a `RayStatsReportTests` twin of
the new bins; fast suite before and after.

Update `WORLD_FILL_BUDGET.md` sec. 1b with the measured numbers (say plainly if the estimate per 1 % of screen moved). Memory per rule 11
(capture-only: expect +bytes only). Pass card per rule 12 (capture-only). `## For the doc`: the coverage table per band and arm, whether the
"1.3-1.8 ms per 1 % of see-through screen" estimate holds, one image only if it shows something new.
