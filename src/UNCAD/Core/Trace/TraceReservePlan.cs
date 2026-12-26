using System;
using System.Collections.Generic;
using UNCAD.Core.Fill;
using UNCAD.Core.Work;

namespace UNCAD.Core.Trace
{
    /// <summary>只读预检。设备预留遵循更新模式，复制源和失效身份不能作为历史基准。</summary>
    internal sealed class TraceReservePlan
    {
        private TraceReservePlan() { }

        internal double? DeviceMm { get; private set; }
        internal string Source { get; private set; } = "";
        internal string Marker { get; private set; } = "";
        internal string Warning { get; private set; } = "";
        internal bool CanEstimate { get; private set; }

        internal static TraceReservePlan Read(WorkRow row, string cableInfo,
            List<DeviceReserveMarkerHit> markers, bool enabled)
        {
            var result = new TraceReservePlan();
            bool suspect = row.Frame.Warning.Length > 0;
            var recorded = row.Frame.Record?.DeviceReserveMm;
            double? device = DeviceReserveMinimum.TryParseRecordedReserve(recorded);
            string source = "图框记录";
            bool invalidCableInfo = false;
            if (!suspect && string.IsNullOrWhiteSpace(recorded)
                && CableReserveReview.TryParseDeviceReserveMillimeters(cableInfo, out double recovered,
                    out invalidCableInfo))
            {
                device = recovered;
                source = "图框电缆信息";
            }

            if (markers?.Count == 1 && suspect)
            {
                result.Marker = markers[0].Handle;
                result.Warning = "图框身份需复核。横排标记单列，未沿用源框预留。";
                return result;
            }
            if (markers?.Count > 1)
                result.Warning = "存在多处横排毫米标。未自动吸收，请核对是否有预留混入实测。";
            if (suspect) return result;

            result.DeviceMm = DeviceReserveMarker.Decide(enabled, markers, device, out var absorbed);
            if (absorbed.Count > 0)
            {
                result.Marker = markers[0].Handle;
                source = "图面横排标记「" + markers[0].Text + "」计入设备预留，不计入实测。";
            }
            result.Source = source;
            if (!result.DeviceMm.HasValue)
            {
                if (result.Warning.Length == 0)
                {
                    string reason = !string.IsNullOrWhiteSpace(recorded) ? "图框记录中的设备预留无效"
                        : invalidCableInfo ? "图框电缆信息中的设备预留无效" : "缺少设备预留";
                    result.Warning = reason + "。请用 U1U 核对，暂不估算合计。";
                }
                return result;
            }
            result.CanEstimate = row.Matched != null && result.Warning.Length == 0;
            return result;
        }
    }
}
