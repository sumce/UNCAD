using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Fill;

namespace UNCAD.Core.Dwg
{
    /// <summary>XLAYOUT 机台标签三色状态（2026-11-02 现场口径）：
    /// 绿=完整无异常；黄=完整但有重复、待确认或未知；红=缺回路。</summary>
    public enum XLayoutLabelStatus
    {
        Complete,
        Warning,
        Missing
    }

    /// <summary>图框外围的提示类别。行首机台标签继续使用 XLayoutLabelStatus。</summary>
    public enum XLayoutMarkerKind
    {
        None,
        Duplicate,
        Pending,
        UpstreamConflict
    }

    /// <summary>统计窗和 CAD 提示框共用同一份参与图框诊断。</summary>
    public sealed class XLayoutFrameRow
    {
        public string Handle { get; set; } = "";
        public string CircuitName { get; set; } = "";
        /// <summary>展示的上游编号：优先图框实际记录，其次台账要求（XL-007）。</summary>
        public string UpstreamId { get; set; } = "";
        /// <summary>XL-007：台账要求的上游编号（未配置/无基准时为空）。</summary>
        public string LedgerUpstreamId { get; set; } = "";
        /// <summary>XL-007：上游编号来源（图框记录 / 台账 / 一致 / 冲突 / 待确认 / 未记录）。</summary>
        public XLayoutUpstreamSource UpstreamSource { get; set; }
        /// <summary>XL-007：图框记录与台账要求的上游不一致。</summary>
        public bool UpstreamConflict { get; set; }
        /// <summary>XL-007：冲突或待确认的说明（无异常时为空）。</summary>
        public string UpstreamNote { get; set; } = "";
        public string State { get; set; } = "";
        public XLayoutMarkerKind MarkerKind { get; internal set; }

        internal static XLayoutFrameRow From(XLayoutFrameItem item, XLayoutUpstreamResolution resolution)
        {
            return new XLayoutFrameRow
            {
                Handle = item.Handle ?? "",
                CircuitName = item.DeviceName ?? "",
                // 图框自己没记上游时，用台账唯一回路名的上游；台账不可用
                // 或未登记时保留图框明文；冲突时保留图框实际并标明来源。
                UpstreamId = resolution.DisplayUpstream,
                LedgerUpstreamId = resolution.LedgerUpstream,
                UpstreamSource = resolution.Source,
                UpstreamConflict = resolution.IsConflict,
                UpstreamNote = resolution.Note
            };
        }

        public string UpstreamSourceText => XLayoutUpstreamResolution.SourceTextOf(
            UpstreamSource, UpstreamId, LedgerUpstreamId);
    }

    /// <summary>XLAYOUT 按机台汇总的排版结果（一行一个机台）。
    /// 2026-11-04 从 UI/Wpf/XLayoutSummaryWindow.xaml.cs 下沉到 Core/Dwg：
    /// 标签颜色判定是 Features 绘图要消费的业务规则，不得驻留窗体层。</summary>
    public sealed class XLayoutMachineSummary
    {
        public XLayoutMachineSummary(string machineId)
        {
            MachineId = machineId ?? "";
        }

