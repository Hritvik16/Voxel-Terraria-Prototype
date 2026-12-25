// Assets/CoreEngine/Tests/SunCacheGpuTests.cs
//
// TASK 256 (AMENDMENT_8_18 step 1 = 247c): the GPU cached sun shadow.
//   - Twin tests: SunCacheGpuTwin (the shader's lookup, line for line, over storage the real SunCache state machine filled
//     through its jobs) against the oracle SunCacheReference.Lookup on task 251's canopy (C4b's scene: 1-voxel gaps, near
//     zone, blend band, N1 / N2 bands), the history reuse of the near legs, an edit's dirty lines, the toroidal keys and the
//     rotation (two periods ahead).
//   - Pins: the shader's constants are the oracle's, the kernels exist, the OFF path is untouched, the C# switches.
using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Unity.Mathematics;
using VoxelEngine.Memory;
using VoxelEngine.Mirror;
using VoxelEngine.Rendering;
using SCR = VoxelEngine.Rendering.SunCacheReference;

public class SunCacheGpuTests
{
    const int SW = 192;

    sealed class Scene : IDisposable
    {
        public readonly BrickDataPool pool;
        public readonly ChunkStore store;
        public readonly SCR.MirrorBox mirror;
        public readonly int3 size;
        public Scene(int3 size)
        {
            this.size = size;
            pool = new BrickDataPool((size.x >> 3) * (size.y >> 3) * (size.z >> 3) + 64);
            store = new ChunkStore(pool, new ChunkHandleAllocator(64));
            int3 ch = (size + 127) >> 7;
            for (int cz = 0; cz < ch.z; cz++) for (int cy = 0; cy < ch.y; cy++) for (int cx = 0; cx < ch.x; cx++)
                store.InsertChunk(new Chunk { coord = new int3(cx, cy, cz), isUniform = true, uniformMaterial = 0 });
            mirror = new SCR.MirrorBox(int3.zero, size);
        }
        public void Set(int3 v, byte m) { store.SetVoxel(v, m); mirror.v[(v.z * size.y + v.y) * size.x + v.x] = m; }
        public void Fill(int3 lo, int3 hi, byte m)
        {
            for (int z = lo.z; z < hi.z; z++) for (int y = lo.y; y < hi.y; y++) for (int x = lo.x; x < hi.x; x++) Set(new int3(x, y, z), m);
        }
        public void Dispose() => pool.Dispose();
    }

    /// Task 251's canopy (SunCacheOracleTests.BuildCanopy): ground to y 32, a 1-voxel leaf slab at y 62 with gap-wide holes.
    static Scene Canopy(int gap, int seed)
    {
        var sc = new Scene(new int3(SW, 80, SW));
        sc.Fill(int3.zero, new int3(SW, 32, SW), Materials.Stone);
        sc.Fill(new int3(4, 62, 4), new int3(188, 63, 188), Materials.Stone);
        var rng = new System.Random(seed);
        for (int z0 = 8; z0 + 8 <= 184; z0 += 8)
        for (int x0 = 8; x0 + 8 <= 184; x0 += 8)
        {
            int x = x0 + rng.Next(8 - gap), z = z0 + rng.Next(8 - gap);
            sc.Fill(new int3(x, 62, z), new int3(x + gap, 63, z + gap), Materials.Air);
        }
        return sc;
    }

    static float3 SunDir(float elevDeg, float azDeg)
    {
        float e = math.radians(elevDeg), a = math.radians(azDeg);
        return new float3(math.cos(e) * math.cos(a), math.sin(e), math.cos(e) * math.sin(a));
    }

    static readonly float3 Cam = new float3(96f, 40f, 96f);   // anchor (0, 0, 0): the oracle's BuildStatic anchor

    /// A SunCache with every map demanding its whole ring, a stopped clock at sun s, built to completion; the twin executed.
    static (SunCache sc, SunCacheGpuTwin gpu) Built(Scene scene, float3 s)
    {
        var sc = new SunCache { demandAll = true, demandAllVox = 64f, lineBudget = 1 << 22 };
        var gpu = new SunCacheGpuTwin(scene.mirror);
        for (int f = 1; f <= 3; f++)
        {
            sc.BeginFrame(f, 12f, h => s, Cam, new float3(0, 0, 1), new float3(1, 0, 0), new float3(0, 1, 0), 1f, 0.6f,
                          int3.zero, scene.size, int3.zero);
            sc.Build();
            gpu.Execute(sc);
        }
        return (sc, gpu);
    }

    static List<(int3 hit, int3 n)> GroundFaces(Scene sc, float3 s, int lo, int hi, int step)
    {
        var l = new List<(int3, int3)>();
        for (int z = lo; z < hi; z += step) for (int x = lo; x < hi; x += step) l.Add((new int3(x, 31, z), new int3(0, 1, 0)));
        return l;
    }

    // =====================================================================
    // Twin vs oracle
    // =====================================================================

