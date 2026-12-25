# 270b5-gemini-stream-worldgen
Model: opus
Requires: 270b1-gemini-crash-lighting-oob
Approval: OWNER 2026-12-03 (chat): land Gemini's `agy/improvements` in pieces, without the three reversals ("yes go ahead do as you recommend").
Source: `git diff 8d5a0c2..agy/improvements -- <files>` (read it as an unreviewed patch; Gemini only ran filtered tests, never the player).
Take ONLY what this task lists. Do not merge or cherry-pick whole commits. Keep every code comment that explains a past bug or a
decision (Gemini deleted several): reword only where the code it describes really changed. Keep Gemini's new tests where they assert
something real; never loosen an existing one. TASKS.md paragraph; credit "from agy/improvements" in the commit message.
NOT to be taken, in any task: StreamManager valve hysteresis / IsValveSuppressed (breaks 8.15 NEAR 128 m); TorchFlood GpuGrowCap / geometric
growth (undoes task 170, Q106 1 (a)); ViewEvict 3x3 safe ring / behind-camera victims (undoes the 5x5 of 208/216/218b).
Engine + terrain-generator task: `SUITE=all` before and after. No frame timing.
## Do
Wave 4 (88d9fa4) WITHOUT the valve hysteresis (remove every use and its test): pending queue by priority, worker-side scratch with semaphore, column
mates by key, failed-save recovery (chunk stays resident + dirty), compact resident list, Burst Coalescer / FluidMask / PackBricks, Trees2 pre-filter,
GenerateChunk / TerrainGenChunkSource cuts. Put back the deleted comments (the "PUT IT BACK" dropped-chunk bug, the WaitForIdle valve note).
Judge hard: PruneRecordIfClean forgets `generation`, so a stale in-flight completion could match a fresh record (ABA) -- prove it cannot, or leave
it out; live `ResidentChunks()` list vs callers that mutate; order changes that alter which chunk loads first; Trees2 pre-filter exactness on an adversarial
case (biome border, every grid) in Burst AND Mono.
The valve thrash itself (12k-29k evictions standing still, Gemini's claim) is real or not? Only note what the existing counters say. No new design.
## Acceptance
SUITE=all green, terrain hashes unchanged (FNV pins); one launch walking 60 s: load deficit, valve counters, no holes; 1 captioned shot.
Evidence 2026-12-03: SUITE=all on agy/improvements as a whole = PASS 1282 FAIL 0 SKIP 38 (Logs/gemini_review/suite_all.out). EditMode only: no GPU run, no player launch, nightly tier not run.
