using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// UX-003/UX-004：进度窗的阶段、耗时、ETA（仅在样本足够时）、警告/失败计数、
    /// 锁等待、安全取消边界与“关闭不能冒充取消”的契约。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class ProgressWindowFeedbackTests
    {
        [Theory]
        [InlineData(0, "00:00")]
        [InlineData(65, "01:05")]
        [InlineData(3723, "1:02:03")]
        [InlineData(-5, "00:00")]
        public void FormatElapsed_UsesMinutesOrHours(int seconds, string expected)
            => Assert.Equal(expected, ProgressWindow.FormatElapsed(
                TimeSpan.FromSeconds(seconds)));

        [Theory]
        [InlineData(2, 10, 3000, false)] // 已完成不足 3 项
        [InlineData(3, 10, 1999, false)] // 耗时不足 2 秒
        [InlineData(3, 10, 3000, true)]
        [InlineData(10, 10, 3000, false)] // 已完成，无需 ETA
        [InlineData(0, 10, 3000, false)]
        [InlineData(3, 0, 3000, false)]
        public void EstimateRemaining_OnlyAppearsWithEnoughEvidence(
            int current, int total, int elapsedMs, bool expectValue)
        {
            TimeSpan? eta = ProgressWindow.EstimateRemaining(
                TimeSpan.FromMilliseconds(elapsedMs), current, total);
            Assert.Equal(expectValue, eta.HasValue);
            if (expectValue)
            {
                // 3 项用 3 秒，剩 7 项 → 约 7 秒。
                Assert.Equal(TimeSpan.FromSeconds(7), eta.Value);
            }
        }

        [Fact]
        public void ProgressWindow_ShowsStageElapsedIssuesAndNeverClaimsSuccess()
        {
            RunSta(() =>
            {
                var window = new ProgressWindow("U1U 批量更新");
                window.Show();
                Pump(2);
                window.SetStage("读取图框身份");
                window.Update("处理 M-2F-01 / AC Rack 2-1", 3, 10);
                Pump(1);
                Assert.Equal("读取图框身份", window.StageText.Text);
                Assert.Equal(Visibility.Visible, window.StageText.Visibility);
                Assert.Contains("M-2F-01", window.StatusText.Text);
                Assert.Equal("3 / 10", window.CountText.Text);
                Assert.StartsWith("耗时 ", window.ElapsedText.Text);
                // 样本时间不足，不展示误导性的 ETA。
                Assert.Equal(Visibility.Collapsed, window.EtaText.Visibility);

                window.ReportIssues(2, 1);
                Pump(1);
                Assert.Equal("警告 2 · 失败 1", window.IssueText.Text);
                Assert.Equal(Visibility.Visible, window.IssueText.Visibility);
                window.ReportIssues(2, 0);
                Assert.Equal("警告 2", window.IssueText.Text);
                window.ReportIssues(0, 0);
                Assert.Equal(Visibility.Collapsed, window.IssueText.Visibility);

                // 进度窗只陈述当前状态，不得自行宣告业务成功。
                string ownText = window.StageText.Text + window.StatusText.Text
                    + window.IssueText.Text + window.CommitNote.Text;
                Assert.DoesNotContain("成功", ownText);
                Assert.DoesNotContain("已完成", ownText);

                window.SetIndeterminate("提交变更：AutoCAD 正在重生成…");
                Pump(1);
                Assert.True(window.Bar.IsIndeterminate);
                Assert.Equal(Visibility.Collapsed, window.EtaText.Visibility);
                Assert.Equal("", window.CountText.Text);
                window.CloseByOwner();
                Pump(1);
            });
        }

        [Fact]
        public void ProgressWindow_ShowsEtaOnlyAfterEnoughSamplesAndElapsedTime()
        {
            RunSta(() =>
            {
                var window = new ProgressWindow("U1PDF 出图");
                window.Show();
                Pump(2);
                window.Update("出图 M-2F-01", 2, 10);
                Assert.Equal(Visibility.Collapsed, window.EtaText.Visibility);
                Thread.Sleep(2100);
                window.Update("出图 M-2F-01", 3, 10);
                Pump(1);
                Assert.Equal(Visibility.Visible, window.EtaText.Visibility);
                Assert.StartsWith("预计剩余 ", window.EtaText.Text);
                Assert.True(window.Elapsed >= TimeSpan.FromSeconds(2));
                window.CloseByOwner();
                Pump(1);
            });
        }

        [Fact]
        public void LockWait_IsExplicitAndClearedWhenProgressResumes()
        {
            RunSta(() =>
            {
                var window = new ProgressWindow("U1U 写入");
                window.Show();
                Pump(2);
                window.SetLockWait("等待写入锁：输出文件被其他程序占用…");
                Pump(1);
                Assert.Equal("等待写入锁", window.StageText.Text);
                Assert.True(window.Bar.IsIndeterminate);
                Assert.Contains("尚未开始写入", window.IssueText.Text);
                Assert.Equal(Visibility.Visible, window.IssueText.Visibility);

                // 恢复进度后锁等待提示必须消失，不能一直挂着误导用户。
                window.Update("写入图框", 1, 5);
                Pump(1);
                Assert.False(window.Bar.IsIndeterminate);
                Assert.Equal(Visibility.Collapsed, window.IssueText.Visibility);
                window.CloseByOwner();
                Pump(1);
            });
        }

        [Fact]
        public void SynchronousUpdatesDispatchPendingCancelAtTheNextSafeBoundary()
        {
            RunSta(() =>
            {
                var window = new ProgressWindow("工程量核对");
                try
                {
                    window.Show();
                    int calls = 0;
                    window.EnableSafeCancel("图框读取完成后取消", () => ++calls);
                    window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Click(window)));
                    window.Update("核对图框", 1, 20);
                    Assert.Equal(1, calls);
                    Assert.False(window.CanCancel);
                }
                finally { window.CloseByOwner(); }
            });
        }

        [Fact]
        public void SafeCancel_ClickInvokesBoundaryOnceAndNeverClosesTheWindow()
        {
            RunSta(() =>
            {
                var window = new ProgressWindow("XLAYOUT 排版写入");
                window.Show();
                Pump(2);
                int cancelCalls = 0;
                window.EnableSafeCancel("仅取消尚未处理的图框；已处理图框保持原位。",
                    () => cancelCalls++);
                Assert.True(window.CanCancel);
                Assert.Equal(Visibility.Visible, window.CancelButton.Visibility);
                Click(window);
                Pump(1);
                Assert.Equal(1, cancelCalls);
                Assert.False(window.CanCancel);
                Assert.Equal("正在取消", window.StageText.Text);
                Assert.True(window.IsVisible, "点取消不得直接关窗冒充取消");

                // 重复点击不再触发；用户点标题栏 X 也不能关窗。
                Click(window);
                Assert.Equal(1, cancelCalls);
                window.Close();
                Pump(1);
                Assert.True(window.IsVisible, "用户关闭不得绕过命令收尾");

                // 业务层在安全点收尾后才允许关闭。
                window.CloseByOwner();
                Pump(2);
                Assert.False(window.IsVisible);
            });
        }

        [Fact]
        public void CommitBoundary_PermanentlyDisablesCancellation()
        {
            RunSta(() =>
            {
                var window = new ProgressWindow("U1U 提交");
                window.Show();
                Pump(2);
                int cancelCalls = 0;
                window.EnableSafeCancel("仅取消预检阶段。", () => cancelCalls++);
                window.EnterCommitBoundary("CAD 事务与 BOQ 写入已开始，此阶段不可取消。");
                Pump(1);
                Assert.False(window.CanCancel);
                Assert.Equal(Visibility.Collapsed, window.CancelButton.Visibility);
                Assert.Contains("不可取消", window.CommitNote.Text);
                Assert.Equal("提交写入（不可取消）", window.StageText.Text);
                Click(window);
                Assert.Equal(0, cancelCalls);
                window.EnableSafeCancel("试图在提交后重新开放", () => cancelCalls++);
                Assert.False(window.CanCancel);
                Click(window);
                Assert.Equal(0, cancelCalls);
                window.CloseByOwner();
                Pump(2);
            });
        }

        [Fact]
        public void SourceContract_ProgressWindowNeverClosesOnUserActionOrClaimsSuccess()
        {
            string xaml = File.ReadAllText(Repo("src", "UNCAD", "UI", "Wpf",
                "ProgressWindow.xaml"));
            Assert.DoesNotContain("成功", xaml);
            Assert.DoesNotContain("已完成", xaml);
            string code = File.ReadAllText(Repo("src", "UNCAD", "UI", "Wpf",
                "ProgressWindow.xaml.cs"));
            Assert.Contains("if (!_closeByOwner) args.Cancel = true;", code);
            Assert.Contains("public void CloseByOwner()", code);
            Assert.Contains("public void EnableSafeCancel(", code);
            Assert.Contains("public void EnterCommitBoundary(", code);
            // 唯一合法的关闭入口是 CloseByOwner；构造函数与拦截器不得直接对用户关闭放行。
            Assert.Contains("internal bool CanCancel", code);
            string feature = File.ReadAllText(Repo("src", "UNCAD", "Features", "PdfExport",
                "PdfExportFeature.cs"));
            Assert.Contains("renderProgress.SetStage(", feature);
            Assert.Contains("renderProgress.ReportIssues(", feature);
        }

        private static void Click(ProgressWindow window)
            => window.CancelButton.RaiseEvent(
                new RoutedEventArgs(ButtonBase.ClickEvent));

        private static string Repo(params string[] parts)
            => Path.Combine(new[] { Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", "..")) }.Concat(parts).ToArray());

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