    [Test]
    public void Twin_EqualsOracle_Canopy_NearZoneBlendAndBands()
    {
        int faces = 0, mism = 0, dappleRef = 0; double dappleVis = 0;
        float[] dists = { 50f, 112f, 200f, 400f };   // near answer, near/N0 blend, N1, N2
        var lines = new List<string>();
        using (var scene = Canopy(1, 78))
        {
            foreach (float e in new[] { 80f, 60f, 45f })
            for (int a = 0; a < 8; a += 5)
            {
                float3 s = SunDir(e, 30f + 45f * a);
                var (sc, gpu) = Built(scene, s);
                var oracle = new SCR(scene.mirror);
                oracle.BuildStatic(s, int3.zero);
                int m0 = mism;
                foreach (var (hit, n) in GroundFaces(scene, s, 56, 136, 1))
                    foreach (float d in dists)
                    {
                        float vr = oracle.Lookup(scene.store, hit, n, s, d).vis;
                        float vg = gpu.Shadow(hit, n, s, d).vis;
                        faces++;
                        if (math.abs(vr - vg) > 1e-4f) mism++;
                        if (d == 50f)
                        {
                            bool exactLit = !SCR.ExactRay(scene.mirror, (float3)(hit + n) + 0.5f, s, out _);
                            if (exactLit) { dappleRef++; dappleVis += vg; }
                        }
                    }
                lines.Add($"sun {e} az {30 + 45 * a}: mismatches {mism - m0}");
            }
        }
        double strength = dappleRef > 0 ? dappleVis / dappleRef : 0;
        string rep = $"twin vs oracle: {faces} lookups, {mism} differ by > 1e-4 ({100.0 * mism / faces:F3} %); near-zone (5 m) strength on exactly-lit floor faces {100 * strength:F1} % over {dappleRef}\n" + string.Join("\n", lines);
        UnityEngine.Debug.Log("[suncache-twin] " + rep);
        Directory.CreateDirectory("Logs/overnight/256");
        File.WriteAllText("Logs/overnight/256/twin.txt", rep + "\n");
        Assert.LessOrEqual(mism, faces / 1000, rep);
        Assert.GreaterOrEqual(strength, 0.999, "8.18 sec. 1.3a: inside the near zone the exact leg keeps every lit floor face lit (C4b's 100 %)");
    }

    [Test]
    public void Twin_NearLegRecord_ReusedGivesTheSameAnswer_FreshRunsTheLeg()
    {
        using (var scene = Canopy(1, 79))
        {
            float3 s = SunDir(60f, 75f);
            var (sc, gpu) = Built(scene, s);
            int legs = 0;
            foreach (var (hit, n) in GroundFaces(scene, s, 64, 128, 2))
            {
                var a = gpu.Shadow(hit, n, s, 60f);
                if (!a.leg) continue;
                legs++;
                var b = gpu.Shadow(hit, n, s, 60f, histHit: true, histCode: a.histOut);
                Assert.IsTrue(b.fromHist && !b.leg, "a record on file: no leg");
                Assert.AreEqual(a.vis, b.vis, 1e-6f, "the record reproduces the leg's answer");
                var c = gpu.Shadow(hit, n, s, 60f, histHit: true, histCode: a.histOut, fresh: true);
                Assert.IsTrue(c.leg && !c.fromHist, "an edit nearby this frame: every near leg runs");
            }
            Assert.Greater(legs, 100, "the canopy's floor takes legs");
        }
    }

    [Test]
    public void Twin_Edit_SameFrameDirtyLines_MatchOracleAfter()
    {
        using (var scene = Canopy(1, 80))
        {
            float3 s = SunDir(50f, 120f);
            var (sc, gpu) = Built(scene, s);
            SunCache.Active = sc;
            try
            {
                // cut a 3 x 1 x 3 patch of the leaf slab right above the camera's floor
                var cut = new List<int3>();
                for (int dz = 0; dz < 3; dz++) for (int dx = 0; dx < 3; dx++) cut.Add(new int3(90 + dx, 62, 90 + dz));
                foreach (var v in cut) { scene.Set(v, 0); SunCache.NotifyEditedVoxel(v); }
                SunCache.NotifyChunkUploaded(new int3(0, 0, 0));   // the mirror now holds the chunk
                long q0 = sc.dirtyLinesQueued;
                sc.BeginFrame(10, 12f, h => s, Cam, new float3(0, 0, 1), new float3(1, 0, 0), new float3(0, 1, 0), 1f, 0.6f, int3.zero, scene.size, int3.zero);
                sc.Build();
                long dirty = sc.dirtyLinesQueued - q0;
                foreach (var j in sc.Jobs) Assert.IsTrue(((j.x >> 8) & 1u) == 0u, "only dirty rectangles this frame (every tile is held)");
                Assert.IsTrue(sc.nearFresh, "an edit within 25.6 m: the near legs run this frame");
                gpu.Execute(sc);
                var oracle = new SCR(scene.mirror);
                oracle.BuildStatic(s, int3.zero);
                int mism = 0, n = 0;
                foreach (var (hit, nn) in GroundFaces(scene, s, 40, 150, 1))
                {
                    float vr = oracle.Lookup(scene.store, hit, nn, s, 200f).vis;   // N1: the cache's own answer, no leg
                    float vg = gpu.Shadow(hit, nn, s, 200f).vis;
                    n++; if (math.abs(vr - vg) > 1e-4f) mism++;
                }
                UnityEngine.Debug.Log($"[suncache-twin] edit: {cut.Count} voxels, dirty lines {dirty} in {sc.Jobs.Count} jobs, mismatches after {mism}/{n}");
                Assert.Greater(dirty, 0);
                Assert.Less(dirty, 20000, "lines through the box only (8.18 sec. 2.4: ~700 per changed brick)");
                Assert.LessOrEqual(mism, n / 1000);
            }
            finally { SunCache.Active = null; }
        }
    }

