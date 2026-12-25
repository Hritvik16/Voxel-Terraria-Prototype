# 242-torch-flood-scatter-upload

Model: opus

Approval: owner, 2026-11-19, answer (a) to 170's STOP_FOR_OWNER. Requires: 170 committed (d00fc53). No timing arms.
Read `tools/overnight/blocked/170-torch-flood-memory-trim.HANDOFF.md` first (the before -> after table and why edits got worse).

## Why
170 cut torch-flood memory (CPU 31 -> 15.9 MB, GPU 20 -> 9.25 MB, scratch 27 -> 13.1 MB, output exact) but made EDITS worse: per edit the
upload went ~8 MB -> ~200 MB and main-thread p99 1.2-1.6 -> 2.6-6.1 ms. Cause: whole-range uploads of the trimmed lists/buffers per merge.

## Do
Add a small scatter-upload compute pass: upload only the dirty words (index + value pairs in a small staging buffer) and scatter them into the
GPU tables/data buffers, instead of re-uploading whole ranges. The CPU stays the sole writer (hard invariant); the GPU copy is written FROM CPU state.
Per PREAMBLE rule 12: a rule-12 card for the new pass and an `_off` arm (old whole-range upload) so before/after can be compared from the same build.
Keep 170's memory numbers (do not grow CPU/GPU/scratch; report them against 170's final). Output must stay byte-identical.
Note 170 found a GPU-side copy-on-growth pass FAILED the in-player readback; verify the scatter pass with the same readback + twin probe.

## Acceptance
- `TorchFloodL3Tests` incl. Slow `Fuzz_Long` green; GPU readback == CPU; GPU vs twin 0 levels. Fast suite once.
- Report-only in-player run as 170 (`-costpaths torch -tfl3 1`): per-edit upload bytes and main-thread ms mean/p99/max, scatter ON vs `_off`,
  plus CPU/GPU allocated MB and scratch peak. Target: per-edit upload back near ~8 MB or lower, p99 < 1 ms. If not met: STOP_FOR_OWNER with numbers.
- Handoff: before (170) -> after table. No frame-time arms. Flood stays as 170 left it.
