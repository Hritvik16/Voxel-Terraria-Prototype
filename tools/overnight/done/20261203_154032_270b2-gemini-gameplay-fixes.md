# 270b2-gemini-gameplay-fixes
Model: opus
Requires: 270b1-gemini-crash-lighting-oob
Approval: OWNER 2026-12-03 (chat): land Gemini's `agy/improvements` in pieces, without the three reversals ("yes go ahead do as you recommend").
Source: `git diff 8d5a0c2..agy/improvements -- <files>` (read it as an unreviewed patch; Gemini only ran filtered tests, never the player).
Take ONLY what this task lists. Do not merge or cherry-pick whole commits. Keep every code comment that explains a past bug or a
decision (Gemini deleted several): reword only where the code it describes really changed. Keep Gemini's new tests where they assert
something real; never loosen an existing one. TASKS.md paragraph; credit "from agy/improvements" in the commit message.
NOT to be taken, in any task: StreamManager valve hysteresis / IsValveSuppressed (breaks 8.15 NEAR 128 m); TorchFlood GpuGrowCap / geometric
growth (undoes task 170, Q106 1 (a)); ViewEvict 3x3 safe ring / behind-camera victims (undoes the 5x5 of 208/216/218b).
Bug-fix task: tests only.
## Do
Rest of wave 1 (a6c8ef1), one fix at a time, each kept ONLY if you can state the bug and a test that fails without it: PickTables stage key,
RayHook on grass fringe, Playground target DDA (VoxelRayWalker), grounded slice test, StepClimb jump, MoveAxis leading-face test (prove it equals the
full test on random cases incl. a body that starts overlapping), DestructionReducer, SphereOffsets order identical to the old order,
Items/Tools/MaterialRules fringe entries, LightingConfig/PlayerConfig reload, ContextBundler, DetachFluidSimulation.
URP settings (SSAO off, shadow/opaque-texture/lens-flare off): first prove nothing visible changes with one same-pose off/on pair (diff image);
if any pixel outside noise changes, leave the settings alone.
Skip SweptCCD (unused in play) unless it is trivially right. List what you dropped and why.
## Acceptance
Fast suite green; `Phase4`/acceptance frame timing NOT run; pair image captioned.
Evidence 2026-12-03: SUITE=all on agy/improvements as a whole = PASS 1282 FAIL 0 SKIP 38 (Logs/gemini_review/suite_all.out). EditMode only: no GPU run, no player launch, nightly tier not run.
