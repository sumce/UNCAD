using System.Collections.Generic;
using UNCAD.Core.Excel;
using UNCAD.Core.Text;

namespace UNCAD.Core.Fill
{
    /// <summary>
    /// 3.0.0.17 机台身份守卫（现场报告：U1F 会把复制过来之前的预留米数算进
    /// 新机台）。图框携带的旧 frameinfo_json 记录与 CABLE_INFO 预留建议值属于
    /// 「图框原来的那台机」；U1F 允许改选机台（复制改号 / 换机台重定义），
    /// 选了别的机台时旧记录与建议值必须整体丢弃，不得流进新机台的清单、
    /// 电缆公式与 JSON。同机台场景不受影响：重跑 U1F（复用记录）、同机台
    /// 第二只框（保留建议值预填）、跨文件搬场（D-052-C 收下的记录身份一致）。
    /// 纯 Core 判定，无 CAD/IO；调用时机=机台选定之后、清单规划之前。
    /// </summary>
    public static class FrameRedefineGuard
    {
        /// <summary>按所选机台过滤旧记录与建议值：不匹配返回 null 并清空建议值；
        /// note 非空时由调用方写命令行说明丢弃了什么（用户看得见，不是静默丢弃）。</summary>
        public static FrameInfoJsonRecord Apply(ExistingFillIdentity frameIdentity,
            FrameInfoJsonRecord previous, MachineRow picked,
            ref double? deviceReserveHintMm, out string note)
            => Apply(frameIdentity, previous, picked, ref deviceReserveHintMm, out note, null);

        internal static FrameInfoJsonRecord Apply(ExistingFillIdentity frameIdentity,
            FrameInfoJsonRecord previous, MachineRow picked,
            ref double? deviceReserveHintMm, out string note, IReadOnlyList<MachineRow> machineRows)
        {
            note = "";
            picked = picked ?? new MachineRow();
            // 没有物理身份 = 全新图框：外来记录早已被句柄校验拒绝，无可丢弃。
            if (frameIdentity == null
                || string.IsNullOrWhiteSpace(frameIdentity.MachineId))
                return previous;

            // 3.2.0.5：空机台号记录 = 本会话合成（D-043 毫米标吸收 / 块A 的
            // CABLE_INFO 恢复兜底），不是图框旧信息——同机/改机两分支都不丢。
            // D-052 附录7（3.2.0.4）：横排 0mm 标记是用户对"所选机台"的现场
            // 意图；U1F 吸收产出的正是空机台号记录，此前会被下面的分支静默
            // 丢弃（命令行刚宣布"计入设备内预留"、确认窗却预填 0，改机分支
            // 还打印"记录属于机台 "+空名）。带机台号的旧记录防御不变。
            if (previous != null && string.IsNullOrWhiteSpace(previous.MachineId))
                return previous;

            bool frameOwnsPicked = IdentityTextNormalizer.Equals(
                frameIdentity.MachineId, picked.MachineId)
                && (string.IsNullOrWhiteSpace(frameIdentity.DeviceName)
                    || string.IsNullOrWhiteSpace(picked.CircuitName)
                    || CircuitIdentityKey.NameComparer.Equals(frameIdentity.DeviceName,
                        picked.CircuitName));
            if (frameOwnsPicked)
            {
                // 物理身份就是所选机台：记录仍指向别的机台（幽灵残留）时同样丢弃，
                // 不能让 A 机的记录给 A 机的框写 B 机的历史。
                if (previous != null && !RecordMatches(previous, picked))
                {
                    note = "图框 JSON 记录属于机台 " + previous.MachineId
                        + "，与本次选择的 " + picked.MachineId + " 不符，"
                        + "已丢弃其设备内预留/替代型号/更新历史。";
                    return null;
                }
                if (machineRows != null && previous != null
                    && !string.IsNullOrWhiteSpace(previous.DeviceName)
                    && !FillCatalogSubstitution.CanReuseRecord(previous, picked, machineRows))
                {
                    deviceReserveHintMm = null;
                    note = "机台 " + picked.MachineId + " 的回路 " + picked.CircuitName
                        + " 无法确认旧上游 " + previous.Fr + " 与所选上游 " + picked.Fr
                        + " 属于同一回路，不继承旧预留、替代项与历史。";
                    return null;
                }
                return previous;
            }

            // 改选了别的机台：旧记录与源框 CABLE_INFO 建议值全部丢弃。
            deviceReserveHintMm = null;
            if (previous != null)
                note = "本图框原属机台 " + frameIdentity.MachineId
                    + "，已按 " + picked.MachineId + " " + picked.CircuitName
                    + " 重新定义：原机台的设备内预留/替代型号/更新历史与"
                    + " CABLE_INFO 建议值不继承，请按新机台重新确认。";
            else
                note = "本图框原属机台 " + frameIdentity.MachineId
                    + "，已按 " + picked.MachineId + " " + picked.CircuitName
                    + " 重新定义：源框 CABLE_INFO 建议值不继承，"
                    + "设备内预留请按新机台重新填写。";
            return null;
        }

        /// <summary>记录身份与所选机台一致（旧记录的 DeviceName 可为空=v1 遗留）。</summary>
        private static bool RecordMatches(FrameInfoJsonRecord record, MachineRow picked)
            => IdentityTextNormalizer.Equals(record.MachineId, picked.MachineId)
                && (string.IsNullOrWhiteSpace(record.DeviceName)
                    || CircuitIdentityKey.NameComparer.Equals(record.DeviceName,
                        picked.CircuitName));
    }
}
