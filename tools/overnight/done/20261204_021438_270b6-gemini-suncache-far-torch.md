# 270b6-gemini-suncache-far-torch
Model: opus
Requires: 270b1-gemini-crash-lighting-oob
Approval: OWNER 2026-12-03 (chat): land Gemini's `agy/improvements` in pieces, without the three reversals ("yes go ahead do as you recommend").
Source: `git diff 8d5a0c2..agy/improvements -- <files>` (read it as an unreviewed patch; Gemini only ran filtered tests, never the player).
Take ONLY what this task lists. Do not merge or cherry-pick whole commits. Keep every code comment that explains a past bug or a
decision (Gemini deleted several): reword only where the code it describes really changed. Keep Gemini's new tests where they assert
something real; never loosen an existing one. TASKS.md paragraph; credit "from agy/improvements" in the commit message.
NOT to be taken, in any task: StreamManager valve hysteresis / IsValveSuppressed (breaks 8.15 NEAR 128 m); TorchFlood GpuGrowCap / geometric
growth (undoes task 170, Q106 1 (a)); ViewEvict 3x3 safe ring / behind-camera victims (undoes the 5x5 of 208/216/218b).
Engine task (memory / CPU). No frame timing; memory rows yes. Run after 270b5 if FarField borrowing needs its accessors (take those accessors here if 270b5 is blocked).
## Do
Wave 5 (b806dcd) WITHOUT the torch geometric growth: SunCache zero-alloc + dead-`prev` skip, fluid dirty boxes into SunCache, coalesced torch
notifications, TorchFlood compact scratch, FarField borrowed planes (lifetime: the chunk source must outlive FarField) + residency dirty check.
FIX before landing: Gemini's `LiveSlots` skips `next` while the sun is paused, so edits made during a pause never dirty `next`, and the next
rotation shows stale shadows. First a test that fails on Gemini's version (pause, edit, resume, rotate), then the fix (keep dirtying `next`, or mark it
stale on resume). Check the same for `prev` if the clock runs backwards.
## Acceptance
Fast suite + SunCache oracle tests green; `./run-phase7-rig.sh` green; memory old vs new; flowing water under a low sun: shadow of a moved
waterfall correct (1 captioned pair).
Evidence 2026-12-03: SUITE=all on agy/improvements as a whole = PASS 1282 FAIL 0 SKIP 38 (Logs/gemini_review/suite_all.out). EditMode only: no GPU run, no player launch, nightly tier not run.
