// Assets/CoreEngine/Tests/ShellFillTests.Speed.cs
//
// Task 93b2d (owner Q56 (a)): the shell fill's worker cost, a pure speed change.
//   Bytes      filled chunks of shells 1-7 (walk start pose, cave entrances, cliff
//              sites) hash as 52aad5e's fill did (GOLDEN, made on 52aad5e's code
//              by FillHashes_Report), on the fast path and on the reference path.
//   Phases     the fill's time per phase per chunk, shells 1-3 (Editor, Burst;
//              report only, Logs/Shells/fill93b2d_phases.txt).
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using VoxelEngine.Memory;
using VoxelEngine.WorldGen;

public partial class ShellFillTests
{
    /// 93b2's walk start pose (Logs/tg2world_20261016_145541.txt), metres.
    private static readonly float3 WalkStart = new float3(4017.20f, 887.30f, 4018.80f);

    /// Up to `per` non-air wanted chunks of shell k around the walk start, spread
    /// over the wanted set (every n-th in box order).
    private static List<int3> WalkChunks(int k, int per)
    {
        var L = ShellLayout.From(QualityPreset.High);
        var list = new List<int3>();
        var s = new VoxelEngine.Mirror.ShellStreamer(L, _src, 1, synchronous: true) { SyncChunksPerUpdate = 0 };
        try
        {
            s.Update(WalkStart, 1 << 30);
            s.Box(k, out int3 lo, out int3 hi, out _);
            var wanted = new List<int3>();
            for (int z = lo.z; z <= hi.z; z++) for (int y = lo.y; y <= hi.y; y++) for (int x = lo.x; x <= hi.x; x++)
                if (s.Wanted(k, new int3(x, y, z))) wanted.Add(new int3(x, y, z));
            // Only layers at or below the top content layer can hold anything; take
            // the ones whose column ground reaches them (cheap: one ShapeField sample).
            var spec = _src.Spec; var view = _src.Map.View; var o = _src.O;
            var cand = new List<int3>();
            foreach (var c in wanted)
            {
                int3 f = c << (7 + k);
                int g = TerrainGen.ShapeField.Sample(in spec, in view, in o, f.x + (64 << k) + 0.5f, f.z + (64 << k) + 0.5f, 1).height;
                if (g >= f.y && g < f.y + (128 << k) + (128 << k)) cand.Add(c);
            }
            int step = math.max(1, cand.Count / math.max(1, per));
            for (int i = 0; i < cand.Count && list.Count < per; i += step) list.Add(cand[i]);
        }
        finally { s.Dispose(); }
        return list;
    }

    /// The chunks the byte test hashes: shells 1-7 x (walk start, entrances, cliff sites).
    private static List<(int, int3)> HashChunks()
    {
        var chunks = new List<(int, int3)>();
        var ents = Entrances(1);
        var cliffs = CliffSites(3);
        for (int k = 1; k <= TerrainGenChunkSource.MAX_SHELL; k++)
        {
            foreach (var c in WalkChunks(k, 4)) chunks.Add((k, c));
            foreach (var e in ents) chunks.Add((k, e.Site >> (7 + k)));
            foreach (var s in cliffs) { chunks.Add((k, s >> (7 + k))); if ((s.y >> (7 + k)) > 0) chunks.Add((k, (s >> (7 + k)) - new int3(0, 1, 0))); }
        }
        return chunks;
    }

    private static ulong Hash(TerrainGenChunkSource.ShellChunk sc)
    {
        ulong h = 14695981039346656037ul;
        void Mix(byte b) { h ^= b; h *= 1099511628211ul; }
        if (sc.IsUniformAir) { Mix(0xAA); return h; }
        var m = sc.Mats;
        for (int i = 0; i < m.Length; i++) Mix(m[i]);
        for (int i = 0; i < EngineConfig.BRICKS_PER_CHUNK; i++) { Mix(sc.BrickMat[i]); Mix(sc.BrickUniform[i] ? (byte)1 : (byte)0); }
        return h;
    }

    private static string HashLine(int k, int3 c, ulong h) => $"{k} {c.x} {c.y} {c.z} {h:x16}";

