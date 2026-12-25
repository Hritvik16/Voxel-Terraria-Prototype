// Assets/CoreEngine/Tests/HistJitterReuseTests.cs
//
// TASK 260 (R1 of PLAN_JITTER_PROOF_REUSE.md): the sun-reuse and sky-fill history probes subtract the jitter of the
// frame that wrote the history (Raymarch.compute `_HistPrevJitter`). Synthetic screen: a still camera looks at a row of
// faces of a given width in pixels (face k covers [k w + off, (k + 1) w + off)). Last frame's ray of pixel p ran through
// p + 0.5 + T, so its record holds the face there. This frame's surface point X sits at the continuous pixel position x
// (a still camera: ppf = x). Proven: with T = 0 the new lookup IS the old one; with T != 0 the new lookup finds the key
// whenever the previous sample NEAREST to X lies on X's face (the old one misses some of those: 257's 66.6 %), and never
// finds fewer keys than the old one on the same screen; plus pins of the shader/feature wiring.

using NUnit.Framework;
using Unity.Mathematics;

public class HistJitterReuseTests
{
    private const int W = 48, H = 4;
    private static readonly int3 Up = new int3(0, 1, 0);

    private static int FaceAt(float x, float width, float off) => (int)math.floor((x - off) / width);

    private static int3 FaceVoxel(int k) => new int3(100 + k, 19, 100);

    /// Last frame's records: pixel (p, row) holds the face its jittered ray (p + 0.5 + T.x) hit. Faces vary along x only.
    private static SunLowReference.Record[] Hist(float width, float off, float2 T)
    {
        var h = new SunLowReference.Record[W * H];
        for (int y = 0; y < H; y++)
            for (int p = 0; p < W; p++)
                h[y * W + p] = SunLowReference.Make(0.5f, FaceVoxel(FaceAt(p + 0.5f + T.x, width, off)), Up, 0u);
        return h;
    }

    /// 1 = key hit. shareT 0 = no prior (the task-56 reuse block and SkyHistFetch at full-res sky fill: key only).
    private static uint Look(SunLowReference.Record[] h, float2 ppf, int face) =>
        SunLowReference.Fetch(h, W, H, ppf, FaceVoxel(face), Up, 0f, out _, out _);

    [Test]
    public void ZeroJitter_NewLookupIsTheOldOne()
    {
        var rng = new Unity.Mathematics.Random(260u);
        for (int i = 0; i < 2000; i++)
        {
            float2 ppf = new float2(rng.NextFloat(-2f, W + 2f), rng.NextFloat(-1f, H + 1f));
            int2[] a = SunLowReference.Probes(ppf), b = SunLowReference.Probes(SunLowReference.HistPpf(ppf, float2.zero));
            for (int q = 0; q < 4; q++) Assert.AreEqual(a[q], b[q], $"ppf {ppf} probe {q}");
        }
        // -reusejit 0 (or no TAA/upscaler that frame) hands the shader exactly 0.
        Assert.AreEqual(float2.zero, SunLowReference.HistPrevJitter(false, new float2(0.37f, -0.21f)));
        Assert.AreEqual(new float2(0.37f, -0.21f), SunLowReference.HistPrevJitter(true, new float2(0.37f, -0.21f)));
        Assert.IsTrue(RaymarchFeature.ReuseJit, "R1 is ON by default");
    }

    /// The plan's worked case: T = +0.45, X at q + 0.55 on a 1-px face [q - 0.1, q + 0.9). Last frame's samples sit at
    /// q - 0.05 (on X's face, 0.6 px away), q + 0.95 and q + 1.95 (the next face). The old window probes q and q + 1 and
    /// misses; the new one probes q and q - 1 and finds the key.
    [Test]
    public void Jitter_NewLookupFindsTheKeyTheOldOneMissed()
    {
        int q = 20;
        float width = 1f, off = q - 0.1f;           // face 0 = [q - 0.1, q + 0.9)
        float2 T = new float2(0.45f, 0f);
        var h = Hist(width, off, T);
        float2 x = new float2(q + 0.55f, 1.5f);
        int face = FaceAt(x.x, width, off);
        Assert.AreEqual(0, face, "setup: X is on face 0");
        Assert.AreEqual(0u, Look(h, x, face), "old lookup (pixel-centre window) misses");
        Assert.AreEqual(1u, Look(h, SunLowReference.HistPpf(x, T), face), "new lookup finds the key");
    }

