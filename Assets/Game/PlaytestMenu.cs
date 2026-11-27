// Assets/Game/PlaytestMenu.cs
//
// TASK 267: the PLAYTEST menu (F7, or the button on the F6 settings menu). One
// panel, every row one click, so every feature can be tried without knowing
// keys or coordinates:
//
//   GO TO       every PlaytestStations kind, nearest first-found instance in THIS
//               world (distance shown; "none in this world" greyed with why)
//   TEST YARD   the yard beside the start (built through EditService on the
//               first click; Rebuild restores it), front / above / torches at night
//   PLAYER      Survival / Creative, give all items + the best pick, god mode,
//               fly (Tab), back to the start (R)
//   CLOCK       pause (P), noon (M), golden hour (N), midnight (L)
//   FEATURES    far band (C), torch light (flood / point lights), sun cache --
//               live switches that already existed; LOD shells shown (boot-time)
//
// Every row that has a key shows it. A Go-to row closes the menu so the mouse
// can be captured; the arrival shows a hint card for 8 s (what to try, keys).
// The actions live in Playground.Playtest.cs. Present only in play-settings runs
// (Playground.Start, like SettingsMenu): rigs and capture runs never have it.

using UnityEngine;

public class PlaytestMenu : MonoBehaviour
{
    public const KeyCode ToggleKey = KeyCode.F7;
    public static bool IsOpen { get; private set; }
    private static bool _wantOpen;

    private Playground _pg;
    private PlaytestStations.Station[] _st;
    private Texture2D _px;
    private GUIStyle _title, _small, _button, _cardTitle, _cardText;

    /// Opens the menu (F6's button, -playtest's start).
    public static void Open() { _wantOpen = true; }
    public static void Close() { IsOpen = false; _wantOpen = false; }

    public void Bind(Playground pg) => _pg = pg;

    void Update()
    {
        if (DevMap.IsOpen) { IsOpen = false; return; }
        bool open = IsOpen;
        if (_wantOpen) { _wantOpen = false; open = true; }
        else if (Input.GetKeyDown(ToggleKey)) open = !IsOpen;
        else if (IsOpen && Input.GetKeyDown(KeyCode.Escape)) open = false;
        if (open && !IsOpen)
        {
            SettingsMenu.Close();
            if (_pg != null) _st = _pg.PlaytestStationsNow();   // computed here, not in OnGUI (a one-off ~1 s at most)
        }
        IsOpen = open;
    }

    void OnDisable() => IsOpen = false;

