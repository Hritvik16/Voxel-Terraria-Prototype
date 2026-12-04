270c grain footprint fade: DONE, built and ON in play (`-grainfade 1`; `-grainfade 0` = old). Code commit c89705e (+ this handoff/logs commit).

## Outcome (rule written in the task file before running)
The town 16 deg rule was ">= 30 % -> build the fade, default ON if near grain is unchanged and flicker drops". grain0 removes 52 % at town, so the fade was built.
The fade removes 39 % at town, near grain is unchanged within the run-to-run floor, so it is default ON.

## What changed
- `Raymarch.compute` `LookAlbedoFp` (replaces `LookAlbedo` on the near / shell / see-behind paths; the far band keeps plain `LookAlbedo`, t = 0, never fades).
  LookAlbedo's hash texture fades to its MEAN: the per-voxel +-0.04 detail, the 2-voxel and 8-voxel grass tone mix (detail 0, medium 0.4, large 0.5; exact means, test).
  Task 226's per-voxel vary (mode 1 only) fades the same way. The trigger: the cell's footprint on the face's SHORT screen axis, cell x |n.d| / (t x 2tan(fov/2)/rows),
  drops from 1.5 to 0.75 render px. At >= 1.5 px the branch is skipped, so a near voxel's colour is the old one exactly.
- Why the short axis: session 1 of this task (06:27, it died before writing a handoff) faded by t alone (the task file's formula) and removed nothing (town -3 %, floor -2 %).
  The heat map shows the shimmer band is grass 13-25 m away at a grazing angle: about 2 px wide but < 0.3 px tall.
- Modes: 0 old, 1 fade, 2 every hash term at its mean (capture arms only). ShimmerDemo arms grain0 / alb0 / vary0 / fade / fadewide / fade0 / play2; `-shimmersuns 16deg`.
  `tools/grain270c.py` builds the table, crops and flip viewer. PlaySettings.grainFade (default on), SettingsMenu applies it, play-flags.sh `-grainfade 1`.
  Tests: `GrainFadeTests` (5), PlaySettingsTests. TASKS.md paragraph.
- Efficient by construction: one float4 uniform, no buffer, no pass. About 20 ALU per primary hit; it returns early (mode 0) or skips the lerps (>= 1.5 px).

## Evidence
- Filtered GrainFade|PlaySettings: PASS 23 FAIL 0 (`Logs/overnight/270c/filtered3.out`). Fast suite: PASS 1211 FAIL 0 SKIP 24 (`Logs/overnight/270c/fast.out`).
- Capture: one launch, still camera, clock paused, 16 deg, play flags (FSR 3 dyn, 432 rows), 60 frames per arm. Arms were toggled live in that launch.
  Table `Screenshots/270c/run2/grain270c.txt`, raw `.../shimmer_raw.txt`, log `Logs/overnight/270c/play2run.out`.
  Mean |dL| per arm, town: play 0.147, play2 0.151 (-3 %), grain0 0.071 (-52 %), alb0 0.083 (-44 %), vary0 0.141 (-4 %), fade 0.090 (-39 %).
  forest_eye: play 0.312, play2 0.311 (0 %), grain0 -7 %, alb0 -8 %, vary0 0 %, fade -3 %. The forest's flicker is NOT grain; it is mostly FSR 3 jitter (270: j0 -78 %).
  rel5 (dark pixels changing by more than 5 %) went up 20 % with fade (and 15 % with grain0). The dark share is unchanged (1.3 %), so the change is small numbers: about 1 % of pixels. Left as noted.
  Near-ground crop (bottom quarter), mean |dRGB| vs play: fade 0.63 vs floor 0.62 at town; 2.11 vs floor 2.19 at forest. Grain sd 5.05 vs 5.13 at town.
  Exact bytes cannot be compared under jitter: play2 itself matches only 24 % of pixels.
- Not used: the session-1 launch at 06:33 (isotropic fade, `Screenshots/270c/grain270c.txt`). A first session-2 launch passed no play settings flags (upscaler none, skyfill 0; `play2run_wrongflags.out`).
- P1 memory (the run2 launch; ON and OFF in the same process, the switch allocates nothing): peak 2,352.8 MB. GPU body pool peak 253,003, refused 0.
  CPU pool peak 493,253, valve 484,500.
- P2 pass card: no pass added. CSMainBody look shading changed at render rows (432-540), every frame. 0 rays, 0 march steps, 0 texture taps, 0 GPU bytes.
  Step: primary shading. P3 (capture ms/frame, cold, est.): town 35.6 -> 36.6 (play2 35.7), forest 67.7 -> 67.5: within capture noise, no OVER SHARE.
  P4: none. P5: march unchanged. Slice: primary shading, takes nothing measurable from tier A. Not HEAVY.
- Looked at: `run2/sheet_town_16deg_heat.png` (the red band at 13-25 m is gone in fade, kept in play / play2 / vary0) and the town mid-ground pair.
  Also the forest play/fade full frames. The fade frame has more tree shadow on the left grass and more distant trees: streaming between arms (play2 is the same). The grass texture is unchanged.

## Visible change (owner should know)
Grass about 10-25 m away at eye height now shows its average green instead of the fine checker that shimmered there. Up close the checker is unchanged.
If the owner wants the checker longer: raise `GrainFadeFullPx` (smaller = longer); `-grainfade 0` restores the old look.

## Next
Back to the queue (271b roads). Not queued (measure-only): fade under motion (`-shimmerconds walk`), and the low-sun town at 540 rows.

## For the doc
- Town, 16 deg sun, still camera, FSR 3 jitter flicker (mean |dL|): 0.147 -> 0.090 (-39 %). Grain off entirely: -52 %. Run-to-run floor: -3 %.
- What the shimmer is made of at town: LookAlbedo's tone mix -44 %, task 226 vary -4 %. Forest: grain is only 7 % of it (the rest is FSR 3 on leaf edges).
- Near-ground look kept: crop difference vs play 0.63 (floor 0.62) at town, 2.11 (floor 2.19) at forest.
- Memory: +0 MB (one shader constant), GPU refusals 0.
- `Screenshots/270c/run2/sheet_town_16deg_heat.png`: per-pixel flicker heat (red = flickers). Compare panel 1 (play) with panel 5 (fade, bottom left): the red band on the grass behind the near ground is gone in fade.
- `Screenshots/270c/run2/pair_town_midground_play_top_fade_bottom.png`: town grass 5-25 m. Top is play: a fine checker all the way back. Bottom is fade: the far half is smooth average green, the front rows keep the checker.
- `Screenshots/270c/run2/pair_near_town_play_left_fade_right.png`: near-ground crop. Play is on the left, fade on the right: the same per-voxel grain. Full-size flip viewer: `Screenshots/270c/run2/viewer.html`.
