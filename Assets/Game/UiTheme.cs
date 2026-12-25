// Assets/Game/UiTheme.cs
//
// Task 268: the ONE look of the in-play UI -- one font, three sizes, one panel
// colour with transparency, one accent, one padding and corner radius. The HUD,
// hotbar, bars, inventory, F2 help, F6 settings, F7 playtest, the minimap and
// the dev map all draw through it; none keeps its own colours or sizes.
//
// Legacy = true draws the pre-268 UI instead. It is the default, so rigs,
// capture runs and the other scenes look as before; an interactive play run
// clears it (Playground.Start) unless -hudlegacy 1.
//
// IMGUI, like the old UI: no canvas, no assets, one 1x1 white texture.

using System.Collections.Generic;
using UnityEngine;

public static class UiTheme
{
    public static bool Legacy = true;

    // ---- sizes, in reference pixels (1080 rows) ----
    public const int Small = 13, Body = 16, Title = 22;
    public const float Pad = 14f, Radius = 8f, Gap = 6f, Row = 30f;

    // ---- colours ----
    public static readonly Color Panel = new Color(0.055f, 0.070f, 0.095f, 0.78f);
    public static readonly Color PanelSolid = new Color(0.055f, 0.070f, 0.095f, 0.95f);
    public static readonly Color Control = new Color(1f, 1f, 1f, 0.08f);
    public static readonly Color Hover = new Color(1f, 1f, 1f, 0.17f);
    public static readonly Color Line = new Color(1f, 1f, 1f, 0.12f);
    public static readonly Color Accent = new Color(1f, 0.76f, 0.28f, 1f);
    public static readonly Color OnAccent = new Color(0.09f, 0.07f, 0.03f, 1f);
    public static readonly Color Text = new Color(0.94f, 0.95f, 0.97f, 1f);
    public static readonly Color Dim = new Color(0.64f, 0.70f, 0.78f, 1f);
    public static readonly Color Bad = new Color(1f, 0.38f, 0.32f, 1f);
    public static readonly Color Health = new Color(0.90f, 0.27f, 0.25f, 1f);
    public static readonly Color Breath = new Color(0.38f, 0.72f, 1f, 1f);
    public static readonly Color Stamina = new Color(0.55f, 0.88f, 0.45f, 1f);
    public const string DimTag = "#a3b3c7", AccentTag = "#ffc247";

    private static Texture2D _px;
    private static Font _font;
    private static readonly Dictionary<int, GUIStyle> _styles = new Dictionary<int, GUIStyle>();

    /// Screen pixels per reference pixel. Never under 0.85, so 720p stays readable.
    public static float Scale => Mathf.Max(0.85f, Screen.height / 1080f);

