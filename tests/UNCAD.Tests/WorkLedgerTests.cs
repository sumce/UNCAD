using System;
using System.IO;
using UNCAD.Core.Excel;
using UNCAD.Core.Work;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class WorkLedgerTests
    {
        [Fact]
        public void OnlyReadsLocalRowsAndRejectsNewSwitchedOrReplacedSnapshot()
        {
            var root = Path.Combine(Path.GetTempPath(), "uncad_work_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var store = new MachineWorkbookSnapshotStore(Path.Combine(root, "test.db"));
                const string source = "https://example.invalid/snapshot.xlsx";
                WorkLedger Read(string path) => new WorkLedger(path, new[] { "M-1" }, store);
                var none = Read("");
                var missing = Read(source);
                Assert.Empty(none.Rows);
                Assert.True(none.IsCurrent(""));
                Assert.False(none.SameAs(missing));
                Assert.True(missing.IsCurrent(source));
                Assert.False(missing.HasSnapshot);
                Assert.Empty(Directory.GetFiles(root));
                store.RefreshRows(source, new[]
                {
                    new MachineRow { MachineId = "M- 1", CircuitName = "Fan", Fr = "P1" },
                    new MachineRow { MachineId = "M-2", CircuitName = "Fan", Fr = "P2" }
                });
                Assert.False(missing.IsCurrent(source));
                var first = Read(source);
                Assert.Equal("P1", Assert.Single(first.Rows).Fr);
                Assert.True(first.SameAs(Read(source)));
                Assert.False(first.IsCurrent("other.xlsx"));
                Assert.False(first.IsCurrent(""));
                store.RefreshRows(source, new[]
                {
                    new MachineRow { MachineId = "M-1", CircuitName = "Fan", Fr = "P3" }
                });
                Assert.False(first.SameAs(Read(source)));
                Assert.False(first.IsCurrent(source));
                Assert.Equal("P3", Assert.Single(Read(source).Rows).Fr);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
