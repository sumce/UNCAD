using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using UNCAD.Core.Text;

namespace UNCAD.Core.Dwg
{
    public static partial class XLayoutLayout
    {
        private sealed class MatrixColumn
        {
            internal int Index;
            internal string Label;
            internal double Left;
        }

        // 只记录实际有图框的格子，避免稀疏图纸为每个机台 × 上游组合分配对象。
        // 整列以最宽的格子为准。同格多个图框的间距也要计入宽度。
        private static Dictionary<XLayoutFrameItem, MatrixColumn> MeasureColumns(
            List<Row> rows, XLayoutArrangeContext context, double spacing)
        {
            var groups = GroupByUpstream(rows.SelectMany(row => row.Items), context)
                .OrderBy(group => group.Label.Length == 0 ? 1 : group.SortRank)
                .ThenBy(group => ColumnSortKey(group.Label), StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.Label, StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<XLayoutFrameItem, MatrixColumn>();
            int index = 0;
            double left = 0;
            foreach (Row group in groups)
            {
                var column = new MatrixColumn
                {
                    Index = index++,
                    Label = group.Label.Length == 0 ? UnassignedUpstreamLabel : group.Label,
                    Left = left
                };
                double maxRight = left;
                foreach (var cell in group.Items.GroupBy(item => item.MachineId,
                    IdentityTextNormalizer.Comparer))
                {
                    double right = left;
                    foreach (XLayoutFrameItem item in cell)
                    {
                        double width = item.Boundary.Width;
                        double height = item.Boundary.Height;
                        if (!Finite(width) || !Finite(height) || width <= 0 || height <= 0)
                            throw new ArgumentException("图框尺寸无效：" + item.Handle);
                        right += width;
                        if (!Finite(right)) throw new ArgumentException("上游列宽超出范围：" + column.Label);
                        maxRight = Math.Max(maxRight, right);
                        right += spacing;
                        result[item] = column;
                    }
                }
                left = maxRight + spacing;
            }
            return result;
        }

        // 按每段数字的有效位数、数字正文比较，不把较长的编号强转为整数。
        private static string ColumnSortKey(string label)
            => Regex.Replace(label, "[0-9]+", match =>
            {
                string digits = match.Value.TrimStart('0');
                return digits.Length.ToString("D10", CultureInfo.InvariantCulture) + digits;
            });

        private static bool Finite(double number)
            => !double.IsNaN(number) && !double.IsInfinity(number);
    }
}
