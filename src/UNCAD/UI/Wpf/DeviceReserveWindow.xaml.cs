using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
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
        /// <summary>用户点了“确定”为 true；关闭/取消/Esc 一律 false。</summary>
        public bool Confirmed { get; private set; }

        public string Heading => "请核对 " + _rows.Count + " 个图框的设备内预留。"
            + "现场要求最少 "
            + TextFormatter.FormatNum(DeviceReserveMinimum.Millimeters) + "mm。";

        private readonly List<DeviceReserveRow> _rows;
        private readonly Dictionary<DeviceReserveRow, string> _undo =
            new Dictionary<DeviceReserveRow, string>();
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
            UiShell.ObserveCompact(this, compact => ReserveGrid.RowHeight = compact ? 30 : 34);
            foreach (DeviceReserveRow row in _rows)
                row.PropertyChanged += OnRowPropertyChanged;
            UpdateMinReserveWarning();
            Loaded += (sender, args) => UniformBox.Focus();
        }

        private void OnRowPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_applyingUniformValue || e.PropertyName != nameof(DeviceReserveRow.ReserveMm))
                return;
            // 批填后单独修改过的行属于新的操作，撤销不能把它们改回去。
            _undo.Remove((DeviceReserveRow)sender);
            HideError();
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
            MinReserveBar.IsOpen = reminder.Length > 0 && !ErrorBar.IsOpen;
            UpdateScope();
        }

        /// <summary>第 index 行（与构造顺序一致）确认后的设备内预留（毫米）。</summary>
        public double ReserveMillimeters(int index)
            => DeviceReserveMinimum.TryParseReserve(_rows[index].ReserveMm)
               ?? throw new InvalidOperationException("设备内预留尚未通过校验。");

        internal static string ReserveError(string text)
            => DeviceReserveMinimum.TryParseReserve(text).HasValue
                ? null : "必须是 0~100000 的毫米数。";

        private void OnUniformChanged(object sender, TextChangedEventArgs e)
        {
            if (ScopeHint == null) return;
            HideError();
            UpdateScope();
        }

        private void UpdateScope()
        {
            int zero = _rows.Count(row => row.IsZero);
            ApplyZeroButton.Content = "只填零值 " + zero + " 框";
            ApplyZeroButton.IsEnabled = zero > 0;
            ApplyAllButton.Content = "应用到全部 " + _rows.Count + " 框";
            UndoButton.IsEnabled = _undo.Count > 0;
            ScopeHint.Text = !string.IsNullOrWhiteSpace(UniformBox.Text)
                && DeviceReserveMinimum.TryParseReserve(UniformBox.Text) == 0d
                ? "应用到全部将把 " + (_rows.Count - zero) + " 框现有输入改为 0。"
                : "单行留空按 0，统一值留空不覆盖。低于 100mm 仍可确认。";
        }

        private void OnUniformKeyDown(object sender, KeyEventArgs e)
        {
            // 统一值框里按回车 = 应用到全部，而不是直接确认整窗。
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                ApplyUniform(false);
            }
        }

        private void OnApplyAll(object sender, RoutedEventArgs e) => ApplyUniform(false);
        private void OnApplyZero(object sender, RoutedEventArgs e) => ApplyUniform(true);

        private void ApplyUniform(bool zeroOnly)
        {
            string text = (UniformBox.Text ?? "").Trim();
            if (text.Length == 0 || !(DeviceReserveMinimum.TryParseReserve(text) is double parsed))
            {
                ShowError(text.Length == 0 ? "请输入统一值。清零请明确输入 0。"
                    : "统一值" + ReserveError(text));
                UniformBox.Focus();
                UniformBox.SelectAll();
                return;
            }
            string formatted = TextFormatter.FormatNum(parsed);
            var changed = _rows.Where(row => (!zeroOnly || row.IsZero)
                && row.ReserveMm != formatted).ToList();
            HideError();
            if (changed.Count == 0) return;
            _undo.Clear();
            foreach (DeviceReserveRow row in changed) _undo[row] = row.ReserveMm;
            ApplyChanges(() =>
            {
                foreach (DeviceReserveRow row in changed) row.ReserveMm = formatted;
            });
        }

        private void OnUndo(object sender, RoutedEventArgs e)
        {
            ApplyChanges(() =>
            {
                foreach (var pair in _undo) pair.Key.ReserveMm = pair.Value;
                _undo.Clear();
            });
        }

        private void ApplyChanges(Action apply)
        {
            _applyingUniformValue = true;
            try { apply(); }
            finally
            {
                _applyingUniformValue = false;
                HideError();
                UpdateMinReserveWarning();
            }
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
                    DeviceReserveRow row = _rows[i];
                    ShowError($"第 {row.Index} 行 · 机台 {row.MachineId} · 回路 {row.DeviceName}"
                        + $" · 上游 {row.Upstream}，设备内预留" + error);
                    FocusInvalidCell(row);
                    return;
                }
            }
            HideError();
            Confirmed = true;
            Close();
        }

        private void FocusInvalidCell(DeviceReserveRow row)
        {
            var cell = new DataGridCellInfo(row, ReserveColumn);
            ReserveGrid.SelectedCells.Clear();
            ReserveGrid.CurrentCell = cell;
            ReserveGrid.SelectedCells.Add(cell);
            ReserveGrid.ScrollIntoView(row, ReserveColumn);
            // 先等待虚拟化表格生成目标行和错误横幅完成布局。
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!IsVisible || !ErrorBar.IsOpen || !ReserveGrid.CurrentCell.Equals(cell)) return;
                ReserveGrid.ScrollIntoView(row, ReserveColumn);
                ReserveGrid.UpdateLayout();
                ReserveGrid.Focus();
                ReserveGrid.BeginEdit();
                if (ReserveColumn.GetCellContent(row) is System.Windows.Controls.TextBox editor)
                {
                    editor.Focus();
                    editor.SelectAll();
                }
            }));
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            Confirmed = false;
            Close();
        }

        private void ShowError(string message)
        {
            ErrorBar.Message = message;
            MinReserveBar.IsOpen = false;
            ErrorBar.IsOpen = true;
        }

        private void HideError()
        {
            ErrorBar.IsOpen = false;
            MinReserveBar.IsOpen = !string.IsNullOrEmpty(MinReserveBar.Message);
        }
    }
}
