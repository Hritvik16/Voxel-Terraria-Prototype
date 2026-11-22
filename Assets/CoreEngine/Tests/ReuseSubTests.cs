// Assets/CoreEngine/Tests/ReuseSubTests.cs
//
// TASK 262 (R3 of PLAN_JITTER_PROOF_REUSE.md): a history miss takes an agreeing same-plane prior or the 4x4 block's value
// for this frame, and its face's own ray goes to the compacted passes (CSReuseSubCompact / CSReuseSubTrace). CPU twin
// ReuseSubReference. Synthetic screen: a 16 x 4 view of a flat ground row (top faces, y 19), one face per pixel column,
// a still camera (the reprojected point of the face in column c is (c + 0.5, 1.5)). Proven: switch 0 = today's lookup;
// switch 1 = a sub-pixel face that no previous sample hit takes its agreeing neighbours' value and queues exactly its own
// ray, and after the passes its record is the inline path's; disagreeing priors (a shadow edge) still trace inline;
// the 4x4 block's rule; overflow drops the flag; the sky block value; plus wiring pins (switch default 0, kernels, order).

using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;

public class ReuseSubTests
{
    private const int W = 16, H = 4;
    private static readonly int3 Up = new int3(0, 1, 0);
    private static readonly int3 East = new int3(1, 0, 0);
    private static int3 Ground(int c) => new int3(100 + c, 19, 100);
    private static readonly int3 X = new int3(108, 19, 101);    // the sub-pixel face: same plane as the row, never sampled
    private const int XPX = 8, XPY = 1;

    /// Last frame: every pixel of column c held Ground(c) with value val(c).
    private static SunLowReference.Record[] Hist(System.Func<int, float> val, System.Func<int, int, (int3 v, int3 n)> faceOverride = null)
    {
        var h = new SunLowReference.Record[W * H];
        for (int y = 0; y < H; y++)
            for (int c = 0; c < W; c++)
            {
                var f = faceOverride?.Invoke(c, y) ?? (Ground(c), Up);
                h[y * W + c] = SunLowReference.Make(val(c), f.v, f.n, 0u);
            }
        return h;
    }

    /// This frame: Ground(c) everywhere except pixel (XPX, XPY), which shows X.
    private static bool Face(int px, int py, out int3 v, out int3 n)
    {
        n = Up;
        v = (px == XPX && py == XPY) ? X : Ground(px);
        return true;
    }

    private static float2 Prev(int3 v, int3 n) => new float2(v.x - 100 + 0.5f, 1.5f);
    private static float Trace(int3 v, int3 n) => v.Equals(X) ? 0.25f : 0.75f;   // X is darker than its neighbours (its own exact ray)
    private static float ShareT(int3 v) => 2f;
    private static float ShareB(int3 v) => 3f;

    private static SunLowReference.Record[] Run(SunLowReference.Record[] histR, bool r3, out ReuseSubReference.SunPixel[] px, List<int> q, int cap = ReuseSubReference.CAP)
    {
        var w = new SunLowReference.Record[W * H];
        px = ReuseSubReference.SunFrame(histR, w, W, H, r3, Face, Prev, ShareT, ShareB, Trace, q, cap);
        return w;
    }

    [Test]
    public void SwitchOff_IsTodaysLookup_KeyElseInline()
    {
        var histR = Hist(c => 0.75f);
        var w = Run(histR, false, out var px, null);
        int xi = XPY * W + XPX;
        for (int i = 0; i < W * H; i++)
        {
            Face(i % W, i / W, out int3 v, out int3 n);
            uint old = SunLowReference.Fetch(histR, W, H, Prev(v, n), v, n, 0f, out float ov, out _);   // the task-56 lookup: key only
            if (old == 1u) { Assert.IsFalse(px[i].inline, $"px {i}"); Assert.AreEqual(ov, px[i].shade); }
            else { Assert.IsTrue(px[i].inline, $"px {i}"); Assert.AreEqual(Trace(v, n), px[i].shade); }
            Assert.IsFalse(px[i].queued);
            Assert.AreEqual(0u, w[i].v & SunLowReference.FLAG_PRIOR);
        }
        Assert.IsTrue(px[xi].inline, "today the sub-pixel face traces inline");
    }

    [Test]
    public void SubPixelFace_TakesAgreeingNeighbour_AndQueuesExactlyItsOwnRay()
    {
        var histR = Hist(c => 0.75f);
        var q = new List<int>();
        var on = Run(histR, true, out var px, q);
        var off = Run(histR, false, out _, null);
        int xi = XPY * W + XPX;
        Assert.AreEqual(ReuseSubReference.KIND_PRIOR, px[xi].kind);
        Assert.IsFalse(px[xi].inline);
        Assert.AreEqual(0.75f, px[xi].shade, "this frame: the agreeing neighbours' value");
        CollectionAssert.AreEqual(new[] { xi }, q, "exactly its own ray is queued");
        for (int i = 0; i < W * H; i++)
        {
            Assert.AreEqual(off[i].v, on[i].v, $"px {i}: after the passes the history is the inline path's");
            Assert.AreEqual(off[i].a, on[i].a); Assert.AreEqual(off[i].b, on[i].b);
            if (i != xi) Assert.IsTrue(px[i].kind == ReuseSubReference.KIND_KEY, $"px {i} keeps its key");
        }
        Assert.AreEqual(0.25f, on[xi].Vis, "its own exact ray");
    }

