using System;
using System.Diagnostics;
using System.Globalization;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Debug = UnityEngine.Debug;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Measures how long code takes in the performance tests. Each result is the median of several runs after a
    ///     warm-up run, and is logged with a [Perf] prefix.
    /// </summary>
    public static class Perf
    {
        private const int Samples = 7;

        /// <summary>
        ///     Returns the median time of one operation in microseconds. The <paramref name="sample" /> runs the
        ///     operation <paramref name="ops" /> times.
        /// </summary>
        public static double Measure(string name, int ops, Action sample)
        {
            return Measure(name, ops, null, sample);
        }

        /// <summary>
        ///     Only measures <paramref name="sample" />, and runs <paramref name="setUp" /> before each sample without
        ///     measuring it.
        /// </summary>
        public static double Measure(string name, int ops, Action setUp, Action sample)
        {
            setUp?.Invoke();
            sample();

            var times = new double[Samples];
            var watch = new Stopwatch();
            for (int i = 0; i < Samples; i++)
            {
                setUp?.Invoke();
                watch.Restart();
                sample();
                watch.Stop();
                times[i] = watch.Elapsed.TotalMilliseconds * 1000 / ops;
            }

            Array.Sort(times);
            double median = times[Samples / 2];
            Log($"{name}: {FormatTime(median)} per op (min {FormatTime(times[0])}, max {FormatTime(times[^1])}, {ops} op(s) per sample)");
            return median;
        }

        /// <summary>
        ///     Returns the time of a single run in microseconds, for code that is too slow to run several times.
        /// </summary>
        public static double MeasureOnce(string name, Action action)
        {
            var watch = Stopwatch.StartNew();
            action();
            watch.Stop();
            double time = watch.Elapsed.TotalMilliseconds * 1000;
            Log($"{name}: {FormatTime(time)} (one run)");
            return time;
        }

        public static void Log(string line)
        {
            Debug.Log("[Perf] " + line);
            TestContext.WriteLine("[Perf] " + line);
        }

        /// <summary>
        ///     Fails if the code allocates memory. The code runs once before the check, because the first call is
        ///     allowed to allocate.
        /// </summary>
        public static void AssertAllocatesNothing(TestDelegate code)
        {
            code();
            Assert.That(code, AllocIs.Not.AllocatingGCMemory());
        }

        /// <summary>
        ///     Creates a GUID from two numbers, so that GUIDs with increasing numbers are already sorted.
        /// </summary>
        public static GUID MakeGuid(int seed, int index)
        {
            GUID.TryParse(seed.ToString("x8") + index.ToString("x24"), out GUID guid);
            return guid;
        }

        private static string FormatTime(double microseconds)
        {
            return microseconds >= 1000
                ? (microseconds / 1000).ToString("0.00", CultureInfo.InvariantCulture) + " ms"
                : microseconds.ToString(microseconds < 10 ? "0.000" : "0.0", CultureInfo.InvariantCulture) + " \u00b5s";
        }
    }
}
