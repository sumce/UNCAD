using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Stat;
using UNCAD.Core.Text;
using UNCAD.Core.Trace;
using Xunit;

namespace UNCAD.Tests
{
    public class SummationModuleTests
    {
        [Fact]
        public void ExcludedMillimeterLabelsRetainEachSourceWithoutBecomingContributions()
        {
            var lines = new[] { "1250mm", "1255mm", " 1250.5MM ", "2000mm", "1255mm" };
            var hits = new List<StatContribution>();
            var output = SummationModule.Execute(new SummationRequest(lines, null), hits.Add);
            var excluded = output.Statistics.ExcludedCableLabels;
            Assert.Equal(new[] { 0, 3 }, hits.Select(h => h.Index));
            Assert.Equal(2, output.TotalMatchCount);
            Assert.Equal(3.25, output.Statistics.CableSum);
            Assert.Equal(new[] { 1, 2, 4 }, excluded.Select(x => x.Index));
            foreach (var label in excluded)
            {
                string handle = "B" + label.Index;
                var issue = TraceEvidence.Excluded(label, handle, "C1/2");
                Assert.True(issue.IsIssue && issue.CanLocate);
                Assert.Null(issue.Millimeters);
                Assert.Equal(handle, issue.Handle);
                Assert.Equal("C1/2", issue.Line);
                Assert.Contains(lines[label.Index], issue.Note);
                Assert.Contains("未计入", issue.Note);
                Assert.Contains(label.Index == 2 ? "小数" : "末位", issue.Note);
            }
        }

        [Fact]
        public void OldBareLabelsExplainExclusionsWithoutChangingCoverageOrDisabledCategories()
        {
            var lines = new[] { "1255mm", "1250.5mm", "1250 mm", "20mm²", "4*1255mm2",
                "软管 1255mm", "电缆 1255mm", "桥架200*100 1255mm", "1255", "说明" };
            var stats = StatCalculator.Calculate(lines, 250);
            Assert.Equal(new[] { 0, 1, 2 }, stats.ExcludedCableLabels.Select(x => x.Index));
            Assert.Contains("空白", stats.ExcludedCableLabels[2].Reason);
            Assert.Equal(0, stats.CableSum);
            Assert.Equal(MeasurementState.Unknown, stats.CableState);
            stats.ApplySourceCoverage(true);
            Assert.Equal(MeasurementState.ConfirmedEmpty, stats.CableState);
            var disabled = StatCalculator.Calculate(lines, new StatCalculationOptions { IncludeCable = false });
            Assert.Empty(disabled.ExcludedCableLabels);
        }

        [Fact]
        public void AnnotationHeadings_OnlyExcludeCableDiagnosticsForTheSameEntity()
        {
            var lines = new[] { "梯形桥架200Wx100H", "1255mm", "1250.5mm", "镀锌穿线管",
                "（共用）桥架", "1250.5mm", "说明", "1255mm", "1250mm", "1255mm" };
            var ids = new[] { 1, 1, 2, 2, 3, 3, 4, 4, 4, 5 };
            var stats = StatCalculator.Calculate(lines, 250);
            Assert.Equal(new[] { 7, 9 }, stats.StandaloneExclusions(lines, ids).Select(x => x.Index));
            Assert.Equal(1.25, stats.CableSum);
            Assert.Empty(stats.Bridges);
            Assert.Empty(stats.Conduits);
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
