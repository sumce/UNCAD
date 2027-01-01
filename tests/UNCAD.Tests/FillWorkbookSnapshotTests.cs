using System;
using System.IO;
using System.Linq;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Excel;
using Xunit;

namespace UNCAD.Tests
{
    public class FillWorkbookSnapshotTests
    {
        [Fact]
        public void CachedRows_KeepReferenceLengthAndRejectMixedGeneration()
        {
            string root = TempDirectory("snapshot_generation");
            string source = Path.Combine(root, "machine.xlsx");
            var store = new MachineWorkbookSnapshotStore(Path.Combine(root, "machine.db"));
            try
            {
                store.RefreshRows(source, new[]
                {
                    new MachineRow { MachineId = "M1", CircuitName = "C1", CableLength = "32.5m" },
                    new MachineRow { MachineId = "M2", CircuitName = "C2", CableLength = "20" }
                }, "v1");
                FillWorkbookSnapshot old = FillWorkbookSnapshot.Load(source, store);
                MachineRow first = Assert.Single(old.FindRows("M1"));
                Assert.Equal("32.5m", first.CableLength);
                Assert.Equal(0, first.SourceRow);
                first.CableLength = "mutated";
                Assert.Equal("32.5m", Assert.Single(old.FindRows("M 1")).CableLength);
                store.RefreshRows(source, new[]
                {
                    new MachineRow { MachineId = "M1", CircuitName = "C1", CableLength = "40" },
                    new MachineRow { MachineId = "M2", CircuitName = "C2", CableLength = "50" }
                }, "v2");
                Assert.Equal("32.5m", Assert.Single(old.FindRows("M1")).CableLength);
                Assert.Throws<MachineWorkbookSnapshotChangedException>(() => old.FindRows("M2"));
                Assert.Throws<MachineWorkbookSnapshotChangedException>(() => old.ValidateCurrent());
                Assert.Throws<MachineWorkbookSnapshotChangedException>(() =>
                    old.CaptureRowsForMachines(new[] { "M1" }));
                FillWorkbookSnapshot current = FillWorkbookSnapshot.Load(source, store);
                Assert.Equal(1, Assert.Single(current.FindRows("M2")).SourceRow);
                Assert.Equal(new[] { "40", "50" }, current.CaptureRowsForMachines(
                    new[] { "M1", "M2" }).Select(row => row.CableLength));
            }
            finally { DeleteDirectory(root); }
        }

