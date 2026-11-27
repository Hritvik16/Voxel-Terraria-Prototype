// Assets/Game/Playground.PlaytestDemo.cs
//
// -playtestdemo (task 267): the Playtest hub's screenshots through the menu's
// own actions (PlaytestYardGo / GoToStation), noon with the clock paused, then quit:
//   yard_front, menu (UI on, the menu open), yard_above, yard_night (midnight,
//   the wall's torches), arrive_card (the first station with its hint card), then
//   every station found in this world, one still each (UI hidden).
// Memory (PREAMBLE rule 11): the STEP 14 ledger line at MEM_AT_S after the
// start pose, with the yard built. -playtestmemoff is the OFF arm: no yard, no
// menu opened, the same line at the same time, then quit.
//   ./run-play.sh EXTRA="-playtestdemo"   and   ./run-play.sh EXTRA="-playtestdemo -playtestmemoff"
// Shots: persistentDataPath/PlaytestDemo/<name>.png.

using System.Collections;
using UnityEngine;

public partial class Playground
{
    private const float PLAYTEST_MEM_AT_S = 90f;

    private IEnumerator PlaytestDemo()
    {
        float t0 = Time.unscaledTime;
        while ((!_poseReady || _player == null || !_player.Ready) && Time.unscaledTime - t0 < 120f) yield return null;
        float tPose = Time.unscaledTime;
        bool off = HasArg("-playtestmemoff");
        SunCycle.SetHours(SunCycle.NoonHours);
        VoxelEngine.Rendering.LightingDriver.ClockPaused = true;
        _showHelp = false;
        _demoHideState = true;
        GodMode = true;   // no deaths between the stills (a lava pond, a summit landing)
        string dir = System.IO.Path.Combine(Application.persistentDataPath, "PlaytestDemo");
        System.IO.Directory.CreateDirectory(dir);
        Debug.Log($"[PlaytestDemo] arm {(off ? "OFF (no yard, no menu)" : "ON")}; pose ready after {tPose - t0:F0} s");

        if (!off)
        {
            while (Time.unscaledTime - tPose < 20f) yield return null;
            yield return YardGo(YardView.Front, false);
        }
        while (Time.unscaledTime - tPose < PLAYTEST_MEM_AT_S) yield return null;
        Debug.Log($"[PlaytestDemo] mem at {PLAYTEST_MEM_AT_S:F0} s ({(off ? "OFF" : "ON, yard built")}): " + MemoryLedger.Step14Line().Trim());
        if (off) { Debug.Log("[PlaytestDemo] done"); Application.Quit(); yield break; }

        IEnumerator Settle(float s) { float ts = Time.unscaledTime; while (Time.unscaledTime - ts < s) yield return null; }
        IEnumerator Still(string name)
        {
            DebugHideUi = true;
            yield return Settle(1f);
            yield return DemoShot(dir, name);
            DebugHideUi = false;
        }

        // the yard (already built and standing in front of it)
        yield return Settle(4f);
        yield return Still("yard_front");
        // the menu open over the yard view
        PlaytestMenu.Open();
        yield return Settle(3f);
        yield return DemoShot(dir, "menu");
        PlaytestMenu.Close();
        yield return YardGo(YardView.Above, false);
        yield return Settle(6f);
        yield return Still("yard_above");
        yield return YardGo(YardView.TorchesAtNight, false);
        yield return Settle(8f);
        yield return Still("yard_night");
        SunCycle.SetHours(SunCycle.NoonHours);

        var all = PlaytestStationsNow();
        bool first = true;
        int shots = 0;
        for (int i = 0; all != null && i < all.Length; i++)
        {
            var st = all[i];
            if (!st.found) { Debug.Log($"[PlaytestDemo] {st.kind}: none in this world ({st.what})"); continue; }
            yield return GoToStation(st, SunCycle.NoonHours, true, 60f);
            if (first)
            {
                first = false;
                yield return Settle(4f);
                yield return DemoShot(dir, "arrive_card");   // the hint card (8 s), as the player sees it
            }
            yield return Settle(10f);
            yield return Still($"st_{shots:00}_{st.kind}");
            shots++;
            Debug.Log($"[PlaytestDemo] {st.kind} shot; mem " + MemoryLedger.Step14Line().Trim());
        }
        Debug.Log($"[PlaytestDemo] {shots} station stills; final mem " + MemoryLedger.Step14Line().Trim());
        Debug.Log("[PlaytestDemo] done");
        Application.Quit();
    }
}
