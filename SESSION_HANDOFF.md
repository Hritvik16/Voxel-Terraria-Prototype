# Session handoff -- 2026-11-22 ~11:15 (supervisor; queue 263 running -> 262 (timed, idle gate) -> 264 (timed, parked); no open owner questions)

## For the owner
Why: this supervisor chat passed 8 MB (the size hint), so a fresh, cheaper session takes over.
Covered in this chat (21 Nov 16:28 to 22 Nov 11:15):
- **257** (camera shake vs reuse): FSR 3's shake breaks BOTH the sun and the sky-fill histories (~57 of the 65 ms the shake costs at the forest view).
- **260** (fix R1): built, exact, default ON, but it barely helps (hits 66.9 -> 68.6 %): most misses are sub-pixel faces. You said **R3 yes (Q-260 a)**.
- **258** (budget re-check): FAIL on a clean Mac, but launches disagree by 19-27 ms. **261** re-baselined on the median of 3 clean launches: all four
  worst views are FASTER than on 18 Nov (walk 32, forest 16 deg 124, jungle noon 60, night 46 ms). You said **keep main (Q-258 c)**.
- **256** (sun cache): built, 0 leaks, OFF in play; near shadow edges are sharper. You said **accept (Q-256 a)**.
- Your other answers: **Q-259 (a)** nightly test tier -> task 263 (running); **Q-30fps (a)**: written target = 30 fps in typical views, the dense forest at
  dawn/dusk may drop to 20 fps (50 ms); we stop chasing 33 ms in the worst view (PERF_SLICE_BUDGETS.md D1/D3; PREAMBLE already carries the give-up order).
- You asked for a status/sessions summary, a pause (07:21-08:08, since resumed), and closed the old supervisor window.
Running now: 263 (test run in tiers, started 10:56, not timed). Next: 262 (R3, timed: starts by itself after 20 min without input), then 264
(sun cache timed ABBA, after 262; release it with the idle gate when 262 is done). Sessions: this supervisor and the queue worker; the new supervisor
window replaces this one: close it with `! tmux kill-session -t <old name>` (check `tmux ls` first; never kill `overnight`).
Open for you: nothing. You said yes to the **gameplay-planning question batch** (towns and routes first): the new session drafts it.

## Next supervisor
- First: `tmux ls`, `tail -5 Logs/overnight/runner.log`, `ls tools/overnight/queue tools/overnight/later`. Arm the watcher (Bash `run_in_background`):
  `tools/overnight/wait-task-end.sh` (exits on the next done / BLOCKED / runner end; re-arm after every event). Watcher tab check:
  `ps -axo tty,command | grep -c '^ttys.*[w]atch-task.sh; sleep'`.
- **Do the gameplay-planning batch first (owner said yes, 2026-11-22):** read `tools/overnight/OWNER_TOPICS.md` (Talks to have: trees, towns + routes, foliage, pre-character),
  the game-design brief (CLAUDE.md link), `DESIGN_LARGE_WORLD_AND_TERRAIN_OVERHAUL.md` sec. 12-15, and the done tasks 187/190 (site planner, towns on sites),
  36 (routes). Write ONE batch of specific questions (towns and routes first) into the "Questions for you" tab: each with its own picture (look at it first;
  if no picture shows the point, queue a capture-only QA pose first), a small numbers table, options with costs, recommendation first, a "Your answer:" line.
  Owner prefers questions in batches, plain words, no long explanations.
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
