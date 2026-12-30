using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.Text;

namespace UNCAD.Core.Dwg
{
    /// <summary>One source frame used by XLAYOUT.</summary>
    public sealed class XLayoutFrameItem : DwgFrameLayoutItem
    {
        public XLayoutFrameItem(string machineId, string deviceName, FrameRectangle boundary,
            string handle = "", string upstreamId = "", string circuitKey = "")
            : base(machineId, deviceName, boundary)
        {
            Handle = handle ?? "";
            UpstreamId = upstreamId ?? "";
            CircuitKey = circuitKey ?? "";
        }

        public string Handle { get; }
        /// <summary>
        /// D-057：图框记录的上游编号明文（frameinfo_json）。同机台同名回路靠它
        /// 区分；老图框或复制来的图框可能为空。
        /// </summary>
        public string UpstreamId { get; }
        /// <summary>D-057：回路身份键（机台ID+回路名+上游编号）；老图框可能为空。</summary>
        public string CircuitKey { get; }

        /// <summary>配对用的条目（键/上游取自图框自身记录）。</summary>
        public CircuitSelection ToSelection() => new CircuitSelection
        {
            MachineId = MachineId ?? "",
            CircuitName = DeviceName ?? "",
            UpstreamId = UpstreamId ?? "",
            CircuitKey = CircuitKey ?? "",
            Handle = Handle ?? ""
        };
    }

    /// <summary>One frame translation produced by XLAYOUT.</summary>
    public sealed class XLayoutPlacement
    {
        internal XLayoutPlacement(XLayoutFrameItem item, double translationX,
            double translationY, int rowIndex, string rowLabel,
            int columnIndex = -1, string columnLabel = "")
        {
            Item = item;
            TranslationX = translationX;
            TranslationY = translationY;
            RowIndex = rowIndex;
            RowLabel = rowLabel ?? "";
            ColumnIndex = columnIndex;
            ColumnLabel = columnLabel ?? "";
        }

        public XLayoutFrameItem Item { get; }
        public double TranslationX { get; }
        public double TranslationY { get; }
        public int RowIndex { get; }
        /// <summary>行首标签文本：机台模式=机台 ID；上游模式=上游编号（未配上游的兜底文案）。</summary>
        public string RowLabel { get; }
        /// <summary>XY 模式的全局上游列，其他模式为 -1 和空标签。</summary>
        public int ColumnIndex { get; }
        public string ColumnLabel { get; }
    }

    /// <summary>XLAYOUT 排列方案（D-045，2026-11-03）。</summary>
    public enum XLayoutArrangeMode
    {
        /// <summary>按机台排列，机台行序按完整性：完整 &gt; 重复/多出 &gt; 缺回路 &gt; 无基准（默认）。</summary>
        MachineReadiness = 0,
        /// <summary>按机台排列，机台行序按机台 ID 字母序。</summary>
        MachineIdOrder = 1,
        /// <summary>按上游排列：同一 U_上游编号 的回路排到一行。</summary>
        Upstream = 2,
        /// <summary>同一机台一行，同一上游一列。交叉点的多张图框按台账行序横排。</summary>
        MachineByUpstream = 3
    }

    /// <summary>排列方案的设置值与中文名解析（选择窗/设置/日志共用一套口径）。</summary>
    public static class XLayoutArrangeModes
    {
        public const string ReadinessValue = "readiness";
        public const string MachineIdValue = "machine-id";
        public const string UpstreamValue = "upstream";
        public const string MachineByUpstreamValue = "machine-by-upstream";

        public static string Value(XLayoutArrangeMode mode)
            => mode == XLayoutArrangeMode.MachineIdOrder ? MachineIdValue
                : mode == XLayoutArrangeMode.Upstream ? UpstreamValue
                : mode == XLayoutArrangeMode.MachineByUpstream ? MachineByUpstreamValue
                : ReadinessValue;

        public static string DisplayName(XLayoutArrangeMode mode)
            => mode == XLayoutArrangeMode.MachineIdOrder ? "按机台ID顺序"
                : mode == XLayoutArrangeMode.Upstream ? "按上游编号"
                : mode == XLayoutArrangeMode.MachineByUpstream ? "XY · 机台行 × 上游列"
                : "按机台完整性";

        public static bool TryParseValue(string value, out XLayoutArrangeMode mode)
        {
            switch ((value ?? "").Trim().ToLowerInvariant())
            {
                case MachineIdValue:
                case "machineid":
                    mode = XLayoutArrangeMode.MachineIdOrder;
                    return true;
                case UpstreamValue:
                    mode = XLayoutArrangeMode.Upstream;
                    return true;
                case MachineByUpstreamValue:
                    mode = XLayoutArrangeMode.MachineByUpstream;
                    return true;
                case ReadinessValue:
                case "":
                    mode = XLayoutArrangeMode.MachineReadiness;
                    return true;
                default:
                    mode = XLayoutArrangeMode.MachineReadiness;
                    return false;
            }
        }
    }

