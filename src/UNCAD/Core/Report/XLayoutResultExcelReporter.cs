using System;
using System.Globalization;
using System.IO;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Dwg;

namespace UNCAD.Core.Report
{
    /// <summary>
    /// 把 XLAYOUT 结果报告写成独立 xlsx（D-055）：
    /// 清单结果 sheet（导入清单时逐条给出范围/执行/业务完整性与上游来源）+ 排版图框 sheet。
    /// 临时文件+替换的原子写，半写失败不留半个 xlsx。
    /// </summary>
    public static class XLayoutResultExcelReporter
    {
        public static void WriteToFile(XLayoutResultReport report, string filePath)
            => WriteToFile(report, filePath, requireNew: false);

        internal static void WriteToFile(XLayoutResultReport report, string filePath, bool requireNew)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("结果报表路径不能为空。", nameof(filePath));
            ExcelReportWriter.WriteToFile(filePath, () => CreateWorkbook(report), requireNew);
        }

        public static IWorkbook CreateWorkbook(XLayoutResultReport report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            var workbook = new XSSFWorkbook();
            var writer = new ExcelReportWriter(workbook);

            if (report.HasFilterList)
            {
                ISheet sheet = workbook.CreateSheet("清单结果");
                int row = 0;
                writer.Set(sheet.CreateRow(row++), 0, "UNCAD XLAYOUT 清单结果", bold: true);
                writer.Set(sheet.CreateRow(row++), 0, "生成时间: " + report.GeneratedAt.ToString(
                    "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                writer.Set(sheet.GetRow(row - 1), 2, "清单: "
                    + Path.GetFileName(report.FilterSourcePath));
                // XL-009：范围说明——初选图框数 vs 全图核查状态，避免把“找不到”误读成全图不存在。
                writer.Set(sheet.GetRow(row - 1), 4, "范围: " + report.ScopeSummaryText);
                writer.Set(sheet.CreateRow(row++), 0, "机台ID", bold: true);
                writer.Set(sheet.GetRow(row - 1), 1, "回路/设备名称", bold: true);
                // D-057：上游编号列——同机台同名回路靠它认领是哪一条。
                writer.Set(sheet.GetRow(row - 1), 2, "上游编号", bold: true);
                writer.Set(sheet.GetRow(row - 1), 3, "状态", bold: true);
                writer.Set(sheet.GetRow(row - 1), 4, "图框句柄", bold: true);
                writer.Set(sheet.GetRow(row - 1), 5, "备注", bold: true);
                // XL-007/XL-009：执行与业务完整性分列；上游来源显式列出。
                writer.Set(sheet.GetRow(row - 1), 6, "本次执行", bold: true);
                writer.Set(sheet.GetRow(row - 1), 7, "业务完整性", bold: true);
                writer.Set(sheet.GetRow(row - 1), 8, "上游来源", bold: true);
                for (int index = 0; index < report.FilterRows.Count; index++)
                {
                    XLayoutResultListRow item = report.FilterRows[index];
                    IRow current = sheet.CreateRow(row++);
                    writer.Set(current, 0, item.MachineId);
                    writer.Set(current, 1, item.CircuitName);
                    writer.Set(current, 2, item.UpstreamId);
                    writer.Set(current, 3, item.OutcomeText);
                    // 句柄是标识符（含纯数字形态），一律按文本写，防 Excel 数值化。
                    writer.Set(current, 4, item.FrameHandles);
                    writer.Set(current, 5, item.Note);
                    writer.Set(current, 6, item.ExecutionText);
                    writer.Set(current, 7, item.CompletenessText);
                    writer.Set(current, 8, item.UpstreamSource);
                }
                int[] widths = { 20, 26, 18, 14, 22, 40, 18, 14, 22 };
                for (int i = 0; i < widths.Length; i++)
                    sheet.SetColumnWidth(i, widths[i] * 256);
                // 表头在第 2 行（0 标题、1 生成时间），数据从第 3 行起。
                writer.FormatTable(sheet, 2, 2 + report.FilterRows.Count, 9);
            }

            ISheet frames = workbook.CreateSheet("排版图框");
            int frameRow = 0;
            writer.Set(frames.CreateRow(frameRow++), 0, "UNCAD XLAYOUT 排版图框", bold: true);
            writer.Set(frames.CreateRow(frameRow++), 0, "生成时间: " + report.GeneratedAt.ToString(
                "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            writer.Set(frames.CreateRow(frameRow++), 0, "机台ID", bold: true);
            writer.Set(frames.GetRow(frameRow - 1), 1, "回路/设备名称", bold: true);
            writer.Set(frames.GetRow(frameRow - 1), 2, "上游编号", bold: true);
            writer.Set(frames.GetRow(frameRow - 1), 3, "图框句柄", bold: true);
            writer.Set(frames.GetRow(frameRow - 1), 4, "备注", bold: true);
            // XL-007：上游编号来源（图框记录 / 台账 / 一致 / 冲突）。
            writer.Set(frames.GetRow(frameRow - 1), 5, "上游来源", bold: true);
            for (int index = 0; index < report.FrameRows.Count; index++)
            {
                XLayoutResultFrameRow item = report.FrameRows[index];
                IRow current = frames.CreateRow(frameRow++);
                writer.Set(current, 0, item.MachineId);
                writer.Set(current, 1, item.CircuitName);
                writer.Set(current, 2, item.UpstreamId);
                writer.Set(current, 3, item.FrameHandle);
                writer.Set(current, 4, item.Note);
                writer.Set(current, 5, item.UpstreamSource);
            }
            int[] frameWidths = { 20, 26, 18, 22, 40, 24 };
            for (int i = 0; i < frameWidths.Length; i++)
                frames.SetColumnWidth(i, frameWidths[i] * 256);
            writer.FormatTable(frames, 2, 2 + report.FrameRows.Count, 6);
            return workbook;
        }
    }
}
