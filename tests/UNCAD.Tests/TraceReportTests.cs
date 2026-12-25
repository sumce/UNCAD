using System;
using System.IO;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Report;
using UNCAD.Core.Stat;
using UNCAD.Core.Trace;
using Xunit;

namespace UNCAD.Tests
{
    public class TraceReportTests
    {
        [Fact]
        public void ReportKeepsUnknownsBlankUsesNumericCellsAndNeverOverwrites()
        {
            var dir = Path.Combine(Path.GetTempPath(), "uncad_trace_" + Guid.NewGuid().ToString("N"));
            var path = Path.Combine(dir, "复核.xlsx");
            try
            {
                var frames = new[]
                {
                    TraceQuantityTests.Calculate(TraceQuantityTests.Frame()),
                    TraceFrame.Failed(TraceQuantityTests.Frame(), new TraceOptions(), "=2+2")
                };
                var calculation = new StatCalculationOptions { IncludeBridge = false };
                var snapshot = new TraceReportContext(Path.Combine(dir, "核对.dwg"),
                    new DateTimeOffset(2026, 12, 25, 18, 15, 1, TimeSpan.FromHours(8)), "TEXT,MTEXT",
                    calculation, 300, true);
                calculation.IncludeBridge = true;
                void Export() => TraceExcelReporter.WriteNew(path, frames, new TraceOptions(checkRoutes: false),
                    9, "", snapshot, TraceMode.Issues);
                Export();
                using (var input = File.OpenRead(path))
                {
                    var workbook = new XSSFWorkbook(input);
                    try
                    {
                        var summary = workbook.GetSheet("图框对比");
                        Assert.Equal(2, summary.LastRowNum);
                        Assert.Equal(2d, summary.GetRow(1).GetCell(7).NumericCellValue);
                        Assert.Null(summary.GetRow(2).GetCell(7));
                        Assert.Equal("A1", summary.GetRow(1).GetCell(3).StringCellValue);
                        var issue = workbook.GetSheet("问题清单").GetRow(1).GetCell(5);
                        Assert.Equal(CellType.String, issue.CellType);
                        Assert.Equal("=2+2", issue.StringCellValue);
                        Assert.Equal(5100d, workbook.GetSheet("工程量依据").GetRow(1).GetCell(6).NumericCellValue);
                        var notes = workbook.GetSheet("核对范围");
                        Assert.Contains("导出 2 张", notes.GetRow(1).GetCell(1).StringCellValue);
                        Assert.Contains("已关闭", notes.GetRow(4).GetCell(1).StringCellValue);
                        Assert.Equal("核对.dwg", notes.GetRow(7).GetCell(1).StringCellValue);
                        Assert.Equal("2026-12-25 18:15:01 +08:00", notes.GetRow(8).GetCell(1).StringCellValue);
                        Assert.Equal("TEXT,MTEXT", notes.GetRow(9).GetCell(1).StringCellValue);
                        Assert.Contains("桥架 关", notes.GetRow(10).GetCell(1).StringCellValue);
                        Assert.Contains("300 mm/格", notes.GetRow(10).GetCell(1).StringCellValue);
                        Assert.Equal("需核对", notes.GetRow(11).GetCell(1).StringCellValue);
                    }
                    finally { workbook.Close(); }
                }
                byte[] before = File.ReadAllBytes(path);
                Assert.Throws<IOException>(Export);
                Assert.Equal(before, File.ReadAllBytes(path));
                Assert.Single(Directory.GetFiles(dir));
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
                if (Directory.Exists(dir)) Directory.Delete(dir);
            }
        }

        [Fact]
        public void LongLedgerComparisonKeepsBothValuesAndHandleOnOneIssueRow()
        {
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".xlsx");
            try
            {
                var row = TraceQuantityTests.Frame();
                row.Frame.Record.Detail = new string('甲', 32766 - "图框记录 ".Length) + "🔧";
                row.Matched.Detail = new string('乙', 32767);
                var frame = TraceQuantityTests.Calculate(row);
                Assert.Equal(1, frame.IssueCount);
                TraceExcelReporter.WriteNew(path, new[] { frame }, new TraceOptions(), 1, "");
                using var input = File.OpenRead(path);
                var book = new XSSFWorkbook(input);
                try
                {
                    var issues = book.GetSheet("问题清单");
                    Assert.Equal(1, issues.LastRowNum);
                    var issue = issues.GetRow(1);
                    Assert.Equal("A1", issue.GetCell(6).StringCellValue);
                    Assert.Equal("说明（续 2）", issues.GetRow(0).GetCell(8).StringCellValue);
                    Assert.StartsWith("🔧", issue.GetCell(7).StringCellValue);
                    Assert.Equal(frame.Parts[0].Note, issue.GetCell(5).StringCellValue
                        + issue.GetCell(7).StringCellValue + issue.GetCell(8).StringCellValue);
                }
                finally { book.Close(); }
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void EmptyOrWrongFileTypeCannotPublish()
        {
            Assert.Throws<ArgumentException>(() =>
                TraceExcelReporter.WriteNew("bad.xls", Array.Empty<TraceFrame>(), new TraceOptions(), 0, ""));
            Assert.Throws<InvalidOperationException>(() =>
                TraceExcelReporter.WriteNew("unused.xlsx", Array.Empty<TraceFrame>(), new TraceOptions(), 0, ""));
        }
    }
}
