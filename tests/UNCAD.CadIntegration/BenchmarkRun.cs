using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace UNCAD.CadIntegration
{
    /// <summary>One command invocation. Each stage has a first run and independent warm samples.</summary>
    internal sealed class BenchmarkRun
    {
        private readonly DateTime _started = DateTime.UtcNow;
        private readonly int _repeats;
        private readonly List<object> _measurements = new List<object>();
        internal Dictionary<string, object> LastCounts { get; private set; }

        internal BenchmarkRun(int repeats) => _repeats = repeats;

        // Reset the fixture outside the stopwatch. A cold-only stage has no warm distribution.
        internal void Measure(string name, string category, Dictionary<string, object> counts,
            Action action, int? repeats = null, Action reset = null)
        {
            int count = repeats ?? _repeats;
            var samples = new double[count];
            double cold = Time(action);
            for (int index = 0; index < count; index++)
            {
                reset?.Invoke();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                samples[index] = Time(action);
            }
            LastCounts = counts;
            using (Process process = Process.GetCurrentProcess())
            {
                _measurements.Add(new
                {
                    name, category, counts, coldMs = cold, samplesMs = samples, repeats = count,
                    medianMs = Median(samples), p95Ms = P95(samples),
                    peakWorkingSetMB = Math.Round(process.PeakWorkingSet64 / 1048576d, 3),
                    managedMemoryMB = Math.Round(GC.GetTotalMemory(false) / 1048576d, 3)
                });
            }
        }

        internal static double? Median(double[] values)
        {
            if (values.Length == 0) return null;
            double[] sorted = values.OrderBy(value => value).ToArray();
            return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
        }

        internal static double? P95(double[] values)
        {
            if (values.Length < 20) return null;
            return values.OrderBy(value => value).ElementAt((int)Math.Ceiling(values.Length * 0.95) - 1);
        }

        private static double Time(Action action)
        {
            var watch = Stopwatch.StartNew();
            action();
            watch.Stop();
            return Math.Round(watch.Elapsed.TotalMilliseconds, 3);
        }

        internal static int ReadInt(string variable, int fallback, int minimum, int maximum)
        {
            string raw = (Environment.GetEnvironmentVariable(variable) ?? "").Trim();
            if (raw.Length == 0) return fallback;
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture,
                out int value) && value >= minimum && value <= maximum) return value;
            throw new ArgumentOutOfRangeException(variable, raw,
                "Expected an integer in " + minimum + ".." + maximum);
        }

        internal string ToJson(string kind, string command, string autoCadVersion,
            string uncadAssembly, object fixture)
            => new JavaScriptSerializer().Serialize(new
            {
                kind, command, startedUtc = _started.ToString("o", CultureInfo.InvariantCulture),
                environment = new
                {
                    os = Environment.OSVersion.ToString(),
                    processors = Environment.ProcessorCount,
                    is64BitProcess = Environment.Is64BitProcess,
                    autoCadVersion, uncadAssembly
                },
                fixture, measurements = _measurements
            });

        internal void WriteReport(string path, string kind, string command,
            string autoCadVersion, string uncadAssembly, object fixture)
        {
            string json = ToJson(kind, command, autoCadVersion, uncadAssembly, fixture);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }
    }
}
