using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;

namespace UNCAD.Core.Dwg
{
    /// <summary>清单条目在本次 XLAYOUT 里的结果状态（D-055，XL-008/XL-009 细化）。</summary>
    public enum XLayoutFilterOutcome
    {
        /// <summary>条目在本次执行中完成且业务完整性已核实通过（见各 Outcome 口径）。</summary>
        Done = 0,
        /// <summary>
        /// D-057：条目命中的图框参与了排版，但业务完整性未通过（同名回路只排了
        /// 一部分 / 台账应有回路未覆盖 / 整台缺回路、重复或多出）。
        /// </summary>
        Partial = 1,
        /// <summary>条目命中的图框存在，但本次未勾选参与排版（清单预勾选后被手动改掉）。</summary>
        NotArranged = 2,
        /// <summary>XL-009：仅在显式核查全图身份且确认全图没有命中图框时使用。</summary>
        NotFound = 3,
        /// <summary>
        /// XL-007/XL-009：命中图框/同名组因缺少可用身份键、同名歧义或图框与台账
        /// 上游冲突而无法确认归属——不得记 Done/不全，需先 U1F/U1U 指认或核实。
        /// </summary>
        Pending = 4,
        /// <summary>
        /// XL-009：本次初选范围（用户框选的图框）内没有命中，但未做全图核查或
        /// 全图核查发现它存在于本次范围之外——不得说成“图纸不存在”。
        /// </summary>
        NotInScope = 5,
        /// <summary>
        /// XL-009：已参与排版，但缺少台账基准/台账无此回路，无法核实业务完整性
        /// （执行完成 ≠ 业务完整）。
        /// </summary>
        Unverified = 6
    }

    /// <summary>清单条目的业务完整性轴（与执行是否完成分开报告，XL-009）。</summary>
    public enum XLayoutCompleteness
    {
        /// <summary>未参与排版 / 不在本次范围，未评估完整性。</summary>
        NotEvaluated = 0,
        /// <summary>台账要求全部被本次排版覆盖并核实，无待确认、重复、多出。 </summary>
        Complete = 1,
        /// <summary>已排版但台账要求未全部覆盖（同名回路不全/缺回路/重复/多出）。</summary>
        Incomplete = 2,
        /// <summary>存在同名待确认或上游冲突，业务完整性无法确认。</summary>
        Pending = 3,
        /// <summary>无台账基准（无快照 / 缺机台 / 台账无此回路），无法核实。</summary>
        Unverified = 4
    }

    /// <summary>
    /// XL-009：本次 XLAYOUT 的核对范围。allItems 只是用户初选的图框，不是全图：
    /// 报表据此区分「不在本次范围」与「图纸中不存在」。只有显式传入经过身份读取的
    /// 全图图框（<see cref="FullDrawingItems"/>）才允许判“图纸中不存在”；
    /// 只传入全图图框总数（<see cref="FullDrawingFrameCount"/>，来自全空间收集器）
    /// 时仍只报“不在本次范围”，并说明未核查全图图框身份。
    /// </summary>
    public sealed class XLayoutReportScope
    {
        public XLayoutReportScope()
        {
        }

        public XLayoutReportScope(int initialSelectionCount,
            int? fullDrawingFrameCount = null,
            IReadOnlyList<XLayoutFrameItem> fullDrawingItems = null)
        {
            InitialSelectionCount = initialSelectionCount;
            FullDrawingFrameCount = fullDrawingFrameCount;
            FullDrawingItems = fullDrawingItems;
        }

        /// <summary>只核对本次初选图框（旧行为；不判“图纸不存在”）。</summary>
        public static readonly XLayoutReportScope SelectionOnly = new XLayoutReportScope();

        /// <summary>本次初选（用户框选/点选）的图框数量；-1 表示取 allItems.Count。</summary>
        public int InitialSelectionCount { get; set; } = -1;
        /// <summary>全图（当前空间）受支持图框总数；未知为 null。</summary>
        public int? FullDrawingFrameCount { get; set; }
        /// <summary>全图身份已读取的图框（含初选与初选外）；null = 未做全图身份核查。</summary>
        public IReadOnlyList<XLayoutFrameItem> FullDrawingItems { get; set; }

