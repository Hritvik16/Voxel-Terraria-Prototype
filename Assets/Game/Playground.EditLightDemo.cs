// Assets/Game/Playground.EditLightDemo.cs
//
// -editlightdemo (task 270b1): an INTERACTIVE run (run-play.sh EXTRA="-editlightdemo"),
// fly camera, noon, sun behind the camera, no HUD. Then quits NORMALLY (Application.Quit:
// the shutdown path the task fixes), with the streamers still loading.
//   fluid_falling   a block of water dropped into a stone basin, mid-fall (the CA on the GPU)
//   torch_lit       a torch placed with SurvivalBuild.Place (PlacePrefab) in a stone alcove
//   torch_mined     the same view after SurvivalDig took it: the light must be gone
//   torch_set       the same torch placed with TrySetVoxel (the path that always lit): must look like torch_lit
// Shots: persistentDataPath/EditLightDemo/. The log lines carry the light counts, the applied
// fluid writes and the CA's debug counters.

using System.Collections;
using Unity.Mathematics;
using UnityEngine;

public partial class Playground
{
    private IEnumerator EditLightDemo()
    {
        float t0 = Time.unscaledTime;
        while (Time.unscaledTime - t0 < 25f || _player == null || !_player.Ready) yield return null;
        SetGameMode(true);
        _showHelp = false;
        _demoHideState = true;
        SunCycle.SetHours(SunCycle.NoonHours);
        VoxelEngine.Rendering.LightingDriver.ClockPaused = true;
        string dir = System.IO.Path.Combine(Application.persistentDataPath, "EditLightDemo");
        System.IO.Directory.CreateDirectory(dir);
        if (_cam == null && Camera.main != null) _cam = Camera.main.GetComponent<PlaygroundFlyCamera>();
        _mode = MoveMode.Fly;
        DebugHideUi = true;
        var camT = Camera.main.transform;
        float side = SunCycle.Direction.z >= 0f ? 1f : -1f;   // the camera stands on this z side (the sun's)

        IEnumerator Hold(Vector3 camM, Vector3 atM, float seconds)
        {
            Vector3 look = atM - camM;
            _cam?.SetLook(math.degrees(math.atan2(look.x, look.z)), -math.degrees(math.atan2(look.y, new Vector2(look.x, look.z).magnitude)));
            float tw = Time.unscaledTime;
            do { camT.position = camM; yield return null; } while (Time.unscaledTime - tw < seconds);
        }

        // A floor on cleared ground, 5 m from the start, on the side away from the sun.
        int3 f = CoordMath.WorldToVoxel(_player.Motor.PositionM);
        int zNear = f.z - (int)side * 50;                                 // the stage's edge nearest the camera
        int3 c = new int3(f.x, SurfaceYAt(f.x, zNear) + 1, zNear - (int)side * 20);   // stage centre, floor level
        for (int z = c.z - 24; z <= c.z + 24; z += 4)
        for (int x = c.x - 40; x <= c.x + 40; x += 4)
            c.y = math.max(c.y, SurfaceYAt(x, z) + 1);
        int written = 0;
        int camZ = c.z + (int)side * 90;
        written += _edits.SetBox(new int3(c.x - 45, c.y, math.min(c.z - 24, camZ)), new int3(c.x + 45, c.y + 45, math.max(c.z + 24, camZ)), Materials.Air);
        written += _edits.SetBox(c + new int3(-42, -4, -24), c + new int3(42, -1, 24), Materials.Stone);
        // Left: the basin (rim 4 voxels). Right: the alcove, 24 wide, 22 tall, 30 deep, open toward the camera.
        int3 bas = c + new int3(-22, 0, 0);
        written += _edits.SetBox(bas + new int3(-16, 0, -16), bas + new int3(16, 4, 16), Materials.Stone);
        written += _edits.SetBox(bas + new int3(-14, 0, -14), bas + new int3(14, 4, 14), Materials.Air);
        int3 alc = c + new int3(22, 0, 0);
        written += _edits.SetBox(alc + new int3(-15, 0, -20), alc + new int3(15, 25, 20), Materials.Stone);
        written += _edits.SetBox(alc + new int3(-12, 0, -17), alc + new int3(12, 17, 17), Materials.Air);
        // the front: closed but for a 22 x 16 window (daylight in, no direct sun at the back)
        int zf = alc.z + (int)side * 18, zo = alc.z + (int)side * 20;
        written += _edits.SetBox(new int3(alc.x - 11, alc.y, math.min(zf, zo)), new int3(alc.x + 11, alc.y + 16, math.max(zf, zo)), Materials.Air);
        Debug.Log($"[EditLightDemo] stage at {c}, sun side z {side:F0}, {written} voxels written");
        var lights = RaymarchFeature.Lights;

        // ---- 1. the GPU fluid ----
        Vector3 basM = new Vector3(bas.x * 0.1f, bas.y * 0.1f + 0.6f, bas.z * 0.1f);
        Vector3 basCam = basM + new Vector3(0.8f, 2.2f, side * 5f);
        yield return Hold(basCam, basM, 6f);
        long ap0 = _readback.AppliedVoxelWrites;
        int water = _edits.SetBox(bas + new int3(-7, 14, -7), bas + new int3(7, 26, 7), Materials.Water);
        yield return Hold(basCam, basM, 2.2f);
        long ap1 = _readback.AppliedVoxelWrites;
        yield return DemoShot(dir, "fluid_falling");
        Debug.Log($"[EditLightDemo] water {water} voxels; GPU fluid writes applied {ap1 - ap0} at the shot; CA: {_fluid.DebugDump()}");
        yield return Hold(basCam, basM, 3f);
        yield return DemoShot(dir, "fluid_later");
        Debug.Log($"[EditLightDemo] GPU fluid writes applied {_readback.AppliedVoxelWrites - ap0} at fluid_later; CA: {_fluid.DebugDump()}");

        // ---- 2. the torch, through the survival path ----
        int3 tv = new int3(alc.x + 4, alc.y + 7, alc.z - (int)side * 5);
        _edits.SetBox(new int3(tv.x, alc.y, tv.z), tv - new int3(0, 1, 0), Materials.Sandstone);   // a post: light reaches every wall
        Vector3 at = new Vector3(alc.x * 0.1f, tv.y * 0.1f, tv.z * 0.1f);
        Vector3 cam = new Vector3(alc.x * 0.1f, alc.y * 0.1f + 0.9f, alc.z * 0.1f + side * 2.4f);
        yield return Hold(cam, at, 3f);
        int slot = 0;
        _inv.Clear();
        _inv.Add(Materials.Torch, 5);
        while (slot < Inventory.SlotCount && (_inv.IsEmpty(slot) || _inv.ItemAt(slot) != Materials.Torch)) slot++;
        int before = lights != null ? lights.RegisteredCount : -1;
        var r = SurvivalBuild.Place(_edits, _store, _inv, slot, tv, 1);
        int lit = lights != null ? lights.RegisteredCount : -1;
        yield return Hold(cam, at, 5f);
        yield return DemoShot(dir, "torch_lit");
        var dig = SurvivalDig(tv, 1, 100);
        int after = lights != null ? lights.RegisteredCount : -1;
        yield return Hold(cam, at, 5f);
        yield return DemoShot(dir, "torch_mined");
        bool setOk = _edits.TrySetVoxel(tv, Materials.Torch);
        yield return Hold(cam, at, 5f);
        yield return DemoShot(dir, "torch_set");
        int setLights = lights != null ? lights.RegisteredCount : -1;
        _edits.TrySetVoxel(tv, Materials.Air);
        Debug.Log($"[EditLightDemo] reference torch by TrySetVoxel {setOk}, lights {setLights}");
        Debug.Log($"[EditLightDemo] torch {r.Outcome} ({r.Placed} placed) at {tv}; lights {before} -> {lit} placed -> {after} mined (dig removed {dig.Removed}); " +
                  $"torch flood {VoxelEngine.Rendering.TorchFloodPool.Enabled}");

        // ---- 3. quit while the streamers work: 400 m away, a few frames, then the normal quit ----
        Vector3 away = cam + new Vector3(400f, 60f, 0f);
        yield return Hold(away, at, 4f);
        var sm = Phase4Bootstrapper.Streamer;
        Debug.Log($"[EditLightDemo] done; quitting with {sm.PendingLoads} chunk loads pending, {sm.InFlightLoads} in flight");
        Application.Quit();
    }
}
