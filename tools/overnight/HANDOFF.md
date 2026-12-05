274 tool-cleanup-disk-hang: DONE. The reference check in `tools/cleanup-disk.sh` now takes ~1 s (it was over 10 min) and returns the same set. The dry run takes 39.6 s and deleted nothing.

## What changed (commit bc950bf, plus the handoff commit)
- New `tools/cleanup-refnames.py NAMES CORPUS` (run as `python3 -I`). It builds one trie regex (bytes, escaped) from the names and makes one `finditer` pass over the corpus.
  It matches what `grep -oFh -f` does: fixed strings, case-sensitive, within one line, leftmost-longest, no overlaps. So a name that only appears inside a longer listed name's match is still NOT counted, just as grep did.
- `tools/cleanup-disk.sh`: only the `grep -oFh -f names.txt corpus.txt | sort -u` line changed, to `python3 -I tools/cleanup-refnames.py ... ; sort -u`.
  If the helper fails, every name counts as referenced, so every candidate that needs a doc check is kept (fail-safe).
  What it may delete, the age rules, the protected/tracked/settings checks and APPLY are unchanged. The default run was already a dry run (`APPLY=1` deletes), so no new switch was needed.
- `TASKS.md`: one paragraph (Task 274).

## Evidence (files in `Logs/overnight/274/`)
- Hand fixture with 23 names: substrings of each other (a.txt/ba.txt/cba.txt, inside/side/only_inside, abc/bcd over "abcd", aaa over "aaaaa"), a space ("x a.txt"), regex characters (`log_[1].txt`, `f.o*o+?.out`, `(paren).csv`, `$HOME.out`), a backslash, UTF-8 (`é_name.txt`), a case variant and a regex-dot trap.
  BSD `/usr/bin/grep` (2.6.0-FreeBSD, the one the script runs) and the new helper produced IDENTICAL sets of 17 names (`fixture_grep.txt` = `fixture_python.txt`). Both drop "side", "inside" and "bcd" in the same way.
- 300 random fixtures (alphabet `ab. *[]$\(é-_`, so names overlap a lot; generator `random_fixture_gen.py`): 0 differ, and 198 of them matched more than 3 names.
- Real names (4,201, from the 2026-12-04 run) on the first and last 400 KB of the real corpus: identical (9 and 165 names). BSD grep took 11.2 s and 10.9 s per 400 KB slice; the full 6.7 MB corpus would take about 3 min, or longer on a warm chip.
- The helper on the full real corpus: 0.7 s, 566 names (the 2026-12-04 inputs).
- Dry run on the real tree (`APPLY=0 tools/cleanup-disk.sh`): 39.6 s wall, of which the reference check takes about 1 s. Most of the rest is the Category B `du`/`find $HOME` report.
  `Logs/cleanup/DELETED.txt` is still dated 2026-10-23, so nothing was deleted. Output: `dry_run.out`, plan copy `PLAN_dry_run.txt`.
- No Unity was used, so no EditMode suite ran (tool-only task, no C#).

## What the dry run WOULD delete (Category A, 2026-12-05 04:18): 3,124 items, 4.09 GiB
- A2, logs older than 7 days: 3,029 items, 0.20 GiB
- A3, root test/build output: 6 items, 0.00 GiB
- A5, old rig captures in Application Support (ShimmerDemo, UpscalerClips, ...): 81 items, 2.25 GiB
- A6, dev-tool caches (ms-playwright 554 MB, unityhub ShipIt 541 MB, npm 409 MB, UnityEditor 144 MB, ...): 8 items, 1.65 GiB
- Kept because a doc names them: 839 candidates (578 referenced names). Free space now: 18 GiB of 228.

## Side check
- On 2026-12-04, `refnames.txt` was 0 bytes, because grep was killed before it finished. So the supervisor's hand deletion had no reference list.
  I checked all 850 names in `Logs/cleanup/DELETED_20261204.txt` against today's corpus: 0 of them are named in any doc. Nothing referenced was lost.

## Next step
- The supervisor can now run `tools/cleanup-disk.sh`, read `Logs/cleanup/PLAN.txt`, then `APPLY=1 tools/cleanup-disk.sh` when the owner wants the 4.09 GiB back. This task did not run a deleting pass.

## For the doc
- Reference check time: > 10 min (BSD grep, 2026-12-03) -> 0.7 s (same 4,201 names x 6.7 MB corpus).
- Whole dry run: did not finish (supervisor deleted by hand) -> 39.6 s, 0 files deleted (`Logs/overnight/274/dry_run.out`).
- Same answer as grep: hand fixture 17/17 names, 300/300 random fixtures, 2/2 real-corpus slices identical (`Logs/overnight/274/`).
- Would free 4.09 GiB in 3,124 items (logs 0.20, old rig captures 2.25, caches 1.65 GiB); 839 doc-referenced candidates kept (`Logs/overnight/274/PLAN_dry_run.txt`).
- No images: a tool-only task with nothing visual.
