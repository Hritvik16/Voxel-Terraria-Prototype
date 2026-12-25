// Assets/Editor/FluidReplay.cs
//
// Task 270b3: A DETERMINISTIC GPU FLUID REPLAY, for changes to FluidCA.compute's data layout that must not
// change what fluid does. The EditMode suite runs -nographics and never executes a kernel; the rigs run one
// build and cannot be compared bit for bit. This runs FluidGpuSimulation on the Editor's Metal device, one
// CA tick at a time with a BLOCKING readback (nothing depends on frame rate or readback latency), over fixed
// scenes that straddle chunk and tile faces and negative coordinates, and writes one line per 50 ticks: op
// counts and an FNV-1a hash over every voxel. Run it on the old code TWICE (its own noise) and on the new code;
// equal files = bit-identical fluid. Counts only: no time is taken, nothing here is frame-time evidence.
//
//   tools/with-unity-lock.sh Unity -batchmode -projectPath . -executeMethod FluidReplay.Run
//                            -fluidreplayout <file> [-fluidreplayonly <scene>]   (NOT -nographics, NOT -quit)
//
// It advances on EditorApplication.update, a few ticks per editor frame, then exits by itself. One long
// -executeMethod call never ends a frame, so Metal never frees a tick's upload copies: 10 GB in 37 s and the
// memory watchdog killed it (the old 8 MB directory went up every tick). The 32^3 ring here is small for the same reason.
//
// `marks:` lines: WakeMark read back after every tick, cells of resident tiles. `both` = cells holding 3, marked NARROW
// by one commit and BROAD by another in one dispatch: expected only where fluids swap (see WakeMark in FluidCA.compute),
// 0 in the one-fluid scenes.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using VoxelEngine.Memory;
using VoxelEngine.Simulation;

public static class FluidReplay
{
    const int Lo = -64, Hi = 64;   // the hashed cube, per axis
    static readonly byte[] Counted =
        { Materials.Water, Materials.Lava, Materials.Honey, Materials.Oil, Materials.Sand, Materials.Steam,
          Materials.Obsidian, Materials.CooledStone, Materials.Stone };
    static readonly string[] CountedNames = { "water", "lava", "honey", "oil", "sand", "steam", "obsidian", "cooled", "stone" };

    sealed class World : IDisposable
    {
        public BrickDataPool Pool; public ChunkStore Store; public TerrainClipmap Clip; public FluidTileMap Tiles;
        public FluidGpuSimulation Fluid; public FluidOpListReadback Rb; public EditService Edits;
        public long Ticks, MarkCells, MarkNarrow, MarkBroad, MarkBoth;
        public uint[] MarkWords, Dbg; public long[] Extra; public FieldInfo MarkField;

        public World(ComputeShader cs, int tileCap, bool awakeOnly)
        {
            var dims = new int3(4, 4, 4);
            Pool = new BrickDataPool(8192, rangeAware: true);
            Store = new ChunkStore(Pool, new ChunkHandleAllocator(128), dims);
            Store.SetWindowOrigin(new int3(-2, -2, -2));
            for (int z = -2; z < 2; z++) for (int y = -2; y < 2; y++) for (int x = -2; x < 2; x++)
                Store.InsertChunk(new Chunk { coord = new int3(x, y, z), isUniform = true, uniformMaterial = Materials.Air });
            Clip = new TerrainClipmap(dims, Pool.Capacity);
            Clip.SetWindowOrigin(new int3(-2, -2, -2));
            if (tileCap > 0)
                Tiles = new FluidTileMap(ChunkFluidMask.TILE_EDGE, new int3(32, 32, 32), tileCap) { AwakeOnly = awakeOnly };
            Fluid = new FluidGpuSimulation(cs, tileCap > 0 ? new int3(64, 64, 64) : new int3(128, 64, 128), 65536, 65536, Tiles)
            {
                RegionOriginVoxels = tileCap > 0 ? int3.zero : new int3(-64, -64, -64),
                PlayerVoxel = int3.zero,
            };
            Rb = new FluidOpListReadback(Fluid, Store) { OnVoxelApplied = v => Clip.MarkDirty(CoordMath.VoxelToChunk(v)) };
            Edits = new EditService();
            Edits.AttachFluidSimulation(Fluid, Store);
            MarkField = typeof(FluidGpuSimulation).GetField("_wakeMark", BindingFlags.Instance | BindingFlags.NonPublic);
        }

