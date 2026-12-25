using System;

namespace UNCAD.Core.QuickLine
{
    /// <summary>数值记忆只在本轮 U1LX 中生效。回车、跳过和写入失败都不能替换上次手填值。</summary>
    internal sealed class QuickLineEntry
    {
        internal int Written { get; private set; }
        internal int KeptDimensions { get; private set; }
        internal int Skipped { get; private set; }
        internal double? LastInput { get; private set; }
        internal string RepeatLabel => LastInput.HasValue
            ? "重复 " + QuickLineMillimeterText.Format(LastInput.Value) + "(R)" : "";

        internal void Skip() => Skipped++;

        internal void Accept(double? entered, bool keptDimension)
        {
            if (keptDimension)
            {
                KeptDimensions++;
                return;
            }
            if (entered.HasValue)
            {
                if (double.IsInfinity(entered.Value) || !(entered.Value > 0))
                    throw new ArgumentOutOfRangeException(nameof(entered));
                LastInput = entered;
            }
            Written++;
        }
    }
}
