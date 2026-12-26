using System;
using System.Collections.Generic;
using System.IO;
using UNCAD.Core.Stat;
using UNCAD.Core.Text;
using UNCAD.Features.Unadd;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("OperationLogDirectory")]
    public class SummationModuleTests
    {
        [Theory]
        [InlineData(true, "CANCELLED", "已取消放置统计结果。")]
        [InlineData(false, "FAILED", "未找到有效长度。")]
        public void Unadd_NoOutputDoesNotFallThroughToSuccess(bool cancelled, string result,
            string reason)
        {
            string folder = Path.Combine(Path.GetTempPath(), "uncad-unadd-" + Guid.NewGuid().ToString("N"));
            OperationLog.SetDirectoryForTests(folder);
            try
            {
                var messages = new List<string>();
                using (var operation = OperationLog.Begin("UNADD"))
                {
                    UnaddFeature.StopWithoutOutput(operation, messages.Add, reason, cancelled);
                    operation.Complete();
                }
                var entry = Assert.Single(OperationLog.ReadRecent());
                Assert.Equal(result, entry.Result);
                Assert.Equal(reason, entry.Detail);
                Assert.Empty(entry.OutputPaths);
                if (cancelled) Assert.Empty(messages);
                else Assert.Contains(reason, Assert.Single(messages));
            }
            finally
            {
                OperationLog.ResetDirectoryForTests();
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Theory]
        [InlineData(false, false, true, "DIMENSION")]
        [InlineData(true, true, false, "TEXT + MTEXT")]
        [InlineData(false, true, true, "MTEXT + DIMENSION")]
        public void Unadd_DisplaysTheEnabledSources(bool text, bool mtext, bool dimension, string label)
        {
            var settings = new StatisticsSettingsSnapshot
                { IncludeText = text, IncludeMText = mtext, IncludeDimension = dimension };
            Assert.Equal(label, UnaddFeature.SourceLabel(settings));
        }

        [Fact]
        public void Unadd_RepeatedMeasurementsCountOnceEachAndTheReportCannotBeResummed()
        {
            var result = StatCalculator.Calculate(new[] { "2500mm", "2500mm",
                "桥架200*100 2格", "桥架200*100 1500mm", "⌀25线管 1200mm",
                "软管长度 1500mm", "共用桥架200*100 2格" }, 250);
            Assert.Equal(5, result.CableSum);
            Assert.Equal(2, Assert.Single(result.Bridges).TotalM);
            Assert.Equal(1.2, Assert.Single(result.Conduits).TotalM);
            var replay = SummationModule.Execute(new SummationRequest(
                StatCalculator.BuildReport(result), new StatCalculationOptions()));
            Assert.Equal(0, replay.TotalMatchCount);
        }

        [Fact]
        public void Execute_ReportsSourceAndCategoryMatchCounts()
        {
            var output = SummationModule.Execute(new SummationRequest(new[]
            {
                "2500mm",
                "桥架200*100 2格",
                "⌀25线管 1500mm",
                "(共用)桥架200*100 12格"
            }, new StatCalculationOptions { MmPerGrid = 250 }));

            Assert.Equal("SUM-STAT/求和统计", SummationModule.Descriptor.Label);
            Assert.Equal(4, output.SourceLineCount);
            Assert.Equal(1, output.CableMatchCount);
            Assert.Equal(1, output.BridgeMatchCount);
            Assert.Equal(1, output.ConduitMatchCount);
            Assert.Equal(3, output.TotalMatchCount);
            Assert.Equal(2.5, output.Statistics.CableSum);
            Assert.Equal(0.5, Assert.Single(output.Statistics.Bridges).TotalM);
            Assert.Equal(1.5, Assert.Single(output.Statistics.Conduits).TotalM);
        }

        [Fact]
        public void Request_SnapshotsLinesAndOptionsAtModuleBoundary()
        {
            var lines = new List<string> { "1000mm" };
            var options = new StatCalculationOptions { IncludeCable = true };
            var request = new SummationRequest(lines, options);
            lines[0] = "9000mm";
            options.IncludeCable = false;

            SummationOutput output = SummationModule.Execute(request);

            Assert.Equal(1, output.Statistics.CableSum);
            Assert.Equal(1, output.CableMatchCount);
        }

        [Fact]
        public void MeasurementState_DistinguishesIncompleteAndConfirmedEmptyScopes()
        {
            CableStatResult statistics = SummationModule.Execute(new SummationRequest(
                new[] { "普通说明文字" }, new StatCalculationOptions
                {
                    IncludeCable = true,
                    IncludeBridge = true,
                    IncludeConduit = false
                })).Statistics;

            Assert.Equal(MeasurementState.Unknown, statistics.CableState);
            Assert.Equal(MeasurementState.Unknown, statistics.BridgeState);
            statistics.ApplySourceCoverage(true);
            Assert.Equal(MeasurementState.ConfirmedEmpty, statistics.CableState);
            Assert.Equal(MeasurementState.ConfirmedEmpty, statistics.BridgeState);
            Assert.Equal(MeasurementState.Unknown, statistics.ConduitState);
        }

        [Fact]
        public void MeasurementState_PreservesMeasuredCategoryInCompleteScope()
        {
            CableStatResult statistics = StatCalculator.Calculate(
                new[] { "2500mm" }, new StatCalculationOptions());

            statistics.ApplySourceCoverage(true);

            Assert.Equal(MeasurementState.Measured, statistics.CableState);
            Assert.Equal(MeasurementState.ConfirmedEmpty, statistics.BridgeState);
            Assert.Equal(MeasurementState.ConfirmedEmpty, statistics.ConduitState);
        }

        [Fact]
        public void Execute_RecognizesFormattedMultilineCadAnnotations()
        {
            string cadText = "{\\C1;3000mm}\\P"
                + "{\\fSimSun;桥架200*100 2500mm}\\X"
                + "{\\H0.7x;线管20 3000mm}";
            List<string> lines = TextParser.SplitMTextLines(cadText)
                .ConvertAll(TextParser.CleanMText);

            SummationOutput output = SummationModule.Execute(new SummationRequest(
                lines, new StatCalculationOptions { MmPerGrid = 250 }));

            Assert.Equal(3, output.SourceLineCount);
            Assert.Equal(3, output.TotalMatchCount);
            Assert.Equal(3.0, output.Statistics.CableSum);
            Assert.Equal(2.5, Assert.Single(output.Statistics.Bridges).TotalM);
            Assert.Equal(3.0, Assert.Single(output.Statistics.Conduits).TotalM);
        }
    }
}
