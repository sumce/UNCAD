using System;
using System.IO;
using NPOI.SS.UserModel;
using NPOI.SS.Util;
using UNCAD.Core.Excel;
using UNCAD.Core.IO;

namespace UNCAD.Core.Report
{
    /// <summary>
    /// Shared mechanics for standalone reports, not transactional workbook updates.
    /// Styles belong to one workbook only.
    /// </summary>
    internal sealed class ExcelReportWriter
    {
        private readonly IWorkbook _workbook;
        private readonly ICellStyle _bodyStyle;
        private readonly ICellStyle _boldStyle;

        internal ExcelReportWriter(IWorkbook workbook)
        {
            _workbook = workbook;
            _bodyStyle = workbook.CreateCellStyle();
            _bodyStyle.WrapText = true;
            _bodyStyle.VerticalAlignment = VerticalAlignment.Top;
            IFont font = workbook.CreateFont();
            font.IsBold = true;
            _boldStyle = workbook.CreateCellStyle();
            _boldStyle.SetFont(font);
        }

        internal ICellStyle CreateWrappedHeaderStyle()
        {
            ICellStyle style = _workbook.CreateCellStyle();
            style.CloneStyleFrom(_boldStyle);
            style.WrapText = true;
            return style;
        }

        internal void Set(IRow row, int index, string value, bool bold = false)
        {
            ICell cell = row.CreateCell(index);
            cell.SetCellValue(value ?? "");
            if (bold) cell.CellStyle = _boldStyle;
        }

        internal void Set(IRow row, int index, int value)
        {
            row.CreateCell(index).SetCellValue(value);
        }

        internal void FormatTable(ISheet sheet, int headerRow, int lastDataRow,
            int columns, int frozenColumns = 0)
        {
            sheet.CreateFreezePane(frozenColumns, headerRow + 1);
            if (lastDataRow > headerRow)
                sheet.SetAutoFilter(new CellRangeAddress(headerRow, lastDataRow, 0, columns - 1));
            for (int row = headerRow + 1; row <= lastDataRow; row++)
            {
                IRow current = sheet.GetRow(row);
                if (current == null) continue;
                foreach (ICell cell in current.Cells) cell.CellStyle = _bodyStyle;
            }
        }

        // Preserve the same-directory staging and existing replacement policy.
        internal static void WriteToFile(string filePath, Func<IWorkbook> createWorkbook, bool requireNew = false)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            IWorkbook workbook = createWorkbook();
            string temporary = filePath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                XlsxSheetDimensions.Update(workbook);
                using (var stream = new FileStream(temporary, FileMode.Create,
                    FileAccess.Write, FileShare.Read)) workbook.Write(stream);
                if (requireNew) AtomicFileWriter.PublishNew(filePath, temporary);
                else AtomicFileWriter.Replace(filePath, temporary);
            }
            catch
            {
                FileCleanup.TryDelete(temporary);
                throw;
            }
            finally { workbook.Close(); }
        }
    }
}
