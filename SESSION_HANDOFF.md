# Session handoff -- 2026-12-04 late (supervisor voxel-sup-2228)

## Latest (overrides the older text below where they differ)
- 05 Dec 08:13 OWNER: "pause the voxel queue". Done: `tools/overnight/PAUSE` + `tools/heavy.sh pause`. 276 session was just started (its Unity
  runs wait on the hold; Mac on battery). Queued behind: 277 (dark-wall QA shots). To resume ONLY when the owner says: `tools/heavy.sh resume`,
  remove PAUSE, restart the runner if it ended (type the run-queue line into the idle `overnight` window). 275 report filed; still to do:
  275 folder into Archive 2, Now-tab Done rows 271c/274/275.
- 05 Dec ~04:20: 271c and 274 done (reports in doc Task reports tab; 271c images in Archive 2). Running: 275 (road crossings), then 276
  (waymarks; asks the owner "roads ON by default?"). After the queue ends: write the 275/276 reports, add Now-tab Done rows for
  271c/274/275/276, consider `APPLY=1 tools/cleanup-disk.sh` (dry run 4.09 GiB; not while Unity runs; read the plan first), feed the queue.
  No successor session started although the size hook asked: old `voxel-sup-2012` is still open (max two sessions rule).
- (2) done: Noita Save/Load `769225f` (one slot, top right after Esc; 189 pass / 0 fail / 10 ignored; 9.5 MB, ~0.1-0.2 s freeze; first
  save raises process memory +106 MiB, cause unverified; real mouse click untested; gravity runs diverge after load as without save).
  Open: confirm on Load/overwrite? egui may take Tab (untested). No Noita agent running. (3) voxel queue RESUMED (runner typed into the
  idle `overnight` window): 271c, 274. Waiter: Logs/overnight/runner.log.
- (1) done: Noita `2cf1d99`, 179 pass / 0 fail / 10 ignored; three bugs fixed (dry uniform chemistry wake, sand on uniform liquid,
  stain on carve). TELL OWNER: spilled Mines acid now eats a crater and is used up (`captures/bug_batch/`); is that wanted?
  Also open: should the vat eat its own glass at load; smoke/steam may not rise into slotless blocks (untested). Frame gate:
  sim-frame spikes 18-23 ms, p99 = ~3rd worst frame; limit unchanged, rec run it as its own quiet step. (2) Save button running.
- Owner 2026-12-05 night, going to sleep: continue the voxel queue if nothing is left; work autonomously on either project.
  Plan, one worker at a time: (1) Noita bug batch + frame-gate investigation (running), (2) Noita Save button,
  (3) `rm tools/overnight/PAUSE`, then `IDLE_MIN=0 tools/overnight/start.sh --resume` (271c, 274 queued; keep it fed per SUPERVISOR.md).
  Particles and the tap experiment stay unbuilt (look/feel, not approved). The "voxel held" lines below are lifted after (2).
- Block freeing DONE: Noita main `c4cbf80`, not pushed, off with `NOITA_BLOCK_FREEING=0`. 167 pass, 10 ignored, 1 fail = the known
  frame gate (16.69 vs 16.67 ms; 3/3 pass alone). Frees settled air and resting blocks > 92 m only: from the Mines entry 239 of 8,688,
  so nearby material can still fill the pool. Not tried in a live window. Report Noita in chat.
- New owner question: also push out resting blocks in view? (a) keep invisible-only (rec) / (b) accept visible change (blocks draw and
  simulate as one-material 2 m cubes) / (c) far representation in renderer (memory-layout change). Images: `captures/block_freeing/`.
- Possible existing bugs, untested: sand may rest on a uniform liquid block; chemistry wake of uniform rock/glass dropped.
- Next: particles wait on owner approval of the plan; Save button after. No agent running. The five older questions are still open.
- Disk 19 GB free.

# Previous handoff -- 2026-12-04 night (supervisor; handed off after 6 Noita tasks, long chat)

