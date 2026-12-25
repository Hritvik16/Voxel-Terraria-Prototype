// Assets/Game/Playground.Playtest.cs
//
// TASK 267 (owner 2026-11-26: "make playground easy for dev playtesting ... test
// all features in an easy seamless way"): what the Playtest menu (F7,
// PlaytestMenu.cs) DOES. The menu draws; this partial acts:
//
//   GO TO a station   PlaytestStations.Find (the world's own map / site / stamp /
//                     pocket / ore data, nearest to the player) -> fly there (the
//                     camera holds the stream window, as R does), wait for the
//                     chunks, land on the nearest dry column of the LOADED world
//                     (PlaytestStations.TryLand: task 32d's rule + within 2 m of
//                     the map's ground), face the subject (the stand is on the sun
//                     side, so the sun is behind the camera), walk. Night if the
//                     sun is down: noon. A 1-2 line hint card for 8 s.
//   TEST YARD         PlaytestYard.FindSite beside the play start, built through
//                     EditService (the CPU is the sole terrain writer) once the
//                     footprint's chunks are resident; Rebuild rewrites only what
//                     differs (idempotent). Three views: front (sun behind),
//                     above, and the climbing wall's torches at midnight.
//   TOGGLES           god mode (vitals off + full stamina), give all items +
//                     the best pick, and the existing switches (game mode, fly,
//                     clock, far band, torch flood, sun cache).
//
// Interactive play only: the menu exists in the play-settings runs (not a rig,
// not a capture run, not -fluidprobe), and nothing here runs until a row is
// clicked or -playtest is passed. -playtestdemo takes the task's screenshots.
//
// Efficient by construction: station answers are computed on demand on the
// main thread (no plane is precomputed or kept; ~1-1200 ms per kind, once per
// session per 200 m moved) and cached; the yard is ~1,700 dense bricks written
// once. Nothing per frame but a bool check (god mode's stamina refill).

using System.Collections;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using VoxelEngine.WorldGen;

public partial class Playground
{
    /// God mode (Playtest menu): no damage, no drowning, climb stamina always full.
    internal static bool GodMode;

    private PlaytestStations.Station[] _stations;
    private int2 _stationsFrom;
    private float _stationsHours = -100f;
    private bool _goBusy;
    private int3 _yardOrigin;
    private bool _yardFound, _yardBuilt, _yardTried;

    /// The hint card PlaytestMenu draws (title, text, shown until).
    internal static string PlaytestCardTitle, PlaytestCardText;
    internal static float PlaytestCardUntil;

    internal bool PlaytestBusy => _goBusy;
    internal string PlaytestStatus => _status;
    internal bool PlaytestFlying => _mode == MoveMode.Fly;
    internal bool PlaytestYardBuilt => _yardBuilt;

    private static TerrainGenChunkSource Tg2Source => Phase4Bootstrapper.Streamer?.TerrainGenSource;

    private static void Card(string title, string text, float seconds = 8f)
    {
        PlaytestCardTitle = title; PlaytestCardText = text; PlaytestCardUntil = Time.unscaledTime + seconds;
    }

    /// The direction toward the sun in xz at the hour the station will be seen.
    private static float2 ArrivalSunXZ()
    {
        float h = SunCycle.ElevationDegrees > 10f ? SunCycle.Hours : SunCycle.NoonHours;
        return math.normalizesafe(SunCycle.DirectionAt(h).xz, new float2(0f, 1f));
    }

    /// Every station kind, nearest to the player; cached until the player has
    /// moved 200 m or the clock moved an hour (the stands are on the sun side).
    internal PlaytestStations.Station[] PlaytestStationsNow()
    {
        var src = Tg2Source;
        if (src == null || src.Map == null) return null;
        int3 me = PlayerOrCameraVoxel();
        float hours = SunCycle.ElevationDegrees > 10f ? SunCycle.Hours : SunCycle.NoonHours;
        if (_stations != null && math.lengthsq((float2)(me.xz - _stationsFrom)) < 2000f * 2000f && math.abs(hours - _stationsHours) < 1f)
            return _stations;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var all = PlaytestStations.All;
        var res = new PlaytestStations.Station[all.Length];
        var sb = new System.Text.StringBuilder();
        float2 sun = ArrivalSunXZ();
        for (int i = 0; i < all.Length; i++)
        {
            long t0 = sw.ElapsedMilliseconds;
            res[i] = PlaytestStations.Find(all[i], src, me.xz, sun);
            sb.Append($"\n  {all[i],-10} {(res[i].found ? $"{res[i].distanceM,6:F0} m stand {res[i].stand}" : "NONE")}  {res[i].what}  {sw.ElapsedMilliseconds - t0} ms");
        }
        _stations = res; _stationsFrom = me.xz; _stationsHours = hours;
        Debug.Log($"[Playtest] stations from {me} (seed {src.Spec.seed}), sun xz {sun}: {sw.ElapsedMilliseconds} ms{sb}");
        return res;
    }

