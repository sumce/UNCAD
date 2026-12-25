using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Fill;
using UNCAD.Core.Search;
using UNCAD.Core.Stat;
using UNCAD.Core.Work;

namespace UNCAD.Core.Trace
{
    /// <summary>逐框计算。原始统计由 U1U 统计管线提供，明细只负责解释，绝不反向求和生成清单。</summary>
    internal sealed class TraceFrame
    {
        private readonly List<TraceEvidence> _parts;
        private readonly TraceOptions _options;
        private readonly string _key;

        private TraceFrame(WorkRow row, TraceOptions options, IEnumerable<TraceEvidence> parts,
            CableStatResult stats, TraceReservePlan plan, FillRuntimeOptions fill)
        {
            if (row?.Frame == null) throw new ArgumentException("缺少图框。", nameof(row));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _parts = parts?.ToList() ?? new List<TraceEvidence>();
            Handle = row.Handle;
            Machine = row.Frame.Item.MachineId;
            Circuit = row.Circuit;
            Upstream = row.Upstream;
            Status = row.Status;
            History = TraceHistoryItem.Read(row.Frame.Record);
            _parts.AddRange(TraceRecordReview.Compare(row.Frame.Record, row.Matched, Handle));
            FieldDifferences = _parts.Count(part => part.Kind == TraceKind.Field);
            if (row.Matched == null)
                Issue("回路" + row.Status, row.State == WorkState.Unverified
                    ? "没有台账基准。请用 U1DATA 刷新并核对机台号。" : row.Detail);
            if (stats != null)
            {
                ReadHistory(row.Frame.Record);
                ReadCurrent(row, stats, plan, fill);
            }
            _parts = _parts.OrderByDescending(part => part.IsIssue).ToList();
            IssueCount = _parts.Count(p => p.IsIssue);
            Summary = string.Join("、", _parts.Where(p => p.IsIssue)
                .Select(p => p.Title).Distinct().Take(3));
            _key = SearchItem.FoldWidth(string.Join(" ", new[] { Machine, Circuit, Upstream, Handle, Status,
                Summary, string.Join(" ", _parts.Select(p => p.Title + " " + p.Note + " " + p.Source)) }));
        }

        internal static TraceFrame Create(WorkRow row, TraceOptions options,
            IEnumerable<TraceEvidence> parts, CableStatResult stats, TraceReservePlan plan,
            FillRuntimeOptions fill)
            => new TraceFrame(row, options, parts, stats ?? throw new ArgumentNullException(nameof(stats)),
                plan ?? throw new ArgumentNullException(nameof(plan)), fill ?? throw new ArgumentNullException(nameof(fill)));

        internal static TraceFrame Failed(WorkRow row, TraceOptions options, string reason)
            => new TraceFrame(row, options, new[]
            {
                new TraceEvidence(TraceKind.Issue, "读取失败", reason, handle: row.Handle)
            }, null, null, null);

        public string Machine { get; }
        public string Circuit { get; }
        public string Upstream { get; }
        public string Handle { get; }
        public string Status { get; }
        public string Summary { get; }
        public string LastUpdated { get; private set; } = "";
        public IReadOnlyList<TraceEvidence> Parts => _parts;
        public int IssueCount { get; }
        public int FieldDifferences { get; }
        public IReadOnlyList<TraceHistoryItem> History { get; }
        public bool HasIssues => IssueCount != 0;
        public double? PreviousMeasured { get; private set; }
        public double? PreviousTotal { get; private set; }
        public double? Measured { get; private set; }
        public double? Total { get; private set; }
        public double? MeasuredDelta => TraceNumbers.Difference(Measured, PreviousMeasured);
        public double? TotalDelta => TraceNumbers.Difference(Total, PreviousTotal);
        public bool Comparable => MeasuredDelta.HasValue || TotalDelta.HasValue;
        public bool Changed => CableChanged || FieldDifferences > 0;
        public bool CableChanged => _options.Significant(MeasuredDelta) || _options.Significant(TotalDelta);
        public bool SmallChange => !Changed && (MeasuredDelta.GetValueOrDefault() != 0 || TotalDelta.GetValueOrDefault() != 0);
        public string CurrentText => TraceNumbers.Format(Measured);
        public string PreviousText => TraceNumbers.Format(PreviousMeasured);
        public string ChangeText => TraceNumbers.Format(MeasuredDelta, true);
        public string TotalText => TraceNumbers.Format(Total);
        public string TotalChangeText => TraceNumbers.Format(TotalDelta, true);
        public string PreviousTotalText => TraceNumbers.Format(PreviousTotal);
        public string Comparison => FieldDifferences > 0 ? (CableChanged ? "两项变化" : "台账差异") :
            !Comparable ? "无法对比" : CableChanged ? "长度变化" :
            SmallChange ? "小于阈值" : TotalDelta.HasValue && MeasuredDelta.HasValue ? "未变" :
            TotalDelta.HasValue ? "合计未变" : "实测未变";
        public string Title => Machine + "   /   " + Circuit + (string.IsNullOrWhiteSpace(Upstream) ? "" : "   ·   " + Upstream);
        public string Diagnosis => HasIssues ? IssueCount + " 项 · " + Summary : "—";
        public string Breakdown { get; private set; } = "";
        internal bool Matches(string[] words) => words.All(word =>
            _key.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);

