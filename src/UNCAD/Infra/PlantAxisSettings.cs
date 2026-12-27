using System;
using System.Collections.Generic;
using UNCAD.Core.QuickLine;

namespace UNCAD.Infra
{
    /// <summary>按 AutoCAD 配置档保存。整批图框只读取一次，预览重绘和规则试算都不访问注册表。</summary>
    internal static class PlantAxisSettings
    {
        internal static AxisLayoutDraft Read(Func<string, string, string> get)
        {
            var defaults = AxisLayoutDraft.Defaults;
            return new AxisLayoutDraft(
                get(ConfigKeys.AxisNumberPitch, defaults.NumberPitch),
                get(ConfigKeys.AxisLetterPitch, defaults.LetterPitch),
                get(ConfigKeys.AxisSkippedLetters, defaults.Skipped),
                get(ConfigKeys.AxisZones, defaults.Zones));
        }

        internal static void AddTo(IDictionary<string, string> values, AxisLayoutDraft draft)
        {
            values[ConfigKeys.AxisNumberPitch] = draft.NumberPitch;
            values[ConfigKeys.AxisLetterPitch] = draft.LetterPitch;
            values[ConfigKeys.AxisSkippedLetters] = draft.Skipped;
            values[ConfigKeys.AxisZones] = draft.Zones;
        }

        internal static PlantAxisLayout Current(Action<string> warn)
            => Resolve(Read(Settings.Get), warn);

        internal static PlantAxisLayout Resolve(AxisLayoutDraft draft, Action<string> warn)
        {
            if (draft.TryBuild(out var layout, out _, out string error)) return layout;
            // 外部修改过的配置不能悄悄套用半套规则，也不能阻断清单操作或覆盖原始值。
            warn?.Invoke("厂房轴网设置无效，本次使用默认轴网。请在 U1SET 的绘制标注页核对。" + error);
            return PlantAxisLayout.Default;
        }
    }
}
