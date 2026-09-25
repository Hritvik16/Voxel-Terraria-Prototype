// Assets/Game/PlaygroundCapture.Bench.cs
//
// THE THREE-WAY COMPARISON HOOK -- VoxelTerraria_compare/docs/REFERENCE_BENCH_SPEC.md.
// Two modes, both inert unless their flag is on the command line:
//
//   -comparescenarios  §3: six static poses (+ calibration pairs), settle 8 s,
//                      measure 10 s, after a 180 s warm-up. -> REFERENCE_<tag>_metrics.tsv
//   -playgroundbench   §4: the side engines' nine-phase scripted workload, driven
//                      through THIS engine's own paths (EditService dig tiers,
//                      §8.5 DestructionReducer, the GPU fluid CA, the chaos
//                      burst, the vents, §3.8 torches).
//                      -> Reference_bench_<UTC>/bench_{summary,frames}.tsv + bench_report.txt
//
// Run with `-worldseed 1337 -sizeclass 0` (Phase4Bootstrapper's bench world:
// its own directory, deltas cleared) and
// `-screen-fullscreen 1 -screen-width 960 -screen-height 540`.
//
// NO ENGINE BEHAVIOUR CHANGES. The seams this uses are all bench-only and
// default off: SunCycle.DirectionOverride, RaymarchFeature.BenchCalibIters,
// Playground.DebugTimeParts. Mapping choices the spec asked to be stated are
// written into every report header (RungMapNote, SkyOccNote, FluidNote).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Mathematics;
using UnityEngine;

public partial class PlaygroundCapture
{
    // Spec §4 phase 03: rung 0 soft/full, 1 hard, 2 near-only/cheaper far away, 3 off.
    // Ours: 0 FULL_PENUMBRA, 1 HALFRES_DISTANT, 2 HARD_ONLY, 3 OFF.
    private static readonly int[] SpecRungToOurs =
    {
        EngineConfig.SHADOW_LEVEL_FULL_PENUMBRA,   // spec 0 soft/full
        EngineConfig.SHADOW_LEVEL_HARD_ONLY,       // spec 1 hard
        EngineConfig.SHADOW_LEVEL_HALFRES_DISTANT, // spec 2 cheaper far away
        EngineConfig.SHADOW_LEVEL_OFF,             // spec 3 off
    };
    private const string RungMapNote =
        "rung map (spec -> ours): 0 soft/full -> 0 FULL_PENUMBRA; 1 hard -> 2 HARD_ONLY; " +
        "2 cheaper-far -> 1 HALFRES_DISTANT (soft near, half-res penumbra far); 3 off -> 3 OFF. " +
        "Default rung everywhere else = spec 1 (hard) = our 2.";
    private const string SkyOccNote =
        "sky occlusion: RaymarchFeature.UseSkyProbeAmbient (§6.5's straight-up sky-visibility " +
        "ray that darkens ambient in caves) -- a genuine on/off toggle here, shipped ON.";
    private const string FluidNote =
        "fluid: this engine's own GPU cellular automaton (tiled, one op-list in flight); " +
        "fluid_ms is its MAIN-THREAD part (tick issue + readback apply), the CA itself runs on " +
        "the GPU. fluid_active = fluid TILES (32^3) resident in the wake radius, i.e. what the CA is " +
        "dispatched over each tick (capped at 1024) -- NOT a count of fluid cells, which this engine " +
        "does not keep on the CPU. fluid_moves = CA ops applied that frame.";

    private static readonly float3 BenchSunStatic = new float3(-0.3536f, 0.7071f, -0.6124f); // Euler(45,30,0)
    private static readonly float3 BenchSunDay    = new float3(0.4920f, 0.8682f, -0.0648f);
    private static readonly float3 BenchSunGolden = new float3(-0.2073f, 0.2828f, -0.9365f);
    private static readonly float3 BenchMoon      = new float3(0.2962f, 0.9397f, -0.1710f);
    private static readonly int2 BenchSp = new int2(1408, 1408);

