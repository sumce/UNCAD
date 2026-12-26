using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Fill;

namespace UNCAD.Core.Dwg
{
    /// <summary>XLAYOUT 一条图框上游编号的来源（XL-007）。</summary>
    public enum XLayoutUpstreamSource
    {
        /// <summary>图框与台账都没有上游编号。</summary>
        None = 0,
        /// <summary>只有图框记录了上游编号（台账不可用、缺机台或该回路未登记上游）。</summary>
        FrameRecorded = 1,
        /// <summary>只有台账要求了上游编号（老图框 / 图框未记录上游）。</summary>
        Ledger = 2,
        /// <summary>图框记录与台账要求一致（按 D-056 归一化口径比较，槽位标注不算分歧）。</summary>
        Agree = 3,
        /// <summary>图框记录与台账要求不一致——显式提示，不静默覆盖图框实际。</summary>
        Conflict = 4,
        /// <summary>机台内有同名回路、图框没有可用的回路身份键——保持待确认。</summary>
        Pending = 5
    }

    /// <summary>
    /// 一条图框的上游解析结果（XL-007，纯逻辑）。区分「图框实际」与「台账要求」：
    /// 台账不可用 / 缺机台 / 未登记上游时保留图框已记录的上游并标明来源；同名歧义
    /// 仍归待确认；两者冲突时按图框实际分组，同时显式给出冲突双方与来源。
    /// 排列 (XLayoutLayout)、筛选 (XLayoutFilterList)、汇总
    /// (XLayoutCircuitStatus/XLayoutMachineSummary) 与结果报表
    /// (XLayoutResultReport) 共用这一份口径。
    /// </summary>
    public sealed class XLayoutUpstreamResolution
    {
        internal XLayoutUpstreamResolution(XLayoutUpstreamSource source, string upstream,
            string displayUpstream, string frameUpstream, string ledgerUpstream,
            IReadOnlyList<string> ledgerCandidates)
        {
            Source = source;
            Upstream = (upstream ?? "").Trim();
            DisplayUpstream = (displayUpstream ?? "").Trim();
            FrameUpstream = (frameUpstream ?? "").Trim();
            LedgerUpstream = (ledgerUpstream ?? "").Trim();
            LedgerCandidates = ledgerCandidates ?? Array.Empty<string>();
        }

        public static readonly XLayoutUpstreamResolution None =
            new XLayoutUpstreamResolution(XLayoutUpstreamSource.None, "", "", "", "",
                Array.Empty<string>());

        public XLayoutUpstreamSource Source { get; }
        /// <summary>
        /// 生效上游（排列分组 / 筛选 / 报表判定用）：同名待确认时为空（归待确认行）；
        /// 冲突时取图框实际；其余取图框记录或台账要求。
        /// </summary>
        public string Upstream { get; }
        /// <summary>报表/明细展示的上游编号：优先图框实际记录，其次台账要求（待确认即使带明文也保留展示）。</summary>
        public string DisplayUpstream { get; }
        /// <summary>图框记录的上游编号明文（frameinfo_json identity.fr / 上游块 UPSTREAM_INFO 首行）。</summary>
        public string FrameUpstream { get; }
        /// <summary>台账要求的上游编号（U_上游编号）。</summary>
        public string LedgerUpstream { get; }
        /// <summary>待确认时台账里同名回路的全部上游编号（用于说明歧义）。</summary>
        public IReadOnlyList<string> LedgerCandidates { get; }

        public bool IsPending => Source == XLayoutUpstreamSource.Pending;
        public bool IsConflict => Source == XLayoutUpstreamSource.Conflict;

        /// <summary>来源短文本（报表“上游来源”列 / 列表）。</summary>
        public string SourceText => SourceTextOf(Source, FrameUpstream, LedgerUpstream);
        /// <summary>来源与判定说明（冲突 / 待确认 / 来源备注，无异常时为空串）。</summary>
        public string Note
        {
            get
            {
                switch (Source)
                {
                    case XLayoutUpstreamSource.Conflict:
                        return "上游冲突：图框记录 " + (FrameUpstream.Length > 0 ? FrameUpstream : "—")
                            + "，台账要求 " + (LedgerUpstream.Length > 0 ? LedgerUpstream : "—")
                            + "（按图框记录分组；请跑 U1F/U1U 核实上游编号）";
                    case XLayoutUpstreamSource.FrameRecorded:
                        return "上游按图框记录（台账不可用或未登记该机台/回路的上游）";
                    case XLayoutUpstreamSource.Ledger:
                        return "上游按台账（图框未记录上游）";
                    case XLayoutUpstreamSource.Pending:
                        return PendingNote;
                    default:
                        return "";
                }
            }
        }

        /// <summary>同名待确认说明（带图框明文与台账同名候选，若存在）。</summary>
        public string PendingNote
        {
            get
            {
                if (Source != XLayoutUpstreamSource.Pending) return "";
                var parts = new List<string>();
                if (FrameUpstream.Length > 0) parts.Add("图框记录上游 " + FrameUpstream);
                if (LedgerCandidates.Count > 0)
                    parts.Add("台账同名上游 " + string.Join("、", LedgerCandidates));
                return parts.Count == 0
                    ? "同名回路待确认"
                    : "同名回路待确认（" + string.Join("；", parts) + "）";
            }
        }

