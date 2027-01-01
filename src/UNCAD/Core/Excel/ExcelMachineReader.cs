using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Text;

namespace UNCAD.Core.Excel
{
    public sealed class MachineRow
    {
        // Only the SQLite snapshot uses this value to restore workbook order
        // after a large machine-ID query is split into parameter-safe batches.
        // It is not an input field and is intentionally not shown in ToString().
        internal int SourceRow { get; set; }

        // Excel provenance is independent of the filtered, zero-based SQLite ordinal.
        // Before this metadata was stored there was no way to reconstruct it.
        internal string SheetName { get; set; }
        internal int ExcelRow { get; set; }
        internal string LedgerLocation => ExcelRow > 0 && !string.IsNullOrWhiteSpace(SheetName)
            ? $"工作表“{SheetName}”台账第 {ExcelRow} 行" : "本地台账（工作表或物理行未知）";

        public string Region { get; set; }
        public string MachineId { get; set; }
        public string CircuitName { get; set; }
        public string Batch { get; set; }
        public string Cable { get; set; }
        public string Fr { get; set; }
        public string Detail { get; set; }
        public string Seq { get; set; }
        public string Dia { get; set; }
        public string Next { get; set; }
        public string DownstreamAxis { get; set; }
        public string UpstreamAxis { get; set; }
        public string DeviceFloor { get; set; }
        public string PanelFloor { get; set; }
        public string FacilitySwitch { get; set; }
        /// <summary>U_电缆长度（领线长度，可选列）：仅在 GUI 与导出中作为参考显示，不参与 BOQ 算量。</summary>
        public string CableLength { get; set; }

        public override string ToString()
        {
            return MachineId + " | " + CircuitName + " | 批次:" + Batch
                + " | 电缆:" + Cable + (string.IsNullOrWhiteSpace(CableLength) ? "" : " | 领线:" + CableLength)
                + " | " + Detail + " | 序号:" + Seq + " | 软管" + Dia
                + " | NEXT:" + Next + " | 下游轴位:" + DownstreamAxis
                + " | 上游轴位:" + UpstreamAxis;
        }
    }

    internal sealed class MachineWorkbookReadResult
    {
        internal MachineWorkbookReadResult(List<MachineRow> rows,
            int missingMachineIdRowCount, IReadOnlyList<int> missingMachineIdRowNumbers,
            IReadOnlyList<string> duplicateCircuitKeyNotes = null)
        {
            Rows = rows ?? new List<MachineRow>();
            MissingMachineIdRowCount = missingMachineIdRowCount;
            MissingMachineIdRowNumbers = missingMachineIdRowNumbers
                ?? Array.Empty<int>();
            DuplicateCircuitKeyNotes = duplicateCircuitKeyNotes
                ?? Array.Empty<string>();
        }

        internal List<MachineRow> Rows { get; }
        internal int MissingMachineIdRowCount { get; }
        internal IReadOnlyList<int> MissingMachineIdRowNumbers { get; }
        /// <summary>D-056：同机台「同名且同上游编号」的重复行提示（数据错误，需修表）。</summary>
        internal IReadOnlyList<string> DuplicateCircuitKeyNotes { get; }
    }

    /// <summary>
    /// Reads only the unified machine schema. No legacy aliases, inferred values,
    /// or fallback columns are accepted.
    /// </summary>
    public static class ExcelMachineReader
    {
        private sealed class MachineColumns
        {
            public int Region = -1;
            public int MachineId = -1;
            public int CircuitName = -1;
            public int Batch = -1;
            public int Cable = -1;
            public int Fr = -1;
            public int Detail = -1;
            public int Seq = -1;
            public int Dia = -1;
            public int Next = -1;
            public int DownstreamAxis = -1;
            public int UpstreamAxis = -1;
            public int DeviceFloor = -1;
            public int PanelFloor = -1;
            public int FacilitySwitch = -1;
            public int CableLength = -1;
            public int HeaderRow;
        }

        public static List<MachineRow> FindRows(string filePath, string keyword)
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            {
                var workbook = new XSSFWorkbook(fs);
                try { return FindRows(ReadAll(workbook), keyword); }
                finally { workbook.Close(); }
            }
        }

        public static List<MachineRow> ReadRows(string filePath)
            => ReadRowsWithDiagnostics(filePath).Rows;