        [Fact]
        public void Load_UsesExplicitRefreshAndIgnoresLaterSourceChanges()
        {
            string root = TempDirectory("snapshot_manual");
            string machinePath = Path.Combine(root, "machine.xlsx");
            var store = new MachineWorkbookSnapshotStore(Path.Combine(root, "machine.db"));
            try
            {
                WriteMachine(machinePath, "设备A");
                store.RefreshFromFile(machinePath, machinePath);

                FillWorkbookSnapshot first = FillWorkbookSnapshot.Load(machinePath, store);
                Assert.True(first.MachineCacheHit);
                Assert.Equal("设备A", Assert.Single(first.FindRows("cache01")).CircuitName);
                Assert.True(first.CatalogItemCount > 0);
                Assert.Contains(first.ListItems,
                    item => item.Code == "3.3" && item.Alias1 == "32mm");

                // 修改本地源文件不会绕过显式刷新策略。
                WriteMachine(machinePath, "设备B");
                FillWorkbookSnapshot unchanged = FillWorkbookSnapshot.Load(machinePath, store);
                Assert.Equal("设备A", Assert.Single(unchanged.FindRows("CACHE01")).CircuitName);

                // 再次显式刷新后才切换到新内容。
                store.RefreshFromFile(machinePath, machinePath);
                FillWorkbookSnapshot refreshed = FillWorkbookSnapshot.Load(machinePath, store);
                Assert.Equal("设备B", Assert.Single(refreshed.FindRows("CACHE01")).CircuitName);
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void Load_DoesNotNeedTheSourceFileAfterRefresh()
        {
            string root = TempDirectory("snapshot_source_removed");
            string machinePath = Path.Combine(root, "machine.xlsx");
            var store = new MachineWorkbookSnapshotStore(Path.Combine(root, "machine.db"));
            try
            {
                WriteMachine(machinePath, "设备A");
                store.RefreshFromFile(machinePath, machinePath);
                File.Delete(machinePath);

                FillWorkbookSnapshot snapshot = FillWorkbookSnapshot.Load(machinePath, store);
                Assert.Equal("设备A", Assert.Single(snapshot.FindRows("CACHE01")).CircuitName);
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void Load_RequiresAnExplicitRefresh()
        {
            string root = TempDirectory("snapshot_requires_refresh");
            string machinePath = Path.Combine(root, "machine.xlsx");
            var store = new MachineWorkbookSnapshotStore(Path.Combine(root, "machine.db"));
            try
            {
                WriteMachine(machinePath, "设备A");
                InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
                    FillWorkbookSnapshot.Load(machinePath, store));
                Assert.Contains("刷新", error.Message);
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void Load_EmbeddedCatalogIsDefensivelyClonedPerSnapshot()
        {
            string root = TempDirectory("snapshot_catalog_clone");
            string machinePath = Path.Combine(root, "machine.xlsx");
            var store = new MachineWorkbookSnapshotStore(Path.Combine(root, "machine.db"));
            try
            {
                WriteMachine(machinePath, "设备A");
                store.RefreshFromFile(machinePath, machinePath);
                FillWorkbookSnapshot first = FillWorkbookSnapshot.Load(machinePath, store);
                string original = first.ListItems[0].Code;
                first.ListItems[0].Code = "被篡改";

                FillWorkbookSnapshot second = FillWorkbookSnapshot.Load(machinePath, store);
                Assert.Equal(original, second.ListItems[0].Code);
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void RefreshLockedSourceKeepsTheLastValidSnapshot()
        {
            string root = TempDirectory("snapshot_locked");
            string machinePath = Path.Combine(root, "machine.xlsx");
            var store = new MachineWorkbookSnapshotStore(Path.Combine(root, "machine.db"));
            try
            {
                WriteMachine(machinePath, "设备A");
                store.RefreshFromFile(machinePath, machinePath);
                using (var hold = new FileStream(machinePath, FileMode.Open,
                    FileAccess.ReadWrite, FileShare.None))
                {
                    Assert.Throws<IOException>(() =>
                        store.RefreshFromFile(machinePath, machinePath));
                }

                FillWorkbookSnapshot after = FillWorkbookSnapshot.Load(machinePath, store);
                Assert.Equal("设备A", Assert.Single(after.FindRows("CACHE01")).CircuitName);
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void SparseSheet_UsesPhysicalLocationsThroughSqliteCacheAndMissingFrameReview()
        {
            string root = TempDirectory("physical");
            try
            {
                string source = Path.Combine(root, "source.xlsx");
                string database = Path.Combine(root, "machine.db");
                var file = new XSSFWorkbook();
                file.CreateSheet("说明");
                var sheet = file.CreateSheet("东区 台账");
                string[] names = { "U_区域", "U_机台ID", "回路名称", "U_电缆型号", "U_上游编号",
                    "U_配电信息", "U_上游类型", "U_设备楼层", "U_设备轴位", "U_上游轴位", "U_上游楼层" };
                var header = sheet.CreateRow(2);
                for (int i = 0; i < names.Length; ++i) header.CreateCell(i).SetCellValue(names[i]);
                sheet.CreateRow(3).CreateCell(2).SetCellValue("无机台号");
                sheet.CreateRow(5);
                foreach (int number in new[] { 5, 8 })
                {
                    var row = sheet.CreateRow(number - 1);
                    row.CreateCell(1).SetCellValue("M-1");
                    row.CreateCell(2).SetCellValue("C" + number);
                    row.CreateCell(4).SetCellValue("P");
                }
                using (var stream = File.Create(source)) file.Write(stream);
                file.Close();
                var info = new MachineWorkbookSnapshotStore(database).RefreshFromFile(source, source);
                Assert.Equal(new[] { 4 }, info.MissingMachineIdRowNumbers);
                var loaded = FillWorkbookSnapshot.Load(source, new MachineWorkbookSnapshotStore(database));
                var rows = loaded.FindRows("M-1");
                Assert.Equal(new[] { 0, 1 }, rows.Select(r => r.SourceRow));
                Assert.Equal(new[] { 5, 8 }, rows.Select(r => r.ExcelRow));
                rows[0].SheetName = "被修改";
                rows = loaded.CaptureRowsForMachines(new[] { "M-1" });
                Assert.All(rows, row => Assert.Equal("东区 台账", row.SheetName));
                var plan = Assert.Single(Core.Work.WorkMachine.Create(
                    new[] { WorkMachineTests.Frame("A", "C5", "P") }, new[] { "A" }, rows));
                Assert.Contains("工作表“东区 台账”台账第 5 行", plan.Rows.Single(r => r.HasFrame).Detail);
                Assert.Contains("工作表“东区 台账”台账第 8 行", plan.Rows.Single(r => !r.HasFrame).Detail);
            }
            finally { DeleteDirectory(root); }
        }

        private static string TempDirectory(string name)
        {
            string path = Path.Combine(Path.GetTempPath(), "uncad_" + name + "_"
                + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        private static void DeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch { }
        }

        private static void WriteMachine(string path, string circuitName)
        {
            var wb = new XSSFWorkbook();
            var sheet = wb.CreateSheet("机台数据");
            string[] headers = { "U_区域", "U_机台ID", "回路名称", "U_电缆型号", "U_上游编号",
                "U_配电信息", "U_序号", "U_软管直径", "U_上游类型", "U_设备楼层",
                "U_设备轴位", "U_上游轴位", "U_上游楼层", "U_厂务开关" };
            string[] values = { "LAB", "CACHE01", circuitName, "ZB-YJVR-3*2.5",
                "3U-UPS28D1-PP-03", "U220 1P3W 1P20A", "236", "20",
                "插座盘", "2F", "2/T", "化学实验室", "1F", "1P20A" };
            var header = sheet.CreateRow(0);
            var row = sheet.CreateRow(1);
            for (int column = 0; column < headers.Length; column++)
            {
                header.CreateCell(column).SetCellValue(headers[column]);
                row.CreateCell(column).SetCellValue(values[column]);
            }
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
                wb.Write(stream);
            wb.Close();
        }
    }
}