    internal void PlaytestGoTo(PlaytestStations.Kind kind)
    {
        if (_goBusy) return;
        var all = PlaytestStationsNow();
        if (all == null) { _status = "Playtest stations need the tg2 world"; return; }
        var st = all[(int)kind];
        if (!st.found) { Card(PlaytestStations.Label(kind), "Not in this world: " + st.what); _status = $"{PlaytestStations.Label(kind)}: {st.what}"; return; }
        StartCoroutine(GoToStation(st, null, true));
    }

    /// Fly to `st.stand`, wait for the chunks, land, face `st.subject`.
    /// hours: set the clock first (null: noon if the sun is down, else keep).
    private IEnumerator GoToStation(PlaytestStations.Station st, float? hours, bool walk, float timeoutS = 90f)
    {
        _goBusy = true;
        Camera cam = Camera.main;
        if (cam == null) { _goBusy = false; yield break; }
        if (_cam == null) _cam = cam.GetComponent<PlaygroundFlyCamera>();
        string label = PlaytestStations.Label(st.kind);
        if (hours.HasValue) SunCycle.SetHours(hours.Value);
        else if (SunCycle.ElevationDegrees <= 10f) SunCycle.SetHours(SunCycle.NoonHours);
        CancelStroke();
        _mode = MoveMode.Fly;
        var hold = new Vector3(st.stand.x * 0.1f + 0.05f, (st.stand.y + 1) * 0.1f + 2f, st.stand.z * 0.1f + 0.05f);
        cam.transform.position = hold;
        FaceVoxel(cam, st.subject);
        _status = $"going to {label} ({st.distanceM:F0} m) -- streaming ...";
        float t0 = Time.unscaledTime;
        int3 col = default;
        bool landed = false;
        while (Time.unscaledTime - t0 < timeoutS)
        {
            cam.transform.position = hold;   // the camera holds the window here while it streams
            if (_store.IsResident(CoordMath.VoxelToChunk(st.stand)) &&
                (landed = PlaytestStations.TryLand(_store, _store.IsResident, st.stand, st.stand.y, 64, 20, out col)))
                break;
            for (int f = 0; f < 15; f++) { cam.transform.position = hold; yield return null; }
        }
        float waited = Time.unscaledTime - t0;
        if (landed)
        {
            cam.transform.position = new Vector3(col.x * 0.1f + 0.05f, (col.y + 1) * 0.1f + 0.02f + 1.6f, col.z * 0.1f + 0.05f);
            FaceVoxel(cam, st.subject);
            if (walk && _player != null) { _mode = MoveMode.Walk; SnapPlayerToCamera(); }
            _poseReady = true;
            _status = $"{label}: {st.what}";
        }
        else _status = $"{label}: the ground there did not stream in within {timeoutS:F0} s -- left flying above the stand (Tab to walk)";
        Card(label, PlaytestStations.Hint(st.kind));
        Debug.Log($"[Playtest] go to {st.kind}: stand {st.stand}, {(landed ? $"landed {col} ({MaterialName(_store.GetVoxel(col))})" : "NOT landed")} after {waited:F1} s; " +
                  $"look at {st.subject}; {st.what}; clock {SunCycle.ClockString()}");
        _goBusy = false;
    }

