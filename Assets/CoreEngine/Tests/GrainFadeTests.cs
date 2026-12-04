// ==========================================
// Assets/CoreEngine/Tests/GrainFadeTests.cs
//
// TASK 270c (look, owner 2026-11-28: task 270's P2): GRAIN FOOTPRINT FADE (`-grainfade`, Raymarch.compute LookAlbedoFp).
// Pins the contract: mode 0 = the old LookAlbedo (fade block never entered); at or above the full footprint every fade
// branch is skipped, so a near voxel's colour is the old one exactly; a faded term goes to its own MEAN (the far colour
// keeps the average FSR 3's jitter would have shown); the footprint is the face's SHORT screen axis (cell x |n.d| / (t vpa):
// grazing ground goes under a pixel tall long before it is under a pixel wide); the far band (t = 0) never fades.
// The picture itself: Screenshots/270c (near crop play vs fade).
// ==========================================
using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

public class GrainFadeTests
{
    const string Src = "Assets/CoreEngine/Rendering/Raymarch.compute";

    static string Body(string src, string signature)
    {
        int i = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.GreaterOrEqual(i, 0, "missing " + signature);
        int b = src.IndexOf('{', i), depth = 0;
        for (int k = b; k < src.Length; k++)
        {
            if (src[k] == '{') depth++;
            else if (src[k] == '}' && --depth == 0) return src.Substring(b, k - b + 1);
        }
        Assert.Fail("unbalanced " + signature); return null;
    }

    static double Smoothstep(double e0, double e1, double x) { double t = Math.Max(0, Math.Min(1, (x - e0) / (e1 - e0))); return t * t * (3 - 2 * t); }

    // C# twin of the shader's GrainKeep with LookAlbedoFp's tc = t / max(cosV, 1e-3).
    static double Keep(double cellVox, double tVox, double cosV, double vpa, double fullPx = 1.5, double zeroPx = 0.75)
        => Smoothstep(zeroPx, fullPx, cellVox / Math.Max(tVox / Math.Max(cosV, 1e-3) * vpa, 1e-6));

    static double Vpa(double fovDeg, int rows) => 2.0 * Math.Tan(fovDeg * 0.5 * Math.PI / 180.0) / rows;

    [Test]
    public void Shader_FadeBranchesSkippedAtFullKeep_AndOffInModeZero()
    {
        string src = File.ReadAllText(Src);
        string body = Body(src, "float3 LookAlbedoFp(uint mat, int3 voxel, float cellVox, float t, float cosV, out float keepD)");
        StringAssert.Contains("if (_GrainFade.x != 0.0 && t > 0.0)", body, "mode 0 and t <= 0 must not enter the fade block");
        StringAssert.Contains("float tc = t / max(cosV, 1e-3);", body, "short screen axis");
        StringAssert.Contains("if (fD < 1.0) noiseDetail *= fD;", body);
        StringAssert.Contains("if (fM < 1.0) sM = lerp(0.4, sM, fM);", body);
        StringAssert.Contains("if (fL < 1.0) sL = lerp(0.5, sL, fL);", body);
        // Old term order kept: the same smoothsteps feed the same lerps.
        StringAssert.Contains("float sL = smoothstep(0.2, 0.8, noiseLarge), sM = smoothstep(0.3, 0.9, noiseMedium);", body);
        StringAssert.Contains("lerp(colorLush, colorOlive, sL)", body);
        StringAssert.Contains("lerp(mixColor, colorDeep, sM)", body);
        // The plain wrapper (far band) never fades; the far band still calls it.
        StringAssert.Contains("float3 LookAlbedo(uint mat, int3 voxel) { float k; return LookAlbedoFp(mat, voxel, 1.0, 0.0, 1.0, k); }", src);
        StringAssert.Contains("LookAlbedo(fm, fvox)", src);
        // Task 226's vary takes the same keep in mode 1 only; modes 0 / 2 multiply it by exactly 1 (min(1, x) = x).
        StringAssert.Contains("float gv = (_GrainFade.x > 0.5 && _GrainFade.x < 1.5) ? gk : 1.0;", src);
        StringAssert.Contains("min(gv, 1.0 - smoothstep(0.25 / vpa, 0.5 / vpa, currentDist))", src);
        StringAssert.Contains("baseColor *= LotlVoxelVary(lm, voxel, gv);", src);
    }

