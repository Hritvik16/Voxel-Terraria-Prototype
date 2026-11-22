// ParallelEquivalenceTests.cs -- task 184c: the tests whose sampling loops run on worker
// threads (TestPar) give BYTE-IDENTICAL reports to the serial loops. Each case runs the
// real test twice in this process, TestPar.Serial = true then false, and compares the
// report file it writes (timings masked: TestPar.NoTimes). Nightly: it costs the test
// twice over (about 1.5x its serial time).
using System.IO;
using NUnit.Framework;

namespace TerrainGen.Tests
{
    public class ParallelEquivalenceTests
    {
        internal static void SerialEqualsParallel(System.Action test, string report)
        {
            string[] text = new string[2];
            for (int k = 0; k < 2; k++)
            {
                TestPar.Serial = k == 0;
                try { test(); } finally { TestPar.Serial = false; }
                text[k] = TestPar.NoTimes(File.ReadAllText(report));
            }
            UnityEngine.Debug.Log($"[184c] {report}: serial fnv {Fnv(text[0]):X16}, parallel fnv {Fnv(text[1]):X16}, {text[0].Length} chars");
            Assert.AreEqual(text[0], text[1], $"{report}: the parallel report differs from the serial one");
        }

        internal static ulong Fnv(string s)
        {
            ulong h = 14695981039346656037UL;
            foreach (char c in s) { h ^= c; h *= 1099511628211UL; }
            return h;
        }

        [Test, Category("Slow"), Category("Nightly"), Timeout(3600000)]
        public void MaterialRule_FourSeeds_SerialEqualsParallel() =>
            SerialEqualsParallel(() => new MaterialRuleTests().FourSeeds_AdversarialCases_AndTheTable(), "Logs/TerrainGen/180b/table180b.txt");

        [Test, Category("Slow"), Category("Nightly"), Timeout(3600000)]
        public void Cover_FourSeeds_SerialEqualsParallel() =>
            SerialEqualsParallel(() => new CoverTests().SlotShares_AndSpeckle_FourSeeds(), "Logs/TerrainGen/c2c3/shares177.txt");
    }
}
