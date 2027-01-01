using System;
using System.Collections.Generic;

namespace UNCAD.Core.Submission
{
    public sealed class SubmissionRecord
    {
        public string MachineId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        /// <summary>D-056：frameinfo_json 的回路身份键（老图框为空串）。</summary>
        public string CircuitKey { get; set; } = "";
        /// <summary>
        /// D-057：清单（BOQ）设备列的列名。同机台有同名回路（上游编号不同）时为
        /// “回路名（上游 X）”，否则等于 <see cref="DeviceName"/>。由
        /// <see cref="BoqDeviceLabels.Apply"/> 在写清单前补上；空 = 未补，按回路名。
        /// </summary>
        public string DeviceLabel { get; set; } = "";
        internal BoqWriteScope WriteScope { get; set; }
        /// <summary>D-057：回路的上游编号（已去掉槽位/轴位标注）；清单 DATA 行按它区分同名回路。</summary>
        public string UpstreamId { get; set; } = "";
        public string PanelType { get; set; } = "";
        // Preserved from the device block when the edited table uses a BOQ substitute.
        public string OriginalCable { get; set; } = "";
        public string Cable { get; set; } = "";
        public string CableMeters { get; set; } = "";
        /// <summary>来自机台数据源 Excel 的 U_电缆长度（领线长度，仅供导出 DATA 参考显示）。</summary>
        public string ReferenceCableMeters { get; set; } = "";
        public string Fr { get; set; } = "";
        public string Detail { get; set; } = "";
        public string Diameter { get; set; } = "";
        public string FlexibleConduitMeters { get; set; } = "";
        public string BridgeInfo { get; set; } = "";
        public string BridgeMeters { get; set; } = "";
        public string ConduitInfo { get; set; } = "";
        public string ConduitMeters { get; set; } = "";
        public string DownstreamAxis { get; set; } = "";
        public string UpstreamAxis { get; set; } = "";
        public List<SubmissionMaterial> Materials { get; set; } = new List<SubmissionMaterial>();
        // CAD 表中存在但无法匹配固定清单而被排除的材料行(序号非 x.y 且无编码),
        // 用于提交期硬对账:非空即说明 xlsx 将与图框实际内容不一致。
        public List<string> DroppedRows { get; set; } = new List<string>();
        // 自动记录读取到的表格总行数，用于区分“未读到表格”和“表格没有材料行”。
        public int TableRowsRead { get; set; }
        // 框选到的文字/多行文字实体数（诊断：用户框到的可能是文字画的表，而不是 AutoCAD 表格）。
        public int TextEntityCount { get; set; }
    }

    public sealed class SubmissionMaterial
    {
        public string Number { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Unit { get; set; } = "";
        public string Quantity { get; set; } = "";
        public string Code { get; set; } = "";
    }

    public sealed class SubmissionSourceData
    {
        public SubmissionSourceData()
        {
            Attributes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        }

        public Dictionary<string, List<string>> Attributes { get; }
        public List<string> DynamicValues { get; } = new List<string>();
        public List<string> TableValues { get; } = new List<string>();
        public int TextEntityCount { get; set; }
        public List<List<string>> TableRows { get; } = new List<List<string>>();
        public List<string> TableReadErrors { get; } = new List<string>();

        public void AddTableRow(params string[] values)
        {
            var row = new List<string>();
            foreach (string value in values ?? new string[0])
            {
                string text = (value ?? "").Trim();
                row.Add(text);
                if (text.Length > 0) TableValues.Add(text);
            }
            TableRows.Add(row);
        }

        public void AddAttribute(string tag, string value)
        {
            string key = (tag ?? "").Trim();
            string text = (value ?? "").Trim();
            if (key.Length == 0 || text.Length == 0) return;
            if (!Attributes.TryGetValue(key, out List<string> values))
            {
                values = new List<string>();
                Attributes[key] = values;
            }
            values.Add(text);
        }
    }

    public sealed class SubmissionWriteResult
    {
        public bool ReplacedExisting { get; set; }
        public int RemovedDetailRows { get; set; }
        public string FilePath { get; set; }
        public string SubmittedAt { get; set; }
        public string UpdatedAt { get; set; }
    }

    /// <summary>Results from one lock/load/write cycle containing several frame records.</summary>
    public sealed class SubmissionBatchWriteResult
    {
        public string FilePath { get; set; } = "";
        public string UpdatedAt { get; set; } = "";
        public List<SubmissionWriteResult> Records { get; } = new List<SubmissionWriteResult>();
        public int AddedCount { get; set; }
        public int ReplacedCount { get; set; }
        public int RemovedDetailRows { get; set; }
    }
}
