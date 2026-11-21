# 40-bug-ledge-view-crescent: DONE -- no code. The black is the capture default's ambient (`-skyfill 0`), not a render bug; play's `-skyfill 2` has no black

## What changed
- No engine code (commit `80d933d`). `TASKS.md` gains the task 40 paragraph. Text logs: `Screenshots/40/farpreview_skyfill{0,2}.txt` (images git-ignored).

## Evidence (2 short launches, ~2.5 min each, no timing arms; build `Builds/Playground.app` 12:10 today, newer than the last Assets commit)
- Launch A `MODE=poses EXTRA="-poses ledge_view"` (rig default sky fill 0): log `Logs/tg2world_20261121_151138.txt`.
  Launch B, same plus `-skyfill 2` (play's default since 194a): log `Logs/tg2world_20261121_151557.txt`.
- The pose MOVED: `TryLedgePose` now finds eye (4791.6, 601.2, 3467.8) m vs B5's (4780.9, 620.5, 3305.2) because the terrain changed since
  map v4 / B5. B5's exact ledge cannot be revisited (no custom pose flag, and the old terrain is gone), so I judged today's ledge by the same symptom.
- Launch A shows the same symptom: PURE BLACK areas, i.e. a thin crescent/wedge along the top crease and the whole shadowed underside of the
  cap-rock gap (lower left). Band view (`_golden_band`) is uniform: voxels draw the entire frame, no far-band seam. Mirror lost/lag/stale 0, deficit 0.
- Launch B at the SAME pose: every one of those pixels is shaded rock (stepped wall lower left, stone texture inside the top wedge) at noon
  AND golden. A primary-hit miss, NaN or wrong tier would not change with the sky-fill term, so the black is the legacy vertical sky probe
  (shadowed face with no straight-up sky view gets ambient 0 and sun 0). Play and the budget rigs run sky fill 2, so players never see it.
- Repeatable: a 2026-11-19 attempt (`Screenshots/40/ledge_view_*.png`, `skyfill2/`) produced byte-identical sky-fill-0 stills.
- Fast EditMode suite NOT run: no code changed (commit is TASKS.md + this file only). Phase 7 rig not needed (lighting path unchanged).
- Rule 11/12: no drawing or content change -> no memory/pass card. Slice: none taken.

## Unfinished / next
- Optional, owner's call (not queued, it is a look/default change): make capture rigs default to `-skyfill 2` like play, so pose sheets stop
  showing pure-black overhangs that players never see. It changes every rig's look and cost, so it needs the owner.
- `KNOWN_ISSUES.md` has no entry for this; none added (not a bug in the shipped look).

## For the doc
- Task 40: the black crescent at `ledge_view` is NOT a render bug. The pose sheets light shadowed overhangs with the old sky term (`-skyfill 0`);
  the game uses sky fill 2, where the same pixels are shaded rock. Black pixels in the overhang/crease: many (sky fill 0) -> none (sky fill 2),
  at both noon and golden hour. Code changed: none. Logs `Logs/tg2world_20261121_151138.txt` (0) / `..._151557.txt` (2).
- `Screenshots/40/skyfill0_noon.png` -- BEFORE (rig default): look at the thin black wedge along the top crease and the big black area lower left
  under the cap rock. That is the "crescent".
- `Screenshots/40/skyfill2_noon.png` -- SAME pose with play's sky fill: the wedge shows stone texture and the lower-left black is a stepped,
  shadowed rock wall. Nothing is missing; it was only unlit.
- `Screenshots/40/skyfill2_golden.png` -- low sun (worst case): the whole overhang is dark but readable, with no pure-black pixels.