    /// Report only: the hashes of HashChunks() under the code as it is; written to
    /// Logs/Shells/fill93b2d_hashes.txt. Made once on 52aad5e's fill -> GOLDEN below.
    [Test, Category("Slow"), Timeout(1800000)]
    [Category("Nightly")]   // task 184b: test-suite tier
    public void FillHashes_Report()
    {
        if (System.Environment.GetEnvironmentVariable("REPORTS") != "1") Assert.Ignore("report only: set REPORTS=1");
        var lines = new List<string>();
        using (var sc = new TerrainGenChunkSource.ShellChunk())
            foreach (var (k, c) in HashChunks())
            {
                _src.GenerateShellChunk(k, c, sc);
                lines.Add(HashLine(k, c, Hash(sc)));
            }
        string dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "Logs", "Shells");
        System.IO.Directory.CreateDirectory(dir);
        System.IO.File.WriteAllLines(System.IO.Path.Combine(dir, "fill93b2d_hashes.txt"), lines);
        Debug.Log("[93b2d] hashes\n" + string.Join("\n", lines));
    }

    /// FillHashes_Report on 52aad5e's fill (2026-10-16): "shell x y z hash". RE-MADE by task 122
    /// (2026-10-23, biome border blend: 32 of 85 chunks hold border columns and changed); the
    /// fast and reference paths are both checked against it, so they still agree. RE-MADE by task
    /// 176 (2026-11-05, C1 biome layout + patch transitions: the surface biome moved everywhere).
    /// RE-MADE by task 177 (2026-11-06, C2+C3 cover slots: every land surface's skin, soil and
    /// steep-ground rock changed; heights and caves did not).
    /// RE-MADE by task 178 (2026-11-06, C4 cliffs: face relief + scree move heights on faces, the stone
    /// zone is thick layers; the chunk set itself moved).
    /// RE-MADE by task 176d (2026-11-06, biome Size 2: CLIMATE_WAVE_R 1.5 + a 4th octave moves the
    /// surface biome under the shell chunks, so cover / layer rocks change; same 85-chunk set).
    /// RE-MADE by task 177b (2026-11-06, owner palette tweaks: desert steep and savanna flat variants,
    /// badlands bands gone; 18 of the 85 chunks changed (36 counting fast + reference), same set).
    /// RE-MADE by task 178c (2026-11-06, cliff look rework: rock biomes, close layer tones, the per-brick
    /// rock mix, smooth fluting, one bench per layer; 68 of the 82 distinct chunks changed, same set).
    /// RE-MADE by task 179 (2026-11-06, C5 rivers that meander and carve: river courses, levels and carved
    /// banks moved; 23 of the 85 hash lines changed, same set).
    /// RE-MADE by task 265 (2026-11-22; it had been red since 186, unseen: Nightly only). Replaying each default-ON change
    /// by its OFF flag (Logs/overnight/265/golden_steps.txt): all flags off == 179's GOLDEN (0 of 85 lines); then
    /// 186 material rules 71 lines, 187a stamp fit 19, 190a no variant spray 45, 190b landform signatures 40 (the chunk
    /// set itself moved: 6 walk/cliff chunks one layer down), 195 rule ores 37, 195a trees + towns 23, 201 pockets 9,
    /// 203 pocket outlines 6, 209 pond shores 2, 209b pond streams 6, 214 world trees 15. Same 85-line set size.
    private const string GOLDEN = @"