        public void Set(int3 v, byte m)
        {
            Store.SetVoxel(v, m);
            Clip.MarkDirty(CoordMath.VoxelToChunk(v));
            Edits.NotifyEdited(v);
        }
        public void Box(int x0, int y0, int z0, int x1, int y1, int z1, byte m)
        {
            for (int z = z0; z <= z1; z++) for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) Set(new int3(x, y, z), m);
        }
        /// Geometry, or fluid at rest: no wake.
        public void Raw(int x0, int y0, int z0, int x1, int y1, int z1, byte m)
        {
            for (int z = z0; z <= z1; z++) for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            { var v = new int3(x, y, z); Store.SetVoxel(v, m); Clip.MarkDirty(CoordMath.VoxelToChunk(v)); }
        }
        public void Basin(int x0, int y0, int z0, int x1, int y1, int z1)
        {
            Raw(x0, y0, z0, x1, y0, z1, Materials.Stone);
            Raw(x0, y0, z0, x0, y1, z1, Materials.Stone); Raw(x1, y0, z0, x1, y1, z1, Materials.Stone);
            Raw(x0, y0, z0, x1, y1, z0, Materials.Stone); Raw(x0, y0, z1, x1, y1, z1, Materials.Stone);
        }

        public void Tick()
        {
            Ticks++;
            Clip.UploadDirty(Store, Pool);
            Fluid.Tick(Clip);
            Rb.IssueReadback(0);
            CountMarks();
            if (FluidGpuSimulation.DebugSlots > 19)
            {
                Dbg ??= new uint[FluidGpuSimulation.DebugSlots]; Extra ??= new long[FluidGpuSimulation.DebugSlots - 19];
                Fluid.DebugCountersBuffer.GetData(Dbg);
                for (int i = 19; i < Dbg.Length; i++) Extra[i - 19] += Dbg[i];
            }
            Rb.DrainBlocking();
            Clip.UploadDirty(Store, Pool);
        }

        void CountMarks()
        {
            var b = (GraphicsBuffer)MarkField.GetValue(Fluid);
            if (MarkWords == null || MarkWords.Length != b.count) MarkWords = new uint[b.count];
            b.GetData(MarkWords);
            bool packed = b.count < Fluid.CellCount;
            // Only cells of RESIDENT tiles: a released tile's marks are never cleared and never read (CSClear and
            // CSWakeScan both see resident tiles only; a re-issued slot is cleared before its first read).
            int perTile = Tiles == null ? MarkWords.Length : Tiles.TileCells >> (packed ? 4 : 0);
            for (int i = 0; i < MarkWords.Length; i++)
            {
                if (Tiles != null && i % perTile == 0 && Tiles.TryGetSlot(Tiles.CoordOfSlot(i / perTile)) != i / perTile)
                { i += perTile - 1; continue; }
                uint w0 = MarkWords[i];
                if (w0 == 0) continue;
                if (!packed) { MarkCells++; if (w0 == 1) MarkNarrow++; else MarkBroad++; continue; }
                for (uint w = w0; w != 0; w >>= 2)
                {
                    uint m = w & 3u;
                    if (m == 0) continue;
                    MarkCells++;
                    if (m == 1) MarkNarrow++; else if (m == 2) MarkBroad++; else MarkBoth++;
                }
            }
        }

