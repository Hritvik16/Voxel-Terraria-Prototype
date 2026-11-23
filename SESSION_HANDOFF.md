# Session handoff -- 2026-11-22 ~23:05 (supervisor; queue 266 nightly suite running, then empty; two owner questions open)

## For the owner
Why: this supervisor handled 4 finished tasks (the size rule: hand off after 3-4), so a fresh session takes over.
Covered (22 Nov 11:05 to 23:05):
- You said yes to the towns-and-routes question batch: **Q-T1..Q-T4** are in "Questions for you" (visible roads, town size/streets, building order, waymarks), each with seed-42 pictures.
- **263** done: full test run 38 -> 14.5 min. **262** (R3) stopped for you: sun hits 70 -> 84 %, no frame-time gain; recorded as "G-262 going ahead: keep R3 OFF".
- **265** done: the 2 red nightly checks were stale tests (since task 186), now green. **264** done: cached sunlight cuts the worst forest view 128-143 -> 95 ms; asks **Q-264: turn it ON by default?** (pictures in the doc).
Running now: 266 (nightly suite, ~90 min, Sonnet, no code). Queue behind it is EMPTY: everything left needs your answers (Q-264, Q-T1..T4).
Open for you: Q-264 and Q-T1..Q-T4. Old supervisor windows: close `voxel-sup-1628` and `voxel-sup-1105` (this one) with `! tmux kill-session -t <name>` once the new window is up (never `overnight`).

## Next supervisor
- First: `tmux ls`, `tail -5 Logs/overnight/runner.log`, `ls tools/overnight/queue tools/overnight/later`. Arm `tools/overnight/wait-task-end.sh` (Bash run_in_background; re-arm after every event).
- If the owner answered Q-264 (a): queue a task = flip `-suncache` default ON (one line) + `run-budget-check.sh --rebaseline` (timed, idle Mac; release with `release-when-idle.sh`, 264 pattern). Move Q-264 to Answered.
- If the owner answered Q-T1..T4: write a placement planning task (streets/square, building variety) per the answers; terrain carving (Q-T1 a) needs the owner's OK already given by answering.
- Blocked files: 262 (answered by G-262: leave blocked or move to done by hand), 264 handoff is in blocked/ too (its result is in the doc).
- Runner: tmux `overnight:0`. If it ended: `tmux send-keys -t overnight:0 "IDLE_MIN=0 caffeinate -ims nice -n 10 tools/overnight/run-queue.sh" Enter`.
  `release-when-idle.sh` windows: `gate262` is waiting (262 is in `later/`). The older windows `idlegate`, `gate257`, `gate258` are finished/stale (not Claude sessions).
  The runner picks done tasks by `done/<timestamp>_<name>.md` -- a done file WITHOUT the timestamp prefix does not satisfy a `Requires:` (bit me with 257).
- 262 = R3 behind `-reusesub 0|1` (off by default), then owner looks at off | on | diff stills; 264 = timed cache on/off ABBA + widen memory tolerances in
  PERF_BUDGET.json. 263 outcome: `SUITE=all` <= 15 min; it queues `later/NIGHTLY-suite-nightly.md` (release after the timing tasks, a night run of `SUITE=nightly`).
- Owner-independent work is THIN after these: later/ has only old/owner-gated items (79, 106, 107, 37c, 170, 239). If the queue would run dry, ask in the doc
  rather than invent work. BUDGET_COUNT is 0 (261).
- Doc (Queue decisions, https://claude.ai/artifact/DrfR6aQJHYmhnQ2Syu33Hq, container {kind:"project",id:"DrfR6aQJHYmhnQ2Syu33Hq"}):
  Now node 5b31b670-4acc (table `mk2vq5dkmp6.14562`: label paragraphs .14595/.14800/.14901 hold "Running / Next / After"; their cells .14618/.14677, .14806/.14830/.14884,
  .14912/.14963/.15057; Done row .15214; waiting paragraph .619; perf table cells .987/.1028/.1069/.1161; updated-line .4);
  Questions node e733c3c0-08fd (empty of open questions: new ones go right after the intro paragraph `mk2vq5dkmp6.18`; "Going ahead unless you object" heading `.8727`);
  Task reports node bf8cb8f4-1d14 (newest heading 261 `mk2vq5dkmp6.27358`, insert before it); Answered node 4e4a30eb-dbfc (newest heading `mk2vq5dkmp6.7412`).
  Edits: `update(ref {object:"node",id}, engine "prose", container, payload {ops:[...]})`. A whole-block `replace`/`delete` needs `ifHash`+`ifRev` or `"force": true`
  (fine for blocks I wrote). A table cell's id is a cell; replace its PARAGRAPH. Images: Artifact publish {url: doc, asset:true, file_path} -> docs
  `create` object "blob", engine "blob", payload {asset:id} -> `![alt](blob/<id>)`.
- Archive vol 2 (https://claude.ai/artifact/WJup96K4oCyyktm2VhDqsf; recipe `tools/archive/README.md`): 254, 255, 40 were added; 256-261 and folders 210-249
  (except 238) are NOT archived yet (backfill when idle).
- NOT committed by me: `Assets/Scenes/Playground.unity`, `Logs/TerrainGen/*`, `Screenshots/*` (git-ignored).
- Tool gotcha: auto mode blocks `tmux kill-session` for me (give the owner a one-line `!` command) and blocks a whole shell command that contains it.

## Ready-to-paste prompt
> Read tools/overnight/SUPERVISOR.md and SESSION_HANDOFF.md, then supervise the overnight queue. You do no engineering yourself.
> Arm tools/overnight/wait-task-end.sh in the background so each finished task wakes you. After every finished task, update the
> "Queue decisions" doc right away (short report with pictures you looked at, rewrite the Now tab), keep one owner-independent task
> queued, and put any question for me in the "Questions for you" tab in plain words. The owner said yes to a gameplay-planning
> question batch (towns and routes first): draft it into the Questions tab after the first event is handled. Start by telling me why
> this new session started and what the previous chat covered (SESSION_HANDOFF.md, "For the owner").
