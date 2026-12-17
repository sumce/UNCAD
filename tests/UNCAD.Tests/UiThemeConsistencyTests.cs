using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using UNCAD.Infra;
using UNCAD.UI;
using Wpf.Ui.Appearance;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// UX-001：主题解析集中管理 + 全部生产窗体主题一致。
    /// 偏好值 light（默认）/dark/system 只决定窗体级主题；WPF-UI 字典仍按窗口合并，
    /// 绝不写 AutoCAD 的 Application.Current 资源（D-038）。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class UiThemeConsistencyTests
    {
        [Theory]
        [InlineData(null, "light")]
        [InlineData("", "light")]
        [InlineData("  LIGHT ", "light")]
        [InlineData("Dark", "dark")]
        [InlineData(" system ", "system")]
        [InlineData("sepia", "light")]
        public void Normalize_UnknownOrEmptyFallsBackToLight(string value, string expected)
            => Assert.Equal(expected, UiThemePreference.Normalize(value));

        [Theory]
        [InlineData("light", true, ApplicationTheme.Light)]
        [InlineData("light", false, ApplicationTheme.Light)]
        [InlineData("dark", false, ApplicationTheme.Dark)]
        [InlineData("dark", true, ApplicationTheme.Dark)]
        [InlineData("system", true, ApplicationTheme.Dark)]
        [InlineData("system", false, ApplicationTheme.Light)]
        [InlineData("bogus", true, ApplicationTheme.Light)]
        public void Resolve_MapsPreferenceAndSystemMode(string preference, bool systemDark,
            ApplicationTheme expected)
            => Assert.Equal(expected, UiThemePreference.Resolve(preference, systemDark));

        [Fact]
        public void ConfiguredDarkTheme_ReachesWindowResources_AndLightSwitchesBack()
        {
            RunSta(() =>
            {
                string original = ReadThemeSetting();
                try
                {
                    Settings.Set(ConfigKeys.UiTheme, "dark");
                    var window = new OnlineLicenseWindow("主题测试");
                    Assert.Equal(Color.FromRgb(0x1F, 0x1F, 0x1F),
                        ((SolidColorBrush)window.Resources["UncadCanvasBrush"]).Color);
                    Assert.True(window.Resources.Contains("UncadCanvasBrush"));

                    // 改回浅色后重新应用：旧主题字典被移除，不能残留深色令牌。
                    Settings.Set(ConfigKeys.UiTheme, "light");
                    UiShell.ApplyFluentTheme(window);
                    Assert.Equal(Color.FromRgb(0xF5, 0xF5, 0xF5),
                        ((SolidColorBrush)window.Resources["UncadCanvasBrush"]).Color);
                    window.Close();
                }
                finally
                {
                    RestoreThemeSetting(original);
                }
            });
        }

        [Fact]
        public void ConfiguredSystemTheme_MatchesWindowsAppModePreference()
        {
            RunSta(() =>
            {
                string original = ReadThemeSetting();
                try
                {
                    Settings.Set(ConfigKeys.UiTheme, "system");
                    bool systemDark = UiThemePreference.SystemPrefersDark();
                    var window = new OnlineLicenseWindow("跟随系统主题测试");
                    Color actual = ((SolidColorBrush)window.Resources["UncadCanvasBrush"]).Color;
                    Assert.Equal(systemDark ? Color.FromRgb(0x1F, 0x1F, 0x1F)
                        : Color.FromRgb(0xF5, 0xF5, 0xF5), actual);
                    window.Close();
                }
                finally
                {
                    RestoreThemeSetting(original);
                }
            });
        }

        [Fact]
        public void SettingsPage_LoadsSavedThemeAndNormalizesSelection()
        {
            RunSta(() =>
            {
                string original = ReadThemeSetting();
                try
                {
                    Settings.Set(ConfigKeys.UiTheme, "dark");
                    var window = new SettingsWindow(4);
                    window.Show();
                    Pump(3);
                    Assert.Equal("dark", window.SelectedTheme());
                    Assert.Equal(new[] { "light", "dark", "system" },
                        window.StartupPage.ThemeBox.Items.Cast<System.Windows.Controls.ComboBoxItem>()
                            .Select(item => Convert.ToString(item.Tag)).ToArray());
                    Assert.True(window.StartupPage.ThemeBox.Items
                            .Cast<System.Windows.Controls.ComboBoxItem>()
                            .Any(item => Convert.ToString(item.Content).Contains("跟随")),
                        "主题下拉应提供「跟随 Windows 应用模式」选项");

                    // 选中别的项后 SelectedTheme 与下拉选择同源。
                    window.StartupPage.ThemeBox.SelectedIndex = 2;
                    Assert.Equal("system", window.SelectedTheme());
                    window.Close();
                }
                finally
                {
                    RestoreThemeSetting(original);
                }
            });
        }

        [Fact]
        public void SourceContract_EveryFluentWindowAppliesWindowScopedTheme()
        {
            string wpf = Repo("src", "UNCAD", "UI", "Wpf");
            var violations = new List<string>();
            int windowCount = 0;
            foreach (string xaml in Directory.GetFiles(wpf, "*.xaml"))
            {
                string source = File.ReadAllText(xaml);
                if (!Regex.IsMatch(source, @"<ui:FluentWindow\b")) continue;
                windowCount++;
                string codePath = Path.ChangeExtension(xaml, ".xaml.cs");
                string name = Path.GetFileName(xaml);
                if (!File.Exists(codePath))
                {
                    violations.Add(name + " 缺少 code-behind");
                    continue;
                }
                string code = File.ReadAllText(codePath);
                if (code.IndexOf("UiShell.ApplyFluentTheme(this", StringComparison.Ordinal) < 0)
                    violations.Add(name + " 构造时未调用 UiShell.ApplyFluentTheme(this)");
            }
            Assert.True(windowCount >= 25, "生产窗体数量异常少: " + windowCount);
            Assert.True(violations.Count == 0,
                "以下窗体主题入口不一致：" + Environment.NewLine
                + string.Join(Environment.NewLine, violations));
        }

        [Fact]
        public void SourceContract_ThemeNeverTouchesApplicationResources()
        {
            string shell = File.ReadAllText(Repo("src", "UNCAD", "UI", "Wpf", "UiShell.cs"));
            Assert.Contains("new ThemesDictionary", shell);
            Assert.Contains("window.Resources.MergedDictionaries", shell);
            Assert.DoesNotContain("Application.Current.Resources", shell);
            Assert.DoesNotContain("Application.Current", Regex.Replace(shell,
                @"//.*", "")); // 注释可以解释原因，代码不得触碰 CAD 的 WPF Application。
            string resolver = File.ReadAllText(Repo("src", "UNCAD", "UI", "Wpf",
                "UiThemePreference.cs"));
            Assert.Contains("ConfigKeys.UiTheme", resolver);
            Assert.Contains("AppsUseLightTheme", resolver);
            Assert.DoesNotContain("Application.Current", Regex.Replace(resolver,
                @"//.*", ""));
        }

        private static string ReadThemeSetting()
        {
            string value = Settings.Get(ConfigKeys.UiTheme, null);
            return value;
        }

        private static void RestoreThemeSetting(string original)
            => Settings.Set(ConfigKeys.UiTheme, original ?? "");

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
