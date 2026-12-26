# Voxel Terraria Prototype

A custom voxel engine in Unity 6, first built toward a 3D take on Terraria: a large, fully destructible island made of 10 cm blocks, with flowing fluids and a day/night cycle.

![A cave opening in a grassy hillside, with individual 10 cm blocks visible in the foreground](docs/screenshots/05-cave-entrance.png)

| Savanna village | Town where biomes meet |
|---|---|
| ![Thatched houses on a yellow savanna below red and grey hills](docs/screenshots/01-savanna-village.png) | ![Overhead view of a town between forest, bare orange ground and snow](docs/screenshots/02-town-biomes-overhead.png) |

*Screenshots are from development builds.*

> **Status: finished, December 2026.** The game is no longer being developed. You can walk, dig, build and pour fluids; combat, crafting and progression were never built.
>
> **Read the [project report](https://hritvik16.github.io/reports/voxel-terraria/)** for what was built, how it works, the benchmarks and the hardest bugs.
>
> The final code is on `main`, tagged [`final-2026-12-25`](https://github.com/Hritvik16/Voxel-Terraria-Prototype/tree/final-2026-12-25). All 1,439 tests that ran on it passed; 51 more are skipped by design.

## What it does

- **Raymarched voxels.** A compute shader draws the world directly from voxel data, without building meshes. Voxels are 0.1 m up close. Farther away, nested shells use larger and larger voxels, up to 12.8 m, so you can see across the island.
- **GPU fluids.** Water, lava, oil, acid, steam and other fluids move as a cellular automaton. Materials react: acid eats rock, for example.
- **Procedural islands.** A seed produces an island about 6 km across with peaks up to 600 m, shaped by erosion, rivers, biomes and landmarks such as a volcano.
- **Streaming and saving.** The world loads in chunks around the player, and edits are saved as changes to the generated terrain.
- **Lighting.** Sun shadows, sky light and torches, including coloured ones.

## How it works

| Area | Approach | Code |
|---|---|---|
| Terrain storage | 128³-voxel chunks split into 8³ bricks; uniform bricks take no voxel storage | [`Memory/`](Assets/CoreEngine/Memory) |
| Rendering | Raymarching over a GPU copy of the terrain that follows the player | [`Rendering/`](Assets/CoreEngine/Rendering), [`Mirror/`](Assets/CoreEngine/Mirror) |
| Fluids | The GPU works out the moves; the CPU applies them to the terrain | [`Simulation/`](Assets/CoreEngine/Simulation) |
| World generation | Deterministic C# and Burst jobs | [`TerrainGen/`](Assets/TerrainGen), [`WorldGen/`](Assets/CoreEngine/WorldGen) |
| Streaming and saves | Chunk loading, eviction and saved edits | [`Streaming/`](Assets/CoreEngine/Streaming) |

Two rules shape the design:

1. **Only the CPU writes terrain.** Digging and fluids use the same write path, so there is one source of truth.
2. **GPU code has a CPU reference.** Rendering and fluid logic each have a plain C# version that tests can compare against.

## Performance

The target was 30 fps (33.3 ms a frame) in under 3 GB on a fanless M1 MacBook Air with 8 GB. Memory stayed inside it, peaking at 2.3 GB. **Frame rate came close only in open terrain.**

| Scene | Median frame |
|---|---|
| Open ground, dawn | 35.2 ms |
| Torch-lit camp, night | 51.3 ms |
| Jungle, noon | 66.7 ms |
| Dense forest, dawn | 96.6 ms |

Measured on the final version on 25 December 2026, as the average of two runs, rendered at 432 rows and upscaled to 1080p. Dense forest is slower than it was in November (83.9 ms); the cause was not tracked down. The [project report](https://hritvik16.github.io/reports/voxel-terraria/) covers the method and limits. A copy, with the raw results, is in [`BENCHMARK_REPORT/`](BENCHMARK_REPORT).

## Run it

You need an Apple Silicon Mac and Unity **6000.3.10f1**. The scripts expect Unity at `/Applications/6000.3.10f1/Unity.app`.

```bash
BUILD=1 ./run-play.sh       # build, then play
./run-play.sh               # play the existing build
./run-editmode-tests.sh     # run the fast test suite
```

The first build is slow because Unity has to create its `Library` folder. In the game, press **F2** for controls and **F6** for settings.

## What is worth reusing

| Part | Where | How easy to reuse |
|---|---|---|
| **Terrain generator:** islands with rivers, biomes, ores, trees, towns and paths | `Assets/TerrainGen/` | **Easy.** The core assembly depends only on `Unity.Mathematics`. Start at `WorldMap.cs` and `TerrainSpec.cs` |
| **One-build-at-a-time lock:** stops two Unity builds or players running at once | `tools/unity-lock.sh`, `tools/with-unity-lock.sh`, `tools/heavy.sh` | **Easy.** Change the player names it looks for |
| **Overnight agent queue:** one task file per fresh Claude session, with handoffs | `tools/overnight/run-queue.sh`, `PREAMBLE.md`, `SUPERVISOR.md` | **Easy.** Rewrite `PREAMBLE.md` for the new project |
| **Performance budget:** times each feature by switching it off, then compares with a baseline | `PERF_BUDGET_GUARD.md`, `tools/overnight/run-budget-check.sh`, `budget_compare.py` | **Medium.** The launch flags are specific to this engine |
| **GPU fluids:** tiled simulation with a CPU version to test against | `Assets/CoreEngine/Simulation/` | **Medium.** Tied to this voxel storage |
| **Cached sun shadows:** the largest frame-time win | `Assets/CoreEngine/Rendering/SunCache*.cs`, `AMENDMENT_8_18_CACHED_SUN_SHADOW.md` | **Hard.** Reuse the design, not the code |
| **Torch light and distant terrain** | `Rendering/TorchFlood*`, `Mirror/Shell*`, `AMENDMENT_8_14_LOD_SHELLS.md` | **Hard.** Reuse the design, not the code |

## Unfinished

- Roadside signposts and cairns, on the `wip/waymarks-276` branch. Never compiled or tested.
- Paths and bridges between towns are finished but off by default. Turn them on with `-roads 1`.

## Learn more

- [`ARCHITECTURE_v8.6.md`](ARCHITECTURE_v8.6.md): engine specification
- [`PERF_EXACT_CUTS.md`](PERF_EXACT_CUTS.md): which optimisations paid off, and which didn't
- [`GAME_DESIGN.md`](GAME_DESIGN.md): the game this engine was for
- [`KNOWN_ISSUES.md`](KNOWN_ISSUES.md): known problems, their causes, and what was learned

## Credits

Built by [Hritvik Jekki Venkateshwarulu](https://github.com/Hritvik16), with AI coding assistants used during development. Includes AMD FidelityFX FSR under its [own license](Assets/ThirdParty/FidelityFX.FSR/LICENSE.md).