    private Playground _bpg;
    private Camera _bcam;
    private StreamWriter _bFrames;
    private readonly StringBuilder _bSummary = new StringBuilder();
    private readonly List<float> _bMs = new List<float>(8192), _bEditMs = new List<float>(8192);
    private string _bPhase;
    private float _bPhaseT;
    private long _bEditsInPhase;
    private double _bDigMsThisFrame;

    // =====================================================================
    // Shared setup
    // =====================================================================

    private IEnumerator BenchSetup()
    {
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        QualitySettings.maxQueuedFrames = 1;
        Application.runInBackground = true;
        RaymarchFeature.GateModeOverride = RaymarchFeature.GateResMode.ForcedCustom;
        RaymarchFeature.CustomGateResolution = new Vector2Int(960, 540);
        RaymarchFeature.ShadowQualityLevel = SpecRungToOurs[1];
        RaymarchFeature.UseSkyProbeAmbient = true;
        Playground.DebugHideUi = true;
        Playground.DebugTimeParts = true;
        VoxelEngine.Rendering.LightingDriver.ClockPaused = true;

        while (Phase4Bootstrapper.Store == null) yield return null;
        _bpg = FindAnyObjectByType<Playground>();
        while (_bpg != null && !_bpg.DebugReady) yield return null;
        _bcam = Camera.main;
        // Stream the SPEC's ground in before anything reads it. The Playground
        // spawns wherever its scene says; the world check (and every Ground()
        // below) needs column sp resident. The first smoke run checked before
        // this and read y -1 -- not a different world, an unloaded one.
        BPose(new Vector3(140.80f, 5.70f, 140.80f), 0f, 5f);
        yield return BSettle(5f, 60f);
        for (int i = 0; i < 30; i++) yield return null;
    }

    private string BenchHeader()
    {
        var sb = new StringBuilder();
        int s = BenchSurfaceY(BenchSp.x, BenchSp.y);
        sb.AppendLine($"engine REFERENCE (Voxel Terraria 1 Byte BrickMap)  {(Debug.isDebugBuild ? "DEVELOPMENT" : "RELEASE")}  {SystemInfo.graphicsDeviceName}");
        sb.AppendLine($"args: {string.Join(" ", Environment.GetCommandLineArgs(), 1, Environment.GetCommandLineArgs().Length - 1)}");
        sb.AppendLine($"screen {Screen.width}x{Screen.height} {(Screen.fullScreen ? "FULLSCREEN" : "WINDOWED")}   " +
                      $"RENDER (internal) {RaymarchFeature.LastDispatchResolution.x}x{RaymarchFeature.LastDispatchResolution.y}   " +
                      $"vSync {QualitySettings.vSyncCount}  maxQueuedFrames {QualitySettings.maxQueuedFrames}");
        sb.AppendLine($"world: seed {Phase4Bootstrapper.ActiveSeed} sizeClass {Phase4Bootstrapper.ActiveSizeClass} " +
                      $"(bench world {(Phase4Bootstrapper.BenchWorld ? "YES, own dir, deltas cleared" : "NO -- NOT THE SPEC WORLD")})");
        sb.AppendLine($"WORLD CHECK: surface (highest body-blocking voxel) at column ({BenchSp.x},{BenchSp.y}) = y {s} " +
                      $"-> eye {(s + 1) * 0.1f + 1.6f:F2} m   (side engines: y 40, eye 5.70) " +
                      (s == 40 ? "MATCH" : "*** MISMATCH -- the worlds differ ***"));
        sb.AppendLine(RungMapNote);
        sb.AppendLine(SkyOccNote);
        sb.AppendLine(FluidNote);
        return sb.ToString();
    }

    private static bool BlocksBody(byte m) =>
        m != Materials.Air && !MaterialRules.IsFluidMaterial(m) &&
        !(m >= Materials.Torch && m <= Materials.TorchPurple);

    /// Spec §4: s = the highest voxel in the column that blocks a body.
    private static int BenchSurfaceY(int x, int z)
    {
        var st = Phase4Bootstrapper.Store;
        for (int y = WorldGenConstants.MAX_TERRAIN_HEIGHT + 2; y >= 0; y--)
            if (BlocksBody(st.GetVoxel(new int3(x, y, z)))) return y;
        return -1;
    }

