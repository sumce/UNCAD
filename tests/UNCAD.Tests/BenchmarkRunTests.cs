using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;
using UNCAD.CadIntegration;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class BenchmarkRunTests
    {
        [Fact]
        public void WarmDistribution_RequiresSamplesAndDoesNotSortTheOriginal()
        {
            Assert.Null(BenchmarkRun.Median(Array.Empty<double>()));
            var samples = new[] { 30d, 10d, 60d, 20d };
            Assert.Equal(25d, BenchmarkRun.Median(samples));
            Assert.Equal(30d, samples[0]);
            Assert.Equal(9d, BenchmarkRun.Median(new[] { 4d, 12d, 9d }));
            Assert.Null(BenchmarkRun.P95(new double[19]));
            var twenty = new double[20];
            for (int index = 0; index < twenty.Length; index++) twenty[index] = 20 - index;
            Assert.Equal(19d, BenchmarkRun.P95(twenty));
        }

        [Fact]
        public void ResetOccursBetweenSamplesOnlyAndColdOnlyStageDoesNotReportWarmNumbers()
        {
            var run = new BenchmarkRun(2);
            var events = new List<string>();
            run.Measure("write", "CAD", new Dictionary<string, object>(),
                () => events.Add("write"), reset: () => events.Add("reset"));
            run.Measure("cold", "CAD", new Dictionary<string, object>(),
                () => events.Add("cold"), 0, () => events.Add("unexpected"));
            Assert.Equal(new[] { "write", "reset", "write", "reset", "write", "cold" }, events);
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                string json = run.ToJson("bench", "sample", "2022", "test", new { value = 1.25 });
                var report = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                var rows = (System.Collections.ArrayList)report["measurements"];
                var cold = (Dictionary<string, object>)rows[1];
                Assert.Null(cold["medianMs"]);
                Assert.Null(cold["p95Ms"]);
                Assert.Equal(0, cold["repeats"]);
                Assert.Contains("1.25", json);
            }
            finally { CultureInfo.CurrentCulture = culture; }
        }

        [Fact]
        public void FailedOperationIsNotRecordedAsSuccessfulMeasurement()
        {
            var run = new BenchmarkRun(1);
            Assert.Throws<InvalidOperationException>(() =>
                run.Measure("broken", "CAD", new Dictionary<string, object>(),
                    () => throw new InvalidOperationException()));
            Assert.DoesNotContain("broken", run.ToJson("bench", "sample", "2022", "test", new { }));
        }
    }
}
