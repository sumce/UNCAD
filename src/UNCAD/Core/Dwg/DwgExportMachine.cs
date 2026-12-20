using System.Collections.Generic;

namespace UNCAD.Core.Dwg
{
    /// <summary>一台机台的交付结果。图框数包括待确认项，已确认回路按身份去重并保留上游。</summary>
    public sealed class DwgExportMachine
    {
        public string MachineId { get; set; }
        public string FilePath { get; set; }
        public List<string> Circuits { get; set; } = new List<string>();
        /// <summary>结果窗保留原选择中的每台机台，只有实际写出的行才有路径。</summary>
        public string DeliveryStatus { get; set; } = "已导出";
        public string CoverageDetails { get; set; } = "";
        public string FrameDetails { get; set; } = "";
        /// <summary>本次选集中该机台的图框数量（结果窗也保留跳过的机台）。</summary>
        public int Frames { get; set; }
    }
}
