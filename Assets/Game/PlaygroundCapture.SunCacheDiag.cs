// ==========================================
// Assets/Game/PlaygroundCapture.SunCacheDiag.cs
//
// TASK 256, capture only: -suncachediag 1 (with -suncache 1). After each cache-ON still's counter window:
//   (a) COLD REBUILD window: SunCache.forceReset, 32 frames -> lines / frame (mean, max), budget hits, and the build
//       kernel's steps per line and "% with a run" per map (the reset build: an upper bound of the build burst).
//   (b) CLOCK window: the sun stepped by hand at play's 20-minute day at 30 fps (0.000667 h / frame) for 128 frames ->
//       the steady build (rotations, next-slot slices) per frame; the clock is put back after.
//   (c) WORD CHECK: the cache texture read back (15 MiB, capture only) and N0 / N1 lines round the camera rebuilt on the
//       CPU from the ChunkStore over the same window box (SunCacheReference.BuildLine's rules): agree / GPU clear but CPU
//       run / GPU run but CPU clear / entries apart.
//   (d) LOOKUP CHECK: faces in view (a 24 x 14 ray grid, <= 60 m), the twin's lookup (SunCacheGpuTwin.SampleCascade) over
//       the READ-BACK words and keys, against an exact CPU sun ray from the face through the window box: leaks (truth
//       blocked past the contact length, cache lit) and false shadows.
// ==========================================
using System.Collections;
using System.Text;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VoxelEngine.Rendering;
using SCR = VoxelEngine.Rendering.SunCacheReference;

public partial class PlaygroundCapture
{
    private IEnumerator SunCacheDiag(string arm, string pose)
    {
        var sc = RaymarchFeature.SunCacheCpu;
        if (ArgInt("-suncachediag", 0) == 0 || sc == null || !RaymarchFeature.SunCacheDrawnLastFrame) yield break;
        string[] names = { "N0", "N1", "N2", "N3", "F" };

        // (c) + (d) first, on the settled cache
        var texRT = RaymarchFeature.SunCacheTexRT; var keysRT = RaymarchFeature.SunCacheKeysRT;
        var store = Phase4Bootstrapper.Store; var clip = Phase4Bootstrapper.Clipmap;
        Camera cam = Camera.main;
        if (texRT != null && keysRT != null && store != null && clip != null && cam != null)
        {
            var twin = new SunCacheGpuTwin(new SCR.MirrorBox(int3.zero, new int3(1, 1, 1)));
            sc.FillUniforms(twin.S, twin.U, twin.V, twin.A, twin.Sel);
            var rq = AsyncGPUReadback.Request(texRT, 0, 0, 512, 0, 512, 0, SunCache.SLICES, null);
            var rk = AsyncGPUReadback.Request(keysRT, 0, 0, 32, 0, 32, 0, SunCache.SLICES, null);
            while (!rq.done || !rk.done) yield return null;
            if (rq.hasError || rk.hasError) { L($"  [scdiag] {pose} [{arm}] readback FAILED (tex {rq.hasError}, keys {rk.hasError})"); }
            else
            {
                for (int g = 0; g < SunCache.SLICES; g++) { rq.GetData<uint>(g).CopyTo(twin.tex[g]); rk.GetData<uint>(g).CopyTo(twin.keys[g]); }
                int3 lo = clip.WindowOriginBricks * 8, hi = lo + clip.WindowDimsBricks * 8;
                lo.y = math.max(lo.y, RaymarchFeature.ContentFloorVoxelY); hi.y = math.min(hi.y, RaymarchFeature.ContentCeilingVoxelY);
                float3 camVox = (float3)cam.transform.position * 10f;
                L($"  [scdiag] {pose} [{arm}] window box {lo} .. {hi} (voxels), camera {camVox}, sun {math.normalize(SunCycle.Direction)}");
                for (int k = 0; k < 2; k++) WordCheck(sc, twin, store, k, camVox, lo, hi, pose, names[k]);
                FCheck(sc, twin, pose);
                LookupCheck(twin, store, cam, lo, hi, pose);
            }
        }

        // (a) cold rebuild
        sc.ResetCounters(); RaymarchFeature.SunCacheResetGpuStats();
        sc.forceReset = true;
        yield return Frames(32);
        L($"  [scdiag] {pose} [{arm}] COLD REBUILD (32 frames): {sc.Summary()}");
        L(BuildKernelLine("cold", 32));

        // (b) the clock running (play's 20-minute day at 30 fps), 128 frames
        float h0 = SunCycle.Hours;
        sc.ResetCounters(); RaymarchFeature.SunCacheResetGpuStats();
        for (int i = 1; i <= 128; i++) { SunCycle.SetHours(h0 + i * (24f / (1200f * 30f))); yield return null; }
        L($"  [scdiag] {pose} [{arm}] CLOCK RUNNING (128 frames at 0.000667 h/frame): {sc.Summary()}");
        L(BuildKernelLine("clock", 128));
        SunCycle.SetHours(h0);
        yield return Frames(4);
    }