1 161 34 150 37bfa52676f0366e
1 162 34 153 d8aa0a5e357ea6fc
1 159 34 156 078b4f7d714a4ee3
1 153 33 159 2fe8f0a41115dd7a
1 120 20 71 a2390012385a87cb
1 134 20 74 23f31f439592ffc1
1 139 20 184 efa8e583bec2f4be
1 190 22 84 36f8a33bf533563a
1 190 21 84 446a15369a55a1b1
1 203 21 84 91d717f04a97909a
1 203 20 84 ce1d9b0ea5598325
1 77 21 91 77bc0ad20aa516a5
1 77 20 91 0bc93eb2d8e8a8b9
2 84 15 72 7329ecc38d28c325
2 82 16 75 7329ecc38d28c325
2 82 15 78 4ca85d3cb19c9d2d
2 76 15 81 4a387d699b9d17b4
2 60 10 35 67f5f3cbf7d70382
2 67 10 37 480d185c79944941
2 69 10 92 57db7727d76ac174
2 95 11 42 a0cfade59d7eb577
2 95 10 42 590acc83b1a500b8
2 101 10 42 55918940a99ee427
2 101 9 42 ce1d9b0ea5598325
2 38 10 45 fe2f9a775479a303
2 38 9 45 4d1eae586bc71f97
3 45 4 33 69ce95f0a92f6325
3 44 5 36 5b7b0e2522463dc7
3 43 6 39 96cc8feaf271242a
3 44 6 42 9b0a0260e515aee7
3 30 5 17 6bff20bfed788818
3 33 5 18 63baaa1ccae1f126
3 34 5 46 98ac2321304bd027
3 47 5 21 544ecf02edad225a
3 47 4 21 14d494fe3807587e
3 50 5 21 61d9d60ed097c449
3 50 4 21 1fe1614d66a8c325
3 19 5 22 0dc6fef873ce706b
3 19 4 22 f12fa12837262eed
4 17 1 13 ed13863ada836325
4 13 2 16 96dfcf2603e0c325
4 21 2 19 7329ecc38d28c325
4 24 2 22 e219ccc4904a081a
4 15 2 8 b65440cf6c061dd6
4 16 2 9 ffac0181985f184e
4 17 2 23 23ab6bbdb0ff3178
4 23 2 10 39e2cd2c18020c79
4 23 1 10 ed13863ada836325
4 25 2 10 0c8e8a21bbd4823c
4 25 1 10 ed13863ada836325
4 9 2 11 1ce2260a0797484f
4 9 1 11 f11a98606458c325
5 3 0 3 f11a98606458c325
5 6 0 6 afcd08434f85a325
5 15 0 9 afcd08434f85a325
5 11 1 12 e4492f3401eaa088
5 7 1 4 6778cb3471643999
5 8 1 4 3d6d60d132236096
5 8 1 11 0c5a953bb57c0517
5 11 1 5 a474427b61580bfa
5 11 0 5 ed13863ada836325
5 12 1 5 919fad800be85bc5
5 12 0 5 ed13863ada836325
5 4 1 5 ac77d851d33690e5
5 4 0 5 f11a98606458c325
6 0 0 0 3e686e58c99d986a
6 2 0 2 3880cca71ea93287
6 0 0 5 1805d8eb67c87cdc
6 5 0 7 590d04f0bf86866f
6 3 0 2 05531e0dfc3afe05
6 4 0 2 83fde3bfe838290e
6 4 0 5 dc467ce5dfffbc49
6 5 0 2 b314d3af44f9e80f
6 6 0 2 dddbf4360397e9ac
6 2 0 2 3880cca71ea93287
7 0 0 0 a6420d4b9f272305
7 4 0 0 80c6f9c8f7928024
7 4 0 2 957cc2389d57956b
7 1 0 4 1913f8e8a0921514
7 1 0 1 2a96084bfcf6e920
7 2 0 1 d584eb0f8df6d5b0
7 2 0 2 2cea6f82e6684ce2
7 2 0 1 d584eb0f8df6d5b0
7 3 0 1 294ae0ad74287d8f
7 1 0 1 2a96084bfcf6e920
";

    /// Every chunk of HashChunks() hashes as GOLDEN, on the fast path and on the
    /// reference path (ShellFillFast off).
    [Test, Category("Slow"), Timeout(1800000)]
    [Category("Nightly")]   // task 184b: test-suite tier
    public void Fill_BytesAsGolden_FastAndReference()
    {
        var gold = new Dictionary<string, string>();
        foreach (var line in GOLDEN.Split('\n'))
        {
            var t = line.Trim(); if (t.Length == 0) continue;
            int sp = t.LastIndexOf(' '); gold[t.Substring(0, sp)] = t.Substring(sp + 1);
        }
        var chunks = HashChunks();
        var keys = new HashSet<string>(); foreach (var (k, c) in chunks) keys.Add($"{k} {c.x} {c.y} {c.z}");
        Assert.AreEqual(gold.Count, keys.Count, "the chunk set moved: GOLDEN no longer covers it");
        int bad = 0; string first = null;
        using (var sc = new TerrainGenChunkSource.ShellChunk())
            foreach (bool fast in new[] { true, false })
            {
                _src.ShellFillFast = fast;
                foreach (var (k, c) in chunks)
                {
                    _src.GenerateShellChunk(k, c, sc);
                    string key = $"{k} {c.x} {c.y} {c.z}", hs = Hash(sc).ToString("x16");
                    Assert.IsTrue(gold.ContainsKey(key), $"chunk {key} not in GOLDEN");
                    if (gold[key] != hs) { bad++; if (first == null) first = $"{(fast ? "fast" : "reference")} shell {k} chunk {c}: {hs} vs {gold[key]}"; }
                }
            }
        _src.ShellFillFast = true;
        Debug.Log($"[93b2d] {chunks.Count} chunks x 2 paths vs 52aad5e: {bad} differ");
        Assert.AreEqual(0, bad, first);
    }

    /// Report only: the fill's time per phase per filled chunk (Editor, Burst),
    /// shells 1-3 at the walk start, fast vs reference path. Logs/Shells/fill93b2d_phases.txt.
    [Test, Category("Slow"), Timeout(1800000)]
    [Category("Nightly")]   // task 184b: test-suite tier
    public void FillPhases_Report()
    {
        if (System.Environment.GetEnvironmentVariable("REPORTS") != "1") Assert.Ignore("report only: set REPORTS=1");
        var lines = new List<string> { "fill ms per filled chunk (Editor, Burst), walk start pose, phases " +
            string.Join("+", TerrainGenChunkSource.FillPhaseNames) + " = fill | column + voxel" };
        using (var sc = new TerrainGenChunkSource.ShellChunk())
            for (int k = 1; k <= 3; k++)
            {
                var chunks = WalkChunks(k, 12);
                foreach (bool fast in new[] { false, true })
                {
                    _src.ShellFillFast = fast;
                    var ph = new double[TerrainGenChunkSource.FILL_PHASES]; double gen = 0; int n = 0;
                    long cand = _src.FillStats[6], cols = _src.FillStats[7];
                    foreach (var c in chunks)
                    {
                        _src.ShellColumnReuse = false;
                        _src.GenerateShellChunk(k, c, sc);
                        if (!sc.FillRan) continue;
                        n++; gen += sc.ColumnMs + sc.VoxelMs;
                        for (int p = 0; p < ph.Length; p++) ph[p] += sc.FillMs[p];
                    }
                    double tot = 0; var parts = new string[ph.Length];
                    for (int p = 0; p < ph.Length; p++) { tot += ph[p] / math.max(1, n); parts[p] = (ph[p] / math.max(1, n)).ToString("F1"); }
                    lines.Add($"  shell {k} {(fast ? "fast" : "ref ")}: {n} chunks: {string.Join("+", parts)} = {tot:F1} | {gen / math.max(1, n):F1}" +
                              $"   (mouth candidates sub-sampled {(_src.FillStats[6] - cand) / (double)math.max(1, n):F0}, columns {(_src.FillStats[7] - cols) / (double)math.max(1, n):F0} per chunk)");
                }
            }
        _src.ShellFillFast = true; _src.ShellColumnReuse = true;
        string dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "Logs", "Shells");
        System.IO.Directory.CreateDirectory(dir);
        System.IO.File.WriteAllLines(System.IO.Path.Combine(dir, "fill93b2d_phases.txt"), lines);
        Debug.Log("[93b2d] phases\n" + string.Join("\n", lines));
    }

    /// The fast path's op-box bound (ScanLo): a far crater at a cliff site and a
    /// buried carve 40 m under it (an op seed with no sky above), shells 1-3, give
    /// the reference path's bytes.
    [Test]
    [Category("Slow")][Category("Nightly")]   // task 184b: test-suite tier
    public void FastPath_WithOps_SameBytesAsReference()
    {
        int3 s = CliffSites(1)[0];
        var log = VoxelEngine.Streaming.EditOpLog.InMemory(42u);
        log.Append(new VoxelEngine.Streaming.EditOp(VoxelEngine.Streaming.EditOpKind.Sphere, s, (ushort)200, Materials.Air));
        log.Append(new VoxelEngine.Streaming.EditOp(VoxelEngine.Streaming.EditOpKind.Sphere, s - new int3(0, 400, 0), (ushort)60, Materials.Air));
        int n = 0, bad = 0; string first = null;
        using (var sc = new TerrainGenChunkSource.ShellChunk())
            for (int k = 1; k <= 3; k++)
            for (int dy = -1; dy <= 0; dy++)
            {
                int3 c = (s >> (7 + k)) + new int3(0, dy, 0);
                if (c.y < 0) continue;
                _src.ShellFillFast = false; _src.GenerateShellChunk(k, c, sc, log.Snapshot); ulong a = Hash(sc);
                _src.ShellFillFast = true;  _src.GenerateShellChunk(k, c, sc, log.Snapshot); ulong b = Hash(sc);
                n++;
                if (a != b) { bad++; if (first == null) first = $"shell {k} chunk {c}"; }
            }
        Assert.Greater(n, 0);
        Assert.AreEqual(0, bad, $"fast path differs with ops: {first}");
    }
}
