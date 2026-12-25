// ==========================================
// Assets/CoreEngine/Gameplay/PlaySettings.cs
//
// TASK 58 (owner, 2026-10-10: "a small in-game graphics settings menu"). The
// player's saved graphics choices for INTERACTIVE play (`./run-play.sh`). Every
// option is a switch that already existed as a flag or a key; the menu
// (Assets/Game/SettingsMenu.cs) only drives those.
//
// WHERE THE FILE LIVES: Application.persistentDataPath/PlaySettings.json, beside
// PlayerConfig.json and LightingConfig.json. It is written only when the menu
// changes something, so a run without the file starts exactly as before.
//
// ORDER, lowest to highest: the defaults below (= the interactive start before
// task 58) < the saved file < the command line, PER FIELD and for that run
// only. A flag never writes the file. Rigs and capture runs never read it
// (Playground.Start decides; this class does no IO it is not asked to).
//
// Pure static Parse / WithArgs over strings so EditMode can pin the order
// without a scene (PlaySettingsTests).

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

[Serializable]
public sealed class PlaySettings
{
    public const string FileName = "PlaySettings.json";
    public static readonly string[] Upscalers = { "none", "taa", "fsr1", "stp", "fsr3" };
    public static readonly string[] RowChoices = { "540", "720", "dyn" };
    public static readonly string[] ShadowResChoices = { "full", "half" };
    public static readonly string[] GameModes = { "survival", "creative" };
    /// Task 93c: the shell worker count play starts with (task 93b's arms ran 3);
    /// `-shellworkers N` overrides it. Runs that do not read this file keep 1.
    public const int PlayShellWorkers = 3;

