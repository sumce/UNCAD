using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Stat;

namespace UNCAD.Core.Report
{
    /// <summary>Writes the XSTS circuit coverage report to a standalone xlsx file.</summary>
    public static class XstsExcelReporter
    {
        public static void WriteToFile(XstsReport report, string filePath)
            => WriteToFile(report, filePath, requireNew: false);

        internal static void WriteToFile(XstsReport report, string filePath, bool requireNew)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("统计报表路径不能为空。", nameof(filePath));
            ExcelReportWriter.WriteToFile(filePath, () => CreateWorkbook(report), requireNew);
        }

        public static IWorkbook CreateWorkbook(XstsReport report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            var workbook = new XSSFWorkbook();
            var writer = new ExcelReportWriter(workbook);
            ISheet sheet = workbook.CreateSheet("回路统计");
            int row = 0;
            writer.Set(sheet.CreateRow(row++), 0, "UNCAD XSTS 机台回路统计", bold: true);
            writer.Set(sheet.CreateRow(row++), 0, "生成时间: " + DateTime.Now.ToString(
                "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            writer.Set(sheet.CreateRow(row++), 0, "框选图框数量");
            writer.Set(sheet.GetRow(row - 1), 1, report.FrameCount);
            writer.Set(sheet.GetRow(row - 1), 2, "机台数量");
            writer.Set(sheet.GetRow(row - 1), 3, report.Machines.Count);
            writer.Set(sheet.CreateRow(row++), 0, "回路基准状态");
            writer.Set(sheet.GetRow(row - 1), 1, ExpectedStatusText(report));
            writer.Set(sheet.GetRow(row - 1), 2, report.ExpectedDataDetail);
            writer.Set(sheet.CreateRow(row++), 0, "机台 ID", bold: true);
            writer.Set(sheet.GetRow(row - 1), 1, "批次", bold: true);
            writer.Set(sheet.GetRow(row - 1), 2, "序号", bold: true);
            writer.Set(sheet.GetRow(row - 1), 3, "已选回路", bold: true);
            writer.Set(sheet.GetRow(row - 1), 4, "应有回路", bold: true);
            writer.Set(sheet.GetRow(row - 1), 5, "缺少回路", bold: true);
            writer.Set(sheet.GetRow(row - 1), 6, "多出回路", bold: true);
            // D-057：同名回路口径——重复图框与“同名回路待确认”单列，追加在
            // 既有列之后，老列位不变（现场对这张表做 VLOOKUP）。
            writer.Set(sheet.GetRow(row - 1), 7, "重复图框", bold: true);
            writer.Set(sheet.GetRow(row - 1), 8, "待确认", bold: true);
            foreach (XstsMachineSummary item in report.Machines)
            {
                IRow current = sheet.CreateRow(row++);
                writer.Set(current, 0, item.MachineId);
                writer.Set(current, 1, item.Batch);
                writer.Set(current, 2, item.Seq);
                writer.Set(current, 3, item.SelectedCircuitCount);
                if (item.ExpectedDataAvailable) writer.Set(current, 4, item.ExpectedCircuitCount);
                else writer.Set(current, 4, item.ExpectedCircuitText);
                writer.Set(current, 5, item.MissingText);
                writer.Set(current, 6, item.UnexpectedText);
                writer.Set(current, 7, item.DuplicateFrameCount);
                writer.Set(current, 8, item.UnresolvedCircuitCount);
            }
            writer.Set(sheet.CreateRow(row++), 0, "合计", bold: true);
            writer.Set(sheet.GetRow(row - 1), 3, report.SelectedCircuitCount);
            if (report.ExpectedDataAvailable && !report.HasUnknownMachineBaseline)
                writer.Set(sheet.GetRow(row - 1), 4, report.ExpectedCircuitCount);
            else writer.Set(sheet.GetRow(row - 1), 4, report.ExpectedCircuitText);
            writer.Set(sheet.GetRow(row - 1), 5, report.MissingCircuitText);
            writer.Set(sheet.GetRow(row - 1), 6, report.UnexpectedCircuitText);
            writer.Set(sheet.GetRow(row - 1), 7, report.DuplicateFrameCount);
            writer.Set(sheet.GetRow(row - 1), 8, report.UnresolvedCircuitCount);

            ISheet frames = workbook.CreateSheet("图框明细");
            IRow frameHeader = frames.CreateRow(0);
            bool hasReferenceCable = report.Frames.Any(item =>
                !string.IsNullOrWhiteSpace(item?.ReferenceCableMeters));
            // D-057：图框明细加“上游编号”列——同机台同名回路靠它分行认领；
            // 仅当台账存在 U_电缆长度（领线长度）时追加末尾参考列，无数据时保持原列位不变。
            IEnumerable<string> baseColumns = new[] { "机台 ID", "回路名称", "上游编号", "图框ID" }
                .Concat(report.MaterialColumns.SelectMany(column =>
                    new[] { column.ModelHeader, column.QuantityHeader }));
            string[] frameColumns = (hasReferenceCable
                ? baseColumns.Concat(new[] { "领线长度(m)" })
                : baseColumns).ToArray();
            ICellStyle frameHeaderStyle = writer.CreateWrappedHeaderStyle();
            frameHeader.HeightInPoints = 36;
            for (int index = 0; index < frameColumns.Length; index++)
            {
                writer.Set(frameHeader, index, frameColumns[index], bold: true);
                frameHeader.GetCell(index).CellStyle = frameHeaderStyle;
            }
            IDrawing frameNotes = frames.CreateDrawingPatriarch();
            ICreationHelper helper = workbook.GetCreationHelper();
            for (int index = 0; index < report.Frames.Count; index++)
            {
                XstsFrameDetail item = report.Frames[index];
                IRow frameRow = frames.CreateRow(index + 1);
                writer.Set(frameRow, 0, item.MachineId);
                writer.Set(frameRow, 1, item.CircuitName);
                writer.Set(frameRow, 2, item.UpstreamId);
                // Handles are identifiers, including digit-only ones; keep them as text.
                writer.Set(frameRow, 3, item.FrameHandle);
                for (int column = 0; column < item.Cells.Count; column++)
                {
                    XstsFrameItem material = item.Cells[column];
                    int modelColumn = 4 + column * 2;
                    writer.Set(frameRow, modelColumn, material?.Model ?? "");
                    writer.Set(frameRow, modelColumn + 1, material?.Quantity ?? "");
                    if (material == null) continue;
                    IClientAnchor anchor = helper.CreateClientAnchor();
                    anchor.Col1 = modelColumn;
                    anchor.Col2 = modelColumn + 4;
                    anchor.Row1 = index + 1;
                    anchor.Row2 = index + 11;
                    IComment note = frameNotes.CreateCellComment(anchor);
                    note.Author = "UNCAD";
                    note.String = helper.CreateRichTextString(material.DetailText);
                    frameRow.GetCell(modelColumn).CellComment = note;
                }
                if (hasReferenceCable)
                {
                    writer.Set(frameRow, 4 + report.MaterialColumns.Count * 2,
                        item.ReferenceCableMeters);
                }
                frameRow.HeightInPoints = 32;
            }
            int[] identityWidths = { 18, 24, 18, 14 };
            int trailingRefColumn = hasReferenceCable ? frameColumns.Length - 1 : -1;
            for (int index = 0; index < frameColumns.Length; index++)
                frames.SetColumnWidth(index, (index < 4 ? identityWidths[index]
                    : index == trailingRefColumn ? 16
                    : (index - 4) % 2 == 0 ? 38 : 18) * 256);
            writer.FormatTable(frames, 0, report.Frames.Count, frameColumns.Length, frozenColumns: 4);

            ISheet issues = workbook.CreateSheet("异常图框");
            IRow issueHeader = issues.CreateRow(0);
            writer.Set(issueHeader, 0, "图框ID", bold: true);
            writer.Set(issueHeader, 1, "机台 ID", bold: true);
            writer.Set(issueHeader, 2, "回路名称", bold: true);
            writer.Set(issueHeader, 3, "问题", bold: true);
            for (int index = 0; index < report.Issues.Count; index++)
            {
                XstsFrameIssue issue = report.Issues[index];
                IRow issueRow = issues.CreateRow(index + 1);
                writer.Set(issueRow, 0, issue.FrameIdText);
                writer.Set(issueRow, 1, issue.MachineId);
                writer.Set(issueRow, 2, issue.CircuitName);
                writer.Set(issueRow, 3, issue.Description);
            }
            for (int i = 0; i < 9; i++)
                sheet.SetColumnWidth(i, (i >= 5 && i <= 6 ? 38 : i == 0 ? 18 : 14) * 256);
            for (int i = 0; i < 4; i++) issues.SetColumnWidth(i, (i == 3 ? 42 : 18) * 256);
            writer.FormatTable(sheet, 4, 4 + report.Machines.Count, 9);
            writer.FormatTable(issues, 0, issues.LastRowNum, 4);
            return workbook;
        }

        private static string ExpectedStatusText(XstsReport report)
        {
            switch (report.ExpectedDataStatus)
            {
                case XstsExpectedDataStatus.Available:
                    return report.HasUnknownMachineBaseline
                        ? "已读取，但部分机台不存在于基准"
                        : "已读取";
                case XstsExpectedDataStatus.NotConfigured: return "未配置，无法判断缺少回路";
                case XstsExpectedDataStatus.FileNotFound: return "文件不存在，无法判断缺少回路";
                default: return "读取失败，无法判断缺少回路";
            }
        }
    }
}
