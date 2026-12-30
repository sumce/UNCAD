using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Stat;
using UNCAD.Core.Trace;
using UNCAD.Core.Work;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class TraceQuantityTests
    {
        [Theory]
        [InlineData(false, false, "图面标注")]
        [InlineData(false, true, "图面标注 · 手工开洞")]
        [InlineData(true, true, "图面标注 · 按位置 · 手工开洞")]
        public void CableEvidence_ShowsVerifiedSourceAndManualHopWithoutChangingQuantityOrLocation(
            bool byPosition, bool manualHop, string title)
        {
            var link = new TraceRouteLink("F1/2", byPosition, manualHop);
            var hit = new StatContribution(0, StatKind.Cable, 4200.125);
            var row = TraceEvidence.From(hit, "B14", "4200.125mm", link);
            Assert.Equal(title, row.Title);
            Assert.Equal(manualHop, row.Matches("手工开洞"));
            Assert.Equal("4200.125mm", row.Note);
            Assert.Equal(4200.125, row.Millimeters);
            Assert.Equal("B14 / F1/2", row.Source);
            Assert.True(row.RefersTo("B14") && row.RefersTo("F1"));
        }

        [Fact]
        public void CableEvidence_DifferentHostsAndAmbiguousLabelsCannotRestoreAVerifiedSource()
        {
            var hit = new StatContribution(0, StatKind.Cable, 4200);
            var seen = new TraceRouteLink("F1/1", manualHop: true);
            var conflict = new TraceRouteLink("F1/2", byPosition: true);
            Assert.Equal(seen.CableTitle, seen.Merge(new TraceRouteLink("f1/1")).CableTitle);
            foreach (var rejected in new[] { seen.Merge(conflict).Merge(seen),
                seen.Merge(default), default(TraceRouteLink).Merge(seen) })
            {
                var row = TraceEvidence.From(hit, "B14", "4200mm", rejected);
                Assert.Equal("图面标注", row.Title);
                Assert.Equal("B14", row.Source);
                Assert.Equal(4200d, row.Millimeters);
                Assert.True(row.CanLocate && row.RefersTo("B14"));
                Assert.False(row.RefersTo("F1"));
            }
        }

        [Fact]
        public void CableSourceHints_DoNotReplaceTrayOrConduitSpecifications()
        {
            var link = new TraceRouteLink("F1", manualHop: true);
            foreach (var kind in new[] { StatKind.Bridge, StatKind.Conduit })
            {
                var hit = new StatContribution(0, kind, 2000, "规格 A");
                var row = TraceEvidence.From(hit, "B14", "规格 A 2000mm", link);
                Assert.Equal(hit.Spec, row.Title);
                Assert.Equal(2000d, row.Millimeters);
                Assert.Equal("B14 / F1", row.Source);
            }
        }

        [Fact]
        public void GeometricEvidenceNamesItsOriginWithoutChangingTextQuantityOrTarget()
        {
            var hit = new StatContribution(0, StatKind.Cable, 4200);
            var original = TraceEvidence.From(hit, "B14", "4200mm", "F1/2");
            var recovered = TraceEvidence.From(hit, "B14", "4200mm", "F1/2", byPosition: true);
            Assert.Contains("按位置", recovered.Title);
            Assert.DoesNotContain("按位置", original.Title);
            Assert.Equal(original.Note, recovered.Note);
            Assert.Equal(original.Millimeters, recovered.Millimeters);
            Assert.Equal(original.Source, recovered.Source);
            Assert.True(recovered.Matches("按位置"));
        }

        internal static WorkRow Frame(string oldMeasured = "3.1", string oldTotal = "9.1",
            string device = "2000", string warning = "", bool ledger = true, string reference = "",
            string handle = "A1", string circuit = "SP8", string panel = "PP-09", string machine = "M-1")
        {
            var record = new FrameInfoJsonRecord
            {
                MeasuredCableM = oldMeasured, TotalCableM = oldTotal, DeviceReserveMm = device,
                LastModifiedUtc = "2026-12-21T01:02:03Z"
            };
            var frame = WorkMachineTests.Frame(handle, circuit, panel, machine, warning: warning, record: record);
            var expected = new MachineRow
            {
                MachineId = machine, CircuitName = circuit, Fr = panel, Next = "插座盘",
                SourceRow = 23, CableLength = reference
            };
            return WorkMachine.Create(new[] { frame }, new[] { handle },
                ledger ? new[] { expected } : Array.Empty<MachineRow>()).Single().Rows.Single();
        }

        internal static TraceFrame Calculate(WorkRow row, TraceOptions options = null,
            string text = "5100mm", double owner = 3000, bool cable = true, string info = "",
            params DeviceReserveMarkerHit[] markers)
        {
            var settings = FillRuntimeOptions.Create("", 1, 11, 100, 250, null,
                cableOwnerReserveMillimeters: owner);
            var plan = TraceReservePlan.Read(row, info, markers.ToList(), true);
            var parts = new List<TraceEvidence>();
            var request = new SummationRequest(new[] { text, "桥架200*100 10格", "⌀20线管 2000mm" },
                new StatCalculationOptions { IncludeCable = cable });
            var stats = SummationModule.Execute(request, hit =>
                parts.Add(TraceEvidence.From(hit, "B" + hit.Index, request.Lines[hit.Index],
                    hit.Index == 0 ? "FF/1" : ""))).Statistics;
            stats.ApplySourceCoverage(true);
            var result = TraceFrame.Create(row, options ?? new TraceOptions(), parts, stats, plan, settings);
            Assert.False(stats.CableReserveApplied);
            return result;
        }

        [Fact]
        public void LedgerDifferencesAreReportedSeparatelyFromLengthAndRequireTrustedValuesOnBothSides()
        {
            var row = Frame("5.1", "11.1");
            var record = row.Frame.Record;
            record.Region = "A  区";
            record.PanelFloor = "２Ｆ";
            record.DeviceFloor = "2F";
            record.Next = "I-Line";
            record.HoseDiameter = "32";
            record.OriginalCableModel = "历史型号";
            row.Matched.Region = "A 区";
            row.Matched.PanelFloor = "2f";
            row.Matched.DeviceFloor = "3F";
            row.Matched.UpstreamAxis = "12/B";
            row.Matched.Dia = "50";
            row.Matched.Cable = "替代型号";
            var frame = Calculate(row);
            Assert.True(frame.Changed);
            Assert.False(frame.CableChanged);
            Assert.Equal("台账差异", frame.Comparison);
            Assert.Equal(2, frame.FieldDifferences);
            Assert.Equal(new[] { "上游类型", "设备楼层" },
                frame.Parts.Where(p => p.Kind == TraceKind.Field).Select(p => p.Title));
            Assert.All(frame.Parts.Where(p => p.Kind == TraceKind.Field), p =>
            {
                Assert.True(p.IsIssue && p.CanLocate);
                Assert.Equal("A1", p.Handle);
                Assert.Contains("台账第 23 行", p.Note);
            });
            Assert.Single(new TraceFilter(new[] { frame }, TraceMode.Changes, "设备楼层 ３Ｆ").Frames);
            Assert.Empty(TraceRecordReview.Compare(record, null, "A1"));
            Assert.Empty(TraceRecordReview.Compare(null, row.Matched, "A1"));
            Assert.Empty(TraceRecordReview.Compare(Frame(warning: "复制框").Frame.Record, row.Matched, "A1"));
            Assert.Equal("上游编号", FrameFieldDisplay.Label("Fr"));
        }

        [Fact]
        public void RecordHistoryIsBoundedNewestFirstAndNeverMixedIntoCurrentQuantities()
        {
            var row = Frame("5.1", "11.1");
            for (int index = 0; index < 27; index++)
                row.Frame.Record.Changes.Add(new FrameInfoJsonChange {
                    Command = "U1U", Field = "MeasuredCableM", Before = "", After = index.ToString(),
                    TimestampUtc = index == 26 ? "invalid" : "2026-12-22T12:01:09Z"
                });
            row.Frame.Record.Changes.Add(null);
            row.Frame.Record.Changes.Add(new FrameInfoJsonChange());
            var frame = Calculate(row);
            Assert.False(frame.Changed);
            Assert.Equal(FrameInfoJsonCodec.MaxChanges, frame.History.Count);
            Assert.Equal("26", frame.History.First().After);
            Assert.Equal("7", frame.History.Last().After);
            Assert.Equal("（空）", frame.History.First().Before);
            Assert.Equal("—", frame.History.First().When);
            Assert.Contains("2026", frame.History.Last().When);
            Assert.Equal("U1U", frame.History.Last().Command);
            Assert.Equal("电缆实测长度（m）", frame.History.Last().Field);
            Assert.Empty(TraceHistoryItem.Read(null));
        }

        [Fact]
        public void OnePassPreservesRepeatedInputsAndNeverCountsNotesAsCable()
        {
            var inputs = new[] { "2000mm", "共用桥架200*100 12格", "2000mm", "20mm²",
                "桥架200*100 5.5格", "⌀20线管 2000mm", "软管 1000mm", "电缆 3000mm" };
            var request = new SummationRequest(inputs, new StatCalculationOptions { MmPerGrid = 300 });
            var hits = new List<StatContribution>();
            var withTrace = SummationModule.Execute(request, hits.Add);
            Assert.Equal(new[] { 0, 2, 4, 5 }, hits.Select(h => h.Index));
            Assert.Equal(new[] { 2000d, 2000d, 1650d, 2000d }, hits.Select(h => h.Millimeters));
            Assert.Equal(4, withTrace.Statistics.CableSum);
            Assert.Equal(StatCalculator.BuildReport(SummationModule.Execute(request).Statistics),
                StatCalculator.BuildReport(withTrace.Statistics));
            Assert.Equal(withTrace.TotalMatchCount, hits.Count);
        }

        [Fact]
        public void ContributionsRespectEveryDisabledCategory()
        {
            var hits = new List<StatContribution>();
            var request = new SummationRequest(new[] { "2000mm", "桥架200*100 1格", "⌀20线管 2000mm" },
                new StatCalculationOptions { IncludeCable = false, IncludeBridge = false, IncludeConduit = false });
            Assert.Equal(0, SummationModule.Execute(request, hits.Add).TotalMatchCount);
            Assert.Empty(hits);
        }

        [Fact]
        public void TraceUsesSameReservePolicyAndListsAllThreeSources()
        {
            var row = Frame();
            var f = Calculate(row);
            Assert.Equal(5.1, f.Measured);
            Assert.Equal(11.1, f.Total);
            Assert.Equal(2, f.MeasuredDelta);
            Assert.Equal(2, f.TotalDelta);
            Assert.Equal("+2", f.ChangeText);
            Assert.Equal(3, f.Parts.Count(p => p.Kind == TraceKind.Reserve));
            Assert.True(f.Changed);
            Assert.False(f.HasIssues);
            Assert.Equal("3.1", row.Frame.Record.MeasuredCableM);
            Assert.True(f.Parts.First().RefersTo("ff"));
            Assert.True(f.Parts.First().RefersTo("B0"));
        }

        [Fact]
        public void AReserveOnlyChangeDoesNotPretendTheMeasuredLengthChanged()
        {
            var f = Calculate(Frame("5.1", "11.1"), owner: 5000);
            Assert.True(f.Changed);
            Assert.Equal(0, f.MeasuredDelta);
            Assert.Equal(2, f.TotalDelta);
        }

        [Fact]
        public void ExactThresholdIncludesDeltaAndSmallChangesRemainVisible()
        {
            var f = Calculate(Frame(), new TraceOptions(2000));
            Assert.True(f.Changed);
            var small = Calculate(Frame(), new TraceOptions(2001));
            Assert.True(small.SmallChange);
            Assert.False(small.Changed);
            Assert.Equal("+2", small.ChangeText);
            Assert.False(Calculate(Frame("5.1000001", "11.1")).Changed);
        }

        [Theory]
        [InlineData("NaN")]
        [InlineData("ABC")]
        [InlineData("-2")]
        [InlineData("Infinity")]
        [InlineData("1E400")]
        public void InvalidHistoryNeverBecomesAZeroBaseline(string value)
        {
            var f = Calculate(Frame(value, value));
            Assert.False(f.Comparable);
            Assert.False(f.Changed);
            Assert.True(f.HasIssues);
            Assert.Null(f.TotalDelta);
        }

        [Fact]
        public void NoLabelsOrDisabledStatisticsNeverShowMassDeletion()
        {
            var f = Calculate(Frame(), text: "软管 1000mm");
            Assert.Null(f.Measured);
            Assert.Null(f.Total);
            Assert.False(f.Changed);
            Assert.True(f.HasIssues);
            var disabled = Calculate(Frame(), cable: false);
            Assert.False(disabled.Comparable);
            Assert.Contains("关闭", disabled.Breakdown);
        }

        [Fact]
        public void MissingLedgerAllowsMeasuredComparisonOnly()
        {
            var f = Calculate(Frame(ledger: false));
            Assert.True(f.Changed);
            Assert.Null(f.Total);
            Assert.Null(f.TotalDelta);
            Assert.Equal(2, f.MeasuredDelta);
            Assert.True(f.HasIssues);
        }

        [Fact]
        public void ForeignRecordsAndCableInfoAreNotSources()
        {
            var row = Frame(warning: "复制框");
            var plan = TraceReservePlan.Read(row, "2500（设备内）", new List<DeviceReserveMarkerHit>
                { new DeviceReserveMarkerHit("21", "3000mm", 3000) }, true);
            Assert.Equal("21", plan.Marker);
            Assert.Null(plan.DeviceMm);
            var f = Calculate(row, info: "2500（设备内）");
            Assert.Null(f.PreviousMeasured);
            Assert.Null(f.Total);
            Assert.False(f.Changed);
        }

        [Fact]
        public void DeviceMarkerExplainsMeasuredChangeWithoutAddingCableOrHidingLedgerWarning()
        {
            var row = Frame("47.9", "54.3", device: "0", reference: "48");
            row.Matched.Next = "I-Line";
            var frame = Calculate(row, text: "46900mm",
                markers: new[] { new DeviceReserveMarkerHit("B72F4", "1000mm", 1000) });

            Assert.Equal(46.9, frame.Measured);
            Assert.Equal(-1, frame.MeasuredDelta);
            Assert.Equal(54.3, frame.Total);
            Assert.Equal(0, frame.TotalDelta);
            var reserve = Assert.Single(frame.Parts, p => p.Handle == "B72F4");
            Assert.Equal(TraceKind.Reserve, reserve.Kind);
            Assert.Equal(1000, reserve.Millimeters);
            Assert.Contains("1000mm", reserve.Note);
            Assert.Contains("不计入实测", reserve.Note);
            Assert.Contains("设备预留 1000 mm（图面标记）", frame.Breakdown);
            Assert.Contains(frame.Parts, p => p.Title == "领线偏差");
            Assert.DoesNotContain("图面标记", Calculate(Frame()).Breakdown);
        }

        [Fact]
        public void ReserveMarkerRemainsTraceableWithoutMeasuredCable()
        {
            var marker = new[] { new DeviceReserveMarkerHit("D3", "3000mm", 3000) };
            foreach (var f in new[] { Calculate(Frame(), text: "", markers: marker),
                Calculate(Frame(), cable: false, markers: marker) })
            {
                var value = Assert.Single(f.Parts, p => p.RefersTo("D3"));
                Assert.Equal(TraceKind.Reserve, value.Kind);
                Assert.Equal(3000d, value.Millimeters);
                Assert.Null(f.Measured);
                Assert.Null(f.Total);
                Assert.False(f.CableChanged);
            }
        }

        [Fact]
        public void OnlySoleEnabledMarkerSupersedesSavedDeviceReserve()
        {
            var row = Frame();
            var markers = new List<DeviceReserveMarkerHit> { new DeviceReserveMarkerHit("C", "3000mm", 3000) };
            var plan = TraceReservePlan.Read(row, "", markers, true);
            Assert.Equal("C", plan.Marker);
            Assert.Equal(3000, plan.DeviceMm);
            Assert.Equal("2000", row.Frame.Record.DeviceReserveMm);
            Assert.Equal(2000, TraceReservePlan.Read(row, "", markers, false).DeviceMm);
            markers.Add(new DeviceReserveMarkerHit("D", "4000mm", 4000));
            var ambiguous = TraceReservePlan.Read(row, "", markers, true);
            Assert.False(ambiguous.CanEstimate);
            Assert.Empty(ambiguous.Marker);
            Assert.Contains("多处", ambiguous.Warning);
        }

        [Fact]
        public void LegacyTextRecoveredButMissingAndInvalidReservesAreReported()
        {
            Assert.Equal(11.6, Calculate(Frame(device: ""), info: "2500（设备内）").Total);
            Assert.Null(Calculate(Frame(device: "")).Total);
            Assert.Null(Calculate(Frame(device: "NaN")).Total);
            Assert.True(Calculate(Frame(device: "0")).HasIssues);
            Assert.True(Calculate(Frame(reference: "17m")).HasIssues);
        }

        [Theory]
        [InlineData("", "", "缺少")]
        [InlineData("", "-500（设备内）", "图框电缆信息")]
        [InlineData("100001", "2500（设备内）", "图框记录")]
        [InlineData("NaN", "2500（设备内）", "图框记录")]
        public void UnusableReserveNamesTheSourceWithoutReplacingItWithZeroOrFallback(
            string device, string info, string expected)
        {
            var row = Frame(device: device);
            var f = Calculate(row, info: info);
            Assert.Equal(5.1, f.Measured);
            Assert.Null(f.Total);
            Assert.Null(f.TotalDelta);
            Assert.DoesNotContain(f.Parts, p => p.Kind == TraceKind.Reserve);
            Assert.Contains(expected, Assert.Single(f.Parts, p => p.Title == "设备预留待核对").Note);
            // D-043 的唯一有效标记优先，不能继续用旧记录的诊断压住本次估算。
            var marker = new DeviceReserveMarkerHit("D3", "1200mm", 1200);
            var replaced = Calculate(row, info: info, markers: new[] { marker });
            Assert.Equal(10.3, replaced.Total);
            Assert.DoesNotContain(replaced.Parts, p => p.Title == "设备预留待核对");
        }

        [Fact]
        public void SearchCombinesIssueFilterAndFullWidthWordsIncludingSourceHandles()
        {
            var result = new[] { Calculate(Frame()), Calculate(Frame(device: "0")),
                Calculate(Frame("", "")) };
            Assert.Same(result[1], Assert.Single(new TraceFilter(result, TraceMode.Issues, "ｓｐ８  ff").Frames));
            Assert.Same(result[2], Assert.Single(new TraceFilter(result, TraceMode.Unknown, "M-1").Frames));
            Assert.Equal(2, new TraceFilter(result, TraceMode.Changes, "").Frames.Count);
            Assert.Empty(new TraceFilter(result, TraceMode.All, "other").Frames);
        }

        [Fact]
        public void ReadFailureIsVisibleAndNeverAChange()
        {
            var f = TraceFrame.Failed(Frame(), new TraceOptions(), "失败说明");
            Assert.False(f.Changed);
            Assert.True(f.HasIssues);
            Assert.Equal(3.1, f.PreviousMeasured);
            Assert.Equal(9.1, f.PreviousTotal);
            Assert.Equal("2026-12-21T01:02:03Z", f.LastUpdated);
            Assert.Null(f.Measured);
            Assert.Null(f.Total);
            Assert.False(f.Comparable);
            Assert.Equal("失败说明", Assert.Single(f.Parts).Note);
            Assert.Equal("A1", f.Handle);
        }
    }
}
