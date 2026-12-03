270b1 gemini crash / lighting / out-of-bounds: DONE, commit 635b0b4. Quit crash root-caused and fixed, torches placed or mined through batches light / go dark, two FluidCA bugs fixed. No owner decision needed.

## The quit crash, proven by a crash report of TODAY (before the fix)
`~/Library/Logs/DiagnosticReports/Voxel Terraria 1 Byte BrickMap-2026-12-03-143747.ips` (270b's capture, at its quit; 270b's HANDOFF did not mention it): SIGSEGV on ShellGen2 in `ShellVoxelJob` <-
`GenerateShellChunkRaw`, main thread in `Phase4Bootstrapper.OnDestroy` -> `ShellStreamer.Dispose` -> `Thread.Join`. `Streamer.Dispose` had already freed the TerrainGen source the shell workers read. Task 243's
crash is **not** proven to be this one: 2 of its 3 were just after the last shot (fits), 1 was between two poses and in another job (does not). KNOWN_ISSUES entry updated; `-crowncore 2` stays out of play until rerun.

## What changed
1. `StreamManager.Dispose`: cancel, join ALL workers (no timeout), free every scratch pool, then the sources; idempotent. A column batch stops before its next layer on cancel (WorkerLoop, 1 line).
   `LODCascadeManager.Dispose`: join without a timeout. `Phase4Bootstrapper.OnDestroy`: Shells before Streamer. Can the join hang? Read through: a worker only waits in two places, both honour cancel; otherwise
   it is generating one chunk (no lock held by main, `.Run()` jobs only). Shell workers drain their queue first (at most 2 x workers + 2 chunks), as before. The unfixed Dispose also never freed the 14 scratch pools in flight.
2. `EditService.WriteOne` (all batches, digs, WriteVoxelDeferred) notifies lights + TorchFloodPool as TrySetVoxel does. I first merged both into one helper; `SunCacheGpuTests` counts two calls, so I went back to two copies (test not touched).
3. `FluidCA.compute`: DebugSlots 18 -> 19 (+ a name); radius tests reject per axis first. **Differs from Gemini's:** integer instead of float3 (coordinate rule), exact.
Not taken (not listed): EditService attach / detach null guard, MineSphere offset cache, `LODCascadeManager` handle mask. **Worth a look in a later piece:** that mask (`0x7FFFFFFF` at the async copy) is the only
place I saw using 31 bits; `ChunkStore` and the others use 30 (`0x3FFFFFFF`). I did not check whether bit 30 is ever set on a CPU handle.
## Evidence
- Bugs shown on the unfixed code first: 12 of my new tests failed (`Logs/overnight/270b1/before.out`, `before_shutdown.out`: "a torch it placed never lit", "a removed torch left its light behind", "writes past the end", "scratch pools never freed (of 14)",
  "Dispose returned while a worker was still running"). The radius test passes before too: it transcribes the new shader arithmetic, and asserts the old arithmetic wraps. It does not run the shader.
- Final fast suite `PASS 1165 FAIL 0 SKIP 24` (`fast2.out`; `fast.out` had 1 FAIL = the SunCacheGpuTests count above). +13 new tests; SUITE=all not run (no TerrainGen change).
- Player, 3 launches (2 planned extra: the torch shot was too dark twice): each ended with Application.Quit, 81 / 82 / 98 chunk loads in flight, exit 0, **no new crash report**. 3 clean quits do not by themselves prove a race is gone; the stack + order + tests do.
- GPU: FluidCA compiled and ran (0 shader errors; the uninitialized-variable warnings at `SampleVoxel` lines are in code I did not touch). 2,925 water voxels dropped, 46,894 fluid writes applied 5 s later; `promote.rej_poolfull` (slot 18) = 0, so slot 18's
  write itself was not exercised, and the far-from-player radius neither. Survival torch: lights 0 -> 1 (Place) -> 0 (dig).
- In launch 2 `Place` and `TrySetVoxel` torches were byte-identical at 2880x1800 (both files checked: separate captures 10 s apart). Launch 3's pair differs because the dig also took the post's top voxel.
- The build tested had the earlier one-helper form of EditService (same calls, same order); the committed form was proven by the fast suite only. `Builds/Playground.app` is that 15:2x build: `BUILD=1` before relying on it.
- Memory (rule 11): no new stored data (+4 bytes GPU for one counter); quit now frees the scratch pools. No ledger pair taken: nothing to compare. Efficient because: no extra read, only the notifies TrySetVoxel already does; the flood still coalesces per brick.
- Pass card (P2): no new pass, 0 taps, 0 rays. Slice: none (0 ms, 0 MB; est.). Not timed (rule 10).
## Note for the owner
- Batch-placed lava (e.g. SetBox) now adds lava glow like a single placed voxel; the fluid sim's own moves still do not move that glow (already so for TrySetVoxel lava). No play path I found places lava through a batch, but I did not check every caller.
- In the pictures a torch's own wall / floor plane stays black (its light is grazing there). TrySetVoxel shows the same, so it is not from this task; it makes a torch on the ground look odd.
## Next
270b2 onward per the queue. `Screenshots/270b1/` and all other dirty files in the tree are not committed.

## For the doc
- Player quit: crash report of 14:37 today shows the shell worker reading freed memory -> 3 launches quit clean with 81-98 chunk loads in flight (`Logs/overnight/270b1/player*.log`).
- Torch placed by the survival path: 0 lights registered -> 1; mined with the dig: 1 left over -> 0. Scratch pools never freed at quit: 14 of 14 -> 0.
- FluidCA debug write past the buffer: index 18 of 18 -> 18 of 19; radius test right past 2.68 km (before: wrapped negative).
- Fast suite 1152 -> 1165 passed, 0 failed. Memory +4 bytes GPU.
- `Screenshots/270b1/fluid_later.png`: the GPU water (blue voxels, centre) falling and piling into the stone basin; noon, sun behind the camera.
- `Screenshots/270b1/torch_lit.png`: the survival-placed torch on its post lights all walls; look at the bright left wall. `torch_mined.png` is the same view after digging it: black, the light is gone.
