using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using UNCAD.Core.QuickLine;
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
            string originalDeviceBlockName = null)
        {
            FrameHandle = frameHandle ?? "";
            MachineId = machineId ?? "";
            DeviceName = deviceName ?? "";
            DeviceState = deviceState ?? "";
            RowCount = rowCount;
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
    /// 3.3.0（D-054）：加「连通性」列（报告级，不拦截）；选中行左侧 3D 路由
    /// 预览切换到该图框场景（previewsByFrameHandle 由批量链路预建后传入）；
    /// 底部可显示图层矫正报告（特性①）。
    /// </summary>
    public sealed partial class BatchFillConfirmationWindow : FluentWindow
    {
        /// <summary>3.3.1（D-054 Amendment）：对半分列的最小宽度保护（窗口
        /// MinWidth=900 的约 30%——GridSplitter 拖不穿，两侧内容始终可用）。</summary>
        internal const double PreviewMinimumPixels = 420.0;

        /// <summary>用户点了“确认更新”为 true；关闭/取消/Esc 一律 false。</summary>
        public bool Confirmed { get; private set; }

        public string Heading => "将按图框边界批量更新 " + _rowCount + " 个已填图框";
        public string Footer => _rowCount + " 个图框 · 一个事务提交 · 任一失败整批回滚";

        private readonly int _rowCount;
        private readonly Dictionary<string, QuickLineOrbitPreviewModel> _previews;

        public BatchFillConfirmationWindow(IReadOnlyList<BatchFillConfirmationRow> rows,
            IReadOnlyDictionary<string, QuickLineOrbitPreviewModel> previewsByFrameHandle = null,
            string layerCorrectionText = null)
        {
            _rowCount = rows?.Count ?? 0;
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            // 3.8.0.5：默认 1440×820，但不超过屏幕工作区。
            Width = Math.Min(Width, Math.Max(960.0,
                SystemParameters.WorkArea.Width - 32.0));
            Height = Math.Min(Height, Math.Max(600.0,
                SystemParameters.WorkArea.Height - 32.0));
            DataContext = this;
            BatchGrid.ItemsSource = rows;
            _previews = new Dictionary<string, QuickLineOrbitPreviewModel>(
                StringComparer.OrdinalIgnoreCase);
            if (previewsByFrameHandle != null)
            {
                foreach (KeyValuePair<string, QuickLineOrbitPreviewModel> pair
                    in previewsByFrameHandle)
                    if (pair.Key != null && !_previews.ContainsKey(pair.Key))
                        _previews[pair.Key] = pair.Value;
            }
            if (_previews.Count > 0)
            {
                // 3.3.1（D-054 Amendment）：预览与清单对半分——两个 Star 列 +
                // GridSplitter 可拖（最小宽度保护），不再固定 320px 窄条。
                PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
                PreviewColumn.MinWidth = PreviewMinimumPixels;
                PreviewHost.Visibility = Visibility.Visible;
                PreviewSplitter.Visibility = Visibility.Visible;
                // 默认选中第一行：预览开窗即有内容，点行切换。
                if (_rowCount > 0) BatchGrid.SelectedIndex = 0;
                ShowPreviewForSelectedRow();
            }
            if (!string.IsNullOrWhiteSpace(layerCorrectionText))
            {
                LayerGovernorText.Text = layerCorrectionText;
                LayerGovernorText.Visibility = Visibility.Visible;
            }
        }

        /// <summary>当前预览展示的场景模型（测试断言用；无预览为 null）。</summary>
        internal QuickLineOrbitPreviewModel CurrentPreview => OrbitPreview.Model;

        private void OnGridSelectionChanged(object sender,
            SelectionChangedEventArgs e)
        {
            ShowPreviewForSelectedRow();
            // D-056：详情条同步选中行的关键差异字段（同名回路一眼可辨）。
            if (BatchGrid.SelectedItem is BatchFillConfirmationRow row)
                DetailText.Text = "机台 " + row.MachineId + " · 回路(表格) " + row.DeviceName
                    + (row.WillUpdateDeviceBlockName
                        ? "（原设备块 " + row.OriginalDeviceBlockName + " 将自动更新）" : "")
                    + " · 上游编号 " + (row.UpstreamId.Length > 0 ? row.UpstreamId : "—")
                    + " · 厂务开关 " + (row.FacilitySwitch.Length > 0 ? row.FacilitySwitch : "—")
                    + (row.ReferenceCableMeters.Length > 0
                        ? " · 领线 " + row.ReferenceCableMeters + " m"
                            + (row.CableLengthDiffExceeded ? " (" + row.CableLengthDiffText + ")" : "")
                        : "")
                    + " · 图框 " + row.FrameHandle + " · 清单项 " + row.RowCount;
        }

        private void OnDetailToggle(object sender, RoutedEventArgs e)
        {
            bool expanded = DetailText.Visibility != Visibility.Visible;
            DetailText.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            DetailToggle.Content = expanded ? "详情 ▴" : "详情 ▾";
        }

        /// <summary>选中行 → 该图框的预建场景；没有场景的行显示占位提示。</summary>
        private void ShowPreviewForSelectedRow()
        {
            if (PreviewHost.Visibility != Visibility.Visible) return;
            string handle = (BatchGrid.SelectedItem as BatchFillConfirmationRow)
                ?.FrameHandle;
            _previews.TryGetValue(handle ?? "", out QuickLineOrbitPreviewModel model);
            OrbitPreview.SetModel(model);
        }

        private void OnConfirm(object sender, RoutedEventArgs e)
        {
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