        private void Issue(string title, string note, string handle = "")
            => _parts.Add(new TraceEvidence(TraceKind.Issue, title, note,
                handle: string.IsNullOrEmpty(handle) ? Handle : handle));

        private void ReadHistory(FrameInfoJsonRecord record)
        {
            if (record == null) return;
            PreviousMeasured = TraceNumbers.Meters(record.MeasuredCableM);
            PreviousTotal = TraceNumbers.Meters(record.TotalCableM);
            LastUpdated = record.LastModifiedUtc ?? "";
            if ((!PreviousMeasured.HasValue && !string.IsNullOrWhiteSpace(record.MeasuredCableM))
                || (!PreviousTotal.HasValue && !string.IsNullOrWhiteSpace(record.TotalCableM)))
                Issue("历史长度无效", "仅比较能读取的历史值。可在核对后用 U1U 更新。");
        }

        private void ReadCurrent(WorkRow row, CableStatResult stats, TraceReservePlan plan,
            FillRuntimeOptions fill)
        {
            if (plan.Warning.Length > 0)
                Issue("设备预留待核对", plan.Warning, plan.Marker);
            if (plan.DeviceMm.HasValue)
            {
                _parts.Add(new TraceEvidence(TraceKind.Reserve, "设备预留", plan.Source,
                    plan.DeviceMm, plan.Marker));
                string reminder = DeviceReserveMinimum.BuildReminder(plan.DeviceMm.Value);
                if (reminder.Length > 0) Issue("设备预留偏低", reminder, plan.Marker);
            }
            if (!stats.IncludeCable)
            {
                Breakdown = "电缆统计已关闭。可在 U1SET 的统计设置中开启。";
                _parts.Add(new TraceEvidence(TraceKind.Notice, "未计算电缆", Breakdown));
                return;
            }
            if (stats.CableState != MeasurementState.Measured || !TraceNumbers.Valid(stats.CableSum)
                || stats.CableSum <= 0)
            {
                Breakdown = "未读到有效电缆标注，不按 0 m 比较。";
                Issue("未取得实测", "请核对毫米标注、预留标记与 U1SET 统计来源。");
                return;
            }
            Measured = Math.Round(stats.CableSum, 3, MidpointRounding.AwayFromZero);
            if (!plan.CanEstimate)
            {
                Breakdown = "仅核对实测。请先确认回路配对与设备预留。";
                return;
            }

            // Apply 使用专用副本，保留明细输入的实测值，不把预留加两次。
            var copy = new CableStatResult { CableSum = stats.CableSum };
            CableReserveInfo reserve = CableReservePolicy.Apply(copy, row.Matched.Next, plan.DeviceMm.Value,
                fill.CableOwnerReserveMillimeters, fill.CableReserve);
            if (!TraceNumbers.Valid(reserve.TotalMeters)) throw new InvalidOperationException("预留合计超出范围。");
            Total = Math.Round(reserve.TotalMeters, 3, MidpointRounding.AwayFromZero);
            _parts.Add(new TraceEvidence(TraceKind.Reserve, "盘箱预留",
                string.IsNullOrWhiteSpace(row.Matched.Next) ? "台账未填上游类型" : row.Matched.Next,
                reserve.PanelReserveMillimeters));
            _parts.Add(new TraceEvidence(TraceKind.Reserve, "业主预留", "U1SET 统一预留",
                reserve.OwnerReserveMillimeters));
            Breakdown = $"实测 {CurrentText} m  +  盘箱 {TraceNumbers.Format(reserve.PanelReserveMillimeters)} mm"
                + $"  +  设备 {TraceNumbers.Format(reserve.DeviceReserveMillimeters)} mm"
                + $"  +  业主 {TraceNumbers.Format(reserve.OwnerReserveMillimeters)} mm";
            var reference = CableLengthReferencePolicy.Evaluate(row.Matched.CableLength, TotalText,
                fill.CableLengthDiffThresholdMeters);
            if (reference.ExceedsThreshold) Issue("领线偏差", reference.WarningMessage);
            else if (reference.HasReference && !reference.ReferenceMeters.HasValue)
                Issue("领线长度无效", "请核对台账中的 U_电缆长度。");
        }
    }

    internal static class TraceFilter
    {
        internal static IReadOnlyList<TraceFrame> Apply(IReadOnlyList<TraceFrame> frames, TraceMode mode, string query)
        {
            string[] words = SearchItem.FoldWidth(SearchItem.SingleLine(query))
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return frames.Where(f => (mode switch
            {
                TraceMode.Issues => f.HasIssues,
                TraceMode.Changes => f.Changed,
                TraceMode.Unknown => !f.Comparable,
                _ => true
            }) && (words.Length == 0 || f.Matches(words))).ToArray();
        }
    }
}
