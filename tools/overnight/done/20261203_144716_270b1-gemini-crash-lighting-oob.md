# 270b1-gemini-crash-lighting-oob
Model: opus
Approval: OWNER 2026-12-03 (chat): land Gemini's `agy/improvements` in pieces, without the three reversals ("yes go ahead do as you recommend").
Source: `git diff 8d5a0c2..agy/improvements -- <files>` (read it as an unreviewed patch; Gemini only ran filtered tests, never the player).
Take ONLY what this task lists. Do not merge or cherry-pick whole commits. Keep every code comment that explains a past bug or a
decision (Gemini deleted several): reword only where the code it describes really changed. Keep Gemini's new tests where they assert
something real; never loosen an existing one. TASKS.md paragraph; credit "from agy/improvements" in the commit message.
NOT to be taken, in any task: StreamManager valve hysteresis / IsValveSuppressed (breaks 8.15 NEAR 128 m); TorchFlood GpuGrowCap / geometric
growth (undoes task 170, Q106 1 (a)); ViewEvict 3x3 safe ring / behind-camera victims (undoes the 5x5 of 208/216/218b).
Bug-fix task: tests only, no frame timing.
## Do
1. Shutdown use-after-free: `StreamManager.Dispose` (cancel, join ALL workers, then free), `Phase4Bootstrapper.OnDestroy` order (Shells
   before Streamer), `LODCascadeManager.Dispose`. Check the unbounded Join cannot hang a quit (who could block a worker? scratch wait honours cancel).
   Only the Dispose parts of StreamManager.cs: no queue, scratch or valve rewrite (that is 270b5).
2. `EditService`: batch edits (SetBox, SetSphere, PlacePrefab, SetCubes, WriteVoxelDeferred) notify lighting + TorchFloodPool as TrySetVoxel does.
   Show the bug first: a test that fails on engine-phase (torch placed by PlacePrefab never registers; a mined torch leaves its light).
3. `FluidCA.compute` DBG(18) out-of-bounds write (DebugSlots 18) and the int32 overflow in WithinActiveRadius / BeyondSleepRadius.
   Only those lines (the compaction is 270b3). FluidCA must be compiled AND run on the GPU once (item in Acceptance).
## Acceptance
Fast suite green. One player launch that ends by quitting normally (the crash path) with no crash report, with fluid moving in view and one
torch placed by the survival path lit: 2 captioned well-lit shots. Update the ShellFillJob SIGSEGV entry in KNOWN_ISSUES.md.
Evidence 2026-12-03: SUITE=all on agy/improvements as a whole = PASS 1282 FAIL 0 SKIP 38 (Logs/gemini_review/suite_all.out). EditMode only: no GPU run, no player launch, nightly tier not run.
