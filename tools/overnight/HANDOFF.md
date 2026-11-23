STOP_FOR_OWNER -- the outcome written before running was met: **propose the cached sun shadow default ON** (8.18 sec. 6's go line).
At the worst pose (forest_eye, 16 deg sun) the sun step falls from 54.5 to 11.0 ms (12.2 ms with the sun clock running) and the frame
from 128-143 to 95 ms p50. walk_near is not slower; it is 1-3 ms faster. The price is the harder near shadow edges you accepted in Q-256 (a).
**Question Q-264:** (a) turn `-suncache` ON by default in play (one line; then a budget `--rebaseline` run, because every
sun / sky-fill number moves); I recommend this. (b) keep it OFF for now. (c) first 247d (shell maps), then decide.
Pictures: `Screenshots/264/forest_on_off.png` and the harder-edge crop `Screenshots/256/sheets/dapples_edge_crop.png` (both below).

# 264-perf-suncache-timed-abba: DONE (the default-ON proposal above). Commit `0906c2a`.
## What changed
- `Assets/Game/PlaygroundCapture.CostSplit.cs`: new capture-only arms `clock` / `clock_sc0`. These run FULL with the sun clock moving
  at play's 20-minute day through the run, centred on the pose's sun. With the clock paused (the cost split's normal state), the cache's
  slots never rotate, so the cache would look cheaper than it is in play. Nothing in play changes.
- `tools/overnight/budget_median.py --widen-memory WHO`. It writes the memory spreads of the 3 warm checks into PERF_BUDGET.json's global
  tolerances: process peak 50 -> **141 MB** (spread 140.8), refusals max(20, 10 %) -> **max(668, 10 %)** (spread 668). The source runs
  were task 261's 3 checks (`Logs/overnight/264/widen_memory.txt`). The baseline, the ms floors and BUDGET_COUNT are untouched.
- Driver `Logs/overnight/264/drive.sh`. Report `Logs/overnight/264/abba_report.txt`. TASKS.md paragraph. A result note in 8.18's header
  (the status stays DRAFT until you adopt it).
## Method (warm steady state)
- The warm-up was discarded (`Logs/tg2world_20261122_173122.txt`). After it came 4 launches back to back (walk, forest, jungle, night)
  and one walk rerun.
- Every launch ran `-suncache 1`, so FULL = cache ON. The OFF arms ran inside the same launch: `suncache_off` first and last (A...A),
  plus `<arm>_sc0` for each arm. Each X X pair was bracketed by FULL runs.
- Play flags, 432 rows, dev-kernel build (for the `[hist]` counters). No input and no pause during any timed path.
## Evidence (p50 ms; full table in the report)
| pose | ON | OFF | sun step ON / OFF | sky fill ON / OFF |
|---|---|---|---|---|
| forest_eye 16 deg | 95.3 (p95 123.5) | 128.2 / 143.1 (p95 173-188) | **11.0 / 54.5** | **5.0 / 19.8** |
| forest_eye 16 deg, clock running | 98.7 / 100.9 | 135.7 / 141.4 | ~12.2 / - | - |
| forest_eye noon | 86.6 / 88.6 | 101.8 / 102.8 | - | - |
| walk_near 16 deg (2 launches) | 31.4-31.9 (p95 61-64) | 32.0-33.4 (p95 72-76) | 8.1-9.4 / ~11.9 | noise > step |
| walk_near, clock running | 28.0-29.1 | 32.4-33.3 | - | - |
| jungle_eye noon | 66.0 (p95 87) | 71.4 / 73.3 (p95 99-100) | 9.4 / 15.7 | -3.7 / -2.8 |
| torch_camp night (tf_on) | 42.9 | 42.9 | - | ON 1.2 / OFF 0.5 |
- The OFF steps match the budget baseline (forest sun 54.7-57.2, sky fill 19.9; jungle sun 16.2; walk sun 10.7-12.9).
- Sky fill falls too: under the cache, the bounce leg reads the cache instead of tracing a ray (256's design).
- Build cost: rotation (clock running) adds +0.6 to +1.7 ms at the forest and +0.9 ms at the jungle.
  With the clock paused, the build is only F's refresh (560 lines/frame mean).
- `[hist]` sun-reuse key hit, ON vs OFF: forest 6.4 % vs 68.7 %, jungle 37.6 % vs 90.5 %. The cache looks up every pixel every frame
  and is still faster. Sky-fill hit rates are identical ON / OFF.
- Noise: both walk launches had the same noisy stretch (FULL 37-40 ms for 2 runs, in the sky-fill arms), so walk's sky-fill step is
  noise. Night pair 1 was noisy (FULL 66.9 -> 55); pair 2 is clean and equal.
- Fast suite **PASS 1139 FAIL 0 SKIP 24** (`Logs/overnight/264/fast.out`).
- Stills looked at: `forest_on_off.png`. In both rows, ON and OFF show the same crown shadows on the grass and the same trunks lit.
  There are no lit leaks.
## Memory (rule 11; ON launches vs the 261 OFF median)
- Process peak: max 2,583.4 vs 2,553.9 MB (+29.5, inside the old 50 MB tolerance as well). Per launch: walk 2,532 / 2,541 vs 2,469,
  forest 2,480.5 vs 2,422, jungle 2,543.6 vs 2,535, night 2,583.4 vs 2,552.
- Confounders: a dev-kernel build with -raystats, and launches 2-5x longer. 256 measured the cache at ~+0 MB process.
  Cache GPU 15.12 MiB.
- GPU body pool peaks match the baseline exactly (137,730 / 245,704 / 254,399 / 103,611). CPU pool peaks match too; 0 `[valve]`.
- Refusals: 0 at walk, forest and night. Jungle refused 14,701 vs 4,073, but per timed run the rate is the same: 588 vs 582.
  Refusals count up on each run's settle, and this launch had 25 runs vs 7. Not a cache effect.
- Rules 12/14: no new pass and no content change in this task (capture-only arm). The cache's pass card is 256's.
  Slice: tier A's sun slice at the forest goes from ~55 to ~12 ms (measured).
## Next
- Q-264 above. If (a): a one-line default flip plus a budget `--rebaseline` run (idle Mac). 247d (shell maps) can follow.
- For the supervisor: jungle refusals are a per-run count, so they are only comparable between launches with the same arm count.
## For the doc
- Forest_eye 16 deg (worst pose), cache OFF -> ON: **sun step 54.5 -> 11.0 ms** (12.2 with the clock running), **sky fill 19.8 -> 5.0 ms**,
  **frame p50 128-143 -> 95 ms**, p95 173-188 -> 124 ms. Noon: 102 -> 88 ms (`Logs/overnight/264/abba_report.txt`).
- walk_near 16 deg: 32.0-33.4 -> 31.4-31.9 ms (clock running 32.4-33.3 -> 28.0-29.1); jungle noon 71.4-73.3 -> 66.0; night equal (42.9).
- Verdict: 8.18's go line is met (sun step <= 16 ms, walk not slower). Default ON is proposed to the owner (Q-264).
- Memory: process peak max 2,554 -> 2,583 MB (+29.5, launch confounders); pools unchanged; refusals 0 except jungle, where the
  per-run rate is unchanged (582 -> 588). Budget memory tolerances widened to the measured spread: 50 -> 141 MB; refusals -> max(668, 10 %).
- `Screenshots/264/forest_on_off.png`: left column cache ON, right column OFF; top row 16 deg morning, bottom row noon. Look at the crown
  shadows on the grass: they match between the columns. There is no lit leak under the trees.
- `Screenshots/256/sheets/dapples_edge_crop.png`: OFF (left) | ON (right), the floor shadow edge at full res x3. ON's edge is harder by
  1-2 faces; this is the look change accepted in Q-256 (a).