    // =====================================================================
    // The state machine
    // =====================================================================

    [Test]
    public void Manager_ToroidalKeys_OneKeyPerStorageTilePerFrame_CpuCopyIsTheGpus()
    {
        using (var scene = new Scene(new int3(128, 64, 128)))
        {
            scene.Fill(int3.zero, new int3(128, 20, 128), Materials.Stone);
            var sc = new SunCache { demandAll = true, demandAllVox = 100f, lineBudget = 1 << 22 };
            var gpu = new SunCacheGpuTwin(scene.mirror);
            float3 s = SunDir(40f, 30f);
            for (int f = 1; f <= 120; f++)
            {
                float3 cam = new float3(64f + f * 12f, 40f, 64f);   // 1.2 m per frame: N0's 32-tile ring turns over many times
                sc.BeginFrame(f, 12f, h => s, cam, new float3(1, 0, 0), new float3(0, 0, -1), new float3(0, 1, 0), 1f, 0.6f, int3.zero, scene.size, int3.zero);
                sc.Build();
                var seen = new HashSet<long>();
                foreach (var j in sc.Jobs)
                {
                    if (((j.x >> 8) & 1u) == 0u) continue;
                    long key = ((long)(j.x & 0xFF) << 16) | (long)SunCache.StorageTile((int)j.y >> 4, (int)j.z >> 4);
                    Assert.IsTrue(seen.Add(key), $"frame {f}: two full tiles in one storage tile of one slice");
                }
                gpu.Execute(sc);
                for (int k = 0; k < SunCache.MAPS; k++)
                for (int i = 0; i < SunCache.SLOTS; i++)
                {
                    var sl = sc.maps[k].ring[i];
                    bool live = i == sc.maps[k].cur || i == sc.maps[k].next || i == sc.maps[k].prev;
                    if (!live) continue;
                    CollectionAssert.AreEqual(sl.key, gpu.keys[k * 3 + i], $"frame {f} map {k} slot {i}: the CPU's key copy is the GPU's");
                }
            }
        }
    }

    [Test]
    public void Manager_Rotation_EveryPeriod_NewSlotTwoPeriodsAhead_JumpResets()
    {
        var sc = new SunCache { demandAll = true, lineBudget = 1 << 22 };
        float hours = 9f, rate = 0.0005f;   // hours per frame
        Func<float, float3> dirAt = SunCycle.DirectionAt;
        long rot0 = 0;
        for (int f = 1; f <= 200; f++)
        {
            sc.BeginFrame(f, hours, dirAt, Cam, new float3(0, 0, 1), new float3(1, 0, 0), new float3(0, 1, 0), 1f, 0.6f, int3.zero, new int3(192, 80, 192), int3.zero);
            if (f == 1) rot0 = sc.rotations;
            if (f > 40 && sc.maps[0].swapFrame == f)
            {
                var nx = sc.maps[0].ring[sc.maps[0].next];
                float3 want = math.normalize(dirAt(hours + rate * 2f * SunCache.Period(0)));
                Assert.Greater(math.dot(nx.s, want), math.cos(2e-3f), $"frame {f}: next is built with the sun two periods ahead (task 249)");
            }
            hours += rate;
        }
        long rot = sc.rotations - rot0;
        Assert.Greater(rot, 0);
        long resets = sc.resets;
        sc.BeginFrame(201, hours + 3f, dirAt, Cam, new float3(0, 0, 1), new float3(1, 0, 0), new float3(0, 1, 0), 1f, 0.6f, int3.zero, new int3(192, 80, 192), int3.zero);
        Assert.AreEqual(resets + SunCache.MAPS, sc.resets, "a clock jump resets every map (8.18 sec. 2.5)");
        Assert.AreEqual(-1, sc.maps[0].prev);
    }

