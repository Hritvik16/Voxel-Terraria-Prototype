# 270b4-gemini-mirror-upload
Model: opus
Requires: 270b1-gemini-crash-lighting-oob
Approval: OWNER 2026-12-03 (chat): land Gemini's `agy/improvements` in pieces, without the three reversals ("yes go ahead do as you recommend").
Source: `git diff 8d5a0c2..agy/improvements -- <files>` (read it as an unreviewed patch; Gemini only ran filtered tests, never the player).
Take ONLY what this task lists. Do not merge or cherry-pick whole commits. Keep every code comment that explains a past bug or a
decision (Gemini deleted several): reword only where the code it describes really changed. Keep Gemini's new tests where they assert
something real; never loosen an existing one. TASKS.md paragraph; credit "from agy/improvements" in the commit message.
NOT to be taken, in any task: StreamManager valve hysteresis / IsValveSuppressed (breaks 8.15 NEAR 128 m); TorchFlood GpuGrowCap / geometric
growth (undoes task 170, Q106 1 (a)); ViewEvict 3x3 safe ring / behind-camera victims (undoes the 5x5 of 208/216/218b).
Engine task (memory / upload). No frame timing; memory rows yes.
## Do
Wave 3 (515c1b5) WITHOUT the ViewEvict rule change: lazy legacy air mips, dirty-slice AirMipPacked upload, FoliageDensity / UploadRing flush and
disposal, SunCache notify on view eviction, GpuPool fit check before release, PendingDirtyDemand, shell worker pre-classify + shared staging.
Judge hard: `preserveOnRefusal` keeps a refused chunk's OLD bodies mapped, so the mirror can show pre-edit terrain. Land it only if the stale
state is bounded and retried (prove with a test); else leave today's behaviour. PendingDirtyDemand must not starve refused retries.
## Acceptance
Fast suite green; ClipmapValidator.CountStaleSlots 0 after a scripted edit burst at a full pool; GPU body pool peak + refusals and process peak
old vs new at forest_eye and jungle_eye (one launch each side); 2 captioned shots, same pose, with a diff.
Evidence 2026-12-03: SUITE=all on agy/improvements as a whole = PASS 1282 FAIL 0 SKIP 38 (Logs/gemini_review/suite_all.out). EditMode only: no GPU run, no player launch, nightly tier not run.
