# 277-qa-dark-walls
Model: opus
Approved: supervisor follow-up (SUPERVISOR.md "never idle": capture-only QA pose for a BUGS.md row, 271c), 2026-12-05.
## Problem
Building walls facing away from the sun render almost black in `Screenshots/271c/town_street_on.png`. Capture runs may not use play's
shade light (task 194a, `-skyfill 2` is ON in play).
## Do (capture only: no source, shader, terrain or default change)
Same pose and time as 271c's town street (`Logs/overnight/271c/shots.sh`), `-roads 1`: shoot (a) as 271c did, (b) with play's lighting flags
(whatever `./run-play.sh` passes by default, at least `-skyfill 2`). Report the wall luminance of both and say which one a player sees.
## Acceptance
One labelled side-by-side at full resolution, midday. DONE after the shots. If walls are still near black with play's lighting, say so and
name the likely cause from code reading; do not change anything.
## For the doc
The captioned pair and one line: bug in play, or only in capture runs.
