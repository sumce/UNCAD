using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;

namespace UNCAD.Core.Excel
{
    // 定位表中的平面偏移始终从最近轴交点量起。两张底图的原点不同，
    // 不能把柜心的 DWG 世界坐标直接加进轴测场景。
    internal sealed class UpstreamPositionRow
    {
        internal bool IsPort;
        internal string Key;
        internal string Reference;
        internal int Floor;
        internal string Axis;
        internal double X;
        internal double Y;
        internal double? BlMetres;
        internal string Evidence;
        internal string Note;
        internal int Row;
    }

    /// <summary>
    /// 仅由显式导入调用。读取两张定位表的明细值，遇到数据不全、公式或重复编号
    /// 中止整次替换。与机台工作簿、清单及其 U_ 映射完全独立。
    /// </summary>
    internal static class UpstreamPositionWorkbook
    {
        internal const string PanelSheet = "盘位明细";
        internal const string PortSheet = "口位明细";
        private const int Header = 5; // Excel 第 6 行
        private static readonly Regex PanelId = new Regex(@"^[A-Z0-9]+-[A-Z0-9]+-PP-[0-9]+$");
        private static readonly Regex BusId = new Regex(@"^[A-Z0-9]+-[A-Z0-9]+$");
        private static readonly Regex AxisId = new Regex(@"^[1-9][0-9]{0,5}/[A-Z]{1,4}$");
        private static readonly string[] PanelColumns = {
            "盘号", "定位号", "图区", "原图柱位", "ΔX (mm)", "ΔY (mm)",
            "柱位与配对复核", "原图标注核对", "最近排", "最近列"
        };
        private static readonly string[] PortColumns = {
            "完整定位号", "母线编号", "口号", "BL+ (m)", "最近轴交点", "ΔX (mm)", "ΔY (mm)",
            "盘线状态", "组号", "编号来源", "位置依据"
        };

        internal static IReadOnlyList<UpstreamPositionRow> Read(string file, bool isPort,
            int upper, int lower)
        {
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var book = new XSSFWorkbook(input);
            try
            {
                string sheet = isPort ? PortSheet : PanelSheet;
                return Read(book.GetSheet(sheet) ??
                    throw new InvalidDataException(Path.GetFileName(file) + " 缺少工作表“" + sheet + "”。"),
                    isPort, upper, lower);
            }
            finally { book.Close(); }
        }

        internal static IReadOnlyList<UpstreamPositionRow> Read(ISheet sheet, bool isPort,
            int upper, int lower)
        {
            if (upper < 1 || lower < 1 || upper > 99 || lower > 99)
                throw new InvalidDataException("请指定上图和下图对应的楼层。");
            var headers = new Dictionary<string, int>(StringComparer.Ordinal);
            IRow heading = sheet.GetRow(Header);
            foreach (string name in isPort ? PortColumns : PanelColumns)
            {
                var cells = heading?.Cells.Where(c => c.CellType == CellType.String
                    && c.StringCellValue.Trim() == name).ToList();
                if (cells == null || cells.Count != 1)
                    throw new InvalidDataException(sheet.SheetName + " 第 6 行缺少或重复列“" + name + "”。");
                headers.Add(name, cells[0].ColumnIndex);
            }

            var rows = new List<UpstreamPositionRow>();
            var keys = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (IRow row in sheet)
            {
                if (row.RowNum <= Header || !row.Cells.Any(c => c.CellType != CellType.Blank
                    && (c.CellType != CellType.String || !string.IsNullOrWhiteSpace(c.StringCellValue)))) continue;
                string at = sheet.SheetName + " 第 " + (row.RowNum + 1) + " 行";
                InvalidDataException Error(string why) => new InvalidDataException(at + "，" + why + "。");
                string Value(string name)
                {
                    ICell cell = row.GetCell(headers[name]);
                    if (cell == null || cell.CellType == CellType.Blank) return "";
                    if (cell.CellType == CellType.Numeric)
                        return cell.NumericCellValue.ToString("R", CultureInfo.InvariantCulture);
                    if (cell.CellType != CellType.String || cell.StringCellValue.Length > 256)
                        throw Error("请检查“" + name + "”的明细值");
                    return cell.StringCellValue.Trim();
                }
                double Number(string name, double min, double max)
                {
                    if (!double.TryParse(Value(name), NumberStyles.Float, CultureInfo.InvariantCulture,
                            out double n) || !(n >= min && n <= max))
                        throw Error("“" + name + "”不是有效数值");
                    return n;
                }

                var point = new UpstreamPositionRow
                {
                    IsPort = isPort, Row = row.RowNum + 1,
                    X = Number("ΔX (mm)", -100000, 100000),
                    Y = Number("ΔY (mm)", -100000, 100000)
                };
                if (isPort)
                {
                    string bus = Normalize(Value("母线编号"));
                    string port = Value("口号");
                    if (!BusId.IsMatch(bus) || !Regex.IsMatch(port, @"^[1-9][0-9]{0,5}$"))
                        throw Error("请检查母线编号和口号");
                    point.Key = bus + "-" + port;
                    point.Axis = Normalize(Value("最近轴交点"));
                    if (Normalize(Value("完整定位号")) != point.Key + "(" + point.Axis + ")")
                        throw Error("完整定位号与母线、口号或最近轴交点不一致");
                    point.Reference = Normalize(Value("组号"));
                    if (!Regex.IsMatch(point.Reference, @"^[UL]P[0-9]+$"))
                        throw Error("请检查口位组号");
                    point.Floor = point.Reference[0] == 'U' ? upper : lower;
                    string bl = Value("BL+ (m)");
                    if (bl != "" && bl != "—" && bl != "-")
                        point.BlMetres = Number("BL+ (m)", 0, 100);
                    point.Evidence = Value("位置依据");
                    point.Note = "编号" + Value("编号来源") + " · 盘线" + Value("盘线状态");
                }
                else
                {
                    point.Key = Normalize(Value("盘号"));
                    point.Reference = Normalize(Value("定位号"));
                    string area = Value("图区");
                    if (!PanelId.IsMatch(point.Key) || !Regex.IsMatch(point.Reference, @"^[UL][0-9]+$")
                        || area != (point.Reference[0] == 'U' ? "上图" : "下图"))
                        throw Error("请检查盘号、定位号和图区");
                    point.Floor = area == "上图" ? upper : lower;
                    point.Axis = Value("最近列") + "/" + Normalize(Value("最近排"));
                    point.Evidence = "柜心";
                    point.Note = string.Join(" · ", new[] { "柱位 " + Value("原图柱位"),
                        Value("柱位与配对复核"), Value("原图标注核对") }
                        .Where(v => v.Length > 0 && v != "—" && v != "-"));
                }
                if (!AxisId.IsMatch(point.Axis)) throw Error("请检查最近轴交点");
                if (keys.TryGetValue(point.Key, out int previous))
                    throw Error(point.Key + " 与第 " + previous + " 行重复，不能唯一定位");
                keys.Add(point.Key, point.Row);
                rows.Add(point);
            }
            if (rows.Count == 0) throw new InvalidDataException(sheet.SheetName + " 没有定位明细。");
            return rows;
        }

        internal static string Normalize(string value)
            => (value ?? "").Normalize(NormalizationForm.FormKC).Trim().ToUpperInvariant();
    }
}