        public bool HasFullDrawingIdentities => FullDrawingItems != null;
        public bool HasFullDrawingFrameCount
            => FullDrawingFrameCount.HasValue && FullDrawingFrameCount.Value >= 0;
    }

    /// <summary>结果导出「以清单为纲」的一行（D-055）。</summary>
    public sealed class XLayoutResultListRow
    {
        public string MachineId { get; set; } = "";
        public string CircuitName { get; set; } = "";
        /// <summary>条目带的上游编号（可空）。</summary>
        public string UpstreamId { get; set; } = "";
        public XLayoutFilterOutcome Outcome { get; set; }
        public string FrameHandles { get; set; } = "";
        public string Note { get; set; } = "";
        /// <summary>XL-009：执行轴——本条在本次执行中的结果（已参与排版 N 框 / 未参与排版 / 不在本次范围 / 图纸中不存在）。</summary>
        public string ExecutionText { get; set; } = "";
        /// <summary>XL-009：业务完整性轴（与执行是否完成分开）。</summary>
        public XLayoutCompleteness Completeness { get; set; }
        /// <summary>XL-007：上游编号来源（图框记录 / 台账 / 一致 / 冲突 / 待确认 / —）。</summary>
        public string UpstreamSource { get; set; } = "—";

        public string OutcomeText => Outcome == XLayoutFilterOutcome.Done ? "Done"
            : Outcome == XLayoutFilterOutcome.Partial ? "不全"
            : Outcome == XLayoutFilterOutcome.Pending ? "待确认"
            : Outcome == XLayoutFilterOutcome.Unverified ? "未核实"
            : Outcome == XLayoutFilterOutcome.NotArranged ? "未参与排版"
            : Outcome == XLayoutFilterOutcome.NotInScope ? "不在本次范围"
            : "图纸中不存在";

        public string CompletenessText => XLayoutResultReport.CompletenessTextOf(Completeness);
    }

    /// <summary>结果导出「排版图框」的一行：本次参与排版的图框逐框一行。</summary>
    public sealed class XLayoutResultFrameRow
    {
        public string MachineId { get; set; } = "";
        public string CircuitName { get; set; } = "";
        /// <summary>D-057：图框记录的上游编号（同机台同名回路靠它认领）。</summary>
        public string UpstreamId { get; set; } = "";
        public string FrameHandle { get; set; } = "";
        public string Note { get; set; } = "";
        /// <summary>XL-007：台账要求的上游编号（无基准/未登记时为空）。</summary>
        public string LedgerUpstreamId { get; set; } = "";
        /// <summary>XL-007：上游编号来源（图框记录 / 台账 / 一致 / 冲突 / 待确认 / —）。</summary>
        public string UpstreamSource { get; set; } = "—";
    }

    /// <summary>
    /// XLAYOUT 结果报告的纯数据模型（D-055；XL-007/XL-008/XL-009 细化）：清单为纲
    /// （导入清单时逐条给出范围/执行/业务完整性）+ 本次参与排版的图框明细。
    /// 未导入清单时只有图框明细（全部参与图框为纲）。构建是纯逻辑，可单测。
    ///
    /// 口径（XL-009，与 XLayoutMachineSummary / CircuitMatcher 共用）：
    /// - 执行完成与业务完整性分开：执行看本次是否参与排版；完整性看台账要求是否
    ///   被本次参与图框覆盖并核实。
    /// - 回路级条目 Done：本次参与图框覆盖该条目要求的全部台账回路——条目指定
    ///   上游时只要求该条指定上游的回路（如台账 M601/AC Rack/PP-01+PP-02，清单
    ///   只指定 PP-02，排了 PP-02 即 Done）；未指定上游时要求该机台该回路名的
    ///   全部同名台账行，且无待确认/冲突；重复、错误或过期身份键不计入完成数。
    /// - 整台条目 Done：台账基准存在，且本次参与排版的图框中该机台应有回路全部
    ///   核实——无缺回路、无多出、无重复、无待确认、无上游冲突。
    /// - 无台账基准 / 台账无此回路：执行完成也记「未核实」，不冒充 Done。
    /// </summary>
    public sealed class XLayoutResultReport
    {
        public static readonly string DoneText = "Done";
        public static readonly string NotFoundText = "图纸中不存在";

