# 268-ui-declutter
Model: opus
Requires: 267-playtest-hub
Approval: OWNER 2026-11-26 (chat): "Same goes for the UI, it's way too cluttered right now and [not] well presented visually."
UI-only task. No engine, generator, format or rig change. Not a performance task (no timing arms).

## Why
The in-play screen shows too much at once and looks unpolished (owner). Files: `Assets/Game/PlaygroundHud.cs` (F1 HUD, perf strip,
"UPSCALE ..." line), `Assets/Game/SettingsMenu.cs` (F6), the minimap, hotbar, inventory (E), dash/stamina/vitals bars, crosshair +
grapple ring, the dev map (O), and 267's Playtest menu (F7).

## Do
1. **Before shots**: screenshot every UI state at 1080p output (play default, F1 levels, F6 open, E open, F7 open, climbing/gliding with
   bars, under water, low health), midday, well lit. List every on-screen element: what it shows, when, who needs it (player / dev).
2. **Layout rules** (write them at the top of the HANDOFF, then follow them):
   - Default play screen = player info only: crosshair, hotbar, health/stamina/breath ONLY while not full or in use, a small minimap in
     one corner. Everything else (perf strip, upscaler line, debug text, coordinates) moves to the dev overlay.
   - F1 cycles: off -> compact dev line (fps, ms, pos, biome) -> full dev overlay. Default off in play.
   - One visual style for all panels: one font + 3 sizes, one panel colour with transparency, one accent colour, consistent padding and
     corner radius, aligned grid, readable at 1080p and at 720p. A small shared style helper used by HUD, F6, E, F7 and O, so no file
     keeps its own ad-hoc colours/sizes.
   - F6 and F7: grouped sections with headers, short labels, the current value right-aligned, hover/selection highlight; no wall of text.
     Help text (F2) is a clean key reference grouped by activity, generated from one key table (so it cannot drift from the code).
   - Transient messages (pickups, mode switches, hints) go to one toast area and fade.
3. The old HUD stays reachable for one release behind `-hudlegacy 1` so the owner can compare.

## Acceptance
- After shots of the same states, and a side-by-side before/after sheet + full-size viewer.html (flip between before/after per state).
  Look at each before writing the HANDOFF; describe what changed in each.
- EditMode: settings rows still round-trip PlaySettings.json (PlaySettingsTests stays green); any new key table has a test that every
  bound key in the KEYS table exists in code and vice versa. Fast suite before and after; green.
- Memory (rule 11) vs `-hudlegacy 1` from the shot launches: peak not up > 50 MB.
- TASKS.md paragraph; run-play.sh KEYS block updated.

## Rules
This is a first pass: STOP_FOR_OWNER at the end with the before/after sheet and 2-4 specific look questions (e.g. accent colour, minimap
corner/size, which bars auto-hide), each with its own picture. No change outside UI code + run-play.sh + TASKS.md. Commit by path.
`## For the doc`: the before/after sheet path, the element table, the questions.