## For the owner  (new supervisor: relay this in plain words as your first message, briefly)
Why: the chat got long and several tasks finished; nothing was running at the switch.
**Done this chat** (Noita, `~/Desktop/3D Noita Prototype`, main `6ffdb0c`, release build ready, not tried in a live window):
- Square puddles fixed (`NOITA_SEAM_WAKE=0` off). Seam edges 70 -> 5 % (20k ball). Big pours cost more sim time (100k median 3.0-3.3 -> 4.1-4.6 ms).
- Liquid support check, you said KEEP (`NOITA_LIQUID_SUPPORT=0` off): tap stream narrower; thin stream falls ~3 instead of ~6 voxels/step.
- Particle design plan written (docs/PARTICLE_PLAN.md); nothing built.
- Full-room counter + warning. Full room: moving liquid/sand held (stuck until woken), poured/painted material lost.
- Parked-block bug (water could vanish or double) confirmed and FIXED (`547e3bd`, `6ffdb0c`). 158 tests pass, 1 fail = frame-time gate that
  sits just over 16.67 ms on the old build too, 8 ignored. Live-window frame time not measured (screen was locked).
**Decided:** grid velocity PARKED (the 6 liquid bits stay free). Particles carry real material, foundations for all triggers (impacts/explosions
first, falling streams, wind/spells), built after block freeing and after you approve the plan. Order: block freeing -> particles -> Save button ->
play, then judge velocity. Lava-breach sim cost to be dealt with before calling the proof of concept done (first time the sim sub-passes).
**Waiting on you** (all asked in chat):
1. Lost pours at a full room: leave with warning until freeing (recommended) / save and replay / refund the flask.
2. Particle plan: (1) explosion on rock: A only liquid+sand fly (rec) / B some sand rubble / C rock flies. (2) fall speed: A start near today's,
   accelerate to a cap (rec) / B real gravity / C constantly fast. (3) list full: A extra stays in grid + warning (rec) / B 4x list ~12 MB /
   C 16k list. (4) look: A flat voxel squares, streaks (rec) / B real cubes / C fine spray.
3. Continuous-tap experiment (tap makes one ~7-voxel blob per step): yes (rec) / no.
4. Frame-time gate slightly over on old build too: investigate or change limit? 5. Small stain-wake bug when carving stained rock: fix? (rec: yes, small)
Older: dark water in the tall column is lighting only (proposal: fill lamp in arena).
**Voxel Terraria:** on hold until Noita is done (271c, 274 wait).

## Next supervisor
- Old window: ask the owner to send ALONE `! tmux kill-session -t voxel-sup-2012` (auto mode blocks it). Never close `overnight` without the owner.
- Do NOT restart the voxel queue (owner: Noita first). `tools/overnight/PAUSE` stays.
- START NOW, one Sonnet subagent: step (3) "free settled blocks keeping contents, then push out the farthest resting ones" (approved). Brief:
  read crates/sim_core/src/page_table.rs, game_app/src/active_set.rs, docs/PARTICLE_PLAN.md sections 1 and the freeing interaction; nothing
  calls sleep_chunk/free_slot today; freed blocks must keep contents exactly (CPU storage) and come back on wake/edit; GPU->CPU readback before
  freeing (GPU is ahead of CPU copies); must wake neighbours of refused blocks (stuck material); both pools (see park_chunk fix); edits take a
  slot for every block in their bounding box; exact-count tests with a small pool; memory + sim cost; warning updates; switch to turn off.
- Agent rules: `nice cargo -j 3`, one cargo at a time, foreground, no polling, no workaround of permission denials (report), timed runs hold
  `tools/unity-lock.sh`, delete target/debug, leave release build, no game process left, commit by path with the attribution line, no push.
- Then: particles (after owner approves plan), Save button. One agent at a time. Look at pictures before showing. Report Noita in chat.
- Disk 21 GB free; full `Screenshots/` (~5.5 GB) needs owner OK. `git stash@{0}` (VT 270b WIP) never drop. Leave dirty Logs/Screenshots alone.
- Voxel doc `https://claude.ai/artifact/DrfR6aQJHYmhnQ2Syu33Hq`; archive 2 slug ed593655-9545-45ee-981d-b89c25a6f95a.

## Ready-to-paste prompt
> Read tools/overnight/SUPERVISOR.md and SESSION_HANDOFF.md. You supervise; you do no engineering yourself; Noita has priority over the
> voxel queue (held). Your first message: relay SESSION_HANDOFF.md "For the owner" briefly in plain words. Then start the approved Noita
> block-freeing step with one Sonnet subagent as described under "Next supervisor". Clean up disk space whenever relevant.
