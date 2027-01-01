using System;
using System.IO;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Dwg;
using UNCAD.Core.Report;
using UNCAD.Core.Stat;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class ExcelReportWriterTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RoundTrip_StylesAreBoundedAndTableContractSurvives(bool xsts)
        {
            string directory = Path.Combine(Path.GetTempPath(), "uncad_report_" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(directory, "report.xlsx");
            try
            {
                Write(xsts, 0, path);
                int emptyStyles;
                using (var input = File.OpenRead(path))
                {
                    var workbook = new XSSFWorkbook(input);
                    try
                    {
                        emptyStyles = workbook.NumCellStyles;
                        var sheet = (XSSFSheet)workbook.GetSheet(xsts ? "图框明细" : "排版图框");
                        Assert.Null(sheet.GetCTWorksheet().autoFilter);
                        Assert.Equal(xsts ? "A1:D1" : "A1:F3", sheet.GetCTWorksheet().dimension.@ref);
                        Assert.True(sheet.PaneInformation.IsFreezePane());
                    }
                    finally { workbook.Close(); }
                }

                Write(xsts, 512, path);
                using (var input = File.OpenRead(path))
                {
                    var workbook = new XSSFWorkbook(input);
                    try
                    {
                        Assert.Equal(emptyStyles, (int)workbook.NumCellStyles);
                        Assert.True(workbook.NumCellStyles < 10);
                        var sheet = (XSSFSheet)workbook.GetSheet(xsts ? "图框明细" : "排版图框");
                        int header = xsts ? 0 : 2;
                        Assert.Equal(header + 512, sheet.LastRowNum);
                        Assert.Equal(header + 1, sheet.PaneInformation.HorizontalSplitPosition);
                        Assert.Equal(xsts ? 4 : 0, sheet.PaneInformation.VerticalSplitPosition);
                        // XLAYOUT 排版图框 sheet 在 XL-007 追加“上游来源”列（5→6 列）。
                        Assert.Equal(xsts ? "A1:D513" : "A3:F515", sheet.GetCTWorksheet().autoFilter.@ref);
                        Assert.Equal(xsts ? "A1:D513" : "A1:F515", sheet.GetCTWorksheet().dimension.@ref);
                        var title = sheet.GetRow(header).GetCell(0);
                        Assert.True(title.CellStyle.GetFont(workbook).IsBold);
                        Assert.Equal(xsts, title.CellStyle.WrapText);
                        var first = sheet.GetRow(header + 1).GetCell(3);
                        var last = sheet.GetRow(header + 512).GetCell(3);
                        Assert.Equal(CellType.String, first.CellType);
                        Assert.Equal("001234", first.StringCellValue);
                        Assert.Equal(first.CellStyle.Index, last.CellStyle.Index);
                        Assert.True(first.CellStyle.WrapText);
                        Assert.Equal(VerticalAlignment.Top, first.CellStyle.VerticalAlignment);
                        Assert.False(first.CellStyle.GetFont(workbook).IsBold);
                        Assert.Equal("", sheet.GetRow(header + 1).GetCell(2).StringCellValue);
                    }
                    finally { workbook.Close(); }
                }
                Assert.Single(Directory.GetFiles(directory));
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void LockedDestination_PreservesPreviousReportAndRemovesTemporaryFile(bool xsts)
        {
            string directory = Path.Combine(Path.GetTempPath(), "uncad_report_" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(directory, "report.xlsx");
            try
            {
                Write(xsts, 1, path);
                byte[] original = File.ReadAllBytes(path);
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.ThrowsAny<IOException>(() => Write(xsts, 2, path));
                }
                Assert.Equal(original, File.ReadAllBytes(path));
                Assert.Single(Directory.GetFiles(directory));
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }

        private static void Write(bool xsts, int rows, string path)
        {
            if (xsts)
            {
                var report = new XstsReport { FrameCount = rows };
                for (int i = 0; i < rows; i++)
                    report.Frames.Add(new XstsFrameDetail
                    {
                        MachineId = "M1", CircuitName = "A",
                        UpstreamId = null, FrameHandle = "001234"
                    });
                XstsExcelReporter.WriteToFile(report, path);
            }
            else
            {
                var report = new XLayoutResultReport { HasFilterList = true };
                for (int i = 0; i < rows; i++)
                    report.FrameRows.Add(new XLayoutResultFrameRow
                    {
                        MachineId = "M1", CircuitName = "A",
                        UpstreamId = null, FrameHandle = "001234"
                    });
                XLayoutResultExcelReporter.WriteToFile(report, path);
            }
        }
    }
}
