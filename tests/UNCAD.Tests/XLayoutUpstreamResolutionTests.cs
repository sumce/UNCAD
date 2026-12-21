using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.Text;
using UNCAD.Features.XLayout;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// XL-007：XLAYOUT 上游编号解析——无台账/缺机台时保留图框记录的上游并标明
    /// 来源；同名歧义仍待确认；台账与图框冲突显式提示且不静默覆盖。排列、筛选、
    /// 统计与报表共用同一口径。
    /// </summary>
    public sealed class XLayoutUpstreamResolutionTests
    {
        private static string Key(string machine, string circuit, string upstream)
            => CircuitIdentityKey.Of(new MachineRow
                { MachineId = machine, CircuitName = circuit, Fr = upstream });

        private static MachineRow Row(string machine, string circuit, string upstream)
            => new MachineRow { MachineId = machine, CircuitName = circuit, Fr = upstream };

        private static XLayoutFrameItem Item(string machine, string circuit,
            string handle, string upstream = "", string key = null,
            bool keyed = true, int x = 0)
            => new XLayoutFrameItem(machine, circuit,
                new FrameRectangle(handle, x, 0, x + 800, 400), handle,
                upstream ?? "",
                key ?? (keyed && upstream != null ? Key(machine, circuit, upstream) : ""));

        private static XLayoutArrangeContext Context(params MachineRow[] rows)
        {
            var context = new XLayoutArrangeContext();
            int order = 0;
            foreach (MachineRow row in rows) context.AddRow(row, order++);
            return context;
        }

        private static XLayoutWorkbookContext Workbook(params MachineRow[] rows)
        {
            var byMachine = new Dictionary<string, List<MachineRow>>(
                IdentityTextNormalizer.Comparer);
            foreach (MachineRow row in rows)
            {
                string key = IdentityTextNormalizer.Key(row.MachineId);
                if (!byMachine.TryGetValue(key, out List<MachineRow> bucket))
                    byMachine[key] = bucket = new List<MachineRow>();
                bucket.Add(row);
            }
            return new XLayoutWorkbookContext(true, byMachine, rows.ToList(),
                new Dictionary<string, string>());
        }

        private static string[] RowLabels(IReadOnlyList<XLayoutPlacement> placements)
            => placements.GroupBy(placement => placement.RowIndex)
                .OrderBy(group => group.Key)
                .Select(group => group.First().RowLabel).ToArray();

        // ---- 解析核心 ----

        [Fact]
        public void Resolve_NoLedger_KeepsFrameRecordedUpstreamWithSource()
        {
            XLayoutUpstreamResolution resolution = XLayoutUpstreamResolver.Resolve(
                XLayoutArrangeContext.Empty,
                Item("M700", "Pump", "h1", "3U-PP-05"));

            Assert.Equal(XLayoutUpstreamSource.FrameRecorded, resolution.Source);
            Assert.Equal("3U-PP-05", resolution.Upstream);
            Assert.Equal("3U-PP-05", resolution.DisplayUpstream);
            Assert.Equal("", resolution.LedgerUpstream);
            Assert.False(resolution.IsConflict);
            Assert.False(resolution.IsPending);
            Assert.Contains("图框记录", resolution.SourceText, StringComparison.Ordinal);
            Assert.Contains("图框记录", resolution.Note, StringComparison.Ordinal);
        }

        [Fact]
        public void Resolve_LedgerMissingMachine_KeepsFrameRecordedUpstream()
        {
            // 台账可用，但只登记了别的机台 → 本机台仍按“无基准”处理，图框明文兜底。
            XLayoutArrangeContext context = Context(Row("M-OTHER", "Pump", "3U-OTHER-01"));
            XLayoutUpstreamResolution resolution = XLayoutUpstreamResolver.Resolve(context,
                Item("M700", "Pump", "h1", "3U-PP-05"));

            Assert.Equal(XLayoutUpstreamSource.FrameRecorded, resolution.Source);
            Assert.Equal("3U-PP-05", resolution.Upstream);
        }

        [Fact]
        public void Resolve_LedgerWithoutUpstream_FallsBackToFrameRecorded()
        {
            // 台账登记了该回路但 U_上游编号为空：图框记录了上游 → 保留并标来源。
            XLayoutArrangeContext context = Context(Row("M700", "Pump", ""));
            XLayoutUpstreamResolution resolution = XLayoutUpstreamResolver.Resolve(context,
                Item("M700", "Pump", "h1", "3U-PP-05"));

            Assert.Equal(XLayoutUpstreamSource.FrameRecorded, resolution.Source);
            Assert.Equal("3U-PP-05", resolution.Upstream);
            Assert.Equal("", resolution.LedgerUpstream);
        }

        [Fact]
        public void Resolve_OldTemplateWithoutUpstream_UsesUniqueLedgerUpstream()
        {
            XLayoutArrangeContext context = Context(Row("M700", "LP", "3U-LP-02"));
            XLayoutUpstreamResolution resolution = XLayoutUpstreamResolver.Resolve(context,
                Item("M700", "LP", "h1", "", keyed: false));

            Assert.Equal(XLayoutUpstreamSource.Ledger, resolution.Source);
            Assert.Equal("3U-LP-02", resolution.Upstream);
            Assert.Equal("3U-LP-02", resolution.DisplayUpstream);
            Assert.Contains("台账", resolution.SourceText, StringComparison.Ordinal);
        }

        [Fact]
        public void Resolve_Agree_IgnoresUpstreamAnnotations()
        {
            // 图框记“编号 槽位(轴位)”，台账记纯编号：同一条回路，不算冲突。
            XLayoutArrangeContext context = Context(Row("M700", "Pump", "3U-PP-03"));
            XLayoutUpstreamResolution resolution = XLayoutUpstreamResolver.Resolve(context,
                Item("M700", "Pump", "h1", "3U-PP-03 36(43/AC)"));

            Assert.Equal(XLayoutUpstreamSource.Agree, resolution.Source);
            Assert.Equal("3U-PP-03", resolution.Upstream);
            Assert.Equal("3U-PP-03 36(43/AC)", resolution.DisplayUpstream);
            Assert.Equal("3U-PP-03 36(43/AC)", resolution.FrameUpstream);
            Assert.Equal("3U-PP-03", resolution.LedgerUpstream);
            Assert.False(resolution.IsConflict);
        }

        [Fact]
        public void Resolve_Conflict_KeepsFrameActualAndExposesLedgerRequirement()
        {
            XLayoutArrangeContext context = Context(Row("M800", "Pump", "3U-NEW-PP-01"));
            XLayoutUpstreamResolution resolution = XLayoutUpstreamResolver.Resolve(context,
                Item("M800", "Pump", "h1", "3U-OLD-PP-09"));

            Assert.Equal(XLayoutUpstreamSource.Conflict, resolution.Source);
            // 冲突不静默覆盖图框实际：排列分组按图框记录，台账要求单独保留。
            Assert.Equal("3U-OLD-PP-09", resolution.Upstream);
            Assert.Equal("3U-OLD-PP-09", resolution.DisplayUpstream);
            Assert.Equal("3U-NEW-PP-01", resolution.LedgerUpstream);
            Assert.True(resolution.IsConflict);
            Assert.Contains("冲突", resolution.SourceText, StringComparison.Ordinal);
            Assert.Contains("3U-OLD-PP-09", resolution.SourceText, StringComparison.Ordinal);
            Assert.Contains("3U-NEW-PP-01", resolution.SourceText, StringComparison.Ordinal);
            Assert.Contains("上游冲突", resolution.Note, StringComparison.Ordinal);
        }

        [Fact]
        public void Resolve_SameNameKeyless_StaysPendingEvenWithRecordedUpstream()
        {
            XLayoutArrangeContext context = Context(
                Row("M601", "AC Rack", "3N-11B1A-PP-01"),
                Row("M601", "AC Rack", "3N-31D2A-PP-02"));
            XLayoutUpstreamResolution resolution = XLayoutUpstreamResolver.Resolve(context,
                Item("M601", "AC Rack", "h1", "3N-OLD-PP-09", keyed: false));

            Assert.Equal(XLayoutUpstreamSource.Pending, resolution.Source);
            Assert.True(resolution.IsPending);
            // 同名歧义不进任何上流行（空生效值）；但明细仍展示图框实际明文。
            Assert.Equal("", resolution.Upstream);
            Assert.Equal("3N-OLD-PP-09", resolution.DisplayUpstream);
            Assert.Contains("3N-11B1A-PP-01", resolution.LedgerCandidates);
            Assert.Contains("3N-31D2A-PP-02", resolution.LedgerCandidates);
            Assert.Contains("待确认", resolution.SourceText, StringComparison.Ordinal);
            Assert.Contains("3N-OLD-PP-09", resolution.SourceText, StringComparison.Ordinal);
            Assert.Contains("同名回路待确认", resolution.PendingNote, StringComparison.Ordinal);
        }

        // ---- 排列（上游模式） ----

        [Fact]
        public void UpstreamMode_NoLedger_UsesFrameRecordedUpstreamRow()
        {
            var items = new[]
            {
                Item("M700", "Pump", "h1", "3U-PP-05"),
                Item("M701", "Fan", "h2", "3U-PP-05")
            };

            IReadOnlyList<XLayoutPlacement> placements = XLayoutLayout.Arrange(items,
                XLayoutArrangeContext.Empty, XLayoutArrangeMode.Upstream);

            // 旧实现台账不可用时两框都掉进“未配上游”；现在按图框记录的上游同行。
            Assert.Equal(new[] { "3U-PP-05" }, RowLabels(placements));
            Assert.Equal(2, placements.Count);
            Assert.Equal("3U-PP-05", XLayoutLayout.UpstreamOf(
                XLayoutArrangeContext.Empty, items[0]));
        }

        [Fact]
        public void UpstreamMode_LedgerMissingMachine_UsesFrameRecordedUpstreamRow()
        {
            XLayoutArrangeContext context = Context(Row("M-OTHER", "Pump", "3U-OTHER-01"));
            var items = new[] { Item("M700", "Pump", "h1", "3U-PP-05") };

            IReadOnlyList<XLayoutPlacement> placements = XLayoutLayout.Arrange(items,
                context, XLayoutArrangeMode.Upstream);

            Assert.Equal(new[] { "3U-PP-05" }, RowLabels(placements));
        }

        [Fact]
        public void UpstreamMode_Conflict_GroupsByFrameActualNotLedgerRequirement()
        {
            XLayoutArrangeContext context = Context(Row("M800", "Pump", "3U-NEW-PP-01"));
            var items = new[] { Item("M800", "Pump", "h1", "3U-OLD-PP-09") };

            IReadOnlyList<XLayoutPlacement> placements = XLayoutLayout.Arrange(items,
                context, XLayoutArrangeMode.Upstream);

            // 图框实际记的是 OLD：行首标签不能静默写成台账要求的 NEW。
            Assert.Equal(new[] { "3U-OLD-PP-09" }, RowLabels(placements));
            Assert.Equal("3U-OLD-PP-09", XLayoutLayout.UpstreamOf(context, items[0]));
        }

        [Fact]
        public void UpstreamMode_KeylessSameName_StillPendingRow()
        {
            XLayoutArrangeContext context = Context(
                Row("M601", "AC Rack", "3N-11B1A-PP-01"),
                Row("M601", "AC Rack", "3N-31D2A-PP-02"));
            var items = new[]
            {
                Item("M601", "AC Rack", "h1", "3N-OLD-PP-09", keyed: false),
                Item("M601", "AC Rack", "h2", "3N-11B1A-PP-01")
            };

            IReadOnlyList<XLayoutPlacement> placements = XLayoutLayout.Arrange(items,
                context, XLayoutArrangeMode.Upstream);

            // h2 键命中台账 → 自己的上流行；h1 键不可用 → 待确认行（不按明文猜）。
            Assert.Equal(new[] { "3N-11B1A-PP-01", XLayoutLayout.AmbiguousUpstreamLabel },
                RowLabels(placements));
            Assert.Equal("", XLayoutLayout.UpstreamOf(context, items[0]));
        }

        // ---- 统计（XLayoutCircuitStatus / XLayoutMachineSummary） ----

        [Fact]
        public void Evaluate_NoSnapshot_KeepsFrameUpstreamWithExplicitSource()
        {
            var unavailable = new XLayoutWorkbookContext(false,
                new Dictionary<string, List<MachineRow>>(), new List<MachineRow>(),
                new Dictionary<string, string>());
            var warning = new Dictionary<string, XLayoutMarkerKind>(StringComparer.OrdinalIgnoreCase);

            Dictionary<string, XLayoutMachineSummary> summaries =
                XLayoutCircuitStatus.Evaluate(
                    new[] { Item("M700", "Pump", "h1", "3U-PP-05") }, unavailable, warning);

            XLayoutMachineSummary summary = Assert.Single(summaries.Values);
            Assert.False(summary.StatusKnown);
            XLayoutFrameRow frame = Assert.Single(summary.Frames);
            Assert.Equal("3U-PP-05", frame.UpstreamId);
            Assert.Equal("图框记录", frame.UpstreamSourceText);
            Assert.Equal(XLayoutUpstreamSource.FrameRecorded, frame.UpstreamSource);
            Assert.False(frame.UpstreamConflict);
            Assert.Equal("无基准", frame.State);
            Assert.Empty(warning);
        }

        [Fact]
        public void Evaluate_LedgerMissingMachine_KeepsFrameUpstream()
        {
            XLayoutWorkbookContext workbook = Workbook(Row("M-OTHER", "Pump", "3U-OTHER-01"));
            var warning = new Dictionary<string, XLayoutMarkerKind>(StringComparer.OrdinalIgnoreCase);

            Dictionary<string, XLayoutMachineSummary> summaries =
                XLayoutCircuitStatus.Evaluate(
                    new[] { Item("M700", "Pump", "h1", "3U-PP-05") }, workbook, warning);

            XLayoutMachineSummary summary = Assert.Single(summaries.Values);
            Assert.False(summary.StatusKnown);
            Assert.Equal("3U-PP-05", Assert.Single(summary.Frames).UpstreamId);
            Assert.Equal(XLayoutUpstreamSource.FrameRecorded,
                Assert.Single(summary.Frames).UpstreamSource);
            Assert.Empty(warning);
        }

        [Fact]
        public void Evaluate_UpstreamConflict_IsWarningWithBothValuesAndFrameHandle()
        {
            XLayoutWorkbookContext workbook = Workbook(Row("M800", "Pump", "3U-NEW-PP-01"));
            var warning = new Dictionary<string, XLayoutMarkerKind>(StringComparer.OrdinalIgnoreCase);

            Dictionary<string, XLayoutMachineSummary> summaries =
                XLayoutCircuitStatus.Evaluate(
                    new[] { Item("M800", "Pump", "h1", "3U-OLD-PP-09") }, workbook, warning);

            XLayoutMachineSummary summary = Assert.Single(summaries.Values);
            Assert.True(summary.StatusKnown);
            Assert.Equal(1, summary.UpstreamConflictCount);
            // 冲突不是“完整”，也不是红“缺回路”：黄色警告，并点名双方。
            Assert.False(summary.IsComplete);
            Assert.Equal(0, summary.MissingCircuitCount);
            Assert.Equal(XLayoutLabelStatus.Warning, summary.LabelStatus);
            Assert.Equal(1, summary.ReadinessRank);
            Assert.Contains("上游冲突 1", summary.StatusText, StringComparison.Ordinal);
            Assert.Contains("3U-OLD-PP-09", summary.DetailText, StringComparison.Ordinal);
            Assert.Contains("3U-NEW-PP-01", summary.DetailText, StringComparison.Ordinal);

            XLayoutFrameRow frame = Assert.Single(summary.Frames);
            Assert.Equal("h1", frame.Handle);
            Assert.Equal("3U-OLD-PP-09", frame.UpstreamId);
            Assert.Equal("3U-NEW-PP-01", frame.LedgerUpstreamId);
            Assert.True(frame.UpstreamConflict);
            Assert.Equal("上游冲突", frame.State);
            Assert.Contains("冲突", frame.UpstreamSourceText, StringComparison.Ordinal);
            Assert.Equal(XLayoutMarkerKind.UpstreamConflict, warning["h1"]);
            Assert.Equal(XLayoutMarkerKind.UpstreamConflict, frame.MarkerKind);
        }

        [Fact]
        public void Evaluate_KeylessSameNameWithRecordedUpstream_StaysPendingAndShowsActual()
        {
            XLayoutWorkbookContext workbook = Workbook(
                Row("M601", "AC Rack", "3N-11B1A-PP-01"),
                Row("M601", "AC Rack", "3N-31D2A-PP-02"));
            var warning = new Dictionary<string, XLayoutMarkerKind>(StringComparer.OrdinalIgnoreCase);

            Dictionary<string, XLayoutMachineSummary> summaries =
                XLayoutCircuitStatus.Evaluate(
                    new[] { Item("M601", "AC Rack", "h1", "3N-OLD-PP-09", keyed: false) },
                    workbook, warning);

            XLayoutMachineSummary summary = Assert.Single(summaries.Values);
            Assert.Equal(1, summary.UnresolvedCircuitCount);
            Assert.Equal(0, summary.UpstreamConflictCount);
            Assert.False(summary.IsComplete);
            Assert.Equal(XLayoutLabelStatus.Warning, summary.LabelStatus);
            Assert.Contains("待确认 1", summary.StatusText, StringComparison.Ordinal);
            XLayoutFrameRow frame = Assert.Single(summary.Frames);
            // 明细保留图框记录的上游明文，但来源是“待确认”，不能当成已核实。
            Assert.Equal("3N-OLD-PP-09", frame.UpstreamId);
            Assert.Equal(XLayoutUpstreamSource.Pending, frame.UpstreamSource);
            Assert.Equal("待确认", frame.State);
            Assert.Contains("待确认", frame.UpstreamSourceText, StringComparison.Ordinal);
            Assert.Equal(XLayoutMarkerKind.Pending, warning["h1"]);
        }

        [Fact]
        public void Evaluate_OldTemplateUniqueName_GetsLedgerUpstream()
        {
            XLayoutWorkbookContext workbook = Workbook(Row("M700", "LP", "3U-LP-02"));

            Dictionary<string, XLayoutMachineSummary> summaries =
                XLayoutCircuitStatus.Evaluate(
                    new[] { Item("M700", "LP", "h1", "", keyed: false) }, workbook, null);

            XLayoutMachineSummary summary = Assert.Single(summaries.Values);
            XLayoutFrameRow frame = Assert.Single(summary.Frames);
            Assert.Equal("3U-LP-02", frame.UpstreamId);
            Assert.Equal(XLayoutUpstreamSource.Ledger, frame.UpstreamSource);
            Assert.True(summary.IsComplete);
        }

        // ---- 清单筛选（XLayoutFilterList）与上游解析同口径 ----

        [Fact]
        public void FilterEntryWithUpstream_MatchesOldTemplateViaLedgerContext()
        {
            var entry = new XLayoutFilterEntry("M700", "LP", "3U-LP-02");
            var frame = Item("M700", "LP", "h1", "", keyed: false);
            XLayoutArrangeContext context = Context(Row("M700", "LP", "3U-LP-02"));

            // 不传台账对照：老图框没有记录上游 → 不命中（保持旧调用兼容）。
            Assert.False(XLayoutFilterList.Matches(entry, frame));
            // 传台账对照：与排列/报表同口径，按台账唯一回路名解析出上游 → 命中。
            Assert.True(XLayoutFilterList.Matches(entry, frame, context));
            Assert.True(new XLayoutFilterList(new[] { entry }, "list.csv")
                .IsMatched(frame, context));
        }

        [Fact]
        public void FilterEntryWithUpstream_Conflict_MatchesFrameActualOrLedgerRequirement()
        {
            XLayoutArrangeContext context = Context(Row("M800", "Pump", "3U-NEW-PP-01"));
            var frame = Item("M800", "Pump", "h1", "3U-OLD-PP-09");
            var actual = new XLayoutFilterEntry("M800", "Pump", "3U-OLD-PP-09");
            var required = new XLayoutFilterEntry("M800", "Pump", "3U-NEW-PP-01");

            // 图框实际（OLD）与台账要求（NEW）任一方被指定都指向同一张框；
            // 结果报表会同时标出冲突，不静默二选一。
            Assert.True(XLayoutFilterList.Matches(actual, frame, context));
            Assert.True(XLayoutFilterList.Matches(required, frame, context));
            Assert.False(XLayoutFilterList.Matches(
                new XLayoutFilterEntry("M800", "Pump", "3U-OTHER-PP-07"), frame, context));
        }

        [Fact]
        public void FilterEntryWithUpstream_KeylessSameName_NotGuessedByLedgerContext()
        {
            XLayoutArrangeContext context = Context(
                Row("M601", "AC Rack", "3N-11B1A-PP-01"),
                Row("M601", "AC Rack", "3N-31D2A-PP-02"));
            var keyless = Item("M601", "AC Rack", "h1", "", keyed: false);

            // 同名 + 没有可用身份键：不按台账上游猜命中（保持待确认口径）。
            Assert.False(XLayoutFilterList.Matches(
                new XLayoutFilterEntry("M601", "AC Rack", "3N-11B1A-PP-01"),
                keyless, context));
            // 但图框自己明文记录了上游时仍可命中（后续报表记待确认）。
            var recorded = Item("M601", "AC Rack", "h2", "3N-11B1A-PP-01", keyed: false);
            Assert.True(XLayoutFilterList.Matches(
                new XLayoutFilterEntry("M601", "AC Rack", "3N-11B1A-PP-01"),
                recorded, context));
        }
    }
}