    // ---- The saved fields (JsonUtility: public fields only) ----
    /// none | taa | fsr1 | stp | fsr3 (UpscalerSelect.Kind; `-upscaler`).
    public string upscaler = "fsr3";
    /// 540 | 720 | dyn (`-renderrows`; dyn = 432-540 at 30 ms since task 159, `-dynfloor 540` = the old 540-720).
    public string rows = "dyn";
    /// §6.5's rungs, the J key: 0 full soft, 1 half-res beyond LOD1, 2 hard, 3 off (`-shadowlevel`).
    public int shadowLevel = 0;
    /// The K key: false = k_soft 0 (hard). True leaves LightingConfig's k_soft alone.
    public bool softShadows = true;
    /// PlaygroundHud: 0 off, 1 the top strip (default), 2 strip + the F1 detail panel.
    public int perfOverlay = 1;
    /// Task 268: the new UI's dev overlay: 0 off (default), 1 the compact line,
    /// 2 full. perfOverlay above is only the legacy HUD's (-hudlegacy 1).
    public int devOverlay = 0;
    /// The corner minimap (F4 also flips it).
    public bool minimap = true;
    /// Task 59 (owner Q42 (a)): the shadow roof skip (RaymarchFeature.ShadowRoofSkip,
    /// `-roofskip`), exact by construction. OFF by default after task 59's warm A/B
    /// on tg2 (Logs/costsplit_2026-10-10_224908 / _225726 / _230831): its per-frame
    /// pyramid build costs ~3 ms and the skip saves <1 ms, so ON was 1.5 ms faster
    /// only facing a wall at noon and 2-5 ms slower otherwise. Owner's call (HANDOFF 59).
    /// A file saved before task 59 has no such field and so gets this default.
    public bool roofSkip = false;
    /// Task 61: full | half (RaymarchFeature.ShadowHalfRes, `-shadowres`): one sun
    /// ray per 2x2 pixels at all distances, edge-aware. Full by default (the owner
    /// judges the look); a file saved before task 61 gets this default.
    public string shadowRes = "full";
    /// Task 64 (gameplay step 1, pick P1): survival | creative (`-gamemode`).
    /// Survival: dig into the inventory, place cubes from the hotbar. Creative:
    /// the old brushes (what every rig runs). A file saved before task 64 gets
    /// survival.
    public string gameMode = "survival";
    /// Task 66b: the view with the eye inside a fluid (RaymarchFeature.UnderwaterView,
    /// `-underwater 0|1`). On: the lake bed through tinted fog. Off: the old black.
    /// A file saved before task 66b gets on.
    public bool underwaterFog = true;
    /// Task 75: liquids seen from above or the side are see-through, each by its
    /// own clarity (RaymarchFeature.SeeThroughLiquids, `-seethrough 0|1`). On: the
    /// bed through tinted water. Off: today's opaque surface. A file saved before
    /// task 75 gets on.
    public bool seeThroughLiquids = true;
    /// Task 76 (R2): generated rivers drawn as one moving sheet -- one-voxel risers
    /// hidden, ripples along the flow, foam where steep, the same at every
    /// distance (RaymarchFeature.RiverLook, `-riverlook 0|1`). A file saved before
    /// task 76 gets on.
    public bool riverLook = true;
    /// Task 85b: far shading -- sky light that follows the time of day, slopes
    /// lit by the ground's slope at distance, haze that lights mostly escape
    /// (RaymarchFeature.FarShade, `-farshade 0|1`). A file saved before task 85b gets on.
    public bool farShade = true;
    /// Task 93c (owner Q49 / Q63 (a)): the LOD shells (8.14) draw beyond the
    /// tier-0 box (`-shells 0|1`). Read at BOOT (Phase4Bootstrapper, ResolveShells),
    /// so a change applies at the next start. A file saved before task 93c gets on.
    public bool shells = true;
    /// Task 175 (owner, 2026-11-05): torches light their surroundings with the torch flood
    /// (TorchFloodPool, dir 2, I 1.6 k 0.35; `-torchflood 0|1`). Off: the old point-light
    /// torches. Applies live. A file saved before task 175 gets on.
    public bool torchFlood = true;
    /// Task 194a (owner Q-Z (a), 2026-11-13): shade light = task 193's SKY FILL
    /// (RaymarchFeature.SkyFill, `-skyfill 0|1|2`): 0 off (the vertical sky probe), 1 sky,
    /// 2 sky + ground bounce. Applies live. A file saved before task 194a gets 2.
    public int skyFill = 2;
    /// Task 269 (owner Q-264 (a), 2026-11-26): the cached sun shadow of task 256
    /// (RaymarchFeature.SunCacheOn, `-suncache 0|1`). On: cheaper sun and sky-fill
    /// shadow rays, slightly harder near shadow edges, +15 MiB GPU. Applies live.
    /// A file saved before task 269 gets on.
    public bool sunCache = true;
    /// Task 270b (owner 2026-11-28, 270's P1): sky fill SETTLES (RaymarchFeature.SkyFillSettleOn,
    /// `-skyfillsettle 0|1`): a still face's shade light stops "breathing"; edits reset it. No memory,
    /// fewer sky rays. Applies live. A file saved before task 270b gets on.
    public bool skyFillSettle = true;
    /// Task 270c (owner 2026-11-28, 270's P2): the per-voxel colour grain fades out where a voxel is under ~1.5
    /// render pixels (RaymarchFeature.GrainFade, `-grainfade 0|1`): less still-camera shimmer far off, near voxels
    /// unchanged. No memory, no new pass. Applies live. A file saved before task 270c gets on.
    public bool grainFade = true;

    /// Runtime only: -renderpreset / -taa / -checker without -upscaler or
    /// -renderrows asked for the old preset frame path, so no upscaler is applied.
    [NonSerialized] public bool presetPath;

    public PlaySettings Clone() => (PlaySettings)MemberwiseClone();

    public string ToJson() => JsonUtility.ToJson(this, true);

    /// Puts every field back in range; returns what it changed, or null.
    public string Validate()
    {
        var notes = new List<string>();
        if (Array.IndexOf(Upscalers, upscaler) < 0) { notes.Add($"upscaler '{upscaler}' -> fsr3"); upscaler = "fsr3"; }
        if (Array.IndexOf(RowChoices, rows) < 0) { notes.Add($"rows '{rows}' -> dyn"); rows = "dyn"; }
        if (Array.IndexOf(ShadowResChoices, shadowRes) < 0) { notes.Add($"shadowRes '{shadowRes}' -> full"); shadowRes = "full"; }
        if (Array.IndexOf(GameModes, gameMode) < 0) { notes.Add($"gameMode '{gameMode}' -> survival"); gameMode = "survival"; }
        if (shadowLevel < 0 || shadowLevel > 3) { notes.Add($"shadowLevel {shadowLevel} -> 0"); shadowLevel = 0; }
        if (perfOverlay < 0 || perfOverlay > 2) { notes.Add($"perfOverlay {perfOverlay} -> 1"); perfOverlay = 1; }
        if (devOverlay < 0 || devOverlay > 2) { notes.Add($"devOverlay {devOverlay} -> 0"); devOverlay = 0; }
        if (skyFill < 0 || skyFill > 2) { notes.Add($"skyFill {skyFill} -> 2"); skyFill = 2; }
        return notes.Count == 0 ? null : string.Join(", ", notes);
    }