    private static string BuildKernelLine(string tag, int frames)
    {
        uint[] g = RaymarchFeature.SunCacheReadGpuStats();
        string[] names = { "N0", "N1", "N2", "N3", "F" };
        var sb = new StringBuilder($"  [scdiag] build kernel ({tag}, {frames} frames): ");
        long allLines = 0, allSteps = 0;
        for (int k = 0; k < 5; k++)
        {
            uint lines = g[k * 4], steps = g[k * 4 + 1], run = g[k * 4 + 2], buried = g[k * 4 + 3];
            allLines += lines; allSteps += steps;
            sb.Append($"{names[k]} {lines / (double)frames:F0} lines/frame, {(lines > 0 ? (double)steps / lines : 0):F1} steps/line, " +
                      $"{(lines > 0 ? 100.0 * run / lines : 0):F0}% {(k == 4 ? "blocked" : "with a run")}{(k < 4 ? $" ({(lines > 0 ? 100.0 * buried / lines : 0):F0}% buried)" : "")}; ");
        }
        sb.Append($"ALL {allLines / (double)frames:F0} lines/frame, {allSteps / (double)frames:F0} steps/frame");
        return sb.ToString();
    }

    /// The CPU's line word over the window box (SunCacheReference.BuildLine's rules, voxels from the ChunkStore).
    private static uint CpuLineWord(ChunkStore store, float3 O, float3 d, int3 lo, int3 hi, float tx, out int3 entryCell)
    {
        entryCell = new int3(int.MinValue);
        d = new float3(math.abs(d.x) < 1e-6f ? 1e-6f : d.x, math.abs(d.y) < 1e-6f ? 1e-6f : d.y, math.abs(d.z) < 1e-6f ? 1e-6f : d.z);
        float3 inv = 1f / d;
        float3 ta = ((float3)lo - O) * inv, tb = ((float3)hi - O) * inv;
        float t0 = math.cmax(math.min(ta, tb)), t1 = math.cmin(math.max(ta, tb));
        if (!(t0 < t1)) return SCR.CLEAR;
        int3 c = math.clamp((int3)math.floor(O + d * (t0 + 1e-4f)), lo, hi - 1);
        int3 st = (int3)math.sign(d);
        float3 tDelta = math.abs(inv);
        float3 tm = new float3(st.x > 0 ? (c.x + 1 - O.x) * inv.x : (c.x - O.x) * inv.x,
                               st.y > 0 ? (c.y + 1 - O.y) * inv.y : (c.y - O.y) * inv.y,
                               st.z > 0 ? (c.z + 1 - O.z) * inv.z : (c.z - O.z) * inv.z);
        float tCell = t0, cap = SCR.RUN_CAP * tx, tEntry = 0f;
        bool inRun = false;
        for (int guard = 0; guard < 16384; guard++)
        {
            bool solid = store.GetVoxel(c) != 0;
            if (!inRun && solid) { inRun = true; tEntry = tCell; entryCell = c; }
            else if (inRun && !solid) return PackClamped(tEntry, tCell);
            if (inRun && tCell - tEntry >= cap) return PackClamped(tEntry, tEntry + cap);
            float tNext;
            if (tm.x < tm.y) { if (tm.x < tm.z) { c.x += st.x; tNext = tm.x; tm.x += tDelta.x; } else { c.z += st.z; tNext = tm.z; tm.z += tDelta.z; } }
            else { if (tm.y < tm.z) { c.y += st.y; tNext = tm.y; tm.y += tDelta.y; } else { c.z += st.z; tNext = tm.z; tm.z += tDelta.z; } }
            tCell = tNext;
            if (tCell >= t1) break;
        }
        return inRun ? PackClamped(tEntry, tEntry + cap) : SCR.CLEAR;
    }

