using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using UNCAD.Core.Stat;
using UNCAD.Infra;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace UNCAD.UI
{
    /// <summary>
    /// XSTS 机台回路统计的只读汇报窗（3.0 WPF 版，D-038，P2 工作站模式）。
    /// 顶部：机台/图框总数 + 覆盖率 + 机台状态徽章行（完整/缺回路/多出/无基准/
    /// 同名回路待确认）+ 下一步指引；UX-006 表格工具条（搜索、仅看异常、上一/下一
    /// 异常、复制当前页 TSV、定位图框）+ 回路统计 / 图框明细 / 异常图框 三个密排
    /// 页签（行高 26）；底部详情条随选中行切换（D-057）——机台行列出已选/
    /// 缺少/多出/待确认的全部回路名，图框行列出该框清单明细，异常行给全文。
    /// 筛选只影响界面显示与“复制当前页”，不改变 report 内容或任何写入范围。
    /// 关闭 / Esc / Enter 都只是关窗，不做任何写入。
    /// </summary>
    public sealed partial class XstsWindow : FluentWindow
    {
        public string Heading => "机台回路统计 · " + _report.Machines.Count + " 个机台 / "
            + _report.FrameCount + " 个图框";

        /// <summary>下一步指引：统计是工序核对，缺什么、下一步干什么要说清。</summary>
        public string NextStep
        {
            get
            {
                if (!_report.ExpectedDataAvailable)
                    return "请先在 U1SET 刷新机台数据，再重跑 XSTS。";
                if (_report.HasUnknownMachineBaseline)
                    return "部分机台没有台账基准，请核对图框明细中的机台 ID 和台账来源，再重跑 XSTS。";
                if (_report.UnresolvedCircuitCount > 0)
                    return "先定位待确认图框 " + (_firstPending?.FrameHandle ?? "")
                        + "，核实同名回路的上游编号，用 U1F 或 U1U 指认后重跑 XSTS。";
                if (_report.MissingCircuitCount > 0)
                    return "先扩大选集，补选已有图框并重跑 XSTS。确认未绘制后再补画，核对齐全后用 U1U 生成清单。";
                if (_report.DuplicateFrameCount > 0)
                    return (_report.UnexpectedCircuitCount == 0 ? "覆盖已齐 · " : "")
                        + "重复 " + _report.DuplicateFrameCount + " 框待核对，请在「异常图框」中逐一定位。";
                return _report.Issues.Count > 0 || _report.UnexpectedCircuitCount > 0
                    ? "请先核对图框明细和异常图框中的问题，再重跑 XSTS。"
                    : "回路齐全，可执行 U1U 生成清单。";
            }
        }

        /// <summary>覆盖率摘要：数据可用时给出 缺少/多出/待确认/异常 的确切数字。</summary>
        public string Coverage => _report.ExpectedDataAvailable && !_report.HasUnknownMachineBaseline
            ? "已选回路 " + _report.SelectedCircuitCount + " / 应有 "
                + _report.ExpectedCircuitCount + " · 缺少 " + _report.MissingCircuitCount
                + " · 多出 " + _report.UnexpectedCircuitCount
                + (_report.UnresolvedCircuitCount > 0
                    ? " · 同名回路待确认 " + _report.UnresolvedCircuitCount : "")
                + (_report.DuplicateFrameCount > 0
                    ? " · 重复图框 " + _report.DuplicateFrameCount : "")
                + " · 异常 " + _report.Issues.Count
            : "已选回路 " + _report.SelectedCircuitCount
                + " · 应有/缺少/多出 "
                + (_report.ExpectedDataAvailable ? "部分无法判断" : "无法判断")
                + " · " + _report.ExpectedDataDetail
                + " · 异常 " + _report.Issues.Count;

        public string Footer => string.IsNullOrWhiteSpace(_outputPath)
            ? "未导出 Excel" : "Excel: " + _outputPath;

        /// <summary>详情条当前显示的行（测试/外部断言用）。</summary>
        internal IReadOnlyList<KeyValuePair<string, string>> DetailRows => _detailRows;
        internal string DetailTitleText => DetailTitle.Text;

        private readonly XstsReport _report;
        private readonly string _outputPath;
        private readonly List<XstsMachineSummary> _allMachines;
        private readonly List<XstsFrameDetail> _allFrames;
        private readonly List<XstsFrameIssue> _allIssues;
        private readonly XstsFrameIssue _firstPending;
        private bool _compact;
        // 统计报告在本窗口内只读。每个命中候选至多生成一次文本，关闭时随窗口释放。
        private readonly Dictionary<object, string> _searchText = new Dictionary<object, string>();
        private readonly HashSet<string> _issueHandles =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private List<KeyValuePair<string, string>> _detailRows =
            new List<KeyValuePair<string, string>>();

        /// <summary>
        /// 定位回调（Features 注入）：参数为图框句柄，返回是否成功。与 XLAYOUT 统计窗
        /// 复用同一模式（D-057）：只平移视图，不修改图形；未注入时按钮禁用。
        /// </summary>
        public Func<string, bool> LocateRequested { get; set; }

        /// <summary>复制文本入口（默认写系统剪贴板；测试可注入替身避免占用剪贴板）。</summary>
        internal Action<string> CopyText { get; set; }

        public XstsWindow(XstsReport report, string outputPath)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            _report = report;
            _outputPath = outputPath ?? "";
            _allMachines = report.Machines;
            _allFrames = report.Frames;
            _allIssues = report.Issues;
            _firstPending = _allIssues.FirstOrDefault(issue => issue.PendingIdentity
                && !string.IsNullOrWhiteSpace(issue.FrameHandle));
            foreach (XstsFrameIssue issue in report.Issues)
                if (!string.IsNullOrWhiteSpace(issue.FrameHandle))
                    _issueHandles.Add(issue.FrameHandle.Trim());
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            DataContext = this;
            for (int index = 0; index < report.MaterialColumns.Count; index++)
            {
                string path = "Cells[" + index + "]";
                var textStyle = new Style(typeof(TextBlock));
                textStyle.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
                textStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,
                    TextTrimming.CharacterEllipsis));
                textStyle.Setters.Add(new Setter(ToolTipProperty,
                    new Binding(path + ".DetailText")));
                textStyle.Setters.Add(new Setter(ToolTipService.ShowDurationProperty, 60000));
                FrameGrid.Columns.Add(new DataGridTextColumn
                {
                    Header = report.MaterialColumns[index].ModelHeader,
                    Binding = new Binding(path + ".Model"),
                    ElementStyle = textStyle,
                    Width = Math.Max(210, report.MaterialColumns[index].ModelHeader.Length * 13 + 20)
                });
                FrameGrid.Columns.Add(new DataGridTextColumn
                {
                    Header = report.MaterialColumns[index].QuantityHeader,
                    Binding = new Binding(path + ".Quantity"),
                    ElementStyle = textStyle,
                    Width = Math.Max(100, report.MaterialColumns[index].QuantityHeader.Length * 13 + 20)
                });
            }
            BuildBadges();
            PreviewKeyDown += OnWindowPreviewKeyDown;
            ApplyFilter();
            if (_firstPending != null)
                MachineGrid.SelectedItem = _allMachines.FirstOrDefault(row =>
                    Core.Text.IdentityTextNormalizer.Equals(row.MachineId, _firstPending.MachineId));
            UiShell.ObserveCompact(this, compact =>
            {
                _compact = compact;
                SearchBox.Width = compact ? 164 : 260;
                SearchBox.PlaceholderText = compact ? "搜索统计结果" : "搜索机台 / 回路 / 图框 / 原因…";
                BadgeBar.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                PreviousIssueButton.Content = compact ? "上一异常" : "上一个异常";
                NextIssueButton.Content = compact ? "下一异常" : "下一个异常";
                PreviousIssueButton.MinWidth = NextIssueButton.MinWidth = compact ? 74 : 92;
                UpdateFilterCount();
                DetailScroll.MaxHeight = compact ? 72 : 170;
                DetailStrip.Padding = compact ? new Thickness(8, 3, 8, 3) : new Thickness(12, 8, 12, 8);
                SetDetailCollapsed(compact);
            });
            Loaded += (sender, args) =>
            {
                if (MachineGrid.SelectedItem != null)
                    MachineGrid.ScrollIntoView(MachineGrid.SelectedItem);
                UpdateLocateState();
                CloseButton.Focus();
            };
        }

        /// <summary>机台状态徽章：全局分布一眼可见（口径与命令行摘要一致）。</summary>
        internal void BuildBadges()
        {
            var badges = new List<StatusBadge>
            {
                new StatusBadge("覆盖完整 " + _report.CompleteMachineCount + " 台",
                    _report.DuplicateFrameCount > 0 ? "neutral" : "success"),
                new StatusBadge("缺回路 " + _report.MachinesWithMissingCount + " 台",
                    _report.MachinesWithMissingCount > 0 ? "critical" : "neutral"),
                new StatusBadge("多出 " + _report.MachinesWithExtraOnlyCount + " 台",
                    _report.MachinesWithExtraOnlyCount > 0 ? "caution" : "neutral"),
                new StatusBadge("待确认 " + _report.MachinesWithUnresolvedCount + " 台",
                    _report.MachinesWithUnresolvedCount > 0 ? "caution" : "neutral"),
                new StatusBadge("无基准 " + _report.UnknownMachineCount + " 台",
                    _report.UnknownMachineCount > 0 ? "caution" : "neutral")
            };
            StatusBadgeBar.Build(BadgeBar, badges);
        }

        // ---------- UX-006：搜索 / 仅看异常 / 复制 / 键盘 ----------

        /// <summary>
        /// 按当前搜索词与“仅看异常”重建三个页签的可见行；只替换 ItemsSource，
        /// 不修改 report 里的任何集合，也不触碰统计/导出/写入范围。
        /// </summary>
        internal void ApplyFilter()
        {
            if (MachineGrid == null || FrameGrid == null || IssueGrid == null
                || SearchBox == null || OnlyIssuesCheck == null) return;
            string query = (SearchBox.Text ?? "").Trim();
            string[] terms = TableInteraction.Terms(query);
            bool onlyIssues = OnlyIssuesCheck.IsChecked == true;
            List<XstsMachineSummary> machines = _allMachines
                .Where(row => !onlyIssues || IsAnomalyMachine(row))
                .Where(row => Matches(MachineGrid, row, terms))
                .ToList();
            List<XstsFrameDetail> frames = _allFrames
                .Where(row => !onlyIssues || IsAnomalyFrame(row))
                .Where(row => Matches(FrameGrid, row, terms))
                .ToList();
            List<XstsFrameIssue> issues = _allIssues
                .Where(row => Matches(IssueGrid, row, terms))
                .ToList();
            RestoreSelection(MachineGrid, machines, true);
            RestoreSelection(FrameGrid, frames, false);
            RestoreSelection(IssueGrid, issues, false);
            bool filtered = query.Length > 0 || onlyIssues;
            FrameTab.Header = filtered
                ? "图框明细 (" + frames.Count + " / " + _allFrames.Count + " 框)"
                : "图框明细 (" + _allFrames.Count + " 框)";
            IssueTab.Header = filtered
                ? "异常图框 (" + issues.Count + " / " + _allIssues.Count + ")"
                : "异常图框 (" + _allIssues.Count + ")";
            PreviousIssueButton.IsEnabled = issues.Count > 0;
            NextIssueButton.IsEnabled = issues.Count > 0;
            UpdateFilterCount();
            UpdateLocateState();
        }

        private bool Matches(DataGrid grid, object row, string[] terms)
        {
            if (terms.Length == 0) return true;
            if (row == null) return false;
            if (!_searchText.TryGetValue(row, out string text))
            {
                text = row is XstsFrameDetail frame
                    ? FrameSearchText(frame) : TableInteraction.SearchText(grid, row);
                _searchText.Add(row, text);
            }
            return TableInteraction.MatchesAll(text, terms);
        }

        // 与 FrameGrid 的四个固定列和动态材料列一一对应，避免为每个 Cells[i] 反复反射。
        private string FrameSearchText(XstsFrameDetail frame)
        {
            const char separator = '\u001f';
            var text = new StringBuilder().Append(frame.MachineId).Append(separator)
                .Append(frame.CircuitName).Append(separator).Append(frame.UpstreamId)
                .Append(separator).Append(frame.FrameHandle);
            for (int i = 0; i < _report.MaterialColumns.Count; i++)
            {
                var cell = i < frame.Cells.Count ? frame.Cells[i] : null;
                text.Append(separator).Append(cell?.Model).Append(separator).Append(cell?.Quantity);
            }
            return text.ToString();
        }

        private static void RestoreSelection<T>(DataGrid grid, List<T> rows,
            bool selectFirst)
        {
            object previous = grid.SelectedItem;
            grid.ItemsSource = rows;
            if (previous is T typed && rows.Contains(typed))
            {
                grid.SelectedItem = previous;
                return;
            }
            if (selectFirst && rows.Count > 0) grid.SelectedIndex = 0;
            else grid.SelectedIndex = -1;
        }

        private static bool IsAnomalyMachine(XstsMachineSummary row)
            => row == null || !row.ExpectedDataAvailable
                || row.MissingCircuitCount > 0 || row.UnexpectedCircuitCount > 0
                || row.DuplicateFrameCount > 0 || row.UnresolvedCircuitCount > 0;

        private bool IsAnomalyFrame(XstsFrameDetail row)
            => row == null || string.IsNullOrWhiteSpace(row.MachineId)
                || string.IsNullOrWhiteSpace(row.CircuitName)
                || _issueHandles.Contains(row.FrameHandle ?? "");

        private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

        private void OnFilterChanged(object sender, RoutedEventArgs e) => ApplyFilter();

        private void OnReportTabChanged(object sender, SelectionChangedEventArgs e)
        {
            if (MachineGrid == null || FrameGrid == null || IssueGrid == null
                || FilterCountText == null) return;
            UpdateFilterCount();
            UpdateLocateState();
        }

        private DataGrid ActiveGrid()
        {
            if (ReferenceEquals(ReportTabs.SelectedItem, FrameTab)) return FrameGrid;
            if (ReferenceEquals(ReportTabs.SelectedItem, IssueTab)) return IssueGrid;
            return MachineGrid;
        }

        private void UpdateFilterCount()
        {
            if (FilterCountText == null || ReportTabs == null) return;
            DataGrid grid = ActiveGrid();
            int total = ReferenceEquals(grid, FrameGrid) ? _allFrames.Count
                : ReferenceEquals(grid, IssueGrid) ? _allIssues.Count
                : _allMachines.Count;
            bool filtered = (SearchBox?.Text ?? "").Trim().Length > 0
                || OnlyIssuesCheck?.IsChecked == true;
            FilterCountText.Text = _compact ? grid.Items.Count + " / " + total + " 条"
                : "当前页：显示 " + grid.Items.Count + " / " + total + " 条"
                + (filtered ? "（已筛选）" : "");
        }

        /// <summary>当前页可见行复制为 TSV（含表头）；返回给剪贴板的文本，测试可直接断言。</summary>
        internal string BuildCurrentTsv()
        {
            DataGrid grid = ActiveGrid();
            return TableInteraction.BuildTsv(grid, grid.Items.Cast<object>());
        }

        /// <summary>复制当前页可见结果；筛选后的复制只影响粘贴内容，不影响统计口径。</summary>
        internal void CopyCurrentPage()
        {
            DataGrid grid = ActiveGrid();
            string tsv = BuildCurrentTsv();
            if (string.IsNullOrEmpty(tsv))
            {
                ShowActionFeedback("当前页没有可复制的表格列。");
                return;
            }
            string message = "已复制当前页 " + grid.Items.Count
                + " 行（含表头，TSV），可直接粘贴到 Excel。";
            if (CopyText != null)
            {
                try
                {
                    CopyText(tsv);
                    ShowActionFeedback(message);
                }
                catch (Exception ex)
                {
                    ShowActionFeedback("复制失败：" + ex.Message);
                }
                return;
            }
            if (TableInteraction.TryCopyToClipboard(tsv, out string error))
                ShowActionFeedback(message);
            else
                ShowActionFeedback(error);
        }

        private void OnCopy(object sender, RoutedEventArgs e) => CopyCurrentPage();

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            bool textInputFocused = Keyboard.FocusedElement
                is System.Windows.Controls.Primitives.TextBoxBase;
            if (HandleShortcut(e.Key, Keyboard.Modifiers, textInputFocused))
                e.Handled = true;
        }

        /// <summary>Ctrl+F 聚焦搜索框；Ctrl+C 在表格区域复制当前页（文本框内保留原生复制）。</summary>
        internal bool HandleShortcut(Key key, ModifierKeys modifiers,
            bool textInputFocused = false)
        {
            if ((modifiers & ModifierKeys.Control) == 0) return false;
            if (key == Key.F)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                return true;
            }
            if (key == Key.C)
            {
                if (textInputFocused) return false;
                CopyCurrentPage();
                return true;
            }
            return false;
        }

        // ---------- UX-007：CAD 定位（复用 XLAYOUT 的 LocateRequested + TryCenterView 模式） ----------

        private void OnLocate(object sender, RoutedEventArgs e) => LocateSelectedFrame();

        private void OnFrameDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (UiShell.TrySelectDoubleClickedRow(FrameGrid, e)) LocateSelectedFrame();
        }

        private void OnIssueDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (UiShell.TrySelectDoubleClickedRow(IssueGrid, e)) LocateSelectedFrame();
        }

        /// <summary>当前选中行的图框句柄；机台行取该机台第一张图框，无则空。</summary>
        internal string SelectedFrameHandle()
        {
            if (ReferenceEquals(ReportTabs.SelectedItem, FrameTab))
                return (FrameGrid.SelectedItem as XstsFrameDetail)?.FrameHandle ?? "";
            if (ReferenceEquals(ReportTabs.SelectedItem, IssueTab))
                return (IssueGrid.SelectedItem as XstsFrameIssue)?.FrameHandle ?? "";
            if (MachineGrid.SelectedItem is XstsMachineSummary machine)
            {
                if (machine.UnresolvedCircuitCount > 0)
                {
                    var pending = _allIssues.FirstOrDefault(item => item.PendingIdentity
                        && Core.Text.IdentityTextNormalizer.Equals(item.MachineId, machine.MachineId)
                        && !string.IsNullOrWhiteSpace(item.FrameHandle));
                    if (pending != null) return pending.FrameHandle;
                }
                XstsFrameDetail frame = _allFrames.FirstOrDefault(item =>
                    string.Equals(item.MachineId, machine.MachineId,
                        StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(item.FrameHandle));
                return frame?.FrameHandle ?? "";
            }
            return "";
        }

        private void UpdateLocateState()
        {
            if (LocateButton == null) return;
            LocateButton.IsEnabled = LocateRequested != null
                && !string.IsNullOrWhiteSpace(SelectedFrameHandle());
        }

        /// <summary>
        /// 在当前图形定位所选图框：句柄失效/文档已切换/定位回调抛异常都只给可见反馈，
        /// 不影响统计结果与窗口内容。返回反馈文案（测试断言用）。
        /// </summary>
        internal string LocateSelectedFrame()
        {
            string handle = SelectedFrameHandle();
            if (string.IsNullOrWhiteSpace(handle))
            {
                ShowActionFeedback("当前行没有图框句柄，无法定位。");
                return ActionFeedbackText.Text;
            }
            Func<string, bool> locate = LocateRequested;
            if (locate == null)
            {
                ShowActionFeedback("当前环境无法定位图框。");
                return ActionFeedbackText.Text;
            }
            bool found;
            try { found = locate(handle); }
            catch (Exception ex)
            {
                found = false;
                Log.Warn("[XSTS] 定位图框失败：" + ex.Message);
            }
            ShowActionFeedback(found
                ? "已定位到图框 " + handle + "（只平移视图，不改图形）。"
                : "定位失败：图框 " + handle + " 不在当前图形里（可能已被删除或切换了图纸）。");
            return ActionFeedbackText.Text;
        }

        private void ShowActionFeedback(string message)
        {
            if (ActionFeedbackText == null) return;
            ActionFeedbackText.Text = message ?? "";
            ActionFeedbackText.Visibility = string.IsNullOrWhiteSpace(message)
                ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---------- UX-006：上一/下一异常 ----------

        private void OnPreviousIssue(object sender, RoutedEventArgs e) => NavigateIssue(-1);

        private void OnNextIssue(object sender, RoutedEventArgs e) => NavigateIssue(1);

        /// <summary>在当前可见的异常行之间循环切换并显示详情（不自动改图）；无异常时给提示。</summary>
        internal void NavigateIssue(int delta)
        {
            if (IssueGrid.Items.Count == 0)
            {
                ShowActionFeedback("当前没有可见的异常图框可跳转。");
                return;
            }
            ReportTabs.SelectedItem = IssueTab;
            int count = IssueGrid.Items.Count;
            int start = IssueGrid.SelectedIndex;
            int next = start < 0
                ? (delta >= 0 ? 0 : count - 1)
                : ((start + delta) % count + count) % count;
            IssueGrid.SelectedIndex = next;
            if (IssueGrid.SelectedItem != null)
                IssueGrid.ScrollIntoView(IssueGrid.SelectedItem);
            UpdateLocateState();
            var issue = IssueGrid.SelectedItem as XstsFrameIssue;
            ShowActionFeedback("异常 " + (next + 1) + " / " + count + "：图框 "
                + (issue?.FrameIdText ?? "—")
                + (issue != null && issue.MachineId.Length > 0
                    ? " · " + issue.MachineId : "")
                + (issue != null && issue.Description.Length > 0
                    ? " · " + issue.Description : ""));
        }

        // ---------- 详情条（D-057） ----------

        private void OnMachineSelected(object sender, SelectionChangedEventArgs e)
        {
            if (MachineGrid.SelectedItem is XstsMachineSummary machine)
                ShowMachineDetail(machine);
            UpdateLocateState();
        }

        private void OnFrameSelected(object sender, SelectionChangedEventArgs e)
        {
            if (FrameGrid.SelectedItem is XstsFrameDetail frame) ShowFrameDetail(frame);
            UpdateLocateState();
        }

        private void OnIssueSelected(object sender, SelectionChangedEventArgs e)
        {
            if (IssueGrid.SelectedItem is XstsFrameIssue issue) ShowIssueDetail(issue);
            UpdateLocateState();
        }

        /// <summary>机台行：已选/缺少/多出/待确认的全部回路名（格子里的只是截断预览）。</summary>
        internal void ShowMachineDetail(XstsMachineSummary machine)
        {
            string title = "机台 " + machine.MachineId
                + (machine.Batch.Length > 0 ? " · 批次 " + machine.Batch : "")
                + (machine.Seq.Length > 0 ? " · 序号 " + machine.Seq : "")
                + " · 已选 " + machine.SelectedCircuitCount
                + " / 应有 " + machine.ExpectedCircuitText
                + (machine.DuplicateFrameCount > 0 ? " · 重复图框 " + machine.DuplicateFrameCount : "")
                + (machine.UnresolvedCircuitCount > 0 ? " · 待确认 " + machine.UnresolvedCircuitCount : "");
            bool known = machine.ExpectedDataAvailable;
            var pending = new HashSet<string>(machine.UnresolvedCircuits, StringComparer.Ordinal);
            // 同名回路在已选、缺少列表里共享同一句组级提示。原计数及导出保持不变。
            KeyValuePair<string, string> WithoutPending(string label, List<string> values)
            {
                var other = values.Where(item => !pending.Contains(item)).ToList();
                if (other.Count == values.Count) return Row(label, values);
                return new KeyValuePair<string, string>(label, other.Count == 0
                    ? "见待确认" : string.Join("、", other) + "（另见待确认）");
            }
            ShowDetail(title,
                WithoutPending("已选回路", machine.SelectedCircuits),
                known ? WithoutPending("缺少回路", machine.MissingCircuits) : Row("缺少回路", null),
                Row("多出回路", known ? machine.UnexpectedCircuits : null),
                Row("待确认", machine.UnresolvedCircuits));
        }

        /// <summary>图框行：身份 + 清单逐项（序号/名称/型号/数量/编码）。</summary>
        internal void ShowFrameDetail(XstsFrameDetail frame)
        {
            var lines = new List<string>();
            foreach (XstsFrameItem item in frame.Items)
                lines.Add(item.Number + "  " + item.Name + " ｜ " + item.Model
                    + " ｜ " + item.Quantity + (item.Unit.Length > 0 ? " " + item.Unit : "")
                    + (item.Code.Length > 0 ? " ｜ " + item.Code : ""));
            string circuit = frame.CircuitName
                + (frame.UpstreamId.Length > 0 ? "（上游 " + frame.UpstreamId + "）" : "");
            ShowDetail("图框 " + (frame.FrameHandle.Length > 0 ? frame.FrameHandle : "—")
                    + " · " + frame.MachineId + " / " + circuit
                    + (frame.MachineId.Length == 0 && frame.CircuitName.Length == 0
                        ? "（空图框或身份读取失败，见异常图框页）" : ""),
                Row("清单 " + frame.Items.Count + " 项", lines));
        }

        /// <summary>异常行：问题全文（格子里是截断的单行）。</summary>
        internal void ShowIssueDetail(XstsFrameIssue issue)
        {
            ShowDetail("异常 · 图框 " + issue.FrameIdText
                    + (issue.MachineId.Length > 0 ? " · " + issue.MachineId : "")
                    + (issue.CircuitName.Length > 0 ? " / " + issue.CircuitName : "")
                    + (issue.UpstreamId.Length > 0 ? "（上游 " + issue.UpstreamId + "）" : ""),
                Row("问题", new[] { issue.Description }));
        }

        private static KeyValuePair<string, string> Row(string label,
            IReadOnlyList<string> values)
        {
            if (values == null) return new KeyValuePair<string, string>(label, "无法判断（机台数据未刷新或无基准）");
            return new KeyValuePair<string, string>(label,
                values.Count == 0 ? "无" : string.Join("、", values));
        }

        private void ShowDetail(string title,
            params KeyValuePair<string, string>[] rows)
        {
            _detailRows = new List<KeyValuePair<string, string>>(rows);
            DetailTitle.Text = title;
            DetailBody.Children.Clear();
            Brush secondary = BrushOf("TextFillColorSecondaryBrush", Brushes.DimGray);
            Brush primary = BrushOf("TextFillColorPrimaryBrush", Brushes.Black);
            foreach (KeyValuePair<string, string> row in rows)
            {
                var line = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
                line.Children.Add(new TextBlock
                {
                    Text = row.Key,
                    Width = 78,
                    FontSize = 12,
                    Foreground = secondary,
                    VerticalAlignment = VerticalAlignment.Top
                });
                line.Children.Add(new TextBlock
                {
                    Text = row.Value,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = primary
                });
                DetailBody.Children.Add(line);
            }
            DetailStrip.Visibility = Visibility.Visible;
            if (!_detailCollapsed) DetailScroll.Visibility = Visibility.Visible;
            DetailToggle.Content = _detailCollapsed ? "展开" : "收起";
            DetailToggle.IsChecked = !_detailCollapsed;
        }

        /// <summary>取 Fluent 主题画刷；主题字典缺席时回退系统色，不让汇报窗因
        /// 资源名缺失而打不开（展示件不抛）。</summary>
        private Brush BrushOf(string key, Brush fallback)
        {
            try { return (Brush)FindResource(key) ?? fallback; }
            catch { return fallback; }
        }

        private bool _detailCollapsed;

        private void OnDetailToggle(object sender, RoutedEventArgs e)
            => SetDetailCollapsed(!_detailCollapsed);

        private void SetDetailCollapsed(bool collapsed)
        {
            _detailCollapsed = collapsed;
            DetailScroll.Visibility = _detailCollapsed
                ? Visibility.Collapsed : Visibility.Visible;
            DetailToggle.Content = _detailCollapsed ? "展开" : "收起";
            DetailToggle.IsChecked = !_detailCollapsed;
        }

        private void OnClose(object sender, System.Windows.RoutedEventArgs e) => Close();
    }
}
