using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using UNCAD.Core.Fill;
using UNCAD.Core.Stat;
using UNCAD.UI;
using Xunit;
using static UNCAD.Tests.XstsGuidanceData;

namespace UNCAD.Tests
{
    internal static class XstsGuidanceData
    {
        internal static XstsCircuitRecord Row(string name, string upstream, string handle = "")
            => new XstsCircuitRecord("M1", name)
            {
                FrameHandle = handle,
                UpstreamId = upstream,
                CircuitKey = upstream.Length == 0 ? "" : CircuitIdentityKey.Of("M1", name, upstream)
            };
    }

    [Collection("WpfUiSerial")]
    public sealed class XstsGuidanceTests
    {

        [Fact]
        public void MissingAndPending_GuidesToTheUnresolvedFrameAndShowsOneExplanation()
        {
            ReviewUiTest.Run(() =>
            {
                var report = XstsReportBuilder.Build(
                    new[] { Row("设备", "DP-A", "AA0"), Row("主电源", "", "AF1") },
                    new[] { Row("设备", "DP-A"), Row("主电源", "DP-01"), Row("主电源", "DP-02") });
                var window = new XstsWindow(report, "");
                try
                {
                    ReviewUiTest.Show(window, 1.5);
                    Assert.Equal(1, report.UnresolvedCircuitCount);
                    Assert.Equal(1, report.MissingCircuitCount);
                    Assert.Contains("已选回路 2 / 应有 3", window.Coverage);
                    Assert.Contains("同名回路待确认 1", window.Coverage);
                    Assert.DoesNotContain("有效回路", window.Coverage);
                    Assert.Contains("AF1", window.NextStep);
                    Assert.DoesNotContain("补画", window.NextStep);
                    Assert.Equal("AF1", window.SelectedFrameHandle());
                    string note = Assert.Single(report.Machines.Single().UnresolvedCircuits);
                    Assert.Single(window.DetailRows, row => row.Value.Contains(note));
                    Assert.Contains("设备", window.DetailRows.First().Value);
                    Assert.True(window.DetailToggle.IsVisible);
                    Assert.False(window.DetailScroll.IsVisible);
                    ReviewUiTest.Click(window.DetailToggle);
                    ReviewUiTest.Settle(window);
                    Assert.True(window.DetailScroll.IsVisible);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void Guidance_DistinguishesMissingSelectionFromDuplicateCoverageAndUnavailableData()
        {
            ReviewUiTest.Run(() =>
            {
                var frame = Row("设备", "DP-A", "AB");
                var baseline = new[] { frame, Row("回路2", "DP-B") };
                var missing = new XstsWindow(XstsReportBuilder.Build(new[] { frame }, baseline), "");
                var duplicate = new XstsWindow(XstsReportBuilder.Build(
                    new[] { frame, Row("设备", "DP-A", "AC") }, new[] { frame }), "");
                var failed = new XstsWindow(XstsReportBuilder.Build(new[] { frame }, null,
                    XstsExpectedDataStatus.ReadFailed, "读取失败"), "");
                try
                {
                    Assert.Contains("扩大选集", missing.NextStep);
                    Assert.True(missing.NextStep.IndexOf("补选", StringComparison.Ordinal)
                        < missing.NextStep.IndexOf("补画", StringComparison.Ordinal));
                    Assert.Contains("覆盖已齐 · 重复 1 框待核对", duplicate.NextStep);
                    Assert.Contains("重复图框 1", duplicate.Coverage);
                    Assert.Contains("U1SET", failed.NextStep);
                    Assert.DoesNotContain("补画", failed.NextStep);
                }
                finally { missing.Close(); duplicate.Close(); failed.Close(); }
            });
        }

        [Fact]
        public void CompactReport_RendersThreeRows_SearchRetainsTheBoundMaterialAndUpstreamFields()
        {
            ReviewUiTest.Run(() =>
            {
                var frames = Enumerable.Range(1, 12).Select(i =>
                    new XstsCircuitRecord("MX" + i, "主电源") { FrameHandle = "AB" + i, UpstreamId = "DP-" + i }).ToList();
                frames[0].TableRows.Add(new List<string> { "1", "桥架", "200*100", "m", "23.45", "HIDDEN" });
                var report = XstsReportBuilder.Build(frames, frames);
                var window = new XstsWindow(report, "");
                try
                {
                    ReviewUiTest.Show(window, 1.5);
                    var row = Assert.IsType<DataGridRow>(window.MachineGrid.ItemContainerGenerator.ContainerFromIndex(2));
                    Assert.True(row.TranslatePoint(new Point(0, row.ActualHeight), window.MachineGrid).Y
                        <= window.MachineGrid.ActualHeight + 1);
                    foreach (string query in new[] { "mx1，dp-1", "200*100,23.45", "ab1", "HIDDEN", "", "23.45" })
                    {
                        window.SearchBox.Text = query;
                        Assert.Equal(report.Frames.Where(item => TableInteraction.RowMatches(window.FrameGrid, item, query)),
                            window.FrameGrid.Items.Cast<XstsFrameDetail>());
                    }
                    Assert.Single(window.FrameGrid.Items.Cast<XstsFrameDetail>());
                }
                finally { window.Close(); }
            });
        }
    }
}
