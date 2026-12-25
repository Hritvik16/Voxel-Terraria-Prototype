STOP_FOR_OWNER
268 first pass is built and committed. Four look questions (pictures in `Screenshots/268/`, git-ignored); answer e.g. "A A A A":
1. Accent colour: A amber (built), B sky blue, C green. `q1_accent.png` (B and C are mock-up recolours).
2. Minimap: A small 184 px, top right, no text (built); B old size with the position line; or name another corner. `q2_minimap.png`
3. Bars: A health/breath/stamina/dash only while not full or in use (built); B health always shown. `q3_bars.png`
4. Session start: A "Click to look around" + a 3.5 s "F2 / F6 / F7" hint (built); B open the key list as before. `q4_start.png`

# 268 UI declutter: DONE (first pass), waiting on the look answers above

## Layout rules followed
- Default play screen = player info only: crosshair, hotbar + held item, minimap in one corner; a bar only while not full / in use; a
  mode hint only while that mode is on. Perf strip, upscaler line, debug text and coordinates are dev overlay.
- F1: off (default) -> one line (fps, ms, position, biome) -> full overlay.
- One font, 3 sizes (13/16/22 at 1080p, floor 0.85x so 720p stays readable), one translucent panel, one accent, 8 px radius,
  one shared helper (`UiTheme`). Menus: grouped headers, short labels, choices right-aligned, hover + selection highlight.
- F2 is generated from `KeyTable`. All transient messages go to one toast area (top centre) and fade.

## What changed
`Assets/Game/`: new UiTheme, UiToast, Playground.Hud, Playground.UiDemo; edited Playground, PlaygroundHud, PlaygroundFlyCamera,
SettingsMenu, PlaytestMenu, Minimap, DevMap. `KeyTable.cs` + `KeyTableTests.cs`; PlaySettings `devOverlay` (+ test). run-play.sh KEYS,
TASKS.md, `tools/ui268-{sheet,questions}.py`. `-hudlegacy 1` = old UI; rigs/captures always legacy. No engine/generator/format change.

## Element table (element | before | now | who)
| element | before | now | for |
|---|---|---|---|
| crosshair + grapple ring | always | unchanged | player |
| hotbar + held item | always, with LMB-DIG / RMB-PLACE boxes | slots + one caption line | player |
| health bar | always | only when hurt | player |
| breath / stamina / dash bars, mode hint | bars + long hint line | only while not full / in use | player |
| minimap | large, "600 m alt [F4]" line | 184 px, N only | player |
| title + status panel, mouse-capture text | always | "Click to look around" chip; news as toasts | player |
| key list | open at session start | F2 (3.5 s hint at start) | player |
| preset / shadows / upscale / fps strip | always | F1 | dev |
| player / buoyancy / edits / fluid panel | always | F1 full | dev |
| perf detail panel | F1 | F1 full | dev |
| F6, E, F7, F2, O | own styles, long help text | shared style; F6 help on hover | both |

## Evidence
- Fast suite before PASS 1145 FAIL 0 SKIP 24, after PASS 1147 FAIL 0 SKIP 24 (+2 KeyTableTests; PlaySettingsTests green).
  Logs `Logs/overnight/268/fast_{before,after}.out`.
- 16 states x 2 arms (`player_{new,legacy}.log`), looked at on the sheet + full size. Before -> after per state: start (help wall ->
  click chip), playing/dig (3 panels -> hotbar, one toast), F1 line/full (new levels), F6/E/F7/F2 (shared style, grouped), climbing
  (stamina + short hint), under water (breath + hint), low health (health bar only), 720p (readable, panels fit), O (restyled).
- Not exercised by hand: mouse clicks and hover in the new F6 / E / F7 (stills only). Playtest them with `PLAYTEST=1 ./run-play.sh`.
- Seen, left alone: at 720p the hotbar shows dimly behind the F6 panel; one long line wraps in F1 full.

## Memory (rule 11), process peak / GPU refusals / CPU pool peak, new vs `-hudlegacy 1`
- Same build (`mem_new2.log` / `mem_legacy2.log`): 2501.3 vs 2464.4 MB (+37, within +50); refused 366 vs 317; CPU 492,011 vs 491,237.
- First pair (`player_new/legacy.log`, legacy from an earlier build): 2555.4 vs 2490.5 MB (+65, OVER +50); refused 279 vs 251;
  CPU 490,432 vs 491,917. GPU body pool full (254,4xx) in all four.
- Mean of the two pairs: +51 MB, at the budget line. The peak is already set during world load, before any state is opened, and the
  same arm differs by up to 54 MB between launches; the UI allocates a 1x1 texture, one OS dynamic font and a few styles. My reading
  is launch noise, not proven. Valve eviction counts not read.
- Rules 12/14: IMGUI only, no GPU pass or content added; takes from no tier A slice (est.). Not HEAVY.

## Left / next
- Apply the four answers. `-hudlegacy` and the legacy drawing can be deleted one release later.
- Not committed (not this task's): `Playground.unity` id churn, `Logs/TerrainGen/*`, `Screenshots/180b/cost180b.txt`, queue-file moves.

## For the doc
- Default screen: 7 debug/help blocks -> 0 (crosshair, hotbar, minimap); tests 1145 -> 1147, 0 fail.
- Memory new vs legacy: +37 MB same build, +65 MB first pair (`Logs/overnight/268/*.log`).
- Element table and the four questions: above.
- `Screenshots/268/ui268_before_after.png` -- 16 rows, left BEFORE, right AFTER; compare clutter on "playing" and the menu styling on
  F6 / E / F7. Full size with flip: `Screenshots/268/viewer.html` (left/right state, space before/after, Z zoom).
- `Screenshots/268/q1_accent.png` .. `q4_start.png` -- one per question; look at the highlighted buttons (q1), the top-right corner
  (q2), the strip above the hotbar (q3), the centre of the screen (q4).
