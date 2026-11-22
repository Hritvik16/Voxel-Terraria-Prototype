STOP_FOR_OWNER (pre-written outcome row 2: hits up, ms NOT down). R3 is built, correct and OFF by default (`-reusesub 0`).
Sun hits at forest_eye 16 deg went 68.8 -> 83.6 %, sky rays traced inline 8.3 -> 1.5 %, and the big kernel's sun rays fell to near the
no-jitter level (150 k -> 116 k; j0 104 k). But the frame time did not move (reusesub_on 133 ms vs FULL 125-138 ms; no jitter 92 ms).
So the ~40 ms jitter cost does NOT come from the lockstep wait on these misses, as the plan assumed.
**Question for the owner:** (a) keep R3 in the code, OFF (0 bytes, no cost while off), and stop chasing the jitter cost through the histories;
or (b) delete R3; or (c) a diagnostic task that times the R3 passes alone (one capture-only arm that skips CSReuseSubTrace) to see whether
the 53 k moved rays now cost the ~40 ms there. Recommended: (a). The stills show no artefact (below).

# 262-jitter-proof-reuse-r3: DONE (built, tests green, default OFF; outcome row 2). Commit `a0448bd`
## What changed
- `Raymarch.compute` block "SUB-PIXEL MISSES OUT OF THE BIG KERNEL": `_ReuseSub` (bit 0 sun, bit 1 sky). Sun miss (task 56 path, records in
  232's face form): an agreeing 2x2 same-plane prior, else the 4x4 block (own key = exact; else >= 2 same-normal records, agreeing). The pixel
  shades with that value this frame and its record is flagged. Disagreeing priors (shadow edge) and "none" trace inline as before. A sky orphan
  takes the 4x4 block's first same-normal record with samples. New kernels `CSReuseSubClear` / `CSReuseSubCompact` / `CSReuseSubTrace` trace
  each flagged face's own ray (sun: SunTraceFace; sky: the inline orphan's sample). They run before CSSkyFillTrace, so the history ends as the
  inline path's. The primary kernel gains no buffer/UAV/atomic (Metal limits, tasks 206/244).
- `RaymarchFeature.cs`: `ReuseSub` (`-reusesub`, default 0), `R3Buf` 512 KB only while on, dispatch, `tsMode` 20.
  `RayStatsReport` +8 words + an `[r3]` line. `KernelHealth` list. Cost-split arms `reusesub_on|off` and a run-line field.
- CPU twin `ReuseSubReference.cs`; `ReuseSubTests` (8 tests); RayStatsReport/SunCacheGpu tests updated for LEN. TASKS.md "Task 262".
## Evidence (WARM STEADY STATE: warm-up `Logs/tg2world_20261122_135502.txt` discarded; launch 14:00-15:01, `Logs/overnight/262/costsplit_A.txt`)
- All-kernels build, no shader errors; `[kernels]` no failures. Owner input 0 (`Logs/budget/hididle` never reset, `idlewatch.txt`).
- forest_eye 16 deg `[r3]`: sun served 83.6 % = key 68.8 + 2x2 prior 7.9 + block prior 6.9; still inline: edge 3.6 %, none 12.9 %;
  34.3 k faces queued/frame. Sky: 18.7 k orphans took a block value, 4.1 k still inline (sky served 98.5 %). R1-only FULL: sun 70.1 %, sky inline 8.3 %.
  j0: 100 % / 0 %. dapples pose: sun 79.5 -> 91.8 % served, sky inline 5.1 -> 0.8 %. walk_near: 100 % in every arm.
- In-kernel rays/frame forest_eye: sun 150.2 k (FULL) -> 115.5 k (R3) vs 103.8 k (j0); sky 40.6 k -> 22.0 k vs 17.9 k. The R3 pass's own
  ~53 k rays are NOT in those rows (that kernel has no Diag twin).
- Cost split p50 forest_eye (ms): FULL 124.7 / 134.9 / 137.6 (range 12.9), reusesub_on 130.9 / 135.4, fsr3_j0 90.3 / 93.9.
  R3 vs its bracketing FULLs (mean 129.8): +3.4 ms, inside the noise. Outcome row 2.
- Stills (FSR 3 jittered, 432 rows, 16 deg): px differing > 16 levels R3 on vs off: forest_eye 3.95 %, dapples 3.25 %, walk_near 0.14 %.
  FSR's own noise floor (off vs a second off still): 9.13 / 6.62 / 0.16 %. I looked at both crops: the trunks, canopy and grass match. The diff
  is scattered noise like the floor. In dapples ON I saw one small darker grass blob (crop, middle panel, ~1/4 from the left, just above the
  bottom third), within the noise-level speckle.
- Tests: filter 33/33; fast suite before PASS 1131, after **PASS 1139 FAIL 0 SKIP 24** (`Logs/overnight/262/fast.out`; +8 new tests).
- Memory (rule 11): R3Buf 512 KB GPU, only while on (OFF = 0 B; the run line printed `reusesub 3 (512 KB)` ON, `0 (0 KB)` OFF). Process peak
  2,531.4 MB. GPU body pool peak 245,704/254,400, refused 0. CPU pool peak 496,981 (valve 484,500), 0 `[valve]` lines. ON and OFF share one launch.
- Pass card (rule 12, switch ON only): 3 small dispatches at render rows, every frame. Clear = 1 thread. Compact = 1 thread/pixel, 24 B read.
  Trace = 1 lane per queued face (~53 k rays: the same rays as before, moved out of the big kernel). +512 KB. Step: sun + sky fill shares (8.17).
  No output-res pass, no new per-pixel march. Slice (rule 14): takes nothing while OFF; ON measured no saving and no cost beyond noise.
## Unfinished / next
- Owner: (a)/(b)/(c) above. The remaining sun misses are "none" (12.9 %, mostly foliage: no same-normal neighbour within 2 px) and edges (3.6 %).
  Even at 98 % hits the ms may not follow: the in-kernel rays are already near j0's, yet ms is not.
- No follow-up queued (any next step is a design/measure decision). BUDGET_COUNT unchanged (OFF by default).

## For the doc
- Sun reuse at forest_eye 16 deg (served without an inline ray): R1 only **70.1 %** -> R3 **83.6 %** (no jitter 100 %). Sky rays traced inline:
  **8.3 % -> 1.5 %** of lookups (22.7 k -> 4.1 k per frame). `Logs/overnight/262/costsplit_A.txt`
- Big-kernel sun rays per frame: 150 k -> 116 k (no jitter: 104 k). Sky: 41 k -> 22 k (18 k).
- forest_eye p50: FULL (R1 only) **125-138 ms** (3 runs), R3 ON **131 / 135 ms**, no jitter **90 / 94 ms**. R3 saves nothing measurable.
- Memory: +512 KB GPU only with `-reusesub 1`; process peak 2,531 MB.
- Image `Screenshots/262/sheets/forest_eye_off_on_diff.png`: forest_eye at a 16 deg sun, four panels: R3 off | R3 on | |on - off| x4 |
  |off - second off| x4. Compare the 3rd and 4th panels: R3's difference is fainter than FSR's own frame-to-frame noise.
- Image `Screenshots/262/sheets/forest_eye_crop.png`: the 256 px area with the most R3 difference (trunks and a riverbank), shown x2:
  off | on | diff x4. The trunks and grass look the same; the diff is scattered single-pixel noise.
