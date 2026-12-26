using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Report;
using UNCAD.Core.Stat;
using UNCAD.Core.Submission;
using UNCAD.Features.Fill;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("WpfUiSerial")]
    public sealed class U1uDeviceSyncAndCableLengthTests
    {
        [Fact]
        public void ExcelReader_AndSnapshotStore_RoundTripOptionalUCableLength()
        {
            string root = Path.Combine(Path.GetTempPath(), "uncad_cl_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string xlsx = Path.Combine(root, "machines.xlsx");
            string dbPath = Path.Combine(root, "cache.db");
            try
            {
                var wb = new XSSFWorkbook();
                ISheet sheet = wb.CreateSheet("Sheet1");
                IRow h = sheet.CreateRow(0);
                string[] cols =
                {
                    "U_区域", "U_机台ID", "U_设备楼层", "U_设备轴位",
                    "U_上游编号", "U_上游楼层", "U_上游轴位", "U_配电信息",
                    "U_电缆型号", "U_上游类型", "回路名称", "U_电缆长度"
                };
                for (int i = 0; i < cols.Length; i++) h.CreateCell(i).SetCellValue(cols[i]);
                IRow r = sheet.CreateRow(1);
                string[] vals =
                {
                    "A区", "M651", "2F", "10/A",
                    "PANEL-1", "2F", "12/B", "3P100A",
                    "ZB-YJV-4*25", "I-Line盘", "主电源", "32.5m"
                };
                for (int i = 0; i < vals.Length; i++) r.CreateCell(i).SetCellValue(vals[i]);
                using (var fs = new FileStream(xlsx, FileMode.CreateNew, FileAccess.Write))
                    wb.Write(fs);
                wb.Close();

                List<MachineRow> parsed = ExcelMachineReader.ReadRows(xlsx);
                MachineRow row = Assert.Single(parsed);
                Assert.Equal("32.5m", row.CableLength);

                var store = new MachineWorkbookSnapshotStore(dbPath);
                store.RefreshFromFile(xlsx, xlsx);
                List<MachineRow> loaded = store.ReadRowsForMachines(xlsx, new[] { "M651" });
                MachineRow fromDb = Assert.Single(loaded);
                Assert.Equal("32.5m", fromDb.CableLength);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        [Fact]
        public void ReferenceLookup_RejectsDuplicateIdentityRegardlessOfRowOrder()
        {
            var first = new MachineRow { MachineId = "M1", CircuitName = "C1",
                Fr = "PP-1", CableLength = "20" };
            var duplicate = new MachineRow { MachineId = "M1", CircuitName = "C1",
                Fr = "PP-1", CableLength = "40" };
            var distinct = new MachineRow { MachineId = "M1", CircuitName = "C1",
                Fr = "PP-2", CableLength = "30" };
            foreach (MachineRow[] rows in new[] {
                new[] { first, duplicate, distinct }, new[] { duplicate, first, distinct } })
            {
                var lookup = CableLengthReferencePolicy.BuildLookup(rows);
                Assert.Equal("", lookup.Resolve("M1", "C1", "PP-1"));
                Assert.Equal("", lookup.Resolve("M1", "C1", ""));
                Assert.Equal("30", lookup.Resolve("M1", "C1", "PP-2"));
            }
        }

        [Fact]
        public void ReferenceLookup_DroppedIdentityCannotRebindThroughPhysicalUpstream()
        {
            var first = new MachineRow { MachineId = "M1", CircuitName = "Fan",
                Fr = "PP-1", CableLength = "20m" };
            var second = new MachineRow { MachineId = "M1", CircuitName = "Fan",
                Fr = "PP-2", CableLength = "30000mm" };
            var copied = FrameIdentityArbiter.Decide(
                new ExistingFillIdentity { MachineId = "M1", DeviceName = "Fan",
                    UpstreamId = "PP-1", CircuitKey = CircuitIdentityKey.Of(first) },
                new ExistingFillIdentity { MachineId = "M1", DeviceName = "Fan", UpstreamId = "PP-2" },
                out bool physicalWins, out _);
            Assert.True(physicalWins);
            Assert.Equal("", copied.CircuitKey);
            var lookup = CableLengthReferencePolicy.BuildLookup(new[] { first, second });
            Assert.Equal("", lookup.Resolve(copied.MachineId, copied.DeviceName,
                copied.UpstreamId, copied.CircuitKey));
            Assert.Equal("30", lookup.Resolve("M1", "Fan", "PP-2"));
            Assert.Equal("30", lookup.Resolve("M1", "Fan", "PP-2", CircuitIdentityKey.Of(second)));
            var unique = CableLengthReferencePolicy.BuildLookup(new[] { first });
            Assert.Equal("20", unique.Resolve("M1", "Fan", "PP-2", ""));
        }

        [Fact]
        public void CableLengthReferencePolicy_ThresholdSuppressesSmallDifferencesAndFlagsLargeOnes()
        {
            CableLengthReferenceEvaluation small = CableLengthReferencePolicy.Evaluate("25m", "26.5", 2.0);
            Assert.True(small.HasReference);
            Assert.Equal("25", small.ReferenceText);
            Assert.False(small.ExceedsThreshold);
            Assert.Equal("", small.WarningMessage);

            CableLengthReferenceEvaluation large = CableLengthReferencePolicy.Evaluate("25m", "28.5", 2.0);
            Assert.True(large.HasReference);
            Assert.True(large.ExceedsThreshold);
            Assert.Equal("+3.5 m", large.DeltaText);
            Assert.Contains("3.5 m", large.WarningMessage);
            Assert.Contains("超过阈值 2 m", large.WarningMessage);

            CableLengthReferenceEvaluation mmRef = CableLengthReferencePolicy.Evaluate("15000mm", "10", 2.0);
            Assert.True(mmRef.ExceedsThreshold);
            Assert.Equal("15", mmRef.ReferenceText);
            Assert.Equal("−5 m", mmRef.DeltaText);
        }

        [Fact]
        public void IdentityResolver_U1uAllowsStaleDeviceBlock_SyncsWorkbookName_AndStillErrorsOnMissingCircuit()
        {
            // 图框 M01-设备A vs 设备块 DEVICENAME=旧设备X：
            // ① 严格口径（allowDeviceMismatch=false）仍拒绝；
            Assert.False(ExistingFillIdentityResolver.TryResolve(
                new[] { "M01-POWER" }, new[] { "M01-设备A" }, new[] { "旧设备X" },
                allowDeviceMismatch: false, out _, out _));

            // ② U1U 口径放行图框身份并记录旧设备块名，匹配后采用 Excel 表格内的规范名称；
            Assert.True(ExistingFillIdentityResolver.TryResolve(
                new[] { "M01-POWER" }, new[] { "M01-设备A" }, new[] { "旧设备X" },
                allowDeviceMismatch: true, out ExistingFillIdentity identity, out string err), err);
            Assert.Equal("M01", identity.MachineId);
            Assert.Equal("设备A", identity.DeviceName);
            Assert.Equal("旧设备X", identity.DeviceBlockName);

            MachineRow matched = ExistingFillIdentityResolver.MatchMachine(identity,
                new[]
                {
                    new MachineRow { MachineId = "M01", CircuitName = "设 备 A", Cable = "C1", CableLength = "28" }
                }, preferWorkbookCircuitName: true, out _, out string matchErr);
            Assert.NotNull(matched);
            Assert.Equal("", matchErr);
            // U1U 回写及 GUI 采用表格里的名称（不再沿用旧 CAD 写法），并带出 U_电缆长度。
            Assert.Equal("设 备 A", matched.CircuitName);
            Assert.Equal("28", matched.CableLength);

            // ③ Excel 若改名导致对应不到：依然直接报错，不猜！
            MachineRow missing = ExistingFillIdentityResolver.MatchMachine(identity,
                new[]
                {
                    new MachineRow { MachineId = "M01", CircuitName = "全新回路名" }
                }, preferWorkbookCircuitName: true, out _, out string missingErr);
            Assert.Null(missing);
            Assert.Contains("未找到设备", missingErr);
        }

        [Fact]
        public void CompareAndConfirmationModels_ShowReferenceLength_DeviceBlockRename_AndThresholdOnlyWarning()
        {
            var machine = new MachineRow
            {
                MachineId = "M01",
                CircuitName = "主电源(表格名)",
                Fr = "FR-1",
                Cable = "YJV-4*25",
                CableLength = "20"
            };
            var previous = new FrameInfoJsonRecord
            {
                MachineId = "M01",
                DeviceName = "主电源(表格名)",
                TotalCableM = "25"
            };
            var reserve = new CableReserveInfo
            {
                MeasuredMeters = 22.0,
                PanelReserveMillimeters = 3400,
                DeviceReserveMillimeters = 0,
                OwnerReserveMillimeters = 3000,
                TotalMeters = 28.4
            };
            var review = FillReviewData.Create(machine, new[]
            {
                new TableFillRow { Category = TableFillCategory.Cable, Name = "电缆", Quantity = "28.4", Code = "1.1", CatalogMatched = true }
            });
            review.CurrentDeviceBlockName = "旧设备块名";
            review.CableLengthDiffThresholdMeters = 2.0;

            FillUpdateCompareItem compare = FillReviewStage.BuildCompareItem(
                machine, review.SelectedRows(), new List<TableFillRow>(), previous, "ABCD",
                "", reserve, review, 2.0, "旧设备块名");

            Assert.Contains(compare.FieldChanges, c => c.Field == "DeviceBlockName"
                && c.Before == "旧设备块名" && c.After == "主电源(表格名)");
            Assert.NotNull(compare.CableCard);
            Assert.Equal("20 m", compare.CableCard.ReferenceCableMeters);
            Assert.True(compare.CableCard.ReferenceDiffExceeded);
            Assert.Contains("+8.4 m", compare.CableCard.ReferenceDiffText);

            // 批量行：未超阈值保持安静（不显示偏差文案），超阈值显示告警。
            var quietRow = new BatchFillConfirmationRow("1", "M01", "主电源(表格名)", "OK", 1,
                referenceCableMeters: "27", cableLengthDiffText: "", cableLengthDiffExceeded: false,
                originalDeviceBlockName: "旧设备块名");
            Assert.Equal("27", quietRow.ReferenceCableDisplay);
            Assert.Equal("—", quietRow.CableLengthDiffDisplay);
            Assert.True(quietRow.WillUpdateDeviceBlockName);

            var alertRow = new BatchFillConfirmationRow("2", "M01", "主电源(表格名)", "OK", 1,
                referenceCableMeters: "20", cableLengthDiffText: "⚠ +8.4 m", cableLengthDiffExceeded: true);
            Assert.Equal("20", alertRow.ReferenceCableDisplay);
            Assert.Equal("⚠ +8.4 m", alertRow.CableLengthDiffDisplay);

            // STA 界面检查：FillReviewWindow 直接显示表格领线长度、设备块自动同步提示，以及超阈值告警。
            RunSta(() =>
            {
                var win = new FillReviewWindow(review, new BoqCatalogIndex(null),
                    FillPlanningOptions.Default, lockIdentity: true);
                win.Show();
                Pump(3);
                Assert.Equal("20", win.ReferenceCableMetersBox.Text);
                Assert.Equal(Visibility.Visible, win.ReferenceCableDiffBadge.Visibility);
                Assert.Contains("8.4 m", win.ReferenceCableDiffBadge.Text);
                Assert.Equal(Visibility.Visible, win.DeviceBlockRenameHint.Visibility);
                Assert.Contains("旧设备块名", win.DeviceBlockRenameHint.Text);
                win.Close();
            });
        }

        [Fact]
        public void Exports_BoqDataSheetAndXsts_IncludeReferenceCableLengthWithoutTouchingTotals()
        {
            var wb = new XSSFWorkbook();
            try
            {
                BoqDataSheet.Write(wb, new[]
                {
                    new SubmissionRecord
                    {
                        MachineId = "M01",
                        DeviceName = "设备A",
                        Cable = "YJV",
                        CableMeters = "30",
                        ReferenceCableMeters = "27.5"
                    }
                }, new DateTime(2026, 12, 4, 15, 0, 0));
                ISheet data = wb.GetSheet("DATA");
                Assert.Equal("领线长度(m)", data.GetRow(0).GetCell(16).StringCellValue);
                Assert.Equal(30d, data.GetRow(1).GetCell(5).NumericCellValue, 3);
                Assert.Equal(27.5d, data.GetRow(1).GetCell(16).NumericCellValue, 3);
            }
            finally { wb.Close(); }

            var rec = new XstsCircuitRecord("M01", "设备A")
            {
                FrameHandle = "001",
                ReferenceCableMeters = "27.5"
            };
            rec.TableRows.Add(new List<string> { "1", "电缆", "YJV", "m", "30", "1.1" });
            XstsReport report = XstsReportBuilder.Build(new[] { rec }, new[] { new XstsCircuitRecord("M01", "设备A") });
            IWorkbook xstsWb = XstsExcelReporter.CreateWorkbook(report);
            try
            {
                ISheet details = xstsWb.GetSheet("图框明细");
                int lastCol = details.GetRow(0).LastCellNum - 1;
                Assert.Equal("领线长度(m)", details.GetRow(0).GetCell(lastCol).StringCellValue);
                Assert.Equal("27.5", details.GetRow(1).GetCell(lastCol).StringCellValue);
            }
            finally { xstsWb.Close(); }
        }

        private static void RunSta(Action body)
        {
            Exception captured = null;
            var thread = new Thread(() =>
            {
                try { body(); }
                catch (Exception ex) { captured = ex; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (captured != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }

        private static void Pump(int rounds)
        {
            for (int i = 0; i < rounds; i++)
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
        }
    }
}
