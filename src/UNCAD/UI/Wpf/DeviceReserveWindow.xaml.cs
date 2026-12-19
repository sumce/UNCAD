using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    /// <summary>批量 U1U 的一个待核对图框，包括已有零预留记录的图框。</summary>
    public sealed class DeviceReserveRow : INotifyPropertyChanged
    {
        public DeviceReserveRow(string machineId, string deviceName)
            : this(machineId, deviceName, null, "")
        {
        }

        /// <summary>
        /// D-052-B：可带预填值与来源标注（复制图框用源框 CABLE_INFO 解析值预填，
        /// Note 显示“复制源预填，请核对”）。用户仍可改——预填只是免除“明明图上
        /// 有预留却让从 0 填起”的困扰，不构成静默继承。
        /// </summary>
        public DeviceReserveRow(string machineId, string deviceName,
            string prefillReserveMm, string note)
        {
            MachineId = machineId ?? "";
            DeviceName = deviceName ?? "";
            Note = note ?? "";
            _reserveMm = string.IsNullOrWhiteSpace(prefillReserveMm) ? "0"
                : prefillReserveMm.Trim();
        }

        public string MachineId { get; }

        public string DeviceName { get; }

        /// <summary>同一机台的同名回路用上游编号区分。</summary>
        public string Upstream { get; set; } = "";

        /// <summary>来源标注（如“复制源预填，请核对”）；空 = 常规新框。</summary>
        public string Note { get; }

        /// <summary>显示序号（1 起，按构造顺序）。</summary>
        public int Index { get; set; }

        /// <summary>界面上的毫米输入；确认时由窗体验证并解析。</summary>
        public string ReserveMm
        {
            get { return _reserveMm; }
            set
            {
                _reserveMm = value ?? "";
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsZero));
            }
        }

        public bool IsZero => DeviceReserveMinimum.TryParseReserve(ReserveMm) == 0d;

        private string _reserveMm;

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// 批量 U1U：逐图框核对设备内预留（毫米）。不同设备的预留通常
    /// 不同，因此一行一框；顶部“统一值”只是快捷填充，确认仍按行取值。
    /// 列出未填、预留为 0 或待核对复制源建议值的图框。
    /// 3.0 WPF 版（D-038，P3 事务确认模式）；权威校验在“确定”按钮里。
    /// </summary>
    public sealed partial class DeviceReserveWindow : FluentWindow
    {
        /// <summary>与现场一致的上限：设备内预留最大 100000 毫米。</summary>
        internal const double MaxReserveMillimeters = 100000d;

        /// <summary>用户点了“确定”为 true；关闭/取消/Esc 一律 false。</summary>
        public bool Confirmed { get; private set; }

        public string Heading => "请核对 " + _rows.Count + " 个图框的设备内预留。"
            + "现场要求最少 "
            + TextFormatter.FormatNum(DeviceReserveMinimum.Millimeters) + "mm。";

        private readonly List<DeviceReserveRow> _rows;
        private bool _applyingUniformValue;

        public DeviceReserveWindow(IReadOnlyList<DeviceReserveRow> rows)
        {
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            _rows = rows.ToList();
            for (int i = 0; i < _rows.Count; i++) _rows[i].Index = i + 1;
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            DataContext = this;
            ReserveGrid.ItemsSource = _rows;
            foreach (DeviceReserveRow row in _rows)
                row.PropertyChanged += OnRowPropertyChanged;
            UpdateMinReserveWarning();
            Loaded += (sender, args) => UniformBox.Focus();
        }

        private void OnRowPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (!_applyingUniformValue && e.PropertyName == nameof(DeviceReserveRow.ReserveMm))
                UpdateMinReserveWarning();
        }

        /// <summary>
        /// 2026-12-08 用户口径：设备内预留最少 100mm。留空按 0；低于最少值的行
        /// 在窗口里黄字点名，不阻止确认（最终值仍按用户输入写入）。
        /// </summary>
        private void UpdateMinReserveWarning()
        {
            if (MinReserveBar == null) return;
            string reminder = DeviceReserveMinimum.BuildBatchReminder(_rows.Select(row => row.ReserveMm));
            MinReserveBar.Message = reminder;
            MinReserveBar.IsOpen = reminder.Length > 0;
        }

        /// <summary>第 index 行（与构造顺序一致）确认后的设备内预留（毫米）。</summary>
        public double ReserveMillimeters(int index)
        {
            return Math.Max(0d, Math.Min(MaxReserveMillimeters,
                ParseReserve((_rows[index].ReserveMm ?? "").Trim())));
        }

        internal static string ReserveError(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (!(double.TryParse(text, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double value)
                || double.TryParse(text, NumberStyles.Float,
                    CultureInfo.CurrentCulture, out value))
                || value < 0d || value > MaxReserveMillimeters)
                return "必须是 0~100000 的毫米数。";
            return null;
        }

        private static double ParseReserve(string text)
        {
            if (text.Length == 0) return 0d;
            if (double.TryParse(text, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double value)
                || double.TryParse(text, NumberStyles.Float,
                    CultureInfo.CurrentCulture, out value))
                return value;
            return 0d;
        }

        private void OnUniformKeyDown(object sender, KeyEventArgs e)
        {
            // 统一值框里按回车 = 应用到全部，而不是直接确认整窗。
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                ApplyAll();
            }
        }

        private void OnApplyAll(object sender, RoutedEventArgs e) => ApplyAll();

        private void ApplyAll()
        {
            string text = (UniformBox.Text ?? "").Trim();
            string error = ReserveError(text);
            if (error != null)
            {
                ShowError("统一值" + error);
                UniformBox.Focus();
                UniformBox.SelectAll();
                return;
            }
            string formatted = TextFormatter.FormatNum(ParseReserve(text));
            // 大批量零预留图框统一填写时只需在最后汇总一次。
            _applyingUniformValue = true;
            try
            {
                foreach (DeviceReserveRow row in _rows) row.ReserveMm = formatted;
            }
            finally
            {
                _applyingUniformValue = false;
                UpdateMinReserveWarning();
            }
            HideError();
        }

        private void OnConfirm(object sender, RoutedEventArgs e)
        {
            // 权威校验在这里按每行最终值执行（绑定是 PropertyChanged 即时回写，
            // 无悬挂编辑问题）；任一行非法就提示并留在窗口，绝不带着坏值关闭。
            for (int i = 0; i < _rows.Count; i++)
            {
                string text = (_rows[i].ReserveMm ?? "").Trim();
                string error = ReserveError(text);
                if (error != null)
                {
                    ShowError("第 " + (i + 1) + " 行（机台 " + _rows[i].MachineId
                        + "）" + error);
                    // 单元格级选区：直接选中出问题的那个输入格。
                    // 3.2.0.6（审计修复）：按表头找列，不再硬编码索引 3——
                    // XAML 列序一变就会选错格子。
                    System.Windows.Controls.DataGridColumn reserveColumn = null;
                    foreach (var column in ReserveGrid.Columns)
                        if ((column.Header as string ?? "").IndexOf("预留",
                                System.StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            reserveColumn = column;
                            break;
                        }
                    if (reserveColumn != null)
                    {
                        ReserveGrid.SelectedCells.Clear();
                        ReserveGrid.SelectedCells.Add(new System.Windows.Controls
                            .DataGridCellInfo(_rows[i], reserveColumn));
                        ReserveGrid.Focus();
                    }
                    return;
                }
            }
            HideError();
            Confirmed = true;
            Close();
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            Confirmed = false;
            Close();
        }

        private void ShowError(string message)
        {
            ErrorBar.Message = message;
            ErrorBar.IsOpen = true;
        }

        private void HideError() => ErrorBar.IsOpen = false;
    }
}
