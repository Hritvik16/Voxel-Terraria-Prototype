// ParallelEquivalenceTests.cs -- task 184c (CoreEngine.Tests): see the TerrainGen.Tests
// file of the same name. Serial vs worker-thread runs of the same test, same report bytes.
using System.IO;
using NUnit.Framework;
using VoxelEngine.Tests.Par;

public class ParallelEquivalenceCoreTests
{
    private static void SerialEqualsParallel(System.Action test, string report)
    {
        string[] text = new string[2];
        for (int k = 0; k < 2; k++)
        {
            TestPar.Serial = k == 0;
            try { test(); } finally { TestPar.Serial = false; }
            text[k] = TestPar.NoTimes(File.ReadAllText(report));
        }
        ulong h0 = 14695981039346656037UL, h1 = h0;
        foreach (char c in text[0]) { h0 ^= c; h0 *= 1099511628211UL; }
        foreach (char c in text[1]) { h1 ^= c; h1 *= 1099511628211UL; }
        UnityEngine.Debug.Log($"[184c] {report}: serial fnv {h0:X16}, parallel fnv {h1:X16}, {text[0].Length} chars");
        Assert.AreEqual(text[0], text[1], $"{report}: the parallel report differs from the serial one");
    }

    [Test, Category("Slow"), Category("Nightly"), Timeout(3600000)]
    public void OreRule_31337_SerialEqualsParallel()
    {
        var t = new OreRuleTests();
        try { SerialEqualsParallel(() => t.FourSeeds_StartHidden_AndTable(31337u), "Logs/TerrainGen/ores181/table_31337.txt"); }
        finally { t.ResetStage(); }
    }

    [Test, Category("Slow"), Category("Nightly"), Timeout(3600000)]
    public void FluidPocket_Sites_SerialEqualsParallel()
    {
        var t = new FluidPocketTests();
        t.StreamsOff();
        try { SerialEqualsParallel(t.Sites_AtRest_PathsAgree_Adversarial, "Logs/TerrainGen/pockets183/sites.txt"); }
        finally { t.StreamsDefault(); }
    }

    [Test, Category("Slow"), Category("Nightly"), Timeout(3600000)]
    public void MaterialRuleChunk_Shells_SerialEqualsParallel()
    {
        var t = new MaterialRuleChunkTests();
        t.BuildOnce();
        try { SerialEqualsParallel(t.Shells_And_SnowCliff_AirAndFluidUnchanged, "Logs/TerrainGen/180b/air_on_off.txt"); }
        finally { t.TearDown(); }
    }
}
