using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.QuickLine;
using UNCAD.Core.Text;
using UNCAD.Infra;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    /// <summary>
    /// U1F/U1U 清单确认窗（3.0 WPF 版，D-038，P2 工作台模式）。
    /// 行为等价迁移自 WinForms FillReviewForm：
    ///  - 基础信息（身份/电缆与预留/软管与轴位）+ 清单选择两个页签；
    ///  - 设备内预留编辑即时联动 SyncCableReserveMeters 重算电缆长度；
    ///  - 未匹配条目勾选禁用且强制 false，不得进入 SelectedRows；
    ///  - 替换固定清单必须锁定原类别（Manual 行除外）；
    ///  - Manual 行与所有行一样仅“数量/长度”与“生成”可编辑；
    ///  - “恢复默认”以会话快照重建自动项。
    /// 权威校验在“确认填充”按钮里（控件级只做即时反馈）。
    /// </summary>
    public sealed partial class FillReviewWindow : FluentWindow
    {
        internal bool RouteInputsChanged { get; private set; }
        internal event Action RouteStateChanged;

        /// <summary>用户点了“确认填充”为 true；关闭/取消/Esc 一律 false。</summary>
        public bool Confirmed { get; private set; }
        internal bool AvoidAnnotations => _lockIdentity && AvoidRouteLabels.IsChecked == true;

        public FillReviewData Data { get; private set; }

        private readonly FillReviewData _defaults;
        private readonly BoqCatalogIndex _catalog;
        private readonly FillPlanningOptions _planningOptions;
        private readonly bool _lockIdentity;
        private bool _compact;
        private bool? _compactTable;
        private readonly ObservableCollection<FillReviewRow> _rows =
            new ObservableCollection<FillReviewRow>();
        private ICollectionView _rowsView;
        private bool _synchronizing;

        public FillReviewWindow(FillReviewData data, List<ListItem> catalogItems = null)
            : this(data, new BoqCatalogIndex(catalogItems), FillPlanningOptions.Default)
        {
        }

        public FillReviewWindow(FillReviewData data, BoqCatalogIndex catalog,
            FillPlanningOptions planningOptions)
            : this(data, catalog, planningOptions, false)
        {
        }

        /// <summary>U1U keeps the persisted machine/device identity fixed while editing quantities.</summary>
        public FillReviewWindow(FillReviewData data, BoqCatalogIndex catalog,
            FillPlanningOptions planningOptions, bool lockIdentity)
            : this(data, catalog, planningOptions, lockIdentity, null)
        {
        }

        public FillReviewWindow(FillReviewData data, BoqCatalogIndex catalog,
            FillPlanningOptions planningOptions, bool lockIdentity, string layerCorrectionText,
            bool hasReserveMarker = false, UpstreamLocation location = null, bool directionResolved = false)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
            _catalog = catalog ?? new BoqCatalogIndex(null);
            _planningOptions = planningOptions ?? FillPlanningOptions.Default;
            _lockIdentity = lockIdentity;
            _defaults = Data.Snapshot();

            InitializeComponent();
            AvoidRouteLabels.Visibility = _lockIdentity ? Visibility.Visible : Visibility.Collapsed;
            OpenRouteWeb.Visibility = _lockIdentity ? Visibility.Visible : Visibility.Collapsed;
            LocationStrip.Show(location, directionResolved);
            ReviewStatus.Bind(ConfirmButton, BuildReviewSummary);
            UiShell.ApplyFluentTheme(this);
            UiShell.NameEditablePart(PanelBox);
            Width = Math.Min(Width, Math.Max(960.0,
                SystemParameters.WorkArea.Width - 32.0));
            Height = Math.Min(Height, Math.Max(640.0,
                SystemParameters.WorkArea.Height - 32.0));
            DataContext = this;
            Title = ProductMetadata.ProductName + " · 清单确认";
            Frame.TitleBarTitle = Title;
            Frame.CommandTag = _lockIdentity ? "U1U 更新" : "U1F 重定义";
            ConfirmButton.Content = _lockIdentity ? "确认更新" : "确认重定义";
            CommitImpact.Text = (_lockIdentity
                ? "沿用原记录，更新所选清单项。"
                : "清除原图框信息，按本次选择重新定义。")
                + (hasReserveMarker ? "将吸收并删除设备预留标记。" : "");

            if (_lockIdentity) ReviewTabs.SelectedIndex = 1;
            // 特性①：图层矫正报告（确认窗里列出，动作在写事务里执行）。
            if (!string.IsNullOrWhiteSpace(layerCorrectionText))
            {
                LayerGovernorText.Text = layerCorrectionText;
                LayerGovernorText.Visibility = Visibility.Visible;
            }

            PanelBox.Items.Add("");
            PanelBox.Items.Add("I-Line盘");
            PanelBox.Items.Add("母线插接口");
            PanelBox.Items.Add("插座盘");

            _rowsView = CollectionViewSource.GetDefaultView(_rows);
            _rowsView.Filter = MatchesRowFilter;
            ReviewGrid.ItemsSource = _rowsView;

            LoadFromData(Data);
            if (_lockIdentity) WatchLocationInputs(location, directionResolved);
            if (_lockIdentity)
            {
                MachineBox.IsReadOnly = true;
                CircuitBox.IsReadOnly = true;
            }
            PopulateRows(Data.Items);
            UpdateDeleteState();
            ReviewTabs.SizeChanged += (sender, args) => UpdateTableLayout();
            UiShell.ObserveCompact(this, ApplyCompactLayout);
            Loaded += (sender, args) =>
            {
                if (ReviewTabs.SelectedIndex == 0) MachineBox.Focus();
            };
        }

        // 预览来自确认前的读事务。编辑后不再展示不属于当前输入的定位资料，
        // 恢复原值时直接复用原场景，不向已结束的事务索取对象。
        private void WatchLocationInputs(UpstreamLocation initial, bool directionResolved)
        {
            string fr = FrBox.Text, kind = PanelBox.Text;
            string up = UpstreamBox.Text, down = DownstreamBox.Text;
            if (initial?.CanAnchor == true)
            {
                UpstreamAxisLabel.Text = "图框上游轴位";
                UpstreamAxisLabel.ToolTip = UpstreamBox.ToolTip =
                    "此处保留图框写入值。预览的上游坐标和楼层取自定位表，修改此项不会移动盘柜或插接口。";
            }
            void Check(object sender, EventArgs e)
            {
                bool changed = fr != FrBox.Text || kind != PanelBox.Text
                    || (initial?.CanAnchor != true && up != UpstreamBox.Text) || down != DownstreamBox.Text;
                StaleLocationHint.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
                LocationStrip.Show(changed ? null : initial, directionResolved);
                if (changed == RouteInputsChanged) return;
                RouteInputsChanged = changed;
                RouteStateChanged?.Invoke();
            }
            FrBox.TextChanged += Check;
            UpstreamBox.TextChanged += Check;
            DownstreamBox.TextChanged += Check;
            var text = DependencyPropertyDescriptor.FromProperty(
                System.Windows.Controls.ComboBox.TextProperty, typeof(System.Windows.Controls.ComboBox));
            text.AddValueChanged(PanelBox, Check);
            Closed += (_, __) => text.RemoveValueChanged(PanelBox, Check);
        }

        private void ApplyCompactLayout(bool compact)
        {
            _compact = compact;
            Frame.Subtitle = compact ? "" : "可在 CAD 中缩放、平移。未匹配的型号需替换或删除后再确认。";
            UpdateTableLayout();
        }

        private void UpdateTableLayout()
        {
            bool compact = _compact || (ReviewTabs.ActualWidth > 0
                && (ReviewTabs.ActualWidth < 780 || ReviewTabs.ActualHeight < 500));
            LiveFormulaText.TextWrapping = compact && ReviewTabs.ActualHeight >= 400
                ? TextWrapping.Wrap : TextWrapping.NoWrap;
            if (_compactTable == compact) return;
            _compactTable = compact;
            ReviewTools.Margin = compact ? new Thickness(0) : new Thickness(0, 0, 0, 8);
            ReviewSummary.Padding = compact ? new Thickness(8, 0, 8, 0) : new Thickness(12, 7, 12, 7);
            ReviewSummary.Margin = new Thickness(0, 0, 0, compact ? 4 : 8);
            FullCount.Visibility = LiveIdentityText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            BriefCount.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
            ReviewGrid.SetResourceReference(System.Windows.Controls.DataGrid.CellStyleProperty,
                compact ? "UncadReviewCell" : "UncadDataGridCell");
            ReviewGrid.RowHeight = compact ? 28 : 34;
            AddManualButton.Content = compact ? "添加" : "从固定清单添加";
            ReplaceItemButton.Content = compact ? "替换" : "替换为固定清单";
            RemoveItemButton.Content = compact ? "删除" : "删除选中项";
            ResolveMissingButton.Content = compact ? "处理未匹配" : "选择未匹配项";
            SelectAllRows.Content = compact ? "全选" : "全部勾选";
            ClearAllRows.Content = compact ? "全不选" : "全部取消";
            IncludeColumn.Width = new DataGridLength(compact ? 48 : 56);
            CategoryColumn.Width = new DataGridLength(compact ? 78 : 88);
            NameColumn.Width = new DataGridLength(compact ? 82 : 140);
            SpecColumn.MinWidth = compact ? 90 : 200;
            UnitColumn.Width = new DataGridLength(compact ? 46 : 56);
            QuantityColumn.Width = new DataGridLength(compact ? 82 : 90);
            CodeColumn.Width = new DataGridLength(compact ? 74 : 86);
            UpdateWarningLayout();
        }

        private void UpdateWarningLayout()
        {
            bool brief = _compactTable == true && CatalogWarningBar.IsOpen;
            CatalogWarningBar.Visibility = _compactTable == true ? Visibility.Collapsed : Visibility.Visible;
            CompactMissingText.Text = brief
                ? $"有 {Data.Items.Count(item => item.RequiresCatalogConfirmation)} 项未匹配，请替换或删除" : "";
            CompactMissingText.Visibility = brief ? Visibility.Visible : Visibility.Collapsed;
            LiveFormulaText.Visibility = brief ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---- 基础信息字段同步 -------------------------------------------------

        private void LoadFromData(FillReviewData data)
        {
            _synchronizing = true;
            MachineBox.Text = data.Machine.MachineId ?? "";
            RegionBox.Text = data.Machine.Region ?? "";
            CircuitBox.Text = data.Machine.CircuitName ?? "";
            PanelBox.Text = data.Machine.Next ?? "";
            FrBox.Text = data.Machine.Fr ?? "";
            SeqBox.Text = data.Machine.Seq ?? "";
            OriginalCableBox.Text = data.OriginalCableModel ?? "";
            CableBox.Text = data.BoqCableModel ?? "";
            CableMetersBox.Text = data.CableMeters ?? "";
            MeasuredCableBox.Text = data.MeasuredCableMeters ?? "";
            DeviceReserveBox.Text = data.DeviceReserveMm ?? "";
            PanelReserveBox.Text = data.PanelReserveMm ?? "";
            DeviceReserveBox.IsEnabled = data.CableReserveEditable;
            UpdateDeviceReserveMinHint();
            DiameterBox.Text = data.Machine.Dia ?? "";
            DownstreamBox.Text = data.Machine.DownstreamAxis ?? "";
            UpstreamBox.Text = data.Machine.UpstreamAxis ?? "";
            DetailBox.Text = data.Machine.Detail ?? "";
            if (ReferenceCableMetersBox != null)
            {
                string refDisplay = CableLengthReferencePolicy.FormatDisplayMeters(data.Machine.CableLength);
                ReferenceCableMetersBox.Text = refDisplay.Length > 0 ? refDisplay : "—";
            }
            if (DeviceBlockRenameHint != null)
            {
                string curBlock = (data.CurrentDeviceBlockName ?? "").Trim();
                string targetCircuit = (data.Machine.CircuitName ?? "").Trim();
                bool willRename = curBlock.Length > 0 && targetCircuit.Length > 0
                    && !string.Equals(curBlock, targetCircuit, StringComparison.Ordinal);
                DeviceBlockRenameHint.Text = willRename
                    ? "设备块 DEVICENAME 将自动更新为表格名称：“" + curBlock + "” → “" + targetCircuit + "”"
                    : "";
                DeviceBlockRenameHint.Visibility = willRename ? Visibility.Visible : Visibility.Collapsed;
            }
            _synchronizing = false;
            UpdateLiveSummary();
        }

        private void OnIdentityTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_synchronizing) return;
            UpdateLiveSummary();
        }

        private void OnOnlyUnmatchedChanged(object sender, RoutedEventArgs e)
        {
            _rowsView?.Refresh();
        }

        private bool MatchesRowFilter(object obj)
        {
            if (OnlyUnmatchedCheck == null || OnlyUnmatchedCheck.IsChecked != true)
                return true;
            return obj is FillReviewRow row && row.IsUnmatched;
        }

        private void UpdateLiveSummary()
        {
            if (LiveIdentityText == null || LiveFormulaText == null) return;
            string machine = string.IsNullOrWhiteSpace(MachineBox.Text) ? "未填机台" : MachineBox.Text.Trim();
            string circuit = string.IsNullOrWhiteSpace(CircuitBox.Text) ? "未填回路" : CircuitBox.Text.Trim();
            string upstream = (FrBox.Text ?? "").Trim();
            LiveIdentityText.Text = machine + " · " + circuit
                + (upstream.Length == 0 ? "" : " · " + upstream);
            Frame.Heading = "清单确认 · " + LiveIdentityText.Text;
            string action = _lockIdentity ? "确认更新" : "确认重定义";
            ConfirmButton.Content = machine.Length <= 16 ? action + " · " + machine : action;
            ConfirmButton.ToolTip = action + " · " + LiveIdentityText.Text;
            string measured = string.IsNullOrWhiteSpace(MeasuredCableBox.Text) ? "—" : MeasuredCableBox.Text.Trim();
            string panel = string.IsNullOrWhiteSpace(PanelReserveBox.Text) ? "0" : PanelReserveBox.Text.Trim();
            string device = string.IsNullOrWhiteSpace(DeviceReserveBox.Text) ? "0" : DeviceReserveBox.Text.Trim();
            string total = string.IsNullOrWhiteSpace(CableMetersBox.Text) ? "—" : CableMetersBox.Text.Trim();
            string dia = string.IsNullOrWhiteSpace(DiameterBox.Text) ? "—" : DiameterBox.Text.Trim();
            CableLengthReferenceEvaluation refEval = CableLengthReferencePolicy.Evaluate(
                Data?.Machine?.CableLength, CableMetersBox.Text,
                Data?.CableLengthDiffThresholdMeters
                    ?? CableLengthReferencePolicy.DefaultDiffThresholdMeters);
            string refSuffix = refEval.HasReference
                ? "  |  领线 " + refEval.ReferenceText + " m"
                    + (refEval.ExceedsThreshold ? " (⚠ " + refEval.DeltaText + ")" : "")
                : "";
            string owner = string.IsNullOrWhiteSpace(Data.OwnerReserveMm) ? "0" : Data.OwnerReserveMm.Trim();
            // 总长可被单独改写，用实际清单值与各预留分列，避免把手填结果画成等式。
            LiveFormulaText.Text = $"总长 {total} m · 实测 {measured} m · 盘内 {panel} mm · 设备 {device} mm · 业主 {owner} mm · 软管 {dia}{refSuffix}";
            if (ReferenceCableDiffBadge != null)
            {
                ReferenceCableDiffBadge.Text = refEval.ExceedsThreshold ? "⚠ " + refEval.WarningMessage : "";
                ReferenceCableDiffBadge.Visibility = refEval.ExceedsThreshold
                    ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void OnCableMetersChanged(object sender, TextChangedEventArgs e)
        {
            if (_synchronizing) return;
            Data.SetCableMeters(CableMetersBox.Text);
            RefreshItem(Data.CableItem());
            UpdateLiveSummary();
        }

        /// <summary>设备内预留联动：重算电缆总长并回写电缆长度输入与清单行。</summary>
        private void OnDeviceReserveChanged(object sender, TextChangedEventArgs e)
        {
            if (_synchronizing) return;
            Data.DeviceReserveMm = DeviceReserveBox.Text;
            if (!DeviceReserveMinimum.TryParseReserve(Data.DeviceReserveMm).HasValue)
            {
                UpdateDeviceReserveMinHint();
                DeviceReserveMinHint.Text = "设备内预留须为 0 至 100000 的有效毫米数。";
                DeviceReserveMinHint.Visibility = Visibility.Visible;
                return;
            }
            Data.SyncCableReserveMeters();
            _synchronizing = true;
            CableMetersBox.Text = Data.CableMeters ?? "";
            _synchronizing = false;
            RefreshItem(Data.CableItem());
            UpdateDeviceReserveMinHint();
            UpdateLiveSummary();
        }

        /// <summary>
        /// 2026-12-08 用户口径：设备内预留最少 100mm。U1U 的清单确认窗在预留为
        /// 0（没有记录/留空）或低于最少值时给一行黄字提醒；只提醒，不自动填值、
        /// 不阻止“确认填充”（最终值仍以用户确认的输入为准）。
        /// </summary>
        private void UpdateDeviceReserveMinHint()
        {
            if (DeviceReserveMinHint == null) return;
            string hint = Data != null && Data.RequireDeviceReserveMinimum
                    && Data.CableReserveEditable
                ? DeviceReserveMinimum.BuildReminderFromText(DeviceReserveBox.Text)
                : string.Empty;
            DeviceReserveMinHint.Text = hint;
            DeviceReserveMinHint.Visibility = hint.Length > 0
                ? Visibility.Visible : Visibility.Collapsed;
            // 预览默认打开清单选择页，基础信息内的提示此时不可见。
            CheckDeviceReserveButton.Visibility = hint.Length > 0
                && DeviceReserveMinimum.TryParseReserve(DeviceReserveBox.Text) == 0d
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnCheckDeviceReserve(object sender, RoutedEventArgs e)
            => FocusDeviceReserve();

        private void FocusDeviceReserve()
        {
            ReviewTabs.SelectedIndex = 0;
            // 从清单页切换时需先让输入框参与布局，才能滚到可见区域。
            ReviewTabs.UpdateLayout();
            DeviceReserveBox.BringIntoView();
            DeviceReserveBox.Focus();
            DeviceReserveBox.SelectAll();
        }

        private void OnDiameterChanged(object sender, TextChangedEventArgs e)
        {
            if (_synchronizing) return;
            // 直径编辑立即重建/更新软管行；软管行可能由此创建（与旧窗体一致，
            // 新建的行不追加到表格，由确认前的规划兜底）。
            FillReviewItem flexible = Data.SetFlexibleConduitDiameter(
                DiameterBox.Text, _catalog, _planningOptions);
            if (flexible != null) RefreshItem(flexible);
            UpdateLiveSummary();
        }

        // ---- 清单表格 ---------------------------------------------------------

        private void PopulateRows(IEnumerable<FillReviewItem> items)
        {
            _synchronizing = true;
            _rows.Clear();
            foreach (FillReviewItem item in items)
            {
                var row = new FillReviewRow(item);
                HookRow(row);
                ApplyCatalogState(row);
                _rows.Add(row);
            }
            _synchronizing = false;
            UpdateCount();
            UpdateCatalogWarning();
            if (Data.Items.Any(item => item.RequiresCatalogConfirmation))
                ReviewTabs.SelectedIndex = 1;
        }

        private void HookRow(FillReviewRow row)
            => row.ColumnChanged += OnRowColumnChanged;

        /// <summary>表格单元格变化（勾选/数量）：更新统计；电缆行的数量回写电缆长度。</summary>
        private void OnRowColumnChanged(FillReviewRow row, string column)
        {
            if (_synchronizing) return;
            UpdateCount();
            if (column != "Quantity"
                || row.Item.Category != TableFillCategory.Cable) return;
            _synchronizing = true;
            CableMetersBox.Text = row.Item.Quantity ?? "";
            Data.CableMeters = row.Item.Quantity ?? "";
            _synchronizing = false;
            UpdateLiveSummary();
        }

        /// <summary>未匹配行：强制不勾选；替换为固定清单后恢复可勾选。</summary>
        private static void ApplyCatalogState(FillReviewRow row)
        {
            if (row.Item.RequiresCatalogConfirmation) row.Item.Included = false;
            row.Refresh();
        }

        private void RefreshItem(FillReviewItem item)
        {
            foreach (FillReviewRow row in _rows)
            {
                if (!ReferenceEquals(row.Item, item)) continue;
                row.Refresh();
                break;
            }
            UpdateCount();
            UpdateCatalogWarning();
        }

        private void OnGridSelectionChanged(object sender, SelectionChangedEventArgs e)
            => UpdateDeleteState();

        private void UpdateDeleteState()
        {
            bool hasItem = ReviewGrid.SelectedItem is FillReviewRow;
            ReplaceItemButton.IsEnabled = hasItem;
            RemoveItemButton.IsEnabled = hasItem;
        }

        private void OnCheckAll(object sender, RoutedEventArgs e) => SetAll(true);

        private void OnUncheckAll(object sender, RoutedEventArgs e) => SetAll(false);

        private void SetAll(bool included)
        {
            _synchronizing = true;
            try
            {
                foreach (FillReviewRow row in _rows)
                {
                    if (!row.Item.CatalogMatched) continue;
                    row.Item.Included = included;
                    row.Refresh();
                }
            }
            finally { _synchronizing = false; }
            UpdateCount();
        }

        /// <summary>恢复默认：以会话快照重建自动项与基础信息（含已确认的替换不保留）。</summary>
        private void OnRestoreDefaults(object sender, RoutedEventArgs e)
        {
            Data = _defaults.Snapshot();
            LoadFromData(Data);
            PopulateRows(Data.Items);
            UpdateDeleteState();
        }

        private void OnRemoveSelectedItem(object sender, RoutedEventArgs e)
        {
            if (!(ReviewGrid.SelectedItem is FillReviewRow row)) return;
            if (!Data.RemoveItem(row.Item)) return;
            _rows.Remove(row);
            UpdateCount();
            UpdateCatalogWarning();
            UpdateDeleteState();
        }

        /// <summary>嵌套固定清单选择窗的显示接缝：默认走 AutoCAD 宿主 API（D-038）。
        /// 测试注入替身，避免测试进程依赖 AutoCAD 程序集。</summary>
        internal Action<Window> ShowNestedPicker { get; set; }

        private void ShowPicker(Window picker)
            => (ShowNestedPicker ?? DefaultShowPicker)(picker);

        private static void DefaultShowPicker(Window picker)
            => UNCAD.UI.ModalWindowHost.Show(picker);

        // ---- 固定清单添加 / 替换 ----------------------------------------------

        private void OnAddCatalogItem(object sender, RoutedEventArgs e)
        {
            // 连续添加：对话框保持打开，每选中一项立即加入评审表，直到用户关闭。
            var picker = new ManualListItemWindow(_catalog.SelectableItems);
            picker.PickRequested += AddCatalogRow;
            ShowPicker(picker);
            if (!picker.Confirmed) return;
            if (picker.SelectedItem != null)
                AddCatalogRow(picker.SelectedItem, picker.Quantity);
        }

        internal void AddCatalogRow(ListItem catalogItem, string quantity)
        {
            FillReviewItem item = Data.AddCatalogItem(catalogItem, quantity);
            var row = new FillReviewRow(item);
            HookRow(row);
            ApplyCatalogState(row);
            _rows.Add(row);
            ReviewTabs.SelectedIndex = 1;
            ReviewGrid.SelectedItem = row;
            UpdateCount();
            UpdateDeleteState();
        }

        private void OnReplaceSelectedItem(object sender, RoutedEventArgs e)
        {
            if (ReviewGrid.SelectedItem is FillReviewRow row)
                OpenCatalogPicker(row.Item);
        }

        private void OnResolveFirstUnmatched(object sender, RoutedEventArgs e)
        {
            FillReviewItem item = Data.Items.FirstOrDefault(candidate =>
                candidate.RequiresCatalogConfirmation);
            if (item == null) return;
            FocusReviewItem(item);
            OpenCatalogPicker(item);
        }

        /// <summary>构造替换用固定清单选择窗（锁定原类别）；测试通过它核对类别跳转。</summary>
        internal ManualListItemWindow CreateCatalogPicker(string category)
            => new ManualListItemWindow(_catalog.SelectableItems, true, category);

        private void OpenCatalogPicker(FillReviewItem item)
        {
            string category = FillReviewData.CategoryName(item.Category);
            ManualListItemWindow picker = CreateCatalogPicker(category);
            ShowPicker(picker);
            if (!picker.Confirmed || picker.SelectedItem == null) return;
            ApplyCatalogReplacement(item, category, picker.SelectedItem);
        }

        internal void ApplyCatalogReplacement(FillReviewItem item, string category,
            ListItem selected)
        {
            // 电缆行可以指定为设备接地：8.5「设备接地独立连接」没有类别，不走类别
            // 一致校验——台账没填电缆型号的接地回路靠这一步把电缆行变成接地行。
            if (item.Category == TableFillCategory.Cable
                && TableFillPlanner.IsGroundingCatalogItem(selected))
            {
                Data.TryApplyGroundingCable(item, selected);
                _synchronizing = true;
                CableBox.Text = Data.BoqCableModel;
                // 接地线没有软管：直径框同步清空（同步标志下不触发软管行重建）。
                DiameterBox.Text = Data.Machine.Dia ?? "";
                _synchronizing = false;
                RefreshItem(Data.FlexibleConduitItem());
                RefreshItem(item);
                UpdateDeleteState();
                return;
            }
            string selectedCategory = (selected.Category ?? "").Trim();
            if (item.Category != TableFillCategory.Manual
                && !string.Equals(selectedCategory, category, StringComparison.Ordinal))
            {
                ShowError("只能选择“" + category + "”类别的固定清单项目。", "固定清单类别不一致");
                return;
            }
            Data.ReplaceWithCatalogItem(item, selected, _catalog);
            if (item.Category == TableFillCategory.Cable)
            {
                _synchronizing = true;
                CableBox.Text = Data.BoqCableModel;
                _synchronizing = false;
                RefreshItem(Data.FlexibleConduitItem());
            }
            RefreshItem(item);
            UpdateDeleteState();
        }

        private void FocusReviewItem(FillReviewItem item)
        {
            if (OnlyUnmatchedCheck != null && OnlyUnmatchedCheck.IsChecked == true && !item.RequiresCatalogConfirmation)
                OnlyUnmatchedCheck.IsChecked = false;
            ReviewTabs.SelectedIndex = 1;
            foreach (FillReviewRow row in _rows)
            {
                if (!ReferenceEquals(row.Item, item)) continue;
                ReviewGrid.SelectedItem = row;
                break;
            }
        }

        // ---- 确认（权威校验） ---------------------------------------------------

        // 从当前编辑控件取值，保留还未通过校验的草稿，不回写计划。
        internal string BuildReviewSummary()
        {
            var text = new StringBuilder();
            text.AppendLine((_lockIdentity ? "U1U 更新" : "U1F 重定义") + " · 本次输入（未提交）");
            text.AppendLine($"机台 {MachineBox.Text} · 回路 {CircuitBox.Text} · 上游 {FrBox.Text}");
            text.AppendLine($"区域 {RegionBox.Text} · 序号 {SeqBox.Text} · 盘柜 {PanelBox.Text}");
            text.AppendLine($"上游轴位 {UpstreamBox.Text} · 下游轴位 {DownstreamBox.Text} · 配电 {DetailBox.Text}");
            text.AppendLine($"电缆 {CableMetersBox.Text} m · 设备预留 {DeviceReserveBox.Text} mm · 软管直径 {DiameterBox.Text}");
            foreach (var item in Data.Items)
            {
                string choice = item.RequiresCatalogConfirmation ? "待匹配" : item.Included ? "生成" : "未选";
                text.AppendLine($"[{choice}] {item.Name} · {item.Description} · {item.Quantity} {item.Unit} · {item.Code}");
            }
            return text.ToString();
        }

        private void OnConfirm(object sender, RoutedEventArgs e)
        {
            if (!ReviewStatus.CanSubmit()) return;
            // 绑定是 PropertyChanged 即时回写，无悬挂编辑；直接按当前值校验。
            if (string.IsNullOrWhiteSpace(MachineBox.Text)
                || string.IsNullOrWhiteSpace(CircuitBox.Text))
            {
                ReviewTabs.SelectedIndex = 0;
                (string.IsNullOrWhiteSpace(MachineBox.Text) ? MachineBox : CircuitBox)
                    .Focus();
                ShowError("机台ID和设备/回路不能为空。", _lockIdentity ? "U1U" : "U1F");
                return;
            }
            Data.DeviceReserveMm = (DeviceReserveBox.Text ?? "").Trim();
            if (Data.CableReserveEditable
                && !DeviceReserveMinimum.TryParseReserve(Data.DeviceReserveMm).HasValue)
            {
                FocusDeviceReserve();
                ShowError("设备内预留必须是 0~100000 的毫米数。", _lockIdentity ? "U1U" : "U1F");
                return;
            }
            if (!ValidQuantity(CableMetersBox.Text))
            {
                ReviewTabs.SelectedIndex = 0;
                CableMetersBox.Focus();
                ShowError("电缆长度必须是非负数字或留空。", _lockIdentity ? "U1U" : "U1F");
                return;
            }
            string diameterText = (DiameterBox.Text ?? "").Trim();
            if (diameterText.Length > 0
                && !ConduitDiameter.TryNormalize(diameterText, out _))
            {
                ReviewTabs.SelectedIndex = 0;
                DiameterBox.Focus();
                DiameterBox.SelectAll();
                ShowError("软管直径格式无效，请输入数字、DN32、Φ32或32mm等格式。", _lockIdentity ? "U1U" : "U1F");
                return;
            }
            // 未匹配行的默认未勾选仅用于阻止写出，不代表用户已决定忽略。
            // 必须明确选择固定清单身份或删除该行，避免关键材料被静默遗漏。
            FillReviewItem unmatched = Data.Items.FirstOrDefault(item =>
                item.RequiresCatalogConfirmation);
            if (unmatched != null)
            {
                FocusReviewItem(unmatched);
                string category = FillReviewData.CategoryName(unmatched.Category);
                ShowWarning("找不到对应型号的" + category + "：" + MissingSubject(unmatched)
                    + "。将自动打开“" + category + "”待选页，请从固定清单中选择对应项目。",
                    "固定清单未匹配");
                OpenCatalogPicker(unmatched);
                return;
            }

            for (int index = 0; index < Data.Items.Count; index++)
            {
                FillReviewItem item = Data.Items[index];
                if (!item.Included) continue;
                if (string.IsNullOrWhiteSpace(item.Name))
                {
                    ReviewTabs.SelectedIndex = 1;
                    if (index < _rows.Count) ReviewGrid.SelectedItem = _rows[index];
                    ShowError("清单项名称不能为空。", _lockIdentity ? "U1U" : "U1F");
                    return;
                }
                if (ValidQuantity(item.Quantity)) continue;
                ReviewTabs.SelectedIndex = 1;
                if (index < _rows.Count) ReviewGrid.SelectedItem = _rows[index];
                ShowError("“" + item.Name + "”的数量/长度必须是非负数字或留空。", _lockIdentity ? "U1U" : "U1F");
                return;
            }
            Data.SetCableMeters(CableMetersBox.Text);
            if (!_lockIdentity) Data.Machine.MachineId = MachineBox.Text.Trim();
            Data.Machine.Region = RegionBox.Text.Trim();
            if (!_lockIdentity) Data.Machine.CircuitName = CircuitBox.Text.Trim();
            Data.Machine.Next = (PanelBox.Text ?? "").Trim();
            Data.Machine.Fr = FrBox.Text.Trim();
            Data.Machine.Seq = SeqBox.Text.Trim();
            // Diameter edits are applied by OnDiameterChanged. Do not re-create a
            // deleted hose row here from the stale text-box value; the presence of a
            // Ruanguan block and the user's row deletion are resolved by FillFeature
            // before/after this dialog.
            Data.Machine.DownstreamAxis = DownstreamBox.Text.Trim();
            Data.Machine.UpstreamAxis = UpstreamBox.Text.Trim();
            Data.Machine.Detail = DetailBox.Text.Trim();
            HideError();
            Confirmed = true;
            Close();
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            Confirmed = false;
            Close();
        }

        private string MissingSubject(FillReviewItem item)
        {
            if (item.Category == TableFillCategory.Cable)
            {
                string model = (Data.BoqCableModel ?? "").Trim();
                if (model.Length > 0) return model;
            }
            return string.IsNullOrWhiteSpace(item.Name)
                ? "未提供型号" : item.Name.Trim().Replace(@"\P", " / ");
        }

        // ---- 状态条 -------------------------------------------------------------

        internal void UpdateCatalogWarning()
        {
            List<string> missing = FillAnomalyDetector.DetectCatalog(Data)
                .Select(anomaly => FillReviewData.CategoryName(anomaly.Category) + "："
                    + anomaly.Subject.Replace("\\P", " / "))
                .Distinct(StringComparer.Ordinal).ToList();
            CatalogWarningBar.IsOpen = missing.Count > 0;
            ResolveMissingButton.IsEnabled = missing.Count > 0;
            if (OnlyUnmatchedCheck != null)
            {
                int unmatchedCount = Data.Items.Count(item => item.RequiresCatalogConfirmation);
                OnlyUnmatchedCheck.Content = unmatchedCount > 0
                    ? $"仅看未匹配 ({unmatchedCount})" : "仅看未匹配";
            }
            if (missing.Count > 0)
                CatalogWarningBar.Message = "[BOQ-CATALOG-MISSING] 找不到对应型号："
                    + string.Join("；", missing)
                    + "。点击“选择未匹配项”会自动打开对应类别，或删除不需要的项目。";
            UpdateWarningLayout();
            _rowsView?.Refresh();
        }

        private void UpdateCount()
        {
            int total = Data.Items.Count;
            int selected = Data.Items.Count(item => item.Included);
            CountText.Text = "将生成 " + selected + " / " + total + " 行";
            CountText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
                selected == total
                    ? "UncadSuccessFgBrush" : "UncadTextSecondaryBrush");
            CountProgress.Maximum = Math.Max(1, total);
            CountProgress.Value = Math.Min(selected, CountProgress.Maximum);
            CountProgress.SetResourceReference(ProgressBar.ForegroundProperty,
                selected == total
                    ? "UncadSuccessFgBrush" : "UncadInkBrush");
            UpdateLiveSummary();
        }

        private void ShowError(string message, string title)
        {
            ErrorBar.Severity = InfoBarSeverity.Error;
            ErrorBar.Title = title;
            ErrorBar.Message = message;
            ErrorBar.IsOpen = true;
        }

        private void ShowWarning(string message, string title)
        {
            ErrorBar.Severity = InfoBarSeverity.Warning;
            ErrorBar.Title = title;
            ErrorBar.Message = message;
            ErrorBar.IsOpen = true;
        }

        private void HideError() => ErrorBar.IsOpen = false;

        internal static bool ValidQuantity(string value)
        {
            string text = (value ?? "").Trim();
            if (text.Length == 0) return true;
            double parsedValue;
            bool parsed = double.TryParse(text, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out parsedValue)
                || double.TryParse(text, NumberStyles.Float,
                    CultureInfo.CurrentCulture, out parsedValue);
            return parsed && parsedValue >= 0 && !double.IsNaN(parsedValue)
                && !double.IsInfinity(parsedValue);
        }
    }
}
