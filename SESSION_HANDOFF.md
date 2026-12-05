# Session handoff -- 2026-12-04 ~20:30 (supervisor; transcript > 8 MB)

## For the owner  (new supervisor: relay ALL of this in plain words as your first message)
Why: the last chat got long, so a fresh one took over at a clean stopping point (nothing was running).
**Noita today** (`~/Desktop/3D Noita Prototype`, branch main `dd29375`, release build ready; run
`cd ~/"Desktop/3D Noita Prototype" && NOITA_ARENA=1 cargo run --release -p game_app`; without NOITA_ARENA = normal play):
- Fixed: liquid duplication on big pours (exact counts now) and a real lost wake-up that made water vanish.
- New glass stages merged: T original, Y long channel, U tray, I tall column, J small tank, K stepped, N U-vessel; Z moves taps there.
- Restless walk trial: off by default (`NOITA_WALK=1`); not recommended as a replacement.
- Modularity: crates sound, not yet easy to scale (pool slots never freed, hand-copied shader constants, huge game.rs).
- Performance check: normal play and arena hold 60 fps (p50 16.6 ms). Real problem = LAVA BREACH: ~1,294 active chunks, sim 35 ms/tick,
  sim throttled to 15 Hz. The old 128 ms frame was the voxel game running at the same time. Fixed dropped redraws (124 -> 4 in arena).
  Dark water in the tall column is lighting only (face lit just by the player lamp, shadowed by the deck; no ambient) -- not changed.
  New stages cost ~30 MB steady. Tests 143 pass / 0 fail / 4 ignored.
**Your questions answered:** square puddles = puddle edges lining up with 16-voxel block borders; falling-liquid flicker = whole voxels,
jumps of up to 3 per ~30 Hz step, no in-between drawing, small pulsing tap (read from code, not measured); sloshing needs motion memory
(suggested a surface speed map, harness first) -- discussion only, nothing approved. Noita research: 64x64 blocks, dirty rects, 4-pass
checkerboard, 32 px margin (developer, 80.lv); saved per 512x512 file (wiki); off-screen behaviour not found.
**Approved, next, in this order:** (1) square-puddle fix, (2) full-room counter + warning, (3) free settled blocks keeping contents, then
push out farthest resting ones, (4) LAST: Save button saving to disk. All being started by this new session.
**Waiting on you:** lava breach sim cost (proposal: time the sim sub-passes first, then park settled liquid sooner or spread a tick);
dark column (proposal: a fill lamp in the arena only).
**Voxel Terraria:** on hold until Noita is done. 271b (paths, `-roads 1`, OFF) finished, in the doc and archive. 271c + 274 wait.

## Owner, 2026-12-04 evening (chat)
- APPROVED: option A = liquid diagonal slide only when supported (like sand; falling-liquid-looks-like-powder). Start after the square-puddle
  agent finishes, BEFORE step (2). Default ON if tests pass, with a switch to compare; headless before/after stream pictures; exact conservation.
