using System.Collections.Generic;
using System.Globalization;
using UNCAD.Core.Text;

namespace UNCAD.Core.Fill
{
    /// <summary>
    /// 现场规则（2026-12-08 用户口径）：设备内预留最少 100mm。U1U 在设备内
    /// 预留为 0（没有记录 / 没有吸收到横排标记 / 用户留空）或低于 100mm 时
    /// 在清单确认窗、批量预留窗和结果备注里提示一次；提示不自动填值、不阻止
    /// 写入——最终值仍是用户核对后确认的值。
    /// </summary>
    public static class DeviceReserveMinimum
    {
        /// <summary>设备内预留最少要求的毫米数。</summary>
        public const double Millimeters = 100d;
        public const double MaxMillimeters = 100000d;

        /// <summary>可写范围与 100mm 提醒分开。两个界限同时成立也排除了 NaN / 无穷。</summary>
        public static bool IsValid(double millimeters)
            => millimeters >= 0d && millimeters <= MaxMillimeters;

        public static bool IsBelowMinimum(double millimeters)
            => millimeters < Millimeters;

        /// <summary>批量 U1U 在写入前集中核对零预留或无效值。无实测电缆时没有可核对的预留。</summary>
        internal static bool NeedsBatchReview(CableReserveInfo reserve)
            => reserve != null && (reserve.DeviceReserveMillimeters == 0d
                || !IsValid(reserve.DeviceReserveMillimeters));

        /// <summary>提醒文本；达到最少要求时返回空串。</summary>
        public static string BuildReminder(double millimeters)
        {
            if (!IsBelowMinimum(millimeters)) return string.Empty;
            if (millimeters <= 0d)
            {
                return "设备内预留为 0mm（未填写也按 0 计），现场要求最少 "
                    + FormatMinimum() + "，请核对。";
            }
            return "设备内预留 " + TextFormatter.FormatNum(millimeters)
                + "mm 低于现场最少要求 " + FormatMinimum() + "，请核对。";
        }

        /// <summary>
        /// 解析界面输入：空白按 0（=没有填写）处理，非法输入返回 null，
        /// 交给既有的 0~100000 校验报错，不在这里重复判错。
        /// </summary>
        public static double? TryParseReserve(string text)
        {
            string value = (text ?? string.Empty).Trim();
            if (value.Length == 0) return 0d;
            if ((double.TryParse(value, NumberStyles.Float,
                     CultureInfo.InvariantCulture, out double parsed)
                 || double.TryParse(value, NumberStyles.Float,
                     CultureInfo.CurrentCulture, out parsed)) && IsValid(parsed))
                return parsed;
            return null;
        }

        /// <summary>历史记录沿用输入校验；没有记录须与明确保存的 0 区分。</summary>
        internal static double? TryParseRecordedReserve(string text)
            => string.IsNullOrWhiteSpace(text) ? null : TryParseReserve(text);

        /// <summary>按界面文本生成提醒；非法输入不提醒（校验层会报错）。</summary>
        public static string BuildReminderFromText(string text)
            => TryParseReserve(text) is double millimeters
                ? BuildReminder(millimeters)
                : string.Empty;

        /// <summary>批量核对时单列没有预留的图框，避免与已有少量预留的回路混在一起。</summary>
        public static string BuildBatchReminder(IEnumerable<string> values)
        {
            int zero = 0;
            int low = 0;
            foreach (string text in values)
            {
                double? value = TryParseReserve(text);
                if (value == 0d) zero++;
                else if (value > 0d && IsBelowMinimum(value.Value)) low++;
            }
            if (zero == 0 && low == 0) return string.Empty;
            var parts = new List<string>();
            if (zero > 0) parts.Add(zero + " 行设备内预留为 0（含留空）");
            if (low > 0) parts.Add(low + " 行已填写但低于最低要求");
            return string.Join("，", parts) + "。请按现场最低要求 " + FormatMinimum() + " 核对。";
        }

        private static string FormatMinimum()
            => TextFormatter.FormatNum(Millimeters) + "mm";
    }
}
