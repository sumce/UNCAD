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
    internal enum WorkAction { Pick, Refresh, Locate, Back, Select, Trace, Update, Submit, Dwg, Pdf }

    /// <summary>只操作传入的机台勾选和可视状态。原生文档、台账与命令调用均由宿主会话负责。</summary>
    internal partial class XWorkWindow : FluentWindow
    {
        private string _block = "", _notice = "", _scan = "";
        private bool _busy, _active = true, _canRestore, _setting, _compact;
        private bool _returnToList;
        private WorkAction? _confirm;
        private IReadOnlyList<WorkMachine> _machines = Array.Empty<WorkMachine>();
        internal WorkBatch Batch { get; private set; }
        internal event Action<WorkAction, WorkMachine, string> Requested;
        internal WorkMachine Current => MachineBox.SelectedItem as WorkMachine;
        private WorkRow FocusRow => FrameGrid.SelectedItem as WorkRow;

        internal static XWorkWindow Create() => new XWorkWindow();

        private XWorkWindow()
        {
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            SizeChanged += (_, e) =>
            {
                SetCompact(e.NewSize.Height < 570);
                bool small = e.NewSize.Height < 390;
                DetailScroll.MaxHeight = small ? 21 : _compact ? 44 : 95;
                BatchReview.MaxHeight = small ? 36 : _compact ? 54 : 108;
                Guidance.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
                FrameGrid.ColumnHeaderHeight = small ? 24 : _compact ? 28 : double.NaN;
                DwgButton.Content = e.NewSize.Width < 535 ? "DWG" : "导出 DWG";
                PdfButton.Content = e.NewSize.Width < 535 ? "PDF" : "PDF 出图";
                UpdateButton.Content = e.NewSize.Width < 535 ? "更新" : "U1U 更新";
            };
        }

        private void SetCompact(bool compact)
        {
            if (_compact == compact) return;
            _compact = compact;
            Header.Margin = compact ? new Thickness(12, 1, 12, 4) : new Thickness(14, 6, 14, 8);
            Summary.Margin = compact ? new Thickness(0, 4, 0, 3) : new Thickness(0, 12, 0, 8);
            DetailPanel.Margin = compact ? new Thickness(12, 4, 12, 4) : new Thickness(14, 7, 14, 8);
            Footer.Padding = compact ? new Thickness(12, 4, 12, 5) : new Thickness(14, 9, 14, 12);
            RangeLine.Margin = new Thickness(0, 0, 0, compact ? 3 : 8);
            Guidance.TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap;
            Feedback.TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap;
            FrameGrid.RowHeight = compact ? 29 : 32;
            Counts.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            Coverage.FontSize = compact ? 15 : 18;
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

        internal void Present(IReadOnlyList<WorkMachine> machines, string scan, string message = "", bool keepRange = false)
        {
            string previous = Current?.MachineId;
            string focus = keepRange && FocusRow?.HasFrame == true ? FocusRow.Handle : null;
            _scan = scan ?? "";
            _setting = true;
            _machines = machines;
            RangeBox.Visibility = machines.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (!keepRange || machines.Count == 1 || RangeBox.SelectedIndex < 0) RangeBox.SelectedIndex = 0;
            MachineBox.ItemsSource = machines;
            MachineBox.SelectedItem = machines.FirstOrDefault(m => m.MachineId == previous) ?? machines.First();
            _setting = false;
            _block = "";
            Rebind(message, Current?.MachineId == previous ? focus : null);
        }

        internal void SetAvailability(string reason, bool active, bool canRestore)
        {
            _active = active;
            _canRestore = canRestore;
            _block = reason ?? "";
            if (!active || _block.Length > 0) _confirm = null;
            EnableActions();
        }

        internal void SetBusy(bool value)
        {
            _busy = value;
            if (value) _confirm = null;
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
            Batch = new WorkBatch(_machines, m, (WorkRange)Math.Max(0, RangeBox.SelectedIndex));
            BatchReview.ItemsSource = Batch.Review;
            BatchTitle.Text = $"批次核对  ·  {Batch.Review.Count} 台";
            UpdateCounts();
            Guidance.Text = m.Guidance;
            Guidance.ToolTip = m.Guidance;
            bool all = Batch.Range == WorkRange.AllChecked;
            AddButton.Content = (all ? "各台补选 " : "补选 ") + Batch.CandidateCount + " 张";
            ResetButton.Content = all ? "各台初选" : "恢复初选";
            ResetButton.ToolTip = all ? "恢复本次所有机台的初选" : "恢复当前机台的初选";
            RangeLabel.Text = Batch.Label;
            RangeLabel.ToolTip = string.Join(Environment.NewLine, Batch.Review.Take(20)) +
                (Batch.Review.Count > 20 ? Environment.NewLine + "更多机台可在确认时查看。" : "");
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

        private void OnRange(object sender, SelectionChangedEventArgs e)
        {
            if (_setting || Current == null) return;
            Rebind("", FocusRow?.Handle);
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
            if (Current == null || Batch == null) return;
            bool live = !_busy && _active;
            bool valid = live && _block.Length == 0;
            bool hasPick = valid && Batch.Handles.Count > 0;
            PickButton.IsEnabled = RefreshButton.IsEnabled = live;
            BackButton.IsEnabled = live && _canRestore;
            FrameGrid.IsEnabled = valid;
            MachineBox.IsEnabled = RangeBox.IsEnabled = valid;
            AddButton.IsEnabled = valid && Batch.CandidateCount > 0;
            NextButton.IsEnabled = valid && Current.ReviewCount > 0;
            LocateButton.IsEnabled = valid && FocusRow?.HasFrame == true;
            ResetButton.IsEnabled = valid && Batch.Changed;
            Actions.IsEnabled = hasPick;
            Actions.Visibility = _confirm == null ? Visibility.Visible : Visibility.Collapsed;
            ConfirmBar.Visibility = _confirm == null ? Visibility.Collapsed : Visibility.Visible;
            ConfirmBar.IsEnabled = hasPick;
            bool preview = _confirm.HasValue && Batch.Range != WorkRange.Current;
            BatchReview.Visibility = BatchTools.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
            DetailScroll.Visibility = FrameTools.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
            BatchReview.IsEnabled = preview && valid;
            UpdateReviewActions();
            string feedback = _busy ? "正在处理，请留意 CAD 命令行…" : _block.Length > 0 ? _block :
                _confirm.HasValue ? ConfirmText(_confirm.Value) :
                _notice.Length > 0 ? _notice :
                _scan.Length > 0 ? _scan :
                Batch.Range == WorkRange.VerifiedOnly ? (hasPick
                    ? "只用回路选齐且无需核对的机台。" : "暂无已核齐机台。请先补选或切换范围。") :
                Batch.Range == WorkRange.AllChecked ? "使用各台勾选，写入前可逐台确认。" :
                hasPick ? "" : "请先勾选图框。";
            Feedback.Text = feedback;
            Feedback.Visibility = feedback.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            Feedback.ToolTip = feedback;
        }

        private static string ConfirmText(WorkAction action) => action switch
        {
            WorkAction.Dwg => "U1DWG 可能直接写入输出目录，请确认范围。",
            WorkAction.Submit => "U1S 将按图框当前清单写入 Excel，缺回路时默认中止。",
            WorkAction.Update => "U1U 将更新图框和清单，请核对勾选范围。",
            _ => "将在 U1PDF 中核对页码和文件名。"
        };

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
            int count = Batch.CandidateCount;
            Batch.AddCandidates();
            Rebind($"已补选 {count} 张，只更改工作台勾选。");
        }

        private void OnReset(object sender, RoutedEventArgs e)
        {
            Batch.Restore();
            Rebind(Batch.Range == WorkRange.AllChecked ? "已恢复各台初选。" : "已恢复该机台的初选图框。");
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
            if (e.Key != Key.Space && e.Key != Key.Enter) return;
            e.Handled = true;
            // 从确认清单按住回车返回时，不把重复键当作定位请求。
            if (e.IsRepeat) return;
            if (e.Key == Key.Space) Toggle(FocusRow);
            else if (LocateButton.IsEnabled) Request(WorkAction.Locate);
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F5 && RefreshButton.IsEnabled) Request(WorkAction.Refresh);
            else if (e.Key == Key.F3 && BatchReview.IsEnabled)
                NextMachine((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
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
        private void OnTrace(object sender, RoutedEventArgs e) => Request(WorkAction.Trace);
        private void OnSubmit(object sender, RoutedEventArgs e) => Review(WorkAction.Submit, "确认生成清单");
        private void OnUpdate(object sender, RoutedEventArgs e) => Review(WorkAction.Update, "继续 U1U");
        private void OnDwg(object sender, RoutedEventArgs e) => Review(WorkAction.Dwg, "确认导出 DWG");
        private void OnPdf(object sender, RoutedEventArgs e) => Review(WorkAction.Pdf, "继续 PDF 出图");

        private void Review(WorkAction action, string label)
        {
            if (!Actions.IsEnabled) return;
            if (action != WorkAction.Dwg && action != WorkAction.Submit && !Batch.NeedsConfirmation)
            {
                Request(action);
                return;
            }
            _confirm = action;
            ConfirmButton.Content = label;
            EnableActions();
            if (BatchReview.IsEnabled)
                SelectReview(Batch.Review.FirstOrDefault(r => r.NeedsReview) ?? Batch.Review.First(r => r.Machine == Current));
        }

        private void SelectReview(WorkReviewItem row)
        {
            BatchReview.SelectedItem = row;
            // 刚展开时先生成列表容器，避免 ScrollIntoView 异步执行后焦点仍停在列表本身。
            BatchReview.UpdateLayout();
            BatchReview.ScrollIntoView(row);
            // 滚动到虚拟化列表外的机台后，方向键也要从新行继续。
            BatchReview.UpdateLayout();
            var item = BatchReview.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;
            FocusManager.SetFocusedElement(this, item ?? (IInputElement)BatchReview);
        }

        private void OnNextMachine(object sender, RoutedEventArgs e) => NextMachine(1);

        private void NextMachine(int direction)
        {
            if (!NextMachineButton.IsEnabled) return;
            var rows = Batch.Review;
            int index = BatchReview.SelectedIndex;
            if (index < 0 && direction < 0) index = 0;
            for (int i = 0; i < rows.Count; ++i)
            {
                index = (index + direction + rows.Count) % rows.Count;
                if (!rows[index].NeedsReview) continue;
                SelectReview(rows[index]);
                return;
            }
        }

        private void OnReviewSelection(object sender, SelectionChangedEventArgs e) => UpdateReviewActions();

        private void UpdateReviewActions()
        {
            var selected = BatchReview.SelectedItem as WorkReviewItem;
            OpenMachineButton.IsEnabled = BatchReview.IsEnabled && selected != null;
            NextMachineButton.IsEnabled = BatchReview.IsEnabled && Batch.Review.Any(r => r.NeedsReview && r != selected);
        }

        private void OnReviewKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (!e.IsRepeat) OpenMachine();
        }

        private void OnReviewDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (!BatchReview.IsEnabled || !UiShell.TrySelectClickedListBoxItem(BatchReview, e)) return;
            e.Handled = true;
            OpenMachine();
        }

        private void OnOpenMachine(object sender, RoutedEventArgs e) => OpenMachine();

        private void OpenMachine()
        {
            if (!OpenMachineButton.IsEnabled || !(BatchReview.SelectedItem is WorkReviewItem row)
                || !Batch.Review.Contains(row) || !_machines.Contains(row.Machine)) return;
            // 即便查看的就是当前机台，也须退出确认，绝不把查看动作交给 CAD。
            CancelReview();
            MachineBox.SelectedItem = row.Machine;
            FocusManager.SetFocusedElement(this, FrameGrid);
        }

        private void OnConfirmPress(object sender, MouseButtonEventArgs e)
        {
            // 操作按钮与确认按钮会占用同一位置，双击操作的第二下不能直接交付。
            if (e.ClickCount > 1) e.Handled = true;
        }

        private void OnCancel(object sender, RoutedEventArgs e) => CancelReview();

        private void CancelReview()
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
