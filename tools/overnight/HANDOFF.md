270b sky fill settles: DONE, **ON by default in play** (`-skyfillsettle 0` / PlaySettings.skyFillSettle = today's behaviour). Shade flicker at walk_near 16 deg is down 49 %
(> 5 % changes) and 65 % (> 10 % changes); after an edit the light is right 2.6-5 x sooner than today. No owner decision needed; two notes for the owner below.

## Outcome check (written before the runs)
- Flicker: rel5 26.4 -> 13.4 %, rel10 12.6 -> 4.4 % at walk_near 16 deg = past the 30 % bar. It holds in the repeat launch (26.6 -> 13.4, 12.7 -> 4.5).
- Edits: dig one voxel over a shaded face. Frames until right, OFF vs ON (2 launches): walk_near 16 deg 29/37 -> 7/11, walk_near noon 12/20 -> 6/4, forest 16 deg 10/10 -> 1/0.
  Seconds depend on frame time (capture frames are ~80 ms): ON 0.0-0.9 s, OFF 0.8-2.9 s. The 0.5 s bar holds at 30 fps (11 frames = 0.37 s). **In capture seconds it is missed at
  walk_near 16 deg** (0.59 / 0.88 s). I kept ON because a wider reset radius cannot help there: the probed face is already in the core (count 1), so what is left is 1/n
  convergence noise, and OFF is 3-5 x slower on the same face.
## Two notes for the owner
1. **A brief mottle around a dig (ON only)**: about 2-10 frames after a dig, faces near it show blotchy brightness while S re-converges; it is gone by 30 frames. Pictures:
   `pair_edit_walk_near_noon.png` and `pair_edit_forest_eye_16deg.png` (bottom row, 2nd and 3rd panel). Whole-frame jump share is not worse than OFF (dark px > 25 % at +2 frames:
   1.0 vs 1.3 % at walk_near 16 deg; the first version, before the reset was narrowed, was 18 %). **Not measured: holding the dig button** (repeated digs, or 0.8 m cubes whose reset
   reaches 3.2 m); the shade there may look noisier while you dig. Worth one look in play.
2. Fluid flow and stream arrivals do not reset faces (they bypass EditService, same as the sun cache): a face lit by a pond draining follows in ~64 frames (was ~16).

## What changed
- `Raymarch.compute` (block SKY FILL SETTLES: fold 1/32 and skip every other ray when settled; edit reset), `RaymarchFeature.cs`, `SkyFillSettle.cs` (new), `SkyFillReference.cs` (CPU twin),
  hooks in `EditService.cs` / `TerrainClipmap.cs`, `PlaySettings.cs` + test, `SettingsMenu.cs`, `play-flags.sh`, `Playground.ShimmerDemo.cs` (arms, `edit` cond, rel5/rel10),
  `SkyFillSettleTests.cs` (new), `tools/shimmer270b.py`, TASKS.md. Reviewed as someone else's work (the task's earlier runs); I changed no code in this session. Commit 934be49.
- **The stash was NOT applied**: the tree already held a newer version (Dec 3 morning: radius rework). Stash `b6ca3595...` is kept; `Logs/overnight/270b/wip_20261203_1411.patch` too.
  `Playground.unity` put back to HEAD; the Phase 7 rig's scene churn too. Other dirty files (Logs/TerrainGen, queue moves) are not mine and not committed.
## Evidence
- Fast suite `PASS 1152 FAIL 0 SKIP 24` (`Logs/overnight/270b/fast.out`); 4 new tests in SkyFillSettleTests. `./run-phase7-rig.sh` green, PASS 37 FAIL 0 (`Logs/overnight/270b/phase7.out`; it runs
  with sky fill off-path flags as before, so it proves the OFF path and that the shader builds; the ON path is proven by the tests and the captures).
- Full matrix launch 2 (`ShimmerDemo/2026-12-03_103448`, before the reset rework; still/clock/walk unaffected by resets), final code still+edit `_113938`, memory + repeat `_142828` / `_143801`
  under `~/Library/Application Support/DefaultCompany/Voxel Terraria 1 Byte BrickMap/`. Logs: `Logs/overnight/270b/`.
- Table `Screenshots/270b/shimmer270b.txt`, repeat `mem_and_repeat.txt`. Walk is unchanged (-0 to -4 %; that is aliasing, the next look task); town is ~0 (2 % dark pixels).
- **P1 memory (rule 11), OFF vs ON, same harness, final code:** process peak 2,673 -> 2,665 MB; GPU body pool peak 254,400 = 254,400 (full); refusals 1,202 -> 1,322 (the same config varies
  1,202-3,362 between launches, and the change never touches that pool); CPU pool peak 493,316 -> 492,520. One mixed-arm launch peaked at 2,895 MB; the OFF/ON pair did not reproduce it.
- **P2 pass card:** no new pass, no new buffer. Sky-fill trace/fold (existing): +a few ALU per hit; a settled sky half traces every 2nd sample. GPU bytes 0. Slice: sky fill's own (0 ms / 0 MB added, est.).
- **P5:** sky rays: settled S traces half as often by design (test asserts < 0.6 x). Not counted live. No frame-time claim.
- Efficient because: uses the record's 4 count bits, 16 float4 uniforms, nothing per frame when no edit is live.
## Next
270b1 (gemini-crash-lighting-oob) is next in the queue; 270c (P2 grain) requires this. `Builds/Playground.app` is the 11:39 build of this code (DIRTY stamp).

## For the doc
- Shade flicker, walk_near 16 deg (share of dark pixels changing over 4 frames, OFF -> ON): > 5 %: 26.4 -> 13.4 %; > 10 %: 12.6 -> 4.4 %. Noon: 16.9 -> 9.9, 6.6 -> 3.1.
  forest_eye 16 deg 10.1 -> 8.6, 3.9 -> 3.4. With the clock running at walk_near 16 deg: 28.1 -> 15.9, 14.1 -> 6.5. Walking: unchanged.
- All poses together, still: > 5 % down 32 %, > 10 % down 44 %, mean change down 19 %. Sky rays on settled faces: half. GPU memory 0. Process peak 2,673 -> 2,665 MB.
- After a dig, the light is right after: 29/37 -> 7/11 frames (walk_near 16 deg), 12/20 -> 6/4 (noon), 10/10 -> 1/0 (forest). `Screenshots/270b/shimmer270b.txt`, `mem_and_repeat.txt`.
- Verdict: ON in play. Cost to see: a faint mottle for a moment around each dig.
- `Screenshots/270b/pair_walk_near_16deg_still.png`: heat of frame-to-frame change, OFF left, ON right. The red on the shaded ground in the lower half mostly disappears.
- `Screenshots/270b/pair_edit_walk_near_noon.png`: OFF top, ON bottom, 5 moments of a dig (red box = measured face; the dug block hangs above it). Bottom row panels 2-3 = the brief mottle.
- Full-size flip viewer `Screenshots/270b/viewer.html` (left/right = image, up/down = pose group, Z = zoom); well-lit stills `walk_near_noon_play_ref.jpg` / `walk_near_noon_settle1_ref.jpg` (look the same).