    /// Task 256: with the clock stopped there is no rotation, so F (which marches the shells, streamed in after an arrival)
    /// must still refresh on its period (8.18 sec. 2.4); the N maps read the mirror and do not.
    [Test]
    public void Manager_StoppedClock_FRefreshesOnItsPeriod_NMapsDoNot()
    {
        var sc = new SunCache { demandAll = true, lineBudget = 1 << 22 };
        Func<float, float3> dirAt = h => SunDir(40f, 30f);
        long staleAt = -1;
        for (int f = 1; f <= 2 * SunCache.PERIOD_F + 2; f++)
        {
            sc.BeginFrame(f, 12f, dirAt, Cam, new float3(0, 0, 1), new float3(1, 0, 0), new float3(0, 1, 0), 1f, 0.6f, int3.zero, new int3(192, 80, 192), int3.zero);
            sc.Build();
            if (f == 2) Assert.AreEqual(0, sc.linesStale, "nothing stale right after the start-up build");
            if (staleAt < 0 && sc.linesStale > 0) staleAt = f;
        }
        Assert.AreEqual(0, sc.rotations, "a stopped clock never rotates");
        Assert.Greater(staleAt, 1, "F was rebuilt with the clock stopped");
        Assert.LessOrEqual(staleAt, SunCache.PERIOD_F + 1, "within one F period");
        for (int k = 0; k < 4; k++)
            foreach (bool st in sc.maps[k].ring[sc.maps[k].cur].stale) Assert.IsFalse(st, $"N{k} is never marked stale by the F refresh");
        Assert.AreEqual(sc.linesStale % SunCache.TILE_LINES, 0);
    }

    [Test]
    public void Manager_NightIdles_BudgetHoldsAndFallsBack()
    {
        var sc = new SunCache { demandAll = true, lineBudget = 4096 };
        sc.BeginFrame(1, 12f, h => SunDir(40f, 0f), Cam, new float3(0, 0, 1), new float3(1, 0, 0), new float3(0, 1, 0), 1f, 0.6f, int3.zero, new int3(192, 80, 192), int3.zero);
        sc.Build();
        int lines = 0; foreach (var j in sc.Jobs) lines += (int)((j.w & 0xFF) * ((j.w >> 8) & 0xFF));
        Assert.LessOrEqual(lines, 4096, "the line budget");
        Assert.Greater(sc.budgetHits, 0);
        Assert.AreEqual(3, (int)(sc.Jobs[0].x & 0xFF) / 3, "N3 first: the fallback map");
        sc.BeginFrame(2, 0f, h => SunDir(-10f, 0f), Cam, new float3(0, 0, 1), new float3(1, 0, 0), new float3(0, 1, 0), 1f, 0.6f, int3.zero, new int3(192, 80, 192), int3.zero);
        sc.Build();
        Assert.AreEqual(0, sc.Jobs.Count, "night: no build (8.18 sec. 2.6)");
    }

    // =====================================================================
    // Pins
    // =====================================================================

    static string Shader() => File.ReadAllText("Assets/CoreEngine/Rendering/Raymarch.compute");

    [Test]
    public void Shader_ConstantsAreTheOracles()
    {
        string src = Shader();
        StringAssert.Contains($"#define SC_DEPTH_BASE {SCR.DEPTH_BASE_VOX:0.0}", src);
        StringAssert.Contains($"#define SC_DEPTH_INV (1.0 / {SCR.DEPTH_UNIT}.0)", src);
        StringAssert.Contains($"#define SC_EPS {SCR.EPS_VOX}", src);
        StringAssert.Contains($"#define SC_CONTACT {SCR.CONTACT_CELLS}.0", src);
        StringAssert.Contains($"#define SC_LINE_OFFSET {SCR.LINE_OFFSET_VOX}", src);
        StringAssert.Contains($"#define SC_CLEAR 0x{SCR.CLEAR:X8}u", src);
        StringAssert.Contains($"#define SC_NEAR_ZONE {SCR.NEAR_ZONE_VOX:0.0}", src);
        StringAssert.Contains($"#define SC_NEAR_BLEND_START {SCR.NEAR_ZONE_VOX * (1f - SCR.NEAR_BLEND):0.0}", src);
        StringAssert.Contains($"#define SC_NEAR_LEG_CAP {SCR.NEAR_LEG_CAP}.0", src);
        StringAssert.Contains($"#define SC_NEAR_SLACK {SCR.NEAR_LEG_SLACK_VOX:0.0}", src);
        StringAssert.Contains($"#define SC_BLEND_BAND {SCR.BLEND_BAND}", src);
        StringAssert.Contains($"#define RS_SC {RayStatsReport.SC}u", src);
        StringAssert.Contains("float cap = 16.0 * _SunCacheSlotS[g].w;", src, "RUN_CAP = 16 texels of the map");
        Assert.AreEqual(16, SCR.RUN_CAP);
        StringAssert.Contains("int ScPickMap(float distVox) { return distVox < 128.0 ? 0 : (distVox < 256.0 ? 1 : (distVox < 512.0 ? 2 : 3)); }", src);
        CollectionAssert.AreEqual(new[] { 128f, 256f, 512f, 1024f }, SCR.MAP_OUTER_VOX);
        StringAssert.Contains("return (((uint)tu & 0x7FFFu) << 16) | ((uint)tv & 0xFFFFu);", src, "SunCache.TileKey");
        Assert.AreEqual(SunCache.TileKey(-3, 5), ((uint)(-3 & 0x7FFF) << 16) | 5u);
    }

