// Assets/Game/Playground.ShimmerDemo.cs
//
// -shimmerdemo (task 270, owner playtest 2026-11-26: "shadows are weird and shimmery ... a lot of
// shimmer when staying still and pausing time ... worse when moving or sun is moving"). CAPTURE-ONLY,
// a LOOK diagnosis: image stability, NOT frame timing. Runs in the PLAY path (a play-settings run:
// FSR 3 dyn, sun cache, sky fill 2, ... exactly what F6 applies), then quits.
//   source tools/play-flags.sh; EXTRA="$PLAY_SETTINGS_FLAGS -shimmerdemo" ./run-play.sh   (EXTRA is an ENV var, not an argument)
// Poses: walk_near (the play start, facing away from the sun), town (PlaytestStations' nearest town,
// as F7 lands it), forest_eye (PERF_BUDGET.json's pinned pose). Suns: 16 deg morning and noon.
// Arms (one switch against play, applied live as F6 / the keys do, restored after):
//   play (soft shadows forced: the default), native (no upscaler, 1080 rows), none_540 (F6 Upscaler None, 540), fsr3_fixed
//   (FSR 3 pinned at those rows: no row switching), j0 (FSR 3 dyn, zero jitter), taa (our TAA resolve
//   at 540, the preset path's resolve), hard (K), suncache0, skyfill0, tshadow0 (temporal sun reuse
//   off), far0 (shells + far band off; also shells0 / farband0 / none_rows / fsr3_432 by -shimmerarms). Torch flood: not an arm (day poses, ~0 by day).
// Conditions per arm: still (camera still, clock paused), clock (camera still, clock stepped per frame at
// play's -daylength at 30 fps), walk (camera 0.05 m per frame forward, level, clock paused); -shimmerconds may add
// flip (play only: FSR 3 pinned at 432, one dyn step to 468 mid-burst). Every case also reports d2 = mean
// |L(t) - 2 L(t-1) + L(t-2)| (~0 for smooth motion, large for A-B-A flicker; motion's flicker measure), heat2.png.
// Each case: `-shimmerframes` (60) consecutive frames, read back asynchronously (no stall), compared
// frame to frame at 960x540 (every other pixel, task 05's grid and Rec.709 luma): mean |dL| (0-255)
// and % of pixels with |dL| > 24; per-third of the frame; the rows each frame ran at. Images (in
// persistentDataPath/ShimmerDemo/): <case>_heat.png (per-pixel mean |dL| over the burst, black ->
// red -> yellow at 12/255, over the darkened frame), <pose>_<sun>_<arm>_ref.jpg (the still's first
// frame, full size), play still frames 0-3 as PNG. Report: shimmer.txt (one SHIMMER line per case).
// Sheets, ranking, viewer: python3 -I tools/shimmer270.py <dir> Screenshots/270

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

public partial class Playground
{
    [BurstCompile]
    private struct ShimmerAccumJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<byte> rgba;   // full-size readback, RGBA32
        [NativeDisableParallelForRestriction] public NativeArray<float> prev;
        [NativeDisableParallelForRestriction] public NativeArray<float> prev2;   // the frame before prev
        [NativeDisableParallelForRestriction] public NativeArray<float> heat2;
        [NativeDisableParallelForRestriction] public NativeArray<float> rowSum2;
        [NativeDisableParallelForRestriction] public NativeArray<int> rowHot2;
        public bool second;   // prev2 holds a frame: the second difference is defined
        [NativeDisableParallelForRestriction] public NativeArray<float> heat;
        [NativeDisableParallelForRestriction] public NativeArray<float> rowSum;
        [NativeDisableParallelForRestriction] public NativeArray<int> rowHot;
        public int fullW, w;
        public bool first;

