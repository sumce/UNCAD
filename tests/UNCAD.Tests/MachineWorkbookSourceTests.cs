using System;
using System.IO;
using System.Threading.Tasks;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Excel;
using UNCAD.Core.Work;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// 机台数据源刷新契约（D-041）：本地/UNC 文件与 HTTP/HTTPS 网络地址都支持。
    /// 网络下载只在显式刷新时进行（GET、零上传）；下载失败且无历史快照时给明确
    /// 中文错误，有历史快照时回退旧快照（UsedCachedFallback）。
    /// </summary>
    public sealed class MachineWorkbookSourceTests
    {
        [Fact]
        public void Refresh_LocalWorkbookReplacesSnapshot()
        {
            string root = TempDirectory("source_local");
            try
            {
                string workbookPath = Path.Combine(root, "machines.xlsx");
                File.WriteAllBytes(workbookPath, WorkbookBytes());
                var store = new MachineWorkbookSnapshotStore(Path.Combine(root, "machine.db"));

                MachineWorkbookSourceResult result = MachineWorkbookSource.Refresh(
                    workbookPath, store);

                Assert.True(result.Updated);
                Assert.False(result.UsedCachedFallback);
                Assert.Equal(Path.GetFullPath(workbookPath), result.LocalPath);
                Assert.NotNull(result.Snapshot);
                Assert.Equal(1, result.Snapshot.RowCount);
                Assert.Equal("设备A", Assert.Single(
                    store.FindRows(workbookPath, "NET01")).CircuitName);
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void Refresh_LocalWorkbookReportsUnfilledUnifiedMachineIdRows()
        {
            string root = TempDirectory("source_missing_identity");
            try
            {
                string workbookPath = Path.Combine(root, "machines.xlsx");
                File.WriteAllBytes(workbookPath,
                    WorkbookBytes(includeUnboundCircuit: true));
                var store = new MachineWorkbookSnapshotStore(
                    Path.Combine(root, "machine.db"));

                MachineWorkbookSourceResult result = MachineWorkbookSource.Refresh(
                    workbookPath, store);

                Assert.Equal(1, result.Snapshot.RowCount);
                Assert.Equal(1, result.Snapshot.MissingMachineIdRowCount);
                Assert.Equal(new[] { 3 }, result.Snapshot.MissingMachineIdRowNumbers);
                Assert.Contains("U_机台ID 为空", result.Snapshot.MissingMachineIdWarning);
                Assert.Contains("Excel 行 3", result.Snapshot.MissingMachineIdWarning);
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void Refresh_LocalWorkbookMissing_ReportsChinesePath()
        {
            string missing = Path.Combine(Path.GetTempPath(),
                "uncad-missing-" + Guid.NewGuid().ToString("N") + ".xlsx");
            var store = new MachineWorkbookSnapshotStore(Path.Combine(Path.GetTempPath(),
                "uncad-missing-" + Guid.NewGuid().ToString("N") + ".db"));
            try
            {
                FileNotFoundException error = Assert.Throws<FileNotFoundException>(() =>
                    MachineWorkbookSource.Refresh(missing, store));
                Assert.Contains("机台数据 Excel 不存在", error.Message);
                Assert.Equal(missing, error.FileName);
            }
            finally
            {
                try { if (File.Exists(store.DatabasePath)) File.Delete(store.DatabasePath); }
                catch { }
            }
        }

        [Fact]
        public void Refresh_RemoteUnreachableWithoutSnapshot_ThrowsChineseError()
        {
            // 端口 1 在本机几乎必然立即连接拒绝：快速失败，不依赖外网可达性。
            string url = "http://127.0.0.1:1/machines.xlsx";
            Assert.True(MachineWorkbookSource.IsRemote(url));
            string root = TempDirectory("source_remote_dead");
            try
            {
                var store = new MachineWorkbookSnapshotStore(
                    Path.Combine(root, "machine.db"));

                IOException error = Assert.Throws<IOException>(() =>
                    MachineWorkbookSource.Refresh(url, store,
                        Path.Combine(root, "cache")));

                Assert.Contains("无法下载网络机台 Excel", error.Message);
                Assert.Contains("SQLite 快照", error.Message);
                Assert.False(store.TryGetSnapshot(url, out _), "下载失败不得写入快照");
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void Refresh_RemoteUnreachableWithPreviousSnapshot_FallsBack()
        {
            string url = "http://127.0.0.1:1/machines.xlsx";
            string root = TempDirectory("source_remote_fallback");
            try
            {
                string workbookPath = Path.Combine(root, "machines.xlsx");
                File.WriteAllBytes(workbookPath, WorkbookBytes());
                var store = new MachineWorkbookSnapshotStore(
                    Path.Combine(root, "machine.db"));
                // 用同一 URL 键先写入一份成功快照，模拟"上一次刷新成功"。
                store.RefreshFromFile(url, workbookPath);

                MachineWorkbookSourceResult result = MachineWorkbookSource.Refresh(
                    url, store, Path.Combine(root, "cache"));

                Assert.True(result.UsedCachedFallback);
                Assert.False(result.Updated);
                Assert.NotNull(result.Snapshot);
                Assert.Equal(1, result.Snapshot.RowCount);
                Assert.False(string.IsNullOrWhiteSpace(result.Warning),
                    "回退时必须带上失败原因");
                // 旧快照仍在：命令可继续使用。
                Assert.True(store.TryGetSnapshot(url, out MachineWorkbookSnapshotInfo kept));
                Assert.Equal(1, kept.RowCount);
            }
            finally
            {
                DeleteDirectory(root);
            }
        }

        [Fact]
        public void IsRemote_OnlyMatchesHttpAndHttps()
        {
            Assert.True(MachineWorkbookSource.IsRemote("https://example.test/a.xlsx"));
            Assert.True(MachineWorkbookSource.IsRemote("HTTP://example.test/a.xlsx"));
            Assert.False(MachineWorkbookSource.IsRemote(@"C:\data\machines.xlsx"));
            Assert.False(MachineWorkbookSource.IsRemote(@"\\server\share\machines.xlsx"));
            Assert.False(MachineWorkbookSource.IsRemote(""));
            Assert.False(MachineWorkbookSource.IsRemote(null));
        }

        [Fact]
        public void ValidateWorkbook_AcceptsValidSchemaWithoutDataRows()
        {
            string path = Path.Combine(Path.GetTempPath(), "uncad_empty_"
                + Guid.NewGuid().ToString("N") + ".xlsx");
            File.WriteAllBytes(path, WorkbookBytes(false));
            try { MachineWorkbookSource.ValidateWorkbook(path); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public async Task HeaderOnlyAndFilteredImports_LeaveLastGoodRowsButInvalidateReviewsAcrossStores()
        {
            string root = TempDirectory("source_empty");
            try
            {
                string path = Path.Combine(root, "machines.xlsx");
                string db = Path.Combine(root, "machine.db");
                var store = new MachineWorkbookSnapshotStore(db);
                var other = new MachineWorkbookSnapshotStore(db);
                MachineDataRefreshCoordinator Coordinator() => new MachineDataRefreshCoordinator(
                    name => MachineWorkbookSource.Refresh(name, store), run => run(),
                    name => other.TryGetSnapshot(name, out var info) ? info : null);
                var refresh = Coordinator();
                File.WriteAllBytes(path, WorkbookBytes(false));
                Assert.Empty(ExcelMachineReader.ReadRows(path));
                refresh.TryStartManualRefresh(path, out var firstTask);
                var first = await firstTask;
                Assert.False(first.Updated);
                Assert.False(other.HasSnapshot(path));

                byte[] valid = WorkbookBytes();
                File.WriteAllBytes(path, valid);
                refresh.TryStartManualRefresh(path, out var seedTask);
                var seed = await seedTask;
                var before = seed.Snapshot;
                Assert.True(seed.Updated);
                var work = new WorkLedger(path, new[] { "NET01" }, other);
                File.WriteAllBytes(path, WorkbookBytes(false));
                refresh.TryStartManualRefresh(path, out var rejectedTask);
                var rejected = await rejectedTask;
                Assert.True(rejected.HasWarning);
                Assert.False(rejected.Updated);
                Assert.Contains("旧快照", rejected.Summary);
                Assert.False(work.IsCurrent(path));
                Assert.Empty(new WorkLedger(path, new[] { "NET01" }, other).Rows);
                _ = Coordinator().ReadStatus(path, out var after, out var persisted);
                Assert.True(persisted.HasWarning);
                Assert.False(persisted.Updated);
                Assert.True(after.EmptyRefreshRejected);
                var ids = new[] { "NET01" };
                Assert.Throws<MachineWorkbookSnapshotChangedException>(
                    () => other.ReadRowsForMachines(path, ids, before));
                Assert.Throws<InvalidDataException>(() => other.ReadRowsForMachines(path, ids, after));
                Assert.Single(other.ReadRowsForMachines(path, ids));
                Assert.Equal(before.WorkbookHash, after.WorkbookHash);
                Assert.Equal(before.RefreshedUtc, after.RefreshedUtc);
                Assert.Equal("设备A", Assert.Single(other.ReadAllRows(path)).CircuitName);

                File.WriteAllBytes(path, WorkbookBytes(false, true));
                refresh.TryStartManualRefresh(path, out var blankIdTask);
                var blankId = await blankIdTask;
                Assert.Contains("Excel 行 3", blankId.Summary);
                Assert.False(after.IsSameSnapshot(blankId.Snapshot));
                Assert.Equal(before.WorkbookHash, blankId.Snapshot.WorkbookHash);
                File.WriteAllBytes(path, valid);
                var recovered = MachineWorkbookSource.Refresh(path, other);
                Assert.True(recovered.Updated);
                Assert.False(recovered.Snapshot.EmptyRefreshRejected);
                Assert.Single(other.ReadRowsForMachines(path, ids, recovered.Snapshot));
                Assert.Throws<MachineWorkbookSnapshotChangedException>(
                    () => other.ReadRowsForMachines(path, ids, before));
                Assert.False(work.IsCurrent(path));
                _ = refresh.ReadStatus(path, out _, out var superseded);
                Assert.Null(superseded);
                store.Remove(path);
                Assert.False(other.HasSnapshot(path));
            }
            finally { DeleteDirectory(root); }
        }

        [Theory]
        [InlineData("BEGIN IMMEDIATE")]
        [InlineData("BEGIN")]
        public void EmptyRefresh_WhenSqliteCannotCommit_RevokesOnlyThisSource(string begin)
        {
            string root = TempDirectory("empty_locked");
            try
            {
                string db = Path.Combine(root, "machine.db");
                string path = Path.Combine(root, "one.xlsx");
                string other = Path.Combine(root, "two.xlsx");
                var reader = new MachineWorkbookSnapshotStore(db);
                var writer = new MachineWorkbookSnapshotStore(db);
                var rows = new[] { new MachineRow { MachineId = "M1", CircuitName = "C1" } };
                var seed = reader.RefreshRows(path, rows, "same");
                var unaffected = writer.RefreshRows(other, rows);
                var plan = FillWorkbookSnapshot.Load(path, reader);
                Assert.Single(plan.FindRows("M1"));
                using (var blocker = new WindowsSqliteConnection(db))
                {
                    blocker.Execute(begin);
                    blocker.Execute("SELECT COUNT(*) FROM machine_rows");
                    var ex = Assert.Throws<InvalidDataException>(() =>
                        writer.RefreshRows(path, Array.Empty<MachineRow>()));
                    Assert.Contains("主库隔离失败", ex.Message);
                    Assert.NotNull(ex.InnerException);
                    blocker.Execute("ROLLBACK");
                }

                var cold = new MachineWorkbookSnapshotStore(db);
                Assert.True(cold.TryGetSnapshot(path, out var isolated));
                Assert.True(isolated.EmptyRefreshRejected);
                Assert.False(plan.MatchesReview(isolated));
                Assert.Equal(seed.RefreshedUtc, isolated.RefreshedUtc);
                Assert.Equal(seed.WorkbookHash, isolated.WorkbookHash);
                Assert.Equal("C1", Assert.Single(cold.ReadAllRows(path)).CircuitName);
                Assert.Throws<MachineWorkbookSnapshotChangedException>(() =>
                    plan.CaptureRowsForMachines(new[] { "M1" }));
                Assert.Throws<InvalidDataException>(() => FillWorkbookSnapshot.Load(path, cold));
                reader.ValidateSnapshot(other, unaffected);

                var recovered = cold.RefreshRows(path, rows, "same");
                Assert.False(recovered.EmptyRefreshRejected);
                FillWorkbookSnapshot.Load(path, reader).ValidateCurrent();
                Assert.Throws<MachineWorkbookSnapshotChangedException>(() => plan.ValidateCurrent());
            }
            finally { DeleteDirectory(root); }
        }

        [Fact]
        public void EmptyRefresh_WhenBothWritesFail_ReportsUncertainIsolationAndBlocksLocalReview()
        {
            string root = TempDirectory("double_failure");
            try
            {
                string db = Path.Combine(root, "machine.db");
                string path = Path.Combine(root, "one.xlsx");
                var reader = new MachineWorkbookSnapshotStore(db);
                var rows = new[] { new MachineRow { MachineId = "M1", CircuitName = "C1" } };
                var writer = new MachineWorkbookSnapshotStore(db);
                var seed = ProvisionFallback(reader, path, rows);
                Assert.True(writer.HasSnapshot(path));
                string file = db + ".review-" + seed.SourceKey;
                string backup = db + ".stop-" + seed.SourceKey;
                File.SetAttributes(file, FileAttributes.ReadOnly);
                File.SetAttributes(backup, FileAttributes.ReadOnly);
                try
                {
                    using (var blocker = new WindowsSqliteConnection(db))
                    {
                        blocker.Execute("BEGIN IMMEDIATE");
                        var ex = Assert.Throws<InvalidDataException>(() =>
                            writer.RefreshRows(path, Array.Empty<MachineRow>()));
                        Assert.Contains("其他进程可能仍使用旧快照", ex.Message);
                        Assert.IsType<AggregateException>(ex.InnerException);
                        blocker.Execute("ROLLBACK");
                    }
                }
                finally
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.SetAttributes(backup, FileAttributes.Normal);
                }
                Assert.Throws<MachineWorkbookSnapshotChangedException>(() => reader.ValidateSnapshot(path, seed));
                Assert.Throws<InvalidDataException>(() => FillWorkbookSnapshot.Load(path, reader));
                var next = writer.RefreshRows(path, rows);
                reader.ValidateSnapshot(path, next);
                Assert.Throws<MachineWorkbookSnapshotChangedException>(() => reader.ValidateSnapshot(path, seed));
            }
            finally { DeleteDirectory(root); }
        }

        private static MachineWorkbookSnapshotInfo ProvisionFallback(
            MachineWorkbookSnapshotStore store, string path, MachineRow[] rows)
        {
            var seed = store.RefreshRows(path, rows);
            string file = store.DatabasePath + ".review-" + seed.SourceKey;
            File.SetAttributes(file, FileAttributes.ReadOnly);
            try
            {
                var ex = Assert.Throws<InvalidDataException>(() =>
                    store.RefreshRows(path, Array.Empty<MachineRow>()));
                Assert.Contains("已写备用记录", ex.Message);
            }
            finally { File.SetAttributes(file, FileAttributes.Normal); }
            return store.RefreshRows(path, rows);
        }

        [Fact]
        public void RejectionInSqliteAloneSurvivesOlderCollector()
        {
            string root = TempDirectory("db_only");
            try
            {
                string path = Path.Combine(root, "one.xlsx");
                string db = Path.Combine(root, "machine.db");
                var store = new MachineWorkbookSnapshotStore(db);
                var rows = new[] { new MachineRow { MachineId = "M1", CircuitName = "C1" } };
                var seed = ProvisionFallback(store, path, rows);
                System.Collections.Generic.IEnumerable<MachineRow> DelayedRows()
                {
                    string file = db + ".review-" + seed.SourceKey;
                    string backup = db + ".stop-" + seed.SourceKey;
                    File.SetAttributes(file, FileAttributes.ReadOnly);
                    File.SetAttributes(backup, FileAttributes.ReadOnly);
                    try
                    {
                        var ex = Assert.Throws<InvalidDataException>(() =>
                            new MachineWorkbookSnapshotStore(db).RefreshRows(path, Array.Empty<MachineRow>()));
                        Assert.Contains("主库已隔离", ex.Message);
                    }
                    finally
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                        File.SetAttributes(backup, FileAttributes.Normal);
                    }
                    yield return rows[0];
                }
                Assert.True(store.RefreshRows(path, DelayedRows()).EmptyRefreshRejected);
                Assert.Throws<InvalidDataException>(() => FillWorkbookSnapshot.Load(path,
                    new MachineWorkbookSnapshotStore(db)));
                Assert.False(store.RefreshRows(path, rows).EmptyRefreshRejected);
                Assert.Throws<MachineWorkbookSnapshotChangedException>(() => store.ValidateSnapshot(path, seed));
            }
            finally { DeleteDirectory(root); }
        }

        [Fact]
        public void RejectionDuringCollection_CannotBeClearedByAlreadyRunningImport()
        {
            string root = TempDirectory("epoch_race");
            try
            {
                string db = Path.Combine(root, "machine.db");
                string path = Path.Combine(root, "one.xlsx");
                var store = new MachineWorkbookSnapshotStore(db);
                var rows = new[] { new MachineRow { MachineId = "M1", CircuitName = "C1" } };
                var seed = store.RefreshRows(path, rows);
                System.Collections.Generic.IEnumerable<MachineRow> DelayedRows()
                {
                    Assert.Throws<InvalidDataException>(() => new MachineWorkbookSnapshotStore(db)
                        .RefreshRows(path, Array.Empty<MachineRow>()));
                    yield return rows[0];
                }

                Assert.True(store.RefreshRows(path, DelayedRows()).EmptyRefreshRejected);
                Assert.Throws<InvalidDataException>(() => FillWorkbookSnapshot.Load(path, store));
                Assert.False(store.RefreshRows(path, rows).EmptyRefreshRejected);
                Assert.Throws<MachineWorkbookSnapshotChangedException>(() => store.ValidateSnapshot(path, seed));
            }
            finally { DeleteDirectory(root); }
        }

        [Fact]
        public void MissingEpoch_DoesNotReactivateOldPlanOrPreventNewImport()
        {
            string root = TempDirectory("missing_epoch");
            try
            {
                string db = Path.Combine(root, "machine.db");
                string path = Path.Combine(root, "one.xlsx");
                var store = new MachineWorkbookSnapshotStore(db);
                var rows = new[] { new MachineRow { MachineId = "M1", CircuitName = "C1" } };
                var seed = store.RefreshRows(path, rows);
                string file = db + ".review-" + seed.SourceKey;
                Assert.Equal(17, File.ReadAllBytes(file).Length);
                File.Move(file, file + ".bak");
                Assert.Throws<MachineWorkbookSnapshotChangedException>(() => store.ValidateSnapshot(path, seed));
                Assert.Throws<InvalidDataException>(() => FillWorkbookSnapshot.Load(path, store));
                var next = store.RefreshRows(path, rows);
                store.ValidateSnapshot(path, next);
                Assert.Throws<MachineWorkbookSnapshotChangedException>(() => store.ValidateSnapshot(path, seed));
            }
            finally { DeleteDirectory(root); }
        }

        [Fact]
        public async Task ConcurrentEmptyAndValidImports_NeverDeleteCommittedRowsOrReviveAnOldPlan()
        {
            string root = TempDirectory("refresh_race");
            try
            {
                string path = Path.Combine(root, "machines.xlsx");
                string db = Path.Combine(root, "machine.db");
                var reader = new MachineWorkbookSnapshotStore(db);
                reader.RefreshRows(path, new[] { new MachineRow { MachineId = "BEFORE", CircuitName = "A" } });
                var before = FillWorkbookSnapshot.Load(path, reader);
                var empty = Task.Run(() => Assert.Throws<InvalidDataException>(() =>
                    new MachineWorkbookSnapshotStore(db).RefreshRows(path, Array.Empty<MachineRow>())));
                var valid = Task.Run(() => new MachineWorkbookSnapshotStore(db).RefreshRows(path,
                    new[] { new MachineRow { MachineId = "AFTER", CircuitName = "B" } }, "new"));
                await Task.WhenAll(empty, valid);
                Assert.Equal("AFTER", Assert.Single(reader.ReadAllRows(path)).MachineId);
                Assert.True(reader.TryGetSnapshot(path, out var current));
                Assert.Equal("new", current.WorkbookHash);
                Assert.Equal((await valid).RefreshedUtc, current.RefreshedUtc);
                Assert.Throws<MachineWorkbookSnapshotChangedException>(() => before.ValidateCurrent());
                if (current.EmptyRefreshRejected)
                    Assert.Throws<InvalidDataException>(() => FillWorkbookSnapshot.Load(path, reader));
                else
                    FillWorkbookSnapshot.Load(path, reader).ValidateCurrent();
            }
            finally { DeleteDirectory(root); }
        }

        [Fact]
        public void ValidateWorkbook_ReportsHtmlAsInvalidData()
        {
            string path = Path.Combine(Path.GetTempPath(), "uncad_html_"
                + Guid.NewGuid().ToString("N") + ".xlsx");
            File.WriteAllText(path, "<html>login required</html>");
            try
            {
                InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
                    MachineWorkbookSource.ValidateWorkbook(path));
                Assert.Contains("无法解析", error.Message);
            }
            finally { if (File.Exists(path)) File.Delete(path); }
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

        internal static byte[] WorkbookBytes(bool includeData = true,
            bool includeUnboundCircuit = false)
        {
            var workbook = new XSSFWorkbook();
            var sheet = workbook.CreateSheet("机台数据");
            string[] headers = { "U_区域", "U_机台ID", "回路名称", "U_电缆型号", "U_上游编号",
                "U_配电信息", "U_序号", "U_软管直径", "U_上游类型", "U_设备楼层",
                "U_设备轴位", "U_上游轴位", "U_上游楼层", "U_厂务开关" };
            string[] values = { "LAB", "NET01", "设备A", "ZB-YJVR-3*2.5", "FR01",
                "U220 1P3W 1P20A", "236", "20", "插座盘", "2F", "2/T", "化学实验室",
                "1F", "1P20A" };
            var header = sheet.CreateRow(0);
            for (int index = 0; index < headers.Length; index++)
            {
                header.CreateCell(index).SetCellValue(headers[index]);
            }
            if (includeData)
            {
                var row = sheet.CreateRow(1);
                for (int index = 0; index < headers.Length; index++)
                    row.CreateCell(index).SetCellValue(values[index]);
            }
            if (includeUnboundCircuit)
                sheet.CreateRow(2).CreateCell(2).SetCellValue("新增回路");
            using (var stream = new MemoryStream())
            {
                workbook.Write(stream);
                workbook.Close();
                return stream.ToArray();
            }
        }
    }
}
