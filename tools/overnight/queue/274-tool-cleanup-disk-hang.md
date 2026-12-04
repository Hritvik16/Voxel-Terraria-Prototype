# 274 -- tools/cleanup-disk.sh hangs in its reference check

Model: opus
Approved: owner 2026-12-03 ("keep an eye on things and clean up whenever relevant so you don't build up space");
queued by the supervisor 2026-12-04. Tool-only: no source, shader or terrain change, no Unity, no measurement.

## Problem
`tools/cleanup-disk.sh` runs > 10 minutes in its reference check: BSD `grep -oFh -f <patterns>` over a ~6.7 MB corpus
(seen 2026-12-03; supervisor gave up and deleted by hand, manifest `Logs/cleanup/DELETED_20261204.txt`).

## Change (one)
Replace that reference check with one that gives the SAME set of referenced names in seconds (e.g. a single Python
pass, run with `python3 -I`, or one awk pass). Do not change what the script is willing to delete, its age rules or
its safety checks.

## Acceptance
- On a small fixture (made in a temp dir) old and new checks return the identical referenced set, including names that
  are substrings of each other and names containing spaces or regex characters.
- A dry run of the script on the real tree finishes in under 60 s and deletes nothing. If the script has no dry-run
  switch, add one and use it. Do NOT run a deleting pass.
- Handoff lists what the dry run would delete (count and size).
