// Assets/Game/Playground.Hud.cs
//
// Task 268: the decluttered play screen. Layout rules:
//   default   crosshair, hotbar + the held item's name, a bar ONLY while it is
//             not full or in use (health, breath, stamina, dash), a short mode
//             hint only while that mode is on, the minimap, one toast area.
//   F1        off -> compact dev line -> full dev overlay (state panel here,
//             the perf panel in PlaygroundHud).
//   F2        key reference from KeyTable.
// UiTheme.Legacy (rigs, capture runs, -hudlegacy 1) keeps the old drawing.

using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Unity.Mathematics;
using UnityEngine;

public partial class Playground
{
    private const float HUD_SLOT = 56f, HUD_PAD = 6f, HUD_BOTTOM = 16f;
    private string _toastSeen;
    private bool _introShown;

    /// Status lines that are debug readout, not news for the player: they stay
    /// in the dev overlay only.
    private static readonly string[] ToastSkip = { "arena at", "digging with", "placing ", "standing ", "locating", "capture:", "scrubbing" };

    /// A new status line becomes a toast; coordinates are left out of it.
    private void WatchStatusForToasts()
    {
        if (_poseReady && !_introShown)   // once: where the keys are now that no panel opens by itself
        {
            _introShown = true;
            _toastSeen = _status;
            UiToast.Push("<b>F2</b> controls     <b>F6</b> settings     <b>F7</b> playtest");
        }
        if (ReferenceEquals(_status, _toastSeen)) return;
        _toastSeen = _status;
        if (!_poseReady || string.IsNullOrEmpty(_status)) return;
        foreach (string s in ToastSkip) if (_status.StartsWith(s)) return;
        string t = Regex.Replace(_status, @"\s*(at|above)?\s*int3\([^)]*\)", "");
        int cut = t.IndexOf(" -- ", System.StringComparison.Ordinal);
        if (cut > 0 && t.Length > 80 && !t.StartsWith("<")) t = t.Substring(0, cut);
        if (t.Length > 120 && !t.StartsWith("<")) t = t.Substring(0, 117) + "...";
        UiToast.Push(t);
    }

    private void DrawPlayHud()
    {
        Matrix4x4 prev = UiTheme.Begin(out float vw, out float vh);
        WatchStatusForToasts();

        bool menu = SettingsMenu.IsOpen || PlaytestMenu.IsOpen;
        DrawPlayHotbar(vw, vh);
        DrawPlayBars(vw, vh);
        DrawPlayDeath(vw, vh);
        if (PlaygroundHud.DevLevel >= 2 && !menu) DrawDevState(vh);
        if (!menu)
        {
            if (_cam != null && !_cam.Captured && !InventoryOpen)
                UiTheme.Chip(vw * 0.5f, vh * 0.5f + 34f, "<b>Click</b> to look around   <color=" + UiTheme.DimTag + ">Esc releases</color>");
            UiToast.Draw(vw, 56f);
        }
        if (SurvivalMode && InventoryOpen && !menu) DrawPlayInventory(vw, vh);
        else if (_showHelp && !menu) DrawPlayHelp(vw, vh);
        GUI.matrix = prev;
    }

    private static float HotbarTop(float vh) => vh - HUD_SLOT - HUD_BOTTOM;