    private void FaceVoxel(Camera cam, int3 subject)
    {
        float3 eye = new float3(cam.transform.position.x, cam.transform.position.y, cam.transform.position.z);
        float3 d = new float3(subject.x * 0.1f + 0.05f, subject.y * 0.1f + 0.05f, subject.z * 0.1f + 0.05f) - eye;
        if (math.lengthsq(d.xz) < 1e-4f) d.xz = new float2(0f, 1f);
        float yaw = math.degrees(math.atan2(d.x, d.z));
        float pitch = math.clamp(-math.degrees(math.atan2(d.y, math.length(d.xz))), -60f, 60f);
        if (_cam != null) _cam.SetLook(yaw, pitch);
        else cam.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
    }

    // =====================================================================
    // The test yard
    // =====================================================================

    internal enum YardView { Front, Above, TorchesAtNight }

    private int2 YardStartXZ()
    {
        Vector3 s = Phase4Bootstrapper.PlayStartActive ? Phase4Bootstrapper.PlayStartM : Camera.main.transform.position;
        int3 v = CoordMath.WorldToVoxel(new float3(s.x, s.y, s.z));
        return v.xz;
    }

    internal void PlaytestYardGo(YardView view, bool rebuild)
    {
        if (_goBusy) return;
        StartCoroutine(YardGo(view, rebuild));
    }

    private IEnumerator YardGo(YardView view, bool rebuild, float timeoutS = 90f)
    {
        _goBusy = true;
        Camera cam = Camera.main;
        var src = Tg2Source;
        if (cam == null || src == null) { _status = "the test yard needs the tg2 world"; _goBusy = false; yield break; }
        if (!_yardTried)
        {
            _yardTried = true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int2 s0 = YardStartXZ();
            _yardFound = PlaytestYard.FindSite(src, s0, out _yardOrigin, out int treeSum);
            float dm = math.length((float2)(_yardOrigin.xz + new int2(PlaytestYard.SIZE_X, PlaytestYard.SIZE_Z) / 2 - s0)) * 0.1f;
            Debug.Log($"[Playtest] yard site: {(_yardFound ? $"origin {_yardOrigin}, {dm:F0} m from the start, tree density sum {treeSum} over its 6 x 5 cells (-1: no trees, the nearest flat ground)" : "NONE (no flat dry 16 x 12 m within 160 m of the start)")} in {sw.ElapsedMilliseconds} ms");
        }
        if (!_yardFound) { _status = "test yard: no flat dry 16 x 12 m ground within 160 m of the start"; Card("Test yard", _status); _goBusy = false; yield break; }

        int3 o = _yardOrigin;
        PlaytestYard.Bounds(o, out int3 lo, out int3 hi);
        float2 sun = ArrivalSunXZ();
        float3 centre = new float3(o.x + PlaytestYard.SIZE_X * 0.5f, o.y, o.z + PlaytestYard.SIZE_Z * 0.5f);
        // the views (voxels): eye and look-at
        float3 eye, at;
        if (view == YardView.TorchesAtNight)
        {
            eye = new float3(o.x + PlaytestYard.NightView.x, o.y + PlaytestYard.NightView.y, o.z + PlaytestYard.NightView.z);
            at = new float3(o.x + PlaytestYard.NightLook.x, o.y + PlaytestYard.NightLook.y, o.z + PlaytestYard.NightLook.z);
        }
        else if (view == YardView.Front)
        {
            // on the pad itself (its edge can stand 2-4 m over the ground), the open floor at the back
            eye = new float3(o.x + PlaytestYard.FrontView.x + 0.5f, o.y + PlaytestYard.FrontView.y, o.z + PlaytestYard.FrontView.z + 0.5f);
            at = new float3(o.x + PlaytestYard.FrontLook.x, o.y + PlaytestYard.FrontLook.y, o.z + PlaytestYard.FrontLook.z);
        }
        else
        {
            float a = math.radians(50f);
            float2 s2 = new float2(sun.x * math.cos(a) - sun.y * math.sin(a), sun.x * math.sin(a) + sun.y * math.cos(a));
            eye = centre + new float3(s2.x, 0f, s2.y) * 170f + new float3(0f, 110f, 0f);
            at = centre + new float3(0f, 10f, 0f);
        }
        if (view == YardView.TorchesAtNight) SunCycle.SetHours(SunCycle.MidnightHours);
        else if (SunCycle.ElevationDegrees <= 10f) SunCycle.SetHours(SunCycle.NoonHours);

        CancelStroke();
        _mode = MoveMode.Fly;
        var hold = new Vector3(centre.x * 0.1f, (o.y + 40) * 0.1f, centre.z * 0.1f);
        _status = "test yard: streaming the footprint ...";
        float t0 = Time.unscaledTime;
        bool ready = false;
        while (Time.unscaledTime - t0 < timeoutS && !(ready = BoxResident(lo, hi)))
            for (int f = 0; f < 15; f++) { cam.transform.position = hold; yield return null; }
        if (!ready) { _status = "test yard: its chunks did not stream in -- try again"; _goBusy = false; yield break; }

        if (!_yardBuilt || rebuild)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int changed = PlaytestYard.Build(_edits, _store, o);
            _yardBuilt = true;
            Debug.Log($"[Playtest] yard {(rebuild ? "rebuilt" : "built")} at {o}: {changed:N0} voxels written through EditService in {sw.ElapsedMilliseconds} ms; " +
                      "mem " + MemoryLedger.Step14Line().Trim());
            _status = $"test yard {(rebuild ? "rebuilt" : "built")}: {changed:N0} voxels changed";
        }

