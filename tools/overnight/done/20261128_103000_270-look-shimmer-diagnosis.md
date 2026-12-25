# 270-look-shimmer-diagnosis
Model: opus
Requires: 269-suncache-default-on
Approval: OWNER 2026-11-26 playtest (chat): "shadows are weird and shimmery and generally there seems to be a lot of shimmer when
staying still and pausing time (stopping sun movement) and it becomes worse when moving or sun is moving too."
Look task (stage 1 "look fantastic"). Image-stability metrics, NOT frame timing. Diagnosis first: no fix lands in this task.

## Do
1. Reproduce in the PLAY path (play flags incl. 269's sun cache, FSR 3 dyn) at 3 poses: walk_near start area, forest_eye, a town
   (seed 42), 16 deg sun and noon. Three conditions each: (i) camera still + clock paused, (ii) camera still + clock running at play's
   rate, (iii) slow walk. Capture ~60 consecutive frames per case and compute per-pixel frame-to-frame luminance change (the task-05
   near-shimmer metric, `-nearshimmer` / `tools/farshimmer-report.py` style: mean |dL| and % pixels > 24/255), plus a heat image of
   where it flickers (shadow edges? foliage? far band? water?).
2. Isolate: one switch at a time against play, same pose and frames: `-upscaler none` (native rows), FSR 3 at FIXED rows (no `dyn`,
   rules out row switching), hard shadows (K), `-suncache 0`, sky fill / torch flood off, temporal shadow reuse off, `-taa 1` on the
   preset path, shell/far band off. Also log the dyn-rows value per frame: if it changes while still, that alone is a cause.
3. Rank the causes by their share of the flicker; for the top 1-2, read the code path and name the exact mechanism (e.g. FSR 3
   jitter feeding a stochastic soft-shadow sample with no history, a sun-cache slot rotation, dyn-row flips).
## Outcomes written BEFORE running
- One switch removes most of the still-camera flicker -> propose its fix (with its cost) as the next task.
- Flicker spread over several switches -> table of shares; propose the order of fixes.
- Still-camera flicker below the task-05 baseline and only motion flicker remains -> say so; motion is the next look task.
## Acceptance
Contact sheet + full-size viewer.html (flip between play and each switch, plus the heat images), midday shots with the sun behind the
camera where the pose allows. Memory rows only if a switch changes allocations. Fast suite green if any code changed (capture-only arms OK).
STOP_FOR_OWNER at the end with the ranking and 1-3 fix proposals, each with its own picture.
## For the doc
The ranking table, the heat images, the proposals.