        public string MachineId { get; }
        public int CircuitCount { get; set; }
        public int ExpectedCircuitCount { get; set; }
        public int DuplicateCircuitCount { get; set; }
        /// <summary>含已配对框和重复框，按图框去重。三张同一回路只多出两张。</summary>
        public int DuplicateInvolvedFrameCount { get; private set; }
        /// <summary>应有回路里本次没见到的数量（红“缺回路”的唯一判据）。</summary>
        public int MissingCircuitCount { get; set; }
        /// <summary>图纸上有、Excel 基准里没有的回路数量（黄，不算缺）。</summary>
        public int ExtraCircuitCount { get; set; }
        /// <summary>
        /// D-057：机台内有同名回路，而图框没有可用的回路身份键（未记录上游
        /// 编号），无法判定对应哪一条。黄——先做 U1F/U1U 指认，不是补画。
        /// </summary>
        public int UnresolvedCircuitCount { get; set; }
        /// <summary>
        /// XL-007：图框记录的上游编号与台账要求不一致的图框数量。不静默覆盖
        /// 图框实际：排列按图框记录分组，台账要求值在详情/报表里显式列出。
        /// </summary>
        public int UpstreamConflictCount { get; set; }
        public bool StatusKnown { get; set; }
        public bool IsComplete { get; set; }
        public List<string> MissingCircuitNames { get; } = new List<string>();
        public List<string> ExtraCircuitNames { get; } = new List<string>();
        public List<string> UnresolvedCircuitNames { get; } = new List<string>();
        /// <summary>XL-007：上游冲突说明（图框句柄 + 图框记录值 + 台账要求值）。</summary>
        public List<string> UpstreamConflictNames { get; } = new List<string>();
        /// <summary>重复图框说明（回路名 + 本框/被重复框的句柄）。</summary>
        public List<string> DuplicateCircuitNames { get; } = new List<string>();
        /// <summary>本次参与排版的图框明细。</summary>
        public List<XLayoutFrameRow> Frames { get; } = new List<XLayoutFrameRow>();

        /// <summary>本次参与排版的图框里带上游编号的张数（详情条提示用）。</summary>
        public int FramesWithUpstream => Frames.Count(frame => frame.UpstreamId.Length > 0);

        public string StatusText
        {
            get
            {
                var parts = new List<string>();
                if (!StatusKnown) parts.Add("未判断");
                if (UnresolvedCircuitCount > 0) parts.Add("待确认 " + UnresolvedCircuitCount);
                if (UpstreamConflictCount > 0) parts.Add("上游冲突 " + UpstreamConflictCount);
                if (MissingCircuitCount > 0) parts.Add("缺少回路 " + MissingCircuitCount);
                if (ExtraCircuitCount > 0) parts.Add("多出回路 " + ExtraCircuitCount);
                if (DuplicateCircuitCount > 0)
                    parts.Add("重复 " + DuplicateCircuitCount
                        + (DuplicateInvolvedFrameCount > 0
                            ? "，涉及 " + DuplicateInvolvedFrameCount + " 张" : ""));
                if (parts.Count > 0) return string.Join(" · ", parts);
                return IsComplete ? "完整" : "缺少回路";
            }
        }

        /// <summary>详情（统计窗“详情”列与日志共用）：缺少/多出/待确认/重复各最多
        /// 列 5 条，超出折叠为“等 N 个”；全量名单见对应 *Names 列表。</summary>
        public string DetailText
        {
            get
            {
                var parts = new List<string>();
                if (!StatusKnown) parts.Add("无 Excel 基准");
                if (MissingCircuitCount > 0)
                    parts.Add("缺 " + Brief(MissingCircuitNames, MissingCircuitCount));
                if (ExtraCircuitCount > 0)
                    parts.Add("多 " + Brief(ExtraCircuitNames, ExtraCircuitCount));
                if (UnresolvedCircuitCount > 0)
                    parts.Add("待确认 " + Brief(UnresolvedCircuitNames, UnresolvedCircuitCount));
                if (UpstreamConflictCount > 0)
                    parts.Add(Brief(UpstreamConflictNames, UpstreamConflictCount));
                if (DuplicateCircuitCount > 0)
                    // 重复图框说明可能没逐条给出（手工汇总）：那时只报处数。
                    parts.Add(DuplicateCircuitNames.Count == 0
                        ? "重复 " + DuplicateCircuitCount + " 处"
                        : "重复 " + Brief(DuplicateCircuitNames, DuplicateCircuitCount));
                return string.Join("；", parts);
            }
        }

        private static string Brief(List<string> names, int total)
        {
            const int shown = 5;
            List<string> pick = names.Take(shown).ToList();
            string text = string.Join("、", pick);
            return total > pick.Count ? text + " 等 " + total + " 个" : text;
        }