    /// Never throws. Empty or malformed -> defaults, with `error` set; out-of-range
    /// fields are clamped one by one (the rest of the file still counts).
    public static PlaySettings Parse(string json, out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(json)) { error = "empty file"; return new PlaySettings(); }
        PlaySettings s;
        try { s = JsonUtility.FromJson<PlaySettings>(json); }
        catch (Exception e) { error = "malformed JSON: " + e.Message; return new PlaySettings(); }
        if (s == null) { error = "malformed JSON (null result)"; return new PlaySettings(); }
        if (s.upscaler != null) s.upscaler = s.upscaler.ToLowerInvariant();
        if (s.shadowRes != null) s.shadowRes = s.shadowRes.ToLowerInvariant();
        if (s.gameMode != null) s.gameMode = s.gameMode.ToLowerInvariant();
        string clamped = s.Validate();
        if (clamped != null) error = "clamped: " + clamped;
        return s;
    }

    /// The saved settings with this run's command-line flags laid over them.
    /// `saved` is not modified. Last match wins, like UpscalerSelect /
    /// PlaygroundCapture. A bad flag value is ignored (the saved value stays)
    /// and listed in `overridden` as "flag: bad value".
    public static PlaySettings WithArgs(PlaySettings saved, string[] args, List<string> overridden)
    {
        var s = saved.Clone();
        string u = Last(args, "-upscaler"), r = Last(args, "-renderrows"), sh = Last(args, "-shadowlevel"), rs = Last(args, "-roofskip"), sr = Last(args, "-shadowres");
        string gm = Last(args, "-gamemode");
        string uw = Last(args, "-underwater");
        string st = Last(args, "-seethrough");
        string rl = Last(args, "-riverlook");
        string fs = Last(args, "-farshade");
        string sl = Last(args, "-shells");
        string tf = Last(args, "-torchflood");
        string sf = Last(args, "-skyfill");
        string sc = Last(args, "-suncache");
        string ss = Last(args, "-skyfillsettle");
        string gf = Last(args, "-grainfade");
        if (u != null)
        {
            string v = u.ToLowerInvariant();
            if (Array.IndexOf(Upscalers, v) >= 0) { s.upscaler = v; overridden?.Add("upscaler"); }
            else overridden?.Add($"-upscaler: bad value '{u}'");
        }
        if (r != null)
        {
            string v = r.ToLowerInvariant();
            if (Array.IndexOf(RowChoices, v) >= 0) { s.rows = v; overridden?.Add("rows"); }
            else overridden?.Add($"-renderrows: bad value '{r}'");
        }
        if (sh != null)
        {
            if (int.TryParse(sh, out int n) && n >= 0 && n <= 3) { s.shadowLevel = n; overridden?.Add("shadowLevel"); }
            else overridden?.Add($"-shadowlevel: bad value '{sh}'");
        }
        if (rs != null)
        {
            if (rs == "0" || rs == "1") { s.roofSkip = rs == "1"; overridden?.Add("roofSkip"); }
            else overridden?.Add($"-roofskip: bad value '{rs}'");
        }
        if (sr != null)
        {
            string v = sr.ToLowerInvariant();
            if (Array.IndexOf(ShadowResChoices, v) >= 0) { s.shadowRes = v; overridden?.Add("shadowRes"); }
            else overridden?.Add($"-shadowres: bad value '{sr}'");
        }
        if (gm != null)
        {
            string v = gm.ToLowerInvariant();
            if (Array.IndexOf(GameModes, v) >= 0) { s.gameMode = v; overridden?.Add("gameMode"); }
            else overridden?.Add($"-gamemode: bad value '{gm}'");
        }
        if (uw != null)
        {
            if (uw == "0" || uw == "1") { s.underwaterFog = uw == "1"; overridden?.Add("underwaterFog"); }
            else overridden?.Add($"-underwater: bad value '{uw}'");
        }
        if (rl != null)
        {
            if (rl == "0" || rl == "1") { s.riverLook = rl == "1"; overridden?.Add("riverLook"); }
            else overridden?.Add($"-riverlook: bad value '{rl}'");
        }
        if (st != null)
        {
            if (st == "0" || st == "1") { s.seeThroughLiquids = st == "1"; overridden?.Add("seeThroughLiquids"); }
            else overridden?.Add($"-seethrough: bad value '{st}'");
        }
        if (fs != null)
        {
            if (fs == "0" || fs == "1") { s.farShade = fs == "1"; overridden?.Add("farShade"); }
            else overridden?.Add($"-farshade: bad value '{fs}'");
        }
        if (sl != null)
        {
            if (sl == "0" || sl == "1") { s.shells = sl == "1"; overridden?.Add("shells"); }
            else overridden?.Add($"-shells: bad value '{sl}'");
        }
        if (tf != null)
        {
            if (tf == "0" || tf == "1") { s.torchFlood = tf == "1"; overridden?.Add("torchFlood"); }
            else overridden?.Add($"-torchflood: bad value '{tf}'");
        }
        if (sf != null)
        {
            if (sf == "0" || sf == "1" || sf == "2") { s.skyFill = sf[0] - '0'; overridden?.Add("skyFill"); }
            else overridden?.Add($"-skyfill: bad value '{sf}'");
        }
        if (sc != null)
        {
            if (sc == "0" || sc == "1") { s.sunCache = sc == "1"; overridden?.Add("sunCache"); }
            else overridden?.Add($"-suncache: bad value '{sc}'");
        }
        if (ss != null)
        {
            if (ss == "0" || ss == "1") { s.skyFillSettle = ss == "1"; overridden?.Add("skyFillSettle"); }
            else overridden?.Add($"-skyfillsettle: bad value '{ss}'");
        }
        if (gf != null)
        {
            if (gf == "0" || gf == "1") { s.grainFade = gf == "1"; overridden?.Add("grainFade"); }
            else overridden?.Add($"-grainfade: bad value '{gf}'");
        }
        // Task 52's rule, kept: asking for the preset path without naming an
        // upscaler keeps the preset path.
        s.presetPath = u == null && r == null && (Has(args, "-renderpreset") || Has(args, "-taa") || Has(args, "-checker"));
        if (s.presetPath) overridden?.Add("upscaler (preset path)");
        return s;
    }

    /// Task 93c: the boot-time shells decision (Phase4Bootstrapper.Start). A run
    /// that reads PlaySettings (`playRun`: interactive play on tg2) takes the saved
    /// `shells` with `-shells 0|1` laid over it, and PlayShellWorkers unless
    /// `-shellworkers N`. Any other run (rigs, capture runs, -fluidprobe) NEVER calls
    /// `loadSaved`: shells only with `-shells 1`, 1 worker unless `-shellworkers N`
    /// -- exactly the pre-93c rule. Last match wins, like Phase4Bootstrapper.ArgInt.
    public static bool ResolveShells(string[] args, bool playRun, Func<PlaySettings> loadSaved, out int shellWorkers)
    {
        if (!playRun)
        {
            shellWorkers = LastInt(args, "-shellworkers", 1);
            return LastInt(args, "-shells", 0) == 1;
        }
        shellWorkers = LastInt(args, "-shellworkers", PlayShellWorkers);
        return WithArgs(loadSaved(), args, null).shells;
    }

    // ---- File IO (the menu's; never called by rigs) ----

    public static PlaySettings Load(string path, out string error)
    {
        error = null;
        try
        {
            if (!File.Exists(path)) return new PlaySettings();
            return Parse(File.ReadAllText(path), out error);
        }
        catch (Exception e) { error = "read failed: " + e.Message; return new PlaySettings(); }
    }

    public static bool Save(string path, PlaySettings s, out string error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, s.ToJson());
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            return true;
        }
        catch (Exception e) { error = "write failed: " + e.Message; return false; }
    }

    private static string Last(string[] args, string flag)
    {
        string v = null;
        for (int i = 0; i + 1 < args.Length; i++) if (args[i] == flag) v = args[i + 1];
        return v;
    }

    private static int LastInt(string[] args, string flag, int fallback)
    {
        int i = Array.LastIndexOf(args, flag);
        return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out int v) ? v : fallback;
    }

    private static bool Has(string[] args, string flag)
    {
        foreach (string a in args) if (string.Equals(a, flag, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
