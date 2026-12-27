using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace UNCAD.Core.QuickLine
{
    internal enum AxisSettingField { NumberPitch, LetterPitch, Skipped, Zones }

    /// <summary>轴网配置的编辑值。注册表和设置试算走同一个校验入口，错误不部分生效。</summary>
    internal sealed class AxisLayoutDraft
    {
        private const string Latin = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        private static readonly Regex Range = new Regex(
            @"^([0-9]{1,6}|[A-Za-z]{1,4})\s*[-~～—–至]\s*([0-9]{1,6}|[A-Za-z]{1,4})\s*[=＝]\s*(.+)$",
            RegexOptions.CultureInvariant);
        private static readonly Regex Length = new Regex(
            @"^([0-9]+(?:\.[0-9]+)?)\s*(mm|m|毫米|米)?$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        internal static AxisLayoutDraft Defaults { get; } = new AxisLayoutDraft(
            "4800", "4800", "IOZ", "1-5=9600\r\n61-65=9600");

        internal AxisLayoutDraft(string numberPitch, string letterPitch, string skipped, string zones)
        {
            NumberPitch = (numberPitch ?? "").Trim();
            LetterPitch = (letterPitch ?? "").Trim();
            Skipped = (skipped ?? "").Trim();
            Zones = (zones ?? "").Trim();
        }

        internal string NumberPitch { get; }
        internal string LetterPitch { get; }
        internal string Skipped { get; }
        internal string Zones { get; }

        internal PlantAxisLayout BuildDefault()
        {
            if (TryBuild(out var layout, out _, out string error)) return layout;
            throw new InvalidOperationException(error);
        }

        internal bool TryBuild(out PlantAxisLayout layout, out AxisSettingField field, out string error)
        {
            layout = null;
            field = AxisSettingField.NumberPitch;
            error = "数字轴默认间距无效。请输入正整数毫米，例如 4800 或 4.8m。";
            if (!TryPitch(NumberPitch, out double numbers)) return false;
            field = AxisSettingField.LetterPitch;
            error = "字母轴默认间距无效。请输入正整数毫米，例如 4800 或 4.8m。";
            if (!TryPitch(LetterPitch, out double letters)) return false;
            field = AxisSettingField.Skipped;
            string skip = Regex.Replace(Skipped, @"[\s,，、;；]+", "").ToUpperInvariant();
            error = "跳过字母只能填写 A 到 Z，至少保留两个可用字母。留空使用全部字母。";
            if (skip.Any(c => Latin.IndexOf(c) < 0)) return false;
            string alphabet = new string(Latin.Except(skip).ToArray());
            if (alphabet.Length < 2) return false;

            field = AxisSettingField.Zones;
            var numberZones = new List<AxisZone>();
            var letterZones = new List<AxisZone>();
            int index = 0;
            foreach (string raw in Zones.Split(new[] { '\n', '\r', ';', '；' },
                StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                string prefix = "第 " + (++index) + " 段轴距";
                Match m = Range.Match(line);
                error = prefix + "格式无效。请按 1-5=9600 或 H-J=6m 填写，每段一行。";
                if (!m.Success || !TryPitch(m.Groups[3].Value, out double pitch)) return false;
                string from = m.Groups[1].Value.ToUpperInvariant();
                string to = m.Groups[2].Value.ToUpperInvariant();
                bool numeric = char.IsDigit(from[0]);
                if (numeric != char.IsDigit(to[0])) return false;
                long start, end;
                if (numeric)
                {
                    start = long.Parse(from, CultureInfo.InvariantCulture);
                    end = long.Parse(to, CultureInfo.InvariantCulture);
                }
                else if (!PlantAxisLayout.TryIndex(from, alphabet, out start)
                    || !PlantAxisLayout.TryIndex(to, alphabet, out end))
                {
                    error = prefix + "含已跳过的字母，请核对 " + from + " 和 " + to + "。";
                    return false;
                }
                if (end <= start)
                {
                    error = prefix + "的终点必须大于起点。两条不同轴线之间才有跨度。";
                    return false;
                }
                var zones = numeric ? numberZones : letterZones;
                if (zones.Any(z => z.Start < end && start < z.End))
                {
                    error = prefix + "与前面的区间重叠。两段可以共用端点，例如 1-5 和 5-8。";
                    return false;
                }
                zones.Add(new AxisZone(start, end, pitch));
            }
            layout = new PlantAxisLayout(alphabet, new AxisScale(numbers, numberZones),
                new AxisScale(letters, letterZones));
            error = "";
            return true;
        }

        // 配置按整毫米存算，只允许可精确折算为整毫米的米数，避免把 9.6 当成 9.6 毫米。
        private static bool TryPitch(string text, out double value)
        {
            value = 0;
            Match m = Length.Match(text);
            if (!m.Success || !decimal.TryParse(m.Groups[1].Value,
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal mm)
                || mm <= 0 || mm > int.MaxValue) return false;
            string unit = m.Groups[2].Value;
            if (unit == "米" || string.Equals(unit, "m", StringComparison.OrdinalIgnoreCase))
                mm *= 1000;
            if (mm > int.MaxValue || mm != decimal.Truncate(mm)) return false;
            value = (double)mm;
            return true;
        }
    }
}