    /// <summary>
    /// 排列所需的快照对照数据（D-045）：机台完整性等级、回路在 Excel 里的行序、
    /// 回路的上游编号。全部可缺——缺哪块就退回旧行为（按图上位置排）。
    /// </summary>
    public sealed class XLayoutArrangeContext
    {
        public static readonly XLayoutArrangeContext Empty = new XLayoutArrangeContext();

        /// <summary>机台 ID → 就绪等级（0 完整 / 1 重复或多出 / 2 缺回路 / 3 无基准）。</summary>
        public IDictionary<string, int> ReadinessRank { get; }
            = new Dictionary<string, int>(IdentityTextNormalizer.Comparer);

        /// <summary>机台ID+回路 → Excel 行序（越小越靠前；缺失的回路排在本组末尾）。
        /// 3.3.3.2（审计修复）：键比较换 IdentityTextNormalizer（D-021——忽略全部
        /// Unicode 空白与大小写，与 ReadinessRank 同口径）。旧键只 Trim()，图上
        /// 文字与工作簿存在内部空格/大小写差异时行序静默退回图上序、上游模式
        /// 错分进"未配上游"行。填充侧仍走 MakeKey，两侧经比较器归一后命中。</summary>
        public IDictionary<string, int> RowOrder { get; }
            = new Dictionary<string, int>(IdentityTextNormalizer.Comparer);

        /// <summary>机台ID+回路 → 上游编号（U_上游编号；空白视为未配置）。
        /// 3.3.3.2：同 RowOrder 换 IdentityTextNormalizer（D-021）。
        /// D-057：只在机台内回路名唯一时填充——重名回路的行序/上游走下面两个
        /// 按键字典，否则两条同名回路会共用第一条的行序、最后一条的上游。</summary>
        public IDictionary<string, string> UpstreamOf { get; }
            = new Dictionary<string, string>(IdentityTextNormalizer.Comparer);

        /// <summary>D-057：回路身份键 → Excel 行序（同名回路各有各的行序）。</summary>
        public IDictionary<string, int> RowOrderByKey { get; }
            = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>D-057：回路身份键 → 上游编号。</summary>
        public IDictionary<string, string> UpstreamByKey { get; }
            = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// D-057：台账里机台内有重名的回路（<see cref="MakeKey"/>）。这些回路
        /// 只按身份键解析行序/上游；图框没有可用的键时归“同名回路待确认”。
        /// </summary>
        public ISet<string> DuplicateNames { get; }
            = new HashSet<string>(IdentityTextNormalizer.Comparer);

        // 无台账时，同名组里可能还包含可识别的上游。只传递本次配对判为待确认的句柄。
        internal ISet<string> PendingHandles { get; }
            = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// XL-007/XL-008：本次读到的全部台账行（保持 Excel 行序）。结果报表按它
        /// 核对同机台同名回路的完整覆盖（指定上游条目只核对被指定的那一条），
        /// 上游解析也按它给出“台账要求”的值。
        /// </summary>
        public List<XLayoutLedgerRow> Rows { get; } = new List<XLayoutLedgerRow>();

        /// <summary>
        /// 机台ID+回路 → 台账里同名各行的上游编号（保持 Excel 行序，含空串）。
        /// 待确认说明里点名台账要求了哪些上游（XL-007）。
        /// </summary>
        public IDictionary<string, List<string>> UpstreamsByName { get; }
            = new Dictionary<string, List<string>>(IdentityTextNormalizer.Comparer);

        public static string MakeKey(string machineId, string circuitName)
            => (machineId ?? "").Trim() + "\u001f" + (circuitName ?? "").Trim();

        /// <summary>
        /// 登记一条台账行：按身份键记行序/上游；名字在机台内唯一时同时记到
        /// 按名字典（兼容无键的老图框）。调用方按 Excel 行序逐行调用。
        /// </summary>
        public void AddRow(MachineRow row, int order)
        {
            if (row == null || string.IsNullOrWhiteSpace(row.CircuitName)) return;
            string key = UNCAD.Core.Fill.CircuitIdentityKey.Of(row);
            string nameKey = MakeKey(row.MachineId, row.CircuitName);
            string upstream = (row.Fr ?? "").Trim();
            Rows.Add(new XLayoutLedgerRow
            {
                MachineId = (row.MachineId ?? "").Trim(),
                CircuitName = (row.CircuitName ?? "").Trim(),
                UpstreamId = upstream,
                CircuitKey = key,
                Order = order
            });
            if (!UpstreamsByName.TryGetValue(nameKey, out List<string> sameNameUpstreams))
            {
                sameNameUpstreams = new List<string>();
                UpstreamsByName[nameKey] = sameNameUpstreams;
            }
            sameNameUpstreams.Add(upstream);
            RowOrderByKey[key] = order;
            UpstreamByKey[key] = upstream;
            if (DuplicateNames.Contains(nameKey)) return;
            if (RowOrder.ContainsKey(nameKey))
            {
                // 同名第二行出现：这个名字不再唯一，撤掉按名映射。
                RowOrder.Remove(nameKey);
                UpstreamOf.Remove(nameKey);
                DuplicateNames.Add(nameKey);
                return;
            }
            RowOrder[nameKey] = order;
            UpstreamOf[nameKey] = upstream;
        }
    }

