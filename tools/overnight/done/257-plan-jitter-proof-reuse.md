# 257-plan-jitter-proof-reuse
Model: opus
Approval: SUPERVISOR 2026-11-21, decision row 1 of task 254's file (written before measuring): "fsr3_j0 saves >= ~40 ms -> make the temporal
reuse jitter-proof; the owner approves the design first". Recorded in the doc as "going ahead unless you object". This task NAMES the broken
history (timing) and WRITES the design; it does NOT build the fix. It ends with STOP_FOR_OWNER (design approval).
NEEDS AN IDLE MAC: parked in `later/`, released by `tools/overnight/release-when-idle.sh` after 30 min without input.
Task 256 (sun cache) `Requires:` this task: its near legs reuse the keyed `-tshadow` history, the prime suspect.

## Context (task 254, `tools/overnight/done/*254*` / `Screenshots/254/report.md`)
forest_eye 16 deg, 432 rows, warm: FULL 155.6 ms; `fsr3_j0` (FSR 3 kept, per-frame jitter off) 97.6 (+58.5); `ups_none` 91.1 (+63.5);
`reuse16` (sun reuse 1 in 16) 147.9 (only +5.9 -- fits "the jitter defeats the keyed sun reuse": a longer period cannot help if keys never match).
Suspects: the keyed temporal sun reuse (`-tshadow`, task 56; `RaymarchFeature.ShadowReusePeriod`), sky fill's 4x4 history (`skyfill0` arm),
anything else keyed on the jittered pixel (grep the kernels for history / key reads).

## Decision table (written before measuring)
- `j0` saving collapses once `sun_off` is on (j0+sun_off ~= sun_off) -> the sun reuse is the history. Design: key / reproject it jitter-free.
- `j0` saving collapses with `skyfill0` -> sky fill's history. Design for that one.
- neither alone explains >= ~40 ms -> split by kernel (hit counters of each history: hit rate ON vs j0) before any design; report and stop.

## Do
1. Read the code first and list every history keyed on the jittered pixel (file:line). Add `-raystats`-style HIT-RATE counters for each
   (reuse hits / lookups per frame) if they do not exist -- capture-only, behind the existing stats switch. This is the cheapest proof:
   hit rate FULL vs `fsr3_j0` names the broken history without timing.
2. Capture arms (capture-only, `PlaygroundCapture.CostSplit.cs`): `j0_sunoff` (j0 + sun_off) and `j0_skyfill0` (j0 + skyfill0) if the
   counters do not already settle it. Fast EditMode suite once before committing.
3. ONE warm-up launch (discarded), then ONE `./run-cost-split.sh` launch with 254's flags (`Screenshots/254/drive.sh`):
   `-costarms fsr3_j0,sun_off,skyfill0,j0_sunoff,j0_skyfill0` (drop arms step 1 made unnecessary). Per-arm idle check as 254.
4. Write the design in `PLAN_JITTER_PROOF_REUSE.md` (repo root, <= 2 pages): which history, why it misses (show the key math with the
   jitter offset), the fix options (key on the un-jittered pixel / reproject with the jitter delta / jitter-aligned period), each with its
   cost in passes, memory and look risk (shimmer, ghosting); recommendation first. Also: what it means for task 256's near-leg reuse and for
   the sun cache's expected saving (252b assumed working reuse).
5. HANDOFF starts with STOP_FOR_OWNER: the design question in plain words (options + recommendation).

## For the doc
Hit rates FULL vs j0 per history; the arm table (p50, saved vs FULL); the chosen design row; one image only if a look risk needs showing.
