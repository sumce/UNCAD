namespace UNCAD.Core.Fill
{
    /// <summary>U1U 复核与工程量核对共用的图框记录字段名称。</summary>
    internal static class FrameFieldDisplay
    {
        internal static string Label(string field)
        {
            switch (field)
            {
                case "MachineId": return "机台 ID";
                case "DeviceName": return "回路名称";
                case "DeviceBlockName": return "设备块 DEVICENAME";
                case "Region": return "区域";
                case "CircuitKey": return "回路身份键";
                case "OriginalCableModel": return "设备电缆型号";
                case "BoqCableModel": return "清单电缆型号";
                case "BoqBusPlugBoxCode": return "母线插接箱编码";
                case "Substitutions": return "清单替代项";
                case "Fr": return "上游编号";
                case "Detail": return "配电信息";
                case "Seq": return "序号";
                case "HoseDiameter": return "软管直径";
                case "Next": return "上游类型";
                case "UpstreamAxis": return "上游轴位";
                case "DownstreamAxis": return "下游轴位";
                case "DeviceFloor": return "设备楼层";
                case "PanelFloor": return "盘柜楼层";
                case "FacilitySwitch": return "设施开关";
                case "MeasuredCableM": return "电缆实测长度（m）";
                case "PanelReserveMm": return "盘内/箱内预留（mm）";
                case "DeviceReserveMm": return "设备内预留（mm）";
                case "TotalCableM": return "电缆总长（m）";
                default: return field ?? "";
            }
        }
    }
}
