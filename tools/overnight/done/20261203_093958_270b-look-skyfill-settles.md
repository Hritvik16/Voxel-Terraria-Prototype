# 270b-look-skyfill-settles
Model: opus
Requires: 270-look-shimmer-diagnosis
Approval: OWNER 2026-11-28 (chat): "go with all your suggestions" = Q-270 P1 first, then P2 (270c).
Look task (stage 1). Image-stability metrics + memory rows, NOT frame timing.
## Do
Implement 270's P1 (read `tools/overnight/done/*270-look-shimmer-diagnosis.HANDOFF.md`, "Mechanisms" 1 and "P1"): sky fill's sky half S
settles once a face has 16 samples (long window, e.g. 1/64, using the record's existing count bits; or hold until edited), ground bounce B
keeps 1/16 while the clock runs; an edit in the face's neighbourhood resets it so shade light does not lag behind edits. Behind a switch
(`-skyfillsettle 0` = today's behaviour, byte-identical); default ON in play only if the outcome below says so. Design it efficient by
construction (PREAMBLE rule 11): no new buffer, no new pass; if a settled face can skip its sky-fill ray, do that.
## Measure (the 270 way, `-shimmerdemo`, same 3 poses x 2 suns)
Still / clock / walk: mean |dL|, % px > 24, and 270's RELATIVE shade metric (share of dark pixels changing > 5 % / > 10 % over 4 frames),
settle ON vs OFF. Plus: an edit next to a shaded face (dig 1 voxel) -> frames until its light is right again, ON vs OFF.
## Outcomes written BEFORE running
- Shade relative flicker down >= 30 % at walk_near 16 deg, no visible lag after an edit beyond ~0.5 s -> default ON in play, report.
- Down but edits lag visibly -> keep the reset, try a wider reset radius once; still lagging -> STOP_FOR_OWNER with the flip pair.
- Not down -> OFF, report why (the mechanism reading was wrong), STOP_FOR_OWNER.
## Acceptance
Fast suite green; `./run-phase7-rig.sh` green (lighting path changed). Memory rows vs switch OFF (rule 11). Flip viewer play-OFF vs ON
(full size) + heat images; well-lit shots (sun behind camera where the pose allows). TASKS.md paragraph.
## For the doc
Before -> after table, 2 captioned pictures (heat OFF vs ON; an edited face), the verdict.
## RESUME (2026-12-03): a first run stopped on the usage limit part-way; its work is in a stash
1. First: `git stash apply b6ca359510faf7388815e9c572db1c92a9eafc5a` (apply, never pop or drop: keep the stash until this task is committed), then put
   `Assets/Scenes/Playground.unity` back to HEAD (builder noise in the stash, not part of the task).
   It brings SkyFillSettle.cs + tests, Raymarch.compute, RaymarchFeature.cs, SkyFillReference.cs, EditService.cs, ShimmerDemo, PlaySettings.
   Also there: tools/shimmer270b.py (untracked) and Logs/overnight/270b/filter1-3.out (the first run's test filters).
2. Read that diff, judge it as someone else's work, then finish the task as written above.
3. If you stop for the owner: do not leave untracked new .cs files behind (the runner only reverts tracked ones); list what you removed.
## RESUME 2 (2026-12-03 14:11): a second run stopped on the usage limit; OVERRIDES step 1 of the RESUME above
The work is ALREADY in the working tree (Assets + play-flags.sh modified, SkyFillSettle.cs + SkyFillSettleTests.cs untracked). Do NOT `git stash apply`.
Backup: Logs/overnight/270b/wip_20261203_1411.patch. The measured launch exists: Screenshots/270b (10:43), Logs/overnight/270b/{player3.log,r3.out,launch3.out,filter*.out}.
Read those and reuse them; relaunch only what is missing or stale against the current code. Keep Playground.unity out of the commit (restore it to HEAD).
If you stop for the owner: the runner will not revert these files (they were dirty before it started), so save your own patch to
tools/overnight/blocked/270b-look-skyfill-settles.patch, then restore the tracked files and move the new .cs + .meta files beside the patch,
so the next task starts from committed code.