        public static string SourceTextOf(XLayoutUpstreamSource source, string frameUpstream,
            string ledgerUpstream)
        {
            string frame = (frameUpstream ?? "").Trim();
            string ledger = (ledgerUpstream ?? "").Trim();
            switch (source)
            {
                case XLayoutUpstreamSource.FrameRecorded:
                    return "图框记录";
                case XLayoutUpstreamSource.Ledger:
                    return "台账";
                case XLayoutUpstreamSource.Agree:
                    return "图框记录+台账一致";
                case XLayoutUpstreamSource.Conflict:
                    return "冲突（图框记录 " + (frame.Length > 0 ? frame : "—")
                        + "；台账要求 " + (ledger.Length > 0 ? ledger : "—") + "）";
                case XLayoutUpstreamSource.Pending:
                    return frame.Length > 0 ? "待确认（图框记录 " + frame + "）" : "待确认";
                default:
                    return "—";
            }
        }
    }

    /// <summary>
    /// 上游编号解析（XL-007）：把图框记录、台账要求、同名歧义与冲突收口到一处。
    /// 排列、筛选、统计与报表都调用它，不再各自查台账键/唯一回路名后返回空。
    /// </summary>
    public static class XLayoutUpstreamResolver
    {
        public static XLayoutUpstreamResolution Resolve(XLayoutArrangeContext context,
            XLayoutFrameItem item)
        {
            if (item == null) return XLayoutUpstreamResolution.None;
            context = context ?? XLayoutArrangeContext.Empty;
            string frameUpstream = (item.UpstreamId ?? "").Trim();
            string circuitKey = (item.CircuitKey ?? "").Trim();
            string nameKey = XLayoutArrangeContext.MakeKey(item.MachineId, item.DeviceName);

            // 与 XLayoutLayout.IsAmbiguous / CircuitMatcher 同一口径：同名回路只有
            // 身份键命中台账时才算确定；键缺失或过期一律保留待确认。
            bool keyMapped = circuitKey.Length > 0
                && (context.UpstreamByKey.ContainsKey(circuitKey)
                    || context.RowOrderByKey.ContainsKey(circuitKey));
            bool ambiguous = !keyMapped && (context.DuplicateNames.Contains(nameKey)
                || context.PendingHandles.Contains(item.Handle));
            if (ambiguous)
            {
                var candidates = new List<string>();
                if (context.UpstreamsByName.TryGetValue(nameKey,
                        out List<string> values) && values != null)
                {
                    foreach (string value in values)
                    {
                        string trimmed = (value ?? "").Trim();
                        if (trimmed.Length > 0 && !candidates.Contains(trimmed))
                            candidates.Add(trimmed);
                    }
                }
                return new XLayoutUpstreamResolution(XLayoutUpstreamSource.Pending, "",
                    frameUpstream, frameUpstream, "", candidates);
            }

            string ledgerUpstream = "";
            if (keyMapped)
            {
                if (context.UpstreamByKey.TryGetValue(circuitKey, out string keyed))
                    ledgerUpstream = (keyed ?? "").Trim();
            }
            else if (context.UpstreamOf.TryGetValue(nameKey, out string byName))
            {
                ledgerUpstream = (byName ?? "").Trim();
            }

            if (frameUpstream.Length > 0 && ledgerUpstream.Length > 0)
            {
                bool same = string.Equals(
                    CircuitIdentityKey.UpstreamKey(frameUpstream),
                    CircuitIdentityKey.UpstreamKey(ledgerUpstream),
                    StringComparison.OrdinalIgnoreCase);
                return same
                    // 一致时沿用原行为：生效值/行序取台账文本，展示取图框记录文本。
                    ? new XLayoutUpstreamResolution(XLayoutUpstreamSource.Agree,
                        ledgerUpstream, frameUpstream, frameUpstream, ledgerUpstream,
                        Array.Empty<string>())
                    : new XLayoutUpstreamResolution(XLayoutUpstreamSource.Conflict,
                        frameUpstream, frameUpstream, frameUpstream, ledgerUpstream,
                        Array.Empty<string>());
            }
            if (frameUpstream.Length > 0)
                return new XLayoutUpstreamResolution(XLayoutUpstreamSource.FrameRecorded,
                    frameUpstream, frameUpstream, frameUpstream, "", Array.Empty<string>());
            if (ledgerUpstream.Length > 0)
                return new XLayoutUpstreamResolution(XLayoutUpstreamSource.Ledger,
                    ledgerUpstream, ledgerUpstream, "", ledgerUpstream,
                    Array.Empty<string>());
            return XLayoutUpstreamResolution.None;
        }

        /// <summary>把一组图框的来源汇总成报表“上游来源”列文本（去重，最多列 3 类）。</summary>
        public static string DescribeSources(IEnumerable<XLayoutUpstreamResolution> resolutions)
        {
            var texts = new List<string>();
            foreach (XLayoutUpstreamResolution resolution in resolutions
                ?? Enumerable.Empty<XLayoutUpstreamResolution>())
            {
                if (resolution == null) continue;
                string text = resolution.SourceText;
                if (!texts.Contains(text)) texts.Add(text);
            }
            if (texts.Count == 0) return "—";
            return texts.Count <= 3
                ? string.Join("、", texts)
                : string.Join("、", texts.Take(3)) + " 等 " + texts.Count + " 类";
        }
    }
}
