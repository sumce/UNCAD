using System;
using System.IO;
using System.Linq;
using System.Threading;
using UNCAD.Core.Dwg;
using UNCAD.Core.Geometry;
using UNCAD.Features.XLayout;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// 3.0 WPF Xmerge 选择窗（D-038，P2 模式）：递归扫描只收 DWG、去重排序、
    /// 移除选中、空列表不得确认（权威校验在按钮里）。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class XmergeWindowTests : IDisposable
    {
        private readonly string _root = CreateTempRoot();

        [Fact]
        public void BatchProgress_CancelBeforeWriteAndHideWhileConfirmingBadFiles()
        {
            ReviewUiTest.Run(() =>
            {
                using var small = new XmergeProgress();
                small.Report(XmergeStage.Sources, 0, 2, "first.dwg");
                small.Report(XmergeStage.Committing, 0, 400, "");
                Assert.Null(small.Window);
                using var progress = new XmergeProgress();
                progress.Report(XmergeStage.Sources, 0, 464, "first.dwg");
                Assert.True(progress.Window.CanCancel);
                Assert.Contains("first.dwg", progress.Window.StatusText.Text);
                progress.HideForConfirmation();
                Assert.False(progress.Window.IsVisible);
                progress.Report(XmergeStage.Layout, 0, 460, "");
                Assert.True(progress.Window.IsVisible);
                Assert.Contains("排列图框", progress.Window.StageText.Text);
                Click(progress.Window.CancelButton);
                var error = Assert.Throws<OperationCanceledException>(() =>
                    progress.Report(XmergeStage.Layout, 1, 460, ""));
                Assert.Contains("未写入", error.Message);
                Assert.Throws<OperationCanceledException>(() =>
                    progress.Report(XmergeStage.Committing, 0, 16000, ""));
            });
        }

        [Fact]
        public void BatchProgress_CommitIsIndeterminateAndNoLongerCancellable()
        {
            ReviewUiTest.Run(() =>
            {
                var progress = new XmergeProgress();
                using (progress)
                {
                    progress.Report(XmergeStage.Sources, 0, 464, "first.dwg");
                    progress.Report(XmergeStage.Sources, 464, 464, "last.dwg");
                    Assert.Contains("last.dwg", progress.Window.StatusText.Text);
                    progress.Report(XmergeStage.Layout, 464, 464, "");
                    progress.Report(XmergeStage.Verifying, 0, 16719, "");
                    Assert.True(progress.Window.CanCancel);
                    Assert.Contains("核对排版", progress.Window.StageText.Text);
                    progress.Report(XmergeStage.Committing, 0, 16719, "");
                    Assert.False(progress.Window.CanCancel);
                    Assert.True(progress.Window.Bar.IsIndeterminate);
                    Assert.Contains("16719", progress.Window.StatusText.Text);
                }
                Assert.False(progress.Window.IsVisible);
            });
        }

        [Fact]
        public void AxisReview_FiltersCopiesAndLocatesTheMergedFrameEvenWhenSourceHandlesMatch()
        {
            ReviewUiTest.Run(() =>
            {
                XmergeConflict Row(string name, string circuit, string tag, double offset)
                {
                    var item = new XLayoutFrameItem("DEMO01", circuit,
                        new FrameRectangle("60", 50, 20, 150, 90));
                    return new XmergeConflict(@"D:\Demo\" + name, "60", tag,
                        "11/A (#1A)  ·  12/B (#1F)", new XLayoutPlacement(item, offset, -300, 0, ""), 5);
                }
                var rows = new[] { Row("01_Pump.dwg", "循环泵 01", "DS", 1200),
                    Row("02_Fan.dwg", "排风机 02", "UPSTREAM_INFO", 1400) };
                XmergeConflict selected = null;
                var w = new XmergeReviewWindow(rows, 2, 2) { LocateRequested = row => selected = row };
                try
                {
                    ReviewUiTest.Show(w);
                    ReviewUiTest.Capture(w, "xmerge-conflicts", "UNCAD_POSITION_SHOTS");
                    Assert.Equal(2, w.RowsGrid.Items.Count);
                    Click(w.Locate);
                    Assert.Same(rows[0], selected);
                    Assert.Equal(1250, selected.Target.MinX);
                    Assert.Equal(-210, selected.Target.MaxY);
                    Assert.Equal(5, selected.Elevation);
                    w.Query.Text = "fan UPSTREAM_INFO #1F";
                    Assert.Single(w.RowsGrid.Items.Cast<XmergeConflict>());
                    Assert.Contains("上游配电", w.ValuesText.Text);
                    Assert.Contains("02_Fan.dwg", w.PathText.Text);
                    string copy = TableInteraction.BuildTsv(w.RowsGrid, w.RowsGrid.Items);
                    Assert.Contains("源图框", copy);
                    Assert.Contains(rows[1].FilePath, copy);
                    Assert.DoesNotContain("01_Pump", copy);
                    Click(w.Locate);
                    Assert.Same(rows[1], selected);
                    Assert.Equal(1450, selected.Target.MinX);
                    w.LocateRequested = row => throw new InvalidOperationException("模拟视图丢失");
                    Click(w.Locate);
                    Assert.Contains("已合并，定位失败", w.Feedback.Text);
                    w.Query.Text = "missing";
                    Assert.False(w.Locate.IsEnabled || w.CopyButton.IsEnabled);
                    Assert.Empty(w.PathText.Text);
                    w.Query.Clear();
                    Assert.True(w.Locate.IsEnabled && w.CopyButton.IsEnabled);
                }
                finally { w.Close(); }
            });
        }

        [Fact]
        public void Window_StartsEmptyAndBlocksConfirmWithoutFiles()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var window = new XmergeWindow();
                    window.Show();
                    Pump(3);

                    Assert.Empty(window.Files);
                    Assert.Equal("将文件或文件夹拖到此处", window.HintText.Text);
                    Assert.True(window.Resources.MergedDictionaries.Count >= 2,
                        "Fluent 主题字典必须按窗口合并");
                    Assert.True(window.MergeButton.IsDefault, "开始合并必须是默认按钮");
                    Assert.True(window.CancelButton.IsCancel, "取消必须是取消按钮");

                    // 空列表：确认被拦下，窗口不带着 Confirmed 关闭。
                    Click(window.MergeButton);
                    Pump(2);
                    Assert.False(window.Confirmed);
                    Assert.True(window.WarningBar.IsOpen);
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        [Fact]
        public void AddPaths_ScansFoldersRecursivelyAndKeepsDwgOnly()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    string first = WriteDwg("top.dwg");
                    string second = WriteDwg(Path.Combine("sub", "nested.dwg"));
                    WriteDwg("ignored.txt");
                    var window = new XmergeWindow();
                    window.Show();
                    Pump(2);

                    window.AddPaths(new[] { _root, first });
                    Pump(2);

                    Assert.Equal(2, window.Files.Count);
                    Assert.Contains(second, window.Files, StringComparer.OrdinalIgnoreCase);
                    Assert.Equal("已添加 2 个 DWG 文件", window.HintText.Text);

                    Click(window.MergeButton);
                    Pump(2);
                    Assert.True(window.Confirmed);
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        [Fact]
        public void RemoveSelected_RemovesOnlyChosenFiles()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    string first = WriteDwg("first.dwg");
                    string second = WriteDwg("second.dwg");
                    var window = new XmergeWindow();
                    window.Show();
                    Pump(2);

                    window.AddPaths(new[] { first, second });
                    window.FileList.SelectedItem = window.Files[0];
                    Click(window.RemoveButton);
                    Pump(2);

                    Assert.Single(window.Files);
                    Assert.Contains(second, window.Files, StringComparer.OrdinalIgnoreCase);
                    Assert.Equal("已添加 1 个 DWG 文件", window.HintText.Text);
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        [Fact]
        public void ClosingDuringInitialScan_IgnoresLateDiscoveryCleanly()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    WriteDwg("queued.dwg");
                    var window = new XmergeWindow(new[] { _root });
                    window.Show();
                    // Close immediately while Loaded async scan may still be running.
                    window.Close();
                    Pump(5);
                    Assert.False(window.Confirmed);
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        private string WriteDwg(string relative)
        {
            string path = Path.Combine(_root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "stub");
            return path;
        }

        private static string CreateTempRoot()
        {
            string path = Path.Combine(Path.GetTempPath(),
                "UNCAD.XmergeWindowTests." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void Click(System.Windows.Controls.Primitives.ButtonBase button)
        {
            // Wpf.Ui 的 Button 不是原生 Button，AutomationPeer 不认；
            // 直接抬 ClickEvent 路由事件，与用户点击走同一条处理链。
            Assert.NotNull(button);
            button.RaiseEvent(new System.Windows.RoutedEventArgs(
                System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));
        }

        private static void Pump(int rounds)
        {
            for (var i = 0; i < rounds; i++)
            {
                var frame = new System.Windows.Threading.DispatcherFrame();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Loaded,
                    new Action(() => frame.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                Thread.Sleep(30);
            }
        }
    }
}
