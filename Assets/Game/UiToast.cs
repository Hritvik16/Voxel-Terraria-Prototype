// Assets/Game/UiToast.cs
//
// Task 268: the one area for transient messages (pickups, mode switches,
// hints): top centre, newest at the bottom, each fades after a few seconds. A
// message of the same kind (same words, digits aside) replaces the one on
// screen, so a held dig updates one line instead of stacking.

using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

public static class UiToast
{
    private const float LIFE_S = 3.5f, FADE_S = 0.6f;
    private const int MAX = 3;

    private struct Item { public string text, kind; public float born; }
    private static readonly List<Item> _items = new List<Item>();

    public static void Clear() => _items.Clear();

    public static void Push(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        string kind = Regex.Replace(Regex.Replace(text, "<[^>]*>", ""), @"[\d,.+-]+", "");
        if (kind.Length > 10) kind = kind.Substring(0, 10);
        _items.RemoveAll(i => i.kind == kind);
        _items.Add(new Item { text = text, kind = kind, born = Time.unscaledTime });
        if (_items.Count > MAX) _items.RemoveAt(0);
    }

    /// In UiTheme reference pixels.
    public static void Draw(float vw, float top)
    {
        float now = Time.unscaledTime;
        _items.RemoveAll(i => now - i.born > LIFE_S);
        float y = top;
        foreach (var i in _items)
        {
            float a = Mathf.Clamp01((LIFE_S - (now - i.born)) / FADE_S);
            UiTheme.Chip(vw * 0.5f, y, i.text, a, UiTheme.Small);
            y += UiTheme.Small + 20f;
        }
    }
}
