# Voxel Terraria: 1-byte brickmap engine

A Unity 6 (6000.3.10f1) voxel engine: destructible 0.1 m voxels, compute-shader ray marching, GPU fluid
simulation and generated islands. It was built and measured on an 8 GB M1 MacBook Air.

**Status: ended as a game on 24 December 2026.** Nothing further is planned. `ROADMAP.md`, `SESSION_HANDOFF.md`
and `tools/overnight/queue/` describe work that will not continue. The final version is tagged `final-2026-12-25`.

**Results:** open [`BENCHMARK_REPORT/index.html`](BENCHMARK_REPORT/index.html) in a browser.

## What is worth reusing

| Part | Where | What it does | How easy to reuse |
|---|---|---|---|
| Terrain generator | `Assets/TerrainGen/` | Islands with rivers, biomes, ores, trees, towns, paths and bridges. About 21,000 lines plus tests | **Easy.** Its own assembly; depends only on `Unity.Mathematics`. Start at `WorldMap.cs` and `TerrainSpec.cs` |
| One-build-at-a-time lock | `tools/unity-lock.sh`, `tools/with-unity-lock.sh`, `tools/heavy.sh` | Stops two Unity builds or players running at once; pause and resume | **Easy.** Shell only; change the player names it looks for |
| Overnight agent queue | `tools/overnight/run-queue.sh`, `PREAMBLE.md`, `SUPERVISOR.md` | Runs one task file per fresh Claude session, with handoffs and blocked-task handling | **Easy.** Rewrite `PREAMBLE.md` for the new project |
| Measurement method | `PERF_BUDGET_GUARD.md`, `PERF_BUDGET.json`, `tools/overnight/run-budget-check.sh`, `budget_compare.py`, `budget_median.py` | Times each feature by switching it off, then compares with an accepted baseline and noise limits | **Medium.** The method and comparison carry over; the launch flags are specific to this engine |
| GPU fluid simulation | `Assets/CoreEngine/Simulation/` | Tiled cellular fluids, with a CPU reference (`FluidReferenceCPU.cs`) to test against | **Medium.** Tied to this voxel storage; the tiling, wake queue and reference-test ideas carry over |
| Cached sun shadows | `Assets/CoreEngine/Rendering/SunCache*.cs`, `AMENDMENT_8_18_CACHED_SUN_SHADOW.md` | Remembers where sunlight reaches. The largest frame-time win in the project | **Hard.** Reuse the design, not the code |
| Torch light and distant terrain | `TorchFlood*` in `Rendering/`, `Shell*` in `Mirror/`, `AMENDMENT_8_14_LOD_SHELLS.md` | Light that spreads around corners; coarser terrain far away | **Hard.** Reuse the design, not the code |
| Lessons | `KNOWN_ISSUES.md`, `PERF_EXACT_CUTS.md`, `PLAN_PATH_TO_33MS.md`, `PROJECT_HISTORY.md` | What failed, why, and how it was found | Read before building another voxel renderer |

FSR 3 in `Assets/ThirdParty/FidelityFX.FSR/` is third-party code under its own licence (`LICENSE.md` there).

## Running it

    BUILD=1 ./run-play.sh         # build and play; close the Unity Editor first
    ./run-editmode-tests.sh       # fast tests
    SUITE=all ./run-editmode-tests.sh

The first build is slow because Unity has to rebuild its `Library` folder.
Last recorded `SUITE=all` run (5 December 2026): 1,326 passed, 0 failed, 41 skipped.

## Unfinished work

- `wip/waymarks-276`: signposts and cairns along roads. Interrupted; not compiled or tested.
- `agy/improvements`, `bench/reference-hook`: side branches never merged.
- Towns' paths and crossings are finished but off by default (`-roads 1` turns them on).