        /// <summary>标签颜色判定（纯逻辑，可单测）：红只表示“应有回路缺失”
        /// （MissingCircuitCount &gt; 0）；未知、重复、多出都是警告黄；其余完整绿。
        /// 旧实现先判 IsComplete（其中已含“无重复”条件），重复机台会掉进红色
        /// “缺回路”，与 XSTS 按去重集合比对的结论相反（2026-11-03 修复）。
        /// D-057：同名回路待确认一律黄——图框已经画了，缺的是上游编号，
        /// 指引用户去做 U1F/U1U 指认而不是补画。</summary>
        public XLayoutLabelStatus LabelStatus
        {
            get
            {
                if (!StatusKnown || UnresolvedCircuitCount > 0
                    || UpstreamConflictCount > 0)
                    return XLayoutLabelStatus.Warning;
                if (IsComplete) return XLayoutLabelStatus.Complete;
                return MissingCircuitCount > 0
                    || (ExtraCircuitCount == 0 && DuplicateCircuitCount == 0)
                        ? XLayoutLabelStatus.Missing
                        : XLayoutLabelStatus.Warning;
            }
        }

        /// <summary>
        /// D-057：用统一配对结果（<see cref="CircuitMatcher"/>）填充机台统计。
        /// frames = 本次参与排版的图框（与配对时的 drawn 一一对应）。
        /// </summary>
        public void Apply(CircuitMatchResult match, IEnumerable<XLayoutFrameRow> frames)
        {
            if (match == null) return;
            Frames.Clear();
            MissingCircuitNames.Clear();
            ExtraCircuitNames.Clear();
            UnresolvedCircuitNames.Clear();
            UpstreamConflictNames.Clear();
            DuplicateCircuitNames.Clear();
            Frames.AddRange(frames ?? Enumerable.Empty<XLayoutFrameRow>());
            CircuitCount = Frames.Count;

            // 只使用配对器给出的关联。不能按回路名把其他合法的上游一起圈入。
            var involved = new HashSet<CircuitSelection>();
            var pending = new HashSet<CircuitSelection>(match.Unresolved);
            var surplus = new HashSet<CircuitSelection>();
            foreach (CircuitDuplicate duplicate in match.Duplicates)
            {
                if (!duplicate.Certain)
                {
                    // 无基准且无上游，仅能证明同名。两端都需要核实。
                    pending.Add(duplicate.Drawn);
                    if (duplicate.Original != null) pending.Add(duplicate.Original);
                    continue;
                }
                surplus.Add(duplicate.Drawn);
                involved.Add(duplicate.Drawn);
                if (duplicate.Original != null) involved.Add(duplicate.Original);
                else
                {
                    // 确定数量超额，但同名回路已各有合法图框，不能猜测是哪张的副本。
                    pending.Add(duplicate.Drawn);
                    UnresolvedCircuitNames.Add("图框 " + duplicate.Drawn.Handle + " "
                        + duplicate.Drawn.CircuitName + " 的对应上游待确认");
                }
            }
            DuplicateCircuitCount = surplus.Count;
            DuplicateInvolvedFrameCount = involved.Count;
            var extra = new HashSet<CircuitSelection>(match.Extra);
            var drawnByHandle = new Dictionary<string, CircuitSelection>(
                System.StringComparer.OrdinalIgnoreCase);
            foreach (CircuitSelection item in match.Selected)
                if (!string.IsNullOrEmpty(item.Handle)) drawnByHandle[item.Handle] = item;
            foreach (XLayoutFrameRow frame in Frames)
            {
                drawnByHandle.TryGetValue(frame.Handle ?? "", out CircuitSelection drawn);
                bool duplicate = involved.Contains(drawn);
                bool unresolved = pending.Contains(drawn);
                // 一张图只画一圈。明细保留叠加的原因，不能让重复遮住上游冲突。
                frame.MarkerKind = frame.UpstreamConflict ? XLayoutMarkerKind.UpstreamConflict
                    : unresolved ? XLayoutMarkerKind.Pending
                    : duplicate ? XLayoutMarkerKind.Duplicate : XLayoutMarkerKind.None;
                frame.State = duplicate ? (surplus.Contains(drawn) ? "重复" : "重复组")
                    : extra.Contains(drawn) ? "多出" : match.HasBaseline ? "已核实" : "无基准";
                if (unresolved) frame.State = duplicate ? "待确认 · 重复" : "待确认";
                if (unresolved && !match.HasBaseline)
                {
                    // 此时上游解析器没有台账可用，只有整组配对后才知道两端都待确认。
                    frame.UpstreamSource = XLayoutUpstreamSource.Pending;
                    frame.UpstreamNote = "无台账基准，同名回路待确认";
                }
                if (frame.UpstreamConflict)
                {
                    frame.State = duplicate ? "上游冲突 · " + frame.State : "上游冲突";
                    UpstreamConflictNames.Add("图框 " + (frame.Handle ?? "") + " 上游冲突（图框记录 "
                        + (string.IsNullOrEmpty(frame.UpstreamId) ? "—" : frame.UpstreamId)
                        + "，台账要求 "
                        + (string.IsNullOrEmpty(frame.LedgerUpstreamId) ? "—" : frame.LedgerUpstreamId)
                        + "）");
                }
            }
            UpstreamConflictCount = UpstreamConflictNames.Count;

            foreach (CircuitDuplicate duplicate in match.Duplicates)
            {
                if (!duplicate.Certain) continue;
                CircuitSelection drawn = duplicate.Drawn;
                string text = "图框 " + (drawn.Handle ?? "") + " "
                    + CircuitMatchText.Circuit(drawn, match.ExpectedNameCounts
                        .TryGetValue(CircuitMatchResult.NameKey(drawn.CircuitName), out int names)
                        && names > 1);
                if (duplicate.Original == null)
                    text += "（同名回路已全部上图，多出此框，对应上游待确认）";
                else text += "（与图框 " + duplicate.Original.Handle + " 重复）";
                DuplicateCircuitNames.Add(text);
            }
            StatusKnown = match.HasBaseline;
            ExpectedCircuitCount = StatusKnown ? match.Expected.Count : 0;
            MissingCircuitCount = CircuitMatchText.MissingCount(match);
            ExtraCircuitCount = match.Extra.Count;
            UnresolvedCircuitCount = pending.Count;
            UnresolvedCircuitNames.AddRange(CircuitMatchText.Unresolved(match));
            if (!StatusKnown)
            {
                IsComplete = false;
                return;
            }
            // 通用整机校验会把所有未核实项列在缺项里。排版窗已有“待确认”一栏，
            // 只把确定还缺的张数列到“缺少回路”，避免“缺 0”却要求补画。
            MissingCircuitNames.AddRange(match.CertainMissing.Select(row =>
                CircuitMatchText.Circuit(row, !match.IsUniqueName(row.CircuitName))));
            var shown = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            foreach (CircuitSelection row in match.Unresolved)
            {
                string key = CircuitMatchResult.NameKey(row.CircuitName);
                if (match.AmbiguousMissingCounts.TryGetValue(key, out int missing)
                    && missing > 0 && shown.Add(key))
                    MissingCircuitNames.Add(row.CircuitName + "（同名回路缺 " + missing + " 张）");
            }
            ExtraCircuitNames.AddRange(CircuitMatchText.Extra(match));
            IsComplete = MissingCircuitCount == 0 && ExtraCircuitCount == 0
                && DuplicateCircuitCount == 0 && UnresolvedCircuitCount == 0
                && UpstreamConflictCount == 0;
        }

        /// <summary>
        /// D-057：按机台就绪等级（D-045）：0 完整 / 1 重复、多出或待确认 /
        /// 2 缺回路 / 3 无基准。
        /// </summary>
        public int ReadinessRank => !StatusKnown ? 3
            : IsComplete ? 0
            : MissingCircuitCount > 0 ? 2
            : 1;
    }
}
