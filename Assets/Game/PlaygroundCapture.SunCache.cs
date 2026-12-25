// Assets/Game/PlaygroundCapture.SunCache.cs
//
// TASK 256 (AMENDMENT_8_18 step 1 = 247c, capture only): the cached sun shadow's proof inside a cost-split launch
// (run-cost-split.sh, launched with -suncache 1):
//   - CostSunCacheCounters: after every still, a 32-frame window of the build's counters: lines per frame (mean / max),
//     dirty / cur / stale / next lines, budget hits (SunCache, CPU) and steps per line per map (CSSunCacheBuild, GPU).
//   - -suncachedemo 1: after the paths, (a) the NEAR-DAPPLE close-up: forest_eye's eye looking at the floor ~6 m ahead, sun
//     -scdappledeg (default 50) deg, raw stills (no upscaler) + the sun-visibility view, cache ON then OFF; (b) the EDIT demo
//     at forest_eye (the launch's sun): a floor face in view whose sun ray crosses 1-3 solid voxels, all leaves; those voxels
//     cut through EditService; raw stills at frame +0 / +1 / +8 (+ the sun-visibility view at +8) and the dirty-line counts.
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using VoxelEngine.Rendering;
using VoxelEngine.Streaming;

public partial class PlaygroundCapture
{
    private static bool? _costBaseSunCache;

    /// CostApply's task 256 arms: suncache_off, and any arm ending in "_sc0" (= that arm with the cache off). Returns the arm
    /// without the suffix.
    private static string CostSunCacheApply(string arm)
    {
        if (_costBaseSunCache == null) _costBaseSunCache = RaymarchFeature.SunCacheOn;
        bool off = arm == "suncache_off" || arm.EndsWith("_sc0");
        RaymarchFeature.SunCacheOn = !off && _costBaseSunCache.Value;
        return arm.EndsWith("_sc0") ? arm.Substring(0, arm.Length - 4) : arm;
    }

    private IEnumerator CostSunCacheCounters(string arm, string pose)
    {
        var sc = RaymarchFeature.SunCacheCpu;
        if (sc == null) yield break;
        sc.ResetCounters();
        RaymarchFeature.SunCacheResetGpuStats();
        yield return Frames(32);
        uint[] g = RaymarchFeature.SunCacheReadGpuStats();
        L($"  [suncache] {pose} [{arm}] drawn {(RaymarchFeature.SunCacheDrawnLastFrame ? "ON" : "OFF")}: {sc.Summary()}");
        var sb = new System.Text.StringBuilder("  [suncache] build kernel (32 frames): ");
        string[] names = { "N0", "N1", "N2", "N3", "F" };
        for (int k = 0; k < 5; k++)
        {
            uint lines = g[k * 4], steps = g[k * 4 + 1], run = g[k * 4 + 2], buried = g[k * 4 + 3];
            sb.Append($"{names[k]} {lines / 32.0:F0} lines/frame, {(lines > 0 ? (double)steps / lines : 0):F1} steps/line, " +
                      $"{(lines > 0 ? 100.0 * run / lines : 0):F0}% {(k == 4 ? "blocked" : "with a run")}{(k < 4 ? $" ({(lines > 0 ? 100.0 * buried / lines : 0):F0}% buried)" : "")}; ");
        }
        L(sb.ToString());
        var held = new System.Text.StringBuilder("  [suncache] tiles held (cur): ");
        for (int k = 0; k < 5; k++) held.Append($"{names[k]} {sc.HeldTiles(k, sc.maps[k].cur)} ");
        L(held.Append($"| GPU bytes {RaymarchFeature.SunCacheGpuBytes / 1048576.0:F2} MiB").ToString());
        yield return SunCacheDiag(arm, pose);   // -suncachediag 1 (PlaygroundCapture.SunCacheDiag.cs)
    }