    void OnGUI()
    {
        if (Playground.DebugHideUi || DevMap.IsOpen || _pg == null) return;
        GUI.depth = -11;
        float ui = Mathf.Max(1f, Screen.height / 1100f);
        Matrix4x4 prev = GUI.matrix;
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, Vector3.one * ui);
        float vw = Screen.width / ui, vh = Screen.height / ui;
        Styles();
        if (IsOpen) Panel(vw, vh);
        else if (Time.unscaledTime < Playground.PlaytestCardUntil) DrawCard(vw, vh);
        GUI.matrix = prev;
    }

    private void DrawCard(float vw, float vh)
    {
        const float w = 720f, h = 78f;
        var r = new Rect((vw - w) * 0.5f, vh - h - 150f, w, h);
        Fill(r, new Color(0.03f, 0.05f, 0.08f, 0.88f));
        Fill(new Rect(r.x, r.y, 3f, h), new Color(0.35f, 0.75f, 1f));
        GUI.Label(new Rect(r.x + 14f, r.y + 6f, w - 28f, 22f), $"<b>{Playground.PlaytestCardTitle}</b>   <color=#9fb6c9>F7: Playtest menu</color>", _cardTitle);
        GUI.Label(new Rect(r.x + 14f, r.y + 30f, w - 28f, 44f), Playground.PlaytestCardText, _cardText);
    }

    private void Panel(float vw, float vh)
    {
        const float w = 860f, h = 1000f;
        var r = new Rect((vw - w) * 0.5f, (vh - h) * 0.5f, w, h);
        Fill(r, new Color(0.03f, 0.05f, 0.08f, 0.96f));
        Fill(new Rect(r.x, r.y, w, 1f), new Color(1f, 1f, 1f, 0.25f));
        Fill(new Rect(r.x, r.yMax - 1f, w, 1f), new Color(1f, 1f, 1f, 0.25f));
        float x = r.x + 20f, y = r.y + 14f, cw = w - 40f;
        GUI.Label(new Rect(x, y, cw, 26f), "<b>PLAYTEST</b>   <color=#9fb6c9>F7 or Esc closes -- every row is one click; Go to closes the menu (click to look)</color>", _title);
        y += 32f;
        bool busy = _pg.PlaytestBusy;

        // ---- GO TO ----
        Section(x, ref y, "GO TO  <color=#9fb6c9>the nearest real one in this world, from its own map data; you land facing it, sun behind you</color>");
        var kinds = PlaytestStations.All;
        float bw = (cw - 12f) / 3f;
        for (int i = 0; i < kinds.Length; i++)
        {
            int col = i % 3;
            var k = kinds[i];
            bool have = _st != null && _st[i].found;
            string label = _st == null ? PlaytestStations.Label(k)
                         : have ? $"{PlaytestStations.Label(k)}  <color=#9fb6c9>{_st[i].distanceM:F0} m</color>"
                                : $"<color=#7d8790>{PlaytestStations.Label(k)} -- none here</color>";
            GUI.enabled = have && !busy;
            if (GUI.Button(new Rect(x + col * (bw + 6f), y, bw, 30f), label, _button)) { Close(); _pg.PlaytestGoTo(k); }
            GUI.enabled = true;
            if (col == 2 || i == kinds.Length - 1) y += 36f;
        }
        if (_st != null)
        {
            var none = new System.Text.StringBuilder();
            for (int i = 0; i < _st.Length; i++) if (!_st[i].found) none.Append($"{PlaytestStations.Label(kinds[i])}: {_st[i].what}.  ");
            if (none.Length > 0) { GUI.Label(new Rect(x, y, cw, 34f), $"<color=#9fb6c9>Not findable here: {none}</color>", _small); y += 34f; }
        }
        y += 6f;

        // ---- TEST YARD ----
        Section(x, ref y, "TEST YARD  <color=#9fb6c9>beside the start: pool, lava | water tray, 6 m wall, 12 m grapple pillar, sand pile, a dig cube per pick tier</color>");
        float yw = (cw - 18f) / 4f;
        GUI.enabled = !busy;
        if (GUI.Button(new Rect(x, y, yw, 30f), _pg.PlaytestYardBuilt ? "Go to the yard" : "Build + go to the yard", _button)) { Close(); _pg.PlaytestYardGo(Playground.YardView.Front, false); }
        if (GUI.Button(new Rect(x + (yw + 6f), y, yw, 30f), "View from above", _button)) { Close(); _pg.PlaytestYardGo(Playground.YardView.Above, false); }
        if (GUI.Button(new Rect(x + 2 * (yw + 6f), y, yw, 30f), "Torches at night", _button)) { Close(); _pg.PlaytestYardGo(Playground.YardView.TorchesAtNight, false); }
        if (GUI.Button(new Rect(x + 3 * (yw + 6f), y, yw, 30f), "Rebuild the yard", _button)) { Close(); _pg.PlaytestYardGo(Playground.YardView.Front, true); }
        GUI.enabled = true;
        y += 44f;

        // ---- PLAYER ----
        Section(x, ref y, "PLAYER");
        float pw = (cw - 30f) / 6f;
        float px = x;
        if (Pick(ref px, y, pw, "Survival", Playground.SurvivalMode)) Playground.SetGameMode(true);
        if (Pick(ref px, y, pw, "Creative", !Playground.SurvivalMode)) Playground.SetGameMode(false);
        if (Pick(ref px, y, pw, "Give all items", false)) _pg.PlaytestGiveAll();
        if (Pick(ref px, y, pw, Playground.GodMode ? "God mode ON" : "God mode off", Playground.GodMode)) _pg.PlaytestSetGod(!Playground.GodMode);
        if (Pick(ref px, y, pw, _pg.PlaytestFlying ? "Fly ON (Tab)" : "Fly off (Tab)", _pg.PlaytestFlying)) _pg.PlaytestToggleFly();
        GUI.enabled = !busy;
        if (Pick(ref px, y, pw, "Start (R)", false)) { Close(); _pg.PlaytestRespawn(); }
        GUI.enabled = true;
        y += 34f;
        GUI.Label(new Rect(x, y, cw, 34f), "<color=#9fb6c9>Survival: dig into the bag, place cubes (E bag, Q cube size, Z / X pick). Creative: free brushes, V pours the held fluid. " +
                                           "Give all: the emberstone pick + a stack of every block. God mode: no damage, no drowning, endless climb stamina.</color>", _small);
        y += 42f;

        // ---- CLOCK ----
        Section(x, ref y, $"CLOCK  <color=#9fb6c9>now {SunCycle.ClockString()}, sun {SunCycle.ElevationDegrees:F0} deg</color>");
        float kw = (cw - 18f) / 4f;
        px = x;
        bool paused = VoxelEngine.Rendering.LightingDriver.ClockPaused;
        if (Pick(ref px, y, kw, paused ? "Clock paused (P)" : "Clock running (P)", paused)) VoxelEngine.Rendering.LightingDriver.ClockPaused = !paused;
        if (Pick(ref px, y, kw, "Noon (M)", false)) SunCycle.SetHours(SunCycle.NoonHours);
        if (Pick(ref px, y, kw, "Golden hour (N)", false)) SunCycle.SetHours(SunCycle.GoldenHourHours);
        if (Pick(ref px, y, kw, "Midnight (L)", false)) SunCycle.SetHours(SunCycle.MidnightHours);
        y += 44f;

        // ---- FEATURES ----
        Section(x, ref y, "FEATURES  <color=#9fb6c9>live switches (this session; F6 saves graphics choices)</color>");
        var far = VoxelEngine.Rendering.FarField.Active;
        Toggle(x, ref y, "Far band (C)", far == null ? "not built this run" : "terrain past the 290 m window, to ~5.6 km",
               far != null, VoxelEngine.Rendering.FarField.RenderEnabled, v => VoxelEngine.Rendering.FarField.RenderEnabled = v);
        Toggle(x, ref y, "Torch light", "On: the flood (light round corners, ~12 m). Off: the old point lights.",
               true, VoxelEngine.Rendering.TorchFloodPool.Enabled, v => VoxelEngine.Rendering.TorchFloodPool.SetEnabled(v));
        Toggle(x, ref y, "Sun cache", "Cached sun shadows (task 256; -suncache). Same look, a cost switch.",
               true, RaymarchFeature.SunCacheOn, v => RaymarchFeature.SetSunCacheLive(v));
        GUI.Label(new Rect(x, y, cw, 22f), $"<b>LOD shells</b>   <color=#9fb6c9>this run: {(Phase4Bootstrapper.ShellsOn ? "On" : "Off")} -- chosen at start-up (F6 > LOD shells, next start)</color>", _small);
        y += 30f;

        // ---- status ----
        Fill(new Rect(x, y, cw, 1f), new Color(1f, 1f, 1f, 0.15f));
        y += 6f;
        GUI.Label(new Rect(x, y, cw, 40f), $"<color=#d8e4ee>{(busy ? "busy: " : "")}{_pg.PlaytestStatus}</color>", _small);
    }

    private void Section(float x, ref float y, string text)
    {
        GUI.Label(new Rect(x, y, 820f, 22f), $"<b>{text}</b>", _title);
        y += 26f;
    }

    private bool Pick(ref float x, float y, float w, string label, bool on)
    {
        Color old = GUI.backgroundColor;
        GUI.backgroundColor = on ? new Color(0.35f, 0.75f, 1f) : new Color(0.55f, 0.55f, 0.6f);
        bool c = GUI.Button(new Rect(x, y, w, 30f), on ? $"<b>{label}</b>" : label, _button);
        GUI.backgroundColor = old;
        x += w + 6f;
        return c;
    }

    private void Toggle(float x, ref float y, string title, string hint, bool live, bool now, System.Action<bool> set)
    {
        GUI.Label(new Rect(x, y + 4f, 170f, 24f), $"<b>{title}</b>", _small);
        float bx = x + 170f;
        GUI.enabled = live;
        if (Pick(ref bx, y, 80f, "On", live && now) && !now) set(true);
        if (Pick(ref bx, y, 80f, "Off", live && !now) && now) set(false);
        GUI.enabled = true;
        GUI.Label(new Rect(bx + 6f, y + 4f, 470f, 26f), $"<color=#b8c8d6>{hint}</color>", _small);
        y += 36f;
    }

    private void Styles()
    {
        if (_title != null) return;
        _title = new GUIStyle(GUI.skin.label) { fontSize = 15, richText = true, normal = { textColor = Color.white } };
        _small = new GUIStyle(GUI.skin.label) { fontSize = 12, richText = true, wordWrap = true, normal = { textColor = Color.white } };
        _button = new GUIStyle(GUI.skin.button) { fontSize = 13, richText = true };
        _cardTitle = new GUIStyle(_title) { fontSize = 15 };
        _cardText = new GUIStyle(_small) { fontSize = 14 };
    }

    private void Fill(Rect r, Color c)
    {
        if (_px == null) { _px = new Texture2D(1, 1); _px.SetPixel(0, 0, Color.white); _px.Apply(); }
        Color old = GUI.color;
        GUI.color = c;
        GUI.DrawTexture(r, _px);
        GUI.color = old;
    }
}