    /// Scales IMGUI to reference pixels; returns the matrix to restore and the
    /// view size in reference pixels.
    public static Matrix4x4 Begin(out float vw, out float vh)
    {
        Matrix4x4 prev = GUI.matrix;
        float s = Scale;
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, Vector3.one * s);
        vw = Screen.width / s;
        vh = Screen.height / s;
        return prev;
    }

    /// The project renders in linear space and IMGUI textures are not converted
    /// for it, so a colour is converted here (as DevMap.Box does).
    private static Texture2D Px
    {
        get
        {
            if (_px == null) { _px = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave }; _px.SetPixel(0, 0, Color.white); _px.Apply(); }
            return _px;
        }
    }

    private static Color Shown(Color c) =>
        QualitySettings.activeColorSpace == ColorSpace.Linear ? c.linear : c;

    public static void Fill(Rect r, Color c, float radius = 0f)
    {
        if (Event.current.type != EventType.Repaint) return;
        GUI.DrawTexture(r, Px, ScaleMode.StretchToFill, true, 0f, Shown(c) * GUI.color, 0f, radius);
    }

    public static void Outline(Rect r, Color c, float width, float radius = Radius)
    {
        if (Event.current.type != EventType.Repaint) return;
        GUI.DrawTexture(r, Px, ScaleMode.StretchToFill, true, 0f, Shown(c) * GUI.color, width, radius);
    }

    public static void Box(Rect r, bool solid = false) => Fill(r, solid ? PanelSolid : Panel, Radius);

    private static GUIStyle Style(int size, TextAnchor anchor, bool wrap)
    {
        int key = size * 1000 + (int)anchor * 2 + (wrap ? 1 : 0);
        if (_styles.TryGetValue(key, out var st) && st != null) return st;
        if (_font == null) _font = Font.CreateDynamicFontFromOSFont(new[] { "Avenir Next", "Helvetica Neue", "Arial" }, Body);
        st = new GUIStyle(GUI.skin.label)
        {
            font = _font, fontSize = size, alignment = anchor, wordWrap = wrap, richText = true,
            clipping = TextClipping.Overflow, padding = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0),
        };
        st.normal.textColor = Color.white;
        st.hover.textColor = Color.white;
        _styles[key] = st;
        return st;
    }

    public static void Label(Rect r, string text, int size = Body, TextAnchor anchor = TextAnchor.MiddleLeft,
                             Color? color = null, bool wrap = false)
    {
        Color old = GUI.contentColor;
        GUI.contentColor = color ?? Text;
        GUI.Label(r, text, Style(size, anchor, wrap));
        GUI.contentColor = old;
    }

    public static Vector2 Measure(string text, int size = Body) =>
        Style(size, TextAnchor.MiddleLeft, false).CalcSize(new GUIContent(text));

    public static float Height(string text, int size, float width) =>
        Style(size, TextAnchor.UpperLeft, true).CalcHeight(new GUIContent(text), width);

    /// A section header: small accent caps over a hairline.
    public static void Header(float x, ref float y, float w, string text, string note = null)
    {
        Label(new Rect(x, y, w, 20f), "<b>" + text.ToUpperInvariant() + "</b>", Small, TextAnchor.MiddleLeft, Accent);
        if (note != null) Label(new Rect(x, y, w, 20f), note, Small, TextAnchor.MiddleRight, Dim);
        Fill(new Rect(x, y + 22f, w, 1f), Line);
        y += 28f;
    }

    /// The one button: accent when selected, lighter under the mouse.
    public static bool Button(Rect r, string label, bool selected = false, bool enabled = true, int size = Small)
    {
        bool hover = enabled && r.Contains(Event.current.mousePosition);
        Fill(r, selected ? Accent : hover ? Hover : Control, 6f);
        if (hover) Outline(r, Accent, 1f, 6f);
        Label(r, selected ? "<b>" + label + "</b>" : label, size, TextAnchor.MiddleCenter,
              selected ? OnAccent : enabled ? Text : new Color(0.5f, 0.55f, 0.6f, 1f));
        if (!enabled) return false;
        return GUI.Button(r, GUIContent.none, GUIStyle.none);
    }

    /// A labelled bar: the label sits inside the track.
    public static void Bar(Rect r, float frac, Color fill, string label)
    {
        float rad = r.height * 0.5f;
        Fill(r, Panel, rad);
        frac = Mathf.Clamp01(frac);
        if (frac > 0f) Fill(new Rect(r.x + 2f, r.y + 2f, Mathf.Max(r.height - 4f, (r.width - 4f) * frac), r.height - 4f), new Color(fill.r, fill.g, fill.b, 0.75f), rad - 2f);
        Label(new Rect(r.x + 10f, r.y, r.width - 12f, r.height), "<b>" + label + "</b>", Small);
    }

    /// A one-line chip centred on cx.
    public static void Chip(float cx, float y, string text, float alpha = 1f, int size = Body)
    {
        float w = Measure(text, size).x + Pad * 2f, h = size + 14f;
        var r = new Rect(cx - w * 0.5f, y, w, h);
        Color old = GUI.color;
        GUI.color = new Color(1f, 1f, 1f, alpha);
        Box(r);
        Label(r, text, size, TextAnchor.MiddleCenter);
        GUI.color = old;
    }
}
