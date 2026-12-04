# Session handoff -- 2026-12-03 ~15:45 (supervisor; voxel queue running 270b2, Noita waiting on two owner answers)

## Update 2026-12-03 19:45
- 270b2 done (`169cefd`), reported in the doc + archive volume 2. 270b3 hit the usage limit, retried, started again 19:29.
- Noita: owner approved the thin-layer fix; Sonnet worker landed it (`9ef23e4`, tree clean, 120 pass / 1 fail / 3 ignored). N1 is answered (no gliding, in).
  Waiting on owner: (a) terraces left on big pours (37 % of cells above 1/8), (b) `test_2_column_pressure_drain` now flaky (84.99-85.5 % vs > 85 %, not loosened),
  (c) should a connected thin sheet soak into dry rock; then N2 (which of the motion effects, clips re-recorded). Sheets: `captures/thinlayer/`.

## For the owner
Why: this chat grew to ~11 MB (your hand-off rule). Nothing is lost. What you asked and what happened:
- **Gemini's voxel work** (branch `agy/improvements`, 5 commits, SUITE=all 1282/0/38): you chose to land it in pieces, without its three reversals
  (valve hysteresis, torch buffer growth, 3x3 view eviction), after finishing 270b.
- **Queue resumed** on `engine-phase`: **270b done** (shade flicker halved, ON in play), **270b1 done** (quit crash, torches, fluid bounds). Running: 270b2. Then 270b3-b6, 270c, 271b, 271c.
- **Noita prototype** (`~/Desktop/3D Noita Prototype`, Rust; Sonnet workers): slabs, "spells do nothing", falling through floors, smooth motion, double damage,
  fluid edges all fixed and tested (118 passed, 0 failed, 3 ignored). You played it: slabs and spells confirmed fixed. Open: fluids are hard to read in motion.
- **Your rules from today:** Noita gets priority if the usage limit is tight, but keep both running in parallel. Direct hits must not do double damage.
Open for you (asked in chat, unanswered): **N1** use "no gliding" for Noita fluids (recommended yes; pictures `~/Desktop/3D Noita Prototype/captures/noglide/glide_*.png`)?
**N2** then pick motion options again on the new clips (recommended yes)? Batches D (chunks sleep, Opus) and E (enemies ignore terrain) wait for your play.
New to mention: a black square stays under torches (older torch-light flaw, seen in 270b1's picture).
Close the old supervisor window (this chat, tmux session `0`) once the new one is up. Never close `overnight`.

## Next supervisor
- First: `tail -5 Logs/overnight/runner.log`; arm `tools/overnight/wait-task-end.sh` (Bash run_in_background; re-arm after every event).
  On each done event: doc report + images you looked at + Now tab, at once.
- Doc `https://claude.ai/artifact/DrfR6aQJHYmhnQ2Syu33Hq` (container {kind:"project",id:"DrfR6aQJHYmhnQ2Syu33Hq"}): Task reports node `bf8cb8f4-1d14`
  (insert the next report before the newest heading, 270b1; find it with a `search` read for "270b1:"); Now node `5b31b670-4acc`, cells: Running .23496/.23519,
  Next .23604/.23621, Then .23708/.23740, Done .23974/.23999, updated line .4 (prefix `mk2vq5dkmp6`; replace with as "markdown" + force true; "text" keeps old code style).
  Images: Artifact publish asset:true -> docs create object "blob" engine "blob" payload {asset:id} -> `![alt](blob/<id>)`. Load the docs skill first.
- Gemini tasks: each file lists what not to take. 270b5 and 270b6 carry the hard warnings (ABA in PruneRecordIfClean, paused-sun `next` slot). Gemini's audit:
  `~/.gemini/antigravity-cli/brain/fc6a0f8e-51d1-41aa-994d-6158bae3649e/project_analysis.md`. Wave 6 ideas are parked in `later/272`, `later/273`.
- `git stash@{0}` (270b WIP) is obsolete (committed 934be49) but keep it until the owner says drop. Never `git stash drop` yourself.
- Auto mode blocked removing PAUSE + starting the queue in one command; the owner runs `! tools/overnight/start.sh --resume` if the queue ended.
- "Pause builds" = `tools/heavy.sh pause` + `touch tools/overnight/PAUSE`; resume = reverse.
- **Noita**: not part of the queue; you run Sonnet subagents for it when the owner approves (one editor at a time, aim ~150k tokens). HEAD `cba7778`, tree clean.
  If N1 = yes: the experiment patch is `captures/noglide/noglide.patch` (pass3_ca.wgsl: thin cells move only to a drop). One test then fails
  (`liquid_settle::thin_liquid_reaches_a_drop_several_voxels_away`); task = land it, keep nearby draining (decide the reach with the owner's answer), smooth the sheet's
  dark lines and the uneven basin edge, measure the 270-moving-voxel scene at rest, re-shoot `captures/motion` (opts 0 and the four bits) -> then N2. Sim is not bit-deterministic run to run (noted, unchecked).
  Test command: `nice cargo test --workspace --no-fail-fast`; the 1500 ms world-gen test fails only when the Mac is loaded (passed at 11:03 and 15:05).
- Not committed by me, leave alone: dirty Logs/TerrainGen, Screenshots, tools/overnight moves.

## Ready-to-paste prompt
> Read tools/overnight/SUPERVISOR.md and SESSION_HANDOFF.md, then supervise the overnight queue. You do no voxel engineering yourself; the Noita prototype
> (in SESSION_HANDOFF.md) is worked by Sonnet subagents only when I approve a step. Arm tools/overnight/wait-task-end.sh in the background so each finished
> task wakes you. After every finished task, update the "Queue decisions" doc right away (short report with pictures you looked at, rewrite the Now tab). Start by
> telling me why this new session started, what the previous chat covered (SESSION_HANDOFF.md, "For the owner"), and the two Noita questions N1 and N2 that wait for me.
