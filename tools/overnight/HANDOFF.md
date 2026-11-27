# 269 sun shadow cache ON by default in play: DONE. Commit `3dd6037` (owner Q-264 (a)).

## What changed
- `PlaySettings.sunCache` (default true; `-suncache 0|1`; an old settings file gets on), F6 row "Sun shadow cache" (live).
- `tools/play-flags.sh` has `-suncache 1` (so `MODE=playwalk` and the budget check run with it). run-play.sh comment; TASKS.md.
- `RaymarchFeature.SetSunCacheLive(on)`: turning it on again rebuilds the cache (edits made while off never reach it).
- The engine's bare default stays OFF: rigs and identity gates are unchanged unless they pass play's flags.

## Evidence
- Fast suite before and after: PASS 1139 FAIL 0 SKIP 24 (`Logs/overnight/269/before.out`, `after.out`).
- One launch with NO extra `-suncache` (`Logs/overnight/269/drive.sh`): `[suncache] allocated ... 15.12 MiB`, "drawn ON" at both poses
  (`Screenshots/269/costsplit.txt`). Not timed (not a timing task).
- `Screenshots/269/forest_16deg_off_vs_playflags.png`: LEFT 264's cache-OFF still, RIGHT this build from play's flags (ON). Crown
  shadows on the grass and the lit trunks match; no lit leaks. Near shadow edges are harder (accepted, Q-256 (a)).
- Not shot: the F6 row itself (panel made 74 px taller, scale divisor 1232 -> 1306). Worth a glance at the next play.

## Memory / slice / cost (rules 11, 12, 14)
- GPU +15.12 MiB (the cache textures). At forest_eye: GPU body pool peak 245,704, refused 0 (= 261 baseline); CPU pool peak 492,663
  (baseline 496,310). Process peak was not in this launch; 264 (ON vs 261 median) read forest +58 MB, walk +63 to +72, jungle +8,
  inside the 141 MB run-to-run spread; 256's same-session A/B read about +0.
- Pass card: 256's build dispatch, now on in play; fixed resolution (512 x 512 x 15), <= 32,768 lines/frame, no new output-res pass.
  Slice: tier A sun shadow; it lowers that slice (264: forest_eye 16 deg sun step 54.5 -> 11.0 ms).

## WATCH: task 267's leftover files break every build until 267 resumes
- Its 14 untracked `Playtest*` files do not compile without `tools/overnight/blocked/267-playtest-hub.patch` (`CS0117 SettingsMenu.Close`).
  I moved them aside for my builds and tests and put them back unchanged (`Logs/overnight/269/park267.sh park|restore`).
- So run 267 BEFORE 270 / 271 (or any other build), or park the files. The patch still applies cleanly after `3dd6037`.
- I added a note to `queue/267-playtest-hub.md`: its menu must toggle the cache with `SetSunCacheLive`, not `SunCacheOn =` (uncommitted).

## Next
- Supervisor: `tmux new-window -t overnight -n gate269b "tools/overnight/release-when-idle.sh later/269b-perf-budget-rebaseline-suncache.md 45"`.

## For the doc
- The cached sun shadow is now ON by default in play (F6 "Sun shadow cache" or `-suncache 0` = old). 264: forest_eye at 16 deg sun step
  54.5 -> 11.0 ms, frame p50 128-143 -> 95 ms (`Logs/overnight/264/abba_report.txt`); GPU memory +15 MiB. Budget re-baseline pending.
- `Screenshots/269/forest_16deg_off_vs_playflags.png`: left cache OFF (task 264), right today's play default (ON); compare the crown
  shadows on the grass: same shapes.
