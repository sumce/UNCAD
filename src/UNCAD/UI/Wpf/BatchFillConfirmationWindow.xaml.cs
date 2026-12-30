using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    /// <summary>One row shown before a multi-frame U1U update is committed.</summary>
    public sealed class BatchFillConfirmationRow
    {
        public BatchFillConfirmationRow(string frameHandle, string machineId,
            string deviceName, string deviceState, int rowCount,
            string connectivityText = null, string upstreamId = null,
            string facilitySwitch = null, string referenceCableMeters = null,
            string cableLengthDiffText = null, bool cableLengthDiffExceeded = false,
            string originalDeviceBlockName = null, int rowsToClear = 0,
            string boqPlan = null, string reserveMm = null)
        {
            FrameHandle = frameHandle ?? "";
            MachineId = machineId ?? "";
            DeviceName = deviceName ?? "";
            DeviceState = deviceState ?? "";
            RowCount = rowCount;
            RowsToClear = rowCount == 0 ? Math.Max(0, rowsToClear) : 0;
            BoqPlan = boqPlan ?? "";
            ReserveMm = reserveMm;
            ConnectivityText = string.IsNullOrWhiteSpace(connectivityText)
                ? "—" : connectivityText;
            UpstreamId = upstreamId ?? "";
            FacilitySwitch = facilitySwitch ?? "";
            ReferenceCableMeters = (referenceCableMeters ?? "").Trim();
            CableLengthDiffText = (cableLengthDiffText ?? "").Trim();
            CableLengthDiffExceeded = cableLengthDiffExceeded;
            OriginalDeviceBlockName = (originalDeviceBlockName ?? "").Trim();
        }

        public string FrameHandle { get; }
        public string MachineId { get; }
        public string DeviceName { get; }
        public string DeviceState { get; }
        public int RowCount { get; }
        public int RowsToClear { get; }
        public bool ClearsExisting => RowsToClear > 0;
        public string RowsDisplay => ClearsExisting ? $"清空 {RowsToClear} 行" : RowCount.ToString();
        public string BoqPlan { get; }
        public string ReserveMm { get; }
        public string Impact => RowsDisplay + (ClearsExisting ? "" : " 项")
            + (ReserveMm != null ? " · 设备预留 " + ReserveMm + "mm" : "")
            + (BoqPlan.Length > 0 ? " · " + BoqPlan : "");
        /// <summary>3.3.0（D-054 特性②）：连通性列文案（✔ N 段一条链 / ⚠ 孤立段…）。</summary>
        public string ConnectivityText { get; }
        /// <summary>D-056：上游编号（同名回路区分）。</summary>
        public string UpstreamId { get; }
        /// <summary>D-056：厂务开关。</summary>
        public string FacilitySwitch { get; }
        /// <summary>来自 Excel 表格的 U_电缆长度（领线长度，仅供对照）。</summary>
        public string ReferenceCableMeters { get; }
        public string ReferenceCableDisplay
            => ReferenceCableMeters.Length > 0 ? ReferenceCableMeters : "—";
        public bool CableLengthDiffExceeded { get; }
        public string CableLengthDiffText { get; }
        public string CableLengthDiffDisplay
            => CableLengthDiffExceeded && CableLengthDiffText.Length > 0
                ? CableLengthDiffText : "—";
        public string OriginalDeviceBlockName { get; }
        public bool WillUpdateDeviceBlockName
            => OriginalDeviceBlockName.Length > 0 && DeviceName.Length > 0
                && !string.Equals(OriginalDeviceBlockName, DeviceName, StringComparison.Ordinal);
        public string DeviceNameTooltip
            => WillUpdateDeviceBlockName
                ? DeviceName + "（设备块当前为“" + OriginalDeviceBlockName + "”，更新时将自动同步）"
                : DeviceName;
    }

    /// <summary>
    /// 批量 U1U 写入前的整批确认窗（3.0 WPF 版，D-038 首个迁移窗体）。
    /// 模式 P2 工作台：上下文条 + 表格 + 底部操作条（docs/UI-3.0-DESIGN.md）。
    /// 「连通性」列仅供核对。选中行通过 RouteSelectionChanged 通知
    /// Web 3D 更新当前图框，浏览器可以独立浏览其他行。
    /// 底部可显示图层矫正报告（特性①）。
    /// </summary>
    public sealed partial class BatchFillConfirmationWindow : FluentWindow
    {
        /// <summary>用户点了“确认更新”为 true；关闭/取消/Esc 一律 false。</summary>
        public bool Confirmed { get; private set; }
        internal bool AvoidAnnotations => AvoidRouteLabels.IsChecked == true;

        public string Heading => "将按图框边界批量更新 " + _rowCount + " 个已填图框";
        public string Footer => _rowCount + " 个图框 · 图纸写入失败整批回滚，BOQ 输出失败不回退图纸";

        private readonly int _rowCount;
        private readonly IReadOnlyList<BatchFillConfirmationRow> _rows;
        private readonly List<BatchFillConfirmationRow> _clearing;
        internal event Action RouteSelectionChanged;
        internal BatchFillConfirmationRow SelectedFrame => BatchGrid.SelectedItem as BatchFillConfirmationRow;

        public BatchFillConfirmationWindow(IReadOnlyList<BatchFillConfirmationRow> rows,
            string layerCorrectionText = null)
        {
            _rows = rows ?? Array.Empty<BatchFillConfirmationRow>();
            _rowCount = _rows.Count;
            _clearing = _rows.Where(row => row.ClearsExisting).ToList();
            InitializeComponent();
            ReviewStatus.Bind(ConfirmButton, BuildReviewSummary);
            UiShell.ApplyFluentTheme(this);
            Width = Math.Min(Width, Math.Max(960.0,
                SystemParameters.WorkArea.Width - 32.0));
            Height = Math.Min(Height, Math.Max(600.0,
                SystemParameters.WorkArea.Height - 32.0));
            DataContext = this;
            BatchGrid.ItemsSource = _rows;
            if (_clearing.Count > 0)
            {
                ClearStrip.Visibility = Visibility.Visible;
                ClearSummary.Text = $"将清空 {_clearing.Count} 个图框的旧清单，共 {_clearing.Sum(row => row.RowsToClear)} 行";
                ConfirmButton.IsDefault = false;
                ConfirmButton.IsEnabled = false;
                CancelButton.IsDefault = true;
                ConfirmButton.Content = $"确认更新全部 {_rowCount} 框";
                BatchGrid.SelectedItem = _clearing[0];
            }
            // 有清空风险时优先选中受影响的图框。
            if (_rowCount > 0 && BatchGrid.SelectedIndex < 0) BatchGrid.SelectedIndex = 0;
            if (!string.IsNullOrWhiteSpace(layerCorrectionText))
            {
                LayerGovernorText.Text = layerCorrectionText;
                LayerGovernorText.Visibility = Visibility.Visible;
            }
            UpdateNavigation();
        }

        internal string BuildReviewSummary()
            => string.Join(Environment.NewLine, _rows.Select(row =>
                $"机台 {row.MachineId} · 回路 {row.DeviceName} · 上游 {row.UpstreamId} · 图框 {row.FrameHandle} · 清单 {row.Impact}"));

        private bool? _denseColumns;

        // 按表格自身宽度调整列。隐藏列仍可在选中行详情中核对。
        private void OnBatchGridSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!e.WidthChanged || e.NewSize.Width <= 0) return;
            double width = e.NewSize.Width;
            DeviceColumn.Visibility = width >= 1020 ? Visibility.Visible : Visibility.Collapsed;
            SwitchColumn.Visibility = width >= 910 ? Visibility.Visible : Visibility.Collapsed;
            ReferenceColumn.Visibility = width >= 770 ? Visibility.Visible : Visibility.Collapsed;
            DeviationColumn.Visibility = width >= 650 ? Visibility.Visible : Visibility.Collapsed;
            double optional = new[] { DeviceColumn, SwitchColumn, ReferenceColumn, DeviationColumn }
                .Where(c => c.Visibility == Visibility.Visible).Sum(c => c.Width.Value);
            bool dense = width - optional < 676;
            if (_denseColumns == dense) return;
            _denseColumns = dense;
            HandleColumn.Width = new DataGridLength(dense ? 58 : 72);
            MachineColumn.Width = new DataGridLength(dense ? 74 : 100);
            UpstreamColumn.Width = new DataGridLength(dense ? 84 : 130);
            ItemsColumn.Width = new DataGridLength(dense ? 86 : 100);
            ConnectionColumn.Width = new DataGridLength(dense ? 88 : 140);
        }

        private void OnClearFilter(object sender, RoutedEventArgs e)
        {
            bool filtered = ClearOnlyToggle.IsChecked == true;
            BatchGrid.ItemsSource = filtered ? _clearing : _rows;
            ClearOnlyToggle.Content = filtered ? "显示全部图框" : "只看将清空的框";
            BatchGrid.SelectedIndex = 0;
            UpdateNavigation();
        }

        private void OnClearAcknowledged(object sender, RoutedEventArgs e)
        {
            ConfirmButton.IsEnabled = ClearAcknowledged.IsChecked == true && !ReviewStatus.RequiresRebuild;
            CancelButton.IsDefault = !ConfirmButton.IsEnabled;
        }

        private void OnGridSelectionChanged(object sender,
            SelectionChangedEventArgs e)
        {
            UpdateNavigation();
            RouteSelectionChanged?.Invoke();
            // D-056：详情条同步选中行的关键差异字段（同名回路一眼可辨）。
            if (BatchGrid.SelectedItem == null) DetailText.Text = "";
            if (BatchGrid.SelectedItem is BatchFillConfirmationRow row)
                DetailText.Text = "机台 " + row.MachineId + " · 回路(表格) " + row.DeviceName
                    + (row.WillUpdateDeviceBlockName
                        ? "（原设备块 " + row.OriginalDeviceBlockName + " 将自动更新）" : "")
                    + " · 上游编号 " + (row.UpstreamId.Length > 0 ? row.UpstreamId : "—")
                    + (row.DeviceState.Length > 0 ? " · 设备状态 " + row.DeviceState : "")
                    + " · 厂务开关 " + (row.FacilitySwitch.Length > 0 ? row.FacilitySwitch : "—")
                    + (row.ReferenceCableMeters.Length > 0
                        ? " · 领线 " + row.ReferenceCableMeters + " m" : "")
                    + (row.CableLengthDiffExceeded ? " · 领线偏差 " + row.CableLengthDiffDisplay : "")
                    + " · 图框 " + row.FrameHandle + " · 清单 " + row.Impact;
        }

        private void OnNavigate(object sender, RoutedEventArgs e)
        {
            int next = BatchGrid.SelectedIndex + (sender == NextFrame ? 1 : -1);
            if (next < 0 || next >= BatchGrid.Items.Count) return;
            BatchGrid.SelectedIndex = next;
            BatchGrid.ScrollIntoView(BatchGrid.SelectedItem);
        }

        private void UpdateNavigation()
        {
            int index = BatchGrid.SelectedIndex;
            int count = BatchGrid.Items.Count;
            FrameIndex.Text = (index + 1) + " / " + count;
            PreviousFrame.IsEnabled = index > 0;
            NextFrame.IsEnabled = index + 1 < count;
        }

        private void OnDetailToggle(object sender, RoutedEventArgs e)
        {
            bool expanded = DetailText.Visibility != Visibility.Visible;
            DetailText.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            DetailToggle.Content = expanded ? "详情 ▴" : "详情 ▾";
        }

        private void OnConfirm(object sender, RoutedEventArgs e)
        {
            if (!ReviewStatus.CanSubmit()) return;
            if (_clearing.Count > 0 && ClearAcknowledged.IsChecked != true) return;
            Confirmed = true;
            Close();
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            Confirmed = false;
            Close();
        }
    }
}
