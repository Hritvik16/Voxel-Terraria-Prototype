# 262-jitter-proof-reuse-r3
Model: opus
Requires: 260-jitter-proof-reuse-r1
Approval: OWNER 2026-11-22, Q-260 answer (a): build R3 behind its own switch, OFF by default (look change: owner compares first).
Spec: `PLAN_JITTER_PROOF_REUSE.md` R3 row + `done/*_260-jitter-proof-reuse-r1.HANDOFF.md` (R1 is in; hits 68.6 % sun / 77.4 % sky key at forest_eye 16 deg;
the misses are sub-pixel faces, foliage, ground > 10 m). Costs ONE small compact pass per history (sun, sky fill) ~256 KB each (64 k x 4 B).
TIMING TASK (one cost split, warm steady state, idle Mac): released by `release-when-idle.sh 20`.

## Do
1. R3: a history miss takes an agreeing same-plane prior (task 232's `SUN_AGREE` rule) or the block's value for this frame; its face goes to a compact
   list traced by a small pass (pattern of `CSSunTrace` / `CSSkyFillTrace`). Switch `-reusesub 0|1`, default 0. Capture arm `reusesub_on`.
2. CPU twin + tests: with the switch 0 every lookup is bit-identical to today (pin); with 1, a synthetic sub-pixel face finds the agreeing neighbour and
   queues exactly its own ray; shadow-edge pixels (priors disagree) still trace inline. Fast suite before and after.
3. `[hist]` counters FULL (R3 on) vs R1-only vs j0 at forest_eye 16 deg and walk_near. One cost split at forest_eye 16 deg: FULL, reusesub_on, fsr3_j0.
4. Stills at forest_eye 16 deg and the dapples pose, R3 off | on | |diff| x4, full-size crops of any difference (owner looks at the look risk: a newly
   seen tiny face shows its neighbour's shade for one frame; FSR accumulation should hide most of it).
5. Memory vs switch OFF (rule 11): expected +~512 KB GPU only with the switch ON.
## Outcomes written BEFORE running
- Hits >= ~98 % and forest_eye p50 down toward j0 (97.5 ms) -> done; propose default ON with the pictures (owner decides).
- Hits up but ms not down -> report (SIMD lockstep wait comes from elsewhere); stop.
- Any pixel difference with the switch 0 vs before -> bug, fix first.
- A visible artefact in the stills -> STOP_FOR_OWNER with the crop.
## Rules
Commit by path. `## For the doc`: hit rates, forest_eye p50 per arm, the two stills sheets.
