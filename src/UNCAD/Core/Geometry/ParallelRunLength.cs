using System;
using System.Collections.Generic;
using UNCAD.Core.QuickLine;

namespace UNCAD.Core.Geometry
{
    /// <summary>
    /// U1Q 单个源实体的长度候选。按扫描的段序号聚合，整条曲线为 0，
    /// 拆段为 1..n。仅为预填，不能用推算结果反写电缆标注或参与统计。
    /// </summary>
    internal sealed class ParallelRunLength
    {
        private readonly Dictionary<int, (double Geometry, double Label)> _legs =
            new Dictionary<int, (double, double)>();

        internal void Observe(int part, double geometry, string text, bool ambiguous)
        {
            // 只接受原始独立毫米标。尺寸观察值、裸数字、截面和整趟说明
            // 即使能读出数值也不能替代电缆的毫米标。
            if (part < 0) return;
            double label = !ambiguous && QuickLineMillimeterText.TryParseCad(text, out double value)
                && value > 0 ? value : 0;
            if (_legs.TryGetValue(part, out var previous))
            {
                if (previous.Label != label || previous.Geometry != geometry)
                    _legs[part] = (geometry, 0);
                return;
            }
            _legs.Add(part, (geometry, label));
        }

        internal bool TryResolve(double originalLength, out double millimetres)
        {
            millimetres = 0;
            if (_legs.TryGetValue(0, out var whole))
            {
                if (_legs.Count != 1 || whole.Label <= 0) return false;
                millimetres = whole.Label;
                return true;
            }

            // 从整条曲线的几何长度出发，只替换已确认的腿。未标注、未返回
            // 或存在歧义的腿仍保留原长，不再加第二遍整条曲线。
            double replaced = 0, labelled = 0;
            foreach (var leg in _legs.Values)
            {
                if (leg.Label <= 0 || !(leg.Geometry > 0)) continue;
                replaced += leg.Geometry;
                labelled += leg.Label;
            }
            if (labelled <= 0 || !(originalLength > 0) || double.IsInfinity(originalLength)
                || replaced > originalLength + Math.Max(1e-6, originalLength * 1e-9)) return false;
            millimetres = Math.Max(0, originalLength - replaced) + labelled;
            return !double.IsInfinity(millimetres);
        }
    }
}
