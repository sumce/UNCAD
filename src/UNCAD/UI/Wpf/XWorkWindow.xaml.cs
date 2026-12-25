using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using UNCAD.Core.Work;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    internal enum WorkAction { Pick, Refresh, Locate, Back, Select, Update, Dwg, Pdf }

    /// <summary>只操作传入的单机台勾选和可视状态。原生文档、台账与命令调用均由宿主会话负责。</summary>
    internal partial class XWorkWindow : FluentWindow
    {
        private string _block = "", _notice = "", _scan = "";
        private bool _busy, _active = true, _canRestore, _setting, _compact;
        private bool _returnToList;
        private WorkAction? _confirm;
        internal event Action<WorkAction, WorkMachine, string> Requested;
        internal WorkMachine Current => MachineBox.SelectedItem as WorkMachine;
        private WorkRow FocusRow => FrameGrid.SelectedItem as WorkRow;

        internal static XWorkWindow Create() => new XWorkWindow();

        private XWorkWindow()
        {
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            SizeChanged += (_, e) => SetCompact(e.NewSize.Height < 560);
        }

        private void SetCompact(bool compact)
        {
            if (_compact == compact) return;
            _compact = compact;
            Header.Margin = compact ? new Thickness(12, 1, 12, 4) : new Thickness(14, 6, 14, 8);
            Summary.Margin = compact ? new Thickness(0, 4, 0, 3) : new Thickness(0, 12, 0, 8);
            DetailPanel.Margin = compact ? new Thickness(12, 4, 12, 4) : new Thickness(14, 7, 14, 8);
            Footer.Padding = compact ? new Thickness(12, 4, 12, 5) : new Thickness(14, 9, 14, 12);
            Feedback.Margin = new Thickness(0, 0, 0, compact ? 3 : 8);
            FrameGrid.RowHeight = compact ? 29 : 32;
            FrameGrid.ColumnHeaderHeight = compact ? 29 : double.NaN;
            Counts.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            Coverage.FontSize = compact ? 15 : 18;
            DetailScroll.MaxHeight = compact ? 48 : 95;
            Record.TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap;
            if (Current != null)
            {
                UpdateCounts();
                ShowDetail();
            }
        }

        private void UpdateCounts()
        {
            var m = Current;
            string coverage = !m.HasBaseline ? "回路未校验" : $"回路覆盖  {m.CoveredCount} / {m.ExpectedCount}";
            Coverage.Text = coverage + (_compact ? $"   ·   勾选 {m.SelectedCount} 张" : "");
            Counts.Text = $"当前空间 {m.FrameCount} 张  ·  已勾选 {m.SelectedCount} 张";
        }

        internal void Present(IReadOnlyList<WorkMachine> machines, string scan, string message = "")
        {
            string previous = Current?.MachineId;
            _scan = scan ?? "";
            _setting = true;
            MachineBox.ItemsSource = machines;
            MachineBox.SelectedItem = machines.FirstOrDefault(m => m.MachineId == previous) ?? machines.First();
            _setting = false;
            _block = "";
            Rebind(message);
        }

        internal void SetAvailability(string reason, bool active, bool canRestore)
        {
            _active = active;
            _canRestore = canRestore;
            _block = reason ?? "";
            if (_block.Length > 0) _confirm = null;
            EnableActions();
        }

        internal void SetBusy(bool value)
        {
            _busy = value;
            EnableActions();
            if (value || !_returnToList) return;
            _returnToList = false;
            if (IsVisible && FrameGrid.IsEnabled && WindowState != WindowState.Minimized)
                FocusManager.SetFocusedElement(this, FrameGrid);
        }

        // CAD 缩放时会拿走输入焦点。只在定位/返回后重新激活本窗，清单解锁时再恢复键盘焦点。
        internal bool PrepareNavigationReturn()
        {
            _returnToList = IsVisible && WindowState != WindowState.Minimized && _active && _block.Length == 0;
            return _returnToList;
        }

        internal void Report(string message)
        {
            _notice = message ?? "";
            EnableActions();
        }

        private void Rebind(string message, string selected = null)
        {
            var m = Current;
            if (m == null) return;
            _confirm = null;
            _notice = message ?? "";
            UpdateCounts();
            Guidance.Text = m.Guidance;
            Guidance.ToolTip = m.Guidance;
            AddButton.Content = $"补选 {m.CandidateCount} 张";
            FrameGrid.ItemsSource = m.Rows;
            var focus = selected == null ? null : m.Rows.FirstOrDefault(r => r.Handle == selected);
            focus ??= m.Rows.FirstOrDefault(r => r.State == WorkState.Candidate)
                ?? m.Rows.FirstOrDefault(r => r.State != WorkState.Selected) ?? m.Rows.First();
            FrameGrid.SelectedItem = focus;
            FrameGrid.ScrollIntoView(focus);
            ShowDetail();
        }

        private void OnMachine(object sender, SelectionChangedEventArgs e)
        {
            if (!_setting && Current != null) Rebind("");
        }

        private void ShowDetail()
        {
            WorkRow row = FocusRow;
            if (row == null) return;
            FocusTitle.Text = row.Circuit + (row.HasFrame ? "  ·  " + row.Handle : "");
            FocusTitle.ToolTip = FocusTitle.Text;
            string frame = row.Upstream.Length == 0 ? "未记录" : row.Upstream;
            string ledger = row.Ledger.Length == 0 ? "—" : row.Ledger;
            string comparison = (row.HasFrame ? "图框上游 " + frame + "  /  " : "") + "台账上游 " + ledger;
            string full = comparison + (row.Detail.Length == 0 ? "" : "  ·  " + row.Detail);
            Detail.Text = _compact && row.Detail.Length > 0 ? row.Detail : full;
            Detail.ToolTip = full;
            DetailScroll.ScrollToHome();
            Record.ToolTip = row.RecordText;
            Record.Text = row.RecordText;
            Record.Visibility = row.RecordText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            EnableActions();
        }

        private void EnableActions()
        {
            if (Current == null) return;
            bool live = !_busy && _active;
            bool valid = live && _block.Length == 0;
            bool hasPick = valid && Current.SelectedCount > 0;
            PickButton.IsEnabled = RefreshButton.IsEnabled = live;
            BackButton.IsEnabled = live && _canRestore;
            FrameGrid.IsEnabled = valid;
            MachineBox.IsEnabled = valid;
            AddButton.IsEnabled = valid && Current.CandidateCount > 0;
            NextButton.IsEnabled = valid && Current.ReviewCount > 0;
            LocateButton.IsEnabled = valid && FocusRow?.HasFrame == true;
            ResetButton.IsEnabled = valid && Current.Changed;
            Actions.IsEnabled = hasPick;
            Actions.Visibility = _confirm == null ? Visibility.Visible : Visibility.Collapsed;
            ConfirmBar.Visibility = _confirm == null ? Visibility.Collapsed : Visibility.Visible;
            ConfirmBar.IsEnabled = hasPick;
            Feedback.Text = _busy ? "正在处理，请留意 CAD 命令行…" : _block.Length > 0 ? _block :
                _confirm.HasValue ? $"{Current.MachineId} · 仅使用已勾选的 {Current.SelectedCount} 张图框。"
                    + (_confirm == WorkAction.Dwg ? "U1DWG 可能直接写入输出目录。" : "请核实所选回路及异常。") :
                _notice.Length > 0 ? _notice :
                _scan.Length > 0 ? _scan :
                $"操作范围  ·  {Current.MachineId}  ·  {Current.SelectedCount} 张图框";
            Feedback.ToolTip = Feedback.Text;
        }

        private void Toggle(WorkRow row)
        {
            if (row?.HasFrame != true || !FrameGrid.IsEnabled || !Current.Rows.Contains(row)) return;
            Current.Toggle(row.Handle);
            Rebind("", row.Handle);
        }

        private void OnToggle(object sender, RoutedEventArgs e) =>
            Toggle((sender as FrameworkElement)?.DataContext as WorkRow);

        private void OnAdd(object sender, RoutedEventArgs e)
        {
            int count = Current.CandidateCount;
            Current.AddCandidates();
            Rebind($"已补选 {count} 张，仅更改工作台勾选。可用「恢复初选」撤销。");
        }

        private void OnReset(object sender, RoutedEventArgs e)
        {
            Current.Restore();
            Rebind("已恢复该机台的初选图框。");
        }

        private void OnSelection(object sender, SelectionChangedEventArgs e)
        {
            if (!_setting) ShowDetail();
        }

        private void OnDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (FrameGrid.CurrentColumn == FrameGrid.Columns[0]) return;
            if (UiShell.TrySelectDoubleClickedRow(FrameGrid, e) && LocateButton.IsEnabled)
                Request(WorkAction.Locate);
        }

        private void OnGridKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space) Toggle(FocusRow);
            else if (e.Key == Key.Enter && LocateButton.IsEnabled) Request(WorkAction.Locate);
            else return;
            e.Handled = true;
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F5 && RefreshButton.IsEnabled) Request(WorkAction.Refresh);
            else if (e.Key == Key.F3 && NextButton.IsEnabled)
                NextIssue((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
            else if (e.Key == Key.Escape && !_busy)
            {
                if (_confirm.HasValue) OnCancel(this, e);
                else Close();
            }
            else return;
            e.Handled = true;
        }

        private void OnPick(object sender, RoutedEventArgs e) => Request(WorkAction.Pick);
        private void OnRefresh(object sender, RoutedEventArgs e) => Request(WorkAction.Refresh);
        private void OnLocate(object sender, RoutedEventArgs e) => Request(WorkAction.Locate);
        private void OnNext(object sender, RoutedEventArgs e) => NextIssue(1);

        private void NextIssue(int direction)
        {
            if (!NextButton.IsEnabled) return;
            var rows = Current.Rows;
            int index = FrameGrid.SelectedIndex;
            for (int i = 0; i < rows.Count; i++)
            {
                index = (index + direction + rows.Count) % rows.Count;
                if (!rows[index].NeedsReview) continue;
                FrameGrid.SelectedItem = rows[index];
                FrameGrid.ScrollIntoView(rows[index]);
                Request(WorkAction.Locate);
                return;
            }
        }

        private void OnBack(object sender, RoutedEventArgs e) => Request(WorkAction.Back);
        private void OnSelect(object sender, RoutedEventArgs e) => Request(WorkAction.Select);
        private void OnUpdate(object sender, RoutedEventArgs e) => Review(WorkAction.Update, "继续 U1U");
        private void OnDwg(object sender, RoutedEventArgs e) => Review(WorkAction.Dwg, "确认导出 DWG");
        private void OnPdf(object sender, RoutedEventArgs e) => Review(WorkAction.Pdf, "继续 PDF 出图");

        private void Review(WorkAction action, string label)
        {
            if (!Actions.IsEnabled) return;
            if (action != WorkAction.Dwg && Current.ReadyForReview)
            {
                Request(action);
                return;
            }
            _confirm = action;
            ConfirmButton.Content = label;
            EnableActions();
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            _confirm = null;
            EnableActions();
        }

        private void OnConfirm(object sender, RoutedEventArgs e)
        {
            if (_confirm.HasValue && ConfirmBar.IsEnabled) Request(_confirm.Value);
        }

        private void Request(WorkAction action)
        {
            if (_busy || !_active || Current == null) return;
            _confirm = null;
            _notice = "";
            EnableActions();
            Requested?.Invoke(action, Current, FocusRow?.Handle ?? "");
        }
    }
}