    [Test]
    public void ShadowEdge_PriorsDisagree_TracesInline()
    {
        var histR = Hist(c => c <= XPX ? 0f : 1f);   // the edge runs between columns 8 and 9: X's probes see both
        var q = new List<int>();
        var on = Run(histR, true, out var px, q);
        int xi = XPY * W + XPX;
        Assert.AreEqual(ReuseSubReference.KIND_EDGE, px[xi].kind);
        Assert.IsTrue(px[xi].inline);
        Assert.AreEqual(0.25f, px[xi].shade);
        Assert.AreEqual(0, q.Count);
        Assert.AreEqual(0.25f, on[xi].Vis);
    }

    [Test]
    public void Block_FindsSameNormalNeighbourBeyondThe2x2_ElseInline()
    {
        // The 2x2 around X (columns 8-9, rows 1-2) held a trunk side (normal +x): no compatible probe. The 4x4 block
        // (columns 7-10, rows 0-3) still holds ground at rows 0 and 3 within shareB.
        var histR = Hist(c => 0.75f, (c, y) => (c == 8 || c == 9) && (y == 1 || y == 2) ? (new int3(90, 25, 100), East) : (Ground(c), Up));
        var q = new List<int>();
        Run(histR, true, out var px, q);
        int xi = XPY * W + XPX;
        Assert.AreEqual(ReuseSubReference.KIND_BLOCK_PRIOR, px[xi].kind);
        Assert.AreEqual(0.75f, px[xi].shade);
        CollectionAssert.Contains(q, xi);
        // No ground in the block at all: nothing fits, inline.
        var histR2 = Hist(c => 0.75f, (c, y) => c >= 7 && c <= 10 ? (new int3(90, 25, 100 + y), East) : (Ground(c), Up));
        var q2 = new List<int>();
        Run(histR2, true, out var px2, q2);
        Assert.AreEqual(ReuseSubReference.KIND_NONE, px2[xi].kind);
        Assert.IsTrue(px2[xi].inline);
        CollectionAssert.DoesNotContain(q2, xi);
    }

    [Test]
    public void NearBad_SameNormalWithinT_PlaneOffsetIncluded()
    {
        Assert.AreEqual(0, ReuseSubReference.NearBad(X, Up, X + new int3(2, 0, -2), Up, 2.5f));
        Assert.AreEqual(1, ReuseSubReference.NearBad(X, Up, X + new int3(0, 3, 0), Up, 2.5f), "a ledge 3 voxels up");
        Assert.AreNotEqual(0, ReuseSubReference.NearBad(X, Up, X, East, 9f), "another normal never");
    }

    [Test]
    public void Overflow_DropsTheFlag_NoRecord()
    {
        var histR = Hist(c => 0.75f);
        var q = new List<int>();
        var on = Run(histR, true, out var px, q, cap: 0);
        int xi = XPY * W + XPX;
        Assert.AreEqual(0, q.Count);
        Assert.IsFalse(on[xi].Has, "an overflowed prior leaves no record: next frame decides anew");
        Assert.AreEqual(0.75f, px[xi].shade);
    }

    [Test]
    public void Sky_BlockValue_SameNormalWithSamples_FirstInRowOrder()
    {
        var h = new ReuseSubReference.SkyRec[W * H];
        for (int i = 0; i < h.Length; i++) h[i] = ReuseSubReference.SkyRec.None;
        // Column 7 row 0: same normal, no samples (skipped); column 9 row 0: another normal (skipped); column 10 row 0: it.
        h[0 * W + 7] = ReuseSubReference.SkyRec.Make(Ground(7), Up, 0f, 0u, 0f, 0u);
        h[0 * W + 9] = ReuseSubReference.SkyRec.Make(new int3(90, 25, 100), East, 0.5f, 3u, 0.5f, 3u);
        h[0 * W + 10] = ReuseSubReference.SkyRec.Make(new int3(110, 19, 101), Up, 0.6f, 5u, 0.4f, 2u);
        h[3 * W + 8] = ReuseSubReference.SkyRec.Make(Ground(8), Up, 0.9f, 9u, 0.9f, 9u);
        float2 ppf = new float2(XPX + 0.5f, XPY + 0.5f);
        Assert.AreEqual(int2.zero + new int2(7, 0), ReuseSubReference.BlockOrigin(ppf));
        Assert.AreEqual(0 * W + 10, ReuseSubReference.SkyBlock(h, W, H, ppf, X, Up, 3f));
        Assert.AreEqual(3 * W + 8, ReuseSubReference.SkyBlock(h, W, H, ppf, X, Up, 1f), "column 10 is 2 voxels off: out at t 1");
        Assert.AreEqual(-1, ReuseSubReference.SkyBlock(h, W, H, ppf, X, new int3(-1, 0, 0), 9f), "no -x faces");
        // The queued flag never makes a face record look like "none" (normal index 0-5 in b's bits 28-30).
        for (int k = 0; k < 6; k++)
        {
            uint2 ab = SkyFillReference.ReqPack(new int3(-1, -1, -1), SkyFillReference.NormalFromIndex((uint)k));
            Assert.AreEqual(0u, ab.y & ReuseSubReference.SKY_Q);
            Assert.AreNotEqual(SkyFillReference.REQ_NONE, ab.y | ReuseSubReference.SKY_Q);
        }
    }

