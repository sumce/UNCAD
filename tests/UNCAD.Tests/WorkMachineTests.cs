using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.Work;
using Xunit;

namespace UNCAD.Tests
{
    public class WorkMachineTests
    {
        private static MachineRow Row(string name, string upstream, int row = 1, string machine = "M-1") =>
            new MachineRow { MachineId = machine, CircuitName = name, Fr = upstream, SheetName = "电气表", ExcelRow = row };

        internal static WorkFrame Frame(string handle, string name, string upstream, string machine = "M-1",
            bool keyed = true, string warning = "", FrameInfoJsonRecord record = null) =>
            new WorkFrame(new XLayoutFrameItem(machine, name, new FrameRectangle(handle, 0, 0, 100, 50),
                handle, upstream, keyed ? CircuitIdentityKey.Of(machine, name, upstream) : ""), warning, record);

        private static WorkMachine Plan(WorkFrame[] frames, params MachineRow[] rows) =>
            Assert.Single(WorkMachine.Create(frames, new[] { "A" }, rows));

        [Fact]
        public void OneSelectionLocatesOmittedFrameAndRestoresWithoutChangingInput()
        {
            WorkFrame[] frames = { Frame("A", "SP8", "PP-08"), Frame("B", "SP8", "PP-09(26/N)"),
                Frame("C", "SP8", "PP-09", "M-2") };
            var machine = Plan(frames, Row("SP8", "PP-08"), Row("SP8", "PP-09", 118));
            Assert.Equal(2, machine.FrameCount);
            Assert.Equal(1, machine.CoveredCount);
            Assert.Equal(0, machine.MissingCount);
            Assert.Equal(1, machine.CandidateCount);
            var add = Assert.Single(machine.Rows, r => r.State == WorkState.Candidate);
            Assert.Equal("B", add.Handle);
            Assert.Contains("工作表“电气表”台账第 118 行", add.Detail);
            machine.AddCandidates();
            machine.AddCandidates();
            Assert.Equal(0, machine.CandidateCount);
            Assert.Equal(2, machine.CoveredCount);
            Assert.Equal(new[] { "A", "B" }, machine.SelectedHandles);
            Assert.True(machine.Changed);
            machine.Restore();
            Assert.Equal(new[] { "A" }, machine.SelectedHandles);
            Assert.False(machine.Changed);
        }

        [Fact]
        public void BothCopiesNeedReviewRegardlessOfOrderAndUnaffectedCircuitCanBeAdded()
        {
            WorkFrame[] frames = { Frame("A", "A", "X"), Frame("B", "Pump", "P"),
                Frame("C", "Pump", "P"), Frame("D", "Light", "Y") };
            foreach (var order in new[] { frames, frames.Reverse().ToArray() })
            {
                var m = Plan(order, Row("A", "X"), Row("Pump", "P"), Row("Light", "Y"));
                Assert.Equal(2, m.Rows.Count(r => r.State == WorkState.Duplicate));
                m.AddCandidates();
                Assert.Equal(new[] { "A", "D" }, m.SelectedHandles.OrderBy(h => h));
                m.Toggle("c");
                Assert.Equal(3, m.CoveredCount);
                Assert.Equal(2, m.ReviewCount);
            }
        }

        [Fact]
        public void PhysicalUpstreamWithoutUsableKeyCannotResolveNamesakeOrProveMissing()
        {
            var m = Plan(new[] { Frame("A", "SP8", "P1"), Frame("B", "SP8", "P2", keyed:false) },
                Row("SP8", "P1"), Row("SP8", "P2"));
            Assert.Equal(0, m.CandidateCount);
            Assert.Equal(0, m.MissingCount);
            Assert.Equal("P1、P2", Assert.Single(m.Rows, r=>r.State == WorkState.Pending).Ledger);
            m.Toggle("B");
            Assert.Equal(1, m.CoveredCount);
            Assert.Equal(2, m.SelectedCount);
        }

        [Fact]
        public void DifferentiateKnownMissingFromAmbiguousCountAndSkipEmptySelection()
        {
            var m = Plan(new[] { Frame("A", "SP8", "", keyed:false) },
                Row("SP8", "P1"), Row("SP8", "P2"), Row("Pump", "P3"));
            Assert.Equal(2, m.MissingCount);
            Assert.Contains("同名组还缺 1 张", Assert.Single(m.Rows, r => r.NeedsReview).Detail);
            var missing = Assert.Single(m.Rows, r => !r.HasFrame);
            Assert.Equal("Pump", missing.Circuit);
            m.Toggle("");
            m.Toggle("fake");
            Assert.Single(m.SelectedHandles);
            m.Toggle("A");
            Assert.Empty(m.SelectedHandles);
            Assert.Equal(0, m.CoveredCount);
        }

