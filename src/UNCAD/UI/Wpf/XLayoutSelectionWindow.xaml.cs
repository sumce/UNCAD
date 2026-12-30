using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using UNCAD.Core.Dwg;
using UNCAD.Core.Text;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    /// <summary>选择树的节点：机台（有子）或回路（叶子），占位节点不可勾选。</summary>
    public sealed class XLayoutSelectionNode : INotifyPropertyChanged
    {
        private string _header = "";
        private bool _isChecked;
        private bool _isExpanded;

        internal XLayoutSelectionNode(string header, string machineId, string deviceName,
            bool isPlaceholder, XLayoutFrameItem item = null, string detail = "")
        {
            Header = header;
            MachineId = machineId ?? "";
            DeviceName = deviceName ?? "";
            IsPlaceholder = isPlaceholder;
            Item = item;
            Detail = detail ?? "";
            Children = new ObservableCollection<XLayoutSelectionNode>();
        }

        /// <summary>D-057：叶子标题后的一行次要信息（“上游 X · 图框 h”）。</summary>
        public string Detail { get; }
        public bool ShowDetail => Detail.Length > 0;
        public string AccessibleName => Item == null ? Header
            : "机台 " + MachineId + "，回路 " + (DeviceName.Length > 0 ? DeviceName : Header)
                + (Detail.StartsWith("上游 ", StringComparison.Ordinal) ? "，" : "，上游未记录，")
                + Detail;

        public string Header
        {
            get { return _header; }
            set
            {
                if (_header == value) return;
                _header = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(AccessibleName));
            }
        }

        public string MachineId { get; }
        public string DeviceName { get; }

        /// <summary>该叶子对应的图框。2026-11-04 修复：重复图框（同机台同回路）
        /// 各自持有自己的 item——旧实现按机台+回路名反查，重复图框永远映射到
        /// 第一个 item，取消勾选任一叶子都清不掉另一个。机台/占位节点为 null。</summary>
        public XLayoutFrameItem Item { get; }

        /// <summary>占位节点（如"没有匹配"提示）不承载回路、不可勾选。</summary>
        public bool IsPlaceholder { get; }

        public bool ShowCheckBox => !IsPlaceholder;

        public ObservableCollection<XLayoutSelectionNode> Children { get; }

        public bool IsChecked
        {
            get { return _isChecked; }
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                OnPropertyChanged();
                CheckChanged?.Invoke(this);
            }
        }

        public bool IsExpanded
        {
            get { return _isExpanded; }
            set
            {
                if (_isExpanded == value) return;
                _isExpanded = value;
                OnPropertyChanged();
                ExpandedChanged?.Invoke(this, value);
            }
        }

        internal event Action<XLayoutSelectionNode> CheckChanged;
        internal event Action<XLayoutSelectionNode, bool> ExpandedChanged;
        public event PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// XLAYOUT 排版前的机台/回路选择窗（3.0 WPF 版，D-038，P2 工作台模式）。
    /// 左侧是"机台 → 回路"两级树，都带复选框；顶部筛选框支持空格/逗号分隔
    /// 多个关键词（默认智能组合，匹配机台ID、回路名和上游编号）；
    /// 排列方案下拉选择本次排版的行序策略（D-045），选择会记住下次默认。
    /// #46：**搜索只过滤列表显示，不决定勾选/排版范围**——打开窗口时
    /// 默认不勾选任何回路，由用户显式勾选；勾选状态跨关键词/搜索保留；点「确定」
    /// 时以全部已勾选回路为准（不与被当前搜索隐藏的勾选取交集）。
    /// </summary>
    public sealed partial class XLayoutSelectionWindow : FluentWindow
    {
        /// <summary>用户点了"确定"为 true；关闭/取消/Esc 一律 false。</summary>
        public bool Confirmed { get; private set; }

        /// <summary>确定后参与排版的回路（全部已勾选，与当前搜索过滤无关）。</summary>
        public IReadOnlyList<XLayoutFrameItem> SelectedItems { get; private set; }
            = Array.Empty<XLayoutFrameItem>();

        /// <summary>
        /// 「导入清单」回调（Features 注入，D-055）：文件对话框与 Excel/CSV 解析
        /// 都在 Features 完成（UI 不读文件），窗口只消费结果——预勾选 + 摘要。
        /// </summary>
        public Func<XLayoutFilterImportResult> ImportListRequested { get; set; }

        /// <summary>已导入的清单（确认后由 Features 取走用于结果导出）；未导入为 null。</summary>
        public XLayoutFilterList ImportedFilter { get; private set; }

        /// <summary>用户选择的排列方案（D-045）；未动下拉时 = 构造传入的初始值。</summary>
        public XLayoutArrangeMode ArrangeMode => ArrangeModeBox.SelectedValue is XLayoutArrangeMode mode
            ? mode : XLayoutArrangeMode.MachineReadiness;

        /// <summary>当前筛选关键词（调试/测试用）。</summary>
        public IReadOnlyList<string> Terms => _terms;

        /// <summary>可见（命中筛选）的回路数量。</summary>
        public int VisibleCircuitCount => CountVisibleItems();

        /// <summary>树控件（测试用）。</summary>
        internal TreeView Tree => SelectionTree;

        /// <summary>顶层（机台/占位）节点（测试用）。</summary>
        internal ObservableCollection<XLayoutSelectionNode> Roots => _roots;

        private readonly List<XLayoutFrameItem> _items;
        private readonly HashSet<XLayoutFrameItem> _checked
            = new HashSet<XLayoutFrameItem>();
        private readonly ObservableCollection<XLayoutSelectionNode> _roots
            = new ObservableCollection<XLayoutSelectionNode>();
        private readonly DispatcherTimer _filterTimer;
        private IReadOnlyList<string> _terms = Array.Empty<string>();
        // 3.2.0.9：已知机台号全集——筛选词恰好是完整机台号时按精确匹配
        //（粘贴 ID 清单不再把同号异组的 PSP/OHVC 双胞胎按子串捞进来）。
        private readonly IReadOnlyList<string> _knownMachineIds;
        private readonly List<IGrouping<string, XLayoutFrameItem>> _machines;
        private readonly Dictionary<XLayoutFrameItem, XLayoutUpstreamResolution> _upstreams
            = new Dictionary<XLayoutFrameItem, XLayoutUpstreamResolution>();
        private bool _suppressCascade;
        private readonly IReadOnlyDictionary<string, string> _regionByMachine;
        /// <summary>XL-007：台账对照（上游解析/清单预勾选与排列、报表同口径）；可为空。</summary>
        private readonly XLayoutArrangeContext _upstreamContext;
        private string _selectedRegion = "";
        private XLayoutFilterMode _filterMode = XLayoutFilterMode.Smart;
        // 0 = 全部，1 = 仅已选，2 = 仅未选
        private int _checkStateFilter;
        private bool _initialized;

        public XLayoutSelectionWindow(IReadOnlyList<XLayoutFrameItem> items,
            Core.Dwg.XLayoutArrangeMode arrangeMode
                = Core.Dwg.XLayoutArrangeMode.MachineReadiness,
            IReadOnlyDictionary<string, string> regionByMachine = null,
            XLayoutArrangeContext arrangeContext = null)
        {
            _items = (items ?? Array.Empty<XLayoutFrameItem>())
                .Where(item => item != null).ToList();
            // 3.2.0.10：按台账 U_区域 筛选（key=归一化机台号）。无区域数据时
            // 区域下拉整体隐藏，窗口行为与旧版完全一致。
            _regionByMachine = regionByMachine;
            _upstreamContext = arrangeContext ?? XLayoutArrangeContext.Empty;
            _knownMachineIds = _items
                .Select(item => (item.MachineId ?? "").Trim())
                .Where(id => id.Length > 0).Distinct()
                .ToList();
            // 输入项和台账对照在窗口生命周期内固定。搜索、切换区域和状态筛选
            // 都复用同一机台分组和上游判定，保留每个重复框自己的 item。
            _machines = _items.GroupBy(item => (item.MachineId ?? "").Trim(),
                    IdentityTextNormalizer.Comparer)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (XLayoutFrameItem item in _items)
                _upstreams[item] = XLayoutUpstreamResolver.Resolve(_upstreamContext, item);
            // #46：打开窗口默认不勾选任何回路——搜索只是查看，勾选必须由用户操作
            // 复选框完成（旧实现预勾选全部回路，搜索后看起来像“搜索即选中”）。
            _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _filterTimer.Tick += (sender, args) =>
            {
                _filterTimer.Stop();
                ApplyFilter(FilterBox.Text);
            };
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            // 设计宽度只有 840，工具栏可以换行。高度不足时才收起帮助行，
            // 保持常规桌面上的匹配数量和语法提示，不重建树或丢失输入。
            string subtitle = LayoutFrame.Subtitle;
            void AdaptHeight(double height)
            {
                bool compact = height > 0 && height < 610;
                if (LayoutFrame.IsCompact == compact) return;
                LayoutFrame.IsCompact = compact;
                LayoutFrame.Subtitle = compact ? "" : subtitle;
                SyntaxRow.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                SearchPanel.Padding = compact ? new Thickness(8, 4, 8, 4)
                    : new Thickness(12, 10, 12, 10);
                SearchPanel.Margin = new Thickness(0, 0, 0, compact ? 4 : 10);
                WarningHost.MaxHeight = compact ? 50 : 100;
            }
            SizeChanged += (sender, args) => AdaptHeight(args.NewSize.Height);
            AdaptHeight(Height);
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    FilterBox.Focus();
                    FilterBox.SelectAll();
                    args.Handled = true;
                }
            };
            DataObject.AddPastingHandler(FilterBox, OnFilterBoxPasting);
            PopulateArrangeModes(arrangeMode);
            PopulateRegionBox();
            _initialized = true;
            RebuildTree("");
            UpdateSelectionCount();
            Loaded += (sender, args) => FilterBox.Focus();
            Closed += (sender, args) => _filterTimer.Stop();
        }

        /// <summary>
        /// 全部已勾选的回路（树的权威输出：XLAYOUT 只重排这些）。
        /// #46：搜索/区域/仅已选等只是列表显示过滤，不参与这里的取舍——被当前
        /// 搜索隐藏的已勾选回路同样参与排版；勾选状态只能由用户操作复选框改变。
        /// </summary>
        public IReadOnlyList<XLayoutFrameItem> ComputeSelectedItems()
        {
            return _items.Where(item => _checked.Contains(item)).ToList();
        }

        private bool CheckStateAllows(XLayoutFrameItem item)
        {
            if (_checkStateFilter == 1) return _checked.Contains(item);
            if (_checkStateFilter == 2) return !_checked.Contains(item);
            return true;
        }

        internal void ApplyFilterMode(XLayoutFilterMode mode)
        {
            _filterMode = mode;
            if (MatchModeBox != null)
            {
                int targetIndex = mode == XLayoutFilterMode.AllTerms ? 1
                    : mode == XLayoutFilterMode.AnyTerm ? 2 : 0;
                if (MatchModeBox.SelectedIndex != targetIndex)
                    MatchModeBox.SelectedIndex = targetIndex;
            }
            RebuildTree(FilterBox?.Text ?? "");
            UpdateSelectionCount();
        }

        internal void ApplyCheckStateFilter(int state)
        {
            _checkStateFilter = state;
            if (StateAllRadio != null && state == 0) StateAllRadio.IsChecked = true;
            else if (StateCheckedRadio != null && state == 1) StateCheckedRadio.IsChecked = true;
            else if (StateUncheckedRadio != null && state == 2) StateUncheckedRadio.IsChecked = true;
            RebuildTree(FilterBox?.Text ?? "");
            UpdateSelectionCount();
        }

        // ---------- 区域筛选（3.2.0.10，台账 U_区域） ----------

        private void PopulateRegionBox()
        {
            if (_regionByMachine == null || _regionByMachine.Count == 0) return;
            var counts = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (XLayoutFrameItem item in _items)
            {
                if (!TryGetRegion(item.MachineId, out string region)
                    || region.Length == 0) continue;
                counts[region] = counts.TryGetValue(region, out int value) ? value + 1 : 1;
            }
            if (counts.Count == 0) return;
            RegionBox.Items.Add("全部区域");
            foreach (KeyValuePair<string, int> pair in
                     counts.OrderByDescending(pair => pair.Value))
                RegionBox.Items.Add(pair.Key + " (" + pair.Value + ")");
            RegionBox.SelectedIndex = 0;
            RegionBox.Visibility = System.Windows.Visibility.Visible;
        }

        private bool TryGetRegion(string machineId, out string region)
        {
            region = "";
            if (_regionByMachine == null) return false;
            return _regionByMachine.TryGetValue(
                Core.Text.IdentityTextNormalizer.Key(machineId ?? ""), out region);
        }

        /// <summary>区域是否放行该机台：未选区域（=全部）放行；选了区域则要求
        /// 台账登记一致（未登记/空区域的机台在选择具体区域时隐藏）。</summary>
        internal bool RegionAllows(string machineId)
        {
            if (_regionByMachine == null || _selectedRegion.Length == 0) return true;
            return TryGetRegion(machineId, out string region)
                && string.Equals(region, _selectedRegion, StringComparison.OrdinalIgnoreCase);
        }

        private void OnRegionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (RegionBox.SelectedItem is string choice)
            {
                int cut = choice.IndexOf(" (", StringComparison.Ordinal);
                _selectedRegion = choice == "全部区域" || cut <= 0
                    ? "" : choice.Substring(0, cut);
            }
            RebuildTree(FilterBox.Text);
            UpdateSelectionCount();
        }

        /// <summary>测试/外部驱动：直接选择区域（值形如 "AMHS" 或 "全部区域"）。</summary>
        internal void ApplyRegion(string regionName)
        {
            if (RegionBox.Items.Count == 0) return;
            for (int index = 0; index < RegionBox.Items.Count; index++)
            {
                if (!(RegionBox.Items[index] is string choice)) continue;
                int cut = choice.IndexOf(" (", StringComparison.Ordinal);
                string value = cut <= 0 ? choice : choice.Substring(0, cut);
                if (string.Equals(value, regionName,
                        StringComparison.OrdinalIgnoreCase)
                    || choice == regionName)
                {
                    RegionBox.SelectedIndex = index;
                    return;
                }
            }
        }

        /// <summary>直接应用筛选，回车、计时器和批量操作共用同一份可见范围。</summary>
        internal void ApplyFilter(string text)
        {
            if (FilterBox.Text != (text ?? "")) FilterBox.Text = text ?? "";
            RebuildTree(text);
            UpdateSelectionCount();
        }

        private void FlushPendingFilter()
        {
            if (_filterTimer.IsEnabled) ApplyFilter(FilterBox.Text);
        }

        /// <summary>只把当前可见（命中筛选）的回路设为勾选/取消；隐藏项不受影响。</summary>
        internal void SetVisibleChecked(bool value)
            => ChangeVisibleSelection(value);

        private void ChangeVisibleSelection(bool? value)
        {
            // 先应用刚键入的条件，再固定本次操作的行。仅已选/仅未选视图必须
            // 等这一批全部勾完再重建，避免在迭代期间逐条消失或影响隐藏项。
            FlushPendingFilter();
            var visible = _roots.SelectMany(machine => machine.Children).ToArray();
            _suppressCascade = true;
            try
            {
                foreach (XLayoutSelectionNode circuit in visible)
                {
                    circuit.IsChecked = value ?? !circuit.IsChecked;
                    if (circuit.IsChecked) _checked.Add(circuit.Item);
                    else _checked.Remove(circuit.Item);
                }
                foreach (XLayoutSelectionNode machine in _roots)
                    if (!machine.IsPlaceholder) SyncMachineCheckState(machine);
            }
            finally { _suppressCascade = false; }
            RefreshAfterSelection();
        }

        private void RefreshAfterSelection()
        {
            if (_checkStateFilter != 0 || _filterTimer.IsEnabled) RebuildTree(FilterBox.Text);
            UpdateSelectionCount();
        }

        // ---------- 树构建 ----------

        private void RebuildTree(string filterText)
        {
            _filterTimer.Stop();
            foreach (XLayoutSelectionNode node in _roots)
                Unwire(node);
            _roots.Clear();
            _terms = XLayoutSelectionFilter.SplitTerms(filterText);
            var matches = XLayoutSelectionFilter.PrepareCircuitFilter(_terms,
                _knownMachineIds, _filterMode);
            foreach (IGrouping<string, XLayoutFrameItem> machine in _machines)
            {
                // 树节点展示与 ComputeSelectedItems() 严格同口径（再叠加仅已选/仅未选视图过滤），
                // 彻底消除“树上没过滤掉 !排除词，确认时却静默丢弃”的问题。
                if (!RegionAllows(machine.Key)) continue;
                List<XLayoutFrameItem> shown = machine
                    .Where(item => CheckStateAllows(item) && matches(item.MachineId,
                        item.DeviceName, _upstreams[item].DisplayUpstream))
                    .ToList();
                if (shown.Count == 0) continue;

                TryGetRegion(machine.Key, out string regionLabel);
                string header = (regionLabel ?? "").Length == 0
                    ? machine.Key + "（" + shown.Count + " 个回路）"
                    : regionLabel + " · " + machine.Key + "（" + shown.Count + " 个回路）";
                var machineNode = new XLayoutSelectionNode(
                    header,
                    machine.Key, "", false);
                // D-057：机台内有同名回路（上游编号不同）时，叶子上带上游编号区分；
                // 没记录上游的同名图框点明“上游未记录”（需 U1F/U1U 指认）。
                var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (XLayoutFrameItem item in shown)
                {
                    string countKey = IdentityTextNormalizer.Key(item.DeviceName ?? "");
                    nameCounts.TryGetValue(countKey, out int count);
                    nameCounts[countKey] = count + 1;
                }
                foreach (XLayoutFrameItem item in shown)
                {
                    string name = (item.DeviceName ?? "").Length == 0
                        ? "(未识别回路)" : item.DeviceName;
                    XLayoutUpstreamResolution resolution = _upstreams[item];
                    if (nameCounts.TryGetValue(IdentityTextNormalizer.Key(item.DeviceName ?? ""),
                            out int sameName) && sameName > 1)
                    {
                        if (resolution.DisplayUpstream.Length > 0)
                            name += "（上游 " + resolution.DisplayUpstream
                                + (resolution.IsPending ? "，待确认" : "") + "）";
                        else
                            name += resolution.IsPending
                                ? "（上游未记录，待确认）" : "（上游未记录）";
                    }
                    string upstream = Core.Fill.CircuitIdentityKey.UpstreamDisplay(
                        resolution.DisplayUpstream);
                    string conflictHint = resolution.IsConflict
                        ? "（台账要求 " + resolution.LedgerUpstream + "）" : "";
                    var circuitNode = new XLayoutSelectionNode(
                        name,
                        item.MachineId, item.DeviceName, false, item,
                        (upstream.Length > 0
                            ? "上游 " + upstream + conflictHint + "   ·   " : "")
                            + "图框 " + (item.Handle ?? ""))
                    {
                        IsChecked = _checked.Contains(item),
                        IsExpanded = true
                    };
                    circuitNode.CheckChanged += OnNodeCheckChanged;
                    machineNode.Children.Add(circuitNode);
                }
                machineNode.IsChecked = machineNode.Children.All(
                    child => child.IsChecked);
                machineNode.CheckChanged += OnNodeCheckChanged;
                machineNode.IsExpanded = true;
                _roots.Add(machineNode);
            }

            if (_roots.Count == 0)
            {
                // 空结果给一个提示节点（不可勾选），并提示模式说明，避免用户不知所措。
                string modeHint = _filterMode == XLayoutFilterMode.AllTerms
                    ? "当前为「全部满足 AND」模式，可尝试切换为「智能组合」或「任一命中 OR」"
                    : "调整筛选关键词或点击右上角「重置」";
                _roots.Add(new XLayoutSelectionNode(
                    "没有匹配的机台/回路（" + modeHint + "）", "", "", true));
            }
            SelectionTree.ItemsSource = _roots;
        }

        private void Unwire(XLayoutSelectionNode node)
        {
            node.CheckChanged -= OnNodeCheckChanged;
            foreach (XLayoutSelectionNode child in node.Children) Unwire(child);
        }

        // ---------- 勾选级联 ----------

        private void OnNodeCheckChanged(XLayoutSelectionNode node)
        {
            if (_suppressCascade || node.IsPlaceholder) return;
            if (_filterTimer.IsEnabled)
            {
                // 输入后立即勾选机台时，只级联到新条件下仍显示的回路。
                FlushPendingFilter();
                XLayoutSelectionNode target = node.Item == null
                    ? _roots.FirstOrDefault(m => !m.IsPlaceholder
                        && IdentityTextNormalizer.Equals(m.MachineId, node.MachineId))
                    : _roots.SelectMany(m => m.Children).FirstOrDefault(c => c.Item == node.Item);
                if (target != null) target.IsChecked = node.IsChecked;
                return;
            }
            if (node.Children.Count > 0)
            {
                // 机台节点：勾选状态向子回路级联。级联期间抑制子节点事件、
                // 由本分支直接维护勾选集合——否则第一个子节点的回同步会把
                // 机台翻回去，打断剩余子节点的级联（重入 bug）。
                _suppressCascade = true;
                try
                {
                    foreach (XLayoutSelectionNode child in node.Children)
                    {
                        child.IsChecked = node.IsChecked;
                        XLayoutFrameItem item = child.Item;
                        if (node.IsChecked) _checked.Add(item);
                        else _checked.Remove(item);
                    }
                }
                finally { _suppressCascade = false; }
            }
            else
            {
                // 回路节点：同步勾选集合并向上推导机台状态。
                XLayoutSelectionNode machine = FindParentNode(node);
                XLayoutFrameItem item = node.Item;
                if (node.IsChecked) _checked.Add(item);
                else _checked.Remove(item);
                if (machine != null) SyncMachineCheckState(machine);
            }
            RefreshAfterSelection();
        }

        private void SyncMachineCheckState(XLayoutSelectionNode machine)
        {
            bool all = machine.Children.All(child => child.IsChecked);
            if (machine.IsChecked != all)
            {
                // 自动回同步不是用户操作：必须抑制级联。否则机台翻为未选会再次
                // 进入机台分支，把全部子回路（含用户未动的兄弟回路）一并取消。
                // 级联只应发生在用户直接点机台复选框时（OnNodeCheckChanged）。
                bool wasSuppressed = _suppressCascade;
                _suppressCascade = true;
                try { machine.IsChecked = all; }
                finally { _suppressCascade = wasSuppressed; }
            }
        }

        private XLayoutSelectionNode FindParentNode(XLayoutSelectionNode circuit)
        {
            return _roots.FirstOrDefault(machine => machine.Children.Contains(circuit));
        }

        // ---------- 可见性 ----------

        private int CountVisibleItems()
        {
            return _roots.Sum(machine => machine.Children.Count);
        }

        // ---------- 排列方案（D-045） ----------

        private void PopulateArrangeModes(XLayoutArrangeMode selected)
        {
            // 方案值与下拉顺序解耦。与设置和结果窗共用名称，保留原有分组提示。
            foreach (XLayoutArrangeMode mode in Enum.GetValues(typeof(XLayoutArrangeMode)))
            {
                string suffix = mode == XLayoutArrangeMode.MachineReadiness ? "（完整在前）"
                    : mode == XLayoutArrangeMode.Upstream ? "（同上游一行）" : "";
                ArrangeModeBox.Items.Add(new System.Windows.Controls.ComboBoxItem
                {
                    Tag = mode,
                    Content = XLayoutArrangeModes.DisplayName(mode) + suffix,
                    ToolTip = mode == XLayoutArrangeMode.MachineByUpstream
                        ? MatrixHint.Text : "行内回路按机台 Excel 行顺序排列"
                });
            }
            ArrangeModeBox.SelectedValue = Enum.IsDefined(typeof(XLayoutArrangeMode), selected)
                ? selected : XLayoutArrangeMode.MachineReadiness;
        }

        private void OnArrangeModeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!(ArrangeModeBox.SelectedItem is System.Windows.Controls.ComboBoxItem option)) return;
            MatrixHint.Visibility = option.Tag is XLayoutArrangeMode.MachineByUpstream
                ? Visibility.Visible : Visibility.Collapsed;
            ArrangeModeBox.ToolTip = option.ToolTip;
            System.Windows.Automation.AutomationProperties.SetHelpText(ArrangeModeBox,
                option.ToolTip as string);
        }

        // ---------- 按钮 ----------

        private void OnCheckAll(object sender, System.Windows.RoutedEventArgs e)
            => SetVisibleChecked(true);

        // ---------- 导入清单（D-055） ----------

        private void OnImportList(object sender, System.Windows.RoutedEventArgs e)
        {
            Func<XLayoutFilterImportResult> request = ImportListRequested;
            if (request == null) return;
            XLayoutFilterImportResult result = request();
            if (result == null || result.Cancelled) return;
            if (result.List == null)
            {
                // 解析失败：保留现有勾选不动，错误进提示条。
                WarningBar.Message = result.Error;
                WarningBar.IsOpen = true;
                return;
            }
            ApplyImportedList(result.List);
        }

        /// <summary>
        /// 应用导入清单：命中=勾选、未命中=取消（D-055 预勾选语义——清单不是
        /// 硬过滤，用户可继续手动增删），并显示命中摘要（本次选择范围未命中的条目点名）。
        /// </summary>
        internal void ApplyImportedList(XLayoutFilterList list)
        {
            ImportedFilter = list ?? throw new ArgumentNullException(nameof(list));
            var matched = new HashSet<XLayoutFrameItem>();
            foreach (XLayoutFrameItem item in _items)
                if (ImportedFilter.IsMatched(item, _upstreamContext)) matched.Add(item);
            _suppressCascade = true;
            try
            {
                _checked.Clear();
                foreach (XLayoutFrameItem item in matched) _checked.Add(item);
                foreach (XLayoutSelectionNode machine in _roots)
                {
                    if (machine.IsPlaceholder) continue;
                    foreach (XLayoutSelectionNode circuit in machine.Children)
                        circuit.IsChecked = matched.Contains(circuit.Item);
                    SyncMachineCheckState(machine);
                }
            }
            finally { _suppressCascade = false; }
            ShowImportSummary();
            RefreshAfterSelection();
        }

        private void ShowImportSummary()
        {
            IReadOnlyList<XLayoutFilterMatch> matches =
                ImportedFilter.MatchAll(_items, _upstreamContext);
            var missing = matches.Where(match => !match.Found).ToList();
            // XL-009：这里只核对了本次选择的图框，不能把“选中范围里没有”说成
            // 全图找不到；全图是否存在由结果报表的全图核查范围另行确认。
            string detail = missing.Count == 0 ? "，全部命中"
                : "，本次选择范围未找到 " + missing.Count + "（"
                    + string.Join("、", missing.Take(3).Select(match =>
                        match.Entry.DisplayText))
                    + (missing.Count > 3 ? " 等 " + missing.Count + " 条" : "") + "）";
            WarningBar.Message = "已导入清单 " + ImportedFilter.Entries.Count
                + " 条：命中 " + (matches.Count - missing.Count) + detail
                + "。已按清单预勾选，可继续手动调整。";
            WarningBar.IsOpen = true;
        }

        private void OnUncheckAll(object sender, System.Windows.RoutedEventArgs e)
            => SetVisibleChecked(false);

        private void OnInvert(object sender, System.Windows.RoutedEventArgs e)
            => ChangeVisibleSelection(null);

        private void OnExpandAll(object sender, System.Windows.RoutedEventArgs e)
            => SetAllExpanded(true);

        private void OnCollapseAll(object sender, System.Windows.RoutedEventArgs e)
            => SetAllExpanded(false);

        private void SetAllExpanded(bool expanded)
        {
            FlushPendingFilter();
            foreach (XLayoutSelectionNode machine in _roots)
                machine.IsExpanded = expanded;
        }

        private void OnConfirm(object sender, System.Windows.RoutedEventArgs e)
        {
            FlushPendingFilter();
            // 权威校验：空选择绝不带着 Confirmed 关窗。
            IReadOnlyList<XLayoutFrameItem> selected = ComputeSelectedItems();
            if (selected.Count == 0)
            {
                WarningBar.Message = "至少勾选一个回路再开始排版。";
                WarningBar.IsOpen = true;
                return;
            }
            Confirmed = true;
            SelectedItems = selected;
            Close();
        }

        private void OnCancel(object sender, System.Windows.RoutedEventArgs e)
        {
            Confirmed = false;
            Close();
        }

        // ---------- 筛选 ----------

        private void OnFilterBoxPasting(object sender, DataObjectPastingEventArgs e)
        {
            if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText)) return;
            string raw = e.DataObject.GetData(DataFormats.UnicodeText) as string;
            if (string.IsNullOrEmpty(raw) || (raw.IndexOf('\n') < 0 && raw.IndexOf('\r') < 0 && raw.IndexOf('\t') < 0))
                return;
            // 多行 Excel/文本清单粘贴时，自动把换行/制表符展开为空格，避免单行 TextBox 在首行被截断。
            string flattened = string.Join(" ", XLayoutSelectionFilter.SplitTerms(raw));
            e.CancelCommand();
            int caret = FilterBox.SelectionStart;
            int len = FilterBox.SelectionLength;
            string current = FilterBox.Text ?? "";
            string next = current.Substring(0, caret) + flattened + current.Substring(caret + len);
            FilterBox.Text = next;
            FilterBox.CaretIndex = Math.Min(next.Length, caret + flattened.Length);
        }

        private void OnMatchModeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_initialized) return;
            switch (MatchModeBox.SelectedIndex)
            {
                case 1: _filterMode = XLayoutFilterMode.AllTerms; break;
                case 2: _filterMode = XLayoutFilterMode.AnyTerm; break;
                default: _filterMode = XLayoutFilterMode.Smart; break;
            }
            RebuildTree(FilterBox.Text);
            UpdateSelectionCount();
        }

        private void OnCheckStateFilterChanged(object sender, RoutedEventArgs e)
        {
            if (!_initialized) return;
            _checkStateFilter = StateCheckedRadio.IsChecked == true ? 1
                : StateUncheckedRadio.IsChecked == true ? 2 : 0;
            RebuildTree(FilterBox.Text);
            UpdateSelectionCount();
        }

        private void OnClearFilters(object sender, RoutedEventArgs e)
        {
            _filterTimer.Stop();
            _initialized = false;
            try
            {
                FilterBox.Text = "";
                _selectedRegion = "";
                if (RegionBox.Items.Count > 0) RegionBox.SelectedIndex = 0;
                _checkStateFilter = 0;
                StateAllRadio.IsChecked = true;
            }
            finally { _initialized = true; }
            ApplyFilter("");
        }

        private void OnFilterTextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_initialized) return;
            _filterTimer.Stop();
            _filterTimer.Start();
        }

        private void OnFilterKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                _filterTimer.Stop();
                ApplyFilter(FilterBox.Text);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && HasActiveFilter())
            {
                OnClearFilters(sender, e);
                e.Handled = true;
            }
        }

        private bool HasActiveFilter()
            => (_terms != null && _terms.Count > 0)
               || !string.IsNullOrWhiteSpace(FilterBox?.Text)
               || _selectedRegion.Length > 0
               || _checkStateFilter != 0;

        private void UpdateSelectionCount()
        {
            // #46：勾选集合是排版范围的唯一依据；这里只统计当前列表里可见的
            // 已勾选数量，用于提示“还有多少已勾选回路被当前搜索隐藏”。
            int selected = _checked.Count;
            int visibleChecked = _roots.Where(root => !root.IsPlaceholder)
                .SelectMany(root => root.Children)
                .Count(child => child.IsChecked);
            int hiddenChecked = Math.Max(0, selected - visibleChecked);
            int visibleMachines = _roots.Count(r => !r.IsPlaceholder);
            int visibleCircuits = CountVisibleItems();

            if (FilterStatsText != null)
                FilterStatsText.Text = "显示 " + visibleMachines + " 台 / " + visibleCircuits + " 个回路";
            CheckAllButton.Content = "全选当前 " + visibleCircuits + " 条";
            UncheckAllButton.Content = "取消当前 " + visibleCircuits + " 条";
            InvertButton.Content = "反选当前";
            ConfirmButton.Content = selected > 0 ? "排版 " + selected + " 框" : "开始排版";
            if (ClearFilterButton != null)
                ClearFilterButton.IsEnabled = HasActiveFilter();

            if (selected == 0)
                SelectionCountText.Text = "尚未勾选回路（共 " + _items.Count
                    + " 个）；请勾选要排版的回路";
            else if (hiddenChecked > 0)
                SelectionCountText.Text = "已勾选 " + selected + " / " + _items.Count
                    + " 个回路，当前可见 " + visibleChecked + " 个。另有 "
                    + hiddenChecked + " 个已勾选回路不在当前筛选中，仍会参与排版。";
            else
                SelectionCountText.Text = "已勾选 " + selected + " / " + _items.Count + " 个回路";
        }
    }
}
