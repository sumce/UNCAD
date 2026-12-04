using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using UNCAD.Core.Fill;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    /// <summary>One frame's comparison payload for FillUpdateCompareWindow.</summary>
    public sealed class FillUpdateCompareItem
    {
        public string MachineId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        /// <summary>D-056：上游编号（密排帧行展示，同名回路区分）。</summary>
        public string UpstreamId { get; set; } = "";
        /// <summary>D-056：厂务开关（密排帧行展示）。</summary>
        public string FacilitySwitch { get; set; } = "";
        public string FrameHandle { get; set; } = "";
        public string LastUpdatedText { get; set; } = "";
        public string LastUpdatedUser { get; set; } = "";
        public bool HasHistory { get; set; }
        public int AddedCount { get; set; }
        public int RemovedCount { get; set; }
        public int QuantityChangedCount { get; set; }
        /// <summary>左侧:上次清单(表格现有行,移除行标红)。</summary>
        public List<FillRowDiff> PreviousRows { get; set; } = new List<FillRowDiff>();
        /// <summary>右侧:本次将写入的清单(新增/改量着色)。</summary>
        public List<FillRowDiff> PlannedRows { get; set; } = new List<FillRowDiff>();
        /// <summary>本次 frameinfo_json 更新器将记录的字段差异。</summary>
        public List<FrameInfoJsonChange> FieldChanges { get; set; }
            = new List<FrameInfoJsonChange>();
        /// <summary>电缆长度卡片（实测/盘内箱内/设备内/业主分解）；null = 本次无
        /// 预留数据，卡片隐藏（2026-11-04 用户要求）。</summary>
        public CableLengthCard CableCard { get; set; }

        /// <summary>清单行或持久化图框字段有变化时需要用户确认。</summary>
        public bool HasChanges
            => AddedCount > 0 || RemovedCount > 0 || QuantityChangedCount > 0
                || (FieldChanges?.Count ?? 0) > 0;
    }

    /// <summary>电缆长度变化卡片：本次构成分解 + 上次总长对比。</summary>
    public sealed class CableLengthCard
    {
        /// <summary>上次总长（来自 frameinfo_json 的 TotalCableM；未知为空）。</summary>
        public string PreviousTotal { get; set; } = "";
        /// <summary>本次总长（预留同步后的最终值，与实际写入一致）。</summary>
        public string NewTotal { get; set; } = "";
        /// <summary>差值文案：" +3 m" / "−2 m" / "无变化"；上次值未知时为空。</summary>
        public string Delta { get; set; } = "";
        public bool DeltaChanged { get; set; }
        /// <summary>来自 Excel 表格的 U_电缆长度（领线长度）；无则空。</summary>
        public string ReferenceCableMeters { get; set; } = "";
        /// <summary>偏差超过阈值时显示的领线告警文案；未超阈值保持空。</summary>
        public string ReferenceDiffText { get; set; } = "";
        public bool ReferenceDiffExceeded { get; set; }
        /// <summary>构成行：实测 / 盘内（箱内）预留 / 设备内预留 / 业主预留 / 总长。</summary>
        public List<CableComponentRow> Components { get; }
            = new List<CableComponentRow>();
    }

    /// <summary>电缆卡片的一行构成（Label + 数值；总长行加粗）。</summary>
    public sealed class CableComponentRow
    {
        public CableComponentRow(string label, string value, bool isTotal)
        {
            Label = label ?? "";
            Value = value ?? "";
            IsTotal = isTotal;
        }

        public string Label { get; }
        public string Value { get; }
        public bool IsTotal { get; }
    }

    /// <summary>
    /// U1U 更新对比窗（3.0 WPF 版，D-038，P2 工作台模式）：左右两个清单并排——
    /// 左边是上次清单（表格现有内容），右边是本次将写入的清单；列与清单表格一致
    /// （序号/项目名称/单位/数量/项次编码），变化行着色。仅展示有上次更新信息
    /// 的图框；多框时左侧列表选择。
    /// </summary>
    public sealed partial class FillUpdateCompareWindow : FluentWindow
    {
        /// <summary>用户点了“继续更新”为 true；关闭/取消/Esc 一律 false。</summary>
        public bool Confirmed { get; private set; }

        private readonly List<FillUpdateCompareItem> _items;
        private readonly ICollectionView _frameView;
        private readonly ObservableCollection<CompareRow> _previousRows =
            new ObservableCollection<CompareRow>();
        private readonly ObservableCollection<CompareRow> _plannedRows =
            new ObservableCollection<CompareRow>();
        private readonly ObservableCollection<FieldChangeRow> _fieldChanges =
            new ObservableCollection<FieldChangeRow>();
        private bool _syncingScroll;

        public FillUpdateCompareWindow(List<FillUpdateCompareItem> items)
        {
            // 2026-11-04：弹不弹、弹哪些由调用方门控（HasChanges——内容有变化
            // 才弹），窗口只负责渲染传入清单，不再按 HasHistory 二次过滤。
            _items = (items ?? new List<FillUpdateCompareItem>()).ToList();
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            DataContext = this;
            _frameView = CollectionViewSource.GetDefaultView(_items);
            _frameView.Filter = MatchesFrameFilter;
            FrameGrid.ItemsSource = _frameView;
            if (_items.Count > 0) FrameGrid.SelectedIndex = 0;
            PreviousGrid.ItemsSource = _previousRows;
            PlannedGrid.ItemsSource = _plannedRows;
            FieldChangesGrid.ItemsSource = _fieldChanges;
            UpdateFrameSummary();
            ShowSelected();
        }

        private void OnFrameFilterChanged(object sender, RoutedEventArgs e)
        {
            if (_frameView == null) return;
            _frameView.Refresh();
            UpdateFrameSummary();
            if (FrameGrid.SelectedItem == null && FrameGrid.Items.Count > 0)
                FrameGrid.SelectedIndex = 0;
            else
                ShowSelected();
        }

        private bool MatchesFrameFilter(object obj)
        {
            if (!(obj is FillUpdateCompareItem item)) return false;
            if (ChangedOnlyCheck != null && ChangedOnlyCheck.IsChecked == true && !item.HasChanges)
                return false;
            string query = (FrameToolbar?.SearchText ?? "").Trim();
            if (query.Length == 0) return true;
            return ContainsIgnoreCase(item.MachineId, query)
                || ContainsIgnoreCase(item.DeviceName, query)
                || ContainsIgnoreCase(item.UpstreamId, query)
                || ContainsIgnoreCase(item.FacilitySwitch, query)
                || ContainsIgnoreCase(item.FrameHandle, query);
        }

        private static bool ContainsIgnoreCase(string source, string query)
            => !string.IsNullOrEmpty(source)
               && source.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

        private void UpdateFrameSummary()
        {
            int visible = FrameGrid?.Items.Count ?? _items.Count;
            int changed = _items.Count(i => i.HasChanges);
            if (FrameCountSummaryText != null)
                FrameCountSummaryText.Text = $"显示 {visible} / 共 {_items.Count} 个图框（其中 {changed} 个存在差异）";
            UpdateNavigationButtons();
        }

        private void UpdateNavigationButtons()
        {
            if (PrevFrameButton == null || NextFrameButton == null) return;
            int count = FrameGrid.Items.Count;
            int idx = FrameGrid.SelectedIndex;
            PrevFrameButton.IsEnabled = count > 1 && idx > 0;
            NextFrameButton.IsEnabled = count > 1 && idx >= 0 && idx < count - 1;
        }

        private void OnPrevFrame(object sender, RoutedEventArgs e)
        {
            if (FrameGrid.SelectedIndex > 0)
            {
                FrameGrid.SelectedIndex--;
                FrameGrid.ScrollIntoView(FrameGrid.SelectedItem);
            }
        }

        private void OnNextFrame(object sender, RoutedEventArgs e)
        {
            if (FrameGrid.SelectedIndex >= 0 && FrameGrid.SelectedIndex < FrameGrid.Items.Count - 1)
            {
                FrameGrid.SelectedIndex++;
                FrameGrid.ScrollIntoView(FrameGrid.SelectedItem);
            }
        }

        private void OnCompareScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_syncingScroll || Math.Abs(e.VerticalChange) < 0.1) return;
            _syncingScroll = true;
            try
            {
                var target = ReferenceEquals(sender, PreviousGrid) ? PlannedGrid : PreviousGrid;
                ScrollViewer targetScroll = FindVisualChild<ScrollViewer>(target);
                targetScroll?.ScrollToVerticalOffset(e.VerticalOffset);
            }
            finally { _syncingScroll = false; }
        }

        private static T FindVisualChild<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is T typed) return typed;
                T nested = FindVisualChild<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }

        private void OnFrameSelected(object sender, SelectionChangedEventArgs e)
        {
            UpdateNavigationButtons();
            ShowSelected();
        }

        private void OnContinue(object sender, RoutedEventArgs e)
        {
            Confirmed = true;
            Close();
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            Confirmed = false;
            Close();
        }

        private FillUpdateCompareItem Selected
            => FrameGrid.SelectedItem as FillUpdateCompareItem;

        private void ShowSelected()
        {
            _previousRows.Clear();
            _plannedRows.Clear();
            _fieldChanges.Clear();
            FillUpdateCompareItem item = Selected;
            if (item == null)
            {
                TitleText.Text = "";
                HistoryText.Text = "";
                SummaryText.Text = "";
                CableCardPanel.Visibility = Visibility.Collapsed;
                FieldChangesPanel.Visibility = Visibility.Collapsed;
                return;
            }
            TitleText.Text = item.MachineId + " · " + item.DeviceName
                + (item.FrameHandle.Length > 0 ? "  （图框 " + item.FrameHandle + "）" : "");
            HistoryText.Text = "上次更新时间: "
                + (string.IsNullOrWhiteSpace(item.LastUpdatedText) ? "未知" : item.LastUpdatedText)
                + "    上次更新用户: "
                + (string.IsNullOrWhiteSpace(item.LastUpdatedUser) ? "未知" : item.LastUpdatedUser);
            int rowChanges = item.AddedCount + item.RemovedCount
                + item.QuantityChangedCount;
            int fieldChanges = item.FieldChanges?.Count ?? 0;
            SummaryText.Text = rowChanges == 0 && fieldChanges == 0
                ? "✓ 本次更新与上次完全一致，清单无变化"
                : (rowChanges > 0
                    ? "清单：新增 " + item.AddedCount + " / 移除 "
                        + item.RemovedCount + " / 改量 " + item.QuantityChangedCount
                    : "清单无变化")
                    + (fieldChanges > 0 ? "    图框字段变化 " + fieldChanges + " 项" : "");
            SummaryText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
                rowChanges == 0 && fieldChanges == 0
                    ? "UncadSuccessFgBrush" : "UncadTextPrimaryBrush");
            ShowCableCard(item.CableCard);
            ShowFieldChanges(item.FieldChanges);

            foreach (FillRowDiff row in item.PreviousRows)
                _previousRows.Add(new CompareRow(row, row.OldQuantity,
                    row.Status == FillRowDiff.StatusRemoved ? "removed" : "normal"));
            foreach (FillRowDiff row in item.PlannedRows)
                _plannedRows.Add(new CompareRow(row, row.NewQuantity,
                    row.Status == FillRowDiff.StatusAdded ? "added"
                        : row.Status == FillRowDiff.StatusQuantity ? "quantity" : "normal"));
        }

        private void ShowFieldChanges(IReadOnlyList<FrameInfoJsonChange> changes)
        {
            if (changes == null || changes.Count == 0)
            {
                FieldChangesPanel.Visibility = Visibility.Collapsed;
                return;
            }

            FieldChangesPanel.Visibility = Visibility.Visible;
            FieldChangesHeader.Text = "图框字段变更（" + changes.Count + "）";
            foreach (FrameInfoJsonChange change in changes)
                _fieldChanges.Add(new FieldChangeRow(FieldLabel(change.Field),
                    DisplayValue(change.Before), DisplayValue(change.After)));
        }

        private static string DisplayValue(string value)
            => string.IsNullOrWhiteSpace(value) ? "（空）" : value.Trim();

        private static string FieldLabel(string field)
        {
            switch (field)
            {
                case "MachineId": return "机台 ID";
                case "DeviceName": return "回路名称";
                case "DeviceBlockName": return "设备块 DEVICENAME";
                case "Region": return "区域";
                case "CircuitKey": return "回路身份键";
                case "OriginalCableModel": return "设备电缆型号";
                case "BoqCableModel": return "清单电缆型号";
                case "BoqBusPlugBoxCode": return "母线插接箱编码";
                case "Substitutions": return "清单替代项";
                case "Fr": return "FR";
                case "Detail": return "配电信息";
                case "Seq": return "序号";
                case "HoseDiameter": return "软管直径";
                case "Next": return "上游编号";
                case "UpstreamAxis": return "上游轴位";
                case "DownstreamAxis": return "下游轴位";
                case "DeviceFloor": return "设备楼层";
                case "PanelFloor": return "盘柜楼层";
                case "FacilitySwitch": return "设施开关";
                case "MeasuredCableM": return "电缆实测长度（m）";
                case "PanelReserveMm": return "盘内/箱内预留（mm）";
                case "DeviceReserveMm": return "设备内预留（mm）";
                case "TotalCableM": return "电缆总长（m）";
                default: return field ?? "";
            }
        }

        /// <summary>电缆长度卡片：无数据隐藏；有数据展示总长对比与构成分解。</summary>
        private void ShowCableCard(CableLengthCard card)
        {
            if (card == null || card.Components.Count == 0)
            {
                CableCardPanel.Visibility = Visibility.Collapsed;
                return;
            }
            CableCardPanel.Visibility = Visibility.Visible;
            CableDeltaText.Text = card.Delta;
            CableDeltaText.SetResourceReference(
                System.Windows.Controls.TextBlock.ForegroundProperty,
                card.DeltaChanged
                    ? "UncadWarningFgBrush" : "UncadSuccessFgBrush");
            CableDeltaText.Visibility = card.Delta.Length == 0
                ? Visibility.Collapsed : Visibility.Visible;
            CableTotalText.Text = card.PreviousTotal.Length == 0
                ? "本次总长 " + card.NewTotal
                : "上次 " + card.PreviousTotal + "   →   本次 " + card.NewTotal;
            string refSuffix = !string.IsNullOrWhiteSpace(card.ReferenceCableMeters)
                ? "　｜　领线(表格) " + card.ReferenceCableMeters : "";
            CableComponentsText.Text = string.Join("　·　",
                card.Components.Where(component => !component.IsTotal)
                    .Select(component => component.Label + " " + component.Value))
                + "　=　总长 " + card.NewTotal + refSuffix;
            if (CableReferenceDiffText != null)
            {
                bool warn = card.ReferenceDiffExceeded
                    && !string.IsNullOrWhiteSpace(card.ReferenceDiffText);
                CableReferenceDiffText.Text = warn ? "⚠ " + card.ReferenceDiffText : "";
                CableReferenceDiffText.Visibility = warn ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        /// <summary>对比表行模型：Role 决定着色（removed/added/quantity/normal）。</summary>
        public sealed class CompareRow
        {
            public CompareRow(FillRowDiff diff, string quantity, string role)
            {
                Ordinal = diff.Order > 0
                    ? diff.Order.ToString(CultureInfo.InvariantCulture) : "—";
                Name = string.IsNullOrWhiteSpace(diff.Name) ? "—" : diff.Name;
                Unit = string.IsNullOrWhiteSpace(diff.Unit) ? "—" : diff.Unit;
                Quantity = string.IsNullOrWhiteSpace(quantity) ? "—" : quantity;
                Code = string.IsNullOrWhiteSpace(diff.Code) ? "—" : diff.Code;
                Role = role;
            }

            public string Ordinal { get; }
            public string Name { get; }
            public string Unit { get; }
            public string Quantity { get; }
            public string Code { get; }
            public string Role { get; }
        }

        public sealed class FieldChangeRow
        {
            public FieldChangeRow(string field, string before, string after)
            {
                Field = field ?? "";
                Before = before ?? "";
                After = after ?? "";
            }

            public string Field { get; }
            public string Before { get; }
            public string After { get; }
        }
    }
}