        [Fact]
        public void ConflictIsCoveredWhenSelectedButNeverAddedAutomatically()
        {
            var m = Plan(new[] { Frame("A", "A", "X"), Frame("B", "Fan", "OLD") },
                Row("A", "X"), Row("Fan", "NEW"));
            var conflict = Assert.Single(m.Rows, r => r.State == WorkState.Conflict);
            Assert.Equal("OLD", conflict.Upstream);
            Assert.Equal("NEW", conflict.Ledger);
            m.AddCandidates();
            Assert.Single(m.SelectedHandles);
            m.Toggle("B");
            Assert.Equal(2, m.CoveredCount);
            Assert.Equal(1, m.ReviewCount);
        }

        [Fact]
        public void NoLedgerUnverifiedDuplicateLedgerRowsAndUnreadableScansAreNotSafeToSuggest()
        {
            var frames = new[] { Frame("A", "A", "X"), Frame("B", "B", "Y") };
            var noLedger = Plan(frames);
            Assert.False(noLedger.HasBaseline);
            Assert.All(noLedger.Rows, row => Assert.Equal(WorkState.Unverified, row.State));
            Assert.Equal(0, noLedger.CandidateCount);
            var duplicate = Plan(frames, Row("A", "X"), Row("B", "Y"), Row("B", "Y", 2));
            Assert.Equal(0, duplicate.CandidateCount);
            Assert.Contains(duplicate.Rows, r => r.Handle == "B" && r.State == WorkState.Review);
            var partial = Assert.Single(WorkMachine.Create(frames, new[] { "A" },
                new[] { Row("A", "X"), Row("B", "Y"), Row("C", "Z") }, false));
            Assert.Equal(0, partial.CandidateCount);
            Assert.Equal("未核实", Assert.Single(partial.Rows, r => !r.HasFrame).Status);
        }

        [Fact]
        public void MachineSwitchKeepsIndependentSelectionsAndNormalizesIdentity()
        {
            var frames = new[] { Frame("A", "A", "X"), Frame("B", "B", "Y","m- 1"),
                Frame("C", "A", "X", "M-2"), Frame("D", "B", "Y", "M-2") };
            var rows = new[] { Row("A", "X"), Row("B", "Y"), Row("A","X",3,"M-2"), Row("B","Y",4,"M-2") };
            var machines = WorkMachine.Create(frames, new[] { "a","c" }, rows);
            Assert.Equal(2, machines.Count);
            machines[1].AddCandidates();
            Assert.Equal(new[] { "C", "D" }, machines[1].SelectedHandles);
            Assert.Single(machines[0].SelectedHandles);
            Assert.Equal(1, machines[0].CandidateCount);
        }

        [Fact]
        public void RefreshRetainsPicksOnlyForUnchangedFrameIdentities()
        {
            var a = Frame("A", "Pump", "P-1");
            var b = Frame("B", "Pump", "P-2");
            var ledger = new[] { Row("Pump", "P-1"), Row("Pump", "P-2", 2) };
            var before = Plan(new[] { a, b }, ledger);
            before.AddCandidates();
            Assert.True(before.ReadyForReview);
            var same = Plan(new[] { b, a }, ledger);
            Assert.True(same.KeepSelection(before));
            Assert.Equal(2, same.SelectedCount);
            foreach (var changed in new[] { Frame("B", "Pump", "P-4"), Frame("B", "Other", "P-2"),
                Frame("F", "Pump", "P-2"), Frame("B", "Pump", "P-2", warning: "源框信息不一致"),
                Frame("B", "Pump", "P-2", keyed: false) })
            {
                var after = Plan(new[] { a, changed }, ledger);
                Assert.False(after.KeepSelection(before));
                Assert.Equal("A", Assert.Single(after.SelectedHandles));
                Assert.False(after.ReadyForReview);
            }
            Assert.False(Assert.Single(WorkMachine.Create(new[] { a, b }, new[] { "A" }, ledger,
                scanComplete: false)).KeepSelection(before));
            Assert.False(Plan(new[] { a }, ledger).KeepSelection(before));
            Assert.False(Plan(new[] { a, b, Frame("C", "Pump", "P-2") }, ledger).KeepSelection(before));
            Assert.False(Assert.Single(WorkMachine.Create(new[] { a, b }, new[] { "B" }, ledger))
                .KeepSelection(before));
        }

        [Fact]
        public void UnrelatedMetadataExcludedAndNeverInfersUnstoredCableValues()
        {
            var saved = new FrameInfoJsonRecord { TotalCableM = "20.2", MeasuredCableM = "15.7", PanelReserveMm = "1000" };
            var m = Plan(new[] { Frame("A", "L", "X", record:saved),
                Frame("B", "F", "Y", warning:"身份分歧",record:saved), Frame("C","extra","Z") },
                Row("L","X"), Row("F","Y"));
            Assert.Contains("15.7 m", m.Rows[0].RecordText);
            Assert.Contains("1000 mm", m.Rows[0].RecordText);
            Assert.DoesNotContain("设备预留", m.Rows[0].RecordText);
            Assert.Empty(m.Rows[1].RecordText);
            Assert.Equal(WorkState.Extra,m.Rows[2].State);
            Assert.Equal(0,m.CandidateCount);
        }
    }
}