    /// <summary>XL-007/XL-008：一条台账行的纯数据快照（报表完整性与上游来源核对用）。</summary>
    public sealed class XLayoutLedgerRow
    {
        public string MachineId { get; set; } = "";
        public string CircuitName { get; set; } = "";
        public string UpstreamId { get; set; } = "";
        public string CircuitKey { get; set; } = "";
        /// <summary>Excel 行序（越小越靠前）。</summary>
        public int Order { get; set; }

        public UNCAD.Core.Fill.CircuitSelection ToSelection()
            => new UNCAD.Core.Fill.CircuitSelection
            {
                MachineId = MachineId ?? "",
                CircuitName = CircuitName ?? "",
                UpstreamId = UpstreamId ?? "",
                CircuitKey = CircuitKey ?? ""
            };
    }

    /// <summary>Arranges frames into rows (one per machine, or per upstream) with a fixed gap.</summary>
    public static partial class XLayoutLayout
    {
        public const double DefaultSpacing = 10000d;
        /// <summary>按上游排列时，没有上游编号的回路所在的行首标签。</summary>
        public const string UnassignedUpstreamLabel = "未配上游";
        /// <summary>
        /// D-057：按上游排列时，机台内有同名回路而图框没有可用身份键（未记录
        /// 上游编号）的图框所在的行——说不出它属于哪个上游，单独一行提醒
        /// 先做 U1F/U1U 指认，不塞进“未配上游”冒充台账缺项。
        /// </summary>
        public const string AmbiguousUpstreamLabel = "同名回路待确认";

        public static IReadOnlyList<XLayoutPlacement> Arrange(
            IEnumerable<XLayoutFrameItem> items, double spacing = DefaultSpacing)
            => Arrange(items, XLayoutArrangeContext.Empty,
                XLayoutArrangeMode.MachineReadiness, spacing);

