using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using UNCAD.Infra;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// UX-005：U1SET 日志页的任务中心化——操作ID/阶段/事务/详情条、搜索与结果筛选、
    /// 脱敏诊断导出；筛选只改变界面与导出范围，不修改 JSONL 记录。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class OperationLogsPageTests : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(),
            "uncad-logs-ui-tests", Guid.NewGuid().ToString("N"));

        public OperationLogsPageTests()
        {
            OperationLog.ResetDirectoryForTests();
            OperationLog.SetDirectoryForTests(_directory);
            OperationLog.SetRetentionMonthsForTests(6);
        }

        public void Dispose()
        {
            OperationLog.ResetDirectoryForTests();
            try { Directory.Delete(_directory, true); } catch { }
        }

        [Fact]
        public void LogsPage_SearchesFiltersShowsTaskDetailAndExportsSanitizedDiagnostics()
        {
            RunSta(() =>
            {
                string originalAccount = OnlineLicenseMonitor.StoredAccount;
                try
                {
                    const string account = "alice@example.test";
                    Settings.Set(ConfigKeys.OnlineAuthorizationCode, account);
                    SeedEntries(account);
                    string logFile = Path.Combine(_directory,
                        OperationLog.FileNameFor(DateTime.Now));
                    string logBefore = File.ReadAllText(logFile);

                    var window = new SettingsWindow(11);
                    window.Show();
                    Pump(3);
                    SettingsLogsPage page = window.LogsPage;
                    DataGridAssertions(page);

                    // 0) 初始：三条记录全部可见，自动选中首条（最新 U1U），详情条展示任务信息。
                    Assert.Equal(3, page.OperationLogGrid.Items.Count);
                    Assert.Equal(3, window.VisibleOperationEntries.Count);
                    Assert.Equal(Visibility.Visible, page.OperationDetailPanel.Visibility);
                    string detail = page.OperationDetailText.Text;
                    Assert.Contains("操作ID：" + window.VisibleOperationEntries[0].OperationId, detail);
                    Assert.Contains("命令：U1U", detail);
                    Assert.Contains("事务：已提交", detail);
                    Assert.Contains("阶段：", detail);
                    Assert.Contains("预检", detail);
                    Assert.Contains("写入图纸", detail);
                    Assert.Contains("写入 2 个图框", detail);
                    Assert.Contains(@"C:\out\M-2F-01\[BOQ]M-2F-01.xlsx", detail);
                    Assert.Contains("显示 3 / 共 3 条", page.OperationStatus.Text);
                    Assert.True(page.ExportDiagnosticsButton.IsEnabled);

                    // 1) 搜索明细/阶段（多词 AND）：只显示 U1F 失败记录。
                    page.OperationSearchBox.Text = "损坏";
                    Pump(2);
                    Assert.Equal(1, page.OperationLogGrid.Items.Count);
                    Assert.Contains("U1F", detailText(page));
                    Assert.Contains("失败", detailText(page));
                    Assert.Contains("显示 1 / 共 3 条（已筛选）", page.OperationStatus.Text);

                    page.OperationSearchBox.Text = "U1U 预检";
                    Pump(2);
                    Assert.Equal(1, page.OperationLogGrid.Items.Count);
                    Assert.Contains("U1U", detailText(page));

                    // 2) 无命中：显示空态与原因，隐藏表格与详情，禁用导出。
                    page.OperationSearchBox.Text = "不存在的关键词";
                    Pump(2);
                    Assert.Equal(0, page.OperationLogGrid.Items.Count);
                    Assert.Equal(Visibility.Collapsed, page.OperationLogGrid.Visibility);
                    Assert.Equal(Visibility.Visible, page.OperationEmpty.Visibility);
                    Assert.Equal("没有匹配的操作记录", page.OperationEmpty.Title);
                    Assert.Equal(Visibility.Collapsed, page.OperationDetailPanel.Visibility);
                    Assert.False(page.ExportDiagnosticsButton.IsEnabled);

                    // 3) 清空搜索后按结果筛选。
                    page.OperationSearchBox.Text = "";
                    Pump(2);
                    page.OperationResultFilter.SelectedIndex = 2; // 失败
                    Pump(2);
                    Assert.Equal(1, page.OperationLogGrid.Items.Count);
                    Assert.Contains("U1F", detailText(page));
                    page.OperationResultFilter.SelectedIndex = 3; // 已取消
                    Pump(2);
                    Assert.Equal(1, page.OperationLogGrid.Items.Count);
                    Assert.Contains("U1L", detailText(page));
                    page.OperationResultFilter.SelectedIndex = 0; // 全部
                    Pump(2);
                    Assert.Equal(3, page.OperationLogGrid.Items.Count);

                    // 4) 导出当前筛选结果：路径、账号、机台/业务文件名都必须脱敏。
                    page.OperationSearchBox.Text = "M-2F-01";
                    Pump(2);
                    Assert.Equal(1, page.OperationLogGrid.Items.Count);
                    string exportPath = Path.Combine(_directory, "diagnostics", "report.txt");
                    window.ExportOperationDiagnostics(exportPath);
                    string report = File.ReadAllText(exportPath);
                    Assert.Contains(OperationDiagnosticExport.RedactionNotice, report);
                    Assert.Contains("记录数: 1", report);
                    Assert.Contains("范围: 当前筛选：结果=全部结果", report);
                    Assert.Contains("关键词=1 个（已隐藏）", report);
                    Assert.Contains("BOQ: <输出文件已脱敏>", report);
                    Assert.Contains("事务: 已提交", report);
                    Assert.DoesNotContain(account, report);
                    Assert.DoesNotContain("M-2F-01", report);
                    Assert.DoesNotContain(@"C:\out", report);
                    Assert.Contains("已导出脱敏诊断", page.OperationStatus.Text);

                    // 5) 搜索/筛选/导出都不改 JSONL 记录本身；刷新才重新读取文件。
                    Assert.Equal(logBefore, File.ReadAllText(logFile));
                    page.OperationSearchBox.Text = "";
                    page.OperationResultFilter.SelectedIndex = 0;
                    Pump(2);
                    using (OperationLogScope scope = OperationLog.Begin("U1DWG", "导出图纸"))
                        scope.Complete("新增一条");
                    page.RefreshButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Pump(2);
                    Assert.Equal(4, window.VisibleOperationEntries.Count);

                    // 6) 刷新后新记录立即可见。
                    Assert.Contains("显示 4 / 共 4 条", page.OperationStatus.Text);
                    window.Close();
                }
                finally
                {
                    Settings.Set(ConfigKeys.OnlineAuthorizationCode, originalAccount ?? "");
                    OperationLog.ResetDirectoryForTests();
                }
            });
        }

        private static void DataGridAssertions(SettingsLogsPage page)
        {
            Assert.True(page.OperationLogGrid.Columns.Count >= 6,
                "操作记录表应含 时间/命令/结果/摘要/耗时/阶段 六列");
            Assert.True(page.OperationLogGrid.IsReadOnly);
            Assert.NotNull(page.OperationSearchBox);
            Assert.Equal(4, page.OperationResultFilter.Items.Count);
            Assert.True(page.ExportDiagnosticsButton.IsEnabled,
                "有记录时导出按钮应可用");
        }

        private static string detailText(SettingsLogsPage page)
            => page.OperationDetailText.Text;

        private void SeedEntries(string account)
        {
            // 先写最旧：U1L 取消 → U1F 失败 → U1U 成功（ReadRecent 新的在前）。
            using (OperationLogScope scope = OperationLog.Begin("U1L", "绘制线段"))
                scope.Cancel("用户取消（ESC）");
            using (OperationLogScope scope = OperationLog.Begin("U1F", "生成清单"))
            {
                using (scope.BeginStage("写入 CAD 表格"))
                    scope.Fail("目标表格已损坏：C:\\temp\\secret.xlsx");
            }
            using (OperationLogScope scope = OperationLog.Begin("U1U", "更新清单"))
            {
                scope.Machine("M-2F-01", "AC Rack 2-1");
                scope.Output("BOQ", @"C:\out\M-2F-01\[BOQ]M-2F-01.xlsx");
                using (scope.BeginStage("预检"))
                    Thread.Sleep(5);
                using (scope.BeginStage("写入图纸"))
                    Thread.Sleep(5);
                scope.Transaction(OperationTransactionResult.Committed);
                scope.Complete("写入 2 个图框；账号 " + account);
            }
        }

        private static void RunSta(Action action)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        private static void Pump(int rounds)
        {
            for (int i = 0; i < rounds; i++)
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded,
                    new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(30);
            }
        }
    }
}
