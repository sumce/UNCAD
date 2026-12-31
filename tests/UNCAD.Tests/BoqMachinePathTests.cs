using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Submission;
using UNCAD.Core.Text;
using UNCAD.Features.Submit;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class BoqMachinePathTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(),
            "uncad-machines-" + Guid.NewGuid().ToString("N"));
        private string Template => Path.Combine(_root, "template.xlsx");
        private readonly MachineRow _pump = new MachineRow
            { MachineId = "M01", CircuitName = "Pump", Fr = "P1" };
        private readonly MachineRow _fan = new MachineRow
            { MachineId = "m　01", CircuitName = "Fan", Fr = "P2" };

        public BoqMachinePathTests()
        {
            Directory.CreateDirectory(_root);
            var wb = new XSSFWorkbook();
            try
            {
                var row = wb.CreateSheet("Sheet1").CreateRow(6);
                row.CreateCell(0).SetCellValue("1.1");
                row.CreateCell(5).SetCellValue(73d);
                row.CreateCell(9).SetCellValue("人工备注");
                using (var stream = File.Create(Template)) wb.Write(stream);
            }
            finally { wb.Close(); }
        }

        public void Dispose() => Directory.Delete(_root, true);

        private static SubmissionRecord Frame(MachineRow r, string amount)
            => new SubmissionRecord
            {
                MachineId = r.MachineId, DeviceName = r.CircuitName, Fr = r.Fr,
                CircuitKey = CircuitIdentityKey.Of(r),
                Materials = { new SubmissionMaterial { Code = "1.1", Quantity = amount } }
            };

        private string Write(bool partial, params SubmissionRecord[] frames)
        {
            var paths = AutomaticSubmissionService.TargetPaths(_root, frames.Select(f => f.MachineId));
            BoqDeviceLabels.Apply(frames, new[] { _pump, _fan }, partial,
                partial ? new HashSet<string>(IdentityTextNormalizer.Comparer) { "M 01" } : null);
            using (var batch = new FileBatchRollback(paths))
            {
                AutomaticSubmissionService.WriteMachineGroups(_root,
                    frames.GroupBy(f => f.MachineId, IdentityTextNormalizer.Comparer),
                    Template, false, batch, null);
                batch.Complete();
            }
            return Assert.Single(paths);
        }

        private static XSSFWorkbook Read(string path)
        {
            using (var stream = File.OpenRead(path)) return new XSSFWorkbook(stream);
        }

        private static void Check(string path, double total, params string[] machines)
        {
            XSSFWorkbook wb = Read(path);
            try
            {
                var row = wb.GetSheet("Sheet1").GetRow(6);
                Assert.Equal(total, row.GetCell(4).NumericCellValue);
                Assert.Equal(73d, row.GetCell(5).NumericCellValue);
                Assert.Equal("人工备注", row.GetCell(9).StringCellValue);
                var data = wb.GetSheet("DATA");
                Assert.Equal(machines.OrderBy(x => x), Enumerable.Range(1, data.LastRowNum)
                    .Select(i => data.GetRow(i)?.GetCell(1)?.StringCellValue)
                    .Where(id => id != null).OrderBy(x => x));
            }
            finally { wb.Close(); }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void OneTargetAcrossOrdersGenerationsAndForcedPartial(bool reverse)
        {
            var initial = new[] { Frame(_pump, "10"), Frame(_fan, "20") };
            if (reverse) Array.Reverse(initial);
            var path = Write(false, initial);
            Assert.Equal(Path.Combine(_root, "M01", "[BOQ]M01.xlsx"), path);
            Assert.Equal(path, Write(false, Frame(_fan, "21")));
            Check(path, 31, "M01", "m　01");
            Assert.Equal(path, Write(false, Frame(_fan, "21"), Frame(_pump, "11")));
            Assert.Equal(path, Write(false, Frame(_pump, "12")));
            Check(path, 33, "M01", "m　01");
            Assert.Equal(path, Write(true, Frame(_fan, "8")));
            Check(path, 8, "m　01");
            Assert.Equal(path, Write(false, Frame(_pump, "10"), Frame(_fan, "20")));
            Check(path, 30, "M01", "m　01");
            Assert.Single(Directory.GetDirectories(_root));
        }

        [Fact]
        public void SingleAliasReusedWithoutRenamingAndTwoFilesNeverReconciledByOrder()
        {
            string dir = Directory.CreateDirectory(Path.Combine(_root, "M 01")).FullName;
            string first = Write(false, Frame(_pump, "10"), Frame(_fan, "20"));
            string alias = Path.Combine(dir, "[BOQ]m 01.xlsx");
            File.Move(first, alias);
            Assert.Equal(alias, Write(false, Frame(_fan, "21")));
            Check(alias, 31, "M01", "m　01");
            byte[] before = File.ReadAllBytes(alias);
            File.Copy(Template, first);
            Assert.Throws<InvalidDataException>(() => Write(true, Frame(_fan, "99")));
            Assert.Equal(before, File.ReadAllBytes(alias));
            Assert.Equal(File.ReadAllBytes(Template), File.ReadAllBytes(first));
        }

        [Theory]
        [InlineData("")]
        [InlineData("X09")]
        [InlineData("Ｍ01")]
        public void ForeignOrMissingDataMachineStopsBeforeReplacement(string owner)
        {
            string path = Write(false, Frame(_pump, "10"), Frame(_fan, "20"));
            var wb = Read(path);
            try
            {
                wb.GetSheet("DATA").GetRow(2).GetCell(1).SetCellValue(owner);
                using (var stream = File.Create(path)) wb.Write(stream);
            }
            finally { wb.Close(); }
            var before = File.ReadAllBytes(path);
            Assert.Throws<InvalidDataException>(() => BoqWorkbookWriter.ValidateTargetForUpdate(path, null));
            Assert.Throws<InvalidDataException>(() => Write(true, Frame(_pump, "99")));
            Assert.Equal(before, File.ReadAllBytes(path));
        }

        [Fact]
        public void DataInFirstRowMustNotBeOverwrittenByHeader()
        {
            string path = Write(false, Frame(_pump, "10"), Frame(_fan, "20"));
            var wb = Read(path);
            try
            {
                wb.GetSheet("DATA").GetRow(0).GetCell(1).SetCellValue("X09");
                using (var stream = File.Create(path)) wb.Write(stream);
            }
            finally { wb.Close(); }
            var before = File.ReadAllBytes(path);
            Assert.Throws<InvalidDataException>(() => BoqWorkbookWriter.ValidateTargetForUpdate(path, null));
            Assert.Throws<InvalidDataException>(() => Write(false, Frame(_pump, "99")));
            Assert.Equal(before, File.ReadAllBytes(path));
        }

        [Fact]
        public void RejectAliasesAppearingAfterReviewOrDuringStaging()
        {
            var path = Write(false, Frame(_pump, "10"), Frame(_fan, "20"));
            var revision = BoqWorkbookWriter.CaptureRevision(path);
            var before = File.ReadAllBytes(path);
            var alias = Path.Combine(_root, "M01", "[BOQ]M 01.xlsx");
            var records = new[] { Frame(_pump, "11") };
            BoqDeviceLabels.Apply(records, new[] { _pump, _fan });
            Assert.Throws<InvalidDataException>(() => BoqWorkbookWriter.Write(path,
                Template, records, false, () => File.Copy(Template, alias)));
            Assert.Throws<InvalidDataException>(() => BoqWorkbookWriter.ValidateRevision(revision));
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Equal(File.ReadAllBytes(Template), File.ReadAllBytes(alias));
        }

        [Fact]
        public void WidthAloneCannotProveMachineOwnership()
        {
            Assert.Throws<InvalidDataException>(() =>
                AutomaticSubmissionService.TargetPaths(_root, new[] { "M01", "Ｍ01" }));
            Directory.CreateDirectory(Path.Combine(_root, "Ｍ01"));
            Assert.Throws<InvalidDataException>(() => OutputLayout.ComposeBoqPath(_root, "M01"));
            Assert.Throws<InvalidDataException>(() => BoqWorkbookWriter.BuildFileName("C ON"));
        }

        [Fact]
        public void PinnedLedgerRefusesUnknownAndFoldCollisionsButAllowsUnrelatedMachines()
        {
            string source = Path.Combine(_root, "source.xlsx");
            var store = new MachineWorkbookSnapshotStore(Path.Combine(_root, "machines.db"));
            var other = new MachineRow { MachineId = "X09", CircuitName = "M02", Fr = "Q" };
            var similar = new MachineRow { MachineId = "Ｍ01", CircuitName = "Fan", Fr = "P3" };
            store.RefreshRows(source, new[] { _pump, _fan, similar, other }, "one");
            var snapshot = FillWorkbookSnapshot.Load(source, store);
            Assert.Throws<InvalidDataException>(() => snapshot.CaptureRowsForMachines(new[] { "M 01" }));
            Assert.Throws<InvalidDataException>(() => snapshot.CaptureRowsForMachines(new[] { "Ｍ01" }));
            Assert.Throws<InvalidDataException>(() => snapshot.CaptureRowsForMachines(new[] { "M02" }));
            Assert.Equal("X09", Assert.Single(snapshot.CaptureRowsForMachines(new[] { "x 09" })).MachineId);
            store.RefreshRows(source, new[] { _pump, _fan, other }, "two");
            Assert.Equal(2, FillWorkbookSnapshot.Load(source, store)
                .CaptureRowsForMachines(new[] { "m 01", "M01" }).Count);
        }
    }
}
