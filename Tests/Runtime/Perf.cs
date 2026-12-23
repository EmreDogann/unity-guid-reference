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
    ///     Times code for the performance tests: the median of several samples, after one warm-up run. Each result is
    ///     logged with a [Perf] prefix.
    /// </summary>
    public static class Perf
    {
        private const int Samples = 7;

        /// <summary>Times <paramref name="sample" />, which runs the measured operation <paramref name="ops" /> times.</summary>
        /// <returns>The median time of one operation, in microseconds.</returns>
        public static double Measure(string name, int ops, Action sample)
        {
            return Measure(name, ops, null, sample);
        }

        /// <summary>Times <paramref name="sample" /> only, running <paramref name="setUp" /> untimed before each run.</summary>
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
            Log($"{name}: {Format(median)} per op (min {Format(times[0])}, max {Format(times[^1])}, {ops} op(s) per sample)");
            return median;
        }

        /// <summary>Times one run of <paramref name="action" />, for setups too slow to repeat.</summary>
        /// <returns>The time, in microseconds.</returns>
        public static double Once(string name, Action action)
        {
            var watch = Stopwatch.StartNew();
            action();
            watch.Stop();
            double time = watch.Elapsed.TotalMilliseconds * 1000;
            Log($"{name}: {Format(time)} (one run)");
            return time;
        }

        public static void Log(string line)
        {
            Debug.Log("[Perf] " + line);
            TestContext.WriteLine("[Perf] " + line);
        }

        /// <summary>Fails if <paramref name="code" /> allocates, after one warm-up run: a first call can allocate once.</summary>
        public static void AssertAllocatesNothing(TestDelegate code)
        {
            code();
            Assert.That(code, AllocIs.Not.AllocatingGCMemory());
        }

        /// <summary>A GUID made from a number, so a run of them sorts in order.</summary>
        public static GUID MakeGuid(int seed, int index)
        {
            GUID.TryParse(seed.ToString("x8") + index.ToString("x24"), out GUID guid);
            return guid;
        }

        private static string Format(double microseconds)
        {
            return microseconds >= 1000
                ? (microseconds / 1000).ToString("0.00", CultureInfo.InvariantCulture) + " ms"
                : microseconds.ToString(microseconds < 10 ? "0.000" : "0.0", CultureInfo.InvariantCulture) + " \u00b5s";
        }
    }
}
