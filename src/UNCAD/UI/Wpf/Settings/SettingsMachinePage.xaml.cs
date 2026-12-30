using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using UNCAD.Core.Excel;
using UNCAD.Core.QuickLine;
using UNCAD.Infra;

namespace UNCAD.UI
{
    /// <summary>
    /// 机台数据源由 SettingsWindow 管理。定位表只显式导入到对应来源的本地库，
    /// 换来源时清空试查结果，后台导入始终使用点击时的来源和楼层。
    /// </summary>
    public partial class SettingsMachinePage : UserControl
    {
        private readonly UpstreamPositionStore _positions;
        private UpstreamPositionInfo _info;
        private bool _importing;
        private string Source => FillExcelPath.Text.Trim();

        public SettingsMachinePage() : this(UpstreamPositionStore.Default) { }

        internal SettingsMachinePage(UpstreamPositionStore positions)
        {
            _positions = positions;
            InitializeComponent();
            string[] choices = Enumerable.Range(1, 99).Select(n => n + "F").ToArray();
            UpperFloor.ItemsSource = LowerFloor.ItemsSource = choices;
            ImportPositions.Click += ChooseFile;
            RefreshPositions.Click += async (_, __) => await Import(_info?.PanelPath);
            TogglePositions.Click += (_, __) => Toggle();
            BundledFab.IsEnabled = FabReference.Available;
            if (!FabReference.Available) BundledFab.Content = "本安装包未包含 FAB 定位库";
            BundledFab.Checked += (_, __) => UpdateStatus();
            BundledFab.Unchecked += (_, __) => UpdateStatus();
            FillExcelPath.TextChanged += (_, __) => UpdateStatus();
            TrialId.TextChanged += (_, __) => TrialResult.Visibility = Visibility.Collapsed;
            TrialId.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                TryFind();
            };
            FindPosition.Click += (_, __) => TryFind();
            UpdateStatus();
        }

        private void UpdateStatus()
        {
            TrialResult.Visibility = Visibility.Collapsed;
            PositionError.IsOpen = false;
            _info = null;
            try { _info = _positions.Status(Source); }
            catch (Exception ex) { ShowFailure("读取定位信息失败，请重新导入。", ex); }
            UpperFloor.SelectedIndex = (_info?.Upper ?? 2) - 1;
            LowerFloor.SelectedIndex = (_info?.Lower ?? 1) - 1;
            TogglePositions.Content = _info?.Enabled == true ? "停用定位" : "启用定位";
            PositionStatus.Text = _info == null ? UseBundled
                ? $"内置 FAB · {FabReference.Panels} 个盘 · {FabReference.Buses} 条母线 · {FabReference.Ports} 个带号口位 · 2F / 1F"
                : "未导入 · U1U 沿用机台轴位"
                : (_info.Enabled ? "已启用" : "已停用") + " · " + _info.Panels + " 个盘 · "
                    + _info.Ports + " 个带号口位 · 上图 " + _info.Upper + "F / 下图 " + _info.Lower + "F";
            PositionHint.Text = _info == null
                ? UseBundled ? "可直接试查编号。选择机台数据源并导入定位表后，将优先使用导入数据。"
                    : Source.Length == 0 ? "请先在本页选择机台数据源。"
                    : "请先核对底图的楼层。FAB 示例上图为 2F，下图为 1F。"
                : _info.Refreshed + " · " + Path.GetFileName(_info.PanelPath) + " · 更改楼层后请重新导入。";
            PositionHint.ToolTip = _info?.PanelPath;
            SetBusy(_importing);
        }

        private bool UseBundled => FabReference.Available && BundledFab.IsChecked == true;

        private void SetBusy(bool busy)
        {
            _importing = busy;
            ImportPositions.IsEnabled = !busy && Source.Length > 0;
            RefreshPositions.IsEnabled = TogglePositions.IsEnabled = !busy && _info != null;
            UpperFloor.IsEnabled = LowerFloor.IsEnabled = !busy;
            ImportProgress.IsIndeterminate = busy;
            ImportProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            TrialPanel.Visibility = !busy && (_info?.Enabled ?? UseBundled)
                ? Visibility.Visible : Visibility.Collapsed;
            if (busy)
            {
                TrialResult.Visibility = Visibility.Collapsed;
                PositionStatus.Text = "正在核对两份定位表…";
                PositionHint.Text = "导入完成前，U1U 仍使用上一次有效的定位数据。";
            }
        }

        private async void ChooseFile(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "定位表|*I-Line盘位索引.xlsx;*母线插接口分层台账.xlsx",
                Title = "选择盘位索引或分层台账，将一起导入同目录的两份表",
                CheckFileExists = true
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Import(dialog.FileName);
        }

        internal async Task Import(string path)
        {
            string source = Source;
            if (_importing || source.Length == 0 || string.IsNullOrEmpty(path)) return;
            int upper = UpperFloor.SelectedIndex + 1, lower = LowerFloor.SelectedIndex + 1;
            SetBusy(true);
            PositionError.IsOpen = false;
            Exception failure = null;
            try
            {
                await Task.Run(() => _positions.Import(source, new UpstreamPositionFiles(path), upper, lower));
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                _importing = false;
                UpdateStatus();
            }
            if (failure != null)
            {
                if (Source == source)
                    ShowFailure("未替换原定位数据。请检查配套文件、楼层和表头。", failure);
                else Log.Warn("上游定位表导入失败：" + failure.Message);
            }
        }

        private void Toggle()
        {
            if (_info == null || _importing) return;
            try
            {
                _positions.SetEnabled(Source, !_info.Enabled);
                UpdateStatus();
            }
            catch (Exception ex) { ShowFailure("定位启用状态更新失败。", ex); }
        }

        private void TryFind()
        {
            try
            {
                using var session = _positions.Open(Source, UseBundled);
                TrialResult.Text = session?.Info?.Enabled == true
                    ? UpstreamLocation.Query(TrialId.Text, session.Find)
                    : "请先启用定位。";
                TrialResult.Visibility = Visibility.Visible;
            }
            catch (Exception ex) { ShowFailure("试查失败。", ex); }
        }

        private void ShowFailure(string message, Exception error)
        {
            PositionError.Message = message + " " + error.Message;
            PositionError.IsOpen = true;
        }
    }
}
