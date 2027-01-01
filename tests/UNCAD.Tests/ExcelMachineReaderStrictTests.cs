using System;
using System.IO;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Excel;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class ExcelMachineReaderStrictTests
    {
        [Fact]
        public void DuplicateErrorUsesFieldOrderEvenOnASparseCoverSheet()
        {
            var workbook = new XSSFWorkbook();
            try
            {
                var header = workbook.CreateSheet("封面").CreateRow(0);
                header.CreateCell(0).SetCellValue("U_批次");
                header.CreateCell(2).SetCellValue("u_批 次");
                header.CreateCell(15).SetCellValue("U_机台ID");
                header.CreateCell(80).SetCellValue(" u_\t机台id ");
                var error = Assert.Throws<InvalidDataException>(
                    () => ExcelMachineReader.ReadAll(workbook));
                Assert.Equal("工作表“封面”存在重复字段“U_机台ID”。", error.Message);
            }
            finally { workbook.Close(); }
        }

        [Fact]
        public void HeaderBindingsAreLocalToOneRowAndOneRead()
        {
            var workbook = new XSSFWorkbook();
            try
            {
                var sheet = workbook.CreateSheet("台账");
                sheet.CreateRow(0).CreateCell(0).SetCellValue("U_机台ID");
                var header = sheet.CreateRow(50);
                string[] names = {
                    "U_区域", "U_设备楼层", "U_设备轴位", "U_上游编号", "U_上游楼层",
                    "U_上游轴位", "U_配电信息", "U_电缆型号", "U_上游类型", "回路 名称"
                };
                for (int i = 0; i < names.Length; i++) header.CreateCell(i).SetCellValue(names[i]);
                header.CreateCell(79).SetCellValue(" U_机 台id ");
                var row = sheet.CreateRow(52);
                row.CreateCell(9).SetCellValue("C1");
                row.CreateCell(46).SetCellValue("M2");
                row.CreateCell(79).SetCellValue("M1");
                var first = Assert.Single(ExcelMachineReader.ReadAll(workbook));
                Assert.Equal("M1", first.MachineId);
                Assert.Equal(53, first.ExcelRow);

                header.GetCell(79).SetCellValue("旧列");
                header.CreateCell(46).SetCellValue("U_机台ID");
                Assert.Equal("M2", Assert.Single(ExcelMachineReader.ReadAll(workbook)).MachineId);
            }
            finally { workbook.Close(); }
        }

        [Fact]
        public void LegacyColumnsAreRejectedInsteadOfUsedAsFallback()
        {
            var workbook = new XSSFWorkbook();
            var sheet = workbook.CreateSheet("旧表");
            sheet.CreateRow(0).CreateCell(0).SetCellValue("机台ID");
            sheet.GetRow(0).CreateCell(1).SetCellValue("回路名称");
            sheet.CreateRow(1).CreateCell(0).SetCellValue("OLD");
            sheet.GetRow(1).CreateCell(1).SetCellValue("旧回路");
            try
            {
                Assert.Throws<InvalidDataException>(() => ExcelMachineReader.ReadAll(workbook));
            }
            finally { workbook.Close(); }
        }

        [Fact]
        public void UnifiedColumnsWinWhenLegacyColumnsAreAlsoPresent()
        {
            var workbook = new XSSFWorkbook();
            var sheet = workbook.CreateSheet("机台数据");
            string[] headers = {
                "机台ID", "回路名称", "U_区域", "U_机台ID", "U_设备楼层", "U_设备轴位",
                "U_上游编号", "U_上游楼层", "U_上游轴位", "U_配电信息", "U_电缆型号",
                "U_上游类型", "U_厂务开关" };
            string[] values = {
                "OLD-ID", "正常回路", "ETCH", "NEW-ID", "2F", "54/W", "UP-01", "1F",
                "54/X", "N208V 3P4W 3P400A", "3*2.5", "母线插接口", "1P20A" };
            var header = sheet.CreateRow(0);
            var row = sheet.CreateRow(1);
            for (int index = 0; index < headers.Length; index++)
            {
                header.CreateCell(index).SetCellValue(headers[index]);
                row.CreateCell(index).SetCellValue(values[index]);
            }
            try
            {
                MachineRow result = Assert.Single(ExcelMachineReader.ReadAll(workbook));
                Assert.Equal("NEW-ID", result.MachineId);
                Assert.Equal("ETCH", result.Region);
                Assert.Equal("3*2.5", result.Cable);
                Assert.Equal("母线插接口", result.Next);
            }
            finally { workbook.Close(); }
        }

        [Fact]
        public void DuplicateCircuitHeadersUseLeftmostColumn()
        {
            var workbook = new XSSFWorkbook();
            var sheet = workbook.CreateSheet("机台数据");
            string[] headers = {
                "回路名称", "回路名称", "U_区域", "U_机台ID", "U_设备楼层", "U_设备轴位",
                "U_上游编号", "U_上游楼层", "U_上游轴位", "U_配电信息", "U_电缆型号",
                "U_上游类型"
            };
            string[] values = {
                "前面的回路", "后面的复制回路", "ETCH", "M01", "2F", "54/W", "UP-01", "2F",
                "54/X", "N208V 3P4W 3P400A", "3*2.5", "母线插接口"
            };
            var header = sheet.CreateRow(0);
            var row = sheet.CreateRow(1);
            for (int index = 0; index < headers.Length; index++)
            {
                header.CreateCell(index).SetCellValue(headers[index]);
                row.CreateCell(index).SetCellValue(values[index]);
            }
            try
            {
                MachineRow result = Assert.Single(ExcelMachineReader.ReadAll(workbook));
                Assert.Equal("前面的回路", result.CircuitName);
            }
            finally { workbook.Close(); }
        }

        [Fact]
        public void ReadAllWithDiagnostics_ReportsRowsWithCircuitButNoMachineId()
        {
            var workbook = new XSSFWorkbook();
            var sheet = workbook.CreateSheet("机台数据");
            string[] headers = {
                "U_区域", "U_机台ID", "回路名称", "U_设备楼层", "U_设备轴位",
                "U_上游编号", "U_上游楼层", "U_上游轴位", "U_配电信息",
                "U_电缆型号", "U_上游类型"
            };
            var header = sheet.CreateRow(0);
            for (int index = 0; index < headers.Length; index++)
                header.CreateCell(index).SetCellValue(headers[index]);

            var valid = sheet.CreateRow(1);
            valid.CreateCell(0).SetCellValue("ETCH");
            valid.CreateCell(1).SetCellValue("M01");
            valid.CreateCell(2).SetCellValue("有效回路");

            var missingIdentity = sheet.CreateRow(2);
            missingIdentity.CreateCell(2).SetCellValue("新增回路");

            var deleted = sheet.CreateRow(3);
            deleted.CreateCell(2).SetCellValue("已删除回路");
            var strikeFont = workbook.CreateFont();
            strikeFont.IsStrikeout = true;
            var strikeStyle = workbook.CreateCellStyle();
            strikeStyle.SetFont(strikeFont);
            deleted.GetCell(2).CellStyle = strikeStyle;

            try
            {
                MachineWorkbookReadResult result =
                    ExcelMachineReader.ReadAllWithDiagnostics(workbook);

                Assert.Single(result.Rows);
                Assert.Equal(1, result.MissingMachineIdRowCount);
                Assert.Equal(new[] { 3 }, result.MissingMachineIdRowNumbers);
            }
            finally { workbook.Close(); }
        }
    }
}
