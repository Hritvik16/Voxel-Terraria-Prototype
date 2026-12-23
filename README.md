# Voxel Terraria Prototype

A custom voxel engine in Unity 6, built toward a 3D take on Terraria: a large, fully destructible island made of 10 cm blocks, with flowing fluids and a day/night cycle.

![A cave opening in a grassy hillside, with individual 10 cm blocks visible in the foreground](docs/screenshots/05-cave-entrance.png)

| Savanna village | Town where biomes meet |
|---|---|
| ![Thatched houses on a yellow savanna below red and grey hills](docs/screenshots/01-savanna-village.png) | ![Overhead view of a town between forest, bare orange ground and snow](docs/screenshots/02-town-biomes-overhead.png) |

*Screenshots are from development builds.*

> **Status:** engine prototype in active development. You can walk, dig, build and pour fluids. Combat, crafting and progression are not built yet.

## What it does

- **Raymarched voxels.** A compute shader draws the world directly from voxel data, without building meshes. Voxels are 0.1 m up close and 0.2 m or 0.4 m farther away, out to 290 m.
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

The target is 30 fps in under 3 GB of memory on a fanless M1 MacBook Air with 8 GB. **It does not reach that yet at full visual settings.** Recorded median frame times range from about 35 ms to 135 ms depending on the scene; the target is 33 ms. See [`PERF_BUDGET.json`](PERF_BUDGET.json) for the measurements.

## Run it

You need an Apple Silicon Mac and Unity **6000.3.10f1**. The scripts expect Unity at `/Applications/6000.3.10f1/Unity.app`.

```bash
BUILD=1 ./run-play.sh       # build, then play
./run-play.sh               # play the existing build
./run-editmode-tests.sh     # run the fast test suite
```

In the game, press **F2** for controls and **F6** for settings.

## Learn more

- [`ARCHITECTURE_v8.6.md`](ARCHITECTURE_v8.6.md): engine specification
- [`ROADMAP.md`](ROADMAP.md): what comes next
- [`GAME_DESIGN.md`](GAME_DESIGN.md): the game this engine is for
- [`KNOWN_ISSUES.md`](KNOWN_ISSUES.md): current limitations

## Credits

Built by [Hritvik Jekki Venkateshwarulu](https://github.com/Hritvik16), with AI coding assistants used during development. Includes AMD FidelityFX FSR under its [own license](Assets/ThirdParty/FidelityFX.FSR/LICENSE.md).
