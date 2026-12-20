using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Core.Submission
{
    /// <summary>
    /// 一次 CAD 事务 + BOQ 文件跨资源提交的最终边界状态（#34）。
    /// 只描述事实：图纸是否已提交、本批 BOQ 最终处于什么状态。
    /// </summary>
    public enum CadBoqOutcome
    {
        /// <summary>CAD 写事务未提交（未写入或已回滚），本批 BOQ 尚未开始写入（图纸和 BOQ 均未修改）。</summary>
        CadNotCommittedBoqUntouched,
        /// <summary>CAD 已提交；BOQ 按 D-034/D-044 业务规则跳过（缺回路，正常业务结果）。</summary>
        CadCommittedBoqSkipped,
        /// <summary>CAD 已提交；BOQ 因整机回路未校验（读取失败/未知机台）未生成——失败结果，不得记成功。</summary>
        CadCommittedBoqUnverified,
        /// <summary>CAD 已提交且本批 BOQ 全部写入成功（唯一"两边都提交"的状态）。</summary>
        CadCommittedBoqWritten,
        /// <summary>CAD 已提交；BOQ 写入失败，但本批已写入文件全部恢复为修改前版本。</summary>
        CadCommittedBoqRestored,
        /// <summary>CAD 已提交；BOQ 写入失败且无法安全恢复（保留当前文件/旧版备份）。</summary>
        CadCommittedBoqUnsafe,
        /// <summary>无 CAD 事务的纯文件导出成功（如 U1DWG）。</summary>
        FileOnlyWritten,
        /// <summary>无 CAD 事务的文件导出失败，未生成文件。</summary>
        FileWriteFailed
    }

    /// <summary>
    /// #34 跨资源结果的统一措辞与操作记录口径：不允许把"CAD 已提交但 BOQ 失败"
    /// 记成成功；恢复失败时点名受影响文件并给出人工处置路径。
    /// </summary>
    public static class CrossResourceOutcomeText
    {
        /// <summary>
        /// OperationLog 的 Result 值：CAD 与文件都落地（或按 D-044 规则明确跳过 BOQ）
        /// 才算 SUCCESS；CAD 已提交但 BOQ 因未校验/失败未生成、以及任何回滚状态都是 FAILED。
        /// </summary>
        public static string OperationResult(CadBoqOutcome outcome)
        {
            switch (outcome)
            {
                case CadBoqOutcome.CadCommittedBoqWritten:
                case CadBoqOutcome.CadCommittedBoqSkipped:
                case CadBoqOutcome.FileOnlyWritten:
                    return "SUCCESS";
                default:
                    return "FAILED";
            }
        }

        /// <summary>是否允许向用户报告"成功"（CAD/文件与输出均完成，或按规则明确跳过）。</summary>
        public static bool ReportsSuccess(CadBoqOutcome outcome)
            => OperationResult(outcome) == "SUCCESS";

        /// <summary>提交边界说明（写入命令输出与 OperationLog.Detail 的事实字段）。</summary>
        public static string Boundary(CadBoqOutcome outcome)
        {
            switch (outcome)
            {
                case CadBoqOutcome.CadNotCommittedBoqUntouched:
                    return "提交边界=CAD 未提交（未写入或已回滚），BOQ 未开始写入（图纸与 BOQ 均未修改）";
                case CadBoqOutcome.CadCommittedBoqSkipped:
                    return "提交边界=CAD 图纸已提交，BOQ 未生成（按整机回路规则跳过）";
                case CadBoqOutcome.CadCommittedBoqUnverified:
                    return "提交边界=CAD 图纸已提交，BOQ 因整机回路未校验/读取失败未生成";
                case CadBoqOutcome.CadCommittedBoqWritten:
                    return "提交边界=CAD 图纸已提交，BOQ 已写入";
                case CadBoqOutcome.CadCommittedBoqRestored:
                    return "提交边界=CAD 图纸已提交，BOQ 写入失败且本批 BOQ 已恢复为修改前版本";
                case CadBoqOutcome.CadCommittedBoqUnsafe:
                    return "提交边界=CAD 图纸已提交，BOQ 写入失败且未能安全恢复（保留当前文件与旧版备份）";
                case CadBoqOutcome.FileOnlyWritten:
                    return "提交边界=文件已写出";
                case CadBoqOutcome.FileWriteFailed:
                    return "提交边界=文件未写出（未生成输出）";
                default:
                    return "提交边界=未知";
            }
        }

        /// <summary>下一步人工处置建议；正常成功为空串。</summary>
        public static string NextStep(CadBoqOutcome outcome)
        {
            switch (outcome)
            {
                case CadBoqOutcome.CadNotCommittedBoqUntouched:
                    return "下一步=排除失败原因后重跑命令（图纸与 BOQ 均保持原状）";
                case CadBoqOutcome.CadCommittedBoqSkipped:
                    return "下一步=全部回路画完后执行 U1S 生成清单；如该机台无需全部回路可在 U1SET 关闭「整机回路校验」";
                case CadBoqOutcome.CadCommittedBoqUnverified:
                    return "下一步=检查/刷新机台数据后重跑命令或执行 U1S 重新导出清单（CAD 图纸已更新，BOQ 未生成）";
                case CadBoqOutcome.CadCommittedBoqRestored:
                    return "下一步=重跑 U1S 重新导出清单（CAD 图纸已更新，BOQ 为修改前版本）";
                case CadBoqOutcome.CadCommittedBoqUnsafe:
                    return "下一步=核对受影响文件与保留备份；确认图纸后按备份手工恢复，或重跑 U1S 重新导出清单；不要覆盖外部最新版本";
                case CadBoqOutcome.FileWriteFailed:
                    return "下一步=排除文件占用/权限/共享目录断线问题后重跑命令";
                default:
                    return "";
            }
        }

        /// <summary>
        /// 组装 OperationLog.Detail / 命令输出用的事实串：覆盖校验事实 + 提交边界 +
        /// 受影响文件 + 下一步。异常原文由调用方通过 OperationLogScope.Fail(detail, ex)
        /// 或命令输出追加，避免在两层重复拼接。
        /// </summary>
        public static string Detail(CadBoqOutcome outcome, string coverageDetail = null,
            IEnumerable<string> affectedFiles = null, string extra = null,
            string nextStepOverride = null)
        {
            var parts = new List<string>();
            string coverage = (coverageDetail ?? "").Trim();
            if (coverage.Length > 0) parts.Add(coverage);
            parts.Add(Boundary(outcome));
            List<string> files = (affectedFiles ?? Enumerable.Empty<string>())
                .Where(file => !string.IsNullOrWhiteSpace(file))
                .Select(file => file.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (files.Count > 0)
                parts.Add("受影响文件=" + string.Join("；", files));
            string extraText = (extra ?? "").Trim();
            if (extraText.Length > 0) parts.Add(extraText);
            string next = string.IsNullOrWhiteSpace(nextStepOverride)
                ? NextStep(outcome) : "下一步=" + nextStepOverride.Trim();
            if (next.Length > 0) parts.Add(next);
            return string.Join("；", parts);
        }

        /// <summary>恢复不完整时的醒目命令提示（不含原始异常，调用方另附 ex.Message）。</summary>
        public static string CommandWarning(CadBoqOutcome outcome, string affected = null)
        {
            switch (outcome)
            {
                case CadBoqOutcome.CadNotCommittedBoqUntouched:
                    return "图纸和 BOQ 修改均已回滚";
                case CadBoqOutcome.CadCommittedBoqSkipped:
                    return "图纸已更新，BOQ 未生成";
                case CadBoqOutcome.CadCommittedBoqUnverified:
                    return "图纸已更新，但整机回路未校验，BOQ 未生成";
                case CadBoqOutcome.CadCommittedBoqRestored:
                    return "图纸已更新，但 BOQ 输出失败；本批 BOQ 文件已恢复为修改前的版本";
                case CadBoqOutcome.CadCommittedBoqUnsafe:
                    return "图纸已更新，但 BOQ 输出失败；部分 BOQ 文件无法安全恢复，已保留当前文件与旧版备份";
                case CadBoqOutcome.FileWriteFailed:
                    return "导出失败，未生成文件";
                default:
                    return "";
            }
        }
    }
}