- Momentum: NOT approved to implement; owner wants to discuss (Noita's approach, implications, alternatives).

- Step (1) square puddles DONE: Noita `39e472c`, `62d6543`; ON by default (`NOITA_SEAM_WAKE=0` off); 147 pass / 0 fail / 4 ignored;
  headless only, not tried in game. Cost on 100k pours: median 3.0-3.3 -> 4.1-4.6 ms, over 5 ms budget 19-26% -> 59-65%. Owner to confirm ON.
- Option A agent RUNNING (started after step 1). Then steps (2)-(4). Old window voxel-sup-1214 closed.

- Owner chose design 2, FREE PARTICLES only (disturbed voxels leave the grid, fly with velocity, settle back) for forces: no per-voxel
  velocity, no surface speed map, no fall-speed bits. Next after option A: a design plan (no code) for the owner; asked about triggers and
  order vs steps (2)-(4). Not yet approved to implement.

- Particles (owner): built when recommended = AFTER step (2) full-room counter; plan/foundations must cover ALL triggers: impacts+explosions,
  falling streams, wind/spell pushes. Plan must answer how fall speed is known (idea: free-falling liquid becomes a particle, which carries
  real speed; check count limits and flicker). Plan = doc/no code, after option A; owner approves before build.

- AGREED ORDER (owner "Yeah this sounds good", 2026-12-04, replaces earlier order): finish option A -> particle design plan (doc, no code,
  foundations for all triggers; first impacts/explosions) -> full-room counter -> free settled blocks -> particles build (owner OKs plan
  first) -> Save button -> play, then judge velocity. Grid velocity PARKED; the 6 liquid bits stay free (3 sub apparently unused, verify);
  later experiment if falls still look wrong: fall speed in 3 spare bits. Before calling the PoC done: lava-breach cost (first time the sim
  sub-passes).

- Option A DONE: Noita `8148ad7`, `037fff1`; ON (`NOITA_LIQUID_SUPPORT=0` off); 149 pass / 0 fail / 7 ignored. Tap stream narrower but still
  broken plates; thin stream falls ~3 instead of ~6 voxels/tick. Owner to decide: keep it; try stopping the other two mid-air sideways moves
  (pass 2 pull, slide off falling liquid). Particle plan agent RUNNING (docs/PARTICLE_PLAN.md, no code).

- Owner: KEEP the liquid support check ("a lot better now"; still sees gaps). Tap emits one ~7-voxel blob per sim tick; offered a continuous-tap
  experiment after the particle plan (not yet approved).

- Particle plan DONE: Noita `881a378`, docs/PARTICLE_PLAN.md; 4 owner questions open (recommended A for all). Found: explosions delete liquid
  today; suspected one-buffer write loss on parked chunk (unverified). Step (2) full-room counter agent RUNNING (also checks that bug, no fix).
  Offered, unanswered: continuous-tap experiment.

- Step (2) counter DONE: Noita `4bd4f92`, `b65f889`. Full room: moving material held (stuck until woken), poured/painted material lost;
  owner decision open (recommend leave until freeing). Parked-chunk bug CONFIRMED; fix agent RUNNING (recommended default). Then step (3)
  block freeing (must wake neighbours of refused blocks). One gpu_engine frame-time gate flaky when warm.

## Next supervisor
- Close the old window: auto mode blocks it -- ask the owner to send ALONE `! tmux kill-session -t voxel-sup-1214`. Never close `overnight`
  without the owner (the runner has ended because of PAUSE; the window may be gone).
- Do NOT restart the voxel queue: "prioritize noita over VT until noita is done" (owner 2026-12-04). When done, confirm with owner,
  then `rm tools/overnight/PAUSE; IDLE_MIN=0 tools/overnight/start.sh --resume`.
- Start step (1) now: one Sonnet subagent (approved). Brief: wake the neighbour block when liquid reaches a border; FIRST a headless test
  that confirms or rules out that cause of seam-aligned edges (measured: 71 % of a 20k ball's dry edge on chunk seams, rule #5);
  exact conservation; blocks must still sleep (active chunks over time); before/after top-down pictures like captures/measure/walk/;
  cost in sim time/memory; keep behind a switch only if there is a real trade-off. If it fails, fallback idea C (rule looks into sleeping
  blocks) -- ask first. Then (2), (3) (exact-count tests, GPU->CPU readback), (4), one agent at a time on main.
- Agent rules: `nice cargo -j 3`, one cargo at a time, foreground waits, no background polling, delete target/debug after tests, leave a
  release build, no game process left, timed runs hold `tools/unity-lock.sh`, commit with the attribution line. Usage: parallel agents
  hit the 5-hour limit twice today; on a limit, resume with SendMessage (a new session cannot resume old agents).
- Show the owner pictures (look at them first). Report Noita in chat (not in the Queue decisions doc).
- Disk 18 GB free. `Builds/*_BackUpThisFolder*`: delete once > 24 h old with no Unity/lock. Full `Screenshots/` (~5 GB) needs owner OK.
- Voxel doc `https://claude.ai/artifact/DrfR6aQJHYmhnQ2Syu33Hq` (Task reports node bf8cb8f4-1d14, newest heading 271b `mk2vq5dkmp6.45076`;
  Now node 5b31b670-4acc). Archive 2 slug ed593655-9545-45ee-981d-b89c25a6f95a (`tools/archive/README.md`).
- `tools/cleanup-disk.sh` hang = task 274. `git stash@{0}` (270b WIP) obsolete; never drop it yourself. Leave dirty Logs/Screenshots alone.

## Ready-to-paste prompt
> Read tools/overnight/SUPERVISOR.md and SESSION_HANDOFF.md. You supervise; you do no engineering yourself; Noita has priority over the
> voxel queue (held). Your first message: relay SESSION_HANDOFF.md "For the owner" in plain words. Then start the approved Noita step 1
> (square-puddle fix) with one Sonnet subagent as described under "Next supervisor". Clean up disk space whenever relevant.
