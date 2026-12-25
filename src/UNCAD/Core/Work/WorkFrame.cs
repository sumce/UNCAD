using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Dwg;
using UNCAD.Core.Fill;
using UNCAD.Core.Excel;

namespace UNCAD.Core.Work
{
    /// <summary>当前空间的一张图框。保留实际读取的键，绝不由上游显示值反推身份。</summary>
    internal sealed class WorkFrame
    {
        internal WorkFrame(XLayoutFrameItem item, string warning = "", FrameInfoJsonRecord record = null)
        {
            Item = item ?? throw new ArgumentNullException(nameof(item));
            Warning = (warning ?? "").Trim();
            Record = Warning.Length == 0 ? record : null;
            RecordText = RecordSummary(Record);
        }

        internal XLayoutFrameItem Item { get; }
        internal string Warning { get; }
        internal string RecordText { get; }
        internal FrameInfoJsonRecord Record { get; }

        // 不使用今天的配置补齐历史空值，不把“图上实测 + 预留”的差额猜成统一预留。
        private string RecordSummary(FrameInfoJsonRecord record)
        {
            if (record == null || Warning.Length > 0) return "";
            var parts = new List<string>();
            void Add(string name, string value, string unit)
            {
                if (!string.IsNullOrWhiteSpace(value)) parts.Add(name + " " + value.Trim() + " " + unit);
            }
            Add("合计", record.TotalCableM, "m");
            Add("实测", record.MeasuredCableM, "m");
            Add("盘箱预留", record.PanelReserveMm, "mm");
            Add("设备预留", record.DeviceReserveMm, "mm");
            return parts.Count == 0 ? "" : "上次记录  ·  " + string.Join("  /  ", parts);
        }
    }

    internal enum WorkState
    {
        Selected, Candidate, Missing, Conflict, Pending, Duplicate, Extra, Unverified, Review
    }

    /// <summary>一行对应一个真实图框或台账中可确定的缺项。缺项无句柄，不可勾选或定位。</summary>
    internal sealed class WorkRow
    {
        internal WorkRow(WorkFrame frame, bool duplicate, XLayoutUpstreamResolution upstream,
            bool included, WorkState state, MachineRow source, string reason)
        {
            Frame = frame;
            // 仅允许全空间内已核实的唯一配对作为本次预留计算的依据。
            Matched = state == WorkState.Selected || state == WorkState.Candidate ? source : null;
            int sourceRow = source?.SourceRow ?? 0;
            Handle = frame.Item.Handle;
            Circuit = frame.Item.DeviceName;
            Upstream = upstream.FrameUpstream;
            Ledger = upstream.IsPending
                ? string.Join("、", upstream.LedgerCandidates) : upstream.LedgerUpstream;
            Included = included;
            State = state;
            RecordText = frame.RecordText;
            var detail = new[] {
                sourceRow > 0 ? "台账第 " + sourceRow + " 行" : "",
                reason, upstream.Note, frame.Warning,
                duplicate && state != WorkState.Duplicate ? "同时涉及重复组" : ""
            };
            Detail = string.Join("  ·  ", detail.Where(v => !string.IsNullOrWhiteSpace(v)));
        }

        internal WorkRow(CircuitSelection missing, int sourceRow, bool scanComplete)
        {
            Circuit = missing.CircuitName;
            Ledger = missing.UpstreamId;
            State = WorkState.Missing;
            Detail = (sourceRow > 0 ? "台账第 " + sourceRow + " 行  ·  " : "")
                + (scanComplete ? "当前空间未找到对应图框，请核对其他空间或图纸。"
                    : "存在无法读取的图框，暂不能确认此回路是否已绘制。");
            IncompleteScan = !scanComplete;
        }

        internal WorkFrame Frame { get; }
        internal MachineRow Matched { get; }
        public string Handle { get; } = "";
        public string Circuit { get; }
        public string Upstream { get; } = "";
        public string Ledger { get; } = "";
        public string Detail { get; }
        public string RecordText { get; } = "";
        public WorkState State { get; }
        public bool Included { get; }
        public bool HasFrame => Handle.Length != 0;
        public bool NeedsReview => HasFrame && State != WorkState.Selected
            && State != WorkState.Candidate && State != WorkState.Unverified;
        private bool IncompleteScan { get; }
        public string Status => State switch
        {
            WorkState.Selected => "已选",
            WorkState.Candidate => "可补选",
            WorkState.Missing => IncompleteScan ? "未核实" : "本空间未见",
            WorkState.Conflict => "上游冲突",
            WorkState.Pending => "待确认",
            WorkState.Duplicate => "重复组",
            WorkState.Extra => "台账外",
            WorkState.Review => "需核对",
            _ => "无基准"
        };
    }
}
