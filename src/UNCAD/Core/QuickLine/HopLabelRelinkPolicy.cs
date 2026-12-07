using System;

namespace UNCAD.Core.QuickLine
{
    /// <summary>
    /// Xauto/U1R 开洞换线（Line → 带洞 Polyline）时，U1LX 线关联要不要改挂到
    /// 新实体上的判定（3.8.0.16）。
    ///
    /// 只有“本来就指向被替换那条线”的关联才改挂。Xauto 的扫描会把几何上靠近
    /// 线段的任意毫米数文字配对成该段的毫米标——包括现场手写的设备预留标
    /// （D-043：横排、整数尾 0mm，关联通常是复制残留的 "0" 或悬空句柄）。
    /// 旧实现在开洞后无条件给“该段毫米标”补写 U1LX 关联，于是预留标被补上
    /// 一条活线关联；下一次 U1F/U1U 的 D-043 排除口（关联解析到活线即判在役
    /// 标注）不再收它——现场表现为“Xauto 之后横着的毫米标识别不到（设备预留）”。
    /// 无关联/垃圾关联的文字改挂只会制造假在役标注，所以一律不动；它们仍由
    /// 下一次扫描按几何重新配对。
    /// </summary>
    public static class HopLabelRelinkPolicy
    {
        /// <summary>
        /// 文字的旧关联句柄是否就是被替换的实体。空、垃圾（"0"）、悬空或指向
        /// 别的实体都不算——不补写新关联。
        /// </summary>
        public static bool ShouldRelink(string associatedLineHandle,
            string replacedLineHandle)
        {
            string associated = (associatedLineHandle ?? string.Empty).Trim();
            string replaced = (replacedLineHandle ?? string.Empty).Trim();
            if (associated.Length == 0 || replaced.Length == 0) return false;
            return string.Equals(associated, replaced,
                StringComparison.OrdinalIgnoreCase);
        }
    }
}