        public static IReadOnlyList<XLayoutPlacement> Arrange(
            IEnumerable<XLayoutFrameItem> items, XLayoutArrangeContext context,
            XLayoutArrangeMode mode, double spacing = DefaultSpacing)
        {
            if (spacing < 0 || double.IsNaN(spacing) || double.IsInfinity(spacing))
                throw new ArgumentOutOfRangeException(nameof(spacing));
            context = context ?? XLayoutArrangeContext.Empty;
            var valid = (items ?? Enumerable.Empty<XLayoutFrameItem>())
                .Where(item => item != null).ToList();

            List<Row> rows = mode == XLayoutArrangeMode.Upstream
                ? GroupByUpstream(valid, context)
                    .OrderBy(row => row.SortRank)
                    .ThenBy(row => row.SortKey, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : BuildMachineRows(valid, context, mode);
            SortRowMembers(rows, context);
            var columns = mode == XLayoutArrangeMode.MachineByUpstream
                ? MeasureColumns(rows, context, spacing) : null;

            var result = new List<XLayoutPlacement>();
            double nextRowTop = 0d;
            for (int rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                Row row = rows[rowIndex];
                double nextX = 0d;
                double rowHeight = row.Items.Count == 0
                    ? 0d : row.Items.Max(item => item.Boundary.Height);
                MatrixColumn previous = null;
                IEnumerable<XLayoutFrameItem> members = row.Items;
                // OrderBy 稳定排序，同一格内仍是上面排好的台账行序。
                if (columns != null) members = row.Items.OrderBy(item => columns[item].Index);
                foreach (XLayoutFrameItem item in members)
                {
                    MatrixColumn column = columns?[item];
                    if (column != null && column != previous)
                        nextX = column.Left;
                    previous = column;
                    // Align the top edge of every frame in a row. The next row starts
                    // exactly spacing units below the lowest frame in the current row.
                    double dx = nextX - item.Boundary.MinX;
                    double dy = nextRowTop - item.Boundary.MaxY;
                    if (column != null && (!Finite(dx) || !Finite(dy)
                        || !Finite(nextRowTop - item.Boundary.Height)))
                        throw new ArgumentException("图框排版坐标超出范围：" + item.Handle, nameof(items));
                    result.Add(new XLayoutPlacement(item,
                        dx, dy, rowIndex, row.Label, column?.Index ?? -1, column?.Label));
                    nextX += item.Boundary.Width + spacing;
                }
                nextRowTop -= rowHeight + spacing;
            }
            return result;
        }

        private sealed class Row
        {
            public string Label;
            public int SortRank;
            public string SortKey = "";
            public List<XLayoutFrameItem> Items = new List<XLayoutFrameItem>();
        }

        private static List<Row> BuildMachineRows(List<XLayoutFrameItem> items,
            XLayoutArrangeContext context, XLayoutArrangeMode mode)
        {
            return items
                .GroupBy(item => item.MachineId ?? "", IdentityTextNormalizer.Comparer)
                .Select(group =>
                {
                    string machineId = group.Key.Trim();
                    context.ReadinessRank.TryGetValue(machineId, out int rank);
                    return new Row
                    {
                        Label = machineId,
                        // 按 ID 排列及 XY 矩阵都不按机台完整性分组。
                        SortRank = mode == XLayoutArrangeMode.MachineIdOrder
                            || mode == XLayoutArrangeMode.MachineByUpstream ? 0 : rank,
                        SortKey = machineId,
                        Items = group.ToList()
                    };
                })
                .OrderBy(row => row.SortRank)
                .ThenBy(row => row.SortKey, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// D-057：按上游排列。同一上游的不同写法（带槽位/轴位标注）归同一行；
        /// 同名回路且图框无可用身份键的归“同名回路待确认”行（排最后）。
        /// </summary>
        private static IEnumerable<Row> GroupByUpstream(IEnumerable<XLayoutFrameItem> items,
            XLayoutArrangeContext context)
        {
            return items
                .GroupBy(item => UpstreamBucketKey(context, item),
                    StringComparer.OrdinalIgnoreCase)
                .Select(group =>
                {
                    XLayoutFrameItem first = group.First();
                    XLayoutUpstreamResolution resolution =
                        XLayoutUpstreamResolver.Resolve(context, first);
                    bool ambiguous = resolution.IsPending;
                    string upstream = resolution.Upstream;
                    bool unassigned = !ambiguous && upstream.Length == 0;
                    return new Row
                    {
                        Label = ambiguous ? AmbiguousUpstreamLabel
                            : unassigned ? UnassignedUpstreamLabel
                            : UNCAD.Core.Fill.CircuitIdentityKey.UpstreamDisplay(upstream),
                        // 未配上游的行排最后；同名待确认更后；其余按上游编号字母序。
                        SortRank = ambiguous ? 2 : unassigned ? 1 : 0,
                        SortKey = unassigned ? "" : upstream,
                        Items = group.ToList()
                    };
                });
        }

        private static string UpstreamBucketKey(XLayoutArrangeContext context,
            XLayoutFrameItem item)
        {
            XLayoutUpstreamResolution resolution =
                XLayoutUpstreamResolver.Resolve(context, item);
            if (resolution.IsPending) return "\u0002ambiguous";
            string key = UNCAD.Core.Fill.CircuitIdentityKey.UpstreamKey(
                resolution.Upstream);
            return key.Length == 0 ? "\u0001none" : key;
        }

        /// <summary>
        /// XL-007：图框对应台账行的上游编号——台账键/唯一回路名优先；台账不可用、
        /// 缺机台或未登记上游时保留图框已记录的上游；同名歧义仍返回空（待确认）。
        /// 冲突时返回图框记录值（图框实际），台账要求值由
        /// <see cref="XLayoutUpstreamResolver"/> 显式给出。
        /// </summary>
        public static string UpstreamOf(XLayoutArrangeContext context,
            XLayoutFrameItem item)
            => XLayoutUpstreamResolver.Resolve(context, item).Upstream;

        /// <summary>行内顺序：Excel 行序优先（身份键 → 唯一回路名；缺失映射的排末尾），
        /// 再按图上位置稳定排序。</summary>
        private static void SortRowMembers(List<Row> rows,
            XLayoutArrangeContext context)
        {
            foreach (Row row in rows)
            {
                row.Items = row.Items
                    .OrderBy(item => OrderOf(context, item))
                    .ThenBy(item => item.Boundary.MinX)
                    .ThenBy(item => item.Boundary.MinY)
                    .ThenBy(item => item.Handle, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        private static int OrderOf(XLayoutArrangeContext context,
            XLayoutFrameItem item)
        {
            if (item.CircuitKey.Length > 0
                && context.RowOrderByKey.TryGetValue(item.CircuitKey, out int keyed))
                return keyed;
            if (XLayoutUpstreamResolver.Resolve(context, item).IsPending)
                return int.MaxValue;
            return context.RowOrder.TryGetValue(
                XLayoutArrangeContext.MakeKey(item.MachineId, item.DeviceName),
                out int order) ? order : int.MaxValue;
        }
    }
}