    private IEnumerator SunCacheDemo(string stills, Playground pg, Camera cam, UniversalAdditionalCameraData acd, StreamManager sm,
                                     FarField far, ChunkStore store)
    {
        if (ArgInt("-suncachedemo", 0) == 0 || !(_costBaseSunCache ?? RaymarchFeature.SunCacheOn)) yield break;
        bool baseOn = _costBaseSunCache ?? RaymarchFeature.SunCacheOn;
        L("");
        L("== TASK 256 sun cache demo (raw stills: no upscaler, no jitter)");
        Vector3 eye = new Vector3(3366.4f, 532.5f, 4950.0f);
        Phase4Bootstrapper.DebugStreamCentre = eye;
        Playground.DebugSuspendFluidSim = true;
        bool hideUi = Playground.DebugHideUi, mapOn = Minimap.Visible;
        Playground.DebugHideUi = true; Minimap.Visible = false;
        UpscalerSelect.Apply(UpscalerSelect.Kind.None, CostRows, false);
        float launchHours = SunCycle.Hours;

        // (a) near dapples: the floor 4-9 m ahead, sun 45-60 deg
        float dDeg = ArgFloat("-scdappledeg", 50f);
        SunCycle.SetHours(SunCycle.HoursForElevation(dDeg, morning: true));
        cam.transform.position = eye;
        cam.transform.rotation = Quaternion.LookRotation(new Vector3(0f, -3.6f, -6f), Vector3.up);
        yield return NearSettle(far, sm);
        foreach (bool on in new[] { true, false })
        {
            RaymarchFeature.SunCacheOn = on;
            acd.resetHistory = true;
            yield return Frames(45);
            string tag = on ? "on" : "off";
            ScreenCapture.CaptureScreenshot(Path.Combine(stills, $"dapples_{dDeg:F0}deg_{tag}_raw.png")); yield return Frames(2);
            RaymarchFeature.DebugViewOverride = RaymarchFeature.DebugMode.SunVis; RaymarchFeature.UseDebugViewOverride = true;
            yield return Frames(10);
            ScreenCapture.CaptureScreenshot(Path.Combine(stills, $"dapples_{dDeg:F0}deg_{tag}_sunvis.png")); yield return Frames(2);
            RaymarchFeature.UseDebugViewOverride = false;
            L($"  dapples sun {dDeg:F0} deg cache {(on ? "ON" : "OFF")}: drawn {(RaymarchFeature.SunCacheDrawnLastFrame ? "ON" : "OFF")}");
            if (on && CostRayStats) yield return CostRayStatsWindow($"dapples_{dDeg:F0}deg [suncache on]");
            if (on) yield return CostSunCacheCounters("dapples", $"dapples_{dDeg:F0}deg");
        }

        // (b) the edit demo at forest_eye: the dapple sun first (a 16 deg ray crosses whole crowns), then the launch's sun
        RaymarchFeature.SunCacheOn = baseOn;
        cam.transform.position = eye;
        cam.transform.rotation = Quaternion.LookRotation(new Vector3(3366.4f, 529.7f, 4928.0f) - eye, Vector3.up);
        yield return NearSettle(far, sm);
        acd.resetHistory = true;
        yield return Frames(60);
        var edits = pg != null ? pg.DebugEdits : null;
        int3 bestHit = default; int3 bestN = default; List<int3> bestCut = null; float bestScore = float.MaxValue;
        foreach (float hrs in new[] { SunCycle.Hours, launchHours })
        {
            if (bestCut != null) break;
            SunCycle.SetHours(hrs);
            float3 sd = math.normalize(SunCycle.Direction);
            for (int sy = 1; sy <= 24; sy++)
            for (int sx = 1; sx <= 31; sx++)
            {
                Ray r = cam.ViewportPointToRay(new Vector3(sx / 32f, sy / 25f * 0.6f, 0f));
                var h = RaymarchReference.TracerRaycast(r.origin, r.direction, store, 40f);
                if (!h.hit || h.normal.y <= 0) continue;
                var cut = SunBlockers(store, h.voxelCoord + h.normal, sd, 400);
                if (cut == null || cut.Count == 0 || cut.Count > 6) continue;
                float dist = math.distance((float3)h.voxelCoord * 0.1f, (float3)r.origin);
                float score = math.abs(sx - 16) * 0.5f + math.abs(dist - 8f);
                if (score < bestScore) { bestScore = score; bestHit = h.voxelCoord; bestN = h.normal; bestCut = cut; }
            }
        }
        if (bestCut != null) { acd.resetHistory = true; yield return Frames(45); }
        L($"  edit demo sun: {SunCycle.ElevationDegrees:F0} deg");
        if (edits == null || bestCut == null)
        {
            L($"  edit demo: SKIPPED ({(edits == null ? "no EditService" : "no floor face in view whose sun ray crosses 1-6 leaf voxels, at the dapple sun or the launch's")})");
        }
        else
        {
            ScreenCapture.CaptureScreenshot(Path.Combine(stills, "edit_before_raw.png")); yield return Frames(2);
            var sc = RaymarchFeature.SunCacheCpu;
            sc?.ResetCounters();
            int cutN = 0;
            foreach (var v in bestCut) if (edits.TrySetVoxel(v, 0)) cutN++;
            L($"  edit demo: floor face {bestHit} n {bestN} at {math.distance((float3)bestHit * 0.1f, (float3)eye):F1} m; cut {cutN} leaf voxels " +
              $"{string.Join(" ", bestCut)} (the face's only sun blockers within 40 m)");
            foreach (int f in new[] { 0, 1, 8 })
            {
                int wait = f == 0 ? 0 : (f == 1 ? 1 : 7);
                yield return Frames(wait);
                ScreenCapture.CaptureScreenshot(Path.Combine(stills, $"edit_f{f}_raw.png"));
                yield return null;   // the capture lands at the end of this frame
                L($"  edit demo frame +{f}: {(sc != null ? sc.Summary() : "-")}");
            }
            RaymarchFeature.DebugViewOverride = RaymarchFeature.DebugMode.SunVis; RaymarchFeature.UseDebugViewOverride = true;
            yield return Frames(6);
            ScreenCapture.CaptureScreenshot(Path.Combine(stills, "edit_f8_sunvis.png")); yield return Frames(2);
            RaymarchFeature.UseDebugViewOverride = false;
            RaymarchFeature.SunCacheOn = false;
            yield return Frames(10);
            ScreenCapture.CaptureScreenshot(Path.Combine(stills, "edit_after_off_raw.png")); yield return Frames(2);
            RaymarchFeature.SunCacheOn = baseOn;
            L($"  edit demo: dirty lines queued {(sc != null ? sc.dirtyLinesQueued : 0)} for {(sc != null ? sc.dirtyBoxes : 0)} box(es); OFF still after the edit = edit_after_off_raw.png");
        }
        SunCycle.SetHours(launchHours);
        Playground.DebugHideUi = hideUi; Minimap.Visible = mapOn;
        Phase4Bootstrapper.DebugStreamCentre = null;
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(stills), "costsplit.txt"), _log.ToString());
    }

    /// The solid voxels a sun ray from cell `from` crosses within maxCells (CPU store, 0.1 m DDA); null if any is not a leaf.
    private static List<int3> SunBlockers(ChunkStore store, int3 from, float3 s, int maxCells)
    {
        var l = new List<int3>();
        float3 p = (float3)from + 0.5f;
        int3 c = from, st = (int3)math.sign(s);
        float3 inv = new float3(s.x != 0 ? 1f / s.x : 1e30f, s.y != 0 ? 1f / s.y : 1e30f, s.z != 0 ? 1f / s.z : 1e30f);
        float3 tDelta = math.abs(inv);
        float3 tm = new float3(st.x > 0 ? (c.x + 1 - p.x) * inv.x : (c.x - p.x) * inv.x,
                               st.y > 0 ? (c.y + 1 - p.y) * inv.y : (c.y - p.y) * inv.y,
                               st.z > 0 ? (c.z + 1 - p.z) * inv.z : (c.z - p.z) * inv.z);
        for (int i = 0; i < maxCells; i++)
        {
            byte m = store.GetVoxel(c);
            if (m != 0)
            {
                if (!VoxelEngine.Memory.FoliageDensity.IsLeaf(m)) return null;
                l.Add(c);
                if (l.Count > 6) return null;
            }
            if (tm.x < tm.y) { if (tm.x < tm.z) { c.x += st.x; tm.x += tDelta.x; } else { c.z += st.z; tm.z += tDelta.z; } }
            else { if (tm.y < tm.z) { c.y += st.y; tm.y += tDelta.y; } else { c.z += st.z; tm.z += tDelta.z; } }
        }
        return l;
    }
}