    /// Sweep: face widths 0.6-3 px, FSR-like jitters, X anywhere. New: hit whenever the nearest previous sample is on X's
    /// face (that sample is always inside the new 2x2). Never fewer hits than the old window; strictly more overall.
    [Test]
    public void Jitter_Sweep_NewNeverWorse_AndAlwaysFindsTheNearestSample()
    {
        var rng = new Unity.Mathematics.Random(2601u);
        int oldHits = 0, newHits = 0, n = 0;
        foreach (float width in new[] { 0.6f, 1f, 1.3f, 2f, 3f })
        {
            for (int j = 0; j < 16; j++)
            {
                float2 T = new float2(rng.NextFloat(-0.5f, 0.5f), rng.NextFloat(-0.5f, 0.5f));
                float off = rng.NextFloat(0f, width);
                var h = Hist(width, off, T);
                for (int i = 0; i < 200; i++)
                {
                    float2 x = new float2(rng.NextFloat(4f, W - 4f), rng.NextFloat(1f, H - 1f));
                    int face = FaceAt(x.x, width, off);
                    uint o = Look(h, x, face), nw = Look(h, SunLowReference.HistPpf(x, T), face);
                    // nearest previous sample along x: pixel round(x - 0.5 - T.x)
                    float ns = math.round(x.x - 0.5f - T.x) + 0.5f + T.x;
                    if (FaceAt(ns, width, off) == face) Assert.AreEqual(1u, nw, $"w {width} T {T} x {x}: nearest sample on X's face");
                    if (o == 1u) Assert.AreEqual(1u, nw, $"w {width} T {T} x {x}: a face is an interval, so the bracketing sample on the found side is on it too");
                    oldHits += o == 1u ? 1 : 0; newHits += nw == 1u ? 1 : 0; n++;
                }
            }
        }
        TestContext.WriteLine($"key hits: old {oldHits}/{n}, new {newHits}/{n}");
        Assert.Greater(newHits, oldHits);
    }

    /// Wiring pins: all three history probes subtract _HistPrevJitter; the feature binds it and defaults ReuseJit on.
    [Test]
    public void Pins_ShaderAndFeatureWiring()
    {
        string src = System.IO.File.ReadAllText("Assets/CoreEngine/Rendering/Raymarch.compute");
        int n = 0, i = 0;
        const string probe = "float2 ppf = (pc.xy / pc.w * 0.5 + 0.5) * float2(width, height) - _HistPrevJitter;";
        while ((i = src.IndexOf(probe, i, System.StringComparison.Ordinal)) >= 0) { n++; i += probe.Length; }
        Assert.AreEqual(3, n, "SunHistFetch, SkyHistFetch and the task-56 reuse block");
        StringAssert.DoesNotContain("float2 ppf = (pc.xy / pc.w * 0.5 + 0.5) * float2(width, height);", src);
        StringAssert.Contains("float2 _HistPrevJitter;", src);
        string feat = System.IO.File.ReadAllText("Assets/CoreEngine/Rendering/RaymarchFeature.cs");
        StringAssert.Contains("public static bool ReuseJit = ReadIntArg(\"-reusejit\", 1) != 0;", feat);
        StringAssert.Contains("cmd.SetComputeVectorParam(data.compute, \"_HistPrevJitter\", data.histPrevJit);", feat);
        StringAssert.Contains("_histJitLast = LastTaaJitter;", feat);
        StringAssert.Contains("_histJitLast = Vector2.zero;", feat);
        StringAssert.Contains("passData.histPrevJit = (Vector2)SunLowReference.HistPrevJitter(ReuseJit, _histJitLast);", feat);
    }
}
