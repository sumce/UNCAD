using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.QuickLine;
using UNCAD.Core.Submission;
using UNCAD.Core.Text;
using UNCAD.Infra;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    /// <summary>
    /// 统一配置中心（U1SET，3.0 WPF 版，D-038，P1 导航枢纽）。
    ///
    /// 左侧 NavigationView 一页一个导航项（v4 无 UiPage，页面是普通 UserControl，
    /// 用 PageProvider(IServiceProvider) + Navigate(Type) 注册，见 demo/UiDemo）；
    /// 读写仍走 Settings/ConfigKeys 既有机制——配置键一个不增、一个不减、范围不变；
    /// 权威校验在“保存”里做：失败时导航到出错页、定位字段并保留输入，不关窗。
    /// 页面（UserControl）只承载布局；接线、读写与校验全部集中在本窗口。
    /// </summary>
    public sealed partial class SettingsWindow : FluentWindow
    {
        /// <summary>用户点了“保存”且校验通过为 true；关闭/取消/Esc 一律 false。</summary>
        public bool Confirmed { get; private set; }

        internal NavigationView Navigation => Navi;
        internal InfoBar Validation => ValidationBar;
        internal SettingsOverviewPage OverviewPage => _overview;
        internal SettingsDrawPage DrawPage => _draw;
        internal SettingsStatisticsPage StatPage => _stat;
        internal SettingsStylePage StylePage => _style;
        internal SettingsStartupPage StartupPage => _startup;
        internal SettingsMachinePage MachinePage => _machine;
        internal SettingsBomPage BomPage => _bom;
        internal SettingsDownstreamPage DownstreamPage => _downstream;
        internal SettingsColorPage ColorPage => _color;
        internal SettingsOutputPage OutputPage => _output;
        internal SettingsFramePage FramePage => _frame;
        internal SettingsLogsPage LogsPage => _logs;

        /// <summary>侧边栏顺序：概览 → 绘制 → 统计/样式/启动 → 机台数据 → 清单 → Downstream → 颜色 → 输出 → 图框与排版 → 日志。</summary>
        internal static readonly string[] PageTitles =
        {
            "概览", "绘制标注", "统计汇总", "文字样式", "界面与启动",
            "机台数据", "清单与表格", "Downstream 自动添加", "颜色",
            "输出与分享", "图框与排版", "日志与记录"
        };

        private readonly SettingsOverviewPage _overview = new SettingsOverviewPage();
        private readonly SettingsDrawPage _draw = new SettingsDrawPage();
        private readonly SettingsStatisticsPage _stat = new SettingsStatisticsPage();
        private readonly SettingsStylePage _style = new SettingsStylePage();
        private readonly SettingsStartupPage _startup = new SettingsStartupPage();
        private readonly SettingsMachinePage _machine = new SettingsMachinePage();
        private readonly SettingsBomPage _bom = new SettingsBomPage();
        private readonly SettingsDownstreamPage _downstream = new SettingsDownstreamPage();
        private readonly SettingsColorPage _color = new SettingsColorPage();
        private readonly SettingsOutputPage _output = new SettingsOutputPage();
        private readonly SettingsFramePage _frame = new SettingsFramePage();
        private readonly SettingsLogsPage _logs = new SettingsLogsPage();

        /// <summary>模板内容 Frame（PART_NavigationViewContentPresenter）缓存，ShowPage 首次定位。</summary>
        private System.Windows.Controls.Frame _contentFrame;

        private readonly List<NavigationViewItem> _menuItems;
        private readonly List<Type> _pageTypes;
        /// <summary>11 个页面实例。直接挂进模板的内容 Frame（不走 Navigate）：
        /// WPF-UI NavigationView 的 Frame 不继承窗口合并的资源字典，走导航时页内
        /// ToggleSwitch/NumberBox 等拿不到控件模板，会退化成兜底样式（D-046 复盘）；
        /// 页面样式由自带的 FluentKit 内嵌字典解决，宿主只负责可交互。</summary>
        private readonly object[] _pages;
        private readonly int _initialPage;
        private int _currentPage = -1;
        private bool _machineRefreshInProgress;
        private bool _loading;
        private SettingsSearchIndex _searchIndex;
        private IReadOnlyList<OperationLogEntry> _operationEntries =
            Array.Empty<OperationLogEntry>();
        private List<OperationLogEntry> _visibleOperationEntries =
            new List<OperationLogEntry>();

        public SettingsWindow() : this(0) { }

        public SettingsWindow(int pageIndex)
        {
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            BrandMarkBrush.ImageSource = UiShell.LoadBrandMark();
            Title = ProductMetadata.ProductName + " · 配置中心";

            _menuItems = new List<NavigationViewItem>
            {
                NavOverview, NavDraw, NavStat, NavStyle, NavStartup, NavMachine,
                NavBom, NavDownstream, NavColor, NavOutput, NavFrame, NavLogs
            };
            _pageTypes = new List<Type>
            {
                typeof(SettingsOverviewPage), typeof(SettingsDrawPage),
                typeof(SettingsStatisticsPage), typeof(SettingsStylePage),
                typeof(SettingsStartupPage), typeof(SettingsMachinePage),
                typeof(SettingsBomPage), typeof(SettingsDownstreamPage),
                typeof(SettingsColorPage), typeof(SettingsOutputPage),
                typeof(SettingsFramePage), typeof(SettingsLogsPage)
            };
            _pages = new object[]
            {
                _overview, _draw, _stat, _style, _startup, _machine,
                _bom, _downstream, _color, _output, _frame, _logs
            };
            _initialPage = Math.Max(0, Math.Min(pageIndex, _pageTypes.Count - 1));
            _searchIndex = new SettingsSearchIndex(_pages, PageTitles);

            WireActions();
            WireNavItems();
            WireDirtyTracking();
            OutputPage.DirectoryHintText.Text = "默认：<根目录>\\<机台ID>\\（BOQ / DWG / PDF 都在各自的机台文件夹里）；根目录留空使用 "
                + DefaultOutputRoot();
            LoadValues();
            // NavigationView 的内容区在模板应用后才存在，首次导航必须等 Loaded。
            Loaded += (sender, args) => ShowPage(_initialPage);
        }

        /// <summary>当前选中导航项的下标（与 PageTitles 对应；未选中为 -1）。</summary>
        internal int SelectedPageIndex
        {
            get
            {
                for (int index = 0; index < _menuItems.Count; index++)
                    if (ReferenceEquals(Navi.SelectedItem, _menuItems[index])) return index;
                return _currentPage;
            }
        }

        /// <summary>切换到指定导航页（越界钳回范围内）；测试与校验定位共用。
        /// 页面实例直接挂进模板的内容 Frame（PART_NavigationViewContentPresenter，
        /// 正常内容区，可交互）；ContentOverlay 是全窗口浮层（Snackbar 语义），
        /// 挂那里页面会压住一切且吃掉整个窗口的点击（3.0.0.1 事故复盘）。</summary>
        internal void ShowPage(int index)
        {
            if (!IsLoaded) return;
            int clamped = Math.Max(0, Math.Min(index, _pages.Length - 1));
            _currentPage = clamped;
            for (int i = 0; i < _menuItems.Count; i++)
                _menuItems[i].IsActive = i == clamped;
            // 模板 part 首次找到后缓存：FindName 依赖模板 name scope，
            // 内容变化后二次查找不可靠，缓存保证后续切换稳定。
            if (_contentFrame == null)
                _contentFrame = Navi.Template?.FindName(
                    "PART_NavigationViewContentPresenter", Navi)
                    as System.Windows.Controls.Frame;
            if (_contentFrame != null)
            {
                SyncPageTheme(_pages[clamped] as FrameworkElement);
                _contentFrame.Content = _pages[clamped];
            }
        }

        private void SyncPageTheme(FrameworkElement page)
        {
            if (page == null) return;
            bool isDark = Resources.MergedDictionaries
                .Any(d => d.Source != null && d.Source.OriginalString.Contains("PrecisionDark.xaml"));
            var targetUri = isDark
                ? "/UNCAD;component/UI/Wpf/Themes/PrecisionDark.xaml"
                : "/UNCAD;component/UI/Wpf/Themes/PrecisionLight.xaml";
            var stale = page.Resources.MergedDictionaries
                .Where(d => d.Source != null && (d.Source.OriginalString.Contains("PrecisionLight.xaml")
                    || d.Source.OriginalString.Contains("PrecisionDark.xaml")))
                .ToList();
            foreach (var d in stale) page.Resources.MergedDictionaries.Remove(d);
            page.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri(targetUri, UriKind.Relative)
            });
        }

        private void WireDirtyTracking()
        {
            foreach (object pageObj in _pages)
            {
                if (!(pageObj is UIElement page)) continue;
                page.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
                    new System.Windows.Controls.TextChangedEventHandler((s, e) => MarkDirty()));
                page.AddHandler(System.Windows.Controls.Primitives.ToggleButton.CheckedEvent,
                    new RoutedEventHandler((s, e) => MarkDirty()));
                page.AddHandler(System.Windows.Controls.Primitives.ToggleButton.UncheckedEvent,
                    new RoutedEventHandler((s, e) => MarkDirty()));
                page.AddHandler(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,
                    new System.Windows.Controls.SelectionChangedEventHandler((s, e) =>
                    {
                        if (e.OriginalSource is System.Windows.Controls.ComboBox) MarkDirty();
                    }));
            }
        }

        private void MarkDirty()
        {
            if (_loading) return;
            if (DirtyBadge != null) DirtyBadge.Visibility = Visibility.Visible;
        }

        private void OnSearchTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            IReadOnlyList<SettingSearchEntry> matches = _searchIndex.Search(SettingsSearchBox.Text);
            SettingsSearchList.ItemsSource = matches;
            SettingsSearchPopup.IsOpen = matches.Count > 0;
            if (matches.Count > 0) SettingsSearchList.SelectedIndex = 0;
        }

        private void OnSearchKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter && SettingsSearchList.SelectedItem is SettingSearchEntry entry)
            {
                NavigateToSetting(entry);
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.Down && SettingsSearchPopup.IsOpen)
            {
                SettingsSearchList.Focus();
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.Escape)
            {
                SettingsSearchPopup.IsOpen = false;
            }
        }

        private void OnSearchListKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter && SettingsSearchList.SelectedItem is SettingSearchEntry entry)
            {
                NavigateToSetting(entry);
                e.Handled = true;
            }
        }

        private void OnSearchResultClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (UiShell.TrySelectClickedListBoxItem(SettingsSearchList, e)
                && SettingsSearchList.SelectedItem is SettingSearchEntry entry)
                NavigateToSetting(entry);
        }

        private void NavigateToSetting(SettingSearchEntry entry)
        {
            if (entry == null) return;
            SettingsSearchPopup.IsOpen = false;
            _searchIndex.ClearHighlights();
            ShowPage(entry.PageIndex);
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                entry.Row.HighlightKind = "search";
                entry.Row.BringIntoView();
                if (entry.Row.Content is UIElement target) target.Focus();
            }));
        }

        private void WireNavItems()
        {
            // 3.0.0.4 修复"侧边栏点不动"（用户报告，与 3.0.0.2 的"整窗点不动"
            // 不同根因）：WPF-UI 4.0.2 的 ItemInvoked 在 OnItemInvoked 里
            // RaiseEvent(new RoutedEventArgs(ItemInvokedEvent, this))，OriginalSource
            // 是 NavigationView 自己——按项断言的旧处理器永远拿不到被点项。
            // NavigationViewItem 本身是 ButtonBase：直接订阅每项自己的 Click，
            // 与真实鼠标点击走同一条库 OnClick() 路径。
            for (int index = 0; index < _menuItems.Count; index++)
            {
                NavigationViewItem item = _menuItems[index];
                int capturedIndex = index;
                item.Click += (sender, args) => ShowPage(capturedIndex);
            }
        }

        private void WireActions()
        {
            OverviewPage.GoMachineButton.Click += (sender, args) => ShowPage(5);
            OverviewPage.GoOutputButton.Click += (sender, args) => ShowPage(9);
            MachinePage.BrowseExcelButton.Click += OnBrowseExcel;
            MachinePage.RefreshButton.Click += (sender, args) => RefreshMachineWorkbook();
            MachinePage.FillExcelPath.TextChanged +=
                (sender, args) =>
                {
                    UpdateMachineSnapshotStatus();
                    RefreshOverviewStatus();
                };
            OutputPage.BrowseButton.Click += OnBrowseOutput;
            OutputPage.OpenButton.Click += (sender, args) => OpenFolder(CurrentOutputRoot());
            OutputPage.CopyShareButton.Click += (sender, args) => CopyConfigToClipboard();
            OutputPage.ImportShareButton.Click += (sender, args) => ImportConfigFromClipboard();
            LogsPage.OpenLogsButton.Click += (sender, args) => OpenFolder(LogDirectory());
            LogsPage.OpenHistoryButton.Click += (sender, args) => OperationLog.OpenFolder();
            LogsPage.RefreshButton.Click += (sender, args) => RefreshOperationLog();
            LogsPage.ExportDiagnosticsButton.Click += (sender, args) => OnExportOperationDiagnostics();
            LogsPage.OperationSearchBox.TextChanged += (sender, args) => ApplyOperationLogFilter();
            LogsPage.OperationResultFilter.SelectionChanged += (sender, args) => ApplyOperationLogFilter();
            LogsPage.OperationLogGrid.SelectionChanged += (sender, args) => UpdateOperationDetail();
            // D-057：图框与排版页——占位符插入条、预览、恢复默认。
            _frameInteraction = new SettingsFramePageInteraction(FramePage);
            FramePage.ResetTemplatesButton.Click += (sender, args) =>
                _frameInteraction.ResetDefaults();
        }

        private SettingsFramePageInteraction _frameInteraction;

        /// <summary>图框与排版页的交互对象（测试用）。</summary>
        internal SettingsFramePageInteraction FrameInteraction => _frameInteraction;

        // ---------- 保存（权威校验在“保存”按钮里做） ----------

        private void OnSave(object sender, RoutedEventArgs e) => TryConfirm();

        /// <summary>校验 → 全部通过才置 Confirmed 并关窗；失败保留输入并定位字段。</summary>
        internal void TryConfirm()
        {
            if (_machineRefreshInProgress) return;
            if (!ConduitDiameter.TryNormalize(DrawPage.ConduitDiameter.Text, out string diameter))
            {
                ShowValidationError(1, "默认管径无效，请输入1到1000毫米之间的数值。");
                return;
            }
            ListItem conduitItem = ListItemReader.EmbeddedCatalogIndex
                .FindRigidConduit(diameter);
            if (conduitItem == null
                || BoqFeatureName.Extract(conduitItem.Feature).Length == 0)
            {
                ShowValidationError(1, "固定清单中没有该线管型号。可选型号为 20、25、38、51 mm。");
                return;
            }
            DrawPage.ConduitDiameter.Text = diameter;
            // 用户只需要提供机台/设备表；固定清单随插件内嵌，不再有清单路径校验。
            string machinePath = MachinePage.FillExcelPath.Text.Trim();
            // D-041：本地/UNC 路径必须是现有文件（或保留过 SQLite 快照的同一路径）；
            // HTTP/HTTPS 网络地址在“刷新”时才下载，这里不要求文件已存在。
            if (machinePath.Length > 0
                && !MachineWorkbookSource.IsRemote(machinePath)
                && !File.Exists(machinePath)
                && !MachineWorkbookSource.HasSnapshot(machinePath))
            {
                ShowValidationError(5, "机台数据 Excel 不存在。");
                return;
            }
            // Save() 由调用方（SettingsFeature）在 Confirmed 后执行；这里只刷新概览状态。
            RefreshOverviewStatus();
            ValidationBar.IsOpen = false;
            Confirmed = true;
            Close();
        }

        /// <summary>校验失败：导航到出错页、高亮所属设置行、聚焦字段并保留输入，窗口保持打开。</summary>
        private void ShowValidationError(int pageIndex, string message)
        {
            _searchIndex.ClearHighlights();
            ShowPage(pageIndex);
            Control field = pageIndex == 1 ? (Control)DrawPage.ConduitDiameter
                : MachinePage.FillExcelPath;
            var ownerRow = SettingsSearchIndex.FindOwnerRow(field);
            if (ownerRow != null)
            {
                ownerRow.HighlightKind = "error";
                ownerRow.BringIntoView();
            }
            field.Focus();
            SelectAllText(field);
            ValidationBar.Message = message;
            ValidationBar.Severity = InfoBarSeverity.Warning;
            ValidationBar.IsOpen = true;
        }

        private static void SelectAllText(Control field)
        {
            if (field is System.Windows.Controls.TextBox textBox)
            {
                textBox.SelectAll();
                return;
            }
            // 可编辑 ComboBox：选中文本要打到内部 TextBox 上。
            if (field is ComboBox comboBox)
            {
                var editor = FindChild<System.Windows.Controls.TextBox>(comboBox);
                editor?.SelectAll();
            }
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            Confirmed = false;
            Close();
        }

        // ---------- 读取当前值 ----------

        private void LoadValues()
        {
            _loading = true;
            try
            {
            DrawPage.UnlText.Text = Settings.Get(ConfigKeys.UnlText, "2000mm");
            SetNumber(DrawPage.UnlHeight, Settings.GetDouble(ConfigKeys.UnlHeight, 180.0));
            DrawPage.UnlPos.SelectedValue =
                UnlPosValue(Settings.Get(ConfigKeys.UnlPos, "1"));
            SetNumber(DrawPage.UnlOffset, Settings.GetDouble(ConfigKeys.UnlOffset, 0.0));
            DrawPage.CorrectCableLabelPlacement.IsChecked = Settings.GetBool(
                ConfigKeys.FillCorrectCableLabelPlacement, false);

            SetNumber(DrawPage.UnqHeight, Settings.GetDouble(ConfigKeys.UnqHeight, 180.0));
            SetNumber(DrawPage.UnqLineOff, Settings.GetDouble(ConfigKeys.UnqLineOff, 15.0));
            SetNumber(DrawPage.UnqTextOff, Settings.GetDouble(ConfigKeys.UnqTextOff, 0.0));
            DrawPage.UnqSide.SelectedValue =
                Settings.Get(ConfigKeys.UnqSide, "1") == "0" ? "0" : "1";

            DrawPage.ConduitDiameter.Text = ConduitDiameter.NormalizeOrDefault(
                Settings.Get(ConfigKeys.ConduitDiameter, "20"), "20");
            // D-050 Amendment（2026-11-15）：U1C 标注几何独立键保留，默认与
            // 桥架同车道（上侧、偏移 15）——有线管的线不会有桥架，不会重叠。
            SetNumber(DrawPage.ConduitLineOff,
                Settings.GetDouble(ConfigKeys.ConduitLineOff, 15.0));
            SetNumber(DrawPage.ConduitTextOff,
                Settings.GetDouble(ConfigKeys.ConduitTextOff, 0.0));
            DrawPage.ConduitSide.SelectedValue =
                Settings.Get(ConfigKeys.ConduitSide, "1") == "1" ? "1" : "0";

            SetNumber(DrawPage.UnrDiameter, Settings.GetDouble(ConfigKeys.UnrDiameter, 300.0));

            // U1B（3.3.3，D-054 Amendment）：软管直径默认 100；标注字高与 U1L 共用。
            SetNumber(DrawPage.HoseDiameter, Settings.GetDouble(ConfigKeys.HoseDiameter, 100.0));
            SetNumber(DrawPage.XAutoFillRatio,
                Settings.GetDouble(ConfigKeys.XAutoFillRatio, 0.88));
            DrawPage.PreviewReferenceLevels.Text = Settings.Get(
                ConfigKeys.PreviewReferenceLevels,
                UNCAD.Core.QuickLine.PreviewReferenceLevels.DefaultList);

            SetNumber(StatPage.UnaddHeight, Settings.GetDouble(ConfigKeys.UnaddHeight, 180.0));
            SetNumber(StatPage.UnaddMmPerGrid,
                Settings.GetDouble(ConfigKeys.UnaddMmPerGrid, 250.0));
            StatPage.StatTextEnabled.IsChecked =
                Settings.GetBool(ConfigKeys.UnaddTextEnabled, true);
            StatPage.StatMTextEnabled.IsChecked = Settings.GetBool(
                ConfigKeys.UnaddMTextEnabled, StatisticsSettings.DefaultIncludeMText);
            StatPage.StatDimensionEnabled.IsChecked = Settings.GetBool(
                ConfigKeys.UnaddDimensionEnabled, StatisticsSettings.DefaultIncludeDimension);
            StatPage.StatCableEnabled.IsChecked =
                Settings.GetBool(ConfigKeys.UnaddCableEnabled, true);
            StatPage.StatBridgeEnabled.IsChecked =
                Settings.GetBool(ConfigKeys.UnaddBridgeEnabled, true);
            StatPage.StatConduitEnabled.IsChecked =
                Settings.GetBool(ConfigKeys.UnaddConduitEnabled, true);
            StartupPage.SplashEnabled.IsChecked =
                Settings.GetBool(ConfigKeys.StartupSplashEnabled, true);
            SelectTheme(Settings.Get(ConfigKeys.UiTheme, UiThemePreference.Light));

            // 文字样式
            StylePage.StyleName.Text = Settings.Get(ConfigKeys.StyleName, "UNC-标注");
            StylePage.StyleFont.Text = Settings.Get(ConfigKeys.StyleFont, "msyh.ttf");
            StylePage.StyleBigFont.Text = Settings.Get(ConfigKeys.StyleBigFont, "");
            SetNumber(StylePage.StyleWidth, Settings.GetDouble(ConfigKeys.StyleWidth, 0.8));

            // Excel 填充
            MachinePage.FillExcelPath.Text = Settings.Get(ConfigKeys.FillExcelPath, "");
            SetNumber(BomPage.FillTableRow, Settings.GetDouble(ConfigKeys.FillTableRow, 1.0));
            SetNumber(BomPage.FillClearRows, Settings.GetDouble(ConfigKeys.FillClearRows, 11.0));
            SetNumber(BomPage.FillTextHeight, Settings.GetDouble(ConfigKeys.FillTextHeight,
                TableFillFormatter.DefaultTextHeight));
            SetNumber(BomPage.FillFlexibleMeters, Settings.GetDouble(
                ConfigKeys.FillFlexibleConduitMeters,
                FillPlanningOptions.DefaultFlexibleConduitMeters));
            SetNumber(BomPage.FillCableOwnerReserve, Settings.GetDouble(
                ConfigKeys.FillCableOwnerReserve,
                FillRuntimeOptions.DefaultCableOwnerReserveMillimeters));
            SetNumber(DownstreamPage.FillDownstreamAmps, Settings.GetDouble(
                ConfigKeys.FillDownstreamSocketAmps,
                FillRuntimeOptions.DefaultDownstreamSocketAmps));
            SetNumber(DownstreamPage.FillDownstreamPanelAmps, Settings.GetDouble(
                ConfigKeys.FillDownstreamPanelAmps,
                FillRuntimeOptions.DefaultDownstreamPanelAmps));
            DownstreamPage.DownstreamSocketEnabled.IsChecked = Settings.GetBool(
                ConfigKeys.FillDownstreamSocketEnabled,
                FillRuntimeOptions.DefaultDownstreamEnabled);
            DownstreamPage.DownstreamPanelEnabled.IsChecked = Settings.GetBool(
                ConfigKeys.FillDownstreamPanelEnabled,
                FillRuntimeOptions.DefaultDownstreamEnabled);
            OutputPage.SubmitFolder.Text = Settings.Get(ConfigKeys.SubmitFolder, "");
            SelectColor(ColorPage.DeviceColorBox, FillColorSettings.DeviceColorIndex());
            SelectColor(ColorPage.UpstreamColorBox, FillColorSettings.UpstreamColorIndex());
            FillAutoFillOptions autoFill = FillAutoFillOptions.Default;
            BomPage.AutofillCable.IsChecked =
                Settings.GetBool(ConfigKeys.FillAutofillCable, autoFill.Cable);
            BomPage.AutofillBreaker.IsChecked =
                Settings.GetBool(ConfigKeys.FillAutofillBreaker, autoFill.Breaker);
            BomPage.AutofillPanel.IsChecked =
                Settings.GetBool(ConfigKeys.FillAutofillPanel, autoFill.Panel);
            BomPage.AutofillFlexibleConduit.IsChecked = Settings.GetBool(
                ConfigKeys.FillAutofillFlexibleConduit, autoFill.FlexibleConduit);
            BomPage.AutofillRigidConduit.IsChecked = Settings.GetBool(
                ConfigKeys.FillAutofillRigidConduit, autoFill.RigidConduit);
            BomPage.AutofillBridge.IsChecked =
                Settings.GetBool(ConfigKeys.FillAutofillBridge, autoFill.Bridge);
            BomPage.AutofillOutletPanel.IsChecked = Settings.GetBool(
                ConfigKeys.FillAutofillOutletPanel, autoFill.OutletPanel);
            BomPage.AutofillBusPlugBox.IsChecked = Settings.GetBool(
                ConfigKeys.FillAutofillBusPlugBox, autoFill.BusPlugBox);
            // 电缆盘内/箱内预留与整机回路校验（2.10.0）
            SetNumber(BomPage.CableReserveILine, Settings.GetDouble(
                ConfigKeys.CableReserveILine,
                CableReserveSettings.DefaultILinePanelMillimeters));
            SetNumber(BomPage.CableReserveSocket, Settings.GetDouble(
                ConfigKeys.CableReserveSocket,
                CableReserveSettings.DefaultSocketPanelMillimeters));
            SetNumber(BomPage.CableReserveBusbar, Settings.GetDouble(
                ConfigKeys.CableReserveBusbar,
                CableReserveSettings.DefaultBusbarConnectorMillimeters));
            SetNumber(BomPage.CableLengthDiffThreshold, Settings.GetNonNegativeDouble(
                ConfigKeys.CableLengthDiffThresholdMeters,
                FillRuntimeOptions.DefaultCableLengthDiffThresholdMeters));
            BomPage.RequireAllCircuits.IsChecked =
                Settings.GetBool(ConfigKeys.FillRequireAllCircuits, true);
            BomPage.DeviceReserveAutoDetect.IsChecked =
                Settings.GetBool(ConfigKeys.FillDeviceReserveAutoDetect, true);
            BomPage.FillLayerGovernor.IsChecked =
                Settings.GetBool(ConfigKeys.FillLayerGovernor, true);
            // 日志与操作记录（2.10.0）
            SelectLogLevel(Settings.Get(ConfigKeys.LogLevel, FileLogger.DefaultLevel));
            SetNumber(LogsPage.LogRetentionDays, Settings.GetDouble(
                ConfigKeys.LogRetentionDays, FileLogger.DefaultRetentionDays));
            SetNumber(LogsPage.HistoryRetentionMonths, Settings.GetDouble(
                ConfigKeys.HistoryRetentionMonths, OperationLog.DefaultRetentionMonths));
            SelectOperationResultFilter("");
            // D-057：图框与排版（制图信息表模板 / 清单标题 / XLAYOUT 参数）
            FramePage.InfoProfession.Text = Settings.Get(ConfigKeys.FillInfoProfession,
                DrawingInfoTemplates.DefaultProfession);
            FramePage.InfoFloor.Text = Settings.Get(ConfigKeys.FillInfoFloor,
                DrawingInfoTemplates.DefaultFloor);
            FramePage.InfoDrafter.Text = Settings.Get(ConfigKeys.FillInfoDrafter,
                DrawingInfoTemplates.DefaultDrafter);
            FramePage.InfoReviewer.Text = Settings.Get(ConfigKeys.FillInfoReviewer,
                DrawingInfoTemplates.DefaultReviewer);
            FramePage.InfoDate.Text = Settings.Get(ConfigKeys.FillInfoDate,
                DrawingInfoTemplates.DefaultDate);
            FramePage.InfoVersion.Text = Settings.Get(ConfigKeys.FillInfoVersion,
                DrawingInfoTemplates.DefaultVersion);
            FramePage.BoqTitle1.Text = Settings.Get(ConfigKeys.BoqTitleLine1,
                BoqTitleTemplates.DefaultLine1);
            FramePage.BoqTitle2.Text = Settings.Get(ConfigKeys.BoqTitleLine2,
                BoqTitleTemplates.DefaultLine2);
            FramePage.BoqTitle3.Text = Settings.Get(ConfigKeys.BoqTitleLine3,
                BoqTitleTemplates.DefaultLine3);
            SetNumber(FramePage.XLayoutSpacing, Settings.GetDouble(ConfigKeys.XLayoutSpacing,
                XLayoutRuntimeOptions.DefaultSpacing));
            SetNumber(FramePage.XLayoutLabelTextHeight, Settings.GetDouble(
                ConfigKeys.XLayoutLabelTextHeight, XLayoutRuntimeOptions.DefaultLabelTextHeight));
            SetNumber(FramePage.XLayoutLabelDistance, Settings.GetNonNegativeDouble(
                ConfigKeys.XLayoutLabelDistance, XLayoutRuntimeOptions.DefaultLabelLeftDistance));
            SetNumber(FramePage.XLayoutLabelGap, Settings.GetNonNegativeDouble(
                ConfigKeys.XLayoutLabelGap, XLayoutRuntimeOptions.DefaultLabelClearanceGap));
            FramePage.XLayoutWarningMarker.IsChecked = Settings.GetBool(
                ConfigKeys.XLayoutWarningMarker, XLayoutRuntimeOptions.DefaultWarningMarker);
            // D-058：线路识别断口容差（0 = 只用严格容差）。
            SetNumber(FramePage.RouteGapTolerance, Settings.GetNonNegativeDouble(
                ConfigKeys.RouteGapTolerance, QuickLineRouteConnector.DefaultGapTolerance));
            _frameInteraction?.UpdatePreview();
            RefreshOperationLog();
            RefreshOverviewStatus();
            }
            finally
            {
                _loading = false;
                if (DirtyBadge != null) DirtyBadge.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>概览就绪仪表盘：机台数据源快照状态与输出目录状态（2026-11-03）。
        /// 数据或目录变化后由 LoadValues 重新计算，改动在页面上即时可见。</summary>
        private void RefreshOverviewStatus()
        {
            try
            {
                string source = MachinePage.FillExcelPath.Text.Trim();
                if (source.Length == 0)
                {
                    OverviewPage.DataSourceText.Text = "尚未配置";
                    OverviewPage.DataSourceDetailText.Text = "选机台 Excel 或网络地址后刷新";
                }
                else if (MachineWorkbookSource.TryGetSnapshot(source,
                    out MachineWorkbookSnapshotInfo snapshot))
                {
                    OverviewPage.DataSourceText.Text = "已就绪 · " + snapshot.RowCount + " 回路";
                    OverviewPage.DataSourceDetailText.Text = RefreshedTime(snapshot.RefreshedUtc)
                        + " · " + SourceLabel(source);
                }
                else
                {
                    OverviewPage.DataSourceText.Text = "未刷新";
                    OverviewPage.DataSourceDetailText.Text = SourceLabel(source)
                        + " · 到机台数据页点“刷新”";
                }

                string outputRoot = CurrentOutputRoot();
                OverviewPage.OutputText.Text = string.IsNullOrWhiteSpace(outputRoot)
                    ? "默认目录" : outputRoot;
                OverviewPage.OutputDetailText.Text = Directory.Exists(outputRoot)
                    ? "目录可用 · BOQ/DWG/PDF 按机台分夹"
                    : "目录将在首次输出时创建";
            }
            catch (System.Exception ex)
            {
                Log.Warn("概览状态刷新失败: " + ex.Message);
            }
        }

        private static string SourceLabel(string source)
            => MachineWorkbookSource.IsRemote(source)
                ? "网络地址" : "本地/共享文件";

        private static string RefreshedTime(string refreshedUtc)
        {
            if (DateTime.TryParse(refreshedUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out DateTime utc))
                return utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm",
                    CultureInfo.InvariantCulture);
            return refreshedUtc;
        }

        /// <summary>UNL_POS：0=居中 / 1=靠边下 / 2=靠边上；其他值回退默认 1。</summary>
        private static string UnlPosValue(string value)
            => value == "0" || value == "2" ? value : "1";

        private void SelectLogLevel(string value)
        {
            string wanted = (value ?? "").Trim();
            foreach (object item in LogsPage.LogLevel.Items)
            {
                if (!(item is ComboBoxItem entry)
                    || !string.Equals(Convert.ToString(entry.Tag), wanted,
                        StringComparison.OrdinalIgnoreCase)) continue;
                LogsPage.LogLevel.SelectedItem = entry;
                return;
            }
            foreach (object item in LogsPage.LogLevel.Items)
            {
                if (!(item is ComboBoxItem fallback)
                    || Convert.ToString(fallback.Tag) != "INFO") continue;
                LogsPage.LogLevel.SelectedItem = fallback;
                return;
            }
            LogsPage.LogLevel.SelectedIndex = 0;
        }

        /// <summary>U1SET 主题下拉：未知/空值回落浅色（与 UiThemePreference 同口径）。</summary>
        private void SelectTheme(string value)
        {
            string wanted = UiThemePreference.Normalize(value);
            foreach (object item in StartupPage.ThemeBox.Items)
            {
                if (item is ComboBoxItem entry
                    && string.Equals(Convert.ToString(entry.Tag), wanted,
                        StringComparison.OrdinalIgnoreCase))
                {
                    StartupPage.ThemeBox.SelectedItem = entry;
                    return;
                }
            }
            StartupPage.ThemeBox.SelectedIndex = 0;
        }

        /// <summary>当前选择的主题值（测试与 Save 共用，保证写回值与校验同源）。</summary>
        internal string SelectedTheme()
            => UiThemePreference.Normalize(Convert.ToString(
                (StartupPage.ThemeBox.SelectedItem as ComboBoxItem)?.Tag));

        // ---------- 保存（含数据校验后的写回） ----------

        public void Save()
        {
            // 线段
            Settings.Set(ConfigKeys.UnlText, DrawPage.UnlText.Text.Trim());
            Settings.Set(ConfigKeys.UnlHeight, NumberText(DrawPage.UnlHeight));
            Settings.Set(ConfigKeys.UnlPos,
                Convert.ToString(DrawPage.UnlPos.SelectedValue ?? "1"));
            Settings.Set(ConfigKeys.UnlOffset, NumberText(DrawPage.UnlOffset));
            Settings.SetBool(ConfigKeys.FillCorrectCableLabelPlacement,
                IsOn(DrawPage.CorrectCableLabelPlacement));

            // 桥架（偏移允许 0=自动/贴线）；规格由 U1Q1/U1Q2/U1Q4 固定传入，不写配置。
            Settings.Set(ConfigKeys.UnqHeight, NumberText(DrawPage.UnqHeight));
            Settings.Set(ConfigKeys.UnqLineOff, NumberText(DrawPage.UnqLineOff));
            Settings.Set(ConfigKeys.UnqTextOff, NumberText(DrawPage.UnqTextOff));
            Settings.Set(ConfigKeys.UnqSide,
                Convert.ToString(DrawPage.UnqSide.SelectedValue ?? "1") == "0" ? "0" : "1");

            // 线管：管径 + 独立标注几何（D-050 + 2026-11-15 默认改桥架同车道；字高仍共用 UNQ_HEIGHT）。
            Settings.Set(ConfigKeys.ConduitDiameter,
                ConduitDiameter.NormalizeOrDefault(DrawPage.ConduitDiameter.Text, "20"));
            Settings.Set(ConfigKeys.ConduitLineOff, NumberText(DrawPage.ConduitLineOff));
            Settings.Set(ConfigKeys.ConduitTextOff, NumberText(DrawPage.ConduitTextOff));
            Settings.Set(ConfigKeys.ConduitSide,
                Convert.ToString(DrawPage.ConduitSide.SelectedValue ?? "1") == "1"
                    ? "1" : "0");

            // 拱桥
            Settings.Set(ConfigKeys.UnrDiameter, NumberText(DrawPage.UnrDiameter));

            // 软管（U1B）
            Settings.Set(ConfigKeys.HoseDiameter, NumberText(DrawPage.HoseDiameter));
            Settings.Set(ConfigKeys.XAutoFillRatio,
                NumberText(DrawPage.XAutoFillRatio));
            Settings.Set(ConfigKeys.PreviewReferenceLevels,
                DrawPage.PreviewReferenceLevels.Text.Trim());

            // 统计
            Settings.Set(ConfigKeys.UnaddHeight, NumberText(StatPage.UnaddHeight));
            Settings.Set(ConfigKeys.UnaddMmPerGrid, NumberText(StatPage.UnaddMmPerGrid));
            Settings.SetBool(ConfigKeys.UnaddTextEnabled, IsOn(StatPage.StatTextEnabled));
            Settings.SetBool(ConfigKeys.UnaddMTextEnabled, IsOn(StatPage.StatMTextEnabled));
            Settings.SetBool(ConfigKeys.UnaddDimensionEnabled,
                IsOn(StatPage.StatDimensionEnabled));
            Settings.SetBool(ConfigKeys.UnaddCableEnabled, IsOn(StatPage.StatCableEnabled));
            Settings.SetBool(ConfigKeys.UnaddBridgeEnabled, IsOn(StatPage.StatBridgeEnabled));
            Settings.SetBool(ConfigKeys.UnaddConduitEnabled, IsOn(StatPage.StatConduitEnabled));
            Settings.SetBool(ConfigKeys.StartupSplashEnabled, IsOn(StartupPage.SplashEnabled));
            Settings.Set(ConfigKeys.UiTheme, SelectedTheme());

            // 文字样式
            Settings.Set(ConfigKeys.StyleName, StylePage.StyleName.Text.Trim());
            Settings.Set(ConfigKeys.StyleFont, StylePage.StyleFont.Text.Trim());
            Settings.Set(ConfigKeys.StyleBigFont, StylePage.StyleBigFont.Text.Trim());
            Settings.Set(ConfigKeys.StyleWidth, NumberText(StylePage.StyleWidth));

            // Excel 填充
            Settings.Set(ConfigKeys.FillExcelPath, MachinePage.FillExcelPath.Text.Trim());
            Settings.Set(ConfigKeys.FillTableRow, IntegerText(BomPage.FillTableRow));
            Settings.Set(ConfigKeys.FillClearRows, IntegerText(BomPage.FillClearRows));
            Settings.Set(ConfigKeys.FillTextHeight, NumberText(BomPage.FillTextHeight));
            Settings.Set(ConfigKeys.FillFlexibleConduitMeters,
                NumberText(BomPage.FillFlexibleMeters));
            Settings.Set(ConfigKeys.FillCableOwnerReserve,
                NumberText(BomPage.FillCableOwnerReserve));
            Settings.Set(ConfigKeys.FillDownstreamSocketAmps,
                IntegerText(DownstreamPage.FillDownstreamAmps));
            Settings.Set(ConfigKeys.FillDownstreamPanelAmps,
                IntegerText(DownstreamPage.FillDownstreamPanelAmps));
            Settings.SetBool(ConfigKeys.FillDownstreamSocketEnabled,
                IsOn(DownstreamPage.DownstreamSocketEnabled));
            Settings.SetBool(ConfigKeys.FillDownstreamPanelEnabled,
                IsOn(DownstreamPage.DownstreamPanelEnabled));
            Settings.Set(ConfigKeys.SubmitFolder, OutputPage.SubmitFolder.Text.Trim());
            // D-057：图框与排版（制图信息表模板 / 清单标题 / XLAYOUT 参数）
            Settings.Set(ConfigKeys.FillInfoProfession, FramePage.InfoProfession.Text.Trim());
            Settings.Set(ConfigKeys.FillInfoFloor, FramePage.InfoFloor.Text.Trim());
            Settings.Set(ConfigKeys.FillInfoDrafter, FramePage.InfoDrafter.Text.Trim());
            Settings.Set(ConfigKeys.FillInfoReviewer, FramePage.InfoReviewer.Text.Trim());
            Settings.Set(ConfigKeys.FillInfoDate, FramePage.InfoDate.Text.Trim());
            Settings.Set(ConfigKeys.FillInfoVersion, FramePage.InfoVersion.Text.Trim());
            Settings.Set(ConfigKeys.BoqTitleLine1, FramePage.BoqTitle1.Text.Trim());
            Settings.Set(ConfigKeys.BoqTitleLine2, FramePage.BoqTitle2.Text.Trim());
            Settings.Set(ConfigKeys.BoqTitleLine3, FramePage.BoqTitle3.Text.Trim());
            Settings.Set(ConfigKeys.XLayoutSpacing, NumberText(FramePage.XLayoutSpacing));
            Settings.Set(ConfigKeys.XLayoutLabelTextHeight,
                NumberText(FramePage.XLayoutLabelTextHeight));
            Settings.Set(ConfigKeys.XLayoutLabelDistance,
                NumberText(FramePage.XLayoutLabelDistance));
            Settings.Set(ConfigKeys.XLayoutLabelGap, NumberText(FramePage.XLayoutLabelGap));
            Settings.SetBool(ConfigKeys.XLayoutWarningMarker,
                IsOn(FramePage.XLayoutWarningMarker));
            Settings.Set(ConfigKeys.RouteGapTolerance, NumberText(FramePage.RouteGapTolerance));
            Settings.Set(ConfigKeys.FillDeviceColorIndex,
                SelectedColorIndex(ColorPage.DeviceColorBox,
                    FillColorSettings.DefaultDeviceColorIndex)
                .ToString(CultureInfo.InvariantCulture));
            Settings.Set(ConfigKeys.FillUpstreamColorIndex,
                SelectedColorIndex(ColorPage.UpstreamColorBox,
                    FillColorSettings.DefaultUpstreamColorIndex)
                .ToString(CultureInfo.InvariantCulture));
            Settings.SetBool(ConfigKeys.FillAutofillCable, IsOn(BomPage.AutofillCable));
            Settings.SetBool(ConfigKeys.FillAutofillBreaker, IsOn(BomPage.AutofillBreaker));
            Settings.SetBool(ConfigKeys.FillAutofillPanel, IsOn(BomPage.AutofillPanel));
            Settings.SetBool(ConfigKeys.FillAutofillFlexibleConduit,
                IsOn(BomPage.AutofillFlexibleConduit));
            Settings.SetBool(ConfigKeys.FillAutofillRigidConduit,
                IsOn(BomPage.AutofillRigidConduit));
            Settings.SetBool(ConfigKeys.FillAutofillBridge, IsOn(BomPage.AutofillBridge));
            Settings.SetBool(ConfigKeys.FillAutofillOutletPanel,
                IsOn(BomPage.AutofillOutletPanel));
            Settings.SetBool(ConfigKeys.FillAutofillBusPlugBox,
                IsOn(BomPage.AutofillBusPlugBox));

            // 电缆盘内/箱内预留与整机回路校验
            Settings.Set(ConfigKeys.CableReserveILine, NumberText(BomPage.CableReserveILine));
            Settings.Set(ConfigKeys.CableReserveSocket,
                NumberText(BomPage.CableReserveSocket));
            Settings.Set(ConfigKeys.CableReserveBusbar,
                NumberText(BomPage.CableReserveBusbar));
            Settings.Set(ConfigKeys.CableLengthDiffThresholdMeters,
                NumberText(BomPage.CableLengthDiffThreshold));
            Settings.SetBool(ConfigKeys.FillRequireAllCircuits,
                IsOn(BomPage.RequireAllCircuits));
            Settings.SetBool(ConfigKeys.FillDeviceReserveAutoDetect,
                IsOn(BomPage.DeviceReserveAutoDetect));
            Settings.SetBool(ConfigKeys.FillLayerGovernor,
                IsOn(BomPage.FillLayerGovernor));

            // 输出结构与日志/操作记录
            Settings.Set(ConfigKeys.LogLevel, SelectedLogLevel());
            Settings.Set(ConfigKeys.LogRetentionDays,
                IntegerText(LogsPage.LogRetentionDays));
            Settings.Set(ConfigKeys.HistoryRetentionMonths,
                IntegerText(LogsPage.HistoryRetentionMonths));
        }

        private string SelectedLogLevel()
        {
            string value = Convert.ToString(
                (LogsPage.LogLevel.SelectedItem as ComboBoxItem)?.Tag) ?? "";
            return string.Equals(value, "WARN", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "ERROR", StringComparison.OrdinalIgnoreCase)
                ? value.ToUpperInvariant() : "INFO";
        }

        private static void SelectColor(ComboBox box, short colorIndex)
        {
            foreach (CadColorChoice choice in box.Items.Cast<CadColorChoice>()
                .Where(choice => choice.Index == colorIndex))
            {
                box.SelectedItem = choice;
                return;
            }
            box.SelectedIndex = 0;
        }

        private static short SelectedColorIndex(ComboBox box, short fallback)
            => (box.SelectedItem as CadColorChoice)?.Index ?? fallback;

        private static bool IsOn(ToggleSwitch toggle) => toggle.IsChecked == true;

        private static double Number(NumberBox box)
        {
            double value = box.Value ?? box.Minimum;
            return Math.Min(box.Maximum, Math.Max(box.Minimum, value));
        }

        private static string NumberText(NumberBox box)
            => Number(box).ToString("0.##", CultureInfo.InvariantCulture);

        private static string IntegerText(NumberBox box)
            => Convert.ToInt32(Number(box)).ToString(CultureInfo.InvariantCulture);

        private static void SetNumber(NumberBox box, double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) value = box.Minimum;
            box.Value = Math.Min(box.Maximum, Math.Max(box.Minimum, value));
        }

        // ---------- 机台数据：浏览 / 显式刷新 / 快照状态 ----------

        private void OnBrowseExcel(object sender, RoutedEventArgs e)
        {
            string current = MachinePage.FillExcelPath.Text.Trim();
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                Title = "选择 Excel 数据源",
                CheckFileExists = true,
                FileName = File.Exists(current) ? current : ""
            };
            if (dialog.ShowDialog(this) == true)
                MachinePage.FillExcelPath.Text = dialog.FileName;
        }

        private async void RefreshMachineWorkbook()
        {
            string source = MachinePage.FillExcelPath.Text.Trim();
            if (source.Length == 0)
            {
                ShowMachineInfo(InfoBarSeverity.Informational, "请先选择或输入机台数据源。");
                return;
            }
            bool remote = MachineWorkbookSource.IsRemote(source);
            if (!remote && !File.Exists(source))
            {
                ShowMachineInfo(InfoBarSeverity.Warning, "机台数据文件不存在：" + source);
                return;
            }
            // Refresh is an explicit user action, so remember the source before
            // the asynchronous import even if the settings window is later closed.
            Settings.Set(ConfigKeys.FillExcelPath, source);
            // 每次点击都写日志：现场反馈“点了没反应”时先看这里有没有开始/结束记录。
            Log.Info("U1SET 机台数据刷新开始（" + (remote ? "网络下载" : "本地文件") + "）: "
                + source);
            _machineRefreshInProgress = true;
            var button = MachinePage.RefreshButton;
            button.IsEnabled = false;
            string oldText = Convert.ToString(button.Content);
            button.Content = "刷新中...";
            try
            {
                // D-041：网络地址只在这一步下载（GET、不上传）；下载或解析失败时
                // 保留上一次成功快照，不阻塞用户继续使用。
                MachineWorkbookSourceResult result = null;
                await Task.Run(() => { result = MachineWorkbookSource.Refresh(source); });
                string message = result.UsedCachedFallback
                    ? "网络下载失败，继续使用上次 SQLite 快照。"
                    : remote ? "网络机台 Excel 已下载并写入 SQLite 快照。"
                        : "机台 Excel 已解析并写入 SQLite 快照。";
                if (!result.UsedCachedFallback && result.Snapshot != null)
                    message += " 有效回路: " + result.Snapshot.RowCount + " 行。";
                string missingMachineIds = result.Snapshot?.MissingMachineIdWarning;
                if (!string.IsNullOrWhiteSpace(missingMachineIds))
                    message += " " + missingMachineIds;
                string duplicateCircuitKeys = result.Snapshot?.DuplicateCircuitKeyWarning;
                if (!string.IsNullOrWhiteSpace(duplicateCircuitKeys))
                    message += " " + duplicateCircuitKeys;
                if (!string.IsNullOrWhiteSpace(result.Warning))
                    message += " " + result.Warning;
                Log.Info("U1SET 机台数据刷新完成: " + message);
                if (!IsLoaded) return;
                UpdateMachineSnapshotStatus();
                ShowMachineInfo(
                    result.UsedCachedFallback || !string.IsNullOrWhiteSpace(result.Warning)
                        || !string.IsNullOrWhiteSpace(missingMachineIds)
                        || !string.IsNullOrWhiteSpace(duplicateCircuitKeys)
                        ? InfoBarSeverity.Warning : InfoBarSeverity.Success, message);
            }
            catch (Exception ex)
            {
                Log.Error("U1SET refresh machine workbook failed", ex);
                if (!IsLoaded) return;
                ShowMachineInfo(InfoBarSeverity.Warning, "刷新失败：" + ex.Message);
            }
            finally
            {
                if (IsLoaded)
                {
                    button.Content = oldText;
                    button.IsEnabled = true;
                }
                _machineRefreshInProgress = false;
            }
        }

        private void ShowMachineInfo(InfoBarSeverity severity, string message)
        {
            MachinePage.MachineInfoBar.Severity = severity;
            MachinePage.MachineInfoBar.Message = message ?? "";
            MachinePage.MachineInfoBar.IsOpen = true;
        }

        private void UpdateMachineSnapshotStatus()
        {
            string source = MachinePage.FillExcelPath.Text.Trim();
            if (source.Length == 0)
            {
                MachinePage.SourceTypeText.Text = "未选择数据源";
                MachinePage.MachineSnapshotStatus.Text = "未选择数据源";
                return;
            }
            bool remote = MachineWorkbookSource.IsRemote(source);
            MachinePage.SourceTypeText.Text = remote
                ? "网络地址 · 点“刷新”或执行 U1DATA 时下载（只下载，不上传）"
                : "本地/共享文件夹文件";
            if (!MachineWorkbookSource.TryGetSnapshot(source,
                out MachineWorkbookSnapshotInfo snapshot))
            {
                MachinePage.MachineSnapshotStatus.Text = "尚未刷新"
                    + (remote ? "（点“刷新”下载数据）" : "");
                return;
            }
            string refreshed = snapshot.RefreshedUtc;
            if (DateTime.TryParse(snapshot.RefreshedUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out DateTime utc))
                refreshed = utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm",
                    CultureInfo.InvariantCulture);
            MachinePage.MachineSnapshotStatus.Text = "已刷新 · " + snapshot.RowCount
                + " 个有效回路 · " + refreshed;
        }

        // ---------- 输出目录 ----------

        /// <summary>默认输出根目录文案（Core 与 Features 使用同一定义）。</summary>
        private static string DefaultOutputRoot()
        {
            try { return OutputLayout.DefaultRootDirectory(); }
            catch (Exception) { return "我的文档\\UNCAD输出"; }
        }

        private void OnBrowseOutput(object sender, RoutedEventArgs e)
        {
            string current = OutputPage.SubmitFolder.Text.Trim();
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "选择输出根目录",
                ShowNewFolderButton = true,
                SelectedPath = Directory.Exists(current) ? current : ""
            })
            {
                if (dialog.ShowDialog(new WpfWindowHandle(this))
                    == System.Windows.Forms.DialogResult.OK)
                    OutputPage.SubmitFolder.Text = dialog.SelectedPath;
            }
        }

        private string CurrentOutputRoot()
        {
            string configured = OutputPage.SubmitFolder.Text.Trim();
            if (configured.Length > 0) return configured;
            try { return OutputLayout.DefaultRootDirectory(); }
            catch (Exception) { return ""; }
        }

        private void OpenFolder(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Log.Warn("打开目录失败: " + ex.Message);
                ShowShareStatus(InfoBarSeverity.Warning, "无法打开目录：" + ex.Message);
            }
        }

        // ---------- 配置分享 ----------

        private void ShowShareStatus(InfoBarSeverity severity, string message)
        {
            OutputPage.ShareStatus.Severity = severity;
            OutputPage.ShareStatus.Message = message ?? "";
            OutputPage.ShareStatus.IsOpen = !string.IsNullOrWhiteSpace(message);
        }

        /// <summary>导出本机配置为分享码并复制到剪贴板。</summary>
        private void CopyConfigToClipboard()
        {
            try
            {
                string code = ConfigShareService.Export();
                if (string.IsNullOrWhiteSpace(code))
                {
                    ShowShareStatus(InfoBarSeverity.Warning, "本机没有可导出的配置项。");
                    return;
                }
                Clipboard.SetText(code);
                ShowShareStatus(InfoBarSeverity.Success, "已复制配置分享码（" + code.Length
                    + " 字符）。在另一台电脑的 U1SET 中粘贴即可导入。");
            }
            catch (Exception ex)
            {
                Log.Error("导出配置分享码失败", ex);
                ShowShareStatus(InfoBarSeverity.Error, "导出失败：" + ex.Message);
            }
        }

        /// <summary>从剪贴板读取分享码 → 预览变更 → 用户确认后原子导入。</summary>
        private void ImportConfigFromClipboard()
        {
            string code;
            try
            {
                code = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
            }
            catch (Exception ex)
            {
                Log.Warn("读取剪贴板失败: " + ex.Message);
                ShowShareStatus(InfoBarSeverity.Warning, "无法读取剪贴板：" + ex.Message);
                return;
            }
            if (code.Length == 0)
            {
                ShowShareStatus(InfoBarSeverity.Warning,
                    "剪贴板里没有配置分享码。请先在源电脑导出并复制。");
                return;
            }
            ConfigSharePreview preview;
            try
            {
                preview = ConfigShareService.Preview(code);
            }
            catch (Exception ex)
            {
                Log.Warn("配置分享码解析失败: " + ex.Message);
                ShowShareStatus(InfoBarSeverity.Error, "分享码无效：" + ex.Message);
                return;
            }
            var dialog = new ConfigSharePreviewWindow(preview) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            try
            {
                ConfigShareImportResult result = ConfigShareService.Import(code);
                ShowShareStatus(InfoBarSeverity.Success, "已导入 " + result.AppliedCount
                    + " 项配置"
                    + (result.SkippedCount > 0
                        ? "，跳过 " + result.SkippedCount + " 项（未知或禁止分享的键）。"
                        : "。"));
                // 导入已经写入注册表；重新载入界面值，避免用户随后按“保存”用旧值覆盖。
                LoadValues();
            }
            catch (Exception ex)
            {
                Log.Error("导入配置分享码失败", ex);
                ShowShareStatus(InfoBarSeverity.Error, "导入失败：" + ex.Message);
            }
        }

        // ---------- 日志与操作记录 ----------

        private static string LogDirectory()
        {
            string directory = FileLogger.Instance.LogDirectory;
            return string.IsNullOrWhiteSpace(directory)
                ? Path.Combine(Environment.GetFolderPath(
                        Environment.SpecialFolder.ApplicationData),
                    "UNCAD", "logs")
                : directory;
        }

        /// <summary>读取最近操作记录（本地 JSONL，最多 200 条），再套用当前搜索/结果筛选。</summary>
        private void RefreshOperationLog()
        {
            try
            {
                _operationEntries = OperationLog.ReadRecent(200);
                ApplyOperationLogFilter();
            }
            catch (Exception ex)
            {
                Log.Warn("读取操作记录失败: " + ex.Message);
                _operationEntries = Array.Empty<OperationLogEntry>();
                LogsPage.OperationStatus.Text = "读取操作记录失败：" + ex.Message;
            }
        }

        /// <summary>当前可见（筛选后）的操作记录；诊断导出也以此为范围。</summary>
        internal IReadOnlyList<OperationLogEntry> VisibleOperationEntries
            => _visibleOperationEntries;

        /// <summary>
        /// 只重排界面列表，不改 JSONL、不改事务写入范围；搜索词按空白拆成多个词，
        /// 全部命中（命令/摘要/明细/操作ID/阶段/结果/事务/输出）才显示。
        /// </summary>
        internal void ApplyOperationLogFilter()
        {
            if (LogsPage == null || LogsPage.OperationLogGrid == null) return;
            string query = (LogsPage.OperationSearchBox.Text ?? "").Trim();
            string result = SelectedOperationResult();
            var rows = new List<OperationLogRow>();
            var visible = new List<OperationLogEntry>();
            foreach (OperationLogEntry entry in _operationEntries)
            {
                if (entry == null) continue;
                if (result.Length > 0
                    && !string.Equals(entry.Result, result, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!MatchesOperationQuery(entry, query)) continue;
                visible.Add(entry);
                rows.Add(new OperationLogRow(entry));
            }
            _visibleOperationEntries = visible;
            LogsPage.OperationLogGrid.ItemsSource = rows;
            bool hasEntries = _operationEntries.Count > 0;
            bool hasVisible = rows.Count > 0;
            LogsPage.OperationLogGrid.Visibility = hasVisible
                ? Visibility.Visible : Visibility.Collapsed;
            LogsPage.OperationEmpty.Visibility = hasVisible
                ? Visibility.Collapsed : Visibility.Visible;
            if (!hasEntries)
            {
                LogsPage.OperationEmpty.Title = "还没有操作记录";
                LogsPage.OperationEmpty.Description =
                    "执行 U1F / U1U / U1S / U1DWG 等命令后，这里会按时间倒序列出最近操作。";
            }
            else
            {
                LogsPage.OperationEmpty.Title = "没有匹配的操作记录";
                LogsPage.OperationEmpty.Description =
                    "当前搜索或结果筛选没有命中；清空搜索、切换结果筛选，或点“刷新记录”重新读取。";
            }
            bool filtered = query.Length > 0 || result.Length > 0;
            string range = "显示 " + rows.Count + " / 共 " + _operationEntries.Count + " 条"
                + (filtered ? "（已筛选）" : "");
            LogsPage.OperationStatus.Text = hasEntries
                ? range + " · 目录 " + OperationLog.Directory
                : "暂无操作记录。";
            LogsPage.ExportDiagnosticsButton.IsEnabled = hasVisible;
            // 自动选中首条可见记录，详情条不用再点一下才出现；无可见记录时收起详情。
            if (hasVisible)
            {
                if (LogsPage.OperationLogGrid.SelectedIndex < 0)
                    LogsPage.OperationLogGrid.SelectedIndex = 0;
                UpdateOperationDetail();
            }
            else
            {
                UpdateOperationDetail();
            }
        }

        private static bool MatchesOperationQuery(OperationLogEntry entry, string query)
        {
            if (query.Length == 0) return true;
            var haystack = new StringBuilder();
            haystack.Append(entry.Command).Append(' ')
                .Append(entry.Result).Append(' ')
                .Append(entry.Summary).Append(' ')
                .Append(entry.Detail).Append(' ')
                .Append(entry.OperationId).Append(' ')
                .Append(entry.TransactionResult);
            foreach (OperationStageRecord stage in entry.Stages)
                haystack.Append(' ').Append(stage.Name).Append(' ').Append(stage.Result);
            foreach (string output in entry.OutputPaths)
                haystack.Append(' ').Append(output);
            string text = haystack.ToString();
            string[] terms = query.Split(new[] { ' ', '\t', '，', ',' },
                StringSplitOptions.RemoveEmptyEntries);
            foreach (string term in terms)
                if (text.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0) return false;
            return true;
        }

        private string SelectedOperationResult()
            => Convert.ToString((LogsPage.OperationResultFilter.SelectedItem
                as ComboBoxItem)?.Tag) ?? "";

        private void SelectOperationResultFilter(string value)
        {
            string wanted = value ?? "";
            foreach (object item in LogsPage.OperationResultFilter.Items)
            {
                if (item is ComboBoxItem entry
                    && string.Equals(Convert.ToString(entry.Tag), wanted,
                        StringComparison.OrdinalIgnoreCase))
                {
                    LogsPage.OperationResultFilter.SelectedItem = entry;
                    return;
                }
            }
            LogsPage.OperationResultFilter.SelectedIndex = 0;
        }

        /// <summary>选中行详情：操作ID / 阶段 / 事务 / 输出 / 完整明细（本地原文，便于排障）。</summary>
        private void UpdateOperationDetail()
        {
            if (LogsPage == null || LogsPage.OperationDetailPanel == null
                || LogsPage.OperationDetailText == null) return;
            if (!(LogsPage.OperationLogGrid.SelectedItem is OperationLogRow row)
                || row.Entry == null)
            {
                LogsPage.OperationDetailText.Text = "";
                LogsPage.OperationDetailPanel.Visibility = Visibility.Collapsed;
                return;
            }
            LogsPage.OperationDetailText.Text = FormatOperationDetail(row.Entry);
            LogsPage.OperationDetailPanel.Visibility = Visibility.Visible;
        }

        internal static string FormatOperationDetail(OperationLogEntry entry)
        {
            if (entry == null) return "";
            var text = new StringBuilder();
            text.AppendLine("操作ID：" + (string.IsNullOrWhiteSpace(entry.OperationId)
                ? "（旧记录无操作ID）" : entry.OperationId));
            text.AppendLine("时间：" + entry.Timestamp.LocalDateTime.ToString(
                "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + " · 线程：" + entry.ThreadId.ToString(CultureInfo.InvariantCulture));
            text.AppendLine("命令：" + entry.Command + " · 摘要：" + entry.Summary);
            text.AppendLine("结果：" + OperationDiagnosticExport.DescribeResult(entry.Result)
                + " · 耗时：" + entry.DurationMs.ToString(CultureInfo.InvariantCulture) + " ms");
            text.AppendLine("事务：" + OperationDiagnosticExport.DescribeTransaction(
                entry.TransactionResult));
            if (entry.Stages.Count == 0)
            {
                text.AppendLine("阶段：（旧记录无阶段）");
            }
            else
            {
                text.AppendLine("阶段：");
                foreach (OperationStageRecord stage in entry.Stages)
                {
                    text.AppendLine("  - " + stage.Name + " "
                        + stage.DurationMs.ToString(CultureInfo.InvariantCulture) + " ms ["
                        + OperationDiagnosticExport.DescribeStageResult(stage.Result) + "]");
                }
            }
            text.AppendLine("机台/回路数：" + entry.MachineCount.ToString(CultureInfo.InvariantCulture));
            if (entry.OutputPaths.Count == 0)
            {
                text.AppendLine("输出：无");
            }
            else
            {
                text.AppendLine("输出（界面显示本机原文，导出诊断时脱敏）：");
                foreach (string output in entry.OutputPaths)
                    text.AppendLine("  - " + output);
            }
            text.Append("明细：");
            text.AppendLine(string.IsNullOrWhiteSpace(entry.Detail) ? "（无）" : entry.Detail);
            return text.ToString();
        }

        /// <summary>生成当前筛选结果的脱敏诊断文本（测试与导出按钮共用）。</summary>
        internal string BuildOperationDiagnostics()
            => OperationDiagnosticExport.Build(_visibleOperationEntries, DateTimeOffset.Now,
                CurrentOperationAccount(), BuildOperationExportScope());

        /// <summary>导出当前筛选结果到指定路径；失败抛出，由按钮处理显示原因。</summary>
        internal void ExportOperationDiagnostics(string path)
        {
            OperationDiagnosticExport.WriteToFile(path, _visibleOperationEntries,
                DateTimeOffset.Now, CurrentOperationAccount(), BuildOperationExportScope());
            LogsPage.OperationStatus.Text = "已导出脱敏诊断：" + Path.GetFileName(path)
                + "（" + _visibleOperationEntries.Count + " 条，路径/账号/输出文件名已脱敏）";
        }

        private void OnExportOperationDiagnostics()
        {
            if (_visibleOperationEntries.Count == 0)
            {
                LogsPage.OperationStatus.Text = "没有可导出的操作记录。";
                return;
            }
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出脱敏操作诊断",
                Filter = "文本文件 (*.txt)|*.txt",
                DefaultExt = ".txt",
                AddExtension = true,
                FileName = "UNCAD_操作诊断_" + DateTime.Now.ToString(
                    "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".txt"
            };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                ExportOperationDiagnostics(dialog.FileName);
            }
            catch (Exception ex)
            {
                Log.Warn("导出操作诊断失败: " + ex.Message);
                LogsPage.OperationStatus.Text = "导出失败：" + ex.Message;
            }
        }

        private static string CurrentOperationAccount()
        {
            try { return OnlineLicenseMonitor.StoredAccount ?? ""; }
            catch { return ""; }
        }

        private string BuildOperationExportScope()
        {
            string query = (LogsPage.OperationSearchBox.Text ?? "").Trim();
            string result = SelectedOperationResult();
            string resultLabel = (LogsPage.OperationResultFilter.SelectedItem
                as ComboBoxItem)?.Content as string ?? "全部结果";
            string scope = "当前筛选：结果=" + resultLabel;
            if (query.Length > 0)
            {
                // 搜索词可能直接是机台/回路/业务名称，导出时只保留词数，不把原文写进文件。
                int termCount = query.Split(new[] { ' ', '\t', '，', ',' },
                    StringSplitOptions.RemoveEmptyEntries).Length;
                scope += "，关键词=" + termCount + " 个（已隐藏）";
            }
            scope += "；显示 " + _visibleOperationEntries.Count + " / 共 "
                + _operationEntries.Count + " 条";
            return scope;
        }

        // ---------- 辅助 ----------

        private static T FindChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, index);
                if (child is T match) return match;
                T deeper = FindChild<T>(child);
                if (deeper != null) return deeper;
            }
            return null;
        }

        /// <summary>把 WPF 窗口句柄暴露给 WinForms FolderBrowserDialog 做属主。</summary>
        private sealed class WpfWindowHandle : System.Windows.Forms.IWin32Window
        {
            private readonly IntPtr _handle;

            public WpfWindowHandle(Window window)
            {
                _handle = new WindowInteropHelper(window).Handle;
            }

            public IntPtr Handle => _handle;
        }
    }

    /// <summary>操作记录表格行（只读字符串，格式化在装载时完成；详情条读取 Entry 原文）。</summary>
    internal sealed class OperationLogRow
    {
        public OperationLogRow(OperationLogEntry entry)
        {
            Entry = entry;
            Time = entry?.Timestamp.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture) ?? "";
            Command = entry?.Command ?? "";
            Result = entry?.Result ?? "";
            ResultText = OperationDiagnosticExport.DescribeResult(Result);
            Summary = entry?.Summary ?? "";
            Duration = (entry?.DurationMs ?? 0).ToString(CultureInfo.InvariantCulture);
            StageSummary = entry == null || entry.Stages.Count == 0
                ? "—" : entry.Stages.Count + " 阶段";
        }

        public OperationLogEntry Entry { get; }
        public string Time { get; }
        public string Command { get; }
        /// <summary>原始结果码（SUCCESS/FAILED/CANCELLED）。</summary>
        public string Result { get; }
        /// <summary>界面显示用的中文结果。</summary>
        public string ResultText { get; }
        public string Summary { get; }
        public string Duration { get; }
        public string StageSummary { get; }
    }
}