        internal static MachineWorkbookReadResult ReadRowsWithDiagnostics(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("机台数据 Excel 路径不能为空。", nameof(filePath));
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            {
                var workbook = new XSSFWorkbook(fs);
                try { return ReadAllWithDiagnostics(workbook); }
                finally { workbook.Close(); }
            }
        }

        public static List<string> DistinctMachineIds(string filePath)
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            {
                var workbook = new XSSFWorkbook(fs);
                try { return DistinctMachineIds(ReadAll(workbook)); }
                finally { workbook.Close(); }
            }
        }

        internal static List<MachineRow> ReadAll(IWorkbook workbook)
            => ReadAllWithDiagnostics(workbook).Rows;

        internal static MachineWorkbookReadResult ReadAllWithDiagnostics(IWorkbook workbook)
        {
            if (workbook == null) throw new ArgumentNullException(nameof(workbook));

            MachineColumns columns;
            ISheet sheet = FindUnifiedSheet(workbook, out columns);
            if (sheet == null)
                throw new InvalidDataException(
                    "未找到唯一的统一机台数据表。仅支持 U_ 字段和普通回路名称，"
                    + "不支持旧字段、备用字段或自动猜测其它工作表。"
                    + "必需字段：U_区域、U_机台ID、U_设备楼层、U_设备轴位、"
                    + "U_上游编号、U_上游楼层、U_上游轴位、U_配电信息、U_电缆型号、"
                    + "U_上游类型、回路名称；可选字段：U_厂务开关、U_批次、U_序号、U_软管直径、U_电缆长度。");

            return ReadBoundRows(workbook, sheet, columns);
        }

        private static MachineWorkbookReadResult ReadBoundRows(IWorkbook workbook, ISheet sheet,
            MachineColumns columns)
        {
            var result = new List<MachineRow>();
            var missingMachineIdRows = new List<int>();
            int missingMachineIdRowCount = 0;
            // D-056：Excel 物理行号 + 行数据，供重复身份键诊断。
            var numbered = new List<System.ValueTuple<int, MachineRow>>();
            var strikeoutByFontIndex = new Dictionary<short, bool>();
            for (int rowIndex = columns.HeaderRow + 1; rowIndex <= sheet.LastRowNum; rowIndex++)
            {
                IRow row = sheet.GetRow(rowIndex);
                if (row == null) continue;

                // The unified workbook contract is column-based: after the header is
                // bound, read only these exact columns from the same physical row.
                // Do not inspect or expand merged regions; a blank cell stays blank.
                ICell circuitCell = row.GetCell(columns.CircuitName);
                if (HasStrikeout(workbook, circuitCell, strikeoutByFontIndex)
                    || string.IsNullOrWhiteSpace(Text(circuitCell)))
                    continue;

                MachineRow machine = ToUnifiedRow(row, columns);
                if (string.IsNullOrWhiteSpace(machine.MachineId))
                {
                    // A circuit without an identity cannot be associated with a
                    // frame. Ignore that physical row and keep refreshing the
                    // remaining valid machine rows.
                    missingMachineIdRowCount++;
                    if (missingMachineIdRows.Count < 8)
                        missingMachineIdRows.Add(rowIndex + 1);
                    continue;
                }
                result.Add(machine);
                numbered.Add(System.ValueTuple.Create(machine.ExcelRow, machine));
            }
            // D-056：同名且同上游的重复行是数据错误，刷新时即报出（修表责任
            // 在用户，不能拖到 U1U 匹配才失败）。计算在 Core.Fill 的
            // CircuitIdentityKey，保证与匹配用的键完全同口径。
            return new MachineWorkbookReadResult(result, missingMachineIdRowCount,
                missingMachineIdRows.ToArray(),
                UNCAD.Core.Fill.CircuitIdentityKey.FindDuplicateNotes(numbered));
        }

        internal static List<MachineRow> FindRows(IEnumerable<MachineRow> rows, string keyword)
        {
            string key = (keyword ?? "").Trim();
            var all = rows ?? Enumerable.Empty<MachineRow>();
            var exact = all.Where(row => IdentityTextNormalizer.Equals(row.MachineId, key))
                .ToList();
            if (exact.Count > 0 || key.Length == 0) return exact;
            return all.Where(row => IdentityTextNormalizer.Contains(row.CircuitName, key))
                .ToList();
        }

        internal static List<string> DistinctMachineIds(IEnumerable<MachineRow> rows)
        {
            return (rows ?? Enumerable.Empty<MachineRow>())
                .Select(row => (row.MachineId ?? "").Trim())
                .Where(id => id.Length > 0)
                .GroupBy(IdentityTextNormalizer.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static ISheet FindUnifiedSheet(IWorkbook workbook,
            out MachineColumns columns)
        {
            ISheet matched = null;
            MachineColumns matchedColumns = null;
            for (int sheetIndex = 0; sheetIndex < workbook.NumberOfSheets; sheetIndex++)
            {
                ISheet sheet = workbook.GetSheetAt(sheetIndex);
                MachineColumns candidate;
                if (!TryBindUnified(sheet, out candidate)) continue;
                if (matched != null)
                    throw new InvalidDataException(
                        "工作簿包含多个 U_ 数据表，请只保留一个数据工作表后重新选择工作簿。");
                matched = sheet;
                matchedColumns = candidate;
            }
            columns = matchedColumns;
            return matched;
        }

        private static bool TryBindUnified(ISheet sheet, out MachineColumns columns)
        {
            int maxRow = Math.Min(50, sheet.LastRowNum);
            for (int rowIndex = 0; rowIndex <= maxRow; rowIndex++)
            {
                IRow header = sheet.GetRow(rowIndex);
                if (header == null) continue;

                // Cache only this candidate row. Read lazily in field order so an
                // earlier duplicate still wins over a later malformed cell.
                int width = header.LastCellNum;
                if (width <= 0) continue;
                var names = new string[width];
                int FindColumn(string expected, bool firstOnly = false)
                {
                    string key = ExcelHeaderBinder.Normalize(expected);
                    int found = -1;
                    for (int column = 0; column < names.Length; column++)
                    {
                        if (names[column] == null)
                            names[column] = ExcelHeaderBinder.Normalize(
                                ExcelColumnReader.CellToString(header.GetCell(column)));
                        if (!string.Equals(names[column], key, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (firstOnly) return column;
                        if (found >= 0)
                            throw new InvalidDataException(
                                "工作表“" + header.Sheet.SheetName + "”存在重复字段“"
                                + expected + "”。");
                        found = column;
                    }
                    return found;
                }

                // These are the only accepted names. Source workbooks must be
                // corrected instead of silently guessed.
                int region = FindColumn("U_区域");
                int machineId = FindColumn("U_机台ID");
                int deviceFloor = FindColumn("U_设备楼层");
                int deviceAxis = FindColumn("U_设备轴位");
                int upstreamId = FindColumn("U_上游编号");
                int upstreamFloor = FindColumn("U_上游楼层");
                int upstreamAxis = FindColumn("U_上游轴位");
                int detail = FindColumn("U_配电信息");
                int cable = FindColumn("U_电缆型号");
                int next = FindColumn("U_上游类型");
                int facilitySwitch = FindColumn("U_厂务开关");
                // The ordinary circuit column may appear more than once in ledgers
                // that carry a copied/derived section.  Keep the leftmost column,
                // while U_ fields below remain strict and unique.
                int circuit = FindColumn("回路名称", firstOnly: true);

                // Current ledgers derive these elsewhere. If present, read only
                // exact U_ names; no old “序号”/“DIA” aliases are accepted.
                int batch = FindColumn("U_批次");
                int seq = FindColumn("U_序号");
                int dia = FindColumn("U_软管直径");
                int cableLength = FindColumn("U_电缆长度");

                if (region < 0 || machineId < 0 || deviceFloor < 0 || deviceAxis < 0
                    || upstreamId < 0 || upstreamFloor < 0 || upstreamAxis < 0
                    || detail < 0 || cable < 0 || next < 0 || circuit < 0)
                    continue;

                columns = new MachineColumns
                {
                    HeaderRow = rowIndex,
                    Region = region,
                    MachineId = machineId,
                    CircuitName = circuit,
                    Batch = batch,
                    Cable = cable,
                    Fr = upstreamId,
                    Detail = detail,
                    Seq = seq,
                    Dia = dia,
                    Next = next,
                    DownstreamAxis = deviceAxis,
                    UpstreamAxis = upstreamAxis,
                    DeviceFloor = deviceFloor,
                    PanelFloor = upstreamFloor,
                    FacilitySwitch = facilitySwitch,
                    CableLength = cableLength
                };
                return true;
            }
            columns = null;
            return false;
        }

        private static MachineRow ToUnifiedRow(IRow row, MachineColumns columns)
        {
            return new MachineRow
            {
                SheetName = row.Sheet.SheetName,
                ExcelRow = row.RowNum + 1,
                Region = Text(GetCell(row, columns.Region)),
                MachineId = Text(GetCell(row, columns.MachineId)),
                CircuitName = Text(GetCell(row, columns.CircuitName)),
                Batch = Text(GetCell(row, columns.Batch)),
                Cable = Text(GetCell(row, columns.Cable)),
                Fr = Text(GetCell(row, columns.Fr)),
                Detail = Text(GetCell(row, columns.Detail)),
                Seq = Text(GetCell(row, columns.Seq)),
                Dia = Text(GetCell(row, columns.Dia)),
                Next = Text(GetCell(row, columns.Next)),
                DownstreamAxis = Text(GetCell(row, columns.DownstreamAxis)),
                UpstreamAxis = Text(GetCell(row, columns.UpstreamAxis)),
                DeviceFloor = Text(GetCell(row, columns.DeviceFloor)),
                PanelFloor = Text(GetCell(row, columns.PanelFloor)),
                FacilitySwitch = Text(GetCell(row, columns.FacilitySwitch)),
                CableLength = Text(GetCell(row, columns.CableLength))
            };
        }

        private static ICell GetCell(IRow row, int column)
            => row == null || column < 0 ? null : row.GetCell(column);

        private static string Text(ICell cell)
        {
            if (cell == null) return "";
            // A formula created/saved without a cached result is exposed by NPOI
            // as numeric zero. U_ columns are textual source data, so do not turn
            // that cache sentinel into a real machine ID or material value.
            if (cell.CellType == CellType.Formula
                && cell.CachedFormulaResultType == CellType.Numeric
                && Math.Abs(cell.NumericCellValue) < 1e-12)
                return "";

            // Machine rows only contain U_ fields and 回路名称.  Avoid the generic
            // reader's date/style inspection here; it is needlessly expensive for
            // thousands of text/formula cells and these columns are not dates.
            switch (cell.CellType)
            {
                case CellType.String:
                    return (cell.StringCellValue ?? "").Trim();
                case CellType.Numeric:
                    return cell.NumericCellValue.ToString("0.##", CultureInfo.InvariantCulture);
                case CellType.Boolean:
                    return cell.BooleanCellValue ? "TRUE" : "FALSE";
                case CellType.Formula:
                    switch (cell.CachedFormulaResultType)
                    {
                        case CellType.String:
                            return (cell.StringCellValue ?? "").Trim();
                        case CellType.Numeric:
                            return cell.NumericCellValue.ToString("0.##", CultureInfo.InvariantCulture);
                        case CellType.Boolean:
                            return cell.BooleanCellValue ? "TRUE" : "FALSE";
                        default:
                            return "";
                    }
                default:
                    return "";
            }
        }

        private static bool HasStrikeout(IWorkbook workbook, ICell cell,
            IDictionary<short, bool> strikeoutByFontIndex)
        {
            if (cell == null) return false;
            ICellStyle style = cell.CellStyle;
            if (style != null)
            {
                short fontIndex = style.FontIndex;
                if (!strikeoutByFontIndex.TryGetValue(fontIndex, out bool isStrikeout))
                {
                    IFont font = workbook.GetFontAt(fontIndex);
                    isStrikeout = font != null && font.IsStrikeout;
                    strikeoutByFontIndex[fontIndex] = isStrikeout;
                }
                if (isStrikeout) return true;
            }
            if (cell.CellType != CellType.String) return false;
            var xssf = cell.RichStringCellValue as XSSFRichTextString;
            if (xssf == null) return false;
            for (int run = 0; run < xssf.NumFormattingRuns; run++)
            {
                IFont font = xssf.GetFontOfFormattingRun(run);
                if (font != null && font.IsStrikeout) return true;
            }
            return false;
        }

    }
}