        public XLayoutResultReport()
        {
            FilterRows = new List<XLayoutResultListRow>();
            FrameRows = new List<XLayoutResultFrameRow>();
        }

        public bool HasFilterList { get; set; }
        public string FilterSourcePath { get; set; } = "";
        public DateTime GeneratedAt { get; set; }
        public List<XLayoutResultListRow> FilterRows { get; }
        public List<XLayoutResultFrameRow> FrameRows { get; }

        /// <summary>XL-009：本次初选（用户框选/点选）的图框数量。</summary>
        public int InitialSelectionCount { get; set; }
        /// <summary>XL-009：全图受支持图框总数（未知为 null）。</summary>
        public int? FullDrawingFrameCount { get; set; }
        /// <summary>XL-009：是否已读取全图图框身份（只有为 true 才允许判“图纸中不存在”）。</summary>
        public bool FullDrawingVerified { get; set; }
        /// <summary>XL-009：已读取身份的全图图框数。</summary>
        public int FullDrawingVerifiedCount { get; set; }

        /// <summary>XL-009：报表/Excel 里的范围说明（区分初选与全图）。</summary>
        public string ScopeSummaryText
        {
            get
            {
                string selection = "本次初选 " + Math.Max(0, InitialSelectionCount) + " 个图框";
                if (FullDrawingVerified)
                {
                    if (FullDrawingFrameCount.HasValue
                        && FullDrawingFrameCount.Value != FullDrawingVerifiedCount)
                        return selection + "；全图共 " + FullDrawingFrameCount.Value
                            + " 个图框，已核查身份 " + FullDrawingVerifiedCount + " 个";
                    return selection + "；已核查全图 " + FullDrawingVerifiedCount + " 个图框";
                }
                if (FullDrawingFrameCount.HasValue && FullDrawingFrameCount.Value >= 0)
                    return selection + "；全图共 " + FullDrawingFrameCount.Value
                        + " 个图框（未核查图框身份，不判定“图纸不存在”）";
                return selection + "；未做全图核查（不判定“图纸不存在”）";
            }
        }

        public static string CompletenessTextOf(XLayoutCompleteness completeness)
        {
            switch (completeness)
            {
                case XLayoutCompleteness.Complete: return "完整";
                case XLayoutCompleteness.Incomplete: return "不全";
                case XLayoutCompleteness.Pending: return "待确认";
                case XLayoutCompleteness.Unverified: return "未核实";
                default: return "—";
            }
        }

