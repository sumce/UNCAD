using System;
using System.Globalization;
using System.Text.RegularExpressions;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;

namespace UNCAD.Core.QuickLine
{
    /// <summary>
    /// 一个 U1U 图框的定位证据。只读值，不保存 CAD 对象，不改变机台行。
    /// CanAnchor 才能约束柱网。楼层和编号匹配不等于接线或占用已确认。
    /// </summary>
    public sealed class UpstreamLocation
    {
        private static readonly Regex PortLabel = new Regex(
            @"^(?<bus>[A-Z0-9]+-[A-Z0-9]+)(?:-[0-9]{3,5}A)?(?:\s*-\s*|\s+)(?<port>[0-9]{1,6})$",
            RegexOptions.CultureInvariant);
        private static readonly Regex PanelLabel = new Regex(
            @"^(?<id>[A-Z0-9]+-[A-Z0-9]+-PP-[0-9]+)(?:\s+[0-9]+(?:\s*[-/]\s*[0-9]+)*)?$",
            RegexOptions.CultureInvariant);
        private static readonly Regex UpsSeparator = new Regex(
            @"-UPS-(?=[0-9]+D[0-9]+(?:-|[\s(]|$))", RegexOptions.CultureInvariant);

        private UpstreamLocation(string caption, string details, string warning, UpstreamPositionRow row = null)
        {
            Caption = caption;
            Details = details;
            Warning = warning;
            Axis = row?.Axis;
            Floor = row?.Floor;
            NumberOffset = row?.X ?? 0;
            LetterOffset = row?.Y ?? 0;
            BlMillimetres = row?.BlMetres * 1000;
            IsPort = row?.IsPort == true;
            Key = row?.Key;
        }

        public bool CanAnchor => Axis != null;
        internal string Key { get; }
        public string Caption { get; }
        public string Details { get; }
        public string Warning { get; }
        public string Axis { get; }
        public int? Floor { get; }
        internal bool IsPort { get; }
        internal double NumberOffset { get; }
        internal double LetterOffset { get; }
        internal double? BlMillimetres { get; }

        // 盘后的槽位和括号内轴位不能参与盘号。母线的口号是身份的一部分，
        // 只接受完整的单个编号，允许明确标出的额定电流，绝不从括号里取数。
        internal static string LookupKey(string raw, bool port)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > 512) return null;
            // 台账中 UPS-5D1 与定位表的 UPS5D1 是同一段编号的两种写法。
            // 只合并明确的 UPS 分段，保留盘号、口号及多编号拒绝规则。
            string head = UpsSeparator.Replace(UpstreamPositionWorkbook.Normalize(raw), "-UPS");
            int bracket = head.IndexOf('(');
            if (bracket >= 0)
            {
                string tail = head.Substring(bracket);
                // 只允许一组附注。多打一个括号不影响编号，但括号内还有供电编号时不能猜。
                if (!Regex.IsMatch(tail, @"^\(+[^()]*\)+$")
                    || Regex.IsMatch(tail, @"[A-Z0-9]+-[A-Z0-9]+(?:\s*-\s*|\s+)(?:PP-|[0-9])"))
                    return null;
                head = head.Substring(0, bracket).Trim();
            }
            if (!port)
            {
                Match panel = PanelLabel.Match(head);
                return panel.Success ? panel.Groups["id"].Value : null;
            }
            Match match = PortLabel.Match(head);
            if (!match.Success) return null;
            string number = match.Groups["port"].Value.TrimStart('0');
            return number.Length == 0 ? null : match.Groups["bus"].Value + "-" + number;
        }

        internal static string Query(string text, Func<string, UpstreamPositionRow> find)
        {
            string key = LookupKey(text, false) ?? LookupKey(text, true);
            if (key == null) return "请输入完整盘号，或母线编号和一个口号。";
            var row = find(key);
            if (row == null) return "未找到 " + key + "，请核对编号或重新导入。";
            return DescribePoint(row) + Environment.NewLine + DescribeSource(row);
        }

        internal static UpstreamLocation Resolve(MachineRow machine, PlantAxisLayout layout,
            Func<string, UpstreamPositionRow> find)
        {
            if (machine == null || find == null) return null;
            bool port = DynamicBlockStatePolicy.NormalizeName(machine.Next) == "母线插接口";
            if (!port && !DynamicBlockStatePolicy.IsILinePanel(machine.Next)) return null;
            string key = LookupKey(machine.Fr, port);
            string kind = port ? "母线插接口" : "I-Line 盘";
            if (key == null)
                return Fallback(kind, port ? "需要完整母线编号和单个口号" : "需要完整盘号");
            var row = find(key);
            if (row == null || row.IsPort != port || row.Key != key)
                return Fallback(key, "定位表未收录该编号");

            string point = DescribePoint(row);
            string source = DescribeSource(row);
            UpstreamLocation Reject(string reason)
                => new UpstreamLocation("仅供核对 · " + point, source, reason + "，沿用机台轴位");
            // 台账仅提供类型和完整编号。定位表中的楼层、交点与偏移来自同一张
            // 底图，不能再用台账的概略轴位或楼层筛除、替换或警告已定位的上游。
            if (row.Floor < 1 || row.Floor > 99)
                return Reject("定位表缺少有效楼层");
            if (port && row.Evidence != "本线轮廓" && row.Evidence != "本线短边"
                && row.Evidence != "图面轮廓" && row.Evidence != "图面短边")
                return Reject("位置依据为“" + row.Evidence + "”，缺少唯一轮廓");
            if (!QuickLineAxisGridPlanner.TryParseAxis(row.Axis, out var axis, layout))
                return Reject("最近轴交点不符合当前厂房轴网");
            if (!layout.Numbers.ContainsOffset(axis.Number, row.X, 0.5)
                || !layout.Letters.ContainsOffset(axis.LetterIndex, row.Y, 0.5))
                return Reject("定位偏移超出当前轴网的相邻半跨");

            string warning = port && !row.BlMetres.HasValue ? "缺少 BL+，仅定位平面" : "";
            string caption = !port ? "柜心" : row.Evidence == "本线轮廓" ? "插接口" : "口位参考";
            return new UpstreamLocation(caption + " · " + point, source, warning, row);
        }

        private static string DescribePoint(UpstreamPositionRow row)
        {
            string bl = !row.IsPort ? "" : row.BlMetres.HasValue
                ? " · BL+" + row.BlMetres.Value.ToString("0.00#", CultureInfo.InvariantCulture) + " m"
                : " · BL+ 未标";
            return row.Floor + "F " + row.Axis + " · " + Offset(row.X, "左", "右")
                + " " + Offset(row.Y, "下", "上") + bl;
        }

        private static string DescribeSource(UpstreamPositionRow row)
            => row.Key + " · " + row.Reference + " · " + row.Evidence
                + " · " + row.Note + (row.Row > 0
                    ? " · " + (row.IsPort ? "口位明细" : "盘位明细") + "第 " + row.Row + " 行"
                    : row.IsPort ? " · 内置 FAB 定位库" : "");

        private static UpstreamLocation Fallback(string label, string reason)
            => new UpstreamLocation("沿用机台轴位 · " + label, reason, reason);

        private static string Offset(double value, string negative, string positive)
            => (value < 0 ? negative : positive) + " "
                + Math.Abs(value).ToString("0.###", CultureInfo.InvariantCulture) + " mm";
    }
}
