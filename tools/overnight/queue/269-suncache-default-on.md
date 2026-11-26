# 269-suncache-default-on
Model: opus
Approval: OWNER 2026-11-26, Q-264 answer (a): turn the cached sun shadow ON by default in play (task 264: forest_eye 16 deg sun step
54.5 -> 11.0 ms, frame p50 128-143 -> 95 ms; walk_near 1-3 ms faster; harder near shadow edges accepted in Q-256 (a)).
Not a timing task: the budget re-measure is the separate parked task `later/269b-perf-budget-rebaseline-suncache.md` (idle Mac).

## Do
1. ON in PLAY: the PlaySettings default (+ an F6 row "Sun shadow cache" if it is live-switchable, else applied at next start) and
   `tools/play-flags.sh` PLAY_SETTINGS_FLAGS (`-suncache 1`), so `MODE=playwalk` and the budget check see play's setting.
   `PlaySettingsTests.PlayFlagsFileMatchesPlaySettingsDefaults` must stay green. Rigs and identity/hash gates keep their current
   value unless they pass play's flags (do NOT flip `RaymarchFeature.SunCacheOn`'s bare default if any non-play rig reads it -- check).
2. Fast suite before and after; green. One play still at forest_eye 16 deg (ON) beside 264's OFF still, to show the default changed.
3. TASKS.md paragraph; run-play.sh comment line ("play starts with the sun cache ON; `-suncache 0` = old").
## For the doc
One line + the still. Then release the rebaseline: the supervisor runs
`tmux new-window -t overnight -n gate269b "tools/overnight/release-when-idle.sh later/269b-perf-budget-rebaseline-suncache.md 45"`.