        public void Execute(int y)
        {
            float s = 0f, s2 = 0f; int hot = 0, hot2 = 0;
            int src = (2 * y) * fullW * 4;
            for (int x = 0; x < w; x++)
            {
                int o = src + 8 * x;
                float L = 0.2126f * rgba[o] + 0.7152f * rgba[o + 1] + 0.0722f * rgba[o + 2];
                int i = y * w + x;
                if (!first)
                {
                    float d = math.abs(L - prev[i]);
                    heat[i] += d; s += d;
                    if (d > 24f) hot++;
                    if (second)
                    {
                        // |L(t) - 2 L(t-1) + L(t-2)|: ~0 for smooth (linear) change, 2x the amplitude for an A-B-A flicker
                        float d2 = math.abs(L - 2f * prev[i] + prev2[i]);
                        heat2[i] += d2; s2 += d2;
                        if (d2 > 24f) hot2++;
                    }
                }
                prev2[i] = prev[i];
                prev[i] = L;
            }
            rowSum[y] = s; rowHot[y] = hot; rowSum2[y] = s2; rowHot2[y] = hot2;
        }
    }

    private sealed class ShimmerAcc
    {
        public int fullW, fullH, w, h, frames, pairs, failed, outOfOrder, next;
        public NativeArray<float> prev, heat, rowSum, prev2, heat2, rowSum2;
        public NativeArray<int> rowHot, rowHot2;
        public double sum2; public long hot2; public int pairs2;
        public double[] thirdSum = new double[3];
        public double sum; public long hot;
        public readonly List<double> pairMean = new List<double>();
        public byte[] firstRgba;
        public readonly Dictionary<int, byte[]> keep = new Dictionary<int, byte[]>();
        public HashSet<int> keepIdx = new HashSet<int>();

        public ShimmerAcc(int fw, int fh)
        {
            fullW = fw; fullH = fh; w = fw / 2; h = fh / 2;
            prev = new NativeArray<float>(w * h, Allocator.Persistent);
            heat = new NativeArray<float>(w * h, Allocator.Persistent);
            rowSum = new NativeArray<float>(h, Allocator.Persistent);
            rowHot = new NativeArray<int>(h, Allocator.Persistent);
            prev2 = new NativeArray<float>(w * h, Allocator.Persistent);
            heat2 = new NativeArray<float>(w * h, Allocator.Persistent);
            rowSum2 = new NativeArray<float>(h, Allocator.Persistent);
            rowHot2 = new NativeArray<int>(h, Allocator.Persistent);
        }
        public void Reset()
        {
            frames = pairs = failed = outOfOrder = next = 0; sum = 0; hot = 0; sum2 = 0; hot2 = 0; pairs2 = 0;
            for (int i = 0; i < heat.Length; i++) { heat[i] = 0f; heat2[i] = 0f; }
            Array.Clear(thirdSum, 0, 3); pairMean.Clear(); firstRgba = null; keep.Clear(); keepIdx.Clear();
        }
        public void Dispose() { prev.Dispose(); heat.Dispose(); rowSum.Dispose(); rowHot.Dispose(); prev2.Dispose(); heat2.Dispose(); rowSum2.Dispose(); rowHot2.Dispose(); }

        public void Add(int idx, NativeArray<byte> data)
        {
            if (idx != next) outOfOrder++;
            next = idx + 1;
            if (data.Length < fullW * fullH * 4) { failed++; return; }
            if (frames == 0) firstRgba = data.ToArray();
            if (keepIdx.Contains(idx)) keep[idx] = data.ToArray();
            var job = new ShimmerAccumJob { rgba = data, prev = prev, heat = heat, rowSum = rowSum, rowHot = rowHot, fullW = fullW, w = w, first = frames == 0,
                                       prev2 = prev2, heat2 = heat2, rowSum2 = rowSum2, rowHot2 = rowHot2, second = frames >= 2 };
            job.Schedule(h, 8).Complete();
            if (frames > 0)
            {
                double fs = 0; long fh = 0;
                for (int y = 0; y < h; y++)
                {
                    fs += rowSum[y]; fh += rowHot[y];
                    thirdSum[Math.Min(2, y * 3 / h)] += rowSum[y];
                }
                sum += fs; hot += fh; pairs++;
                pairMean.Add(fs / (w * h));
            }
            if (frames >= 2)
            {
                double fs2 = 0; long fh2 = 0;
                for (int y = 0; y < h; y++) { fs2 += rowSum2[y]; fh2 += rowHot2[y]; }
                sum2 += fs2; hot2 += fh2; pairs2++;
            }
            frames++;
        }
    }

    private static readonly string[] ShimmerArmsAll =
        { "play", "native", "none_540", "fsr3_fixed", "j0", "taa", "hard", "suncache0", "skyfill0", "tshadow0", "far0" };

    private IEnumerator ShimmerDemo()
    {
        float t0 = Time.unscaledTime;
        while ((!_poseReady || _player == null || !_player.Ready) && Time.unscaledTime - t0 < 180f) yield return null;
        string dir = Path.Combine(Application.persistentDataPath, "ShimmerDemo", DateTime.Now.ToString("yyyy-MM-dd_HHmmss"));
        Directory.CreateDirectory(dir);
        var rep = new StringBuilder();
        void L(string s) { rep.AppendLine(s); Debug.Log("[Shimmer] " + s); File.WriteAllText(Path.Combine(dir, "shimmer.txt"), rep.ToString()); }

        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        DebugHideUi = true; Minimap.Visible = false; PlaygroundHud.DevLevel = 0;
        SettingsMenu.Close(); PlaytestMenu.Close(); CloseInventory();
        _cam?.DebugSetCaptured(false);
        VoxelEngine.Rendering.LightingDriver.ClockPaused = true;
        _mode = MoveMode.Fly;
        var cam = Camera.main;
        IEnumerator Wait(float s) { float ts = Time.unscaledTime; while (Time.unscaledTime - ts < s) yield return null; }
        yield return Wait(3f);

        int nFrames = Mathf.Clamp(TryArgFloat("-shimmerframes", out float nf) ? (int)nf : 60, 8, 240);
        string armArg = ArgValueLocal("-shimmerarms");
        var arms = new List<string>(string.IsNullOrEmpty(armArg) ? ShimmerArmsAll : armArg.Split(','));
        if (arms[0] != "play") arms.Insert(0, "play");
        string poseArg = ArgValueLocal("-shimmerposes");
        var poses = new List<string>(string.IsNullOrEmpty(poseArg) ? new[] { "walk_near", "town", "forest_eye" } : poseArg.Split(','));
        string condArg = ArgValueLocal("-shimmerconds");
        var conds = new List<string>(string.IsNullOrEmpty(condArg) ? new[] { "still", "clock", "walk" } : condArg.Split(','));
        float h16 = SunCycle.HoursForElevation(16f, morning: true);
        var suns = new List<(string, float)> { ("16deg", h16), ("noon", SunCycle.NoonHours) };
        if (ArgValueLocal("-shimmersuns") == "noon") suns.RemoveAt(0);

        // Play's DEFAULT shadow edges are soft (PlaySettings default; F6 "Shadow edges"). A saved file on this Mac
        // may say hard (the owner's 2026-11-27 session saved hard / none / 540): -shimmerkeepsoft 0 keeps the file's.
        bool fileSoft = LightingConfig.Active.kSoft > 0f;
        if (!fileSoft && ArgValueLocal("-shimmerkeepsoft") != "0") SetSoftShadows(true);
        // The play state this run started with: every arm restores it.
        bool playDyn = UpscalerSelect.Active && UpscalerSelect.Dynamic;
        var playKind = UpscalerSelect.Current;
        bool playSoft = LightingConfig.Active.kSoft > 0f, playCache = RaymarchFeature.SunCacheOn, playTs = RaymarchFeature.TemporalShadows;
        bool playShells = RaymarchFeature.DrawShells, playFar = VoxelEngine.Rendering.FarField.RenderEnabled;
        int playSky = RaymarchFeature.SkyFill;
        L($"SHIMMER DEMO (task 270): screen {Screen.width}x{Screen.height}, {UpscalerSelect.Describe()}, soft {playSoft}, suncache {playCache}, " +
          $"skyfill {playSky}, tshadow {playTs}, shells {playShells}, far band {playFar}, torch flood {VoxelEngine.Rendering.TorchFloodPool.Enabled}, " +
          $"(saved file soft {fileSoft}), day {SunCycle.DayLengthSeconds:F0} s; {nFrames} frames per case; arms {string.Join(",", arms)}; conds {string.Join(",", conds)}");
        L("metric: frame-to-frame |dL| on the 960x540 grid (Rec.709 luma 0-255), mean over pairs; hot = % px > 24; thirds = mean |dL| top/mid/bottom of the frame");

        // Re-applying FSR 3 dyn restarts its controller at 540 rows; it then steps down every 30 frames. The next
        // arm settles DYN_RESETTLE more frames first, or its burst holds a row step (run 1's j0 / hard did: one
        // step = a frame pair of mean |dL| 5-26, Logs/overnight/270).
        bool dynRestarted = false;
        const int DYN_RESETTLE = 120;
        void RestorePlay()
        {
            if (!UpscalerSelect.Active || UpscalerSelect.Current != playKind || UpscalerSelect.Dynamic != playDyn)
            {
                UpscalerSelect.Apply(playKind, UpscalerSelect.Rows, playDyn);
                dynRestarted |= playDyn;
            }
            RaymarchFeature.Fsr3ZeroJitter = false;
            if ((LightingConfig.Active.kSoft > 0f) != playSoft) SetSoftShadows(playSoft);
            if (RaymarchFeature.SunCacheOn != playCache) RaymarchFeature.SetSunCacheLive(playCache);
            RaymarchFeature.SkyFill = playSky;
            RaymarchFeature.TemporalShadows = playTs;
            RaymarchFeature.DrawShells = playShells;
            VoxelEngine.Rendering.FarField.RenderEnabled = playFar;
        }
        int dynRows = UpscalerSelect.Rows;
        const int flipFrom = 432, flipTo = 468;   // one step of play's dyn controller (UpscalerSelect.DynStep 36)
        int flipAt = nFrames / 2;
        string ApplyArm(string arm)
        {
            switch (arm)
            {
                case "play": return "";
                case "native": UpscalerSelect.Apply(UpscalerSelect.Kind.None, 1080, false); return "no upscaler, 1080 rows";
                case "none_rows": UpscalerSelect.Apply(UpscalerSelect.Kind.None, dynRows, false); return $"no upscaler (bilinear), {dynRows} rows";
                case "none_540": UpscalerSelect.Apply(UpscalerSelect.Kind.None, 540, false); return "no upscaler (bilinear stretch), 540 rows: F6 Upscaler None";
                case "fsr3_fixed": UpscalerSelect.Apply(UpscalerSelect.Kind.Fsr3, dynRows, false); return $"FSR 3 pinned at {dynRows} rows";
                case "fsr3_432": UpscalerSelect.Apply(UpscalerSelect.Kind.Fsr3, 432, false); return "FSR 3 pinned at 432 rows";
                case "j0": RaymarchFeature.Fsr3ZeroJitter = true; return "FSR 3 dyn, zero jitter";
                case "taa": UpscalerSelect.Apply(UpscalerSelect.Kind.Taa, 540, false); return "our TAA at 540 rows + stretch";
                case "hard": SetSoftShadows(false); return "hard shadows (K)";
                case "suncache0": RaymarchFeature.SetSunCacheLive(false); return "sun cache off";
                case "skyfill0": RaymarchFeature.SkyFill = 0; return "sky fill off (vertical probe)";
                case "tshadow0": RaymarchFeature.TemporalShadows = false; return "temporal sun reuse off";
                case "shells0": RaymarchFeature.DrawShells = false; return "LOD shells not drawn";
                case "farband0": VoxelEngine.Rendering.FarField.RenderEnabled = false; return "far band off (C)";
                case "far0": RaymarchFeature.DrawShells = false; VoxelEngine.Rendering.FarField.RenderEnabled = false; return "LOD shells not drawn + far band off";
                default: return "UNKNOWN ARM";
            }
        }

        var acc = new ShimmerAcc(Screen.width, Screen.height);
        var rt = new RenderTexture(Screen.width, Screen.height, 0, RenderTextureFormat.ARGB32);
        rt.Create();
        int flip = -1;   // 1: the readback is upside down vs ScreenCapture's texture
        var rows = new List<int>(); var ms = new List<float>();

        // One burst: `n` consecutive frames; place(i) runs before frame i renders.
        IEnumerator Shoot(int n, Action<int> place, int[] keep)
        {
            acc.Reset(); rows.Clear(); ms.Clear();
            if (keep != null) foreach (int k in keep) acc.keepIdx.Add(k);
            int pending = 0;
            for (int i = 0; i < n; i++)
            {
                place(i);
                yield return new WaitForEndOfFrame();
                rows.Add(UpscalerSelect.Active ? UpscalerSelect.Rows : -1);
                ms.Add(Time.unscaledDeltaTime * 1000f);
                ScreenCapture.CaptureScreenshotIntoRenderTexture(rt);
                int idx = i; pending++;
                AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32, r =>
                {
                    pending--;
                    if (r.hasError) { acc.failed++; acc.next = idx + 1; return; }
                    acc.Add(idx, r.GetData<byte>());
                });
            }
            float tw = Time.unscaledTime;
            while (pending > 0 && Time.unscaledTime - tw < 10f) yield return null;
            if (pending > 0) acc.failed += pending;
        }

        byte[] Flipped(byte[] src, int w, int h)
        {
            if (flip != 1) return src;
            var o = new byte[src.Length]; int row = w * 4;
            for (int y = 0; y < h; y++) Buffer.BlockCopy(src, y * row, o, (h - 1 - y) * row, row);
            return o;
        }
        void SaveRgba(byte[] data, string name, bool jpg)
        {
            var tex = new Texture2D(acc.fullW, acc.fullH, TextureFormat.RGBA32, false);
            tex.LoadRawTextureData(Flipped(data, acc.fullW, acc.fullH)); tex.Apply(false);
            File.WriteAllBytes(Path.Combine(dir, name), jpg ? tex.EncodeToJPG(90) : tex.EncodeToPNG());
            Destroy(tex);
        }
        void SaveHeat(string name, bool second = false)
        {
            int w = acc.w, h = acc.h;
            var px = new Color32[w * h];
            float inv = second ? (acc.pairs2 > 0 ? 1f / acc.pairs2 : 0f) : (acc.pairs > 0 ? 1f / acc.pairs : 0f);
            var hm = second ? acc.heat2 : acc.heat;
            byte[] f0 = acc.firstRgba;
            for (int y = 0; y < h; y++)
            {
                int sy = flip == 1 ? h - 1 - y : y;   // texture row y (bottom up) <- readback row sy
                for (int x = 0; x < w; x++)
                {
                    int i = sy * w + x;
                    float g = 0f;
                    if (f0 != null) { int o = (2 * sy * acc.fullW + 2 * x) * 4; g = 0.2126f * f0[o] + 0.7152f * f0[o + 1] + 0.0722f * f0[o + 2]; }
                    g *= 0.4f;
                    float t = math.saturate(hm[i] * inv / 12f);
                    float a = t > 0.02f ? math.min(1f, 0.35f + t) : 0f;
                    float hr = math.saturate(t * 2f) * 255f, hg = math.saturate(t * 2f - 1f) * 255f;
                    px[y * w + x] = new Color32((byte)(g * (1 - a) + hr * a), (byte)(g * (1 - a) + hg * a), (byte)(g * (1 - a)), 255);
                }
            }
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.SetPixels32(px); tex.Apply(false);
            File.WriteAllBytes(Path.Combine(dir, name), tex.EncodeToPNG());
            Destroy(tex);
        }
        string RowsLine()
        {
            if (rows.Count == 0) return "rows -";
            int lo = int.MaxValue, hi = int.MinValue, ch = 0;
            for (int i = 0; i < rows.Count; i++) { lo = Math.Min(lo, rows[i]); hi = Math.Max(hi, rows[i]); if (i > 0 && rows[i] != rows[i - 1]) ch++; }
            var seq = new StringBuilder(); int last = int.MinValue;
            for (int i = 0; i < rows.Count; i++) if (rows[i] != last) { seq.Append(seq.Length > 0 ? ">" : "").Append(rows[i]).Append('@').Append(i); last = rows[i]; }
            float m = 0f; foreach (float v in ms) m += v;
            return $"rows {lo}-{hi} changes {ch} [{seq}] ms/frame {(ms.Count > 0 ? m / ms.Count : 0f):F1}";
        }
        void Report(string caseName, string desc)
        {
            double n = (double)acc.w * acc.h * Math.Max(1, acc.pairs);
            double mean = acc.sum / n, hotPct = 100.0 * acc.hot / n;
            double third = n / 3.0;
            double maxPair = 0; foreach (double v in acc.pairMean) maxPair = Math.Max(maxPair, v);
            double n2 = (double)acc.w * acc.h * Math.Max(1, acc.pairs2);
            L($"SHIMMER {caseName} mean {mean:F3} hot {hotPct:F3} d2 {acc.sum2 / n2:F3} hot2 {100.0 * acc.hot2 / n2:F3} thirds {acc.thirdSum[0] / third:F3}/{acc.thirdSum[1] / third:F3}/{acc.thirdSum[2] / third:F3} " +
              $"maxpair {maxPair:F3} pairs {acc.pairs} failed {acc.failed} ooo {acc.outOfOrder} {RowsLine()} clock {SunCycle.ClockString()} | {desc}");
        }

        IEnumerator HoldWait(Vector3 eye, float yaw, float pitch, float minS, float capS)
        {
            float ts = Time.unscaledTime;
            var c = CoordMath.VoxelToChunk(CoordMath.WorldToVoxel(new float3(eye.x, eye.y, eye.z)));
            while (Time.unscaledTime - ts < capS)
            {
                cam.transform.position = eye; _cam?.SetLook(yaw, pitch);
                if (Time.unscaledTime - ts > minS && _store.IsResident(c))
                {
                    var sh = Phase4Bootstrapper.Shells;
                    int missing = 0;
                    if (sh != null) for (int k = sh.FirstShell; k <= sh.LastShell; k++) if (!sh.ShellFull(k)) missing += sh.Missing(k);
                    if (sh == null || (missing == 0 && sh.InFlight == 0 && sh.Pending == 0)) break;
                }
                yield return null;
            }
            var s2 = Phase4Bootstrapper.Shells;
            int miss = 0;
            if (s2 != null) for (int k = s2.FirstShell; k <= s2.LastShell; k++) if (!s2.ShellFull(k)) miss += s2.Missing(k);
            L($"  [stream] waited {Time.unscaledTime - ts:F0} s (min {minS:F0}, cap {capS:F0}): eye chunk resident {_store.IsResident(c)}, shell bricks missing {miss}" +
              $"{(s2 != null ? $", in flight {s2.InFlight}, pending {s2.Pending}" : "")}");
        }
        IEnumerator Settle(int frames, Vector3 eye, float yaw, float pitch, string log = null)
        {
            if (log != null) { rows.Clear(); ms.Clear(); }
            for (int i = 0; i < frames; i++)
            {
                cam.transform.position = eye; _cam?.SetLook(yaw, pitch); yield return null;
                if (log != null) { rows.Add(UpscalerSelect.Active ? UpscalerSelect.Rows : -1); ms.Add(Time.unscaledDeltaTime * 1000f); }
            }
            if (log != null) L($"  settle {log} ({frames} frames, NO capture): {RowsLine()}");
        }

        float yawAway(float hours) { float2 d = math.normalizesafe(SunCycle.DirectionAt(hours).xz, new float2(0f, 1f)); return math.degrees(math.atan2(-d.x, -d.y)); }

        foreach (string pose in poses)
        {
            Vector3 eye; float yaw, pitch; bool yawFollowsSun = false;
            if (pose == "walk_near")
            {
                eye = Phase4Bootstrapper.PlayStartActive ? Phase4Bootstrapper.PlayStartM : cam.transform.position;
                if (_player != null && _player.Ready) eye = cam.transform.position;
                yaw = 0f; pitch = 8f; yawFollowsSun = true;
                yield return HoldWait(eye, yawAway(suns[0].Item2), pitch, 5f, 45f);
            }
            else if (pose == "town")
            {
                SunCycle.SetHours(SunCycle.NoonHours);
                var all = PlaytestStationsNow();
                var st = all != null ? all[(int)PlaytestStations.Kind.Town] : default;
                if (all == null || !st.found) { L($"== {pose}: NOT FOUND ({(all == null ? "no stations" : st.what)}) -- skipped"); continue; }
                yield return GoToStation(st, SunCycle.NoonHours, false);
                _mode = MoveMode.Fly;
                eye = cam.transform.position; yaw = _cam != null ? _cam.Yaw : cam.transform.eulerAngles.y; pitch = _cam != null ? _cam.Pitch : 0f;
                L($"  town: {st.what}, stand {st.stand}, {st.distanceM:F0} m from the start");
                yield return HoldWait(eye, yaw, pitch, 15f, 50f);
            }
            else if (pose == "forest_eye")
            {
                eye = new Vector3(3366.4f, 532.5f, 4950.0f);
                var at = new Vector3(3366.4f, 529.7f, 4928.0f);
                var d = at - eye;
                yaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg; pitch = -Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg;
                yield return HoldWait(eye, yaw, pitch, 20f, 60f);
            }
            else { L($"== {pose}: unknown pose"); continue; }

            foreach (var (sunTag, hours) in suns)
            {
                if (yawFollowsSun) yaw = yawAway(hours);
                SunCycle.SetHours(hours);
                VoxelEngine.Rendering.LightingDriver.ClockPaused = true;
                L("");
                L($"== {pose} {sunTag}: eye {eye.x:F1},{eye.y:F1},{eye.z:F1} yaw {yaw:F0} pitch {pitch:F0}, sun {SunCycle.ElevationDegreesAt(hours):F1} deg ({SunCycle.ClockString()})");
                RestorePlay();
                dynRestarted = false;
                yield return Settle(150, eye, yaw, pitch, "play");   // the dyn rows and every history settle at play's state
                dynRows = UpscalerSelect.Rows;
                if (flip < 0)
                {
                    // Orientation of the readback against ScreenCapture's texture (same frame).
                    yield return new WaitForEndOfFrame();
                    var sync = ScreenCapture.CaptureScreenshotAsTexture();
                    ScreenCapture.CaptureScreenshotIntoRenderTexture(rt);
                    byte[] rb = null;
                    var req = AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32);
                    req.WaitForCompletion();
                    if (!req.hasError) rb = req.GetData<byte>().ToArray();
                    var sp = sync.GetPixels32();
                    if (rb != null && sp.Length * 4 == rb.Length)
                    {
                        int W = sync.width, H = sync.height; double d0 = 0, d1 = 0; int nS = 0;
                        for (int y = 0; y < H; y += 7) for (int x = 0; x < W; x += 7)
                        {
                            var c = sp[y * W + x]; int o0 = (y * W + x) * 4, o1 = ((H - 1 - y) * W + x) * 4;
                            d0 += Math.Abs(c.r - rb[o0]) + Math.Abs(c.g - rb[o0 + 1]) + Math.Abs(c.b - rb[o0 + 2]);
                            d1 += Math.Abs(c.r - rb[o1]) + Math.Abs(c.g - rb[o1 + 1]) + Math.Abs(c.b - rb[o1 + 2]);
                            nS++;
                        }
                        flip = d1 < d0 ? 1 : 0;
                        L($"  readback check vs ScreenCapture (same frame): mean |dRGB| as is {d0 / nS / 3:F2}, flipped {d1 / nS / 3:F2} -> flip {flip}");
                    }
                    else { flip = 0; L("  readback check FAILED (no data / size mismatch) -- flip 0 assumed"); }
                    Destroy(sync);
                }
                foreach (string arm in arms)
                {
                    RestorePlay();
                    string desc = ApplyArm(arm);
                    if (arm == "play") desc = UpscalerSelect.Describe();
                    yield return Settle((arm == "play" ? 30 : 75) + (dynRestarted && UpscalerSelect.Dynamic ? DYN_RESETTLE : 0), eye, yaw, pitch);   // a pinning arm needs no resettle
                    dynRestarted = false;
                    foreach (string cond in conds)
                    {
                        if (cond == "flip" && arm != "play") continue;
                        string cn = $"{pose}_{sunTag}_{arm}_{cond}";
                        if (cond == "flip")
                        {
                            UpscalerSelect.Apply(UpscalerSelect.Kind.Fsr3, flipFrom, false);
                            yield return Settle(60, eye, yaw, pitch);
                        }
                        Vector3 fwd = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
                        // clock: stepped per FRAME at play's rate at 30 fps (-daylength), so the step does not grow with slow capture frames
                        float dh = 24f / (Mathf.Max(60f, SunCycle.DayLengthSeconds) * 30f);
                        int[] keep = arm == "play" && cond == "still" ? new[] { 0, 1, 2, 3 } : null;
                        yield return Shoot(nFrames, i =>
                        {
                            if (cond == "clock") SunCycle.SetHours(hours + dh * i);
                            if (cond == "flip" && i == flipAt) UpscalerSelect.Apply(UpscalerSelect.Kind.Fsr3, flipTo, false);
                            cam.transform.position = cond == "walk" ? eye + fwd * (0.05f * i) : eye;
                            _cam?.SetLook(yaw, pitch);
                        }, keep);
                        VoxelEngine.Rendering.LightingDriver.ClockPaused = true;
                        Report(cn, (cond == "clock" ? $"clock stepped {dh * 15f * 1000f:F1} millideg/frame (play's day at 30 fps); " : "") + desc);
                        SaveHeat(cn + "_heat.png");
                        if (cond != "still") SaveHeat(cn + "_heat2.png", true);
                        if (cond == "flip")
                        {
                            var sb = new StringBuilder();
                            for (int k = Math.Max(0, flipAt - 4); k < Math.Min(acc.pairMean.Count, flipAt + 6); k++) sb.Append($" {k + 1}:{acc.pairMean[k]:F2}");
                            L($"  flip {cn}: rows {flipFrom} -> {flipTo} before frame {flipAt}; mean |dL| of pair (frame k-1, k):{sb}");
                        }
                        if (cond == "still" && acc.firstRgba != null) SaveRgba(acc.firstRgba, $"{pose}_{sunTag}_{arm}_ref.jpg", true);
                        foreach (var kv in acc.keep) SaveRgba(kv.Value, $"{pose}_{sunTag}_{arm}_still_f{kv.Key}.png", false);
                        if (cond == "flip") RestorePlay();
                        if (cond != "still") { SunCycle.SetHours(hours); yield return Settle(45 + (dynRestarted ? DYN_RESETTLE : 0), eye, yaw, pitch); dynRestarted = false; }
                    }
                }
                RestorePlay();
            }
        }
        L("");
        L($"mem at the end: {MemoryLedger.Step14Line().Trim()}");
        L("done");
        acc.Dispose(); rt.Release(); Destroy(rt);
        Application.Quit();
    }

    private static string ArgValueLocal(string name)
    {
        string[] a = Environment.GetCommandLineArgs();
        string v = null;
        for (int i = 0; i + 1 < a.Length; i++) if (a[i] == name) v = a[i + 1];
        return v;
    }
}