    /// Task 256's first launch: steep lines enter the window box through its CEILING-clipped top, and at world y ~9,088
    /// the entry nudge (1e-4 of t) is below float32 resolution, so floor() lands ON the ceiling row; clamped only to the
    /// unclipped window, the build loop's band test ended the line at once (0 steps, stored CLEAR = lit). The entry cell
    /// must be clamped to the same clipped box ScBoxSpan uses (SunCacheReference clamps to its box).
    [Test]
    public void Shader_LineEntryClampedToTheClippedBox()
    {
        // the precision edge itself (walk_near at noon: camera y 8,243, ceiling 9,088, sun y 0.9766)
        float oy = 8243f, dy = -0.9766445f, ceiling = 9088f;
        float t0 = (ceiling - oy) / dy;
        float y = oy + dy * (t0 + 1e-4f);
        Assert.AreEqual(ceiling, math.floor(y), "float32: the nudged entry floors onto the ceiling row");
        string src = Shader();
        StringAssert.Contains("int3 cHi = int3(hi.x, min(hi.y, _ContentCeilingVoxelY), hi.z);", src);
        StringAssert.Contains("int3 cLo = int3(lo.x, max(lo.y, _ContentFloorVoxelY), lo.z);", src);
        StringAssert.Contains("int3 voxel = clamp(int3(floor(O + d * (t0 + 1e-4))), cLo, cHi - 1);", src);
    }

    [Test]
    public void Shader_KernelsAndTheOffPathUntouched()
    {
        string src = Shader();
        StringAssert.Contains("#pragma kernel CSSunCacheBuild VE_FAR_SHADE VE_SUNCACHE_BUILD", src);
        StringAssert.Contains("#pragma kernel CSSunCacheClear VE_SUNCACHE_BUILD", src);
        StringAssert.Contains("#define SUN_CACHE_ON (_SunCache != 0)", src);
        StringAssert.Contains("bool traceMine = !SUN_CACHE_ON && needsShadowRay && !histHit && (!reuse || isQuadLead);", src,
                              "OFF: today's trace condition exactly (SUN_CACHE_ON folds to false)");
        StringAssert.Contains("float mineVis = (histHit && !SUN_CACHE_ON) ? histVis : sh.sunVis;", src);
        StringAssert.Contains("if (needsShadowRay && !SUN_CACHE_ON) { tr.v = asuint(sunVis); tr.a = ShadowOriginKey(voxel + normal); }", src);
        StringAssert.Contains("if (gSunDistCap > 0.0) maxDist = min(maxDist, gSunDistCap);", src);
        // the cap is set around the cache path's one ray and cleared right after it
        int set = src.IndexOf("gSunDistCap = SC_CONTACT + (runLeg ? min(need, SC_NEAR_LEG_CAP) : 0.0);");
        int ray = src.IndexOf("ShadowHit sh = TraceShadowRay(voxel, normal, _SunDir,", set);
        int clr = src.IndexOf("gSunDistCap = 0.0;", ray);
        Assert.IsTrue(set > 0 && ray > set && clr > ray && clr - ray < 300);
        StringAssert.Contains("if (blocked && sh.hitT < SC_CONTACT) { sh.sunVis = 0.0; o.sh = sh; return o; }", src, "the contact ray is exact");
        StringAssert.Contains("if (leg == 1 && SUN_CACHE_ON)", src, "the sky fill's bounce leg");
        StringAssert.Contains("if (SUN_CACHE_ON && needsShadowRay && shellAtHit == 0)", src, "shell-hit faces keep task 80's ray (step 2)");
        StringAssert.Contains("if (full && lane == 0u) _SunCacheKeysW[", src);
    }