        public ulong Hash(out long[] counts, out int floating, out int[] layers)
        {
            ulong h = 14695981039346656037UL;
            var per = new long[256];
            floating = 0; layers = new int[Hi - Lo];
            for (int y = Lo; y < Hi; y++) for (int z = Lo; z < Hi; z++) for (int x = Lo; x < Hi; x++)
            {
                byte m = Store.GetVoxel(new int3(x, y, z));
                h = (h ^ m) * 1099511628211UL;
                per[m]++;
                if (m == Materials.Air || m == Materials.Stone || !MaterialRules.IsMobile(m)) continue;
                if (MaterialRules.IsFluidMaterial(m)) layers[y - Lo]++;
                if (m != Materials.Steam && y > Lo && Store.GetVoxel(new int3(x, y - 1, z)) == Materials.Air) floating++;
            }
            counts = new long[Counted.Length];
            for (int i = 0; i < Counted.Length; i++) counts[i] = per[Counted[i]];
            return h;
        }

        public void Dispose() { Rb.Dispose(); Fluid.Dispose(); Clip.Dispose(); Pool.Dispose(); }
    }

    static void Breach(World w, int t)
    {
        if (t == 0)
        {
            w.Basin(-62, -60, -62, 60, -46, 60);
            w.Basin(-60, 8, -18, -26, 44, 18);                                    // the tank
            for (int s = 0; s < 9; s++) w.Raw(-25 + s * 5, -59, -14, -21 + s * 5, 2 - s * 6, 14, Materials.Stone);   // stairs
            w.Raw(26, -59, -12, 46, -57, 12, Materials.Lava);                     // lava pool at the foot
            w.Raw(-59, 9, -17, -27, 34, 17, Materials.Water);
        }
        if (t == 5) w.Box(-26, 9, -4, -26, 16, 4, Materials.Air);                 // the breach
        if (t == 700) w.Box(10, -45, -3, 16, -30, 3, Materials.Lava);             // lava dropped into the flood
    }

    static void Mixed(World w, int t)
    {
        if (t == 0)
        {
            w.Basin(-40, -40, -40, 40, -10, 40);
            w.Raw(-6, -39, -40, -6, -30, 40, Materials.Stone);
            w.Box(-30, 0, -30, -16, 14, -16, Materials.Water);
            w.Box(-28, 20, -28, -18, 28, -18, Materials.Oil);
            w.Box(4, 0, 4, 14, 24, 14, Materials.Sand);
            w.Box(-12, 2, 10, -4, 16, 20, Materials.Honey);
            w.Box(18, 5, -20, 26, 14, -12, Materials.Lava);
            w.Box(17, -30, -21, 27, -26, -11, Materials.Steam);
        }
        if (t == 200) w.Box(16, 4, -22, 28, 10, -10, Materials.Water);
        if (t == 400) w.Box(-29, -39, -29, -15, -36, -15, Materials.Air);          // dig under
    }

    static void Walk(World w, int t)
    {
        if (t == 0)
        {
            w.Fluid.ActiveRadiusVoxels = 40; w.Fluid.SleepRadiusVoxels = FluidActiveRegion.SleepRadiusFor(40);
            w.Fluid.RecentreThresholdVoxels = 8;
            w.Basin(-62, -60, -62, 60, -40, 60);
            for (int i = 0; i < 6; i++) w.Box(-50 + i * 18, -30 + i, -40 + i * 12, -40 + i * 18, -14 + i, -30 + i * 12, (i & 1) == 0 ? Materials.Water : Materials.Sand);
        }
        // There and back: tiles leave the sleep radius and come back, so the directory churns.
        int leg = t % 400;
        int x = leg < 200 ? -60 + leg * 120 / 200 : 60 - (leg - 200) * 120 / 200;
        var c = new int3(x, -20, x / 2);
        w.Fluid.UpdatePlayerPosition(c);
    }

    static void Pour(World w, int t)
    {
        if (t == 0)
        {
            w.Basin(-60, -60, -60, 60, -40, 60);
            w.Raw(-20, -59, -20, 20, -50, 20, Materials.Stone);
        }
        if (t < 400 && t % 4 == 0) w.Box(-3, -6, -3, 3, -6, 3, Materials.Water);
        if (t == 100) w.Box(8, -20, 8, 16, -10, 16, Materials.Sand);
        if (t == 300) w.Box(-16, -30, -16, -8, -24, -8, Materials.Lava);
    }

    /// Nothing ever competes for a cell, so even the racy claim (plain stores, 7.3) cannot differ between runs:
    /// two runs of the SAME code are equal here, and a layout change must be equal too. The other scenes are not:
    /// which of two bidders wins a cell is the GPU's thread order.
    static void Isolated(World w, int t)
    {
        if (t == 0)
        {
            w.Basin(-62, -60, -62, 62, -40, 62);
            for (int z = -56; z <= 56; z += 4) for (int x = -56; x <= 56; x += 4)
                w.Raw(x, -59, z, x + 1, -59 + ((x * 7 + z * 13) & 3), z + 1, Materials.Stone);
        }
        if (t % 60 == 0 && t < 300)
            for (int z = -50; z <= 50; z += 20) for (int x = -50; x <= 50; x += 20)
                w.Set(new int3(x + t / 60, -30 + ((x * 3 + z) & 63), z + t / 60), (((x + z) / 20) & 1) == 0 ? Materials.Water : Materials.Sand);
    }

    /// A breach that comes to rest: 1,000 water voxels into a 14 x 14 basin (196 cells a layer): 5 full layers and 20 over.
    static void Settle(World w, int t)
    {
        if (t == 0)
        {
            w.Basin(-8, -40, -8, 7, -20, 7);
            w.Basin(-6, 0, -6, 5, 14, 5);
            w.Raw(-5, 1, -5, 4, 10, 4, Materials.Water);
        }
        if (t == 5) w.Box(-1, 0, -1, 0, 0, 0, Materials.Air);
    }

    public static void Run()
    {
        string outPath = "Logs/fluid_replay.txt", only = null;
        var a = Environment.GetCommandLineArgs();
        for (int i = 0; i + 1 < a.Length; i++)
        {
            if (a[i] == "-fluidreplayout") outPath = a[i + 1];
            if (a[i] == "-fluidreplayonly") only = a[i + 1];
        }
        var sb = new StringBuilder();
        var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/CoreEngine/Simulation/FluidCA.compute");
        Debug.Log($"[FluidReplay] device {SystemInfo.graphicsDeviceType}, compute {SystemInfo.supportsComputeShaders}");
        s_run = All(sb, cs, only, outPath);
        EditorApplication.update += Step;
    }

    static IEnumerator s_run;
    static readonly Stack<IEnumerator> s_stack = new Stack<IEnumerator>();

    static void Step()
    {
        try
        {
            if (s_stack.Count == 0) s_stack.Push(s_run);
            for (int i = 0; i < 4; i++)
            {
                var top = s_stack.Peek();
                if (top.MoveNext()) { if (top.Current is IEnumerator inner) s_stack.Push(inner); continue; }
                s_stack.Pop();
                if (s_stack.Count == 0) { EditorApplication.update -= Step; EditorApplication.Exit(0); return; }
            }
        }
        catch (Exception e) { Debug.LogException(e); EditorApplication.update -= Step; EditorApplication.Exit(3); }
    }

    static IEnumerator All(StringBuilder sb, ComputeShader cs, string only, string outPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        // name, tile cap (0 = dense), awake-only, ticks, script
        yield return Scene(sb, cs, only, "isolated_awake_cap64", 64, true, 500, Isolated);
        yield return Scene(sb, cs, only, "isolated_dense", 0, true, 500, Isolated);
        yield return Scene(sb, cs, only, "settle_awake_cap64", 64, true, 2000, Settle);
        yield return Scene(sb, cs, only, "settle_mask_cap64", 64, false, 2000, Settle);
        yield return Scene(sb, cs, only, "breach_awake_cap256", 256, true, 1600, Breach);
        yield return Scene(sb, cs, only, "breach_mask_cap256", 256, false, 1000, Breach);
        yield return Scene(sb, cs, only, "mixed_awake_cap128", 128, true, 1200, Mixed);
        yield return Scene(sb, cs, only, "walk_awake_cap128", 128, true, 1200, Walk);
        yield return Scene(sb, cs, only, "walk_mask_cap128", 128, false, 800, Walk);
        yield return Scene(sb, cs, only, "breach_starved_cap10", 10, true, 800, Breach);
        yield return Scene(sb, cs, only, "pour_dense", 0, false, 1000, Pour);
        yield return Scene(sb, cs, only, "pour_awake_cap64", 64, true, 1000, Pour);
        File.WriteAllText(outPath, sb.ToString());
        Debug.Log("[FluidReplay] wrote " + outPath);
    }

    static IEnumerator Scene(StringBuilder sb, ComputeShader cs, string only, string name, int cap, bool awake, int ticks, Action<World, int> script)
    {
        if (only != null && only != name) yield break;
        Debug.Log("[FluidReplay] " + name);
        using (var w = new World(cs, cap, awake))
        {
            sb.AppendLine($"== {name}: {ticks} ticks");
            int lastOps = -1; long opsAt = 0, oldOps = 0;
            for (int t = 0; t < ticks; t++)
            {
                script(w, t);
                if (w.Tiles != null && t % 20 == 0)
                    FluidTileResidency.Refresh(w.Store, w.Tiles, w.Fluid.PlayerVoxel, w.Fluid.ActiveRadiusVoxels, w.Fluid.SleepRadiusVoxels);
                w.Tick();
                if (w.Rb.OpsTotal != opsAt) { opsAt = w.Rb.OpsTotal; lastOps = t; }
                if (t % 50 == 49 || t < 3)
                {
                    ulong h = w.Hash(out long[] c, out int fl, out _);
                    sb.AppendLine($"t{t,5} ops+{w.Rb.OpsTotal - oldOps,7} applied {w.Rb.AppliedVoxelWrites,8} stale {w.Rb.StaleOpsDropped,5} " +
                                  $"hash {h:x16} tiles {w.Tiles?.ResidentTiles ?? -1,3} floating {fl,5}");
                    oldOps = w.Rb.OpsTotal;
                }
                yield return null;
            }
            w.Hash(out long[] counts, out int floating, out int[] layers);
            var line = new StringBuilder("END counts:");
            for (int i = 0; i < counts.Length; i++) line.Append($" {CountedNames[i]} {counts[i]}");
            sb.AppendLine(line + $"; floating {floating}; last tick with an op {lastOps}");
            sb.AppendLine("layers (fluid voxels, y up from " + Lo + "): " + string.Join(",", layers));
            sb.AppendLine($"marks: cells {w.MarkCells} narrow {w.MarkNarrow} broad {w.MarkBroad} both {w.MarkBoth}");
            if (w.Tiles != null)
                sb.AppendLine($"tiles: acquired {w.Tiles.TilesAcquiredTotal} released {w.Tiles.TilesReleasedTotal} peak {w.Tiles.PeakResidentTiles} " +
                              $"displaced {w.Fluid.WakeTilesDisplacedTotal}");
            sb.AppendLine($"#counters (may differ): exhaustions {w.Tiles?.PoolExhaustionsTotal ?? 0} queued {w.Fluid.WakeRequestsQueuedTotal} " +
                          $"coalesced {w.Fluid.WakeCoalescedTotal} rej_region {w.Fluid.WakeRejectedOutOfRegion} rej_full {w.Fluid.WakeRejectedFull}");
            if (FluidGpuSimulation.DebugSlots > 19)   // a shader instrumented for one run (task 270b3's lockstep check)
                sb.AppendLine("#extra debug counters 19+: " + string.Join(" ", w.Extra));
            sb.AppendLine($"#memory: GPU all {w.Fluid.GpuAllocatedBytes()} active set {w.Fluid.GpuActiveSetBytes()} bytes, {w.Fluid.CellCount} cells");
        }
    }
}