    private static uint PackClamped(float tEntry, float tExit)
    {
        int qe = math.clamp((int)math.floor((SCR.DEPTH_BASE_VOX + tEntry) * SCR.DEPTH_UNIT), 1, 0xFFFD);
        int qx = math.clamp((int)math.ceil((SCR.DEPTH_BASE_VOX + tExit) * SCR.DEPTH_UNIT), qe, 0xFFFD);
        return (uint)qe | ((uint)qx << 16);
    }

    private void WordCheck(SunCache sc, SunCacheGpuTwin twin, ChunkStore store, int k, float3 camVox, int3 lo, int3 hi, string pose, string name)
    {
        var ms = sc.maps[k];
        if (ms.cur < 0) return;
        var sl = ms.ring[ms.cur];
        int g = k * SunCache.SLOTS + ms.cur;
        float tx = SunCache.TexelVox(k);
        float2 c = sl.UV(camVox) / tx - 0.5f;
        int cu = (int)math.floor(c.x), cv = (int)math.floor(c.y);
        int lines = 0, agree = 0, gpuClear = 0, cpuClear = 0, apart = 0, unheld = 0, bothClear = 0, gpuRuns = 0;
        double sumDe = 0; int shown = 0;
        var ex = new StringBuilder();
        for (int j = -15; j <= 15; j++)
        for (int i = -15; i <= 15; i++)
        {
            int gu = cu + i * 16, gv = cv + j * 16;
            if (twin.keys[g][SunCache.StorageTile(gu >> 4, gv >> 4)] != SunCache.TileKey(gu >> 4, gv >> 4)) { unheld++; continue; }
            lines++;
            uint gw = twin.tex[g][((gv & 511) << 9) | (gu & 511)];
            float3 O = (float3)sl.anchor + sl.U * ((gu + 0.5f) * tx + SCR.LINE_OFFSET_VOX) + sl.V * ((gv + 0.5f) * tx + SCR.LINE_OFFSET_VOX);
            uint cw = CpuLineWord(store, O, -sl.s, lo, hi, tx, out int3 ec);
            if (gw != SCR.CLEAR) gpuRuns++;
            if (gw == SCR.CLEAR && cw == SCR.CLEAR) { bothClear++; agree++; continue; }
            float ge = (gw & 0xFFFF) / 16f, gx = (gw >> 16) / 16f, ce = (cw & 0xFFFF) / 16f, cx = (cw >> 16) / 16f;
            bool bad;
            if (gw == SCR.CLEAR) { gpuClear++; bad = true; }
            else if (cw == SCR.CLEAR) { cpuClear++; bad = true; }
            else if (math.abs(ge - ce) > 1f || math.abs(gx - cx) > 1f) { apart++; sumDe += ge - ce; bad = true; }
            else { agree++; bad = false; }
            if (bad && shown < 4)
            {
                shown++;
                ex.Append($"\n      line ({gu},{gv}): GPU {(gw == SCR.CLEAR ? "CLEAR" : $"{ge - SCR.DEPTH_BASE_VOX:F1}..{gx - SCR.DEPTH_BASE_VOX:F1}")} CPU " +
                          $"{(cw == SCR.CLEAR ? "CLEAR" : $"{ce - SCR.DEPTH_BASE_VOX:F1}..{cx - SCR.DEPTH_BASE_VOX:F1} (entry cell {ec}, mat {store.GetVoxel(ec)})")} (t, voxels)");
            }
        }
        L($"  [scdiag] {pose} WORDS {name} (slice {g}, texel {tx} vox, 31 x 31 lines every 16th round the camera's line ({cu},{cv})): " +
          $"held {lines} (not held {unheld}); agree {agree} (both clear {bothClear}); GPU clear / CPU run {gpuClear}; GPU run / CPU clear {cpuClear}; " +
          $"entries apart {apart}{(apart > 0 ? $" (mean GPU - CPU {sumDe / apart:F1} vox)" : "")}; GPU lines with a run {gpuRuns}{ex}");
    }

