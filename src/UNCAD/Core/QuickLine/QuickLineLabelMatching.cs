using System;
using System.Collections.Generic;
using UNCAD.Core.Geometry;

namespace UNCAD.Core.QuickLine
{
    /// <summary>毫米标的几何归属只参考图上位置，不拿标注数值和示意线长比较。</summary>
    internal static class QuickLineLabelMatching
    {
        internal const int Outside = -1;
        internal const int Overlap = -2;
        internal const double ScoreTolerance = 1e-6;

        internal static int FrameAt(IReadOnlyList<FrameRectangle> frames, double x, double y)
        {
            int found = Outside;
            for (int i = 0; frames != null && i < frames.Count; i++)
            {
                if (frames[i]?.Contains(x, y) != true) continue;
                if (found != Outside) return Overlap;
                found = i;
            }
            return found;
        }

        internal static bool SameFrame(int line, int label)
            => line == label && line != Overlap;

        // 仅当文字确实在另一框内才放弃原线。框外文字可能是手动拖走的在役标注。
        internal static bool CopiedToAnotherFrame(int line, int label)
            => label >= 0 && line != Overlap && line != label;

        internal static bool CanObserve(string text, bool completed, bool linked)
            => linked && !completed && QuickLineMillimeterText.IsPlaceholder(text);

        // 手写标也可能横排在斜线旁。方向只决定有竞争时的先后，不构成硬限制。
        internal static double DirectionCost(double lineAngle, double textAngle)
            => double.IsNaN(textAngle) || double.IsInfinity(textAngle)
                ? 0.0 : Math.Abs(Math.Sin(lineAngle - textAngle));

        // 只在两条线、两个标的封闭竞争中让出共用候选。两个替代位置都须很近：
        // 默认垂距按 6 倍字高归一，容许代价上升最多相当于一个字高，且不超过
        // 原本偏差。压在中点的标、平分、明显更远的替代标都不重排。
        internal static bool CanUseExclusiveAlternative(double best, double alternative,
            double competitor)
        {
            double change = System.Math.Min(best, 1.0 / 6.0);
            return alternative - best > ScoreTolerance && competitor - best > ScoreTolerance
                && alternative - best <= change && competitor - best <= change;
        }
    }

    /// <summary>
    /// 一条线有多张候选标、一张标有多条候选线时都须比较。
    /// 记录最小代价和次小代价，平分时不按创建顺序或句柄猜选。
    /// </summary>
    internal struct QuickLineLabelChoice<T>
    {
        private double _best;
        private double _next;
        internal int Count { get; private set; }
        internal T Value { get; private set; }
        internal T RunnerUp { get; private set; }
        internal bool Ambiguous => Count > 1 && _next - _best <= QuickLineLabelMatching.ScoreTolerance;
        internal bool Unique => Count != 0 && !Ambiguous;

        internal void Consider(T value, double score)
        {
            if (Count == 0 || score < _best)
            {
                _next = Count > 0 ? _best : double.PositiveInfinity;
                RunnerUp = Value;
                _best = score;
                Value = value;
            }
            else if (score < _next)
            {
                _next = score;
                RunnerUp = value;
            }
            Count++;
        }
    }
}
