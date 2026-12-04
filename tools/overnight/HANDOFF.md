270b4 gemini mirror upload: DONE, commit 9a67bde (code) + the handoff commit. Wave 3 taken as listed; preserveOnRefusal rejected with a test. No owner decision needed.

## Taken (from agy/improvements 515c1b5)
- Lazy legacy air mips: the 4-buffer pyramid (CPU levels + 4 GPU buffers, ~9 MiB each side at the 16^3 box) is built only if `UseLegacyAirMipUpload`; off = one 4 B dummy.
  Packed pyramid starts empty and is reduced straight from L0 (`AirMip.RebuildPackedRegion`, same AND-reduction as `RebuildRegion`, checked line by line).
- Dirty-slice AirMipPacked upload: only words whose value changed, per level, merged under 64 words; recentre / suppressed pass = one full write.
- FoliageDensity / UploadRing flush before release + `UploadRing.Dispose`/`ReleaseShared`; `UploadShadow.Forget` on every released buffer.
- View eviction notifies SunCache AND SkyFillSettle (the latter added: same contract).
- GpuPool fit check before release: same end state as before (refused holder written as air).
- PendingDirtyDemand, made DISTANCE-AWARE: a refused chunk waits only for queued chunks at its distance or nearer. Gemini subtracted the whole queue, which
  starves a near refused chunk behind a far queue (new test proves ours does not). Dense counts cached per MarkDirty; cost O(dirty set) per pass, same order as the existing dirty sort.
- Shell worker pre-classify (`ShellStore.PreClassify` on the generating worker, refreshed after op catch-up) + ONE 2 MiB body staging + classify scratch for all 7 shells (`Busy` while one shell's job holds it).
- NOT taken: preserveOnRefusal; ViewEvict 3x3; shell gated tails (not listed); AirMip.FromStore origin; epoch-dict cleanup; stopwatch/comparer; ProjectedBodyBytes; LockBufferForWrite flags. Gemini's deleted comments kept.

## preserveOnRefusal: rejected, proved
New `GpuRetryFitTests.Refused_EditBurstAtFullPool_NoStaleNoAlias_AllLandAfterwards`: 6 rounds of edits on a HELD chunk at a full pool (drop a brick -> CPU slot freed, add two -> refused),
newcomers reuse CPU slots, fillers come and go; after every pass: refused chunks map nothing, no GPU slot drawn for two CPU slots, `CountStaleSlots` 0, validator green; then all land.
Passes on today's code. With Gemini's preserveOnRefusal temporarily put back it FAILS in round 0: "refused chunk (0,0,0) still maps brick (0,0,3)" = the brick the edit removed, whose
CPU slot goes back to the pool (`Logs/overnight/270b4/preserve_experiment.out`). Not bounded: the shell draws the chunk too while the mirror shows the old/aliased bricks.

## Evidence
- Fast suite `PASS 1193 FAIL 0 SKIP 24` (`Logs/overnight/270b4/fast.out`; 1185 -> 1193). Filtered mirror/shell classes 58/58 (`filter1.out`). No TerrainGen change (no SUITE=all).
- Old/new pair, one build + one launch each, forest_eye + jungle_eye, `-mirrorprobe 1` (`Logs/overnight/270b4/pair.sh`, `look_{old,new}.out`, `Screenshots/270b4/{old,new}/lookreview.txt`):
  - GPU air-mip check in the real player: "air-mip words differing: 0" at both poses in both arms (the slice upload matches the CPU on Metal).
  - forest_eye: GPU pool peak 245,704 = 245,704, refused 0 / 0; CPU pool peak 494,125 -> 491,174; process peak 2,254.2 -> 2,253.1 MB.
  - jungle_eye: GPU pool peak 254,397 = 254,397; refusals over the run 350 -> 187, refused now 121 -> 100 (in view/5x5 33 -> 31); CPU pool peak 495,932 -> 493,078; process now 2,161 -> 2,115 MB.
  - Valve evictions: not printed by this launch mode. One launch each side: treat refusals/peaks as "not up", not as a measured gain.
- Shell fill was lower in NEW (forest s3 783 -> 0 stored; jungle s2 2,066 -> 190) because worker generation ran 116 -> 188 / 127 -> 268 ms a chunk: NEW ran second, warm chip.
  Checked it is not PreClassify: timed on real tg2 shell chunks at both poses, PreClassify 0.07-0.36 ms vs generation 150-270 ms a chunk, same on a worker thread (`preclassify_cost.txt`; temp test deleted).
- Expected saving (not measured separately): ~18 MiB air-mip legacy (CPU + GPU) + ~12 MiB shell staging; process peak moved -1 MB in one launch each (noise level).
- P2: no pass added or changed. Slice: none taken; gives back ~30 MB tier A memory (est.).

## Next
270b5 per the queue. Optional later: a shell-fill A/B in a perf task, cold-vs-cold, if anyone doubts the thermal reading.

## For the doc
- Refused held chunk with Gemini's preserveOnRefusal: still maps the removed brick (test FAILS) -> today's rule kept: 0 stale, 0 aliased in 6 edit rounds (`Logs/overnight/270b4/preserve_experiment.out`).
- GPU vs CPU air mips after slice-only uploads, real player: 0 words differ at forest_eye and jungle_eye (`Screenshots/270b4/new/lookreview.txt`).
- jungle_eye GPU refusals over the launch 350 -> 187; GPU pool peak 254,397 both; process peak 2,254 -> 2,253 MB (one launch each).
- Shell classify moved off the main thread: 0.1-0.36 ms a chunk, up to 3 times per chunk before (`Logs/overnight/270b4/preclassify_cost.txt`).
- `Screenshots/270b4/pair.png`: rows = forest_eye (top), jungle_eye (bottom); columns = OLD, NEW, white = pixels differing > 8/255. Near ground and trees are identical;
  the forest diff is the far mountain face behind the canopy (top band), where OLD's shell 3 had filled and NEW's had not yet; jungle has a few mid-distance specks (0.12 %).
- `Screenshots/270b4/forest_far_crop.png`: top OLD, bottom NEW, the top-left 1200x450 of forest_eye: same trees, the mountain face slightly smoother in NEW (far field instead of shell 3).
