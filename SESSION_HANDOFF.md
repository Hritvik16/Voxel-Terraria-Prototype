# Session handoff -- 2026-11-21 ~11:20 (supervisor; queue 254 (timing, running) -> 255 (timing); 2 owner questions open)

## For the owner
Why: this supervisor chat handled 6 task events (rules say hand off after ~3-4), so a fresh, cheaper session takes over.
Covered in this chat (20 Nov evening to 21 Nov morning):
- Finished and reported in the doc (Task reports tab, newest first, each with a picture I looked at):
  238 (forest cost split: dense trees ~54 ms of the 140 ms frame; FSR 3 off saves a surprising 59 ms),
  250 (voxel grass stubs: ~0 MB, slightly cheaper to draw), 251 (leaf sun dapples near you sharp again: 100 %, was 37 %),
  252 (engine-phase merged into main `3a4ca0a` and pushed; rollback `412e04e`; whole suite 1,224 pass),
  252b (cached sunlight timing landed on its stop line: 16.4 ms vs 15 -> your question Q-252b),
  253 (boulders and logs: cheap to draw, memory limit = density 2).
- I added two tasks: 254 (does FSR 3's camera shake break sun reuse? timed) and 255 (frame-budget check after the merge; it should have
  run BEFORE the merge per our rule, I missed that and said so in the doc as G-252).
- You asked to pause builds for an hour at 09:03; it resumed at 10:03 by itself. The worker was told by message.
- Timing tasks now wait until you have left the Mac alone (30 min for 254, 45 min for 255) via `release-when-idle.sh` windows.
Running now: 254 (started 11:08, timed: please leave the Mac alone). Next: 255 (also timed, ~1 h 45 min). After that the queue is EMPTY.
Open for you (Questions for you tab, both with pictures): **Q-252b** keep going with cached sunlight (recommended (b) go) or drop it;
**Q-250** do you want voxel grass stubs (recommended (a) yes, tune first). A one-line "recommended for both" gives the queue its next work.
Close THIS window once the new one is up: it is tmux session `voxel-sup` -> `! tmux kill-session -t voxel-sup` (check `tmux ls` first; never kill `overnight`).

## Next supervisor
- First: `tmux ls`, `tail -5 Logs/overnight/runner.log`, `ls tools/overnight/queue tools/overnight/later`. Arm the watcher with Bash
  `run_in_background`: `tools/overnight/wait-task-end.sh` (exits on the next done / BLOCKED / runner end; re-arm after every event).
- Watcher tab: check `ps -axo tty,command | grep -c '^ttys.*[w]atch-task.sh; sleep'` (one was opened 20 Nov 17:30).
- Runner: tmux `overnight:0` (window name "bash"). Restart if ended: `tmux send-keys -t overnight:0 "IDLE_MIN=0 caffeinate -ims nice -n 10 tools/overnight/run-queue.sh" Enter`.
- **Queue runs dry after 255.** Owner-independent candidates are thin: later/40 (old bug, check it still applies), later/184c (blocked; its
  HANDOFF is mislabelled with 170's text -- read `blocked/184c*.HANDOFF.md` and the patch before requeueing). Better: get Q-252b/Q-250 answered.
  If Q-252b = (b): queue 247c (`-suncache 1`, OFF by default, near legs reused 1 in 4, proof includes the build cost; amendment 8.18 sec. 6).
  If Q-250 = (a): queue a fringe look pass (sparser/shorter on savanna close-up, colour variation, fill the bare top-layer patches = small memory, shells 1-3 + dig floating fix).
- 254 result decides: fsr3_j0 saves >= ~40 of the 59 ms -> propose a jitter-proof sun reuse (owner approves design); < ~15 -> split `ups_none` further.
- 255: PASS -> nothing; WARN -> queue a split for that step; FAIL -> owner (fix forward or roll main back to 412e04e). It sets BUDGET_COUNT (now 2: 250, 253).
- Doc (Queue decisions, https://claude.ai/artifact/DrfR6aQJHYmhnQ2Syu33Hq, container {kind:"project",id:"DrfR6aQJHYmhnQ2Syu33Hq"}):
  Now node 5b31b670-4acc (rev 14: intro `mk2vq5dkmp6.4`, table `mk2vq5dkmp6.12174`, waiting `mk2vq5dkmp6.619`); Questions node e733c3c0-08fd
  (rev 15: newest Q-252b heading `mk2vq5dkmp6.11604`, Q-250 `mk2vq5dkmp6.9280`, Going-ahead heading `mk2vq5dkmp6.8727`); Task reports node
  bf8cb8f4-1d14 (rev 13: newest heading 253 `mk2vq5dkmp6.15893`, insert before); Answered node 4e4a30eb-dbfc.
  Edits: `update(ref {object:"node",id}, engine "prose", container, payload {ops:[...]})` (NOT `batch` with op). Read changes with
  `read(... payload {kind:"view",sinceRev:N})`. Images: Artifact publish {url: doc, asset:true, file_path} -> docs `create` object "blob",
  engine "blob", payload {asset:id} -> `![alt](blob/<id>)`.
- Archive vol 2 (https://claude.ai/artifact/WJup96K4oCyyktm2VhDqsf): recipe in `tools/archive/README.md`; after make_page.py re-apply the
  "Screenshot Archive 2" title/h1 and the lead's volume-1 link (sed). Folders 210-249 except 238 were never archived (backfill when idle).
- NOT committed by me: `Assets/Scenes/Playground.unity`, `Logs/TerrainGen/*`, untracked `ParallelEquivalenceTests.cs` / `TestPar.cs` (origin unknown; ask before touching).

## Ready-to-paste prompt
> Read tools/overnight/SUPERVISOR.md and SESSION_HANDOFF.md, then supervise the overnight queue. You do no engineering yourself.
> Arm tools/overnight/wait-task-end.sh in the background so each finished task wakes you. After every finished task, update the
> "Queue decisions" doc right away (short report with pictures you looked at, rewrite the Now tab), keep one owner-independent task
> queued, and put any question for me in the "Questions for you" tab in plain words. Start by telling me why this new session started
> and what the previous chat covered (SESSION_HANDOFF.md, "For the owner").
