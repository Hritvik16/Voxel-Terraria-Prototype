# Session handoff -- 2026-11-21 ~16:35 (supervisor; queue 257 (timed, running) -> 258 (timed) -> 256; 1 owner question open: Q-259)

## For the owner
Why: this supervisor chat handled 4 finished tasks (254, 255, 40, 259), the hand-off point in our rules, so a fresh, cheaper session takes over.
Covered in this chat (21 Nov, 11:09 to 16:35):
- Your answers were acted on: **Q-252b (b) go** -> task 256 (cached sunlight, real build, off in play) queued. **Q-250 "not yet, plan foliage"** ->
  grass stubs stay off; "7. Foliage in general" added to the Talks to have tab (brief with pictures before that talk).
- **254**: FSR 3's per-frame camera shake (jitter) is the forest's 59 ms mystery: shake off = 58.5 ms faster (155.6 -> 97.6). Likely the sun-shadow
  reuse never matches. -> I queued **257** (which reuse breaks + a fix design for your approval) and made **256 wait for it** (G-254, "going ahead
  unless you object"; say "256 first" to swap).
- **255** budget check after the merge: NOT CLEAN (Mac in use during the forest runs). Torch changes cleared (night 7.6 ms faster, memory -62.6 MB).
  Jungle noon +5.5 (tol 5; may be spread) and night sky fill +4.8 read over. -> **258** re-runs the whole check when the Mac is idle.
- **40**: the old "black crescent" is the test rigs' old sky lighting (sky fill 0), not a game bug; the game's lighting shows rock. No code.
- **259**: resumed 184c's test-suite speed-up: full run 43 -> 38 min, still over your 15 -> **Q-259** for you (recommended (A): the 23 checks
  >= 25 s move to a nightly run).
- You closed the old supervisor (`voxel-sup`) at my request.
Running now: 257 (timed, started 16:27: please leave the Mac alone). Next: 258 (timed, ~3 h), then 256 (big build, not timed).
Open for you: **Q-259** (Questions for you tab). Close THIS window once the new one is up: tmux session `voxel-sup-1109`
-> `! tmux kill-session -t voxel-sup-1109` (check `tmux ls` first; never kill `overnight`).

## Next supervisor
- First: `tmux ls`, `tail -5 Logs/overnight/runner.log`, `ls tools/overnight/queue tools/overnight/later`. Arm the watcher with Bash
  `run_in_background`: `tools/overnight/wait-task-end.sh` (exits on the next done / BLOCKED / runner end; re-arm after every event).
- Watcher tab: `ps -axo tty,command | grep -c '^ttys.*[w]atch-task.sh; sleep'` (1 at 16:30).
- Runner: tmux `overnight:0`. Restart if ended: `tmux send-keys -t overnight:0 "IDLE_MIN=0 caffeinate -ims nice -n 10 tools/overnight/run-queue.sh" Enter`.
  Idle gates: `tools/overnight/release-when-idle.sh later/<task>.md <MIN>` in a new `overnight` window (both 257 and 258 already released).
- **257 ends with STOP_FOR_OWNER (design approval) by design.** Then: turn its plan (`PLAN_JITTER_PROOF_REUSE.md`) into a plain-words question with
  its hit-rate table; 256 `Requires: 257-plan-jitter-proof-reuse` -- a BLOCKED 257 makes 256 unrunnable ("skip ... blocked"), so on the owner's
  answer move 257 to done (or edit 256's Requires) and, if the answer changes the sun-cache case, rewrite 256 first.
- **258** outcomes are in its file: PASS -> nothing; FAIL on the same rows -> owner (fix forward vs roll main back to 412e04e); NOT CLEAN again ->
  ask the owner for a fixed idle window. BUDGET_COUNT is 2 (250, 253); 256 is HEAVY -> a budget check follows it.
- Q-259: if (A): queue a task that moves the 23 tests >= 25 s (list in `tools/overnight/blocked/259-test-suite-184c-resume.HANDOFF.md`) to
  `[Category("Nightly")]` + schedule a `SUITE=nightly` queue task after the night's timing tasks; (D) = parallelize the top oracles (184c rules).
  Then move 259 to done.
- Owner-independent work is THIN: later/ has only owner-gated or old items (79 LATER-until-owner, 106/107/37c old, 239 fable timing needs 238 rerun).
  If the queue would run dry, ask in the doc rather than inventing work.
- Doc (Queue decisions, https://claude.ai/artifact/DrfR6aQJHYmhnQ2Syu33Hq, container {kind:"project",id:"DrfR6aQJHYmhnQ2Syu33Hq"}):
  Now node 5b31b670-4acc (rev 19: table `mk2vq5dkmp6.14562`, waiting paragraph `mk2vq5dkmp6.619`); Questions node e733c3c0-08fd (rev 39: Q-259
  heading `mk2vq5dkmp6.14506`, its "Your answer:" `mk2vq5dkmp6.16492`; Going-ahead heading `mk2vq5dkmp6.8727`, newest G-254 `mk2vq5dkmp6.13921`);
  Task reports node bf8cb8f4-1d14 (rev 17: newest heading 259 `mk2vq5dkmp6.21119`, insert before); Answered node 4e4a30eb-dbfc (rev 10, newest
  `mk2vq5dkmp6.5905`); Talks to have node db8b8000-1a95. Edits: `update(ref {object:"node",id}, engine "prose", container, payload {ops:[...]})`;
  guards = the PARAGRAPH's h (not the cell's). Read changes with `{kind:"view",sinceRev:N}`. Images: Artifact publish {url: doc, asset:true,
  file_path} -> docs `create` object "blob", engine "blob", payload {asset:id} -> `![alt](blob/<id>)`.
- Archive vol 2 (https://claude.ai/artifact/WJup96K4oCyyktm2VhDqsf): recipe in `tools/archive/README.md`; after make_page.py re-apply the title/h1
  "Screenshot Archive 2" and the lead prefix `Volume 2 (task 197 onward); earlier folders are in <a href="https://claude.ai/artifact/9y7VxxX8FmsDMtVbSyFd2d"
  target="_blank" rel="noopener">Screenshot Archive</a>. ` (sed). Added this chat: 254, 255, 40. Folders 210-249 except 238 never archived (backfill when idle).
- NOT committed by me: `Assets/Scenes/Playground.unity`, `Logs/TerrainGen/*`. (The untracked `ParallelEquivalenceTests.cs` / `TestPar.cs` were 184c's;
  259 committed them.)

## Ready-to-paste prompt
> Read tools/overnight/SUPERVISOR.md and SESSION_HANDOFF.md, then supervise the overnight queue. You do no engineering yourself.
> Arm tools/overnight/wait-task-end.sh in the background so each finished task wakes you. After every finished task, update the
> "Queue decisions" doc right away (short report with pictures you looked at, rewrite the Now tab), keep one owner-independent task
> queued, and put any question for me in the "Questions for you" tab in plain words. Start by telling me why this new session started
> and what the previous chat covered (SESSION_HANDOFF.md, "For the owner").
