270b3 gemini fluid compaction: DONE, commit 6161214. Wave 2 taken with the same fluid behaviour (proved in lockstep), -162 MiB measured. No owner decision needed.

## Taken (from agy/improvements f56d45e)
- `FluidCA.compute`: ReactedBuffer 1 bit and WakeMark 2 bits per cell (InterlockedOr); hash tile directory (int4 key + slot, 4,096 buckets = 64 KB) instead of the 128^3 ring
  (8 MB GPU uploaded EVERY tick + 32 MB CPU + 8 MB scratch); CSInitCells / CSInitSlots; one RegionIndex instead of InRegion + RegionIndex; dense RegionIndex bound check (GPU and CPU).
- CPU: directory upload only when residency changed; wake dedup in ApplyRange; one-lookup RequestWakeNeighbourhood / NoteOpApplied; slot-ordered scans, no per-tick List allocs.
- NOT taken: `_FluidDebugCounters` gate (not on the list; nobody turned it off), SetInt4 / _allKernels, `FluidTileMap.Clear` (unused, and it left `_unsettled` stale), the float radius (270b1 has the integer one).
- Comments Gemini deleted are back (3.7 init lesson, identity check, 6.2 ring note, "plain writes" race note), reworded only where the code changed.

## The questions the task asked me to judge hard, answered by measurement
New tool `Assets/Editor/FluidReplay.cs`: runs the real kernels on Metal in the Editor, one blocking tick at a time, 12 scenes (breach + waterfall + lava pool, oil/honey/sand/steam/lava+water,
walking centre with tile churn, starved 10-tile pool, dense path, settling basin). One temporary instrumented build carried the OLD int buffers + OLD ring BESIDE the new ones, compared at every read
(`Logs/overnight/270b3/lockstep_temp.patch`, `replay_lock.txt`):
- Directory: 2.9e9 lookups (hash vs ring), **0 different**. Reacted: 9e7 reads, **0 different**. WakeMark: 3e9 reads, **0 different** zero/non-zero, **0 different** broad.
- OR vs store: a cell DOES get 3 (narrow + broad) -- my first argument (one writer per cell) was wrong. Every case is a SWAP whose light fluid moved off `d` in the same dispatch
  (counter: 1,411 + 102 + 101 swap-`d` collisions, 0 of any other kind among resident tiles). The swap passes its guard only after the mover cleared SlotAt, i.e. after the mover's narrow mark,
  so the old store also ended 2. Pre-existing race (both ops reach the CPU; one is applied, the other dropped stale). Comment in WakeMark says this.
- CSClear word clears: tile = 32,768 cells, so a tile owns whole words; dense clears all. 0 mismatches above includes every cleared cell read.
- Hash after release: churn test vs a Dictionary on 96 keys packed into 12 buckets that wrap the table end, 20,000 steps, pool full >100 times (`SpatialHash_ChurnMatchesADictionary_*`).
- Metal: 0 Shader errors in all builds and Editor compiles; no kernel gained a buffer. Dense path: `pour_dense` / `isolated_dense` scenes run, same spread as old.
- Wake dedup (second temporary build: every skipped repeat re-issued and watched): 1.1e8 skips, **0** that acquired, displaced or queued anything (`replay_dedup.txt`).
- Settling: GPU runs are not repeatable (claim race), so old x2 vs new x2: `settle_*` = 1000 water, 4 full layers + 156-165 + 1-11 in both, same 44-54 left in the tank; volumes within the
  old-vs-old spread in every scene (`python3 Logs/overnight/270b3/cmp.py replay_old1.txt replay_old2.txt replay_new1.txt replay_new2.txt`).

## Evidence
- Fast suite `PASS 1185 FAIL 0 SKIP 24` (`Logs/overnight/270b3/fast.out`; 1179 -> 1185: 6 new SpatialHash_* / CellBytes_* tests). SUITE=all not run (no TerrainGen change).
- `run-fluid-tiled.sh` old PASS 19 / new PASS 19 (`fluid_tiled_{old,new}.out`). Active set 520.0 -> 268.1 MB at 1024 tiles. Assert moved: bound 544 -> **288 MB** (tightened, so the old
  layout coming back fails it); dense equivalent now priced at 8.375 B too, ratio 252x -> 255x (like with like). Everything else identical in kind (scatter 628 vs 618 tiles, 0 unwoken).
- Play launch, same seed + pose (tg2 eye_level_1 turned 90 deg, 1,029 water + 784 lava, +294 lava into the pour at 6 s), `probe_{old,new}.out`: NOT settled at 90 s in either (launch budget);
  in the +-64 box: water 558 vs 580, lava 221 vs 223, cooled stone 336 vs 327, same layers (-29..-26 and -15..-11), floating 3 vs 4. 0 exceptions both.
- Memory (rule 11, MemoryLedger at the end of the same launches): fluid GPU 276.8 -> **154.5 MiB**, fluid managed 41.4 -> **1.5 MiB** (= -162 MiB, Gemini's arithmetic was right);
  pool row 524,328 -> 274,472 B/tile. Process peak 2,594 -> 2,383 MB (footprint loop 2,583 -> 2,314; one launch each, so +-noise). CPU brick pool peak 236,506 vs 236,469; tiles refused 0 / 0.
  GPU body pool: this mode runs the old layout (no refusals line). P2: no pass added; 2 one-shot init kernels. Slice: takes 0 ms, gives back ~160 MB (tier A memory).
- Not timed (rule 10). The hash lookup (3 muls, 16 B read) replaces a 4 B read in an 8 MB array per neighbour; frame cost unknown until the next perf task.

## Notes
- `Builds/Playground.app` is now the NEW code (HEAD URP settings). Scenes/URP assets restored after the builds, not committed.
- Pool-refusal counters (`PoolExhaustionsTotal`, "refusals" in ledger/HUD) now count a refused 27-wake neighbourhood once, and dedup removes repeats: they read lower than before for the same event.

## Next
270b4 onward per the queue. Replay tool is reusable for 270b4-b6 if they touch fluid.

## For the doc
- Fluid GPU memory at play's 480-tile pool 276.8 -> 154.5 MiB, fluid CPU arrays 41.4 -> 1.5 MiB (`Logs/overnight/270b3/probe_{old,new}.out`, MemoryLedger).
- Process peak in the same water+lava launch 2,594 -> 2,383 MB (STEP 14 line; one launch each).
- Fluid tiled rig active set at 1024 tiles 520.0 -> 268.1 MB; its bound tightened 544 -> 288 MB (`fluid_tiled_{old,new}.out`).
- Same behaviour: old and new layouts run side by side in one GPU build: 0 different answers in ~6 billion reads (`replay_lock.txt`).
- `Screenshots/270b3/pair.png`: top row OLD build, bottom row NEW, same pose; columns = 3 s (lava falling in a column), 9 s (lava pooled on the slope), end at 90 s (lava cooling with the water at its left edge, blue).
  Look for any difference between the rows: there is none beyond the race's grain. Full size: `Screenshots/270b3/{old,new}_settle_*.png`.
