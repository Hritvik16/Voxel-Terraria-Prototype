# 270b3-gemini-fluid-compaction
Model: opus
Requires: 270b1-gemini-crash-lighting-oob
Approval: OWNER 2026-12-03 (chat): land Gemini's `agy/improvements` in pieces, without the three reversals ("yes go ahead do as you recommend").
Source: `git diff 8d5a0c2..agy/improvements -- <files>` (read it as an unreviewed patch; Gemini only ran filtered tests, never the player).
Take ONLY what this task lists. Do not merge or cherry-pick whole commits. Keep every code comment that explains a past bug or a
decision (Gemini deleted several): reword only where the code it describes really changed. Keep Gemini's new tests where they assert
something real; never loosen an existing one. TASKS.md paragraph; credit "from agy/improvements" in the commit message.
NOT to be taken, in any task: StreamManager valve hysteresis / IsValveSuppressed (breaks 8.15 NEAR 128 m); TorchFlood GpuGrowCap / geometric
growth (undoes task 170, Q106 1 (a)); ViewEvict 3x3 safe ring / behind-camera victims (undoes the 5x5 of 208/216/218b).
Engine task (memory). No frame timing; memory rows yes (rule 11).
## Do
Wave 2 (f56d45e): bit-packed Reacted / WakeMark, spatial-hash tile directory, GPU init kernels, wake dedup. The shader was never run by Gemini.
Judge hard: WakeMark now ORs marks where the old plain store let a later narrow mark (1) overwrite a broad one (2) -- is settling still the same?
CSClear's word clears when tiles share words; hash probe chains after tile release (no tombstones); Metal buffer limits per kernel; dense (non-tiled) path.
## Acceptance
Fast suite + fluid EditMode tests green; `./run-fluid-tiled.sh` (its memory asserts were rebased 2026-09-11: state which move and why) and one
play launch with a breach/waterfall pour and lava + water, same seed and pose as the old build: final settled volume and shape compared, shots captioned.
Memory: measured fluid GPU + CPU MiB and process peak old build vs new (Gemini claims -162 MiB by arithmetic only; report what is true).
Any difference in settling or conservation you cannot explain -> STOP_FOR_OWNER with the pair.
Evidence 2026-12-03: SUITE=all on agy/improvements as a whole = PASS 1282 FAIL 0 SKIP 38 (Logs/gemini_review/suite_all.out). EditMode only: no GPU run, no player launch, nightly tier not run.
