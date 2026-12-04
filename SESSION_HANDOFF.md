# Session handoff -- 2026-12-03 ~20:50 (supervisor; queue resumed; Noita discussion with the owner continues in the NEW session)

## Update 2026-12-04 ~01:12 (supervisor) -- tell the owner in the morning
- Whole-voxel Noita is DONE: branch `whole-voxel` (head 8486756), worktree `~/Desktop/3D Noita Prototype - whole voxel`; worker reports 125 pass / 0 fail / 3 ignored. Old checkout unchanged (63bd0dd). Sheets `~/Desktop/3D Noita Prototype/captures/whole/` (supervisor looked). Owner has NOT played it. 20 fps still unexplained.
- Play new: `cd ~/"Desktop/3D Noita Prototype - whole voxel" && cargo run --release -p game_app` (`NOITA_POUR_MULT=8` in front = bigger pour). Old: same in `~/"Desktop/3D Noita Prototype"`. Never share CARGO_TARGET_DIR between them.
- Deleted both Noita `target/debug` (rebuilt by the next test run); release builds kept. Free 27 GB. 270b4 running since 00:17.

## Update 2026-12-04 ~01:05 (supervisor)
- Owner asleep: "keep an eye on things and clean up whenever relevant so that you don't build up space on my laptop".
- Cleaned: 866 old rig-capture items (> 7 days, uncited; script's A5 rule) in Application Support, free 12 -> 25 GB. List: `Logs/cleanup/DELETED_20261204.txt`.
- `tools/cleanup-disk.sh` hangs > 10 min in its reference check (BSD `grep -oFh -f` on a 6.7 MB corpus); stopped it, used a Python check instead. Needs a fix (queue as small tool task).
- Later: Noita `target/debug` dirs (both checkouts) once the whole-voxel worker is done; `Builds/*_BackUpThisFolder*` (4.5 GB) once older than 24 h. NOT without owner: `Screenshots/` full-res (5 GB).

## Update 2026-12-04 00:12 (supervisor voxel-sup-2050)
- Owner after playing cubes: go ahead with (a) true whole-voxel liquid (wants data and visuals 1:1); (b) cube drawing also acceptable (it already exists, key K). Everything looked and played much better, EXCEPT fps dropped to 20 (cause not found). Owner had not realised cubes show more water than there is.
- Sonnet subagent (inside voxel-sup-2050) does (a) on branch `whole-voxel`, worktree `~/Desktop/3D Noita Prototype - whole voxel`; hit the 5-hour limit, resumed 00:12.
- Voxel queue: waiting out the usage limit on 270b4 since ~22:17, retries every 20 min by itself. Old windows `0` and `voxel-sup` closed.

## Cube look worker REPORTED (old session, after handoff) -- the old `voxel-sup` window may now be closed
- `63bd0dd` (local, not pushed), release build up to date. In game press `K` (or `NOITA_CUBES=1 cargo run --release -p game_app` in the prototype folder); off by default;
  restart a running game. Drawing only (liquids; crosshair pixel keeps the true height). Tests 121 pass / 0 fail / 3 ignored (drain test passed this run).
- Sheets (top off, bottom on): `~/Desktop/3D Noita Prototype/captures/cubes/cubes_A_pour.png`, `cubes_D_pool_notch.png`. LOOK before showing the owner.
- Worker's view: falling water reads as droplet blocks, floor stripes gone; but a thin film becomes a 12.5 cm slab (looks like far more water), pool/spill look flat
  with little visible activity, dense stream merges into a blob, black sawtooth side faces at the pour puddle's left edge, a dark blue line under the top of the column.
  Not played live; lava not captured.

## For the owner  (new supervisor: relay ALL of this, in plain words, as your first message; the owner asked to continue the discussion there)
Why: the last chat got large and you asked for a new session now. Done in it: 270b2 and 270b3 reported in the doc (fluid memory -162 MiB);
Noita thin-layer fix landed (`9ef23e4`; 120 pass / 1 intermittent fail / 3 ignored; you: "looks and plays a lot better", but layered puddles remain);
you answered: soaking into rock stays as is. Running now: voxel queue (resumed 20:49 with your command, 270b4 next) and one Sonnet worker adding your
"draw each liquid voxel as a full cube" on/off look test (off by default; before/after sheets `captures/cubes/`).

### Answers to your last three questions
**1. If every liquid voxel is drawn as a full cube, do we need the levelling in the data?** Not for the look of height steps: 1/8 and 8/8 look the same, so
differences between neighbours become invisible and no data change is needed for the test. What drawing cannot fix: liquid really stacked two or more voxels
high still looks stacked. What it distorts: a 1/8 cell looks like 8x the liquid, so one block of water spreading into eight thin cells looks like eight blocks
(water seems to multiply); a nearly empty pool top looks full; collision and the amounts underneath are unchanged. If you keep the cube look, the fine
levelling rules mostly stop earning their keep.
**2. Why is whole-voxel liquid a "large rewrite"?** Today each liquid voxel stores an amount (1-8 eighths). Whole-voxel (like Noita's pixels) means a voxel is
liquid or empty. The new movement rules would be SIMPLER; the work is that many things count eighths: flow and merge rules, the pressure pass that drains tall
columns, water-on-fire and acid reactions (they remove one eighth), rock soaking, the flask amount, particles, drawing, many tests, and the spec.
One catch: in 3D a lone block on a flat floor either keeps sliding (what you disliked) or needs a rule "only move toward a drop it can see", so a few real
stacked blocks could still be left. I have not scoped the effort; I would not promise it is one worker session.
**3. "This all seems complicated."** Agreed. Most of the complexity (eighths, merge rules, three guards on rock soaking) follows from storing eighths, which the
execution spec asks for. For a "minimal stuff that makes Noita Noita" prototype, whole voxels fit better. **My recommendation:** judge the cube look first. If you
like it, have a worker try whole-voxel liquid on a separate branch (so today's version stays), and rewrite the spec's liquid section to match if it wins.

### Still open from before
- Dark lines at height steps: wait for the cube test (it covers this).
- Water drains off ledges very slightly slower; one test (`test_2_column_pressure_drain`, needs > 85 %, gets 84.99-85.5) fails now and then. I recommend fixing
  the speed, not lowering the test. Moot if liquid becomes whole voxels, so decide after the look test.
- N2 (which motion effects to keep): after the look is settled.
- 30 fps on big pours: the voxel queue was running Unity 19:29-20:33 and runs again now; the new rule's GPU cost was never measured. Retest on a quiet Mac
  (`tools/heavy.sh pause` drains the queue); if it still drops, measure old (`cba7778`) against new.
- Voxels in Noita are 12.5 cm, not 10.

## Next supervisor
- DO NOT close the old supervisor window (tmux `voxel-sup`) yet: the cube-look Sonnet worker runs INSIDE it. The old session will SendMessage you its result
  (or check: `git -C ~/'Desktop/3D Noita Prototype' log --oneline | head -2` shows a new commit after `9ef23e4`, clean tree, `captures/cubes/cubes_*.png` exist).
  Only then show the owner the sheets (look at them first) and close `voxel-sup`. Also close tmux `0` (older supervisor) if still there (auto mode may need the owner's `!`).
- First: `tail -5 Logs/overnight/runner.log`; arm `tools/overnight/wait-task-end.sh` (Bash run_in_background; re-arm after every event). Check a watch-task Terminal tab exists.
  On each done event: doc report + images you looked at + Now tab, at once; then archive volume 2 (`tools/archive/README.md`).
- 19:34 the memory watchdog killed a Unity run at 10 GB during 270b3 (`Logs/overnight/watchdog.log`; the handoff does not mention it; command line cut off, cause NOT found).
  If it happens again, hold the queue and find the cause.
- Doc Now tab "Running" still says paused: fix it on the next event.
- Doc `https://claude.ai/artifact/DrfR6aQJHYmhnQ2Syu33Hq` (container {kind:"project",id:"DrfR6aQJHYmhnQ2Syu33Hq"}): Task reports node `bf8cb8f4-1d14`
  (insert the next report before the newest heading, 270b1; find it with a `search` read for "270b1:"); Now node `5b31b670-4acc`, cells: Running .23496/.23519,
  Next .23604/.23621, Then .23708/.23740, Done .23974/.23999, updated line .4 (prefix `mk2vq5dkmp6`; replace with as "markdown" + force true; "text" keeps old code style).
  Images: Artifact publish asset:true -> docs create object "blob" engine "blob" payload {asset:id} -> `![alt](blob/<id>)`. Load the docs skill first.
  Update op shapes: insert uses `source` (+`side`), replace uses `with` (+`force`).
- Gemini tasks: each file lists what not to take. 270b5 and 270b6 carry the hard warnings (ABA in PruneRecordIfClean, paused-sun `next` slot). Gemini's audit:
  `~/.gemini/antigravity-cli/brain/fc6a0f8e-51d1-41aa-994d-6158bae3649e/project_analysis.md`. Wave 6 ideas are parked in `later/272`, `later/273`.
- `git stash@{0}` (270b WIP) is obsolete (committed 934be49) but keep it until the owner says drop. Never `git stash drop` yourself.
- Resume after a PAUSE: owner sends alone `! tmux kill-session -t overnight; tools/overnight/start.sh --resume`.
- "Pause builds" = `tools/heavy.sh pause` + `touch tools/overnight/PAUSE`; resume = reverse.
- **Noita**: not part of the queue; Sonnet subagents only when the owner approves a step. Rust, `~/Desktop/3D Noita Prototype`, spec
  `3d_noita_prototype_execution_spec_rust_wgpu_egui.md` (liquid rules ~line 317-332; code departs from it on sliding and 1/8 merging). Tests
  `nice cargo test --workspace --no-fail-fast`. Priority over voxel work if usage is tight, both in parallel otherwise.
- Not committed by me, leave alone: dirty Logs/TerrainGen, Screenshots, tools/overnight moves.

## Ready-to-paste prompt
> Read tools/overnight/SUPERVISOR.md and SESSION_HANDOFF.md, then supervise the overnight queue. You do no voxel engineering yourself; the Noita prototype
> (in SESSION_HANDOFF.md) is worked by Sonnet subagents only when I approve a step. Your first message: relay SESSION_HANDOFF.md "For the owner" including the
> full answers to my three Noita questions, so we continue that discussion. Do not close the old voxel-sup window until its cube-look worker has reported.
> Arm tools/overnight/wait-task-end.sh in the background and update the "Queue decisions" doc after every finished task.
