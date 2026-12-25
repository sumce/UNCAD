using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Stat;
using UNCAD.Core.Trace;

namespace UNCAD.Core.Report
{
    /// <summary>随扫描冻结统计口径，不记录图纸目录、工作簿地址或搜索关键字。</summary>
    internal sealed class TraceReportContext
    {
        internal TraceReportContext(string drawing, DateTimeOffset started, string sources,
            StatCalculationOptions calculation, double mmPerGrid, bool reserveAuto)
        {
            Drawing = Path.GetFileName(drawing);
            Started = started.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
            Sources = string.IsNullOrEmpty(sources) ? "未启用文字和标注" : sources;
            string State(bool enabled) => enabled ? "开" : "关";
            Criteria = $"电缆 {State(calculation.IncludeCable)}，桥架 {State(calculation.IncludeBridge)}，"
                + $"线管 {State(calculation.IncludeConduit)}，自动识别设备预留 {State(reserveAuto)}，"
                + TraceNumbers.Format(mmPerGrid > 0 ? mmPerGrid : 250d) + " mm/格";
        }

        internal string Drawing { get; }
        internal string Started { get; }
        internal string Sources { get; }
        internal string Criteria { get; }
    }

    /// <summary>导出用户所见的筛选范围，所有文本写成字符串，数值与不可比较的空格分开。</summary>
    internal static class TraceExcelReporter
    {
        internal static void WriteNew(string path, IReadOnlyList<TraceFrame> frames, TraceOptions options,
            int scannedCount, string notice, TraceReportContext context = null, TraceMode mode = TraceMode.All)
        {
            if (string.IsNullOrWhiteSpace(path) || !string.Equals(Path.GetExtension(path), ".xlsx",
                StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("请使用 .xlsx 扩展名。");
            if (frames == null || frames.Count == 0)
                throw new InvalidOperationException("当前筛选没有图框。");
            if (File.Exists(path)) throw new IOException("该文件已存在，请更换文件名。");
            ExcelReportWriter.WriteToFile(path, () => Build(frames, options, scannedCount, notice, context, mode), requireNew: true);
        }

        private static IWorkbook Build(IReadOnlyList<TraceFrame> frames, TraceOptions options,
            int scannedCount, string notice, TraceReportContext context, TraceMode mode)
        {
            var book = new XSSFWorkbook();
            try
            {
                var writer = new ExcelReportWriter(book);
                ISheet NewTable(string name, string[] fields, int[] widths)
                {
                    var sheet = book.CreateSheet(name);
                    var header = sheet.CreateRow(0);
                    header.HeightInPoints = 24;
                    for (int i = 0; i < fields.Length; i++)
                    {
                        writer.Set(header, i, fields[i], bold: true);
                        sheet.SetColumnWidth(i, widths[i] * 256);
                    }
                    return sheet;
                }

                var summary = NewTable("图框对比", new[] { "机台", "回路", "上游", "图框句柄", "对比结果",
                    "上次实测 (m)", "本次实测 (m)", "实测差 (m)", "上次合计 (m)", "预计合计 (m)", "合计差 (m)",
                    "核对项数", "计算依据", "上次更新 (UTC)", "台账差异数" },
                    new[] { 18, 22, 18, 14, 17, 17, 17, 16, 17, 17, 16, 13, 66, 30, 15 });
                var issues = NewTable("问题清单", new[] { "机台", "回路", "上游", "图框句柄", "核对项",
                    "说明", "对象 / 线段" }, new[] { 18, 22, 18, 14, 24, 74, 22 });
                var sources = NewTable("工程量依据", new[] { "机台", "回路", "上游", "图框句柄", "类别",
                    "项目", "数量 (mm)", "来源", "对象句柄", "线段" },
                    new[] { 18, 22, 18, 14, 12, 29, 16, 55, 15, 15 });

                IRow Add(ISheet sheet, TraceFrame frame)
                {
                    var row = sheet.CreateRow(sheet.LastRowNum + 1);
                    writer.Set(row, 0, frame.Machine);
                    writer.Set(row, 1, frame.Circuit);
                    writer.Set(row, 2, frame.Upstream);
                    writer.Set(row, 3, frame.Handle);
                    return row;
                }
                void Number(IRow row, int index, double? value)
                {
                    if (value.HasValue) row.CreateCell(index).SetCellValue(value.Value);
                }
                // 两个合法的台账字段拼成差异说明后可能超长。续列保留原文，不增加核对项或重复计量。
                void Note(IRow row, int index, string value, int firstExtraColumn)
                {
                    int limit = NPOI.SS.SpreadsheetVersion.EXCEL2007.MaxTextLength;
                    value ??= "";
                    int offset = 0, column = index;
                    while (value.Length - offset > limit)
                    {
                        int size = char.IsHighSurrogate(value[offset + limit - 1]) ? limit - 1 : limit;
                        writer.Set(row, column, value.Substring(offset, size));
                        offset += size;
                        column = column == index ? firstExtraColumn : column + 1;
                        var header = row.Sheet.GetRow(0);
                        if (header.GetCell(column) == null)
                        {
                            string title = header.GetCell(index).StringCellValue;
                            writer.Set(header, column, $"{title}（续 {column - firstExtraColumn + 1}）", bold: true);
                            row.Sheet.SetColumnWidth(column, row.Sheet.GetColumnWidth(index));
                        }
                    }
                    writer.Set(row, column, value.Substring(offset));
                }
                foreach (var f in frames)
                {
                    var row = Add(summary, f);
                    writer.Set(row, 4, f.Comparison);
                    Number(row, 5, f.PreviousMeasured);
                    Number(row, 6, f.Measured);
                    Number(row, 7, f.MeasuredDelta);
                    Number(row, 8, f.PreviousTotal);
                    Number(row, 9, f.Total);
                    Number(row, 10, f.TotalDelta);
                    writer.Set(row, 11, f.IssueCount);
                    writer.Set(row, 12, f.Breakdown);
                    writer.Set(row, 13, f.LastUpdated);
                    writer.Set(row, 14, f.FieldDifferences);
                    foreach (var part in f.Parts)
                    {
                        if (part.IsIssue)
                        {
                            var issue = Add(issues, f);
                            writer.Set(issue, 4, part.Kind == TraceKind.Field ? "台账差异 · " + part.Title : part.Title);
                            Note(issue, 5, part.Note, 7);
                            writer.Set(issue, 6, part.Source);
                        }
                        else
                        {
                            var source = Add(sources, f);
                            writer.Set(source, 4, part.Category);
                            writer.Set(source, 5, part.Title);
                            Number(source, 6, part.Millimeters);
                            Note(source, 7, part.Note, 10);
                            writer.Set(source, 8, part.Handle);
                            writer.Set(source, 9, part.Line);
                        }
                    }
                }
                foreach (var sheet in new[] { summary, issues, sources })
                    writer.FormatTable(sheet, 0, sheet.LastRowNum, sheet.GetRow(0).LastCellNum, 2);

                var notes = NewTable("核对范围", new[] { "项目", "说明" }, new[] { 25, 100 });
                void Context(string label, string value)
                {
                    var line = notes.CreateRow(notes.LastRowNum + 1);
                    writer.Set(line, 0, label);
                    writer.Set(line, 1, value);
                }
                Context("筛选范围", $"本次扫描 {scannedCount} 张，导出 {frames.Count} 张，其中 {frames.Count(f => f.CableChanged)} 张电缆长度有变化，{frames.Count(f => f.FieldDifferences > 0)} 张有台账差异。");
                Context("变化阈值", TraceNumbers.Format(options.DeltaMm) + " mm，实测或含预留合计的差额达到阈值即列入变化。");
                Context("台账差异", "仅比较图框记录与配对台账行中均有值的区域、配电信息、序号、上游类型、轴位、楼层和设施开关。");
                Context("线路检查", options.CheckRoutes ? "已开启，线路问题仅供核对。" : "已关闭，未检查漏标、孤立标注、断口和轴位。");
                Context("空白数值", "缺少可信数据或未测量。电缆合计为预估，提交数值以 U1U 确认结果为准。");
                Context("提示", notice ?? "");
                if (context != null)
                {
                    Context("图纸", context.Drawing);
                    Context("扫描开始时间", context.Started);
                    Context("统计对象", context.Sources);
                    Context("统计设置", context.Criteria);
                    Context("导出视图", mode switch
                    {
                        TraceMode.Changes => "有变化", TraceMode.Issues => "需核对",
                        TraceMode.Unknown => "缺少对比", _ => "全部"
                    });
                }
                writer.FormatTable(notes, 0, notes.LastRowNum, 2);
                return book;
            }
            catch
            {
                book.Close();
                throw;
            }
        }
    }
}