    private void DrawPlayHotbar(float vw, float vh)
    {
        int n = SurvivalMode ? Inventory.HotbarSize : _brushes.Length;
        float total = n * (HUD_SLOT + HUD_PAD) - HUD_PAD;
        float x0 = (vw - total) * 0.5f, y0 = HotbarTop(vh);
        UiTheme.Box(new Rect(x0 - 8f, y0 - 8f, total + 16f, HUD_SLOT + 16f));
        for (int i = 0; i < n; i++)
        {
            var r = new Rect(x0 + i * (HUD_SLOT + HUD_PAD), y0, HUD_SLOT, HUD_SLOT);
            if (SurvivalMode) DrawPlaySlot(r, i, i == _inv.Selected, $"{i + 1}");
            else
            {
                SlotFrame(r, i == _brush);
                UiTheme.Fill(new Rect(r.x + 13f, r.y + 15f, r.width - 26f, r.height - 26f), MaterialSwatch(_brushes[i]), 4f);
                UiTheme.Label(new Rect(r.x + 5f, r.y + 2f, 20f, 16f), $"{i + 1}", UiTheme.Small, TextAnchor.MiddleLeft, UiTheme.Dim);
            }
        }

        // What is in the hand, one line. A refused click says why, in place.
        string caption;
        if (SurvivalMode)
        {
            bool empty = _inv.IsEmpty(_inv.Selected);
            byte held = _inv.ItemAt(_inv.Selected);
            int e = SurvivalBuild.CubeEdges[_edgeIndex];
            string size = empty ? "" : Items.PlacesSingleVoxel(held) ? "   1 voxel" : $"   {e * 0.1f:0.0} m cube";
            caption = $"<b>{(empty ? "Empty hand" : Items.Name(held))}</b><color={UiTheme.DimTag}>{size}   {HeldPick.Pick.Name}</color>";
        }
        else caption = $"<b>{_brushNames[_brush]}</b><color={UiTheme.DimTag}>   {EditService.Tiers[_tier].Name}   Creative</color>";
        bool refused = _act == Act.Refused && _actAge < 0.6f;
        if (refused) caption = $"<color=#ff6152><b>{(_digRefused ? "Too hard for this pick" : "Cannot place there")}</b></color>";
        UiTheme.Chip(vw * 0.5f, y0 - 40f, caption, 1f, UiTheme.Small);
    }

    private void SlotFrame(Rect r, bool selected)
    {
        UiTheme.Fill(r, UiTheme.Control, 6f);
        if (selected) UiTheme.Outline(r, UiTheme.Accent, 2f, 6f);
    }

    private void DrawPlaySlot(Rect r, int i, bool selected, string key)
    {
        SlotFrame(r, selected);
        if (!_inv.IsEmpty(i))
        {
            UiTheme.Fill(new Rect(r.x + 13f, r.y + 12f, r.width - 26f, r.height - 26f), MaterialSwatch(_inv.ItemAt(i)), 4f);
            int c = _inv.CountAt(i);
            string count = c >= 10000 ? $"{c / 1000}k" : c.ToString();
            UiTheme.Label(new Rect(r.x, r.yMax - 17f, r.width - 5f, 16f), $"<b>{count}</b>", UiTheme.Small, TextAnchor.MiddleRight);
        }
        if (key != null) UiTheme.Label(new Rect(r.x + 5f, r.y + 2f, 20f, 16f), key, UiTheme.Small, TextAnchor.MiddleLeft, UiTheme.Dim);
    }

    /// The bars, stacked upward above the held-item line, each only while it
    /// matters.
    private void DrawPlayBars(float vw, float vh)
    {
        const float w = 240f, h = 18f, step = 24f;
        float x = (vw - w) * 0.5f, y = HotbarTop(vh) - 40f - step;
        var c = PlayerConfig.Active;

        if (_vitals != null && SurvivalMode && _moveAbilities && !_vitals.Dead && _mode == MoveMode.Walk)
        {
            if (_vitals.Health < c.maxHealth - 0.5f)
            {
                float f = c.maxHealth > 0f ? _vitals.Health / c.maxHealth : 0f;
                UiTheme.Bar(new Rect(x, y, w, h), f, f > 0.25f ? UiTheme.Health : UiTheme.Bad,
                            $"Health  {math.ceil(_vitals.Health):F0} / {c.maxHealth:F0}");
                y -= step;
            }
            if (_vitals.OxygenS < c.oxygenSeconds - 1e-3f)
            {
                float f = c.oxygenSeconds > 0f ? _vitals.OxygenS / c.oxygenSeconds : 0f;
                UiTheme.Bar(new Rect(x, y, w, h), f, UiTheme.Breath,
                            _vitals.OxygenS > 0f ? $"Breath  {math.ceil(_vitals.OxygenS):F0} s" : "Drowning!");
                y -= step;
            }
        }

        if (!_moveAbilities || _mode != MoveMode.Walk || _player == null || _player.Motor == null) return;
        var m = _player.Motor;
        var mc = m.Config;
        if (mc.climbStaminaS > 0f && (m.Climbing || m.WallRunning || m.StaminaS < mc.climbStaminaS - 1e-3f))
        {
            float f = m.StaminaS / mc.climbStaminaS;
            UiTheme.Bar(new Rect(x, y, w, h), f, f > 0.25f ? UiTheme.Stamina : UiTheme.Bad,
                        $"Stamina{(m.Resting && f < 1f ? "  resting" : "")}");
            y -= step;
        }
        if (mc.dashCooldownS > 0f && m.DashCooldownS > 0.02f)
        {
            UiTheme.Bar(new Rect(x, y, w, h), 1f - m.DashCooldownS / mc.dashCooldownS, UiTheme.Dim, "Dash");
            y -= step;
        }

        string hint = MoveHint(m);
        if (hint.Length > 0) UiTheme.Chip(vw * 0.5f, y - 6f, hint, 1f, UiTheme.Small);
    }

