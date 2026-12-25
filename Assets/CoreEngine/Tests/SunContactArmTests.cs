// Assets/CoreEngine/Tests/SunContactArmTests.cs
//
// Task 252b (AMENDMENT_8_18 sec. 6's 247b kill test): the two CAPTURE-ONLY cost arms suncontact / suncontactnear.
// Text pins only (the timing is the cost split's): the arm is 0 unless a cost-split arm sets it, it reaches only the
// far-shading primaries, the cap / leg / near-zone numbers are 8.18's (L_c 8, NEAR_LEG_CAP 128, NEAR_ZONE_VOX 128),
// the cap is cleared right after the sun ray (sky-fill rays never see it), and task 133's continuation is skipped.
using System.IO;
using NUnit.Framework;

public class SunContactArmTests
{
    private static string Shader() => File.ReadAllText("Assets/CoreEngine/Rendering/Raymarch.compute");

    [Test]
    public void Feature_ArmDefaultsOff_AndReachesOnlyFarShadingPrimaries()
    {
        string cs = File.ReadAllText("Assets/CoreEngine/Rendering/RaymarchFeature.cs");
        StringAssert.Contains("public static int SunContactArm = 0;", cs);
        StringAssert.Contains("\"_SunContactArm\", data.primaryFarShade ? SunContactArm : 0", cs);
        StringAssert.Contains("if (data.primaryFarShade) cmd.SetComputeTextureParam(data.compute, data.kPrimary, \"_SunContactTex\", data.sunContactTex);", cs,
                              "every far-shading primary declares the texture: it must be bound on every dispatch, arm or not");
        Assert.IsFalse(cs.Contains("\"-suncontact"), "capture-only: no command-line flag");
    }

    [Test]
    public void CostSplit_ArmsSetItTraceEveryFaceEveryFrame()
    {
        string cs = File.ReadAllText("Assets/Game/PlaygroundCapture.CostSplit.cs");
        StringAssert.Contains("int sunContact = arm == \"suncontact\" ? 1 : arm == \"suncontactnear\" ? 2 : 0;", cs);
        StringAssert.Contains("RaymarchFeature.SunContactArm = sunContact;", cs);
        StringAssert.Contains("RaymarchFeature.ShadowReusePeriod = sunContact != 0 ? 1 :", cs, "the cache looks up every face every frame");
        StringAssert.Contains("arm == \"sunres_off\" || sunContact != 0 ? 1 :", cs, "the inline sun path, not CSSunTrace");
    }

    [Test]
    public void Shader_CapNumbersAre818s_AndClearedAfterTheSunRay()
    {
        string src = Shader();
        StringAssert.Contains("#define SUN_CONTACT_CELLS 8", src);
        StringAssert.Contains("#define SUN_CONTACT_LEG 128", src);
        StringAssert.Contains("#define SUN_CONTACT_NEAR_VOX 128.0", src);
        StringAssert.Contains("int stepCap = gSunCellCap > 0 ? min(_MaxShadowSteps, gSunCellCap) : _MaxShadowSteps;", src);
        StringAssert.Contains("while (currentDist < maxDist && r.steps < stepCap)", src);
        StringAssert.Contains("gSunCellCap = (_SunContactArm == 2 && currentDist < SUN_CONTACT_NEAR_VOX) ? SUN_CONTACT_CELLS + SUN_CONTACT_LEG : SUN_CONTACT_CELLS;", src);
        int set = src.IndexOf("gSunCellCap = (_SunContactArm == 2");
        int trace = src.IndexOf("if (traceMine) sh = TraceShadowRay(voxel, normal, _SunDir", set);
        int clear = src.IndexOf("gSunCellCap = 0;", trace);
        Assert.IsTrue(set > 0 && trace > set && clear > trace && clear - trace < 400, "set -> sun ray -> cleared, nothing in between");
    }

    [Test]
    public void Shader_ArmSkipsTheContinuation_AndTapsEightTimes()
    {
        string src = Shader();
        StringAssert.Contains("if (traceMine && _SunContactArm == 0 && _NearShadowShells != 0 && _ShellCount > 1 && shellAtHit == 0 && sh.exitT >= 0.0 && sh.sunVis > 0.0)", src);
        StringAssert.Contains("for (int sct = 0; sct < 8; sct++)", src);
        StringAssert.Contains("sh.sunVis *= saturate(scTap * 0.125);", src);
    }
}
