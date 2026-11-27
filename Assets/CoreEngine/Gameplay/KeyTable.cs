// Assets/CoreEngine/Gameplay/KeyTable.cs
//
// Task 268: the ONE table of key bindings the F2 help screen is drawn from.
// KeyTableTests compares its KeyCodes with every `KeyCode.X` in the play
// scripts, both ways: a new binding without a row here fails, and so does a row
// whose key no script reads. Mouse buttons carry no KeyCode.
//
// This is documentation the test keeps honest, not a rebinding system: the
// scripts still read Input.GetKey themselves.

using UnityEngine;

public static class KeyTable
{
    public enum Mode : byte { Any, Survival, Creative }

    public readonly struct Entry
    {
        public readonly string Group, Keys, Action;
        public readonly Mode In;
        public readonly KeyCode[] Codes;
        public Entry(string group, string keys, string action, Mode mode, params KeyCode[] codes)
        { Group = group; Keys = keys; Action = action; In = mode; Codes = codes; }
    }

    public const string Move = "Move", Build = "Build & dig", World = "Tools & destruction",
                        Light = "Light & time", Screens = "Menus & view", Map = "Dev map (while open)";

    /// The F2 screen's groups, left column then right column.
    public static readonly string[] LeftGroups = { Move, Build, World };
    public static readonly string[] RightGroups = { Screens, Light, Map };

    private static Entry E(string g, string keys, string action, params KeyCode[] c) => new Entry(g, keys, action, Mode.Any, c);
    private static Entry S(string g, string keys, string action, params KeyCode[] c) => new Entry(g, keys, action, Mode.Survival, c);
    private static Entry C(string g, string keys, string action, params KeyCode[] c) => new Entry(g, keys, action, Mode.Creative, c);

    public static readonly Entry[] All =
    {
        E(Move, "W A S D", "walk, swim, steer", KeyCode.W, KeyCode.A, KeyCode.S, KeyCode.D),
        E(Move, "Space", "jump; again in the air: double jump; hold: glide", KeyCode.Space),
        E(Move, "Left Shift", "dash (walk), fast (fly)", KeyCode.LeftShift),
        E(Move, "Left Ctrl", "dive, climb down, drop off a wall", KeyCode.LeftControl),
        E(Move, "F / middle mouse", "grappling hook (walk); go to the basin (fly)", KeyCode.F),
        E(Move, "W into a wall", "climb; run along it: wall-run, Space: wall-jump"),
        E(Move, "Tab", "walk / fly", KeyCode.Tab),
        E(Move, "E  Q", "fly up / down (Creative or fly mode)", KeyCode.E, KeyCode.Q),
        E(Move, "R", "back to the start", KeyCode.R),

        E(Build, "Left mouse", "dig (hold); drag: a line"),
        E(Build, "Right mouse", "place (hold); drag: a line"),
        S(Build, "Alt + right drag", "pull a face: block, line, wall", KeyCode.LeftAlt, KeyCode.RightAlt),
        E(Build, "1 - 9 / wheel", "hotbar slot", KeyCode.Alpha1),
        S(Build, "E", "inventory", KeyCode.E),
        S(Build, "Q", "cube size 0.1 / 0.2 / 0.4 / 0.8 m", KeyCode.Q),
        E(Build, "Z  X", "pick tier / tool size", KeyCode.Z, KeyCode.X),
        E(Build, "Esc", "cancel a drag, release the mouse, close", KeyCode.Escape),

        E(World, "V", "open a vent at the crosshair", KeyCode.V),
        E(World, "0", "close all vents", KeyCode.Alpha0),
        E(World, "B", "bomb at the crosshair", KeyCode.B),
        E(World, "G", "chaos burst (water, sand, lava)", KeyCode.G),
        E(World, "T", "shoot a projectile", KeyCode.T),

        E(Screens, "F1", "dev overlay: off, line, full", KeyCode.F1),
        E(Screens, "F2", "this key list", KeyCode.F2),
        E(Screens, "F6", "settings", KeyCode.F6),
        E(Screens, "F7", "playtest menu", KeyCode.F7),
        E(Screens, "O", "dev map", KeyCode.O),
        E(Screens, "F4", "minimap on / off (and TAA on the preset path)", KeyCode.F4),
        E(Screens, "F3", "render preset", KeyCode.F3),
        E(Screens, "F5", "detail radius at speed", KeyCode.F5),
        E(Screens, "C", "far band on / off", KeyCode.C),
        E(Screens, "I", "far band debug view", KeyCode.I),
        E(Screens, "Y", "lighting debug view", KeyCode.Y),
        E(Screens, "U", "look: Brickmap / Phase 7", KeyCode.U),

        E(Light, "N  M  L", "golden hour, noon, midnight", KeyCode.N, KeyCode.M, KeyCode.L),
        E(Light, ",  .", "scrub time (hold)", KeyCode.Comma, KeyCode.Period),
        E(Light, "P", "pause the clock", KeyCode.P),
        E(Light, "J", "shadow quality", KeyCode.J),
        E(Light, "K", "hard / soft shadows", KeyCode.K),
        E(Light, "[  ]", "light preset", KeyCode.LeftBracket, KeyCode.RightBracket),

        E(Map, "Drag, wheel", "left: orbit, right: pan, wheel: zoom"),
        E(Map, "W A S D  Q E", "pan, zoom (Left / Right Shift: fast)", KeyCode.W, KeyCode.A, KeyCode.S, KeyCode.D, KeyCode.Q, KeyCode.E, KeyCode.LeftShift, KeyCode.RightShift),
        E(Map, "Arrows", "orbit", KeyCode.LeftArrow, KeyCode.RightArrow, KeyCode.UpArrow, KeyCode.DownArrow),
        E(Map, "T  0  1-9", "top-down, reset, fly to a landmark", KeyCode.T, KeyCode.Alpha0, KeyCode.Alpha1),
        E(Map, "H  G  Z", "labels, slice panel, slice zoom", KeyCode.H, KeyCode.G, KeyCode.Z),
        E(Map, "R F / PgUp PgDn", "slice depth", KeyCode.R, KeyCode.F, KeyCode.PageUp, KeyCode.PageDown),
        E(Map, "N  M  /  O  Esc", "golden hour, noon / close", KeyCode.N, KeyCode.M, KeyCode.O, KeyCode.Escape),
    };

    public static bool Shown(in Entry e, bool survival) =>
        e.In == Mode.Any || (e.In == Mode.Survival) == survival;
}