        // Front: walk on the pad; the others fly.
        cam.transform.position = new Vector3(eye.x * 0.1f, eye.y * 0.1f, eye.z * 0.1f);
        FaceVoxel(cam, (int3)at);
        if (view == YardView.Front && _player != null) { _mode = MoveMode.Walk; SnapPlayerToCamera(); }
        _poseReady = true;
        Card("Test yard", view == YardView.TorchesAtNight ? PlaytestYard.NightHint : PlaytestYard.Hint);
        Debug.Log($"[Playtest] yard view {view}: eye {eye} look {at}; clock {SunCycle.ClockString()}");
        _goBusy = false;
    }

    private bool BoxResident(int3 lo, int3 hi)
    {
        int3 c0 = CoordMath.VoxelToChunk(lo), c1 = CoordMath.VoxelToChunk(hi);
        for (int z = c0.z; z <= c1.z; z++) for (int y = c0.y; y <= c1.y; y++) for (int x = c0.x; x <= c1.x; x++)
            if (!_store.IsResident(new int3(x, y, z))) return false;
        return true;
    }

    // =====================================================================
    // Toggles
    // =====================================================================

    internal void PlaytestSetGod(bool on)
    {
        GodMode = on;
        if (on && _vitals != null) _vitals.Respawn(PlayerConfig.Active);
        _status = on ? "GOD MODE: no damage, no drowning, endless climb stamina" : "god mode off (vitals as normal)";
    }

    /// Every frame (Update): god mode keeps the climb stamina full.
    private void TickPlaytest()
    {
        if (GodMode && _player != null && _player.Motor != null)
            _player.Motor.StaminaS = PlayerConfig.Active.climbStaminaS;
    }

    /// The best pick and a stack of every placeable item the world names
    /// (the four torches first), until the 36 slots are full.
    internal void PlaytestGiveAll()
    {
        SetPick(Tools.Picks.Length - 1);
        int kinds = 0;
        foreach (byte t in new[] { Materials.Torch, Materials.TorchBlue, Materials.TorchGreen, Materials.TorchPurple })
            if (_inv.Add(t, 999) > 0) kinds++;
        for (int id = 1; id < 256; id++)
        {
            byte item = (byte)id;
            if (!Items.IsPlaceable(item) || Items.ItemFor(item) != item || Items.Name(item).StartsWith("id ")) continue;
            if (Items.PlacesSingleVoxel(item)) continue;
            if (_inv.SpaceFor(item) <= 0) break;
            if (_inv.Count(item) > 0) continue;
            if (_inv.Add(item, 5000) > 0) kinds++;
        }
        _invDirty = true;
        _status = $"given: {Tools.Picks[Tools.Picks.Length - 1].Name} + {kinds} item stacks (E opens the bag)";
    }

    internal void PlaytestToggleFly() => ToggleMode();
    internal void PlaytestRespawn() => Respawn();

    // =====================================================================
    // -playtest: start at the yard with the menu open once
    // =====================================================================

    private IEnumerator PlaytestStart()
    {
        float t0 = Time.unscaledTime;
        while ((!_poseReady || _player == null || !_player.Ready) && Time.unscaledTime - t0 < 120f) yield return null;
        yield return YardGo(YardView.Front, false);
        PlaytestMenu.Open();
    }
}