    /// Wiring pins. Switch 0 = today's path: _ReuseSub is 0 unless ReuseSub, every R3 branch tests R3_SUN_ON / R3_SKY_ON,
    /// which fold to false outside the far-shading non-defer kernels, and the old task-56 lookup block is still there.
    [Test]
    public void Pins_SwitchOffIsToday_KernelsAndOrder()
    {
        string src = System.IO.File.ReadAllText("Assets/CoreEngine/Rendering/Raymarch.compute");
        StringAssert.Contains("#pragma kernel CSReuseSubClear VE_REUSESUB_TRACE", src);
        StringAssert.Contains("#pragma kernel CSReuseSubCompact VE_REUSESUB_TRACE", src);
        StringAssert.Contains("#pragma kernel CSReuseSubTrace VE_FAR_SHADE VE_REUSESUB_TRACE", src);
        StringAssert.Contains("#define R3_SUN_ON ((_ReuseSub & 1) != 0)", src);
        StringAssert.Contains("#define R3_SKY_ON ((_ReuseSub & 2) != 0)", src);
        StringAssert.Contains("#define R3_SUN_ON false", src);
        StringAssert.Contains("if (!myTurn && R3_SUN_ON)", src);
        StringAssert.Contains("            else\n#endif\n            if (!myTurn)\n", src.Replace("\r\n", "\n"));
        StringAssert.Contains("if (hv.a == shadowKey) { histHit = true; histVis = asfloat(hv.v); }", src);   // today's key test, kept
        StringAssert.Contains("else if (R3_SUN_ON && _TemporalShadows != 0 && inBounds)", src);
        StringAssert.Contains("if (R3_SKY_ON && traceHere && _SkyFill != 0 && _SkyFillLow != 0)", src);
        // R3Buf is named only by the R3 kernels (the primary kernel gains no buffer / UAV: Metal's limits, tasks 206 / 244).
        int decl = src.IndexOf("RWStructuredBuffer<uint> R3Buf;", System.StringComparison.Ordinal);
        Assert.Greater(decl, 0);
        StringAssert.EndsWith("#ifdef VE_REUSESUB_TRACE\n", src.Substring(0, decl).Replace("\r\n", "\n"));
        // The sky sample is the inline path's / CSSkyFillTrace's.
        StringAssert.Contains("float smp = SkyFillTraceSample(v, n, SkyFillDirection(n, SkyFillHash(key), frame, hf), hf);", src);
        StringAssert.Contains("float vis = SunTraceFace(v, n, 0u);", src);

        string feat = System.IO.File.ReadAllText("Assets/CoreEngine/Rendering/RaymarchFeature.cs");
        StringAssert.Contains("public static bool ReuseSub = ReadIntArg(\"-reusesub\", 0) != 0;", feat);
        StringAssert.Contains("cmd.SetComputeIntParam(data.compute, \"_ReuseSub\", data.reuseSub);", feat);
        StringAssert.Contains("passData.reuseSub = 0;", feat);
        int r3 = feat.IndexOf("cmd.BeginSample(\"VE.Raymarch.ReuseSub\");", System.StringComparison.Ordinal);
        int sky = feat.IndexOf("cmd.BeginSample(\"VE.Raymarch.SkyFillTrace\");", System.StringComparison.Ordinal);
        int p2 = feat.IndexOf("cmd.BeginSample(\"VE.Raymarch.PrimaryPass2\");", System.StringComparison.Ordinal);
        Assert.Greater(r3, p2, "after both primary passes");
        Assert.Less(r3, sky, "before CSSkyFillTrace: a sky record folds in the inline path's order");
        Assert.AreEqual(ReuseSubReference.CAP, RaymarchFeature.R3_CAP);
        StringAssert.Contains("#define R3_CAP 65536u", src);

        string cost = System.IO.File.ReadAllText("Assets/Game/PlaygroundCapture.CostSplit.cs");
        StringAssert.Contains("RaymarchFeature.ReuseSub = arm == \"reusesub_on\" || (arm != \"reusesub_off\" && _costBaseReuseSub);", cost);
    }
}
