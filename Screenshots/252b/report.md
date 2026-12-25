# Task 252b -- 8.18 cached sun, the timed kill test (warm steady state, 432 rows, sun 16 deg morning)

Warm-up `Logs/tg2world_20261121_043034.txt` (discarded). Launch A `costsplit_A.txt` (walk_near + forest_eye, order F so so F sc sc F scn scn F scn scn F sc sc F so so F,
-raystats 1), launch B `costsplit_B.txt` (forest_eye only, F sc sc F so so F so so F sc sc F, ~2 min after A). Owner input: one touch during B run 7
(a FULL run), left out; no input in any other run (`input_per_run.txt`). p50 / p95 ms per block (each block = 2 x 20 s timed runs).

| forest_eye 16 deg | A blk 1 | A blk 2 | B blk 1 | B blk 2 |
|---|---|---|---|---|
| FULL (runs) | 166.9 170.0 135.7 133.3 140.4 135.1 134.5 | | 152.1 142.9 (137.6 owner) 142.6 138.3 | |
| sun_off | 98.5 / 128.9 | 70.9 / 103.8 | 72.4 / 112.3 | 73.0 / 121.5 |
| suncontact | 110.6 / 144.3 (FULL 170 -> 136 around it) | 85.5 / 189.7 | 87.8 / 119.7 | 96.6 / 150.4 |
| suncontactnear | 98.4 / 147.7 | 98.7 / 135.2 | -- | -- |

| walk_near 16 deg (A only) | blk 1 | blk 2 |
|---|---|---|
| FULL (runs) | 44.5 48.0 48.8 48.6 | 31.8 33.3 32.2 |
| sun_off | 32.0 / 67.4 | 24.2 / 54.0 |
| suncontact | 38.7 / 76.6 | 30.0 / 64.0 |
| suncontactnear | 43.3 / 82.9 | 37.5 / 79.5 (45.6 / 33.5: straddles the step) |

Arm - sun_off (symmetric ABBA means): forest suncontact **13.4 (A) / 19.5 (B) = 16.4 ms**; forest suncontactnear **~27 ms** (vs the sun_off
blocks in the same FULL regime, 70.9-73.0); FULL - sun_off (today's sun step) 64-70 ms. walk_near suncontact ~6.3, suncontactnear ~9-11,
FULL - sun_off 8.5-14.3; suncontactnear is FASTER than FULL there by 5.4 (clean block) / 2.7 ms.

Counters (`[raystats]`, 32-frame windows, per frame): forest_eye sun rays / steps / avg: FULL 154 k / 9.30 M / 60.3 (1 in 4 reuse);
suncontact 310 k / 3.75 M / 12.1 (82 m+ band = 2.15 M, 5 % tier-0: task 80's shell-hit ray); suncontactnear 310 k / 8.14 M / 26.3.
walk_near still (all 0-10 m ground): FULL 83 k / 2.27 M; suncontact 332 k / 2.65 M (+17 %); suncontactnear 332 k / 5.72 M (+152 %).

Drift: in A every arm and FULL fell 12-35 ms part-way (walk_near from run 12, forest from run 5-7) with no owner input; shells were
still filling at both poses (`[shells]` missing 4,134 / 1,337 at the start). Most likely cause, not proven.
