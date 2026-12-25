using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Search;

namespace UNCAD.Core.Trace
{
    /// <summary>原图框已保存的字段变化。按记录顺序倒序展示，不虚构单段的历史长度。</summary>
    internal sealed class TraceHistoryItem
    {
        private TraceHistoryItem(FrameInfoJsonChange change)
        {
            Field = FrameFieldDisplay.Label(change.Field);
            Command = change.Command ?? "";
            Before = Display(change.Before);
            After = Display(change.After);
            When = DateTimeOffset.TryParse(change.TimestampUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var time)
                ? time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "—";
        }

        public string Field { get; }
        public string When { get; }
        public string Command { get; }
        public string Before { get; }
        public string After { get; }
        private static string Display(string text) =>
            string.IsNullOrWhiteSpace(text) ? "（空）" : SearchItem.SingleLine(text);

        internal static IReadOnlyList<TraceHistoryItem> Read(FrameInfoJsonRecord record) =>
            record?.Changes?.Where(c => !string.IsNullOrWhiteSpace(c?.Field))
                .Reverse().Take(FrameInfoJsonCodec.MaxChanges).Select(c => new TraceHistoryItem(c)).ToArray()
                ?? Array.Empty<TraceHistoryItem>();
    }

    internal static class TraceRecordReview
    {
        /// <summary>只对照来源明确且两侧都存在的同义字段。故意保留的首次型号、清单替代和直径不参加。</summary>
        internal static IEnumerable<TraceEvidence> Compare(
            FrameInfoJsonRecord record, MachineRow row, string handle)
        {
            if (record == null || row == null) yield break;
            var values = new (string Field, string Ledger)[] {
                (nameof(record.Region), row.Region), (nameof(record.Detail), row.Detail),
                (nameof(record.Seq), row.Seq), (nameof(record.Next), row.Next),
                (nameof(record.UpstreamAxis), row.UpstreamAxis), (nameof(record.DownstreamAxis), row.DownstreamAxis),
                (nameof(record.DeviceFloor), row.DeviceFloor), (nameof(record.PanelFloor), row.PanelFloor),
                (nameof(record.FacilitySwitch), row.FacilitySwitch)
            };
            string source = row.SourceRow > 0 ? $"台账第 {row.SourceRow} 行" : "本地台账";
            foreach (var pair in values)
            {
                string stored = SearchItem.SingleLine(FrameInfoJsonRecordUpdater.GetFieldValue(record, pair.Field));
                string current = SearchItem.SingleLine(pair.Ledger);
                if (stored.Length == 0 || current.Length == 0 ||
                    StringComparer.OrdinalIgnoreCase.Equals(SearchItem.FoldWidth(stored), SearchItem.FoldWidth(current)))
                    continue;
                yield return new TraceEvidence(TraceKind.Field, FrameFieldDisplay.Label(pair.Field),
                    $"图框记录 {stored}  /  {source} {current}", handle: handle);
            }
        }
    }
}
