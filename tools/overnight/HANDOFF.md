270b5 gemini stream + worldgen: DONE, commit c0bb219 (code, tests, TASKS.md, logs). Wave 4 (88d9fa4) taken without the valve hysteresis, plus wave 1's resident list. No owner decision needed.

## Taken (from agy/improvements)
- StreamManager: pending queue sorted descending, popped from the tail (O(1)); `_pendingSet` is the truth; column mates looked up by column key (`_pendingByCol`, pooled MateBuffer).
  Each chunk's scratch is taken on the worker, behind a SemaphoreSlim paired with the bag (no 1 ms poll; honours cancel).
  Stale or failed completions now return their cascade arrays and handle array, and no longer trigger a false SCRATCH POOL LEAK report.
- Failed save: `EvictChunk` writes the delta BEFORE Resident -> Saving and enters Saving only after the rename lands. A failed write leaves the chunk Resident + deltaDirty;
  out-of-range eviction, the slice queue and both valve orders retry it later. `RelievePoolFromQueue` stops when nothing moved.
  NOT Gemini's version: it wrote `rec.state = Resident` from Saving, which §4.4 forbids. Before this, a failed save threw out of Update and left the record stuck in Saving.
- ChunkStore: compact resident list (swap-remove), exposed as a read-only `ResidentView` (zero-alloc foreach). Every caller checked: none evicts inside the loop,
  and an evict inside a foreach now throws (tested). The legacy LRU valve now breaks full ties by lowest (x, z, y), because list order follows worker timing.
- Burst Coalescer / ChunkFluidMask / PackBricks; halo columns height-only (`surfaceBiome:false`; checked: GroundRules/Cover never write height); VoxelScratchBytes fix;
  shell TreeScratch trim; `Trees2Library.ReleaseManagedBuilt` (nothing at runtime reads `Built`); Interlocked phase counters; WorldMeta CRC table in the static constructor.
- Comments kept: the "PUT IT BACK" dropped-chunk history (now guards any future early exit), the WaitForIdle valve note, "a bit, not a count".
  Update / WaitForIdle / PrimeWindow call ORDER not changed (Gemini moved dispatch last; that gains nothing once the worker takes the scratch).

## Judged and left out
- PruneRecordIfClean. ABA cannot happen: §4.4 forbids Loading -> Unloaded and there is one dispatch per Unloaded -> Loading, so a coord never has more than one job
  in flight, and only Unloaded records (no job) would be pruned. Left out anyway: it changes §3.2/A.1's table ("every chunk ever generated") and the Gate E line,
  and saves about 100 B per chunk visited. That is a contract change for the owner to approve, not a fix.
- Trees2 pre-filter. It is exact by reading (surfBiome and the GroundRules skin both equal b0 outside the blend reach; SlotMul <= 256), but it is dead in today's world:
  blend reach 2.258 > the largest `border` on the whole map, 1.525 (97,969 samples, every 25.6 m; biomeVary 1, set 6; `Logs/overnight/270b5/prefilter_band.txt`).
  It could never reject, and it adds one BiomeAndBorder per cell. My Burst-vs-Mono test caught this ("scan never leaves the band"), so test and code were both removed.
- Order: the same score formula; pop order = ascending score as before (ties were already arbitrary with List.Sort). Mates still come in priority order.
- Valve hysteresis, IsValveSuppressed and its test: not taken (task rule).

## Valve thrash (existing counters only, no new design)
At 270b4's forest_eye pose, standing still, the LRU valve count rose +194 (OLD arm) / +303 (NEW arm) in 5 s, with 265 pending and 77 in flight, and 0 of them in view
(`Screenshots/270b4/{old,new}/lookreview.txt` lines 72/76). Totals per launch were 9.6k / 19.8k. So it is real: about 40-60 out-of-view evictions/s that get re-generated.
In today's 60 s walk the valve fired 0 times.

## Evidence
- SUITE=all before: PASS 1285 FAIL 0 SKIP 38 (`Logs/overnight/270b5/suite_all_before.out`). After: PASS 1291 FAIL 0 SKIP 38 (`suite_all_after.out`, +6 = `StreamWorldgen270b5Tests`).
  Terrain FNV pins (Fringe, SolidProps, CavernCellCache, FluidPocket, GenScratchHash, WorldMapBurst, TreeGallery, ColumnPassSharing) all pass.
- One rebuild + a 60 s playwalk (`MODE=playwalk MINUTES=1`, `Logs/overnight/270b5/walk.out`, `player_walk.log`): build 0 errors; exceptions 0; new VALVE line:
  evicted 8,901, LRU valve 0, in view 0, discarded on arrival 151, delta save failures 0, scratch leak reports 0, generation errors 0; admitted 6,444 (107/s);
  load deficit at end 1,975 (pending 1,938). No same-config baseline: the 2026-11-02 3-min playwalk had 1,787 / 1,764 (older world, not comparable). PrimeWindow 847 chunks.
- P1 memory: process peak 2,195 MB (no OFF switch: these are exact refactors). Pool peaks/refusals are not printed in this mode. Expected: -10.6 MiB Trees2 `Built`,
  idle shell tree scratch trimmed to < 512 KiB each, +64 KiB resident index. P2: no GPU pass added or changed. P4: no content change. Slice: none taken.

## Next
270b6 per the queue. For a later streaming/perf task (not queued: measure-only): an old/new playwalk pair for admission rate and deficit. Owner question for later:
should the out-of-view valve churn at forest/jungle (~50/s) be damped in a way that keeps 8.15's 128 m?

## For the doc
- Failed delta save: before, Update threw and the chunk stayed stuck in Saving. Now it stays Resident + dirty and saves on retry (test `FailedSaveDelta_*`).
- SUITE=all 1285 -> 1291 pass, 0 fail; terrain hashes unchanged (`Logs/overnight/270b5/suite_all_after.out`).
- 60 s walk: 0 save failures, 0 scratch leak reports, 0 generation errors, valve 0, load deficit at end 1,975 (`Logs/overnight/270b5/walk.out`).
- Trees2 pre-filter rejected as a no-op: blend reach 2.26 > max border 1.53 over the map (`Logs/overnight/270b5/prefilter_band.txt`).
- Valve churn at forest_eye standing still: +194 / +303 LRU evictions in 5 s, all out of view (270b4 lookreview).
- `Screenshots/270b5/99_end_pose.png`: end of the 60 s walk. Near steep sandstone slope on the left, ridge and orange rock bands on the right, hills and sea far right.
  The whole frame is filled, with no holes or floating pieces. (`00_start_pose.png` is a flat orange frame: the start eye faces a rock face; earlier runs' start frames were flat black.)
