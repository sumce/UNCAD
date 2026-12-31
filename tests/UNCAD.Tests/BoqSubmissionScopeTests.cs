using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Stat;
using UNCAD.Core.Submission;
using UNCAD.Features.Fill;
using UNCAD.Features.Submit;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class BoqSubmissionScopeTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(),
            "uncad_scope_" + Guid.NewGuid().ToString("N"));
        private string Template => Path.Combine(_root, "template.xlsx");
        private string Target => BoqWorkbookWriter.ComposeTargetPath(_root, "M01");

        public BoqSubmissionScopeTests()
        {
            Directory.CreateDirectory(_root);
            var workbook = new XSSFWorkbook();
            try
            {
                ISheet sheet = workbook.CreateSheet("Sheet1");
                IRow row = sheet.CreateRow(0);
                row.CreateCell(0).SetCellValue("1.1");
                row.CreateCell(5).SetCellValue(73d);
                row.CreateCell(9).SetCellValue("人工备注");
                sheet.CreateRow(1).CreateCell(0).SetCellValue("8.5");
                using (var stream = File.Create(Template)) workbook.Write(stream);
            }
            finally { workbook.Close(); }
        }

        public void Dispose() => Directory.Delete(_root, true);

        private static MachineRow Row(string feed, string name = "Pump", string machine = "M01")
            => new MachineRow { MachineId = machine, CircuitName = name, Fr = feed };

        private static SubmissionRecord Frame(MachineRow row, string meters)
            => new SubmissionRecord
            {
                MachineId = row.MachineId, DeviceName = row.CircuitName, Fr = row.Fr,
                CircuitKey = CircuitIdentityKey.Of(row), CableMeters = meters,
                Materials = { new SubmissionMaterial { Code = "1.1", Quantity = meters } }
            };

        private void Write(MachineRow[] rows, params SubmissionRecord[] frames)
        {
            BoqDeviceLabels.Apply(frames, rows);
            BoqWorkbookWriter.Write(Target, Template, frames);
        }

        private void AssertDelivery(double meters, int circuits, int item = 0,
            double? dataMeters = null)
        {
            XSSFWorkbook workbook;
            using (var stream = File.OpenRead(Target)) workbook = new XSSFWorkbook(stream);
            try
            {
                ISheet sheet = workbook.GetSheet("Sheet1");
                Assert.Equal(73d, sheet.GetRow(0).GetCell(5).NumericCellValue);
                Assert.Equal("人工备注", sheet.GetRow(0).GetCell(9).StringCellValue);
                ICell total = sheet.GetRow(item).GetCell(4);
                Assert.Equal(CellType.Formula, total.CellType);
                Assert.Equal(meters, total.NumericCellValue);
                // Independently expand the persisted SUM ranges. NPOI 2.5.6's
                // evaluator can throw in FormulaCellCacheEntrySet on Mono.
                string formula = total.CellFormula;
                Assert.StartsWith("SUM(", formula);
                Assert.EndsWith(")", formula);
                double calculated = 0;
                foreach (string range in formula.Substring(4, formula.Length - 5).Split(','))
                {
                    var address = NPOI.SS.Util.CellRangeAddress.ValueOf(range);
                    Assert.Equal(item, address.FirstRow);
                    Assert.Equal(item, address.LastRow);
                    Assert.True(address.FirstColumn >= 11);
                    for (int column = address.FirstColumn; column <= address.LastColumn; column++)
                        calculated += sheet.GetRow(item).GetCell(column)?.NumericCellValue ?? 0;
                }
                Assert.Equal(meters, calculated);
                ISheet data = workbook.GetSheet("DATA");
                var rows = Enumerable.Range(1, data.LastRowNum).Select(data.GetRow)
                    .Where(row => row?.GetCell(1)?.ToString() == "M01").ToList();
                Assert.Equal(circuits, rows.Count);
                Assert.Equal(dataMeters ?? meters, rows.Sum(row => row.GetCell(5).NumericCellValue));
            }
            finally { workbook.Close(); }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WithdrawalAndRepeatedRewrite_OnlyCurrentFeederCounts(bool reverse)
        {
            MachineRow a = Row("P1"), b = Row("P2");
            var frames = new[] { Frame(a, "10"), Frame(b, "20") };
            Write(new[] { a, b }, reverse ? frames.Reverse().ToArray() : frames);
            AssertDelivery(30, 2);
            for (int i = 0; i < 2; i++)
            {
                Write(new[] { a }, Frame(a, "11"));
                AssertDelivery(11, 1);
            }
        }

        [Fact]
        public void InvalidItem_ForcedSecondMachineIsUntouchedAndFirstCanRollBack()
        {
            var a = Row("P1");
            var b = Row("P2", "Pump", "M02");
            var old = new[] { Frame(a, "10"), Frame(b, "20") };
            old[1].Materials.Add(new SubmissionMaterial { Code = "8.5", Quantity = "3" });
            BoqDeviceLabels.Apply(old, new[] { a, b }, true, null);
            AutomaticSubmissionService.WriteMachineGroups(_root,
                old.GroupBy(r => r.MachineId), Template, false, null, null);
            string second = BoqWorkbookWriter.ComposeTargetPath(_root, "M02");
            XSSFWorkbook book;
            using (var stream = File.OpenRead(second)) book = new XSSFWorkbook(stream);
            try
            {
                book.GetSheet("Sheet1").GetRow(1).GetCell(0).SetCellValue("");
                using (var stream = File.Create(second)) book.Write(stream);
            }
            finally { book.Close(); }
            byte[] firstBytes = File.ReadAllBytes(Target), secondBytes = File.ReadAllBytes(second);
            var updates = new[] { Frame(a, "11"), Frame(b, "22") };
            BoqDeviceLabels.Apply(updates, new[] { a, b, Row("P3", "Fan", "M02") },
                true, new HashSet<string> { "M02" });
            using (var batch = new FileBatchRollback(new[] { Target, second }))
            {
                var error = Assert.Throws<InvalidDataException>(() =>
                    AutomaticSubmissionService.WriteMachineGroups(_root,
                        updates.GroupBy(r => r.MachineId), null, true, batch, null));
                Assert.Contains("A2", error.Message);
                Assert.Equal(secondBytes, File.ReadAllBytes(second));
                batch.Rollback();
            }
            Assert.Equal(firstBytes, File.ReadAllBytes(Target));
            Assert.Equal(secondBytes, File.ReadAllBytes(second));
        }

        [Fact]
        public void IncrementalRewrite_RetainsOnlyLiveIdentities()
        {
            MachineRow a = Row("P1"), b = Row("P2"), c = Row("P3", "Fan");
            Write(new[] { a, b, c }, Frame(a, "10"), Frame(b, "20"), Frame(c, "7"));
            Write(new[] { a, b, c }, Frame(a, "11"));
            AssertDelivery(38, 3);
            Write(new[] { a, c }, Frame(a, "12"));
            AssertDelivery(19, 2);
        }

        [Fact]
        public void RehomedFrame_UpdatesDataAndRejectsOldIdentity()
        {
            MachineRow old = Row("P1"), current = Row("P3");
            Write(new[] { old }, Frame(old, "10"));
            Write(new[] { current }, Frame(current, "11"));
            AssertDelivery(11, 1);
            byte[] before = File.ReadAllBytes(Target);
            Assert.Throws<InvalidDataException>(() => Write(new[] { current }, Frame(old, "50")));
            Assert.Equal(before, File.ReadAllBytes(Target));
        }

        [Fact]
        public void WithdrawnFrameAlone_CannotClaimTheNowUniqueName()
        {
            MachineRow a = Row("P1"), b = Row("P2");
            Write(new[] { a, b }, Frame(a, "10"), Frame(b, "20"));
            byte[] before = File.ReadAllBytes(Target);
            Assert.Throws<InvalidDataException>(() => Write(new[] { a }, Frame(b, "20")));
            Assert.Equal(before, File.ReadAllBytes(Target));
        }

        [Fact]
        public void UpdateRequiresConfirmationForChangedKey_ThenRecordsFeederHistory()
        {
            var before = new FrameInfoJsonRecord
                { MachineId = "M01", DeviceName = "Pump", Fr = "P2" };
            var identity = new ExistingFillIdentity
            {
                MachineId = before.MachineId, DeviceName = before.DeviceName,
                CircuitKey = before.CircuitKey, UpstreamId = before.Fr
            };
            var snapshot = new[] { Row("P1") };
            Assert.Null(ExistingFillIdentityResolver.MatchMachine(identity, snapshot, true,
                out var choices, out _, confirmChangedUpstream: true));
            var chosen = Assert.Single(choices);
            var after = FrameInfoJsonRecordUpdater.Update(before, chosen, null,
                "U1U", new DateTime(2026, 12, 1, 1, 0, 0, DateTimeKind.Utc));
            Assert.Contains(after.Changes, change => change.Field == "Fr"
                && change.Before == "P2" && change.After == "P1");
            identity.CircuitKey = after.CircuitKey;
            identity.UpstreamId = after.Fr;
            Assert.NotNull(ExistingFillIdentityResolver.MatchMachine(identity, snapshot, true,
                out var remaining, out _, confirmChangedUpstream: true));
            Assert.Empty(remaining);
        }

        [Fact]
        public void ForcedPartial_DoesNotCarryEvenLiveHistory_AndClearsNoticeOnlyOnComplete()
        {
            MachineRow a = Row("P1"), b = Row("P2");
            var snapshot = new[] { a, b };
            Write(snapshot, Frame(a, "10"), Frame(b, "20"));
            var selected = new[] { Frame(a, "11") };
            Assert.Throws<InvalidDataException>(() =>
                BoqDeviceLabels.Apply(selected, snapshot, true, null));
            BoqDeviceLabels.Apply(selected, snapshot, true, new HashSet<string> { "M01" });
            BoqWorkbookWriter.Write(Target, Template, selected);
            AssertDelivery(11, 1);
            Assert.True(HasNotice());
            Write(snapshot, Frame(b, "8"));
            AssertDelivery(19, 2);
            Assert.True(HasNotice());
            Write(snapshot, Frame(a, "9"), Frame(b, "8"));
            AssertDelivery(17, 2);
            Assert.False(HasNotice());
        }

        private bool HasNotice()
        {
            XSSFWorkbook workbook;
            using (var stream = File.OpenRead(Target)) workbook = new XSSFWorkbook(stream);
            try
            {
                return workbook.GetSheet("DATA").GetRow(0).Cells.Any(cell =>
                    cell.ToString().Contains("部分清单"));
            }
            finally { workbook.Close(); }
        }

        [Fact]
        public void IncrementalSplitAndCollapse_TracksUnselectedIdentityAcrossHeaderChanges()
        {
            MachineRow a = Row("P1"), b = Row("P2"), c = Row("P3", "Fan");
            Write(new[] { a, c }, Frame(a, "10"), Frame(c, "7"));
            Write(new[] { a, b, c }, Frame(b, "8"));
            AssertDelivery(25, 3);
            Write(new[] { a, c }, Frame(c, "9"));
            AssertDelivery(19, 2);
        }

        [Fact]
        public void CompleteRewrite_ExcludesManualColumnAndPreservesManualDataCells()
        {
            MachineRow a = Row("P1"), b = Row("P2");
            Write(new[] { a, b }, Frame(a, "10"), Frame(b, "20"));
            XSSFWorkbook workbook;
            using (var stream = File.OpenRead(Target)) workbook = new XSSFWorkbook(stream);
            try
            {
                ISheet sheet = workbook.GetSheet("Sheet1");
                sheet.GetRow(4).CreateCell(13).SetCellValue("人工单价");
                sheet.GetRow(0).CreateCell(13).SetCellValue(66d);
                workbook.GetSheet("DATA").GetRow(2).CreateCell(18).SetCellValue("备注");
                using (var stream = File.Create(Target)) workbook.Write(stream);
            }
            finally { workbook.Close(); }
            Write(new[] { a }, Frame(a, "11"));
            AssertDelivery(11, 1);
            using (var stream = File.OpenRead(Target)) workbook = new XSSFWorkbook(stream);
            try
            {
                Assert.Equal(66d, workbook.GetSheet("Sheet1").GetRow(0).GetCell(13).NumericCellValue);
                Assert.Equal("备注", workbook.GetSheet("DATA").GetRow(2).GetCell(18).StringCellValue);
            }
            finally { workbook.Close(); }
        }

        [Fact]
        public void IncrementalUpdate_ReplacesSelectedQuantityButKeepsUnselectedFormulaAndCache()
        {
            MachineRow a = Row("P1"), b = Row("P2");
            Write(new[] { a, b }, Frame(a, "10"), Frame(b, "20"));
            XSSFWorkbook workbook;
            using (var stream = File.OpenRead(Target)) workbook = new XSSFWorkbook(stream);
            try
            {
                IRow quantities = workbook.GetSheet("Sheet1").GetRow(0);
                quantities.GetCell(11).SetCellFormula("5+5");
                quantities.GetCell(11).SetCellValue(10d);
                quantities.GetCell(12).SetCellFormula("10+10");
                quantities.GetCell(12).SetCellValue(20d);
                ICell price = quantities.GetCell(5);
                price.SetCellFormula("70+3");
                price.SetCellValue(73d);
                using (var stream = File.Create(Target)) workbook.Write(stream);
            }
            finally { workbook.Close(); }
            Write(new[] { a, b }, Frame(a, "11"));
            AssertDelivery(31, 2);
            using (var stream = File.OpenRead(Target)) workbook = new XSSFWorkbook(stream);
            try
            {
                IRow quantities = workbook.GetSheet("Sheet1").GetRow(0);
                Assert.Equal(CellType.Numeric, quantities.GetCell(11).CellType);
                Assert.Equal(11d, quantities.GetCell(11).NumericCellValue);
                Assert.Equal("10+10", quantities.GetCell(12).CellFormula);
                Assert.Equal(20d, quantities.GetCell(12).NumericCellValue);
                Assert.Equal("70+3", quantities.GetCell(5).CellFormula);
            }
            finally { workbook.Close(); }
        }

        [Fact]
        public void LegacyWithoutSnapshot_DoesNotMergeWithPreviouslyDisambiguatedColumns()
        {
            MachineRow a = Row("P1"), b = Row("P2");
            Write(new[] { a, b }, Frame(a, "10"), Frame(b, "20"));
            byte[] before = File.ReadAllBytes(Target);
            Assert.Throws<InvalidDataException>(() => Write(null, Frame(a, "11")));
            Assert.Equal(before, File.ReadAllBytes(Target));
        }

        [Fact]
        public void SnapshotBinding_RejectsTruncationAndIdentityMutationBeforePublication()
        {
            MachineRow a = Row("P1"), b = Row("P2");
            var frames = new[] { Frame(a, "10"), Frame(b, "20") };
            BoqDeviceLabels.Apply(frames, new[] { a, b }, true, null);
            Assert.Throws<InvalidDataException>(() =>
                BoqWorkbookWriter.Write(Target, Template, frames.Take(1)));
            frames[1].UpstreamId = "P3";
            Assert.Throws<InvalidDataException>(() => BoqWorkbookWriter.Write(Target, Template, frames));
            Assert.False(File.Exists(Target));
        }

        [Theory]
        [InlineData("10", "12")]
        [InlineData("12", "10")]
        public void DuplicateIdentityInLaterMachine_FailsBeforeFirstPublication(string x, string y)
        {
            MachineRow a = Row("P1"), b = Row("P2", "Pump", "M02");
            var frames = new[] { Frame(a, "3"), Frame(b, x), Frame(b, y) };
            string second = BoqWorkbookWriter.ComposeTargetPath(_root, "M02");
            var error = Assert.Throws<InvalidDataException>(() =>
            {
                BoqDeviceLabels.Apply(frames, new[] { a, b });
                AutomaticSubmissionService.WriteMachineGroups(_root,
                    frames.GroupBy(frame => frame.MachineId), Template, false, null, null);
            });
            Assert.Contains("重复", error.Message);
            Assert.False(File.Exists(Target));
            Assert.False(File.Exists(second));
        }

        [Fact]
        public void WriterRejectsDuplicateFramesButSumsItemsWithinOneFrame()
        {
            MachineRow a = Row("P1");
            var one = Frame(a, "10");
            one.Materials.Add(new SubmissionMaterial { Code = "1.1", Quantity = "2" });
            one.CableMeters = "12";
            Write(new[] { a }, one);
            AssertDelivery(12, 1);
            byte[] before = File.ReadAllBytes(Target);
            Assert.Throws<InvalidDataException>(() => BoqWorkbookWriter.Write(Target,
                Template, new[] { Frame(a, "10"), Frame(a, "12") }));
            Assert.Equal(before, File.ReadAllBytes(Target));
        }

        [Fact]
        public void ReplacingAutomaticGrounding_DetachesItsLengthButDesignationStillFollowsCable()
        {
            var machine = Row("P1");
            machine.Cable = "1*16";
            var catalog = new BoqCatalogIndex(ListItemReader.ReadEmbedded());
            var stats = new CableStatResult { CableSum = 10 };
            var review = TableGenerationModule.Plan(new TableGenerationRequest(machine, catalog,
                stats, FillPlanningOptions.Default)).CreateReview(machine, FillPlanningOptions.Default);
            var automatic = Assert.Single(review.Items);
            review.ReplaceWithCatalogItem(automatic, catalog.FindByCode("1.1"));
            review.SetCableMeters("17");
            Assert.Equal("10", automatic.Quantity);

            machine.Cable = "";
            review = TableGenerationModule.Plan(new TableGenerationRequest(machine, catalog,
                stats, FillPlanningOptions.Default)).CreateReview(machine, FillPlanningOptions.Default);
            Assert.True(review.TryApplyGroundingCable(review.CableItem(), catalog.FindByCode("8.5")));
            review.SetCableMeters("18");
            var assigned = Assert.Single(review.SelectedRows());
            Assert.Equal("8.5", assigned.Code);
            Assert.Equal("18", assigned.Quantity);
            Assert.Equal(TableFillCategory.Cable, assigned.Category);
        }

        [Theory]
        [InlineData(1000, 3000, "14", false, false)]
        [InlineData(3000, 1000, "16", false, false)]
        [InlineData(1000, 3000, "14", true, false)]
        [InlineData(1000, 3000, "15", false, false)]
        [InlineData(1000, 3000, null, false, true)]
        [InlineData(0, 3000, null, false, false)]
        public void ConfirmedGroundingLength_ReachesFrameAndWorkbook(int initial, int next,
            string manualTotal, bool restoreDesignation, bool extraItem)
        {
            var machine = Row("P1");
            machine.Cable = restoreDesignation ? "3*2.5" : "1*16";
            var catalog = new BoqCatalogIndex(ListItemReader.ReadEmbedded());
            var stats = new CableStatResult { CableSum = 10 };
            stats.CableFormatted.AddRange(new[] { "6", "4" });
            var reserve = CableReservePolicy.Apply(stats, machine.Next, initial);
            var table = TableGenerationModule.Plan(new TableGenerationRequest(
                machine, catalog, stats, FillPlanningOptions.Default));
            var plan = new FillPlanResult { DefaultCableMeters = table.DefaultCableMeters };
            var review = table.CreateReview(machine, FillPlanningOptions.Default);
            if (restoreDesignation)
            {
                var prior = review.Snapshot();
                Assert.True(prior.TryApplyGroundingCable(prior.CableItem(), catalog.FindByCode("8.5")));
                var saved = FrameInfoJsonRecordUpdater.Update(null, machine, prior, "U1F",
                    DateTime.UtcNow, "test", reserve);
                Assert.Single(FillCatalogSubstitution.Restore(review, saved, catalog, new[] { machine }));
            }
            CableReserveReview.InitializeReserveReview(review, reserve);
            if (extraItem) review.AddCatalogItem(catalog.FindByCode("8.5"), "3");
            if (initial == 0) // 批量 U1U 的零预留确认先同步统计，再联动清单。
                CableReserveReview.ApplyDeviceReserve(stats, reserve, next);
            review.DeviceReserveMm = next.ToString();
            review.SyncCableReserveMeters();
            Assert.Equal(next == 3000 ? "16" : "14", review.CableMeters);
            if (manualTotal != null) review.SetCableMeters(manualTotal);
            if (initial != 0)
                CableReserveReview.ApplyReviewReserve(stats, reserve, review);
            var rows = review.SelectedRows();
            if (initial != 0)
            {
                Assert.True(plan.ApplyCableLengthOverride(stats, review.CableMeters));
                CableReserveReview.SyncCableReserveTotal(reserve, review.CableMeters);
            }
            string expected = manualTotal ?? "16";
            Assert.Equal(manualTotal == null ? 2 : 1, stats.CableFormatted.Count);
            Assert.Equal(reserve.MeasuredMeters, stats.MeasuredCableSum);
            var values = FrameBlockFiller.BuildValues(machine, stats);
            Assert.Contains("=" + expected + "000mm", values[FrameBlockFiller.TagCable]);
            var source = new SubmissionSourceData();
            foreach (var attribute in values) source.AddAttribute(attribute.Key, attribute.Value);
            source.AddAttribute(ConnectionBlockFiller.TagUpstreamInfo, ConnectionBlockFiller.UpstreamInfo(machine));
            foreach (var row in rows)
                source.AddTableRow(row.SortOrder.ToString(), row.Name, row.Description,
                    row.Unit, row.Quantity, row.Code);
            var frame = FrameInfoJsonRecordUpdater.Update(null, machine, review, "U1U",
                DateTime.UtcNow, "test", reserve);
            Assert.Equal(expected, frame.TotalCableM);
            Assert.Equal(next.ToString(), frame.DeviceReserveMm);
            if (restoreDesignation) Assert.Equal("8.5", Assert.Single(frame.Substitutions).Code);
            for (int i = 0; i < 3; i++)
            {
                var record = SubmissionRecordExtractor.Extract(source, false, frame);
                Assert.Equal(expected, record.CableMeters);
                Write(new[] { machine }, record);
                AssertDelivery(int.Parse(expected) + (extraItem ? 3 : 0), 1, 1, int.Parse(expected));
            }
        }

        [Theory]
        [InlineData(0, "2000", "16")]
        [InlineData(2000, "0", "14")]
        public void AutomaticGrounding_FollowsReserveThroughReviewAndWorkbook(
            double initial, string next, string expected)
        {
            var machine = Row("P1");
            machine.Cable = "1*6";
            var catalog = new BoqCatalogIndex(ListItemReader.ReadEmbedded());
            var stats = new CableStatResult { CableSum = 10 };
            var reserve = CableReservePolicy.Apply(stats, "插座盘", initial);
            var plan = TableGenerationModule.Plan(new TableGenerationRequest(
                machine, catalog, stats, FillPlanningOptions.Default));
            var review = plan.CreateReview(machine, FillPlanningOptions.Default).Snapshot();
            CableReserveReview.InitializeReserveReview(review, reserve);
            review.DeviceReserveMm = next;
            for (int i = 0; i < 2; i++)
            {
                review.SyncCableReserveMeters();
                CableReserveReview.ApplyReviewReserve(stats, reserve, review);
                var row = Assert.Single(review.SelectedRows());
                Assert.Equal("8.5", row.Code);
                Assert.Equal(TableFillCategory.Manual, row.Category);
                Assert.Equal(expected, review.CableMeters);
                Assert.Equal(expected, row.Quantity);
                var source = new SubmissionSourceData();
                foreach (var attribute in FrameBlockFiller.BuildValues(machine, stats))
                    source.AddAttribute(attribute.Key, attribute.Value);
                source.AddTableRow("1", row.Name, row.Description, row.Unit, row.Quantity, row.Code);
                var persisted = FrameInfoJsonRecordUpdater.Update(null, machine, review,
                    "U1U", DateTime.UtcNow, "test", reserve);
                var record = SubmissionRecordExtractor.Extract(source, false, persisted);
                Assert.Equal(expected, record.CableMeters);
                Write(new[] { machine }, record);
                AssertDelivery(stats.CableSum, 1, 1);
            }
            var manual = review.AddCatalogItem(catalog.FindByCode("8.5"), "5");
            review.SetCableMeters("17");
            Assert.Equal("17", review.Items[0].Quantity);
            Assert.Equal("5", manual.Quantity);
            review.RemoveItem(review.Items[0]);
            review.SetCableMeters("18");
            Assert.Equal("5", manual.Quantity);
        }
    }
}