    [Test]
    public void Feature_DefaultsOff_HistoryOnlyWithReuse4_ForcesInlineSun()
    {
        string cs = File.ReadAllText("Assets/CoreEngine/Rendering/RaymarchFeature.SunCache.cs");
        StringAssert.Contains("public static bool SunCacheOn = ReadIntArg(\"-suncache\", 0) != 0;", cs);
        StringAssert.Contains("public static bool SunCacheNear = ReadIntArg(\"-suncachenear\", 1) != 0;", cs);
        StringAssert.Contains("public static int SunCacheNearReuse = ReadIntArg(\"-suncachenearreuse\", 4) == 1 ? 1 : 4;", cs);
        StringAssert.Contains("public static bool SunCacheHistoryNeeded => SunCacheOn && SunCacheNear && SunCacheNearReuse == 4;", cs);
        string f = File.ReadAllText("Assets/CoreEngine/Rendering/RaymarchFeature.cs");
        StringAssert.Contains("bool tsWanted = SunCacheOn ? SunCacheHistoryNeeded : TemporalShadows;", f);
        StringAssert.Contains("if (tsWanted || (!SunCacheOn && ValidSunRes(SunRes) > 1))", f);
        StringAssert.Contains("if (ValidSunRes(SunRes) > 1 && !SunCacheOn && passData.primaryFarShade", f);
        StringAssert.Contains("bool diet2Sun = diet2 && !diet2Roof && !SunCacheOn &&", f);
        StringAssert.Contains("SunCacheDispatch(cmd, data);", f);
        Assert.AreEqual(RayStatsReport.SC + 8, RayStatsReport.R3);   // task 262: R3's 8 words follow the sun cache's
        Assert.AreEqual(RayStatsReport.R3 + RayStatsReport.R3_WORDS, RayStatsReport.LEN);
        string tc = File.ReadAllText("Assets/CoreEngine/Mirror/TerrainClipmap.cs");
        StringAssert.Contains("VoxelEngine.Rendering.SunCache.NotifyChunkUploaded(chunkCoord);", tc);
        string es = File.ReadAllText("Assets/CoreEngine/Gameplay/EditService.cs");
        Assert.AreEqual(2, es.Split(new[] { "VoxelEngine.Rendering.SunCache.NotifyEditedVoxel(" }, StringSplitOptions.None).Length - 1, "both write paths");
    }

    // =====================================================================
    // Task 270b6 (from agy/improvements wave 5): live slots and fluid boxes
    // =====================================================================

    static readonly float3 Fwd = new float3(0, 0, 1), Rt = new float3(1, 0, 0), Upv = new float3(0, 1, 0);

    static void Frame(SunCache sc, SunCacheGpuTwin gpu, Scene scene, int f, float hours, float3 s)
    {
        sc.BeginFrame(f, hours, h => s, Cam, Fwd, Rt, Upv, 1f, 0.6f, int3.zero, scene.size, int3.zero);
        sc.Build();
        gpu.Execute(sc);
    }

    /// Texels of slot (k, idx) in the box's texel rect, in tiles the slot holds, whose twin word (what the shader reads)
    /// differs from a line built now from the scene's mirror. checkedN = texels compared.
    static int StaleTexels(SunCache sc, SunCacheGpuTwin gpu, Scene scene, SCR oracle, SCR.Slot rs, int k, int idx, int3 lo, int3 hi, out int checkedN)
    {
        var sl = sc.maps[k].ring[idx];
        rs.s = sl.s; rs.U = sl.U; rs.V = sl.V; rs.anchor = sl.anchor;
        int4 r = SunCache.BoxTexels(sl, k, lo, hi);
        int g = k * SunCache.SLOTS + idx, bad = 0;
        checkedN = 0;
        for (int gv = r.y; gv <= r.w; gv++)
        for (int gu = r.x; gu <= r.z; gu++)
        {
            if (!sl.Holds(gu >> 4, gv >> 4)) continue;
            checkedN++;
            if (gpu.tex[g][((gv & 511) << 9) | (gu & 511)] != oracle.BuildLine(rs, k, gu, gv, out _)) bad++;
        }
        return bad;
    }

    /// Cuts the leaf slab over [lo, hi) (y 62) through the edit hook, then the mirror upload.
    static void CutSlab(SunCache sc, Scene scene, int3 lo, int3 hi)
    {
        SunCache.Active = sc;
        try
        {
            for (int z = lo.z; z < hi.z; z++) for (int x = lo.x; x < hi.x; x++) { var v = new int3(x, 62, z); scene.Set(v, 0); SunCache.NotifyEditedVoxel(v); }
            SunCache.NotifyChunkUploaded(int3.zero);
        }
        finally { SunCache.Active = null; }
    }

