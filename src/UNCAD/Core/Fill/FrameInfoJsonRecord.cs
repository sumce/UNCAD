using System;
using System.Collections.Generic;

namespace UNCAD.Core.Fill
{
    /// <summary>Persisted metadata for one drawing frame's frameinfo_json block.</summary>
    /// <remarks>
    /// Schema v2 (see <see cref="FrameInfoJsonCodec"/>): the persisted JSON is a nested
    /// document with identity/upstream/downstream/cable/drawing/meta/changes sections.
    /// This record stays flat because CAD-side consumers read the fields directly.
    /// v1 flat payloads are still accepted by <see cref="FrameInfoJsonCodec.Parse"/>.
    /// </remarks>
    public sealed class FrameInfoJsonRecord
    {
        public string SchemaVersion { get; set; } = FrameInfoJsonCodec.CurrentSchemaVersion;
        public string MachineId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string Region { get; set; } = "";

        /// <summary>
        /// 回路身份键（D-056 修订）：由持久明文（机台ID+回路名+上游编号）即时
        /// 计算，**不落盘**——JSON 保持明文可读、可人工反推；需要键的场合
        /// （U1U 匹配、整机回路校验）随取随算，两侧口径永远一致。
        /// </summary>
        public string CircuitKey => CircuitIdentityKey.Of(MachineId, DeviceName, Fr);
        public string OriginalCableModel { get; set; } = "";
        public string BoqCableModel { get; set; } = "";
        public string BoqBusPlugBoxCode { get; set; } = "";
        /// <summary>
        /// D-060：全类别清单替代项——用户为「未匹配固定清单」的原始行确认的固定
        /// 清单项（类别 + 未匹配时的原始行身份 → 清单编码）。U1U 重新规划出同一条
        /// 未匹配行时据此沿用，不再重复询问。电缆另有上面的 BoqCableModel；母线
        /// 插接箱只走 BoqBusPlugBoxCode（D-015 的沿用条件更严），不进此列表。
        /// 老 JSON 没有该字段（空列表），首次 U1U 照旧询问。
        /// </summary>
        public List<FrameInfoJsonSubstitution> Substitutions { get; set; }
            = new List<FrameInfoJsonSubstitution>();
        public string Fr { get; set; } = "";
        public string Detail { get; set; } = "";
        public string Seq { get; set; } = "";
        public string HoseDiameter { get; set; } = "";
        public string Next { get; set; } = "";
        public string UpstreamAxis { get; set; } = "";
        public string DownstreamAxis { get; set; } = "";
        public string DeviceFloor { get; set; } = "";
        public string PanelFloor { get; set; } = "";
        public string FacilitySwitch { get; set; } = "";
        public string LastModifiedUtc { get; set; } = "";
        public string LastModifiedUser { get; set; } = "";
        /// <summary>
        /// D-057：本图框当前这份清单的创建时间（最近一次 U1F，UTC “o” 格式）。
        /// U1F 是重定义模式（每次重写图框信息），所以“创建时间”= 最近一次 U1F
        /// 的时间；U1U 沿用不改。制图信息表的 (U1F创建时间) 占位符取这里。
        /// 老 JSON 没有该字段（空串），展示时退回 <see cref="LastModifiedUtc"/>。
        /// </summary>
        public string FilledUtc { get; set; } = "";
        /// <summary>
        /// D-057：最近一次写入本记录的命令（"U1F" / "U1U"；老 JSON 为空串）。
        /// (U1U更新时间) 只在它为 U1U 时才有值——刚做完 U1F 的图框还没被 U1U
        /// 更新过。
        /// </summary>
        public string LastCommand { get; set; } = "";

        /// <summary>
        /// 写入时所属图框的句柄（meta.frameHandle）。老 JSON 没有该字段（空串），
        /// 读取方必须按“无绑定=不校验”的兼容语义处理。用于防止图框移动后
        /// 遗留的 frameinfo_json 块被几何归属错误地认领（幽灵机台，2026-11-02）。
        /// </summary>
        public string FrameHandle { get; set; } = "";

        /// <summary>
        /// 该记录是否属于给定机台（用于写入前的继承守卫）：
        /// 记录无机台号（老/空记录）或与目标机台一致才算自己的；
        /// 他机的遗留记录（复制图框带走的旧 JSON）不得被继承。
        /// </summary>
        public bool BelongsToMachine(string machineId)
        {
            string mine = (MachineId ?? "").Trim();
            if (mine.Length == 0) return true;
            return UNCAD.Core.Text.IdentityTextNormalizer.Comparer
                .Equals(mine, (machineId ?? "").Trim());
        }

        /// <summary>
        /// 该记录是否明显属于另一个图框：双方句柄都非空且不等才算外块；
        /// 任一侧为空（老 JSON 或调用方未提供）一律放行，保持旧图兼容。
        /// </summary>
        public bool IsForeignTo(string expectedFrameHandle)
        {
            string mine = (FrameHandle ?? "").Trim();
            string theirs = (expectedFrameHandle ?? "").Trim();
            if (mine.Length == 0 || theirs.Length == 0) return false;
            return !string.Equals(mine, theirs, StringComparison.OrdinalIgnoreCase);
        }

        // v2 cable reserve fields (all persisted as strings, empty when unknown).
        public string MeasuredCableM { get; set; } = "";
        public string PanelReserveMm { get; set; } = "";
        public string DeviceReserveMm { get; set; } = "";
        public string TotalCableM { get; set; } = "";

        public List<FrameInfoJsonChange> Changes { get; set; }
            = new List<FrameInfoJsonChange>();
    }

    /// <summary>D-060：一条清单替代——某个类别的原始行（未匹配时的名称/描述）→ 清单编码。</summary>
    public sealed class FrameInfoJsonSubstitution
    {
        /// <summary><see cref="TableFillCategory"/> 的枚举名（稳定、与界面语言无关）。</summary>
        public string Category { get; set; } = "";
        /// <summary>被替代的原始行身份（<see cref="FillCatalogSubstitution.SourceKey"/>）。</summary>
        public string Source { get; set; } = "";
        public string Code { get; set; } = "";
    }

    public sealed class FrameInfoJsonChange
    {
        public string TimestampUtc { get; set; } = "";
        public string Command { get; set; } = "";
        public string Field { get; set; } = "";
        public string Before { get; set; } = "";
        public string After { get; set; } = "";
        public string Note { get; set; } = "";
    }
}