        /// <summary>
        /// 构建报告。allItems = 本次初选的图框（判“不在本次范围/找不到”的对照集，
        /// 不是全图）；arrangedItems = 实际参与排版的图框；arrangedSummaries = 按
        /// 机台汇总（备注取 DetailText）；filter 为 null/空时不出清单 sheet。
        /// workbookRows（D-057，可空）= 台账行；arrangeContext（XL-007，可空）=
        /// 与排列/筛选共用的台账对照（含上游来源与同名歧义）；scope（XL-009，
        /// 可空）= 显式范围信息（初选数量、全图图框数、全图身份核查结果）。
        /// </summary>
        public static XLayoutResultReport Build(XLayoutFilterList filter,
            IReadOnlyList<XLayoutFrameItem> allItems,
            IReadOnlyList<XLayoutFrameItem> arrangedItems,
            IReadOnlyDictionary<string, XLayoutMachineSummary> arrangedSummaries,
            IEnumerable<MachineRow> workbookRows = null,
            XLayoutArrangeContext arrangeContext = null,
            XLayoutReportScope scope = null)
        {
            scope = scope ?? XLayoutReportScope.SelectionOnly;
            List<XLayoutFrameItem> initialItems = (allItems ?? Array.Empty<XLayoutFrameItem>())
                .Where(item => item != null).ToList();
            List<XLayoutFrameItem> arranged = (arrangedItems ?? Array.Empty<XLayoutFrameItem>())
                .Where(item => item != null).ToList();
            var arrangedHandles = new HashSet<string>(
                arranged.Select(item => item.Handle ?? ""),
                StringComparer.OrdinalIgnoreCase);
            var summaries = new Dictionary<string, XLayoutMachineSummary>(
                IdentityTextNormalizer.Comparer);
            foreach (KeyValuePair<string, XLayoutMachineSummary> pair
                in arrangedSummaries ?? new Dictionary<string, XLayoutMachineSummary>())
                summaries[IdentityTextNormalizer.Key(pair.Key)] = pair.Value;
            XLayoutArrangeContext context = ResolveContext(arrangeContext, workbookRows);

            var report = new XLayoutResultReport
            {
                GeneratedAt = DateTime.Now,
                HasFilterList = filter != null && !filter.IsEmpty,
                FilterSourcePath = filter?.SourcePath ?? "",
                InitialSelectionCount = scope.InitialSelectionCount >= 0
                    ? scope.InitialSelectionCount : initialItems.Count,
                FullDrawingFrameCount = scope.HasFullDrawingFrameCount
                    ? scope.FullDrawingFrameCount : (int?)null,
                FullDrawingVerified = scope.HasFullDrawingIdentities,
                FullDrawingVerifiedCount = scope.FullDrawingItems?.Count ?? 0
            };

            if (report.HasFilterList)
            {
                foreach (XLayoutFilterMatch match in filter.MatchAll(initialItems, context))
                {
                    List<XLayoutFrameItem> entryArranged = match.Items
                        .Where(item => arrangedHandles.Contains(item.Handle ?? ""))
                        .ToList();
                    EntryEvaluation eval = EvaluateEntry(match, entryArranged, initialItems,
                        context, scope, report);
                    summaries.TryGetValue(match.Entry.MachineKey,
                        out XLayoutMachineSummary summary);
                    string note = eval.Note;
                    if (summary != null && summary.StatusKnown
                        && summary.DetailText.Length > 0)
                    {
                        // 机台层面的缺/多/待确认/重复/上游冲突说明随行导出；同文不重复。
                        if (note.Length == 0) note = summary.DetailText;
                        else if (!note.Contains(summary.DetailText)
                            && !(note.Contains("上游冲突")
                                && summary.DetailText.Contains("上游冲突")))
                            note = note + "；" + summary.DetailText;
                    }
                    report.FilterRows.Add(new XLayoutResultListRow
                    {
                        MachineId = match.Entry.MachineId,
                        CircuitName = match.Entry.IsMachineLevel
                            ? "（整台）" : match.Entry.CircuitName,
                        UpstreamId = match.Entry.UpstreamId,
                        Outcome = eval.Outcome,
                        FrameHandles = string.Join("、", entryArranged
                            .Select(item => item.Handle ?? "")
                            .Where(handle => handle.Length > 0)),
                        Note = note,
                        ExecutionText = eval.ExecutionText,
                        Completeness = eval.Completeness,
                        UpstreamSource = eval.UpstreamSource
                    });
                }
            }

            foreach (XLayoutFrameItem item in arranged)
            {
                summaries.TryGetValue(IdentityTextNormalizer.Key(item.MachineId),
                    out XLayoutMachineSummary summary);
                XLayoutUpstreamResolution resolution =
                    XLayoutUpstreamResolver.Resolve(context, item);
                string note = summary != null && summary.StatusKnown
                    && summary.DetailText.Length > 0 ? summary.DetailText : "";
                // XL-007：冲突/待确认显式提示；来源本身在“上游来源”列。
                if (resolution.IsConflict || resolution.IsPending)
                    note = CombineNotes(note, resolution.Note);
                report.FrameRows.Add(new XLayoutResultFrameRow
                {
                    MachineId = item.MachineId ?? "",
                    CircuitName = item.DeviceName ?? "",
                    UpstreamId = resolution.DisplayUpstream,
                    FrameHandle = item.Handle ?? "",
                    Note = note,
                    LedgerUpstreamId = resolution.LedgerUpstream,
                    UpstreamSource = resolution.SourceText
                });
            }
            return report;
        }