    /// Task 270b6's fix to agy/improvements wave 5: Gemini's LiveSlots skipped `next` while the sun clock was paused. An edit
    /// made during the pause then never reached next, and the first rotation after the clock resumed swapped that slot in
    /// as cur with the pre-edit lines (a stale shadow). Fails on Gemini's version (the cur check), passes with next kept live.
    [Test]
    public void Manager_PausedClock_EditStillReachesNext_RotatedInCurIsNotStale()
    {
        using (var scene = Canopy(1, 80))
        {
            float3 s = SunDir(50f, 120f);
            var sc = new SunCache { demandAll = true, demandAllVox = 64f, lineBudget = 1 << 22 };
            var gpu = new SunCacheGpuTwin(scene.mirror);
            var oracle = new SCR(scene.mirror);
            var rs = new SCR.Slot();
            float hours = 12f, rate = 0.0005f;
            int f = 1;
            // the clock runs: every map rotates and fills next; stop mid-period of every map (184 = 11.5 x 16, 5.75 x 32, 2.9 x 64)
            for (; f <= 185; f++, hours += rate) Frame(sc, gpu, scene, f, hours, s);
            hours += 0.02f;   // a step >= 0.01 h: _hoursPerFrame drops to 0 at once (the clock is paused); 0.3 deg, no reset
            long rot = sc.rotations, resets = sc.resets;
            var nextAtPause = new int[4];
            for (int k = 0; k < 4; k++) nextAtPause[k] = sc.maps[k].next;
            for (int i = 0; i < 2 * SunCache.PERIOD_F; i++) Frame(sc, gpu, scene, f++, hours, s);
            Assert.AreEqual(rot, sc.rotations, "paused: no rotation");
            Assert.AreEqual(resets, sc.resets, "paused: no reset");

            int3 lo = new int3(90, 62, 90), hi = new int3(93, 63, 93);
            CutSlab(sc, scene, lo, hi);
            Frame(sc, gpu, scene, f++, hours, s);   // still paused: the edit's frame
            int heldNext = 0;
            for (int k = 0; k < 4; k++) { StaleTexels(sc, gpu, scene, oracle, rs, k, sc.maps[k].next, lo, hi, out int n); heldNext += n; }
            Assert.Greater(heldNext, 0, "next holds tiles over the edit (else the case proves nothing)");

            hours += rate;   // resume: the first moving frame rotates every map (the pause outlasted every period)
            Frame(sc, gpu, scene, f++, hours, s);
            Assert.AreEqual(rot + SunCache.MAPS, sc.rotations, "the clock resumed: one rotation per map");
            int bad = 0, checkedN = 0;
            var sb = new System.Text.StringBuilder();
            for (int k = 0; k < 4; k++)
            {
                Assert.AreEqual(nextAtPause[k], sc.maps[k].cur, $"map {k}: the paused next is cur now");
                int b = StaleTexels(sc, gpu, scene, oracle, rs, k, sc.maps[k].cur, lo, hi, out int n);
                bad += b; checkedN += n;
                sb.Append($" N{k} {b}/{n}");
            }
            UnityEngine.Debug.Log($"[suncache-270b6] paused edit -> rotated cur, stale texels over the edit:{sb}");
            Assert.Greater(checkedN, 0);
            Assert.AreEqual(0, bad, $"the rotated-in cur shows the pre-edit shadow:{sb}");
        }
    }

    /// prev is live (edits reach it) while its crossfade weight is above 0, with the clock running backwards too; once
    /// Alpha reaches 1 (only possible with the clock paused) it is skipped, never sampled, and recycled by the next rotation.
    [Test]
    public void Manager_Prev_LiveWhileWeighted_ClockBackwards_DeadPrevNeverSampledAgain()
    {
        using (var scene = Canopy(1, 80))
        {
            float3 s = SunDir(50f, 120f);
            var sc = new SunCache { demandAll = true, demandAllVox = 64f, lineBudget = 1 << 22 };
            var gpu = new SunCacheGpuTwin(scene.mirror);
            var oracle = new SCR(scene.mirror);
            var rs = new SCR.Slot();
            float hours = 14f, rate = -0.0005f;   // the clock runs BACKWARDS
            int f = 1;
            for (; f <= 140; f++, hours += rate) Frame(sc, gpu, scene, f, hours, s);
            Assert.GreaterOrEqual(sc.maps[0].prev, 0, "the backwards clock rotates too");

            // 1. while prev is weighted (Alpha < 1), an edit reaches it
            int k0 = 0;
            Assert.Less(sc.Alpha(k0), 1f);
            int3 lo = new int3(90, 62, 90), hi = new int3(93, 63, 93);
            CutSlab(sc, scene, lo, hi);
            Frame(sc, gpu, scene, f++, hours, s); hours += rate;
            Assert.Less(sc.Alpha(k0), 1f);
            Assert.AreEqual(3, sc.LiveSlots(k0, out _, out _, out _));
            int bad = StaleTexels(sc, gpu, scene, oracle, rs, k0, sc.maps[k0].prev, lo, hi, out int n);
            Assert.Greater(n, 0, "prev holds tiles over the edit");
            Assert.AreEqual(0, bad, "a weighted prev is kept exact");

            // 2. pause for more than a period: Alpha reaches 1, prev has no weight and takes no work
            hours += 0.02f;
            for (int i = 0; i < 2 * SunCache.PERIOD_F; i++) Frame(sc, gpu, scene, f++, hours, s);
            int deadPrev = sc.maps[k0].prev;
            Assert.GreaterOrEqual(sc.Alpha(k0), 1f);
            Assert.GreaterOrEqual(gpu.Sel[k0].z, 1f, "the shader's crossfade weight of prev is 0");
            Assert.AreEqual(2, sc.LiveSlots(k0, out int a0, out int a1, out int a2), "cur and next (paused) are live, prev is not");
            Assert.AreEqual(sc.maps[k0].cur, a0); Assert.AreEqual(sc.maps[k0].next, a1); Assert.AreEqual(-1, a2);
            int3 lo2 = new int3(100, 62, 100), hi2 = new int3(103, 63, 103);
            CutSlab(sc, scene, lo2, hi2);
            sc.BeginFrame(f, hours, h => s, Cam, Fwd, Rt, Upv, 1f, 0.6f, int3.zero, scene.size, int3.zero);
            sc.Build();
            foreach (var j in sc.Jobs) Assert.AreNotEqual(k0 * SunCache.SLOTS + deadPrev, (int)(j.x & 0xFFu), "no work for a prev with no weight");
            gpu.Execute(sc); f++;

            // 3. resume (backwards): the rotation recycles the dead prev before anything could sample it again
            hours += rate;
            Frame(sc, gpu, scene, f, hours, s);
            Assert.AreEqual(deadPrev, sc.maps[k0].next, "the dead prev is the new next");
            Assert.AreEqual(f, sc.maps[k0].ring[deadPrev].created, "re-made this frame (NewSlot)");
            Assert.AreNotEqual(deadPrev, sc.maps[k0].prev);
        }
    }