    /// What the body is doing and the keys for it; empty while just walking.
    private string MoveHint(PlayerMotor m)
    {
        string K(string k) => $"<color={UiTheme.AccentTag}><b>{k}</b></color>";
        string hook = HookState(m);
        if (hook.Length > 0) return hook;
        if (m.Swimming) return $"Swimming   {K("Space")} up   {K("Ctrl")} down";
        if (m.Climbing) return $"Climbing   {K("W")} up   {K("Ctrl")} down   release {K("W")} to drop";
        if (m.WallRunning) return $"Wall-run   {K("Space")} wall-jump   {K("Ctrl")} drop";
        if (m.Sliding) return $"Sliding   {K("Space")} to scramble";
        if (m.Gliding) return $"Gliding   {K("S")} brake   release {K("Space")} to drop";
        if (!m.Grounded && m.WallJumpReady) return $"{K("Space")} wall-jump";
        return "";
    }

    private void DrawPlayDeath(float vw, float vh)
    {
        if (_vitals == null || !SurvivalMode || !_moveAbilities) return;
        var c = PlayerConfig.Active;
        if (_vitals.LastHitAgeS < 0.45f && !_vitals.Dead)
            UiTheme.Fill(new Rect(0, 0, vw, vh), new Color(0.85f, 0.05f, 0.02f, 0.28f * (1f - _vitals.LastHitAgeS / 0.45f)));
        if (!_vitals.Dead) return;
        UiTheme.Fill(new Rect(0, 0, vw, vh), new Color(0.25f, 0f, 0f, 0.6f));
        var r = new Rect(vw * 0.5f - 230f, vh * 0.5f - 66f, 460f, 132f);
        UiTheme.Box(r, true);
        float left = math.max(0f, c.respawnDelayS - _vitals.DeadForS);
        UiTheme.Label(new Rect(r.x, r.y + 14f, r.width, 34f), "<b>You died</b>", UiTheme.Title, TextAnchor.MiddleCenter, UiTheme.Bad);
        UiTheme.Label(new Rect(r.x, r.y + 56f, r.width, 24f), DeathCause(), UiTheme.Body, TextAnchor.MiddleCenter);
        UiTheme.Label(new Rect(r.x, r.y + 90f, r.width, 22f), $"Back to the start in {math.ceil(left):F0} s. You keep everything.",
                      UiTheme.Small, TextAnchor.MiddleCenter, UiTheme.Dim);
    }

    private void DrawPlayInventory(float vw, float vh)
    {
        const float slot = 64f, pad = 6f;
        float gridW = 9 * (slot + pad) - pad;
        float w = gridW + 2 * UiTheme.Pad + 8f, h = 4 * (slot + pad) + 160f;
        var r = new Rect((vw - w) * 0.5f, (vh - h) * 0.5f - 40f, w, h);
        UiTheme.Box(r, true);
        float x0 = r.x + UiTheme.Pad + 4f;
        UiTheme.Label(new Rect(x0, r.y + 10f, gridW, 30f), "<b>Inventory</b>", UiTheme.Title);
        UiTheme.Label(new Rect(x0, r.y + 10f, gridW, 30f), "E or Esc closes   click two slots to swap", UiTheme.Small, TextAnchor.MiddleRight, UiTheme.Dim);
        float y = r.y + 50f;
        UiTheme.Header(x0, ref y, gridW, "Backpack", "counts are voxels (0.1 m)");
        float yBack = y;
        float yHot = yBack + 3 * (slot + pad) + 40f;
        float hy = yHot - 34f;
        UiTheme.Header(x0, ref hy, gridW, "Hotbar", "1 - 9");
        Event ev = Event.current;
        int hover = -1;
        for (int i = 0; i < Inventory.SlotCount; i++)
        {
            bool hot = i < Inventory.HotbarSize;
            int col = hot ? i : (i - Inventory.HotbarSize) % 9;
            int row = hot ? 0 : (i - Inventory.HotbarSize) / 9;
            var sr = new Rect(x0 + col * (slot + pad), hot ? yHot : yBack + row * (slot + pad), slot, slot);
            DrawPlaySlot(sr, i, i == _invPick || (hot && i == _inv.Selected && _invPick < 0), hot ? $"{i + 1}" : null);
            if (sr.Contains(ev.mousePosition)) { hover = i; UiTheme.Outline(sr, UiTheme.Text, 1f, 6f); }
            if (ev.type == EventType.MouseDown && sr.Contains(ev.mousePosition))
            {
                if (ev.button == 1 && hot) SelectSlot(i);
                else if (_invPick < 0) { if (!_inv.IsEmpty(i)) _invPick = i; }
                else { _inv.Swap(_invPick, i); _invPick = -1; _invDirty = true; }
                ev.Use();
            }
        }

        // The item under the mouse (else the held one), by name.
        int show = hover >= 0 ? hover : _inv.Selected;
        string line = _inv.IsEmpty(show) ? "empty slot"
            : $"<b>{Items.Name(_inv.ItemAt(show))}</b>   {_inv.Count(_inv.ItemAt(show)):N0} in the bag";
        if (_lostTotal > 0) line += $"   <color=#ff6152>lost to a full bag: {_lostTotal:N0}</color>";
        UiTheme.Label(new Rect(x0, yHot + slot + 8f, gridW, 24f), line, UiTheme.Body);
    }