    [Test]
    public void FadedTermsGoToTheirMean()
    {
        // The shader's constants are E[smoothstep(a, b, n)] for n uniform in [0, 1]: (1 - b) + (b - a) / 2.
        double mM = 0, mL = 0; const int N = 200000;
        for (int i = 0; i < N; i++) { double n = (i + 0.5) / N; mM += Smoothstep(0.3, 0.9, n); mL += Smoothstep(0.2, 0.8, n); }
        Assert.AreEqual(0.4, mM / N, 1e-6, "medium mean");
        Assert.AreEqual(0.5, mL / N, 1e-6, "large mean");
    }

    [Test]
    public void FaceOnVoxelsKeepTheirGrain_ToTwentyMetres()
    {
        // Play: render rows 432 (dyn floor) .. 540, fov 60-68. A face-on 0.1 m voxel keeps its grain EXACTLY (keep == 1, the
        // branch is skipped) out to 1 / (1.5 vpa): >= 21 m; the 2-voxel tone mix twice that, the 8-voxel mix 8x.
        foreach (double fov in new[] { 60.0, 68.0 })
        foreach (int rows in new[] { 432, 540 })
        {
            double vpa = Vpa(fov, rows), tFull = 1.0 / (1.5 * vpa);
            Assert.Greater(tFull, 200.0, $"full grain out to at least 20 m at {rows} rows, fov {fov}");
            for (double t = 1; t <= tFull * 0.999; t *= 1.1)
                Assert.AreEqual(1.0, Keep(1, t, 1.0, vpa), 0.0, $"face-on voxel faded at {t / 10:F1} m, {rows} rows");
            Assert.AreEqual(0.0, Keep(1, tFull * 2.0, 1.0, vpa), 0.0, "a 0.75 px voxel keeps no grain");
            Assert.AreEqual(1.0, Keep(2, tFull * 1.99, 1.0, vpa), 0.0, "the 2-voxel term keeps it twice as far");
            double mid = Keep(1, tFull * 1.4, 1.0, vpa);
            Assert.That(mid, Is.GreaterThan(0.0).And.LessThan(1.0), "fades smoothly in between");
        }
    }

    [Test]
    public void GroundAtEyeHeight_NearKept_GrazingBandFades()
    {
        // Flat ground seen from eye height h: |n.d| = h / t. The near crop (bottom quarter of a 1080p frame at fov 60: ground
        // closer than ~5.9 m) must keep every term exactly; the shimmer band of task 270 (ground 13-25 m, under a pixel TALL
        // while still ~2 px wide) must lose the 1-voxel term and fade the 2-voxel one.
        const double h = 17.0;   // 1.7 m eye, voxels
        foreach (double fov in new[] { 60.0, 68.0 })
        foreach (int rows in new[] { 432, 540 })
        {
            double vpa = Vpa(fov, rows);
            for (double t = 20; t <= 50; t += 1)   // 2-5 m
                foreach (double cell in new[] { 1.0, 2.0, 8.0 })
                    Assert.AreEqual(1.0, Keep(cell, t, h / t, vpa), 0.0, $"near ground {t / 10:F1} m, cell {cell}, {rows} rows, fov {fov}");
            if (rows == 432)
            {
                Assert.AreEqual(0.0, Keep(1, 150, h / 150, vpa), 0.0, $"15 m ground keeps no 1-voxel grain (fov {fov})");
                Assert.Less(Keep(2, 200, h / 200, vpa), 1.0, $"20 m ground fades the 2-voxel mix (fov {fov})");
            }
            // The isotropic footprint (task 270c's first try) would have kept the 1-voxel term whole at 15 m: the reason it removed nothing.
            Assert.AreEqual(1.0, Keep(1, 150, 1.0, vpa), 0.0);
        }
    }

    [Test]
    public void PlayTurnsItOn_FlagOverrides()
    {
        Assert.IsTrue(new PlaySettings().grainFade, "play default on");
        var off = PlaySettings.WithArgs(new PlaySettings(), new[] { "-grainfade", "0" }, null);
        Assert.IsFalse(off.grainFade);
        StringAssert.Contains("-grainfade 1", File.ReadAllText("tools/play-flags.sh"));
        Assert.That(Regex.IsMatch(File.ReadAllText("Assets/CoreEngine/Rendering/RaymarchFeature.cs"),
            @"GrainFade = Mathf\.Clamp\(ReadIntArg\(""-grainfade"", 0\)"), "engine bare default stays 0 (old look)");
    }
}
