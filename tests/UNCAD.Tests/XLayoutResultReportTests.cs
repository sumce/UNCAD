using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// XLAYOUT 结果报表（D-055；XL-007/XL-008/XL-009）：
    /// 清单条目逐条给出范围/执行/业务完整性；指定上游的同名回路只核对那一条；
    /// 重复/错误/过期身份键不凑数；上游来源与冲突显式；只有全图核查才判
    /// “图纸不存在”；执行完成与业务完整性分开。
    /// </summary>
    public sealed class XLayoutResultReportTests
    {
        private static XLayoutFrameItem Item(string machine, string circuit,
            string handle, string upstream = "", bool keyed = true)
        {
            string key = keyed
                ? CircuitIdentityKey.Of(new MachineRow
                    { MachineId = machine, CircuitName = circuit, Fr = upstream })
                : "";
            return new XLayoutFrameItem(machine, circuit,
                new FrameRectangle(handle, 0, 0, 100, 100), handle, upstream, key);
        }

        private static MachineRow Row(string machine, string circuit,
            string upstream = "")
            => new MachineRow
            {
                MachineId = machine, CircuitName = circuit, Fr = upstream
            };

        private static XLayoutResultListRow SingleRow(XLayoutResultReport report, int index)
            => report.FilterRows[index];

        // ---- 范围 / 执行 / 完整性（XL-009） ----

        [Fact]
        public void Build_WithFilterList_ClassifiesDoneNotArrangedAndNotInScope()
        {
            // 没有全图核查：不在初选里的条目只能说“不在本次范围/本次范围未找到”，
            // 不能说“图纸中不存在”。
            var filter = new XLayoutFilterList(new[]
            {
                new XLayoutFilterEntry("M1", "A"),
                new XLayoutFilterEntry("M1", "B"),    // 命中但未参与排版
                new XLayoutFilterEntry("M9", "Ghost") // 初选范围内没有
            }, "list.csv");
            var all = new List<XLayoutFrameItem>
            {
                Item("M1", "A", "h1"),
                Item("M1", "B", "h2"),
                Item("M2", "X", "h3")
            };
            var arranged = new List<XLayoutFrameItem> { all[0] };
            var rows = new[] { Row("M1", "A"), Row("M1", "B"), Row("M2", "X") };

            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, all, arranged,
                new Dictionary<string, XLayoutMachineSummary>(),
                rows);

            Assert.True(report.HasFilterList);
            Assert.Equal(3, report.FilterRows.Count);

            XLayoutResultListRow done = SingleRow(report, 0);
            Assert.Equal(XLayoutFilterOutcome.Done, done.Outcome);
            Assert.Equal("Done", done.OutcomeText);
            Assert.Equal("已参与排版 1 框", done.ExecutionText);
            Assert.Equal(XLayoutCompleteness.Complete, done.Completeness);
            Assert.Equal("完整", done.CompletenessText);
            Assert.Equal("h1", done.FrameHandles);

            XLayoutResultListRow notArranged = SingleRow(report, 1);
            Assert.Equal(XLayoutFilterOutcome.NotArranged, notArranged.Outcome);
            Assert.Equal("未参与排版", notArranged.OutcomeText);
            Assert.Equal("未参与排版", notArranged.ExecutionText);
            Assert.Equal(XLayoutCompleteness.NotEvaluated, notArranged.Completeness);
            Assert.Equal("—", notArranged.CompletenessText);
            Assert.Contains("未勾选参与本次排版", notArranged.Note, StringComparison.Ordinal);

            XLayoutResultListRow notInScope = SingleRow(report, 2);
            Assert.Equal(XLayoutFilterOutcome.NotInScope, notInScope.Outcome);
            Assert.Equal("不在本次范围", notInScope.OutcomeText);
            Assert.Equal("不在本次范围", notInScope.ExecutionText);
            Assert.Equal(XLayoutCompleteness.NotEvaluated, notInScope.Completeness);
            Assert.Contains("未做全图核查", notInScope.Note, StringComparison.Ordinal);
            Assert.DoesNotContain("图纸中不存在", notInScope.OutcomeText,
                StringComparison.Ordinal);

            // 排版图框 sheet 始终在：只含本次参与的图框。
            Assert.Single(report.FrameRows);
            Assert.Equal("h1", report.FrameRows[0].FrameHandle);
            Assert.Equal(3, report.InitialSelectionCount);
            Assert.False(report.FullDrawingVerified);
            Assert.Contains("未做全图核查", report.ScopeSummaryText,
                StringComparison.Ordinal);
        }

        [Fact]
        public void Build_FullDrawingScope_DistinguishesAbsentFromOutsideSelection()
        {
            var filter = new XLayoutFilterList(new[]
            {
                new XLayoutFilterEntry("M1", "A"),      // 参与排版 → Done
                new XLayoutFilterEntry("M2", "X"),      // 图纸存在但不在初选范围
                new XLayoutFilterEntry("M9", "Ghost")   // 全图核查确认不存在
            }, "list.csv");
            var all = new List<XLayoutFrameItem> { Item("M1", "A", "h1") };
            var arranged = new List<XLayoutFrameItem> { all[0] };
            var full = new List<XLayoutFrameItem>
            {
                all[0], Item("M2", "X", "h3"), Item("M2", "Y", "h4"), Item("M1", "B", "h5")
            };
            var scope = new XLayoutReportScope(1, full.Count, full);

            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, all, arranged,
                new Dictionary<string, XLayoutMachineSummary>(),
                new[] { Row("M1", "A"), Row("M2", "X") },
                scope: scope);

            Assert.True(report.FullDrawingVerified);
            Assert.Equal(4, report.FullDrawingVerifiedCount);
            Assert.Equal("h1", SingleRow(report, 0).FrameHandles);

            XLayoutResultListRow outside = SingleRow(report, 1);
            Assert.Equal(XLayoutFilterOutcome.NotInScope, outside.Outcome);
            Assert.Equal("不在本次范围", outside.OutcomeText);
            Assert.Contains("图纸中存在", outside.Note, StringComparison.Ordinal);
            Assert.Contains("h3", outside.Note, StringComparison.Ordinal);
            Assert.Contains("初选 1 个图框", outside.Note, StringComparison.Ordinal);
            Assert.Equal(XLayoutCompleteness.NotEvaluated, outside.Completeness);

            XLayoutResultListRow absent = SingleRow(report, 2);
            Assert.Equal(XLayoutFilterOutcome.NotFound, absent.Outcome);
            Assert.Equal("图纸中不存在", absent.OutcomeText);
            Assert.Equal("图纸中不存在", absent.ExecutionText);
            Assert.Contains("已核查全图", absent.Note, StringComparison.Ordinal);
            Assert.Contains("未找到", absent.Note, StringComparison.Ordinal);
            Assert.Equal(XLayoutCompleteness.NotEvaluated, absent.Completeness);
            Assert.Contains("已核查全图", report.ScopeSummaryText,
                StringComparison.Ordinal);
        }

        [Fact]
        public void Build_FullDrawingCountOnly_StillDoesNotClaimAbsent()
        {
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry("M9", "Ghost") }, "list.csv");
            var scope = new XLayoutReportScope(2, 10);
            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, new List<XLayoutFrameItem>(), new List<XLayoutFrameItem>(),
                new Dictionary<string, XLayoutMachineSummary>(), null, null, scope);

            XLayoutResultListRow row = Assert.Single(report.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.NotInScope, row.Outcome);
            Assert.Contains("全图共 10 个图框", row.Note, StringComparison.Ordinal);
            Assert.Contains("未核查其身份", row.Note, StringComparison.Ordinal);
            Assert.Contains("不判定“图纸不存在”", report.ScopeSummaryText,
                StringComparison.Ordinal);
        }

        [Fact]
        public void Build_MachineLevelEntry_NoteCarriesArrangedCount()
        {
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry("M1", "") }, "list.csv");
            var all = new List<XLayoutFrameItem>
            {
                Item("M1", "A", "h1"),
                Item("M1", "B", "h2")
            };

            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, all, all,
                new Dictionary<string, XLayoutMachineSummary>(),
                new[] { Row("M1", "A"), Row("M1", "B") });

            XLayoutResultListRow row = Assert.Single(report.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Done, row.Outcome);
            Assert.Equal("（整台）", row.CircuitName);
            Assert.Contains("2 个回路参与排版", row.Note);
            Assert.Equal("h1、h2", row.FrameHandles);
            Assert.Equal("已参与排版 2 框", row.ExecutionText);
            Assert.Equal(XLayoutCompleteness.Complete, row.Completeness);
        }

        [Fact]
        public void Build_WithoutFilterList_OnlyFrameRows()
        {
            XLayoutResultReport report = XLayoutResultReport.Build(
                null,
                new List<XLayoutFrameItem> { Item("M1", "A", "h1") },
                new List<XLayoutFrameItem> { Item("M1", "A", "h1") },
                new Dictionary<string, XLayoutMachineSummary>());

            Assert.False(report.HasFilterList);
            Assert.Empty(report.FilterRows);
            Assert.Single(report.FrameRows);
            Assert.Equal("Done", XLayoutResultReport.DoneText);
        }

        [Fact]
        public void Build_MachineSummaryDetailFeedsNotes()
        {
            var summary = new XLayoutMachineSummary("M1")
            {
                StatusKnown = true,
                MissingCircuitCount = 1
            };
            summary.MissingCircuitNames.Add("C");

            XLayoutResultReport report = XLayoutResultReport.Build(
                new XLayoutFilterList(new[] { new XLayoutFilterEntry("M1", "A") },
                    "list.csv"),
                new List<XLayoutFrameItem> { Item("M1", "A", "h1") },
                new List<XLayoutFrameItem> { Item("M1", "A", "h1") },
                new Dictionary<string, XLayoutMachineSummary> { ["M1"] = summary },
                new[] { Row("M1", "A") });

            Assert.Contains("缺 C", report.FilterRows[0].Note);
            Assert.Contains("缺 C", report.FrameRows[0].Note);
        }

        // ---- XL-008：指定上游 / 同名 / 重复与过期身份键 ----

        private const string Machine = "M601";
        private const string Circuit = "AC Rack";
        private const string Up1 = "3N-11B1A-PP-01";
        private const string Up2 = "3N-31D2A-PP-02";

        [Fact]
        public void DesignatedUpstream_OnlyThatSameNameCircuitIsRequired_IsDone()
        {
            // 台账 M601/AC Rack 有 PP-01、PP-02 两条；清单只指定 PP-02。
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry(Machine, Circuit, Up2) }, "list.xlsx");
            var all = new List<XLayoutFrameItem>
            {
                Item(Machine, Circuit, "h1", Up1),
                Item(Machine, Circuit, "h2", Up2)
            };
            var arranged = new List<XLayoutFrameItem> { all[1] };
            var rows = new[] { Row(Machine, Circuit, Up1), Row(Machine, Circuit, Up2) };

            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, all, arranged,
                new Dictionary<string, XLayoutMachineSummary>(), rows);

            XLayoutResultListRow row = Assert.Single(report.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Done, row.Outcome);
            Assert.Equal("Done", row.OutcomeText);
            Assert.Equal("h2", row.FrameHandles);
            Assert.Equal(XLayoutCompleteness.Complete, row.Completeness);
            Assert.DoesNotContain("同名回路", row.Note, StringComparison.Ordinal);
            Assert.All(report.FrameRows, frame => Assert.Equal("h2", frame.FrameHandle));
        }

        [Fact]
        public void DesignatedUpstream_CircuitNotArranged_IsNotArranged()
        {
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry(Machine, Circuit, Up2) }, "list.xlsx");
            var all = new List<XLayoutFrameItem>
            {
                Item(Machine, Circuit, "h1", Up1),
                Item(Machine, Circuit, "h2", Up2)
            };
            var arranged = new List<XLayoutFrameItem> { all[0] };

            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, all, arranged,
                new Dictionary<string, XLayoutMachineSummary>(),
                new[] { Row(Machine, Circuit, Up1), Row(Machine, Circuit, Up2) });

            XLayoutResultListRow row = Assert.Single(report.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.NotArranged, row.Outcome);
            Assert.Equal("未参与排版", row.ExecutionText);
            Assert.Equal(XLayoutCompleteness.NotEvaluated, row.Completeness);
        }

        [Fact]
        public void SameNameNoUpstream_OneArranged_IsPartial_AndBoth_IsDone()
        {
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry(Machine, Circuit) }, "list.xlsx");
            var all = new List<XLayoutFrameItem>
            {
                Item(Machine, Circuit, "h1", Up1),
                Item(Machine, Circuit, "h2", Up2)
            };
            var rows = new[] { Row(Machine, Circuit, Up1), Row(Machine, Circuit, Up2) };

            XLayoutResultReport partial = XLayoutResultReport.Build(filter, all,
                new List<XLayoutFrameItem> { all[0] },
                new Dictionary<string, XLayoutMachineSummary>(), rows);
            XLayoutResultListRow partialRow = Assert.Single(partial.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Partial, partialRow.Outcome);
            Assert.Equal("不全", partialRow.OutcomeText);
            Assert.Equal("已参与排版 1 框", partialRow.ExecutionText);
            Assert.Equal(XLayoutCompleteness.Incomplete, partialRow.Completeness);
            Assert.Contains("同名回路 2 条", partialRow.Note, StringComparison.Ordinal);
            Assert.Contains("本次排版 1 条", partialRow.Note, StringComparison.Ordinal);

            XLayoutResultReport complete = XLayoutResultReport.Build(filter, all, all,
                new Dictionary<string, XLayoutMachineSummary>(), rows);
            XLayoutResultListRow doneRow = Assert.Single(complete.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Done, doneRow.Outcome);
            Assert.Equal("Done", doneRow.OutcomeText);
            Assert.Equal(XLayoutCompleteness.Complete, doneRow.Completeness);
            Assert.Equal(new[] { Up1, Up2 },
                complete.FrameRows.Select(row => row.UpstreamId));
        }

        [Fact]
        public void DuplicateFrame_DoesNotPadSameNameCompleteness()
        {
            // PP-01 画了两张（同一身份键）不能凑成 2 条；PP-02 仍缺 → 不全。
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry(Machine, Circuit) }, "list.xlsx");
            var all = new List<XLayoutFrameItem>
            {
                Item(Machine, Circuit, "h1", Up1),
                Item(Machine, Circuit, "h2", Up1),
                Item(Machine, Circuit, "h3", Up2)
            };
            var arranged = new List<XLayoutFrameItem> { all[0], all[1] };

            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, all, arranged,
                new Dictionary<string, XLayoutMachineSummary>(),
                new[] { Row(Machine, Circuit, Up1), Row(Machine, Circuit, Up2) });

            XLayoutResultListRow row = Assert.Single(report.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Partial, row.Outcome);
            Assert.Contains("本次排版 1 条", row.Note, StringComparison.Ordinal);
            Assert.Contains("重复或身份键不匹配", row.Note, StringComparison.Ordinal);
        }

        [Fact]
        public void StaleIdentityKey_DoesNotPadCompleteness_AndIsPendingNotDone()
        {
            // PP-01 正常 + 一张过期键（PP-09）图框：过期键既不能凑成第二条，也不能
            // 被忽略成 Done——它和同名台账对不上，必须报待确认。
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry(Machine, Circuit) }, "list.xlsx");
            string staleUpstream = "3N-OLD-PP-09";
            var all = new List<XLayoutFrameItem>
            {
                Item(Machine, Circuit, "h1", Up1),
                Item(Machine, Circuit, "h2", staleUpstream)
            };
            var arranged = new List<XLayoutFrameItem> { all[0] };

            XLayoutResultReport onlyOne = XLayoutResultReport.Build(
                filter, all, arranged,
                new Dictionary<string, XLayoutMachineSummary>(),
                new[] { Row(Machine, Circuit, Up1), Row(Machine, Circuit, Up2) });
            Assert.Equal(XLayoutFilterOutcome.Partial,
                Assert.Single(onlyOne.FilterRows).Outcome);

            XLayoutResultReport withStale = XLayoutResultReport.Build(
                filter, all, all,
                new Dictionary<string, XLayoutMachineSummary>(),
                new[] { Row(Machine, Circuit, Up1), Row(Machine, Circuit, Up2) });
            XLayoutResultListRow row = Assert.Single(withStale.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Pending, row.Outcome);
            Assert.Equal("待确认", row.OutcomeText);
            Assert.Equal("待确认", row.CompletenessText);
            Assert.Contains("同名回路", row.Note, StringComparison.Ordinal);
            Assert.Contains("h2", row.Note, StringComparison.Ordinal);
            Assert.Contains(staleUpstream, row.Note, StringComparison.Ordinal);
            // 过期键不能被当成被指定上游或凑数：PP-02 仍未被覆盖。
            Assert.NotEqual(XLayoutFilterOutcome.Done, row.Outcome);
        }

        [Fact]
        public void DesignatedUpstream_DuplicateOfDesignatedCircuit_StaysDone()
        {
            // 指定 PP-02，PP-02 本身已排（多一张重复框不影响“指定回路已完成”，
            // 但重复不能顶替别的同名回路）。
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry(Machine, Circuit, Up2) }, "list.xlsx");
            var all = new List<XLayoutFrameItem>
            {
                Item(Machine, Circuit, "h1", Up2),
                Item(Machine, Circuit, "h2", Up2),
                Item(Machine, Circuit, "h3", Up1)
            };
            var arranged = new List<XLayoutFrameItem> { all[0], all[1] };

            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, all, arranged,
                new Dictionary<string, XLayoutMachineSummary>(),
                new[] { Row(Machine, Circuit, Up1), Row(Machine, Circuit, Up2) });

            XLayoutResultListRow row = Assert.Single(report.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Done, row.Outcome);
            Assert.Equal(2, row.FrameHandles.Split('、').Length);
        }

        [Fact]
        public void MultipleEntries_SameMachine_ReportIndependently()
        {
            // 多条清单条目（整条同名 + 指定 PP-02 + 指定 PP-01）同机台并存。
            var filter = new XLayoutFilterList(new[]
            {
                new XLayoutFilterEntry(Machine, Circuit),
                new XLayoutFilterEntry(Machine, Circuit, Up2),
                new XLayoutFilterEntry(Machine, Circuit, Up1)
            }, "list.xlsx");
            var all = new List<XLayoutFrameItem>
            {
                Item(Machine, Circuit, "h1", Up1),
                Item(Machine, Circuit, "h2", Up2)
            };
            var arranged = new List<XLayoutFrameItem> { all[1] };
            var rows = new[] { Row(Machine, Circuit, Up1), Row(Machine, Circuit, Up2) };

            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, all, arranged,
                new Dictionary<string, XLayoutMachineSummary>(), rows);

            Assert.Equal(3, report.FilterRows.Count);
            Assert.Equal(XLayoutFilterOutcome.Partial, report.FilterRows[0].Outcome);
            Assert.Equal(XLayoutFilterOutcome.Done, report.FilterRows[1].Outcome);
            Assert.Equal(XLayoutFilterOutcome.NotArranged, report.FilterRows[2].Outcome);
            Assert.Equal(Up2, report.FilterRows[1].UpstreamId);
            Assert.Equal(Up1, report.FilterRows[2].UpstreamId);
        }

        // ---- XL-007：上游来源 / 冲突 / 旧模板 / 无快照 ----

        [Fact]
        public void OldTemplateFrame_UniqueNameLedgerUpstream_MatchesEntryAndShowsLedgerSource()
        {
            // 旧模板图框：没有 frameinfo_json（上游、身份键都为空）；台账里回路名唯一，
            // 上游要求 PP-02。清单指定 PP-02 → 按同一口径命中、Done，来源=台账。
            const string machine = "M700";
            const string circuit = "LP";
            const string upstream = "3N-LP-02";
            var frame = Item(machine, circuit, "h1", "", keyed: false);
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry(machine, circuit, upstream) }, "list.xlsx");

            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, new[] { frame }, new[] { frame },
                new Dictionary<string, XLayoutMachineSummary>(),
                new[] { Row(machine, circuit, upstream) },
                arrangeContext: null);

            XLayoutResultListRow row = Assert.Single(report.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Done, row.Outcome);
            Assert.Contains("台账", row.UpstreamSource, StringComparison.Ordinal);
            Assert.Contains("上游来源：台账", row.Note, StringComparison.Ordinal);
            XLayoutResultFrameRow frameRow = Assert.Single(report.FrameRows);
            Assert.Equal(upstream, frameRow.UpstreamId);
            Assert.Equal("台账", frameRow.UpstreamSource);
        }

        [Fact]
        public void OldTemplateKeylessFrame_SameNamePending_IsPendingNotNotFoundOrDone()
        {
            // 旧模板 + 同名台账：图框没有可用身份键，清单指定某条上游也不能猜；
            // 明确报待确认（不是“本次范围未找到”，更不是 Done）。
            var frame = Item(Machine, Circuit, "h1", "", keyed: false);
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry(Machine, Circuit, Up2) }, "list.xlsx");

            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, new[] { frame }, new[] { frame },
                new Dictionary<string, XLayoutMachineSummary>(),
                new[] { Row(Machine, Circuit, Up1), Row(Machine, Circuit, Up2) });

            XLayoutResultListRow row = Assert.Single(report.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Pending, row.Outcome);
            Assert.Equal("待确认", row.OutcomeText);
            Assert.Equal(XLayoutCompleteness.Pending, row.Completeness);
            Assert.Contains("同名待确认", row.Note, StringComparison.Ordinal);
            Assert.Contains("U1F/U1U", row.Note, StringComparison.Ordinal);
            Assert.DoesNotContain("图纸中不存在", row.OutcomeText, StringComparison.Ordinal);
        }

        [Fact]
        public void UpstreamConflict_IsSurfacedExplicitly_NotSilentlyOverwritten()
        {
            // 台账要求 PP-NEW，图框记录 PP-OLD（身份键过期按唯一回路名配对）：
            // 不静默改成台账值；报表/来源/备注显式列出双方，结果记待确认。
            const string machine = "M800";
            const string circuit = "Pump";
            const string ledgerUpstream = "3N-NEW-PP-01";
            const string frameUpstream = "3N-OLD-PP-09";
            var frame = Item(machine, circuit, "h1", frameUpstream);
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry(machine, circuit) }, "list.xlsx");

            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, new[] { frame }, new[] { frame },
                new Dictionary<string, XLayoutMachineSummary>(),
                new[] { Row(machine, circuit, ledgerUpstream) });

            XLayoutResultListRow row = Assert.Single(report.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Pending, row.Outcome);
            Assert.Contains("上游冲突", row.Note, StringComparison.Ordinal);
            Assert.Contains(frameUpstream, row.Note, StringComparison.Ordinal);
            Assert.Contains(ledgerUpstream, row.Note, StringComparison.Ordinal);
            Assert.Contains("冲突", row.UpstreamSource, StringComparison.Ordinal);
            Assert.Contains(frameUpstream, row.UpstreamSource, StringComparison.Ordinal);
            Assert.Contains(ledgerUpstream, row.UpstreamSource, StringComparison.Ordinal);

            XLayoutResultFrameRow frameRow = Assert.Single(report.FrameRows);
            // 图框实际（PP-OLD）不被台账要求（PP-NEW）覆盖。
            Assert.Equal(frameUpstream, frameRow.UpstreamId);
            Assert.Equal(ledgerUpstream, frameRow.LedgerUpstreamId);
            Assert.Contains("冲突", frameRow.UpstreamSource, StringComparison.Ordinal);
            Assert.Contains("上游冲突", frameRow.Note, StringComparison.Ordinal);
        }

        [Fact]
        public void WithoutSnapshot_FrameRecordedUpstreamKept_AsUnverifiedSource()
        {
            // 无快照：台账不可用；图框记录的上游必须保留并显式标来源；业务完整性
            // 只能记“未核实”，不能冒充 Done 或不全。
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry(Machine, Circuit, Up2) }, "list.xlsx");
            var frame = Item(Machine, Circuit, "h2", Up2);

            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, new[] { frame }, new[] { frame },
                new Dictionary<string, XLayoutMachineSummary>(),
                workbookRows: null);

            XLayoutResultListRow row = Assert.Single(report.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Unverified, row.Outcome);
            Assert.Equal("未核实", row.OutcomeText);
            Assert.Equal("已参与排版 1 框", row.ExecutionText);
            Assert.Equal(XLayoutCompleteness.Unverified, row.Completeness);
            Assert.Contains("无台账基准", row.Note, StringComparison.Ordinal);
            Assert.Contains("图框记录", row.UpstreamSource, StringComparison.Ordinal);
            XLayoutResultFrameRow frameRow = Assert.Single(report.FrameRows);
            Assert.Equal(Up2, frameRow.UpstreamId);
            Assert.Equal("图框记录", frameRow.UpstreamSource);
        }

        // ---- 整台条目 Done 定义（XL-009） ----

        [Fact]
        public void Build_MachineLevelEntry_WithoutBaseline_IsUnverifiedNotDone()
        {
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry("M1", "") }, "list.csv");
            var all = new List<XLayoutFrameItem>
            {
                Item("M1", "A", "h1"),
                Item("M1", "B", "h2")
            };

            XLayoutResultReport report = XLayoutResultReport.Build(
                filter, all, all,
                new Dictionary<string, XLayoutMachineSummary>());

            XLayoutResultListRow row = Assert.Single(report.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Unverified, row.Outcome);
            Assert.Equal("未核实", row.OutcomeText);
            Assert.Equal("已参与排版 2 框", row.ExecutionText);
            Assert.Equal(XLayoutCompleteness.Unverified, row.Completeness);
            Assert.Contains("2 个回路参与排版", row.Note);
            Assert.Contains("无台账基准", row.Note, StringComparison.Ordinal);
        }

        [Fact]
        public void Build_MachineLevelEntry_DoneRequiresWholeMachineComplete()
        {
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry("M1", "") }, "list.csv");
            var rows = new[] { Row("M1", "A"), Row("M1", "B") };
            var all = new List<XLayoutFrameItem>
            {
                Item("M1", "A", "h1"),
                Item("M1", "B", "h2")
            };

            // 全部回路参与且核实 → 整台 Done。
            XLayoutResultReport complete = XLayoutResultReport.Build(filter, all, all,
                new Dictionary<string, XLayoutMachineSummary>(), rows);
            XLayoutResultListRow done = Assert.Single(complete.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Done, done.Outcome);
            Assert.Equal(XLayoutCompleteness.Complete, done.Completeness);
            Assert.Equal("已参与排版 2 框", done.ExecutionText);

            // 只排一条 → 执行完成但业务不全，整台不是 Done。
            XLayoutResultReport partial = XLayoutResultReport.Build(filter, all,
                new List<XLayoutFrameItem> { all[0] },
                new Dictionary<string, XLayoutMachineSummary>(), rows);
            XLayoutResultListRow partialRow = Assert.Single(partial.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Partial, partialRow.Outcome);
            Assert.Equal("已参与排版 1 框", partialRow.ExecutionText);
            Assert.Equal(XLayoutCompleteness.Incomplete, partialRow.Completeness);
            Assert.Contains("缺 B", partialRow.Note, StringComparison.Ordinal);
            Assert.Contains("另有 1 个未参与", partialRow.Note, StringComparison.Ordinal);
        }

        [Fact]
        public void Build_MachineLevelEntry_DuplicateExtraAndPendingAreNotDone()
        {
            var filter = new XLayoutFilterList(
                new[] { new XLayoutFilterEntry("M1", "") }, "list.csv");
            var rows = new[] { Row("M1", "A"), Row("M1", "B") };

            // 多一张重复框 → 整台不全（重复不计入完成数）。
            var duplicate = new List<XLayoutFrameItem>
            {
                Item("M1", "A", "h1"),
                Item("M1", "A", "h2"),
                Item("M1", "B", "h3")
            };
            XLayoutResultReport dupReport = XLayoutResultReport.Build(filter, duplicate,
                duplicate, new Dictionary<string, XLayoutMachineSummary>(), rows);
            XLayoutResultListRow dupRow = Assert.Single(dupReport.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Partial, dupRow.Outcome);
            Assert.Equal(XLayoutCompleteness.Incomplete, dupRow.Completeness);
            Assert.Contains("重复 1 张图框", dupRow.Note, StringComparison.Ordinal);

            // 多出一条台账没有的回路 → 整台不全。
            var extra = new List<XLayoutFrameItem>
            {
                Item("M1", "A", "h1"),
                Item("M1", "B", "h2"),
                Item("M1", "C", "h3")
            };
            XLayoutResultReport extraReport = XLayoutResultReport.Build(filter, extra,
                extra, new Dictionary<string, XLayoutMachineSummary>(), rows);
            XLayoutResultListRow extraRow = Assert.Single(extraReport.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Partial, extraRow.Outcome);
            Assert.Contains("多出 1 条回路", extraRow.Note, StringComparison.Ordinal);

            // 同名待确认 → 整台待确认。
            var sameNameRows = new[] { Row("M1", "AC Rack", Up1), Row("M1", "AC Rack", Up2) };
            var pending = new List<XLayoutFrameItem>
            {
                Item("M1", "AC Rack", "h1", Up1),
                Item("M1", "AC Rack", "h2", "", keyed: false)
            };
            XLayoutResultReport pendingReport = XLayoutResultReport.Build(filter, pending,
                pending, new Dictionary<string, XLayoutMachineSummary>(), sameNameRows);
            XLayoutResultListRow pendingRow = Assert.Single(pendingReport.FilterRows);
            Assert.Equal(XLayoutFilterOutcome.Pending, pendingRow.Outcome);
            Assert.Equal(XLayoutCompleteness.Pending, pendingRow.Completeness);
            Assert.Contains("同名回路", pendingRow.Note, StringComparison.Ordinal);
            Assert.Contains("待确认", pendingRow.Note, StringComparison.Ordinal);
        }
    }
}