    private void DrawPlayHelp(float vw, float vh)
    {
        const float colW = 540f, keyW = 150f, rowH = 21f, headH = 28f, groupGap = 8f;
        float Column(string[] groups)
        {
            float t = 0f;
            foreach (string g in groups)
            {
                t += headH + groupGap;
                foreach (var e in KeyTable.All) if (e.Group == g && KeyTable.Shown(e, SurvivalMode)) t += rowH;
            }
            return t;
        }
        float w = colW * 2 + 3 * UiTheme.Pad + 8f;
        float h = Mathf.Max(Column(KeyTable.LeftGroups), Column(KeyTable.RightGroups)) + 62f;
        var r = new Rect((vw - w) * 0.5f, Mathf.Max(8f, (vh - h) * 0.5f - 20f), w, h);
        UiTheme.Box(r, true);
        UiTheme.Label(new Rect(r.x + 18f, r.y + 10f, 300f, 30f), "<b>Controls</b>", UiTheme.Title);
        UiTheme.Label(new Rect(r.x, r.y + 10f, r.width - 18f, 30f),
                      $"{(SurvivalMode ? "Survival" : "Creative")} mode (F6 switches)   F2 closes", UiTheme.Small, TextAnchor.MiddleRight, UiTheme.Dim);
        for (int side = 0; side < 2; side++)
        {
            float x = r.x + 18f + side * (colW + UiTheme.Pad), y = r.y + 50f;
            foreach (string g in side == 0 ? KeyTable.LeftGroups : KeyTable.RightGroups)
            {
                UiTheme.Header(x, ref y, colW - 12f, g);
                foreach (var e in KeyTable.All)
                {
                    if (e.Group != g || !KeyTable.Shown(e, SurvivalMode)) continue;
                    UiTheme.Label(new Rect(x, y, keyW, rowH), "<b>" + e.Keys + "</b>", UiTheme.Small);
                    UiTheme.Label(new Rect(x + keyW, y, colW - keyW, rowH), e.Action, UiTheme.Small, TextAnchor.MiddleLeft, UiTheme.Dim);
                    y += rowH;
                }
                y += groupGap;
            }
        }
    }

    /// F1's full level: the live engine readout (the old bottom-left panel) plus
    /// mode and status, below the compact line.
    private void DrawDevState(float vh)
    {
        string text = $"<b>{(_mode == MoveMode.Walk ? "WALK" : "FLY")}</b>   {_status}\n\n" + DevStateText();
        const float w = 660f;
        float h = UiTheme.Height(text, UiTheme.Small, w - 2 * UiTheme.Pad) + 2 * UiTheme.Pad;
        var r = new Rect(12f, 50f, w, Mathf.Min(h, vh - 170f));
        UiTheme.Box(r);
        UiTheme.Label(new Rect(r.x + UiTheme.Pad, r.y + UiTheme.Pad, w - 2 * UiTheme.Pad, r.height - UiTheme.Pad),
                      text, UiTheme.Small, TextAnchor.UpperLeft, UiTheme.Text, true);
    }
}