    /// Task 270b6 (from agy/improvements wave 5): fluid writes reach the cache as one box per chunk (NotifyEditedBox): exact
    /// dirty lines instead of the whole chunk going stale, without switching the near history off (not fresh). A box whose
    /// N0 rect exceeds DIRTY_LINE_CAP marks its tiles stale instead.
    [Test]
    public void FluidBox_ExactDirtyLines_NotFresh_BigBoxFallsBackToStale()
    {
        using (var scene = Canopy(1, 80))
        {
            float3 s = SunDir(50f, 120f);
            var (sc, gpu) = Built(scene, s);
            var oracle = new SCR(scene.mirror);
            var rs = new SCR.Slot();
            int3 lo = new int3(90, 62, 90), hi = new int3(93, 63, 93);
            SunCache.Active = sc;
            try
            {
                for (int z = lo.z; z < hi.z; z++) for (int x = lo.x; x < hi.x; x++) scene.Set(new int3(x, 62, z), 0);   // the water left: the slab opens
                SunCache.NotifyEditedBox(int3.zero, lo, hi);
                SunCache.NotifyChunkUploaded(int3.zero);
            }
            finally { SunCache.Active = null; }
            long stale0 = sc.staleChunks;
            sc.BeginFrame(10, 12f, h => s, Cam, Fwd, Rt, Upv, 1f, 0.6f, int3.zero, scene.size, int3.zero);
            sc.Build();
            Assert.AreEqual(stale0, sc.staleChunks, "the upload is the box's, not a stale chunk");
            Assert.AreEqual(1, sc.fluidBoxes);
            Assert.AreEqual(0, sc.fluidBoxesStale);
            Assert.IsFalse(sc.nearFresh, "a fluid box does not switch the near history off");
            Assert.Greater(sc.Jobs.Count, 0);
            foreach (var j in sc.Jobs) Assert.IsTrue(((j.x >> 8) & 1u) == 0u, "only dirty rectangles");
            gpu.Execute(sc);
            int bad = 0, checkedN = 0;
            for (int k = 0; k < 4; k++) { bad += StaleTexels(sc, gpu, scene, oracle, rs, k, sc.maps[k].cur, lo, hi, out int n); checkedN += n; }
            Assert.Greater(checkedN, 0);
            Assert.AreEqual(0, bad, "same frame, exact");

            // a box over the cap (a flood across the chunk): its held tiles go stale, no dirty lines
            SunCache.Active = sc;
            try { SunCache.NotifyEditedBox(int3.zero, new int3(0, 40, 0), new int3(128, 70, 128)); SunCache.NotifyChunkUploaded(int3.zero); }
            finally { SunCache.Active = null; }
            long dirty0 = sc.linesDirty;
            sc.lineBudget = 0;   // nothing rebuilds this frame: the marks stay visible
            sc.BeginFrame(11, 12f, h => s, Cam, Fwd, Rt, Upv, 1f, 0.6f, int3.zero, scene.size, int3.zero);
            sc.Build();
            Assert.AreEqual(1, sc.fluidBoxesStale);
            Assert.AreEqual(dirty0, sc.linesDirty, "no dirty lines for a box over the cap");
            int staleTiles = 0;
            foreach (bool st in sc.maps[0].ring[sc.maps[0].cur].stale) if (st) staleTiles++;
            Assert.Greater(staleTiles, 0, "its held tiles are stale (rebuilt at low priority inside the budget)");
        }
    }

    [Test]
    public void LiveSlots_ZeroAlloc()
    {
        var sc = new SunCache { demandAll = true, demandAllVox = 64f, lineBudget = 1 << 22 };
        sc.BeginFrame(1, 12f, h => SunDir(40f, 30f), Cam, Fwd, Rt, Upv, 1f, 0.6f, int3.zero, new int3(192, 80, 192), int3.zero);
        int sink = 0;
        for (int i = 0; i < 64; i++) sink += sc.LiveSlots(i % SunCache.MAPS, out _, out _, out _);
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) sink += sc.LiveSlots(i % SunCache.MAPS, out _, out _, out _);
        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - a0, "LiveSlots allocates nothing");
        Assert.Greater(sink, 0);
    }
}
