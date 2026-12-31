using System;
using NPOI.SS.UserModel;
using NPOI.SS.Util;
using NPOI.XSSF.UserModel;

namespace UNCAD.Core.Excel
{
    // NPOI 2.5.6 写盘时会沿用模板的 dimension 或默认 A1，导致流式读取截断。
    internal static class XlsxSheetDimensions
    {
        internal static void Update(IWorkbook workbook)
        {
            for (int index = 0; index < workbook.NumberOfSheets; index++)
            {
                if (workbook.GetSheetAt(index) is not XSSFSheet sheet) continue;
                var worksheet = sheet.GetCTWorksheet();
                worksheet.dimension ??= new();
                worksheet.dimension.@ref = UsedRange(sheet);
            }
        }

        private static string UsedRange(XSSFSheet sheet)
        {
            int top = int.MaxValue, left = int.MaxValue, bottom = -1, right = -1;

            // 只遍历实际存在的行。保留有样式的空单元格，跳过没有单元格的空行。
            foreach (IRow row in sheet)
            {
                int first = row.FirstCellNum;
                if (first < 0) continue;
                Include(row.RowNum, row.RowNum, first, row.LastCellNum - 1);
            }
            for (int index = 0; index < sheet.NumMergedRegions; index++)
            {
                CellRangeAddress area = sheet.GetMergedRegion(index);
                Include(area.FirstRow, area.LastRow, area.FirstColumn, area.LastColumn);
            }
            return bottom < 0 ? "A1" : new CellRangeAddress(top, bottom, left, right).FormatAsString();

            void Include(int firstRow, int lastRow, int firstColumn, int lastColumn)
            {
                top = Math.Min(top, firstRow);
                bottom = Math.Max(bottom, lastRow);
                left = Math.Min(left, firstColumn);
                right = Math.Max(right, lastColumn);
            }
        }
    }
}
