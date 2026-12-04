270b6 gemini sun cache / torch / far band: DONE, commits 0afea9e (code, tests, TASKS.md) + 1 ledger fix + handoff. Wave 5 (b806dcd) reviewed subset, agy's paused-`next` bug FIXED. No owner decision needed.

## Taken (from agy/improvements wave 5)
- SunCache: zero-alloc `LiveSlots(k, out s0..s2)`; `prev` skipped once Alpha >= 1 (the shader never samples it again and the next rotation recycles it; same with the clock running backwards).
  FIX: `next` stays live while the clock is PAUSED. Agy skipped it, so an edit during a pause never reached next, and the first rotation after the resume showed the pre-edit shadow.
  The test written first fails on agy's rule (N0 37/144, N1 9/56, N2 3/36, N3 1/25 stale texels over the edit) and passes with the fix (0 everywhere; `Logs/overnight/270b6/gemini_variant.out` vs `fixed.out`).
- Fluid writes reach the cache as ONE box per chunk per apply (`SunCache.NotifyEditedBox`, through the new `FluidWriteCoalescer`, moved out of FluidOpListReadback so it can be tested without a GPU).
  The result is exact dirty lines; before, every held tile the whole chunk crossed went stale. Two changes beyond agy:
  (a) fluid boxes are NOT "fresh". Flowing water near the camera would otherwise switch the near history off on every fluid tick, which costs frame time.
  (b) a box whose N0 rect is larger than DIRTY_LINE_CAP marks its tiles stale instead, so a flood across a chunk cannot queue 100 k unbudgeted lines in one frame.
- RaymarchFeature.SunCache: cached kernels, Vector4 arrays and sun delegate (no per-frame allocation). TorchFloodPool: `HasActiveTorches`; the notify hooks return at once when no torch box covers the chunk.
  This is exact: Step dropped those edits anyway, and a new torch registers its chunks before its snapshot. Fluid air <-> solid writes now come as one box per brick.
- TorchFloodBuild: compact flat scratch. At 12 m reach, db 34: 262,144 -> 39,304 bricks, 2,560 -> 383 KiB per flood slot.
- FarField borrows the chunk source's map planes in the tg2 world (21.46 MiB, test log). The spec still comes from the map, not `source.Spec` as agy had it.
  Lifetime is safe: OnDestroy disposes `_far` before Streamer, and Dispose completes the fill jobs. Every job field on both sides is [ReadOnly].
  Also: `UpdateResidency` uploads only a changed bitmap; `GpuBytes` counts RiverFlow + Resident; `EditService.TrySetVoxel` reads the voxel once. Every comment kept.
- MemoryLedger: a NativeArray reached through two owners now counts once. Without this, borrowed planes would have shown twice.
## Not taken
TorchFlood `GpuGrowCap` / geometric growth (task rule). The source-grep test `RaymarchFeature_SunCache_ZeroAllocCachesPresent` asserts nothing real, so it is dropped.

## Evidence
- Filtered tests (SunCache|new file|EditService|TorchFlood): PASS 95 FAIL 0 SKIP 1 (`filtered1.out`). Fast suite: PASS 1206 FAIL 0 SKIP 24 (`fast.out`); re-run after the log/ledger edits: PASS 1206 FAIL 0 SKIP 24 (`fast_final.out`).
  The borrowed-planes test takes 25.1 s, so it is tagged Nightly (task 263's rule).
- `./run-phase7-rig.sh`: PASS 37 FAIL 0, correctness proven (`Logs/overnight/270b6/phase7.out`).
- Old/new pair (`Logs/overnight/270b6/pair.sh`): 28535fd vs HEAD, one build + one fluid probe each, play flags + `-suncache 1 -startsun 16 -fluidsettle 45 -memledger`.
  The cache drew in both (`[suncache] allocated 15.12 MiB`). Exceptions 0 / 0.
  Run 1 lacked play flags: the cache never drew, so it is not used (kept in `run1/`).
- P1 memory, old -> new:
  phys_footprint peak 2,217 -> 2,168 MB; ledger process peak 2,302.3 -> 2,307.9 MB (now 2,127.6 -> 2,109.4).
  GPU body pool peak 120,443 -> 120,405, refused 0 -> 0. CPU pool peak 236,347 -> 236,309, valve 484,500 both.
  Ledger FarField native 21.5 -> 0.0 MB. The ChunkStore row also drops by 14.2 MB, but that is the ledger now counting duplicates once (accounting, not memory).
  Process numbers are within noise; expected real cut: -21.5 MiB (planes) and -2.1 MiB per busy torch flood slot.
- P2: no GPU pass added or changed (uniform caching only). P4: no content change. Slice: none taken (memory only goes down).

## Next
270c per the queue. Not queued (measure-only): the sun cache's `fluid boxes N (too big, stale M)` Summary counters in a cost-split launch with flowing water.

## For the doc
- Bug fixed before landing: a sun-cache edit made while the sun clock was paused showed the OLD shadow after the clock resumed. Agy's rule: 37 of 144 N0 texels stale; fixed: 0 (`SunCacheGpuTests.Manager_PausedClock_*`).
- Far band map planes no longer copied twice: -21.46 MiB (ledger FarField native 21.5 -> 0.0 MB, `Logs/overnight/270b6/probe_{old,new}.out`).
- Torch flood scratch at 12 m reach: 2,560 -> 383 KiB per flood slot, flood identical to the reference (test log).
- Memory peak old -> new 2,217 -> 2,168 MB phys_footprint, GPU refusals 0 -> 0; phase 7 rig PASS 37 / FAIL 0.
- `Screenshots/270b6/new/settle_1_pour_3s.png`: 3 s into the pour at a 16 deg sun, cache on. The orange lava column falls past the cliff (centre); a dark shadow sits on the pale ledge under its base (bottom centre).
- `Screenshots/270b6/new/settle_3_end.png`: the same view 45 s later. The lava has pooled on the ledge (bottom centre) and the column is gone. There is NO leftover dark streak where the column stood: the moved fluid's shadow updated.
  (`Screenshots/270b6/old/settle_3_end.png` is the old build, the same.) The orange specks in the sky are rising steam, in both builds.
