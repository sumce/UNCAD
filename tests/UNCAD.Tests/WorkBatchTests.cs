using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Excel;
using UNCAD.Core.Work;
using Xunit;
using static UNCAD.Tests.WorkMachineTests;

namespace UNCAD.Tests
{
    public sealed class WorkBatchTests
    {
        private static IReadOnlyList<WorkMachine> Sample(bool scanComplete = true, bool ledger = true)
        {
            MachineRow Row(string m, string c, string p) => new MachineRow
                { MachineId = m, CircuitName = c, Fr = p };
            return WorkMachine.Create(new[] {
                Frame("A", "SP8", "P1", "M1"), Frame("B", "SP8", "P2", "M1"),
                Frame("C", "泵", "P3", "M2"), Frame("D", "泵", "P3", "M2"),
                Frame("E", "风机", "P4", "M2"),
                Frame("F", "照明", "P5", "M3"), Frame("FF", "照明", "P6", "M4")
            }, new[] { "A", "C", "F" }, ledger ? new[] {
                Row("M1", "SP8", "P1"), Row("M1", "SP8", "P2"),
                Row("M2", "泵", "P3"), Row("M2", "风机", "P4"),
                Row("M3", "照明", "P5"), Row("M4", "照明", "P6")
            } : Array.Empty<MachineRow>(), scanComplete);
        }

        [Fact]
        public void CurrentAndAllRangesNeverAddUnselectedMachinesOrDuplicateGroups()
        {
            var list = Sample();
            Assert.Equal(3, list.Count);
            var single = new WorkBatch(list, list[0], WorkRange.Current);
            Assert.Equal("A", Assert.Single(single.Handles));
            Assert.True(single.NeedsConfirmation);
            var group = new WorkBatch(list, list[0], WorkRange.AllChecked);
            Assert.Equal(2, group.CandidateCount);
            Assert.Equal(2, group.UnverifiedCount);
            Assert.Equal(new[] { "A", "C", "F" }, group.Handles);
            Assert.True(group.IsCurrent(list, list[0]));
            group.AddCandidates();
            Assert.False(group.IsCurrent(list, list[0]));
            Assert.False(single.IsCurrent(list, list[0]));
            var updated = new WorkBatch(list, list[2], WorkRange.AllChecked);
            Assert.Equal(new[] { "A", "B", "C", "E", "F" }, updated.Handles);
            Assert.Equal(1, updated.UnverifiedCount);
            Assert.Equal(3, updated.MachineCount);
            Assert.True(updated.NeedsConfirmation);
            updated.Restore();
            Assert.True(group.IsCurrent(list, list[0]));
            var replacement = Sample();
            Assert.False(group.IsCurrent(replacement, replacement[0]));
        }

        [Fact]
        public void OnlyVerifiedIsAnExplicitFilterAndDoesNotChangeCheckboxes()
        {
            var list = Sample();
            var filtered = new WorkBatch(list, list[0], WorkRange.VerifiedOnly);
            Assert.Equal("F", Assert.Single(filtered.Handles));
            Assert.True(filtered.NeedsConfirmation);
            Assert.Equal(2, filtered.IgnoredCount);
            Assert.Equal(0, filtered.UnverifiedCount);
            Assert.Contains("跳过", filtered.Review[0]);
            Assert.Contains("已核齐", filtered.Review[2]);
            Assert.Equal("C", Assert.Single(list[1].SelectedHandles));
            list[0].AddCandidates();
            Assert.False(filtered.IsCurrent(list, list[0]));
            var ready = new WorkBatch(list, list[0], WorkRange.VerifiedOnly);
            Assert.Equal(new[] { "A", "B", "F" }, ready.Handles);
            Assert.False(new WorkBatch(list, list[0], WorkRange.Current).NeedsConfirmation);
            list[0].Restore();
            list[2].Toggle("F");
            Assert.Empty(new WorkBatch(list, list[1], WorkRange.VerifiedOnly).Handles);
            var all = new WorkBatch(list, list[1], WorkRange.AllChecked);
            Assert.Equal(1, all.IgnoredCount);
            Assert.Contains("未勾选", all.Review[2]);
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public void IncompleteScanOrMissingWorkbookNeverLooksReady(bool complete, bool ledger)
        {
            var list = Sample(complete, ledger);
            var group = new WorkBatch(list, list[1], WorkRange.AllChecked);
            Assert.Equal(0, group.CandidateCount);
            Assert.Equal(3, group.UnverifiedCount);
            Assert.Empty(new WorkBatch(list, list[1], WorkRange.VerifiedOnly).Handles);
        }

        [Fact]
        public void CannotBroadenAnInvalidOrSingleMachineScope()
        {
            var list = Sample();
            var one = new WorkBatch(list.Take(1).ToList(), list[0], WorkRange.AllChecked);
            Assert.Equal(WorkRange.Current, one.Range);
            Assert.Throws<ArgumentException>(() => new WorkBatch(list, Sample()[0], WorkRange.AllChecked));
            Assert.Throws<ArgumentOutOfRangeException>(() => new WorkBatch(list, list[1], (WorkRange)999));
        }
    }
}
