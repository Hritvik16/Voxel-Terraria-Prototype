# PLAN: jitter-proof temporal reuse (task 257, 2026-11-21) -- DESIGN, NOT BUILT, needs owner approval

**Recommendation: R1 now (a bug fix: the history probes ignore last frame's jitter; 0 bytes, 0 passes, exact). Then R3 (send the
remaining misses to a small compacted trace pass, the pattern tasks 227/232 already use) only if R1's counters leave forest_eye below
~98 % hits.** R2 (a face hash cache) is the fallback. R4/R5 are rejected. Each step proves itself with the `[hist]` counters added here,
then ONE cost split.

## 1. Which history (evidence: `Logs/overnight/257/costsplit_A.txt`, warm, forest_eye 16 deg, 432 rows, all-kernels build)
Hit counters (`-raystats 1`, new `[hist]` line, 32-frame window at the static pose):

| history | FULL (FSR 3 jitter) | `fsr3_j0` (no jitter) | walk_near FULL |
|---|---|---|---|
| sun reuse (`-tshadow`, task 56), key hits / lookups | **66.6 %** of 232 k/frame | 100.0 % | 99.8 % |
| sky fill 2 (res 4, task 227): key / prior / traced inline | **75.1 / 15.2 / 9.7 %** (26.5 k orphans/frame) | 100 / 0 / 0 % | 99.8 / 0.1 / 0.0 % |
| rays/frame: sun, sky | 154.9 k, 44.4 k | 103.8 k, 17.9 k | |

Arm table (p50 ms; FULL 164.6, 6 runs, range 11.6; each arm bracketed by FULLs; 0 owner inputs in every run):

| arm | p50 | saved | reading |
|---|---|---|---|
| `fsr3_j0` | 101.4 | +64.8 | the jitter's whole cost (254: +58.5 on a play build) |
| `sun_off` | 96.7 | +66.2 | sun with jitter = 66.2 ms |
| `j0_sunoff` | 68.5 | +93.2 | sun without jitter = 101.4 - 68.5 = **32.9 ms** -> jitter adds **33.3 ms to the sun** |
| `skyfill0` | 141.1 | +18.2 | sky fill 2 costs 18.2 more than the vertical probe (no history) |
| `j0_skyfill0` | 106.9 | +57.5 | without jitter sky fill 2 is 5.5 ms CHEAPER than the probe -> jitter adds **~23.7 ms to sky fill** |

**Both histories break**, by the same mechanism: sun 33.3 + sky 23.7 = 57.0 of the 64.8 ms (the last ~8 ms is inside the stacked
arms' noise, 9.7 ms on `j0_sunoff`; primary steps are identical, 22.55 M vs 22.56 M). No single history explains >= 40 ms (row 3 of
the decision table), but the counters are the per-kernel split that row asks for, and they name both.

## 2. Why the key misses
Ray of pixel q in frame t runs through sub-pixel position `s = q + 0.5 + T_t` (`_TaaJitter`, FSR's 50-phase Halton at 432 -> 1080,
|T| < 0.5 px). The record at pixel p (`ShadowHistW` / `SkyHistW`) holds the face that **p's jittered ray** hit: `F(p + 0.5 + T_{t-1})`.
This frame's hit point X is reprojected with the UNjittered `_PrevViewProj`, so (static camera) `ppf = s`. The probe window is then
`p0 = floor(ppf)`, `dn = frac(ppf) >= 0.5 ? +1 : -1` (Raymarch.compute: sun block ~line 5979, `SunHistFetch` ~4653, `SkyHistFetch` ~4798).
That 2x2 holds the four previous samples around X **only if T_{t-1} = 0**. The previous samples sit at `p + 0.5 + T_{t-1}`. So the
surrounding 2x2 is `p_lo = floor(ppf - 0.5 - T_{t-1})` and `p_lo + 1`. Today's window is off by T_{t-1}, the wrong neighbour about half the
time: e.g. T_{t-1} = +0.45, frac(s) = 0.55 -> probes q and q+1, whose samples sit 0.4 and 1.4 px away, while q-1's sample at 0.6 px
is skipped. The key (`ShadowOriginKey(voxel + normal)`) is exact, so a skipped probe = a miss = a fresh trace. A face narrower than the
sample spacing (voxel = 1 px at ~40 m) misses even with the right window, because no previous sample landed on it. Per band, the jitter's extra rays
are +9 % sun / +12 % sky at 0-10 m, x1.6 / x2 at 10-40 m, x3 / x4 at 40-82 m, sky x9 beyond: sub-pixel faces.
TAA's reprojection (task 06, line ~7056) accounts for the jitter. The sun and sky histories never did.

