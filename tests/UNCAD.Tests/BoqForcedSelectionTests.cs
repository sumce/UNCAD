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
    public sealed class BoqForcedSelectionTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "uncad-partial-" + Guid.NewGuid().ToString("N"));
        private readonly string _template;
        private readonly string[] _paths;
        private readonly MachineRow[] _ledger = new[] { "M01", "M02" }.SelectMany(id => new[]
        {
            new MachineRow { MachineId = id, CircuitName = "SP8", Fr = "P1" },
            new MachineRow { MachineId = id, CircuitName = "SP8", Fr = "P2" }
        }).ToArray();

        public BoqForcedSelectionTests()
        {
            Directory.CreateDirectory(_root);
            _template = Path.Combine(_root, "template.xlsx");
            _paths = AutomaticSubmissionService.TargetPaths(_root, new[] { "M01", "M02" }).ToArray();
            var template = new XSSFWorkbook();
            try
            {
                var row = template.CreateSheet("Sheet1").CreateRow(0);
                row.CreateCell(0).SetCellValue("1.1");
                row.CreateCell(4).SetCellValue(0d);
                template.CreateSheet("手工备注").CreateRow(0).CreateCell(0).SetCellValue("保留");
                using var output = File.Create(_template);
                template.Write(output);
            }
            finally { template.Close(); }
            Write(false, null, Record(0, "12"), Record(1, "3"), Record(2, "12"), Record(3, "3"));
        }

        private SubmissionRecord Record(int index, string value)
        {
            var entry = _ledger[index];
            return new SubmissionRecord
            {
                MachineId = entry.MachineId, DeviceName = entry.CircuitName, UpstreamId = entry.Fr,
                CircuitKey = CircuitIdentityKey.Of(entry), CableMeters = value,
                Materials = { new SubmissionMaterial { Code = "1.1", Quantity = value } }
            };
        }

        private void Write(bool rollback, string forced, params SubmissionRecord[] records)
        {
            BoqDeviceLabels.Apply(records, _ledger);
            using var batch = new FileBatchRollback(_paths);
            var partial = new HashSet<string>(IdentityTextNormalizer.Comparer);
            if (forced != null) partial.Add(forced);
            AutomaticSubmissionService.WriteMachineGroups(_root, records.GroupBy(r => r.MachineId),
                _template, true, batch, null, partialMachines: partial);
            if (!rollback) batch.Complete();
        }

        [Theory]
        [InlineData(0, "P1", "SUM(L1:L1)")]
        [InlineData(1, "P2", "SUM(M1:M1)")]
        public void OnlyTheConfirmedMachineReplacesItsEarlierCircuitSet(int selected, string upstream, string formula)
        {
            Write(false, "m01", Record(selected, "20"), Record(2, "20"));
            Read(0, partial =>
            {
                var sheet = partial.GetSheet("Sheet1");
                var item = sheet.GetRow(0);
                Assert.Equal(20d, item.GetCell(4).NumericCellValue);
                Assert.Equal(formula, item.GetCell(4).CellFormula);
                Assert.Equal(20d, item.GetCell(11 + selected).NumericCellValue);
                Assert.Null(item.GetCell(12 - selected));
                Assert.Null(sheet.GetRow(4).GetCell(12 - selected));
                Assert.Equal("保留", partial.GetSheet("手工备注").GetRow(0).GetCell(0).StringCellValue);
                var data = partial.GetSheet("DATA");
                var row = Assert.Single(Enumerable.Range(1, data.LastRowNum).Select(i => data.GetRow(i)), r => r != null);
                Assert.Equal(upstream, row.GetCell(BoqDataSheet.UpstreamIdIndex).StringCellValue);
                Assert.Equal(20d, row.GetCell(5).NumericCellValue);
            });

            // 同一批次的普通增量更新保留未提交列和 DATA 行。
            Read(1, normal =>
            {
                Assert.Equal(23d, normal.GetSheet("Sheet1").GetRow(0).GetCell(4).NumericCellValue);
                Assert.Equal(2, normal.GetSheet("DATA").LastRowNum);
            });
        }

        [Fact]
        public void ForceAndSubsequentUpdatesPreserveCustomHeadersNumbersAndMergesWithoutCountingThem()
        {
            EditFirst(book =>
            {
                var sheet = book.GetSheet("Sheet1");
                sheet.GetRow(3).CreateCell(13).SetCellValue("项目组手填");
                sheet.AddMergedRegion(new NPOI.SS.Util.CellRangeAddress(3, 3, 13, 14));
                sheet.GetRow(4).CreateCell(13).SetCellValue("采购备注");
                sheet.GetRow(0).CreateCell(13).SetCellValue("现场已签");
                sheet.GetRow(0).CreateCell(14).SetCellValue(990d);
                book.GetSheet("DATA").GetRow(2).CreateCell(17).SetCellValue("客户备注");
            });
            Write(false, "M01", Record(0, "20"));
            void Inspect(XSSFWorkbook book, double total)
            {
                var sheet = book.GetSheet("Sheet1");
                Assert.Equal("采购备注", sheet.GetRow(4).GetCell(13)?.StringCellValue);
                Assert.Equal("项目组手填", sheet.GetRow(3).GetCell(13)?.StringCellValue);
                Assert.Equal("现场已签", sheet.GetRow(0).GetCell(13)?.StringCellValue);
                Assert.Equal(990d, sheet.GetRow(0).GetCell(14).NumericCellValue);
                Assert.Equal(total, sheet.GetRow(0).GetCell(4).NumericCellValue);
                Assert.Contains(Enumerable.Range(0, sheet.NumMergedRegions).Select(sheet.GetMergedRegion),
                    r => r.FirstColumn == 13 && r.LastColumn == 14 && r.FirstRow == 3 && r.LastRow == 3);
                Assert.Equal("客户备注", book.GetSheet("DATA").GetRow(2).GetCell(17).StringCellValue);
            }
            Read(0, book => Inspect(book, 20d));

            var extra = Record(0, "4");
            extra.DeviceName = "新增回路";
            extra.CircuitKey = "";
            Write(false, null, Record(1, "3"), extra);
            Read(0, book =>
            {
                Inspect(book, 27d);
                var sheet = book.GetSheet("Sheet1");
                Assert.Equal("新增回路", sheet.GetRow(4).GetCell(15).StringCellValue);
                Assert.Equal("SUM(L1:M1,P1:P1)", sheet.GetRow(0).GetCell(4).CellFormula);
            });
        }

        [Fact]
        public void LongWorkbookNameCanBeCreatedAndUpdatedWithoutTruncatingItsDestination()
        {
            string path = Path.Combine(_root, new string('A', 240 - _root.Length - 6) + ".xlsx");
            var records = new[] { Record(0, "12") };
            BoqWorkbookWriter.Write(path, _template, records);
            BoqWorkbookWriter.Write(path, _template, new[] { Record(0, "21") });
            using var stream = File.OpenRead(path);
            var workbook = new XSSFWorkbook(stream);
            try { Assert.Equal(21d, workbook.GetSheet("Sheet1").GetRow(0).GetCell(4).NumericCellValue); }
            finally { workbook.Close(); }
        }

        [Fact]
        public void DamagedDataSheetCannotCauseBlindRemovalOfUnidentifiedColumns()
        {
            EditFirst(book => book.RemoveSheetAt(book.GetSheetIndex("DATA")));
            var original = File.ReadAllBytes(_paths[0]);
            var error = Assert.ThrowsAny<Exception>(() => Write(false, "M01", Record(1, "20")));
            Assert.Contains("DATA", error.ToString());
            Assert.Equal(original, File.ReadAllBytes(_paths[0]));
        }

        private void EditFirst(Action<XSSFWorkbook> edit)
        {
            using var stream = new MemoryStream(File.ReadAllBytes(_paths[0]));
            var book = new XSSFWorkbook(stream);
            try
            {
                edit(book);
                using var output = File.Create(_paths[0]);
                book.Write(output);
            }
            finally { book.Close(); }
        }

        [Fact]
        public void UncommittedForcedOutputRollsBackBothTheTotalsAndTheDataSheet()
        {
            var original = File.ReadAllBytes(_paths[0]);
            Write(true, "M01", Record(0, "20"));
            Assert.Equal(original, File.ReadAllBytes(_paths[0]));
        }

        private void Read(int index, Action<XSSFWorkbook> inspect)
        {
            using var stream = File.OpenRead(_paths[index]);
            var workbook = new XSSFWorkbook(stream);
            try { inspect(workbook); }
            finally { workbook.Close(); }
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
    }
}
