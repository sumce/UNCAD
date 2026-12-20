using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using UNCAD.Core.Excel;
using UNCAD.Infra;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("WpfUiSerial")]
    public sealed class SettingsRefreshInteractionTests
    {
        private const string First = "https://one.invalid/ledger.xlsx";
        private const string Second = "https://two.invalid/ledger.xlsx";

        private static MachineWorkbookSourceResult Refresh(string source)
            => new MachineWorkbookSourceResult
            {
                Updated = source == Second,
                UsedCachedFallback = source != Second,
                Warning = source == Second ? "" : "未能下载",
                Snapshot = new MachineWorkbookSnapshotInfo
                {
                    RefreshedUtc = "2026-02-05T03:04:05Z", RowCount = source == Second ? 22 : 11
                }
            };

        private static void WaitForRefresh(SettingsWindow window)
        {
            var elapsed = Stopwatch.StartNew();
            while (!window.MachinePage.RefreshButton.IsEnabled && elapsed.Elapsed < TimeSpan.FromSeconds(5))
                ReviewUiTest.Settle(window);
            Assert.True(window.MachinePage.RefreshButton.IsEnabled);
        }

        [Fact]
        public void HistoryFiltersAndRestoredValues_AreClean_RealLogSettingIsTracked()
        {
            ReviewUiTest.Run(() =>
            {
                var window = new SettingsWindow(11);
                try
                {
                    ReviewUiTest.Show(window);
                    var logs = window.LogsPage;
                    Assert.Equal(Visibility.Collapsed, window.DirtyBadge.Visibility);
                    logs.OperationSearchBox.Text = "U1DWG";
                    Assert.Equal(Visibility.Collapsed, window.DirtyBadge.Visibility);
                    logs.OperationSearchBox.Clear();
                    logs.OperationResultFilter.SelectedIndex = 1;
                    Assert.Equal(Visibility.Collapsed, window.DirtyBadge.Visibility);
                    int old = logs.LogLevel.SelectedIndex;
                    logs.LogLevel.SelectedIndex = old == 0 ? 1 : 0;
                    Assert.Equal(Visibility.Visible, window.DirtyBadge.Visibility);
                    logs.LogLevel.SelectedIndex = old;
                    Assert.Equal(Visibility.Collapsed, window.DirtyBadge.Visibility);
                    window.ShowPage(1);
                    var offset = window.DrawPage.UnlHeight;
                    double? before = offset.Value;
                    offset.Value = before == offset.Minimum ? offset.Maximum : offset.Minimum;
                    ReviewUiTest.Settle(window);
                    Assert.Equal(Visibility.Visible, window.DirtyBadge.Visibility);
                    offset.Value = before;
                    ReviewUiTest.Settle(window);
                    Assert.Equal(Visibility.Collapsed, window.DirtyBadge.Visibility);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void Refresh_SavesOnlyTheSource_StaleCompletionCannotOverwriteEitherPage()
        {
            ReviewUiTest.Run(() =>
            {
                var queued = new List<Action>();
                var saved = new List<string>();
                var coordinator = new MachineDataRefreshCoordinator(Refresh, queued.Add);
                var window = new SettingsWindow(5, coordinator, saved.Add);
                try
                {
                    ReviewUiTest.Show(window);
                    var page = window.MachinePage;
                    string before = window.DrawPage.UnlText.Text;
                    window.DrawPage.UnlText.Text = before + "TEST";
                    page.FillExcelPath.Text = First;
                    Assert.Empty(queued);
                    ReviewUiTest.Click(page.RefreshButton);
                    Assert.Equal(First, Assert.Single(saved));
                    Assert.Equal(Visibility.Visible, window.DirtyBadge.Visibility);
                    window.DrawPage.UnlText.Text = before;
                    Assert.Equal(Visibility.Collapsed, window.DirtyBadge.Visibility);
                    Assert.Contains("刷新中", page.MachineSnapshotStatus.Text);
                    Assert.False(page.RefreshButton.IsEnabled);
                    page.FillExcelPath.Text = Second;
                    Assert.True(page.RefreshButton.IsEnabled);
                    Assert.DoesNotContain("one.invalid", page.MachineSnapshotStatus.Text);
                    ReviewUiTest.Click(page.RefreshButton);
                    Assert.Equal(2, queued.Count);
                    queued[1]();
                    WaitForRefresh(window);
                    Assert.Contains("已更新", window.OverviewPage.DataSourceText.Text);
                    Assert.Contains("22 个有效回路", page.MachineSnapshotStatus.Text);
                    Assert.Contains("2026-02", window.OverviewPage.DataSourceDetailText.Text);
                    Assert.Contains("two.invalid", window.OverviewPage.DataSourceDetailText.Text);
                    queued[0]();
                    ReviewUiTest.Settle(window);
                    Assert.Contains("22 个有效回路", window.OverviewPage.DataSourceText.Text);
                    Assert.DoesNotContain("未能下载", page.MachineInfoBar.Message);
                    Assert.True(page.RefreshButton.IsEnabled);
                    page.FillExcelPath.Text = First;
                    Assert.Contains("使用旧快照", window.OverviewPage.DataSourceText.Text);
                    Assert.Contains("未能下载", page.MachineInfoBar.Message);
                    page.FillExcelPath.Text = Second;
                    Assert.Contains("已更新", window.OverviewPage.DataSourceText.Text);
                    Assert.Equal(2, queued.Count);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void SharedSnapshot_AnotherCadCanReplaceOrRemoveTheLastResult()
        {
            ReviewUiTest.Run(() =>
            {
                var previous = Refresh(First);
                var stored = previous.Snapshot;
                var coordinator = new MachineDataRefreshCoordinator(_ => previous,
                    run => run(), _ => stored);
                coordinator.TryStartManualRefresh(First);
                var window = new SettingsWindow(5, coordinator, saved => throw new InvalidOperationException());
                try
                {
                    ReviewUiTest.Show(window);
                    var page = window.MachinePage;
                    page.FillExcelPath.Text = First;
                    Assert.Contains("使用旧快照", page.MachineSnapshotStatus.Text);
                    Assert.True(page.MachineInfoBar.IsOpen);
                    page.FillExcelPath.Clear();
                    stored = new MachineWorkbookSnapshotInfo
                    {
                        RowCount = 37, WorkbookHash = "other", RefreshedUtc = "2026-03-01T05:00:00Z"
                    };
                    page.FillExcelPath.Text = First;
                    Assert.Contains("37 个有效回路", page.MachineSnapshotStatus.Text);
                    Assert.Contains("已就绪", window.OverviewPage.DataSourceText.Text);
                    Assert.False(page.MachineInfoBar.IsOpen);
                    page.FillExcelPath.Clear();
                    stored = null;
                    page.FillExcelPath.Text = First;
                    Assert.Contains("无可用数据", window.OverviewPage.DataSourceText.Text);
                    Assert.DoesNotContain("37 个有效回路", page.MachineSnapshotStatus.Text);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void WatchingFromCadWithoutSynchronizationContext_UpdatesOnTheWindowDispatcher()
        {
            ReviewUiTest.Run(() =>
            {
                var queued = new List<Action>();
                var coordinator = new MachineDataRefreshCoordinator(Refresh, queued.Add);
                coordinator.TryStartManualRefresh(Second);
                var window = new SettingsWindow(5, coordinator, saved => throw new InvalidOperationException());
                try
                {
                    var prior = SynchronizationContext.Current;
                    try
                    {
                        SynchronizationContext.SetSynchronizationContext(null);
                        window.MachinePage.FillExcelPath.Text = Second;
                    }
                    finally { SynchronizationContext.SetSynchronizationContext(prior); }
                    ReviewUiTest.Show(window);
                    Assert.False(window.MachinePage.RefreshButton.IsEnabled);
                    ThreadPool.QueueUserWorkItem(_ => queued[0]());
                    WaitForRefresh(window);
                    Assert.Contains("已更新", window.OverviewPage.DataSourceText.Text);
                    Assert.Contains("22 个有效回路", window.MachinePage.MachineSnapshotStatus.Text);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void U1DataTaskIsObservedOnOpen_CanCloseAndRecoverItsOldSnapshotStatus()
        {
            ReviewUiTest.Run(() =>
            {
                var queued = new List<Action>();
                var coordinator = new MachineDataRefreshCoordinator(Refresh, queued.Add);
                coordinator.TryStartManualRefresh(First, out var started);
                var first = new SettingsWindow(5, coordinator, source => throw new InvalidOperationException());
                try
                {
                    first.MachinePage.FillExcelPath.Text = First;
                    ReviewUiTest.Show(first);
                    Assert.False(first.MachinePage.RefreshButton.IsEnabled);
                    Assert.Contains("刷新中", first.OverviewPage.DataSourceText.Text);
                }
                finally { first.Close(); }
                Assert.Single(queued)();
                ReviewUiTest.Settle(first);
                Assert.True(started.IsCompleted);
                Assert.Contains("刷新中", first.OverviewPage.DataSourceText.Text);
                var reopened = new SettingsWindow(5, coordinator, source => throw new InvalidOperationException());
                try
                {
                    reopened.MachinePage.FillExcelPath.Text = First;
                    ReviewUiTest.Show(reopened);
                    Assert.Contains("使用旧快照", reopened.MachinePage.MachineSnapshotStatus.Text);
                    Assert.Contains("11 个有效回路", reopened.OverviewPage.DataSourceText.Text);
                    Assert.Contains("未能下载", reopened.MachinePage.MachineInfoBar.Message);
                    Assert.Single(queued);
                }
                finally { reopened.Close(); }
            });
        }

        [Fact]
        public void OperationDetail_LegacyAggregateAndSeparateCoverageAreDistinct()
        {
            var entry = new OperationLogEntry
            {
                MachineCount = 1, CircuitCount = 2,
                PendingFrameHandles = new[] { "AF1" }, OutputPaths = new[] { "a.pdf", "b.pdf" },
                Stages = Array.Empty<OperationStageRecord>()
            };
            string old = SettingsWindow.FormatOperationDetail(entry);
            Assert.Contains("机台/回路数：1", old);
            Assert.DoesNotContain("已确认回路", old);
            entry.HasSeparateCounts = true;
            string details = SettingsWindow.FormatOperationDetail(entry);
            Assert.Contains("机台 1 台 · 已确认回路 2 条 · 待确认图框 1 个 · 输出文件 2 个", details);
            Assert.Contains("待确认图框句柄：AF1", details);
        }
    }
}