**Why ~33% misses cost as much as 100%:** the sun reuse skips a tile's rays only if EVERY lane of the SIMD group hits (task 56/124:
a group waits for its slowest lane). Scattered misses put a tracing lane in almost every group, so the 1-in-4 rotation saves nearly
nothing (254's `reuse16`: +5.9 ms only). Sky orphans trace inline in the big kernel, with the same divergence. Steps alone differ by only
4.6 M of ~34 M. The lockstep wait is the cost.
**Camera motion does the same as jitter** (sub-pixel motion shifts the samples), so a fix that only removes the jitter (R4) would
lose its gain the moment the player walks. R1 and R3 handle both.

## 3. Options (cost in passes / memory / look risk)
| | option | passes | memory | look risk | fixes |
|---|---|---|---|---|---|
| **R1** | **probe with the jitter delta**: `ppf -= T_{t-1}` before `p0`/`dn` in the 3 fetch sites (one float2 uniform, last frame's `_TaaJitter`) | 0 | 0 B | none: still exact-key only, same staleness as today's reuse | faces >= ~1-2 px (the 10-40 m band, where most extra rays are), jitter AND motion |
| R2 | face hash cache: records keyed by the 64-bit face (`SkyReqPack`), not the pixel, kept N frames | +0-1 (aging by stamp) | ~12 MB per history (vs 8 MB ping-pong today) | collisions must miss, not alias (full key); write races between lanes; edit/sun-drift aging | sub-pixel faces at a still/slow camera |
| **R3** | **misses out of the big kernel**: a miss takes an agreeing same-plane prior (task 232's `SUN_AGREE` rule) or the block's value, and its face goes to a compact list traced by a small pass (as `CSSunTrace` / `CSSkyFillTrace`) | +1 small dispatch per history | list ~256 KB (64 k x 4 B) | a newly seen sub-pixel face shows a neighbour's value for 1 frame. FSR's accumulation hides it. At shadow edges the priors disagree, so those still trace inline | the residual misses + the lockstep wait |
| R4 | jitter-aligned period (fewer FSR phases, one history per phase) | 0 | P x 8 MB x 2 | FSR with 4-8 phases at 2.5x is visibly stair-stepped (254's j0 stills: harder edges) | still camera only -- REJECTED |
| R5 | key on the un-jittered pixel (shade with the centre ray's face) | +1 primary march, or wrong-face shading | 0 | shadows lose sub-pixel AA, light leaks at edges | REJECTED |

Expected gain (est., not measured): the ceiling is the jitter's 57-65 ms at this pose (a still camera). R1 alone might recover the
10-40 m share. That share holds 20.5 k of the 51 k extra sun rays and 9.2 k of the 26.5 k extra sky rays, but the lockstep wait means ms will
not follow rays until misses are rare per group. R1's counters decide whether R3 is needed.

## 4. Consequences
- **Task 256 (sun cache, near legs on the `-tshadow` history):** the near zone is <= 12.8 m. There a voxel is >= ~3 render px, and the
  0-10 m band's jitter misses are only +9 % (walk_near hits 99.8 % with jitter). The near-leg reuse is NOT the broken part, so 256 need
  not wait for this fix. It should print the `[hist]` line for its near zone.
- **The sun cache's expected saving (252b assumed working reuse):** today's sun at forest_eye 16 deg costs 66.2 ms with jitter, but
  **32.9 ms with a working reuse**. 8.18's cached-sun guess (~9-18 ms) therefore saves ~48-57 ms vs today, but only ~15-24 ms once the
  reuse is fixed. Fixing the reuse (R1, tiny) takes about half of what the cache promised at this pose. The cache still helps walking and
  low sun beyond that. Sky fill's 23.7 ms is untouched by the cache: R1/R3 are the only lever named for it.
- Build task after approval: R1 behind `-reusejit 0|1` (capture arm `reusejit_off`), counters FULL vs j0 vs R1, one cost split. Then
  R3 only if forest_eye stays below ~98 % hits.
