// TestPar.cs -- task 184c: a test's managed sampling loop on worker threads, exactly.
//
// Rules (CLAUDE.md single-writer, applied to test scratch): body(i, ck) writes ONLY
// slot i of arrays the caller owns (one result object per row); it never calls
// NUnit's Assert (a worker thread must not touch the test context) -- it calls
// ck.That(ok, () => Assert...) instead, which records the assert and stops that row,
// as the serial loop stopped at its first failed assert. After the loop the MAIN
// thread replays the lowest failing row's assert (or rethrows its exception): the
// same failure, the same message, as the serial loop. The caller then merges the
// row results in row order on the main thread (integer sums, dictionaries merged in
// order = the serial insertion order), so the output is byte-identical to serial.
// Serial = true runs the same rows in order on the calling thread (the Nightly
// equivalence tests compare the two).
using System;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;

// (CoreEngine.Tests copy: its tests live in the global namespace)
namespace VoxelEngine.Tests.Par
{
    internal static class TestPar
    {
        public static bool Serial;

        internal sealed class StopRow : Exception { public static readonly StopRow I = new StopRow(); }

        public sealed class Checks
        {
            internal Action Fail;
            /// ok, or record `assert` (replayed on the main thread) and stop this row.
            public void That(bool ok, Action assert) { if (ok) return; Fail = assert; throw StopRow.I; }
        }

        public static void For(int n, Action<int, Checks> body)
        {
            var fails = new Action[n];
            void Run(int i)
            {
                var ck = new Checks();
                try { body(i, ck); }
                catch (StopRow) { }
                catch (Exception e) { var d = ExceptionDispatchInfo.Capture(e); ck.Fail = d.Throw; }
                fails[i] = ck.Fail;
            }
            if (Serial)
            {
                for (int i = 0; i < n; i++) { Run(i); fails[i]?.Invoke(); }
                return;
            }
            Parallel.For(0, n, Run);
            for (int i = 0; i < n; i++) fails[i]?.Invoke();
        }

        /// One result per row, computed by `body` on worker threads (see For).
        public static T[] Map<T>(int n, Func<int, Checks, T> body)
        {
            var r = new T[n];
            For(n, (i, ck) => r[i] = body(i, ck));
            return r;
        }

        /// A report's text with its timings masked ("12.3 s", "456 ms"), for the
        /// serial-vs-parallel byte comparison.
        public static string NoTimes(string s) =>
            System.Text.RegularExpressions.Regex.Replace(s, @"[0-9][0-9.,]* ?(s|ms)\b", "#");
    }
}
