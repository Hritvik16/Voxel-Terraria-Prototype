STOP_FOR_OWNER
270 shimmer diagnosis: done, no fix landed. The still-camera shimmer comes from 2 sources. **Which fix first: P1, P2 or P3 (below)?** Recommended: P1, then P2.

## Ranking: share of play's still-camera flicker each switch removes (mean over 3 poses x 2 suns)
| rank | switch | still | clock | walk | what it is |
|---|---|---|---|---|---|
| 1 | FSR 3 zero jitter (j0) | 65 % | 61 % | 8 % | FSR 3's jitter residual on near-pixel voxel detail; it also lets more sky-fill noise through |
| 2 | sky fill off (skyfill0) | 33 % (walk_near 16 deg: 65 %) | 28 % | 2 % | sky fill's running mean never settles: shaded faces "breathe" |
| 3 | shells + far band off | 8 % | 11 % | 1 % | distant shells |
| - | hard shadows, sun cache off, temporal reuse off, FSR 3 fixed rows | 0-1 % | 3-8 % | 0 % | not causes |
| - | native 1080 / none 540 / our TAA | -16 / -2 / -689 % | worse | -48 / -18 / +5 % | worse: FSR 3 is already the most stable choice |
- Play, still: 0.17-0.52 mean |dL| and <= 0.04 % px > 24. That is below the TAA still floor (0.73-3.18, task 06), so the old absolute metric calls it small.
  It is NOT small in the shade: over 4 frames at walk_near 16 deg, 24 % of dark pixels change by more than 5 % and 10 % by more than 10 % (relative).
  That is the shimmer you saw (forest floor in shade).
- Dyn rows never changed during a still burst (pinned at 432: frames take 52-100 ms vs the 30 ms target), so row switching is not the steady shimmer.
  One row step is a pop, though: one frame of mean |dL| 5-27, settling over ~6 frames (flip rows in `shimmer270.txt`).
- Clock running: the sun-to-shade edge moves in whole 0.1 m voxel-face steps. Hard and soft shadows show the same line.
- Walking: no switch helps (native is 48 % worse). This is aliasing of 0.1 m voxel detail at 432 rows, the next look task (motion).
## Mechanisms (code read)
1. **Sky fill** (`Raymarch.compute` SkyFillFold, task 193/227): one 0/1 cosine sample per face per frame. After 16 samples the running mean keeps a
   1/16 weight forever, so each face's ambient moves ~3 % per frame and wanders ~±9 % (whole face at once, seeded by the face key), even when
   nothing moves. The sky half S depends only on geometry, so it does not need to keep changing.
2. **FSR 3 jitter**: play already has sc10 + reactive (task 174). With jitter, FSR 3 does not fully settle on voxel detail near pixel size: the
   mid-distance grass band in town, building edges. The likely source of that detail is the per-voxel white-noise grain (±9-18 % brightness,
   `CSMainBody` `grainAmt`). That is a reading, not measured: the `grain0` check arm did not run (see below).
## Proposals (each with its picture)
- **P1 sky fill settles (recommended first)**: once a face has 16 samples, give S a long window (1/64), or hold it until the face's neighbourhood
  is edited. Keep B (ground bounce, depends on the sun) at 1/16 while the clock runs. Expected: about half the shade noise (sd scales with
  sqrt(weight)); trace a settled face less often = also a sky-fill ray saving. Cost: 0 MB (uses the record's count bits), no new pass. Risk: light
  in the shade lags 2-6 s after an edit unless edits reset the face. Picture `Screenshots/270/prop1_skyfill.png`.
- **P2 fade the per-voxel grain by footprint**: fade the white-noise grain to 0 as a voxel shrinks below ~1.5 render pixels (t x 2tan(fov/2)/rows;
  the C# side already has voxPerPxPerVox). The shader's own comment says this noise "averages to grey" at distance anyway. Targets rank 1 and
  maybe part of walking. First step: a `grain0` capture arm to prove the share. Cost: a few ALU per hit, 0 MB. Picture `prop2_grain.png`.
- **P3 shadow edges fade instead of pop while the sun moves**: blend a face's sun visibility over ~4 frames when it flips. Lower value: the clock
  case only. Picture `prop3_shadowedge.png`.
## What changed / state
- `Assets/Game/Playground.ShimmerDemo.cs` (new) + 2 lines in `Playground.cs` (`-shimmerdemo`, capture-only), `tools/shimmer270.py`,
  `tools/shimmer270_proposals.py`, TASKS.md paragraph, `Screenshots/270/*.txt`. `Playground.unity` builder churn is not committed.
- Runs: `ShimmerDemo/2026-11-27_155346` (all arms) + `_165558` (re-run of play/j0/hard/skyfill0/suncache0/native/none_540 with d2 + flip) under
  `~/Library/Application Support/DefaultCompany/Voxel Terraria 1 Byte BrickMap/`. Memory at the end: process peak ~2.6 GB, GPU pool full,
  refusals 3,362 / 2,593, CPU valve 484,500. These are play's numbers, unchanged: the arms allocate nothing, except native, which uses bigger RTs and was not logged.
- Fast suite: PASS 1147 FAIL 0 SKIP 24 (`Logs/overnight/270/fast.out`, 17:34, on this code; since then only a comment changed).
- **Not done:** a 3rd launch with a `grain0` arm (20:05). I passed `EXTRA=` as an argument, so it opened plain interactive play. You paused
  heavy work at 20:38 and closed it, so I reverted the arm and did not relaunch. `Builds/Playground.app` is that build: it holds an inert
  grain switch (default off = identical). The next `run-play.sh` warns DIRTY; `BUILD=1` rebuilds. Queue PAUSE and the heavy hold are yours; I left them as they were.
## For the doc
- Still camera, play: 0.17-0.52 mean |dL| (below the TAA floor 0.73-3.18), but 24 % of shaded pixels at walk_near change > 5 % over 4 frames.
- Shares removed (still): zero jitter 65 %, sky fill off 33 %, far/shells 8 %, sun cache / hard / temporal reuse / fixed rows ~0 %.
- Walking: 7.9-11.8 d2. No switch below play; native +48 %, so it is aliasing, the next look task.
- `Screenshots/270/prop1_skyfill.png`: middle panel, the faint red over all the shaded ground = sky fill noise. Right panel: it is gone with sky fill off.
- `Screenshots/270/prop2_grain.png`: top row, the red band on the mid-distance grass in town disappears with zero jitter and at native.
  Bottom row: walking heat is the same with zero jitter and worse at native.
- `Screenshots/270/prop3_shadowedge.png`: the bright line along the sun/shade edge with the clock running; the same with hard shadows.
- Full-size flip viewer: `Screenshots/270/viewer.html` (left/right = image, up/down = pose group, Z = zoom); sheets `sheet_<pose>_<sun>_<cond>.png`.