        private sealed class EntryEvaluation
        {
            public XLayoutFilterOutcome Outcome;
            public XLayoutCompleteness Completeness = XLayoutCompleteness.NotEvaluated;
            public string ExecutionText = "";
            public string UpstreamSource = "—";
            public string Note = "";
        }

        private static XLayoutArrangeContext ResolveContext(XLayoutArrangeContext arrangeContext,
            IEnumerable<MachineRow> workbookRows)
        {
            if (arrangeContext != null && arrangeContext.Rows.Count > 0) return arrangeContext;
            if (workbookRows == null) return arrangeContext ?? XLayoutArrangeContext.Empty;
            var built = new XLayoutArrangeContext();
            int order = 0;
            foreach (MachineRow row in workbookRows)
                built.AddRow(row, order++);
            // 可用快照也可能没查到这些机台。保留本次图框之间配对出的待确认句柄。
            return built.Rows.Count == 0 && arrangeContext != null ? arrangeContext : built;
        }

        private static EntryEvaluation EvaluateEntry(XLayoutFilterMatch match,
            List<XLayoutFrameItem> arranged, IReadOnlyList<XLayoutFrameItem> initialItems,
            XLayoutArrangeContext context, XLayoutReportScope scope,
            XLayoutResultReport report)
        {
            XLayoutFilterEntry entry = match.Entry;
            var eval = new EntryEvaluation();
            IReadOnlyList<XLayoutFrameItem> matched = match.Items;
            if (matched.Count == 0)
                return EvaluateOutOfSelection(entry, eval, initialItems, context, scope, report);

            if (arranged.Count == 0)
            {
                List<XLayoutUpstreamResolution> matchedResolutions = matched
                    .Select(item => XLayoutUpstreamResolver.Resolve(context, item)).ToList();
                eval.Outcome = XLayoutFilterOutcome.NotArranged;
                eval.ExecutionText = "未参与排版";
                eval.UpstreamSource =
                    XLayoutUpstreamResolver.DescribeSources(matchedResolutions);
                eval.Note = CombineNotes(
                    "命中 " + matched.Count + " 个图框，但未勾选参与本次排版",
                    ConflictNote(matched, matchedResolutions),
                    SourceNote(matchedResolutions));
                return eval;
            }

            // ---- 执行轴：本次是否参与排版（与业务完整性分开） ----
            eval.ExecutionText = "已参与排版 " + arranged.Count + " 框";
            List<XLayoutUpstreamResolution> resolutions = arranged
                .Select(item => XLayoutUpstreamResolver.Resolve(context, item)).ToList();
            eval.UpstreamSource = XLayoutUpstreamResolver.DescribeSources(resolutions);
            string execNote = "";
            if (entry.IsMachineLevel)
            {
                execNote = arranged.Count + " 个回路参与排版";
                if (matched.Count > arranged.Count)
                    execNote += "（命中 " + matched.Count + " 个，另有 "
                        + (matched.Count - arranged.Count) + " 个未参与）";
            }
            else if (matched.Count > arranged.Count)
            {
                execNote = "命中 " + matched.Count + " 个图框，本次参与 " + arranged.Count
                    + " 个（另有 " + (matched.Count - arranged.Count) + " 个未参与）";
            }
            string conflictNote = ConflictNote(arranged, resolutions);
            string sourceNote = SourceNote(resolutions);

            // ---- 业务完整性轴：用统一 CircuitMatcher 对照整台台账 ----
            List<XLayoutLedgerRow> machineRows = context.Rows
                .Where(row => IdentityTextNormalizer.Equals(row.MachineId, entry.MachineId))
                .ToList();
            if (machineRows.Count == 0)
            {
                eval.Completeness = XLayoutCompleteness.Unverified;
                eval.Outcome = XLayoutFilterOutcome.Unverified;
                eval.Note = CombineNotes(execNote, conflictNote,
                    "无台账基准（快照不可用或未包含该机台），未核实完整性", sourceNote);
                return eval;
            }
            List<CircuitSelection> expected = machineRows
                .Select(row => row.ToSelection()).ToList();
            CircuitMatchResult pair = CircuitMatcher.Pair(entry.MachineId, expected,
                arranged.Select(item => item.ToSelection()), hasBaseline: true);

            // 待确认（同名歧义）：配对内核判 pending；整机/条目都不能算完成。
            if (pair.Unresolved.Count > 0)
            {
                eval.Completeness = XLayoutCompleteness.Pending;
                eval.Outcome = XLayoutFilterOutcome.Pending;
                eval.Note = CombineNotes(execNote,
                    BuildPendingNote(pair, arranged, resolutions),
                    conflictNote, sourceNote);
                return eval;
            }
            // 上游冲突：显式提示，不静默覆盖图框实际；需先核实/重跑 U1F/U1U。
            if (conflictNote.Length > 0)
            {
                eval.Completeness = XLayoutCompleteness.Pending;
                eval.Outcome = XLayoutFilterOutcome.Pending;
                eval.Note = CombineNotes(execNote, conflictNote, sourceNote);
                return eval;
            }

            if (entry.IsMachineLevel)
            {
                int expectedCount = expected.Count;
                int covered = pair.Pairs.Count;
                if (covered == expectedCount && pair.Duplicates.Count == 0
                    && pair.Unresolved.Count == 0 && pair.Extra.Count == 0)
                {
                    eval.Completeness = XLayoutCompleteness.Complete;
                    eval.Outcome = XLayoutFilterOutcome.Done;
                    eval.Note = CombineNotes(execNote, sourceNote);
                    return eval;
                }
                var parts = new List<string>();
                if (pair.Missing.Count > 0)
                    parts.Add("缺 " + Brief(CircuitMatchText.Missing(pair), pair.MissingCount));
                if (pair.Duplicates.Count > 0)
                    parts.Add("重复 " + pair.Duplicates.Count + " 张图框（不计入完成数）");
                if (pair.Extra.Count > 0)
                    parts.Add("多出 " + pair.Extra.Count + " 条回路");
                if (covered < expectedCount && parts.Count == 0)
                    parts.Add("台账应有 " + expectedCount + " 条回路，本次覆盖 " + covered + " 条");
                eval.Completeness = XLayoutCompleteness.Incomplete;
                eval.Outcome = XLayoutFilterOutcome.Partial;
                eval.Note = CombineNotes(execNote, string.Join("；", parts), sourceNote);
                return eval;
            }

            // 回路级：确定本条台账应有的回路行。
            List<CircuitSelection> nameSelections = expected
                .Where(row => IdentityTextNormalizer.Equals(row.CircuitName, entry.CircuitName))
                .ToList();
            if (nameSelections.Count == 0)
            {
                eval.Completeness = XLayoutCompleteness.Unverified;
                eval.Outcome = XLayoutFilterOutcome.Unverified;
                eval.Note = CombineNotes(execNote,
                    "台账中无此回路（图纸多出）；未核实完整性", sourceNote);
                return eval;
            }
            List<CircuitSelection> required;
            if (entry.HasUpstream)
            {
                List<CircuitSelection> designated = nameSelections
                    .Where(row => string.Equals(
                        CircuitIdentityKey.UpstreamKey(row.UpstreamId),
                        entry.UpstreamKey, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                // 指定上游条目：只要求被指定的那一条。台账该回路未登记上游或指定
                // 上游不在台账时退回按回路名核对（冲突/待确认已在上方单独判）。
                required = designated.Count > 0 ? designated : nameSelections;
            }
            else
            {
                required = nameSelections;
            }
            int requiredCount = required.Count;
            int coveredCount = pair.Pairs
                .Count(pairItem => required.Contains(pairItem.Expected));
            if (coveredCount >= requiredCount)
            {
                eval.Completeness = XLayoutCompleteness.Complete;
                eval.Outcome = XLayoutFilterOutcome.Done;
                eval.Note = CombineNotes(execNote, sourceNote);
                return eval;
            }
            string head;
            if (nameSelections.Count > 1 && requiredCount == nameSelections.Count)
                head = "同名回路 " + requiredCount + " 条（上游编号不同），本次排版 "
                    + coveredCount + " 条";
            else if (entry.HasUpstream && nameSelections.Count > 1)
                head = "指定上游 " + entry.UpstreamId + " 的台账回路未覆盖（台账同名 "
                    + nameSelections.Count + " 条，本次排版覆盖 " + coveredCount + " 条）";
            else
                head = "台账应有回路 " + requiredCount + " 条，本次排版 " + coveredCount + " 条";
            int uncoveredFrames = arranged.Count - coveredCount;
            string tail = uncoveredFrames > 0
                ? "；另有 " + uncoveredFrames + " 个图框重复或身份键不匹配，不计入完成数" : "";
            eval.Completeness = XLayoutCompleteness.Incomplete;
            eval.Outcome = XLayoutFilterOutcome.Partial;
            eval.Note = CombineNotes(execNote, head + tail, sourceNote);
            return eval;
        }

        private static EntryEvaluation EvaluateOutOfSelection(XLayoutFilterEntry entry,
            EntryEvaluation eval, IReadOnlyList<XLayoutFrameItem> initialItems,
            XLayoutArrangeContext context, XLayoutReportScope scope,
            XLayoutResultReport report)
        {
            // XL-009：初选范围内没有严格命中——先找同名待确认图框，不能把它说成
            // “不在本次范围”或“找不到”。
            List<XLayoutFrameItem> pendingPeers = initialItems
                .Where(item => item != null
                    && IdentityTextNormalizer.Equals(item.MachineId, entry.MachineId)
                    && (entry.IsMachineLevel
                        || IdentityTextNormalizer.Equals(item.DeviceName, entry.CircuitName))
                    && XLayoutUpstreamResolver.Resolve(context, item).IsPending)
                .ToList();
            if (pendingPeers.Count > 0)
            {
                eval.Outcome = XLayoutFilterOutcome.Pending;
                eval.Completeness = XLayoutCompleteness.Pending;
                eval.ExecutionText = "待确认（初选有同名图框）";
                eval.UpstreamSource = "待确认";
                eval.Note = "本次初选范围内有 " + pendingPeers.Count
                    + " 个同名待确认图框（" + HandleList(pendingPeers)
                    + "），因缺少可用身份键/上游编号未计为命中；请对其跑 U1F/U1U 指认";
                return eval;
            }
            if (scope.HasFullDrawingIdentities)
            {
                IReadOnlyList<XLayoutFrameItem> fullItems = scope.FullDrawingItems;
                List<XLayoutFrameItem> fullMatches = fullItems
                    .Where(item => item != null && XLayoutFilterList.Matches(entry, item, context))
                    .ToList();
                if (fullMatches.Count > 0)
                {
                    eval.Outcome = XLayoutFilterOutcome.NotInScope;
                    eval.ExecutionText = "不在本次范围";
                    eval.UpstreamSource = XLayoutUpstreamResolver.DescribeSources(
                        fullMatches.Select(item => XLayoutUpstreamResolver.Resolve(context, item)));
                    eval.Note = "图纸中存在（图框 " + HandleList(fullMatches)
                        + "），但不在本次初选范围（初选 " + report.InitialSelectionCount
                        + " 个图框），未参与排版";
                    return eval;
                }
                List<XLayoutFrameItem> fullPending = fullItems
                    .Where(item => item != null
                        && IdentityTextNormalizer.Equals(item.MachineId, entry.MachineId)
                        && (entry.IsMachineLevel
                            || IdentityTextNormalizer.Equals(item.DeviceName, entry.CircuitName))
                        && XLayoutUpstreamResolver.Resolve(context, item).IsPending)
                    .ToList();
                if (fullPending.Count > 0)
                {
                    eval.Outcome = XLayoutFilterOutcome.Pending;
                    eval.Completeness = XLayoutCompleteness.Pending;
                    eval.ExecutionText = "待确认（全图有同名图框）";
                    eval.UpstreamSource = "待确认";
                    eval.Note = "全图有 " + fullPending.Count + " 个同名待确认图框（"
                        + HandleList(fullPending)
                        + "），不在本次初选范围，且缺少可用身份键/上游编号，无法确认是否对应该条目";
                    return eval;
                }
                eval.Outcome = XLayoutFilterOutcome.NotFound;
                eval.ExecutionText = "图纸中不存在";
                eval.UpstreamSource = "—";
                eval.Note = "已核查" + FullDrawingVerifiedText(scope) + "，未找到该机台/回路";
                return eval;
            }
            eval.Outcome = XLayoutFilterOutcome.NotInScope;
            eval.ExecutionText = "不在本次范围";
            eval.UpstreamSource = "—";
            eval.Note = "本次初选范围（" + report.InitialSelectionCount + " 个图框）内没有命中；"
                + (scope.HasFullDrawingFrameCount
                    ? "全图共 " + scope.FullDrawingFrameCount.Value
                        + " 个图框，未核查其身份，无法确认图纸其他位置是否存在"
                    : "未做全图核查，无法确认图纸其他位置是否存在");
            return eval;
        }

        private static string FullDrawingVerifiedText(XLayoutReportScope scope)
        {
            int verified = scope.FullDrawingItems?.Count ?? 0;
            if (scope.HasFullDrawingFrameCount
                && scope.FullDrawingFrameCount.Value != verified)
                return "全图（全图共 " + scope.FullDrawingFrameCount.Value
                    + " 个图框，已核查 " + verified + " 个）";
            return "全图（" + verified + " 个图框）";
        }

        private static string HandleList(IReadOnlyList<XLayoutFrameItem> items)
        {
            List<string> handles = items
                .Select(item => (item.Handle ?? "").Trim())
                .Where(handle => handle.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (handles.Count == 0) return "—";
            string text = string.Join("、", handles.Take(5));
            return handles.Count > 5 ? text + " 等 " + handles.Count + " 个" : text;
        }

        private static string SourceNote(IReadOnlyList<XLayoutUpstreamResolution> resolutions)
        {
            var parts = new List<string>();
            if (resolutions.Any(r => r.Source == XLayoutUpstreamSource.FrameRecorded))
                parts.Add("上游来源：图框记录（台账不可用或未登记该机台/回路的上游）");
            if (resolutions.Any(r => r.Source == XLayoutUpstreamSource.Ledger))
                parts.Add("上游来源：台账（图框未记录上游）");
            return string.Join("；", parts);
        }

        private static string ConflictNote(IReadOnlyList<XLayoutFrameItem> frames,
            IReadOnlyList<XLayoutUpstreamResolution> resolutions)
        {
            var details = new List<string>();
            for (int index = 0; index < frames.Count; index++)
            {
                if (!resolutions[index].IsConflict) continue;
                string handle = (frames[index].Handle ?? "").Trim();
                details.Add((handle.Length > 0 ? "图框 " + handle + " " : "")
                    + "记录 " + resolutions[index].FrameUpstream
                    + "，台账要求 " + resolutions[index].LedgerUpstream);
            }
            if (details.Count == 0) return "";
            return "上游冲突（" + string.Join("；", details.Take(5))
                + (details.Count > 5 ? " 等 " + details.Count + " 处" : "")
                + "）：按图框记录分组，请跑 U1F/U1U 核实上游编号";
        }

        private static string BuildPendingNote(CircuitMatchResult pair,
            IReadOnlyList<XLayoutFrameItem> arranged,
            IReadOnlyList<XLayoutUpstreamResolution> resolutions)
        {
            var notes = new List<string>();
            notes.AddRange(CircuitMatchText.Unresolved(pair));
            var candidateNotes = new List<string>();
            for (int index = 0; index < arranged.Count; index++)
            {
                XLayoutUpstreamResolution resolution = resolutions[index];
                if (resolution.Source != XLayoutUpstreamSource.Pending) continue;
                if (resolution.LedgerCandidates.Count == 0) continue;
                string text = "同名回路待确认：台账同名上游 "
                    + string.Join("、", resolution.LedgerCandidates);
                if (!candidateNotes.Contains(text)) candidateNotes.Add(text);
            }
            notes.AddRange(candidateNotes);
            return string.Join("；", notes);
        }

        private static string Brief(IReadOnlyList<string> names, int total)
        {
            const int shown = 5;
            List<string> pick = names.Take(shown).ToList();
            string text = string.Join("、", pick);
            return total > pick.Count ? text + " 等 " + total + " 个" : text;
        }

        private static string CombineNotes(params string[] parts)
            => string.Join("；", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }
}
