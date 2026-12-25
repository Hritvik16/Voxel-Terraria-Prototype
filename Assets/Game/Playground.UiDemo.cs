// Assets/Game/Playground.UiDemo.cs
//
// -uidemo (task 268): one still of every UI state, midday with the sun cache
// and clock as play has them (clock paused), through the real HUD, then quit.
// -hudlegacy 1 takes the same states in the old UI (the "before").
//   ./run-play.sh EXTRA="-uidemo"   and   ./run-play.sh EXTRA="-uidemo -hudlegacy 1"
// Shots: persistentDataPath/UiDemo_{new,legacy}/<name>.png. The STEP 14 memory
// line is logged MEM_AT_S after the start pose and again at the end.

using System.Collections;
using Unity.Mathematics;
using UnityEngine;

public partial class Playground
{
    private IEnumerator UiDemo()
    {
        float t0 = Time.unscaledTime;
        while ((!_poseReady || _player == null || !_player.Ready) && Time.unscaledTime - t0 < 120f) yield return null;
        float tPose = Time.unscaledTime;
        bool legacy = UiTheme.Legacy;
        string dir = System.IO.Path.Combine(Application.persistentDataPath, legacy ? "UiDemo_legacy" : "UiDemo_new");
        System.IO.Directory.CreateDirectory(dir);
        var hud = FindAnyObjectByType<PlaygroundHud>();
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        SetGameMode(true);
        SunCycle.SetHours(SunCycle.NoonHours);
        VoxelEngine.Rendering.LightingDriver.ClockPaused = true;
        // The run's saved settings must not decide what the stills show.
        PlaygroundHud.DevLevel = 0;
        if (hud != null) { hud.DetailVisible = false; hud.StripVisible = true; }
        Minimap.Visible = true;
        Debug.Log($"[UiDemo] arm {(legacy ? "LEGACY" : "NEW")} -> {dir}");

        IEnumerator Wait(float s) { float ts = Time.unscaledTime; while (Time.unscaledTime - ts < s) yield return null; }
        // A still is only good in the beauty view at the asked size: a debug view
        // left on (a stray key at the Mac) is reset and said in the log.
        IEnumerator Still(string name)
        {
            if (RaymarchFeature.UseDebugViewOverride)
            {
                Debug.Log($"[UiDemo] {name}: debug view {RaymarchFeature.DebugViewOverride} was on -- reset (a key was pressed during the run?)");
                RaymarchFeature.UseDebugViewOverride = false;
                yield return null;
                yield return null;
            }
            Debug.Log($"[UiDemo] {name}: screen {Screen.width}x{Screen.height}");
            yield return DemoShot(dir, name);
        }
        IEnumerator Shot(string name, float settle = 1.2f)
        {
            yield return Wait(settle);
            yield return Still(name);
        }
        void Look() { SettingsMenu.Close(); PlaytestMenu.Close(); CloseInventory(); _cam?.DebugSetCaptured(true); }

        yield return Wait(15f);
        yield return YardGo(YardView.Front, false);
        yield return Wait(12f);
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return Wait(3f);
        PlaytestCardUntil = 0f;
        UiToast.Clear();

        // 1. The screen as a session opens (mouse not captured yet).
        yield return Shot("01_start");
        // 2. Playing.
        _showHelp = false;
        Look();
        _status = "place size 4 voxels = 0.4 m cube";
        UiToast.Clear();
        yield return Shot("02_play");
        // 3. A dig: the pickup message.
        PlaytestGiveAll();
        UiToast.Clear();
        _status = "+64 loam  (now 5,064)  stone pick";
        yield return Shot("03_pickup", 0.8f);
        UiToast.Clear();
        // 4/5. F1's levels.
        PlaygroundHud.DevLevel = 1;
        yield return Shot("04_f1_line");
        PlaygroundHud.DevLevel = 2;
        if (hud != null && legacy) hud.DetailVisible = true;
        yield return Shot("05_f1_full", 2f);
        PlaygroundHud.DevLevel = 0;
        if (hud != null) hud.DetailVisible = false;
        // 6-9. The menus.
        SettingsMenu.Open();
        _cam?.DebugSetCaptured(false);
        yield return Shot("06_f6_settings");
        Look();
        InventoryOpen = true; _invPick = -1;
        yield return Shot("07_e_inventory");
        Look();
        PlaytestMenu.Open();
        yield return Shot("08_f7_playtest", 2.5f);
        Look();
        _showHelp = true;
        yield return Shot("09_f2_help");
        _showHelp = false;
        PlaytestCardUntil = 0f;
        UiToast.Clear();

        // 10. Climbing the yard's wall (stamina bar, mode hint).
        int3 o = _yardOrigin;
        var m = _player.Motor;
        _mode = MoveMode.Walk;
        float3 wallFoot = new float3(o.x + 120, o.y + 1, o.z + 24) * 0.1f;
        m.Teleport(wallFoot);
        var cam = Camera.main;
        float yaw = 180f;
        var push = MotorInput.FromLook(new float2(0f, 1f), yaw, 0f);
        float tc = Time.unscaledTime;
        while (Time.unscaledTime - tc < 12f && !(m.Climbing && m.PositionM.y > wallFoot.y + 2.5f))
        {
            _cam?.SetLook(yaw, -35f);
            _demoInput = push;
            yield return null;
        }
        Debug.Log($"[UiDemo] climb: climbing {m.Climbing}, +{m.PositionM.y - wallFoot.y:F1} m, stamina {m.StaminaS:F1} s");
        _demoInput = push;
        yield return new WaitForEndOfFrame();
        yield return Still("10_climbing");

        // 11. Under water (breath bar): the yard pool is only 1 m, so a 2.6 m marble tank on the open pad.
        int3 tank = new int3(o.x + 60, o.y + 1, o.z + 66);
        _edits.SetBox(tank, tank + new int3(15, 25, 15), PlaytestYard.Marble);
        _edits.SetBox(tank + new int3(2, 0, 2), tank + new int3(13, 25, 13), Materials.Water);
        yield return Wait(1f);
        m.Teleport(new float3(tank.x + 8, tank.y, tank.z + 11) * 0.1f);
        float tw = Time.unscaledTime;
        while (Time.unscaledTime - tw < 4f)
        {
            _cam?.SetLook(yaw, -10f);
            _demoInput = new MotorInput { DownHeld = true, ForwardXZ = push.ForwardXZ };
            yield return null;
        }
        Debug.Log($"[UiDemo] tank: swimming {m.Swimming}, air {(_vitals != null ? _vitals.OxygenS : -1f):F1} s");
        _demoInput = new MotorInput { DownHeld = true, ForwardXZ = push.ForwardXZ };
        yield return Still("11_underwater");

        // 12. Low health on the pad.
        yield return YardGo(YardView.Front, false);
        yield return Wait(6f);
        PlaytestCardUntil = 0f;
        UiToast.Clear();
        _cam?.DebugSetCaptured(true);
        if (_vitals != null) { _vitals.Health = 22f; _vitals.SinceDamageS = 0f; }
        yield return Shot("12_low_health", 0.6f);

        // 13/14. 720p.
        Screen.SetResolution(1280, 720, FullScreenMode.Windowed);
        yield return Wait(3f);
        if (_vitals != null) { _vitals.Health = 22f; _vitals.SinceDamageS = 0f; }
        yield return Shot("13_720p_play", 0.6f);
        SettingsMenu.Open();
        _cam?.DebugSetCaptured(false);
        yield return Shot("14_720p_settings");
        Look();
        _showHelp = true;
        yield return Shot("15_720p_help");
        _showHelp = false;
        Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
        yield return Wait(2f);

        // 16. The dev map.
        DevMap.Toggle();
        yield return Shot("16_o_devmap", 12f);
        DevMap.Toggle();

        while (Time.unscaledTime - tPose < 90f) yield return null;
        Debug.Log($"[UiDemo] mem ({(legacy ? "LEGACY" : "NEW")}) at {Time.unscaledTime - tPose:F0} s after the pose: " + MemoryLedger.Step14Line().Trim());
        Debug.Log("[UiDemo] done");
        Application.Quit();
    }
}
