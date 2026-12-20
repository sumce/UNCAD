using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using UNCAD.Core.Stat;
using UNCAD.UI;
using Wpf.Ui.Appearance;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// UX-011/UX-016：窗口/DPI 适配与 UI 回归门禁——1366×768 与 150% 等效工作区下
    /// 窗口不超出工作区；Precision 深浅色令牌满足 WCAG AA 对比度；新交互控件带
    /// AutomationProperties / 实时反馈；大表格搜索筛选保持一致。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class UiRegressionGateTests
    {
        // 1366×768 屏幕扣除 40px 任务栏后的典型工作区（DIP）。
        private static readonly Rect SmallScreen = new Rect(0, 0, 1366, 728);

        // 1366×768 物理屏在 150% 缩放下的 DIP 工作区（WPF 以 DIP 布局）。
        private static readonly Rect SmallScreenAt150Percent =
            new Rect(0, 0, 1366 / 1.5, 728 / 1.5);

        [Fact]
        public void WindowTests_ShareNonParallelWpfCollection()
        {
            // WindowChrome 的属性订阅表是进程共享的，两个独立 STA 并行建窗也会发生竞态。
            var definition = typeof(WpfUiSerialCollection).GetCustomAttributesData()
                .Single(a => a.AttributeType == typeof(CollectionDefinitionAttribute));
            Assert.Contains(definition.NamedArguments,
                a => a.MemberName == nameof(CollectionDefinitionAttribute.DisableParallelization)
                    && true.Equals(a.TypedValue.Value));
            string group = (string)definition.ConstructorArguments[0].Value;
            var ungrouped = typeof(UiRegressionGateTests).Assembly.GetTypes()
                .Where(t => t.Name.EndsWith("WindowTests", StringComparison.Ordinal)
                    || t == typeof(U1uDeviceSyncAndCableLengthTests))
                .Where(t => !t.GetCustomAttributesData().Any(a => a.AttributeType == typeof(CollectionAttribute)
                    && group.Equals(a.ConstructorArguments[0].Value)))
                .Select(t => t.Name).ToArray();
            Assert.Empty(ungrouped);
        }

        [Fact]
        public void WorkArea_1366x768_ClampsOversizedWindowsTo92PercentAndCenters()
        {
            RunSta(() =>
            {
                var window = new XmergeWindow();
                try
                {
                    window.Width = 3000;
                    window.Height = 2000;
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Left = double.NaN;
                    window.Top = double.NaN;
                    UiShell.AdaptWindowToWorkArea(window, SmallScreen);
                    Assert.Equal(Math.Floor(1366 * 0.92), window.Width);
                    Assert.Equal(Math.Floor(728 * 0.92), window.Height);
                    Assert.Equal(WindowStartupLocation.CenterScreen,
                        window.WindowStartupLocation);
                    Assert.True(window.Width <= SmallScreen.Width);
                    Assert.True(window.Height <= SmallScreen.Height);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void WorkArea_1366x768_LargeMinDimensionsAreClampedSoButtonsStayReachable()
        {
            RunSta(() =>
            {
                var window = new XmergeWindow();
                try
                {
                    // FillReview / BatchFillConfirmation 等宽窗的最小宽度 960 / 600；
                    // 即使损坏/过大的 Min 尺寸也必须钳到工作区 92% 内，不能把按钮顶出屏幕。
                    window.MinWidth = 2000;
                    window.MinHeight = 2000;
                    window.Width = 3000;
                    window.Height = 2000;
                    UiShell.AdaptWindowToWorkArea(window, SmallScreen);
                    double maxWidth = Math.Floor(1366 * 0.92);
                    double maxHeight = Math.Floor(728 * 0.92);
                    Assert.True(window.MinWidth <= maxWidth);
                    Assert.True(window.MinHeight <= maxHeight);
                    Assert.True(window.Width <= maxWidth);
                    Assert.True(window.Height <= maxHeight);
                    Assert.True(window.MinWidth >= 320);
                    Assert.True(window.MinHeight >= 240);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void WorkArea_150PercentDpiEquivalent_ClampsMinSizeToVisibleArea()
        {
            RunSta(() =>
            {
                var window = new BatchFillConfirmationWindow(new List<BatchFillConfirmationRow>());
                try
                {
                    UiShell.AdaptWindowToWorkArea(window, SmallScreenAt150Percent);
                    double workMaxWidth = Math.Floor(SmallScreenAt150Percent.Width * 0.92);
                    double workMaxHeight = Math.Floor(SmallScreenAt150Percent.Height * 0.92);
                    // 1366×768@150% 的可用 DIP 只有约 911×485；960×600 的最小尺寸必须收进来。
                    Assert.True(window.MinWidth <= workMaxWidth,
                        "MinWidth=" + window.MinWidth + " workMax=" + workMaxWidth);
                    Assert.True(window.MinHeight <= workMaxHeight,
                        "MinHeight=" + window.MinHeight + " workMax=" + workMaxHeight);
                    Assert.True(window.Width <= Math.Max(window.MinWidth, workMaxWidth));
                    Assert.True(window.Height <= Math.Max(window.MinHeight, workMaxHeight));
                    Assert.True(window.MinWidth >= 320);
                    Assert.True(window.MinHeight >= 240);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void WorkArea_PreservesExplicitPositionAndSizeToContentBehaviour()
        {
            RunSta(() =>
            {
                var positioned = new XmergeWindow();
                try
                {
                    positioned.WindowStartupLocation = WindowStartupLocation.Manual;
                    positioned.Left = 120;
                    positioned.Top = 90;
                    UiShell.AdaptWindowToWorkArea(positioned, SmallScreen);
                    Assert.Equal(WindowStartupLocation.Manual,
                        positioned.WindowStartupLocation);
                    Assert.Equal(120, positioned.Left);
                    Assert.Equal(90, positioned.Top);
                }
                finally { positioned.Close(); }

                var contentSized = new DeviceReserveWindow(new List<DeviceReserveRow>
                {
                    new DeviceReserveRow("M-1", "回路 1")
                });
                try
                {
                    contentSized.SizeToContent = SizeToContent.Height;
                    double before = contentSized.Height;
                    UiShell.AdaptWindowToWorkArea(contentSized, SmallScreen);
                    Assert.Equal(SizeToContent.Height, contentSized.SizeToContent);
                    Assert.True(double.IsNaN(contentSized.Height)
                        || contentSized.Height <= before);
                }
                finally { contentSized.Close(); }
            });
        }

        [Fact]
        public void SourceContract_AllProductionWindowsHaveMinSizeWithin1366x768()
        {
            string wpf = Repo("src", "UNCAD", "UI", "Wpf");
            int windows = 0;
            var violations = new List<string>();
            foreach (string xaml in Directory.GetFiles(wpf, "*.xaml"))
            {
                string text = File.ReadAllText(xaml);
                if (!Regex.IsMatch(text, @"<ui:FluentWindow\b")) continue;
                windows++;
                string name = Path.GetFileName(xaml);
                Match minWidth = Regex.Match(text, @"MinWidth=""([0-9.]+)""");
                Match minHeight = Regex.Match(text, @"MinHeight=""([0-9.]+)""");
                if (minWidth.Success && double.Parse(minWidth.Groups[1].Value,
                        CultureInfo.InvariantCulture) > 960)
                    violations.Add(name + " MinWidth=" + minWidth.Groups[1].Value + " > 960");
                if (minHeight.Success && double.Parse(minHeight.Groups[1].Value,
                        CultureInfo.InvariantCulture) > 600)
                    violations.Add(name + " MinHeight=" + minHeight.Groups[1].Value + " > 600");
            }
            Assert.True(windows >= 25, "生产窗体数量异常少: " + windows);
            Assert.True(violations.Count == 0,
                "以下窗体的最小尺寸在 1366×768 工作区下可能超出：" + Environment.NewLine
                + string.Join(Environment.NewLine, violations));
        }

        [Fact]
        public void PrecisionTokens_MeetWcagContrastInBothThemes()
        {
            foreach (string theme in new[] { "Light", "Dark" })
            {
                Dictionary<string, string> colors = ReadTokens(theme);
                var pairs = new List<Tuple<string, string, string>>
                {
                    Tuple.Create("TextPrimary/Surface", "UncadTextPrimaryBrush", "UncadSurfaceBrush"),
                    Tuple.Create("TextPrimary/Canvas", "UncadTextPrimaryBrush", "UncadCanvasBrush"),
                    Tuple.Create("TextSecondary/Surface", "UncadTextSecondaryBrush", "UncadSurfaceBrush"),
                    Tuple.Create("Ink/Surface", "UncadInkBrush", "UncadSurfaceBrush"),
                    Tuple.Create("Success/SuccessBg", "UncadSuccessFgBrush", "UncadSuccessBgBrush"),
                    Tuple.Create("Warning/WarningBg", "UncadWarningFgBrush", "UncadWarningBgBrush"),
                    Tuple.Create("Danger/DangerBg", "UncadDangerFgBrush", "UncadDangerBgBrush"),
                    Tuple.Create("Info/InfoBg", "UncadInfoFgBrush", "UncadInfoBgBrush")
                };
                if (theme == "Light")
                    pairs.Add(Tuple.Create("OnInk/Ink", "UncadOnInkBrush", "UncadInkBrush"));
                foreach (var pair in pairs)
                {
                    Assert.True(colors.ContainsKey(pair.Item2),
                        theme + " 缺少令牌 " + pair.Item2);
                    Assert.True(colors.ContainsKey(pair.Item3),
                        theme + " 缺少令牌 " + pair.Item3);
                    double ratio = ContrastRatio(colors[pair.Item2], colors[pair.Item3]);
                    Assert.True(ratio >= 4.5, theme + " " + pair.Item1 + " 对比度仅 "
                        + ratio.ToString("0.00", CultureInfo.InvariantCulture)
                        + "，低于 WCAG AA 4.5:1");
                }
            }
        }

        [Fact]
        public void SourceContract_NewInteractiveControlsExposeAutomationAndFeedback()
        {
            string[] xamlFiles =
            {
                "XstsWindow.xaml", "BatchUpdateResultWindow.xaml",
                "PdfExportResultWindow.xaml", "DwgExportResultWindow.xaml",
                "Settings/SettingsLogsPage.xaml"
            };
            foreach (string file in xamlFiles)
            {
                string xaml = File.ReadAllText(Repo("src", "UNCAD", "UI", "Wpf", file));
                Assert.Contains("AutomationProperties.Name=\"搜索", xaml);
                Assert.Contains("AutomationProperties.LiveSetting=\"Polite\"", xaml);
                if (file.EndsWith("SettingsLogsPage.xaml", StringComparison.Ordinal))
                    Assert.Contains("ExportDiagnosticsButton", xaml);
                else
                    Assert.Contains("CopyButton", xaml);
            }
            // 日志页与 XSTS/结果页的关键反馈为实时区域；搜索框有可读名称。
            Assert.Contains("AutomationProperties.Name=\"操作记录详情\"",
                File.ReadAllText(Repo("src", "UNCAD", "UI", "Wpf", "Settings",
                    "SettingsLogsPage.xaml")));
            Assert.Contains("AutomationProperties.Name=\"当前进度\"",
                File.ReadAllText(Repo("src", "UNCAD", "UI", "Wpf", "ProgressWindow.xaml")));
            Assert.Contains("AutomationProperties.Name=\"提交阶段说明\"",
                File.ReadAllText(Repo("src", "UNCAD", "UI", "Wpf", "ProgressWindow.xaml")));
        }

        [Fact]
        public void LargeTable_SearchAndCopyKeepSourceAndCountsConsistent()
        {
            RunSta(() =>
            {
                var report = new XstsReport { FrameCount = 1 };
                for (int index = 0; index < 1200; index++)
                {
                    report.Machines.Add(new XstsMachineSummary("M" + index.ToString("0000"))
                    {
                        ExpectedDataAvailable = true,
                        SelectedCircuitCount = 1,
                        ExpectedCircuitCount = 1,
                        Batch = "B" + (index % 7).ToString(CultureInfo.InvariantCulture),
                        Seq = index.ToString(CultureInfo.InvariantCulture)
                    });
                }
                report.Frames.Add(new XstsFrameDetail
                    { FrameHandle = "F1", MachineId = "M1199", CircuitName = "C1" });
                var window = new XstsWindow(report, null);
                try
                {
                    window.Show();
                    Pump(3);
                    Assert.Equal(1200, window.MachineGrid.Items.Count);
                    window.SearchBox.Text = "M1199";
                    Pump(2);
                    Assert.Equal(1, window.MachineGrid.Items.Count);
                    Assert.Contains("显示 1 / 1200 条", window.FilterCountText.Text);
                    window.SearchBox.Text = "";
                    Pump(2);
                    Assert.Equal(1200, window.MachineGrid.Items.Count);
                    string tsv = window.BuildCurrentTsv();
                    Assert.Equal(1201, tsv.Split(new[] { "\r\n" },
                        StringSplitOptions.RemoveEmptyEntries).Length);
                    Assert.Equal(1200, report.Machines.Count);
                }
                finally { window.Close(); }
            });
        }

        private static Dictionary<string, string> ReadTokens(string theme)
        {
            string xaml = File.ReadAllText(Repo("src", "UNCAD", "UI", "Wpf", "Themes",
                "Precision" + theme + ".xaml"));
            var tokens = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match match in Regex.Matches(xaml,
                @"x:Key=""(?<key>\w+)""\s+Color=""(?<color>#[0-9A-Fa-f]{6})"""))
                tokens[match.Groups["key"].Value] = match.Groups["color"].Value;
            return tokens;
        }

        private static double ContrastRatio(string first, string second)
        {
            double a = RelativeLuminance(first);
            double b = RelativeLuminance(second);
            double lighter = Math.Max(a, b);
            double darker = Math.Min(a, b);
            return (lighter + 0.05) / (darker + 0.05);
        }

        private static double RelativeLuminance(string hex)
        {
            string value = (hex ?? "").TrimStart('#');
            if (value.Length != 6) throw new FormatException("颜色格式应为 #RRGGBB: " + hex);
            double[] channels = new double[3];
            for (int index = 0; index < 3; index++)
            {
                double channel = int.Parse(value.Substring(index * 2, 2),
                    NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255d;
                channels[index] = channel <= 0.03928
                    ? channel / 12.92
                    : Math.Pow((channel + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2];
        }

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
