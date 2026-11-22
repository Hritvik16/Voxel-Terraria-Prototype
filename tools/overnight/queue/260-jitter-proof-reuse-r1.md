# 260-jitter-proof-reuse-r1
Model: opus
Approval: SUPERVISOR 2026-11-21, "going ahead unless you object" (G-257): a reversible bug fix, 0 bytes, same exact values as today, no look change.
Spec: `PLAN_JITTER_PROOF_REUSE.md` (task 257; evidence in `done/257-plan-jitter-proof-reuse.HANDOFF.md`). R1 ONLY.
Not a timing task beyond ONE cost split at the end (rule 10 allows it for a perf fix, run warm, one launch, interleaved arms).

## Context
FSR 3's per-frame camera jitter breaks both temporal histories (sun reuse key hits 66.6 % vs 100 % without jitter; sky fill key 75.1 %).
The history lookup searches the 4 pixels around where the surface point was, assuming last frame's rays went through pixel centres. They
went through jittered positions. Cost at forest_eye 16 deg: sun +33 ms, sky fill +24 ms.

## Do
1. R1: when a pixel looks up last frame's value, subtract last frame's jitter first (one float2 per frame, passed as a constant; 0 MB, no new
   pass). Same fix in the sun history and the sky-fill history (they share the probe code). Flag `-reusejit 0|1`, default 1; 0 = the old path.
2. Capture arm `reusejit_off`. Print `[hist]` for FULL (R1 on) vs FULL with `-reusejit 0` vs j0 at forest_eye 16 deg and walk_near.
3. Tests: fast suite before and after; a pin/twin test that with jitter = 0 both paths give identical lookups, and that with a jitter the new
   lookup finds the key the old one missed (synthetic).
4. ONE cost split at forest_eye 16 deg (FULL, reusejit_off, fsr3_j0), warm steady state (warm-up launch discarded), owner input count reported.
5. Memory vs switch OFF (rule 11): expected 0.

## Outcomes written BEFORE running
- Hits >= ~98 % and forest_eye FULL down toward the j0 arm -> done; R3 not needed.
- Hits < ~98 % -> report which pixels still miss; do NOT build R3; the supervisor asks the owner (look risk).
- Hit rate up but ms not down -> the SIMD lockstep wait comes from elsewhere; report, stop.
- Any pixel difference vs `-reusejit 0` in a still-camera (jitter off) capture -> bug; fix before anything else.

## Rules
Commit by path. `## For the doc`: hit rates before/after, forest_eye p50 per arm, one still (forest_eye FULL, reusejit 1).
