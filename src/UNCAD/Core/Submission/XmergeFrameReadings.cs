using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;

namespace UNCAD.Core.Submission
{
    /// <summary>
    /// 只收集合并核对所需的图框标注，不挑选冲突中的任何一个值。
    /// 归一化沿用 SubmissionRecordExtractor.Unique 的规则，保留源块句柄供核对。
    /// </summary>
    internal sealed class XmergeFrameReadings
    {
        internal static string FieldName(string tag)
        {
            switch (tag)
            {
                case ConnectionBlockFiller.TagUpstreamAxis: return "US 上游轴位";
                case ConnectionBlockFiller.TagDownstreamAxis: return "DS 下游轴位";
                case ConnectionBlockFiller.TagUpstreamInfo: return "上游配电";
                case FrameBlockFiller.TagCable: return "电缆";
                case FrameBlockFiller.TagConduit: return "线管";
                case "BRIDGE_FRAME_INFO": return "桥架";
                case DeviceBlockFiller.TagDeviceName: return "设备名称";
                case FrameBlockFiller.TagPower: return "机台编号";
                case FrameBlockFiller.TagDevice: return "图框回路";
                default: return "";
            }
        }

        private readonly List<(string Tag, string Value, string Handle)> _items =
            new List<(string, string, string)>();

        internal bool Capture(string tag, string value, string handle)
        {
            string key = (tag ?? "").Trim().ToUpperInvariant();
            if (FieldName(key).Length == 0) return false;
            string text = (value ?? "").Trim();
            if (text.Length > 0) _items.Add((key, text, handle));
            return true;
        }

        internal IEnumerable<(string Tag, string Details)> Conflicts()
        {
            foreach (var field in _items.GroupBy(item => item.Tag))
            {
                var groups = field.GroupBy(item => IdentityTextNormalizer.Key(item.Value),
                    StringComparer.OrdinalIgnoreCase).ToList();
                if (groups.Count < 2) continue;
                string details = string.Join("  ·  ", groups.Select(values =>
                    values.First().Value + " (" + string.Join("、", values.Select(v => "#" + v.Handle)
                        .Distinct(StringComparer.OrdinalIgnoreCase)) + ")"));
                yield return (field.Key, details);
            }
        }
    }
}