    private static Vector3 Ground(int vx, int vz, float eye)
    {
        int s = BenchSurfaceY(vx, vz);
        return new Vector3((vx + 0.5f) * 0.1f, (s + 1) * 0.1f + eye, (vz + 0.5f) * 0.1f);
    }

    private static int3 GroundAhead(Vector3 eye, float yaw, float d)
    {
        Vector3 p = eye + Quaternion.Euler(0f, yaw, 0f) * new Vector3(0f, 0f, d);
        int x = Mathf.FloorToInt(p.x * 10f), z = Mathf.FloorToInt(p.z * 10f);
        return new int3(x, BenchSurfaceY(x, z), z);
    }

    private void BPose(Vector3 pos, float yaw, float pitch)
    {
        _bcam.transform.SetPositionAndRotation(pos, Quaternion.Euler(pitch, yaw, 0f));
    }

    /// Wait at least `min` s, then until streaming is quiet, at most `max` s.
    private IEnumerator BSettle(float min, float max)
    {
        float t0 = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - t0 < min) yield return null;
        var s = Phase4Bootstrapper.Streamer;
        while (Time.realtimeSinceStartup - t0 < max &&
               s != null && (s.PendingLoads > 0 || s.InFlightLoads > 0)) yield return null;
    }

    private static IEnumerator BWait(float seconds)
    {
        float t0 = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - t0 < seconds) yield return null;
    }

    private string BenchOutDir()
    {
        string d = ArgValue("-shotdir");
        if (string.IsNullOrEmpty(d)) d = Path.Combine(Application.persistentDataPath, "Bench");
        Directory.CreateDirectory(d);
        return d;
    }

    // =====================================================================
    // -comparescenarios (spec §3)
    // =====================================================================

    private struct BenchShot
    {
        public string name, desc;
        public Vector3 pos; public float yaw, pitch;
        public bool orbit; public int calib;
    }

    private IEnumerator CompareScenarios()
    {
        yield return BenchSetup();
        string outDir = BenchOutDir();
        string tag = ArgValue("-tag") ?? "ref";
        SunCycle.DirectionOverride = BenchSunStatic;
        var log = new StringBuilder();
        void E(string s) { log.AppendLine(s); Debug.Log("[comparescenarios] " + s); }

        var g = new Vector3(140.80f, 5.70f, 140.80f);
        BenchShot Calib(int k, char ab, int n) => new BenchShot
            { name = $"C{k}{ab}_calib_{n}", desc = $"content-free calibration kernel, {n} iterations", pos = g, yaw = 0f, pitch = 5f, calib = n };
        var shots = new List<BenchShot>
        {
            Calib(0, 'a', 512), Calib(0, 'b', 1024),
            new BenchShot { name = "01_casual_ground_horizon",  desc = "standing, looking at the horizon", pos = g, yaw = 0f, pitch = 5f },
            new BenchShot { name = "02_casual_ground_downward", desc = "standing, looking down at nearby ground", pos = g, yaw = 45f, pitch = 35f },
            new BenchShot { name = "03_casual_aerial_overview", desc = "34 m up, looking down across the island", pos = g + new Vector3(0f, 34f, 0f), yaw = 0f, pitch = 30f },
            Calib(1, 'a', 512), Calib(1, 'b', 1024),
            new BenchShot { name = "04_stress_lookup_sky",      desc = "standing, looking up at the sky", pos = g, yaw = 0f, pitch = -80f },
            new BenchShot { name = "05_stress_horizon_maxdist", desc = "6 m up, looking along the longest horizon", pos = g + new Vector3(0f, 6f, 0f), yaw = 90f, pitch = 0f },
            new BenchShot { name = "06_stress_motion_streaming", desc = "30 m orbit at 1.2 rad/s, streaming follows", pos = g, yaw = 0f, pitch = 5f, orbit = true },
            Calib(2, 'a', 512), Calib(2, 'b', 1024),
        };

        E(BenchHeader());
        float warm = ArgFloat("-warmup", 180f), settle = ArgFloat("-settle", 8f), dur = ArgFloat("-scendur", 10f);
        int reps = Mathf.Max(1, ArgInt("-reps", 1));
        E($"warm-up {warm:F0} s at g, settle {settle:F0} s, measure {dur:F0} s, {reps} rep(s) (order F,R,R,F...)");
        BPose(g, 0f, 5f);
        yield return BWait(warm);

        var tsv = new StringBuilder();
        tsv.AppendLine("engine\tgen\trep\tslot\torder\tscenario\tmean_ms\tp50_ms\tp90_ms\tp99_ms\tmin_ms\tmax_ms\tfps_mean\tframes\tdescription");
        for (int rep = 0; rep < reps; rep++)
        {
            bool forward = (rep % 4) == 0 || (rep % 4) == 3;
            for (int slot = 0; slot < shots.Count; slot++)
            {
                var sh = forward ? shots[slot] : shots[shots.Count - 1 - slot];
                RaymarchFeature.BenchCalibIters = sh.calib;
                BPose(sh.pos, sh.yaw, sh.pitch);
                float s0 = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - s0 < settle)
                {
                    if (sh.orbit) OrbitStep(g, s0);
                    yield return null;
                }
                var ms = new List<float>(4096);
                float m0 = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - m0 < dur)
                {
                    if (sh.orbit) OrbitStep(g, s0);
                    yield return null;
                    ms.Add(Time.unscaledDeltaTime * 1000f);
                }
                ms.Sort();
                float mean = 0f; foreach (float v in ms) mean += v; mean /= ms.Count;
                float p50 = ms[ms.Count / 2], p90 = ms[(int)(ms.Count * 0.90f)], p99 = ms[(int)(ms.Count * 0.99f)];
                if (rep == 0) yield return BenchPng(Path.Combine(outDir, $"REFERENCE_{tag}_{sh.name}.png"));
                E($"scenario {sh.name}: mean {mean:F2} p50 {p50:F2} p90 {p90:F2} p99 {p99:F2}  ({ms.Count} frames)  " +
                  $"RENDER {RaymarchFeature.LastDispatchResolution.x}x{RaymarchFeature.LastDispatchResolution.y} " +
                  $"screen {Screen.width}x{Screen.height} {(Screen.fullScreen ? "FULLSCREEN" : "WINDOWED")}");
                tsv.AppendLine($"REFERENCE\t{tag}\t{rep}\t{slot}\t{(forward ? "F" : "R")}\t{sh.name}\t{mean:F3}\t{p50:F3}\t{p90:F3}\t" +
                               $"{p99:F3}\t{ms[0]:F3}\t{ms[ms.Count - 1]:F3}\t{1000f / mean:F2}\t{ms.Count}\t{sh.desc}");
            }
        }
        RaymarchFeature.BenchCalibIters = 0;
        SunCycle.DirectionOverride = null;
        File.WriteAllText(Path.Combine(outDir, $"REFERENCE_{tag}_metrics.tsv"), tsv.ToString());
        File.WriteAllText(Path.Combine(outDir, $"REFERENCE_{tag}_log.txt"), log.ToString());
        Application.Quit(0);
    }

    private void OrbitStep(Vector3 g, float s0)
    {
        float a = (Time.realtimeSinceStartup - s0) * 1.2f;
        var p = g + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * 30f;
        _bcam.transform.SetPositionAndRotation(p, Quaternion.Euler(5f, a * 57.2958f + 90f, 0f));
    }

    private static IEnumerator BenchPng(string path)
    {
        yield return new WaitForEndOfFrame();
        Texture2D tex = ScreenCapture.CaptureScreenshotAsTexture();
        try { File.WriteAllBytes(path, tex.EncodeToPNG()); }
        finally { Destroy(tex); }
    }

    // =====================================================================
    // -playgroundbench (spec §4)
    // =====================================================================

    private IEnumerator PlaygroundBench()
    {
        yield return BenchSetup();
        string dir = Path.Combine(BenchOutDir(), $"Reference_bench_{DateTime.UtcNow:yyyyMMdd_HHmmss}");
        Directory.CreateDirectory(dir);
        var report = new StreamWriter(Path.Combine(dir, "bench_report.txt")) { AutoFlush = true };
        void R(string s) { report.WriteLine(s); Debug.Log("[playgroundbench] " + s); }
        _bReport = R;
        _bFrames = new StreamWriter(Path.Combine(dir, "bench_frames.tsv")) { AutoFlush = true };
        _bFrames.WriteLine("phase\tt\tframe_ms\tedit_ms\tfluid_ms\tedits\tedit_chunks\tfluid_active\tfluid_moves\ttorches\t" +
                           "pg_update_ms\tgc_count\theap_mb\t" +
                           "ref_resident_chunks\tref_brick_pool_in_use\tref_brick_pool_mb\tref_fluid_ticks_total\tref_lava_tiles\tref_lights_active");
        R(BenchHeader());
        R("edit_chunks is not tracked per frame by this engine and is written as -1.");
        R("PHASE columns: phase frames seconds mean_ms p50 p95 p99 max edit_ms_mean edit_ms_max edits_total");
        int2 sp = BenchSp;

        // 01 idle
        SunCycle.DirectionOverride = BenchSunDay;
        BPose(Ground(sp.x, sp.y, 1.7f), 0f, 5f);
        yield return BSettle(5f, 40f);
        yield return BWait(3f);
        yield return BMeasure("01_idle_ground", 10f);

        // 02 flythrough, 15 m up, 10 m/s
        BPose(Ground(sp.x, sp.y, 15f), 36.87f, 12f);
        yield return BMeasure("02_flythrough", 15f, () =>
        {
            var p = _bcam.transform.position + new Vector3(0.6f, 0f, 0.8f) * 10f * Time.unscaledDeltaTime;
            _bcam.transform.SetPositionAndRotation(p, Quaternion.Euler(12f, 36.87f, 0f));
        });
        BPose(Ground(sp.x, sp.y, 1.7f), 0f, 5f);
        yield return BSettle(2f, 30f);

        // 03 shadow rungs at golden hour
        SunCycle.DirectionOverride = BenchSunGolden;
        BPose(Ground(sp.x - 20, sp.y - 20, 8f), 60f, 14f);
        yield return BSettle(1f, 10f);
        for (int r = 0; r < 4; r++)
        {
            RaymarchFeature.ShadowQualityLevel = SpecRungToOurs[r];
            for (int i = 0; i < 5; i++) yield return null;
            yield return BMeasure($"03_rung_{r}", 6f);
        }
        RaymarchFeature.ShadowQualityLevel = SpecRungToOurs[1];

        // 04 sky occlusion off / on
        SunCycle.DirectionOverride = BenchSunDay;
        BPose(Ground(sp.x, sp.y, 1.7f), 0f, 5f);
        yield return BSettle(1f, 10f);
        RaymarchFeature.UseSkyProbeAmbient = false;
        for (int i = 0; i < 5; i++) yield return null;
        yield return BMeasure("04a_skyocc_off", 6f);
        RaymarchFeature.UseSkyProbeAmbient = true;
        for (int i = 0; i < 5; i++) yield return null;
        yield return BMeasure("04b_skyocc_on", 6f);

        // 05 held bore dig (EditService tier 2 = "bore", 200 vox/s)
        BPose(Ground(sp.x + 20, sp.y + 20, 1.7f), 45f, 55f);
        R($"  dig tool: {EditService.Tiers[2].Name} {EditService.Tiers[2].VoxelsPerSecond} vox/s r{EditService.Tiers[2].RadiusVoxels}");
        yield return BMeasure("05_dig_bore", 10f, () =>
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            _bpg.DebugDigHeld(2, Time.unscaledDeltaTime);
            _bDigMsThisFrame = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        });

        // 06 three radius-46 bombs, back to back
        var bombEye = Ground(sp.x - 60, sp.y + 40, 6f);
        BPose(bombEye, 20f, 22f);
        yield return BSettle(1f, 10f);
        BBegin("06_bombs_x3");
        for (int b = 0; b < 3; b++)
        {
            int3 c = GroundAhead(bombEye + new Vector3((b - 1) * 3f, 0f, 0f), 20f, 20f);
            _bpg.DebugDetonateAt(c, 46);
            R($"  bomb {b} at {c}");
            do { yield return null; BSample(); } while (_bpg.DebugBombInProgress);
        }
        float tb = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - tb < 2f) { yield return null; BSample(); }
        BEnd(R);
        R($"  bombs: last {_bpg.DebugLastBlast}");

        // 07 chaos pour at the basin
        int3 basin = FindBenchBasin(sp);
        R($"  BASIN voxel {basin}");
        BPose(new Vector3(basin.x * 0.1f - 3.2f - 6f, basin.y * 0.1f + 2.6f + 5f, basin.z * 0.1f - 3.2f - 6f), 45f, 25f);
        yield return BSettle(1f, 10f);
        _bpg.DebugStartChaosBurst();
        yield return BMeasure("07_chaos_pour_30s", 30f);
        R($"  chaos: active fluid tiles {_bpg.DebugActiveFluidTiles}, CA ticks so far {_bpg.DebugFluidTicks}");

        // 08 three vents
        var ventEye = Ground(sp.x + 90, sp.y - 40, 7f);
        BPose(ventEye, 0f, 25f);
        yield return BSettle(1f, 10f);
        int3 vc = GroundAhead(ventEye, 0f, 16f);
        _bpg.DebugOpenVent(vc + new int3(-14, 18, 0), Materials.Water, 60000);
        _bpg.DebugOpenVent(vc + new int3(0, 18, 10), Materials.Sand, 20000);
        _bpg.DebugOpenVent(vc + new int3(14, 18, 0), Materials.Lava, 12000);
        R($"  vents around {vc}: water 60000, sand 20000, lava 12000");
        yield return BMeasure("08_vents_20s", 20f);

        // 09 midnight, 32 torches
        BPose(Ground(sp.x, sp.y, 6f), 30f, 20f);
        yield return BSettle(1f, 10f);
        SunCycle.DirectionOverride = -BenchMoon;           // sun below; the look's moon is -sun = BenchMoon
        int placed = 0;
        for (int gz = -3; gz <= 4 && placed < EngineConfig.MAX_ACTIVE_LIGHTS; gz++)
        for (int gx = -3; gx <= 4 && placed < EngineConfig.MAX_ACTIVE_LIGHTS; gx++)
        {
            int x = sp.x + gx * 25 + 30, z = sp.y + gz * 25 + 60;
            int s = BenchSurfaceY(x, z);
            if (s < 0) continue;
            if (_bpg.DebugEdits.TrySetVoxel(new int3(x, s + 1, z), (byte)(Materials.Torch + placed % 4))) placed++;
        }
        for (int i = 0; i < 3; i++) yield return null;
        yield return BMeasure($"09_night_{placed}_torches", 10f);

        R("");
        R("SUMMARY (phase frames seconds mean_ms p50 p95 p99 max edit_ms_mean edit_ms_max edits_total)");
        R(_bSummary.ToString().TrimEnd());
        File.WriteAllText(Path.Combine(dir, "bench_summary.tsv"),
            "phase\tframes\tseconds\tmean_ms\tp50\tp95\tp99\tmax\tedit_ms_mean\tedit_ms_max\tedits_total\n" + _bSummary);
        R($"END STATE: resident chunks {Phase4Bootstrapper.Store.ResidentCount}, brick pool {Phase4Bootstrapper.Pool.InUse}/{Phase4Bootstrapper.Pool.Capacity}, " +
          $"lights {LightsActive()} active, lava tiles {LavaTiles()}");
        _bFrames.Close(); report.Close();
        SunCycle.DirectionOverride = null;
        Playground.DebugTimeParts = false;
        Application.Quit(0);
    }

    /// Spec §4's basin: columns sp +-220 step 8 (x inner, z outer, from -220);
    /// dry land (surface voxel > sea level + 2, air above); the LOWEST surface.
    private static int3 FindBenchBasin(int2 sp)
    {
        var st = Phase4Bootstrapper.Store;
        int3 best = new int3(sp.x, BenchSurfaceY(sp.x, sp.y), sp.y);
        int bestY = int.MaxValue;
        for (int dz = -220; dz <= 220; dz += 8)
        for (int dx = -220; dx <= 220; dx += 8)
        {
            int x = sp.x + dx, z = sp.y + dz;
            int s = BenchSurfaceY(x, z);
            if (s <= WorldGenConstants.SEA_LEVEL_VOXEL_Y + 2) continue;
            if (st.GetVoxel(new int3(x, s + 1, z)) != Materials.Air) continue;
            if (s < bestY) { bestY = s; best = new int3(x, s, z); }
        }
        return best;
    }

    private int LightsActive()
    {
        var d = FindAnyObjectByType<VoxelEngine.Rendering.LightingDriver>();
        return d != null ? d.Lights.ActiveCount : -1;
    }

    private int LavaTiles()
    {
        var d = FindAnyObjectByType<VoxelEngine.Rendering.LightingDriver>();
        return d != null ? d.Lights.LavaTileCount : -1;
    }

    private void BBegin(string name)
    {
        _bPhase = name; _bPhaseT = Time.realtimeSinceStartup;
        _bMs.Clear(); _bEditMs.Clear(); _bEditsInPhase = 0;
    }

    private void BSample()
    {
        float ms = Time.unscaledDeltaTime * 1000f;
        double editMs = _bpg.DebugEditMs + _bDigMsThisFrame;
        _bDigMsThisFrame = 0;
        _bMs.Add(ms);
        _bEditMs.Add((float)editMs);
        _bEditsInPhase += _bpg.DebugWritesLastFrame;
        var d = FindAnyObjectByType<VoxelEngine.Rendering.LightingDriver>();
        int torches = d != null ? d.Lights.RegisteredCount : 0;
        var pool = Phase4Bootstrapper.Pool;
        _bFrames.WriteLine(
            $"{_bPhase}\t{Time.realtimeSinceStartup - _bPhaseT:F3}\t{ms:F3}\t{editMs:F3}\t{_bpg.DebugFluidMs:F3}\t" +
            $"{_bpg.DebugWritesLastFrame}\t-1\t{_bpg.DebugActiveFluidTiles}\t{_bpg.DebugOpsAppliedLastFrame}\t{torches}\t" +
            $"{_bpg.DebugUpdateMs:F3}\t{GC.CollectionCount(0)}\t{GC.GetTotalMemory(false) / 1048576.0:F1}\t" +
            $"{Phase4Bootstrapper.Store.ResidentCount}\t{pool.InUse}\t{pool.InUse * 512L / 1048576.0:F1}\t" +
            $"{_bpg.DebugFluidTicks}\t{(d != null ? d.Lights.LavaTileCount : -1)}\t{(d != null ? d.Lights.ActiveCount : -1)}");
    }

    private void BEnd(Action<string> R)
    {
        var s = new List<float>(_bMs); s.Sort();
        float Pct(float p) => s.Count == 0 ? 0f : s[Mathf.Clamp((int)(p * (s.Count - 1)), 0, s.Count - 1)];
        float mean = 0f; foreach (float v in s) mean += v; mean /= Mathf.Max(1, s.Count);
        float em = 0f, emMax = 0f; foreach (float v in _bEditMs) { em += v; emMax = Mathf.Max(emMax, v); }
        em /= Mathf.Max(1, _bEditMs.Count);
        float secs = Time.realtimeSinceStartup - _bPhaseT;
        string line = $"{_bPhase}\t{s.Count}\t{secs:F2}\t{mean:F2}\t{Pct(0.5f):F2}\t{Pct(0.95f):F2}\t{Pct(0.99f):F2}\t" +
                      $"{(s.Count > 0 ? s[s.Count - 1] : 0):F2}\t{em:F3}\t{emMax:F2}\t{_bEditsInPhase}";
        _bSummary.AppendLine(line);
        R("PHASE " + line);
    }

    private IEnumerator BMeasure(string name, float seconds, Action perFrame = null)
    {
        BBegin(name);
        float t0 = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - t0 < seconds)
        {
            perFrame?.Invoke();
            yield return null;
            BSample();
        }
        BEnd(_bReport ?? (s => Debug.Log("[playgroundbench] " + s)));
    }

    private Action<string> _bReport;
}