    private void FCheck(SunCache sc, SunCacheGpuTwin twin, string pose)
    {
        var ms = sc.maps[SunCache.MAP_F];
        if (ms.cur < 0) return;
        int g = SunCache.MAP_F * SunCache.SLOTS + ms.cur, held = 0, blocked = 0;
        for (int t = 0; t < 1024; t++)
        {
            if (twin.keys[g][t] == SunCache.KEY_NONE) continue;
            int tu = t & 31, tv = t >> 5;
            for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                held++;
                if ((twin.tex[g][(((tv << 4) + y) << 9) | ((tu << 4) + x)] & 1u) != 0) blocked++;
            }
        }
        L($"  [scdiag] {pose} F (slice {g}): lines held {held}, blocked {blocked} ({(held > 0 ? 100.0 * blocked / held : 0):F1}%)");
    }

    private void LookupCheck(SunCacheGpuTwin twin, ChunkStore store, Camera cam, int3 lo, int3 hi, string pose)
    {
        float3 s = math.normalize(SunCycle.Direction);
        float3 camVox = (float3)cam.transform.position * 10f;
        int faces = 0, contact = 0, contactOnly = 0, leak = 0, falseSh = 0, okLit = 0, okShadow = 0, partial = 0;
        int[] perMap = new int[4];
        var ex = new StringBuilder(); int shown = 0;
        for (int sy = 0; sy < 14; sy++)
        for (int sx = 0; sx < 24; sx++)
        {
            Ray r = cam.ViewportPointToRay(new Vector3((sx + 0.5f) / 24f, (sy + 0.5f) / 14f, 0f));
            var h = RaymarchReference.TracerRaycast(r.origin, r.direction, store, 60f);
            if (!h.hit || math.dot((float3)h.normal, s) <= 0f) continue;
            faces++;
            // truth: the exact sun ray from the face's origin cell through the window box
            float3 o = (float3)(h.voxelCoord + h.normal) + 0.5f;
            float tHit = ExactSunT(store, o, s, lo, hi);
            if (tHit >= 0f && tHit < SCR.CONTACT_CELLS) { contact++; continue; }
            float dist = math.distance((float3)h.voxelCoord + 0.5f, camVox);
            int k = SunCacheGpuTwin.PickMap(dist);
            float3 Q = o + s * SCR.CONTACT_CELLS;
            var L0 = twin.SampleCascade(Q, k, dist);
            if (L0.contactOnly) { contactOnly++; continue; }
            perMap[k]++;
            bool truthLit = tHit < 0f;
            if (L0.vis > 0.999f && !truthLit) { leak++; if (shown < 5) { shown++; ex.Append($"\n      LEAK face {h.voxelCoord} n {h.normal} at {dist / 10f:F1} m: map N{k}, truth blocked at t {tHit:F1} vox (cell {o + s * tHit})"); } }
            else if (L0.vis < 0.001f && truthLit) falseSh++;
            else if (L0.vis > 0.999f) okLit++;
            else if (L0.vis < 0.001f) okShadow++;
            else partial++;
        }
        L($"  [scdiag] {pose} LOOKUP over the read-back cache, {faces} sunward faces in view (<= 60 m): blocked inside the contact length {contact}; " +
          $"contact-only {contactOnly}; per map N0-N3 {perMap[0]}/{perMap[1]}/{perMap[2]}/{perMap[3]}; lit+lit {okLit}, shadow+shadow {okShadow}, partial {partial}; " +
          $"LEAKS (truth blocked, cache lit) {leak}; FALSE SHADOWS {falseSh}{ex}");
    }

    /// t (voxels, from o) of the first solid cell along s inside the window box, -1 if none.
    private static float ExactSunT(ChunkStore store, float3 o, float3 s, int3 lo, int3 hi)
    {
        int3 c = (int3)math.floor(o), st = (int3)math.sign(s);
        float3 inv = new float3(s.x != 0 ? 1f / s.x : 1e30f, s.y != 0 ? 1f / s.y : 1e30f, s.z != 0 ? 1f / s.z : 1e30f);
        float3 tDelta = math.abs(inv);
        float3 tm = new float3(st.x > 0 ? (c.x + 1 - o.x) * inv.x : (c.x - o.x) * inv.x,
                               st.y > 0 ? (c.y + 1 - o.y) * inv.y : (c.y - o.y) * inv.y,
                               st.z > 0 ? (c.z + 1 - o.z) * inv.z : (c.z - o.z) * inv.z);
        float t = 0f;
        for (int i = 0; i < 8192; i++)
        {
            if (math.any(c < lo) || math.any(c >= hi)) return -1f;
            if (i > 0 && store.GetVoxel(c) != 0) return t;
            if (tm.x < tm.y) { if (tm.x < tm.z) { c.x += st.x; t = tm.x; tm.x += tDelta.x; } else { c.z += st.z; t = tm.z; tm.z += tDelta.z; } }
            else { if (tm.y < tm.z) { c.y += st.y; t = tm.y; tm.y += tDelta.y; } else { c.z += st.z; t = tm.z; tm.z += tDelta.z; } }
        }
        return -1f;
    }
}
