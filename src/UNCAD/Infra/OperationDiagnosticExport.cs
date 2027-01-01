using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace UNCAD.Infra
{
    /// <summary>
    /// 任务记录脱敏诊断导出（UX-005）：只在本机生成文本文件，不上传。
    /// 导出前替换本机路径、用户目录/用户名/计算机名、登录账号、邮箱，以及输出目录与文件名
    /// （输出路径通常包含机台/回路等业务标识）；命令、阶段、摘要、耗时与诊断明细保留用于排障，
    /// 明细若含业务名称由调用方在分享前确认。任何一行损坏都不会阻断其余记录。
    /// </summary>
    public static class OperationDiagnosticExport
    {
        /// <summary>导出文件里必须出现的脱敏范围说明，让接收方知道哪些字段不可信/已移除。</summary>
        public const string RedactionNotice =
            "脱敏说明：已替换识别出的网址、查询参数、常见凭证、本机路径、用户目录、用户名、计算机名、登录账号、邮箱，以及输出目录与文件名"
            + "（输出路径常含机台/回路等业务标识）；命令、阶段、摘要、结果、耗时与诊断明细保留用于排障。"
            + "明细中若出现机台/回路名称，请人工确认后再分享。本文件仅在本机生成，不上传。";

        /// <summary>把一段文本里的路径、账号、邮箱、用户名统一替换为占位符。</summary>
        public static string Sanitize(string value, string knownAccount = null)
        {
            string text = DiagnosticRedaction.ForExport(value, knownAccount);
            if (text.Length == 0) return "";
            text = ReplaceToken(text, Environment.UserName, "<用户名>");
            text = ReplaceToken(text, Environment.MachineName, "<计算机名>");
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile))
            {
                text = ReplaceToken(text, profile, "<用户目录>");
                text = ReplaceToken(text, profile.Replace('\\', '/'), "<用户目录>");
            }
            return text;
        }

        /// <summary>
        /// 输出路径只保留 kind（BOQ/PDF/DWG/…），目录与文件名一律替换为占位符；
        /// 因为机台/回路名通常就在文件名与目录里。
        /// </summary>
        public static string SanitizeOutput(string labeledPath)
        {
            string value = (labeledPath ?? "").Trim();
            if (value.Length == 0) return "";
            int separator = value.IndexOf(": ", StringComparison.Ordinal);
            if (separator <= 0) return "<输出文件已脱敏>";
            string kind = value.Substring(0, separator).Trim();
            if (kind.Length == 0) return "<输出文件已脱敏>";
            if (kind.Length > 24 || !kind.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'))
                return "<输出文件已脱敏>";
            return Sanitize(kind) + ": <输出文件已脱敏>";
        }

        /// <summary>
        /// 生成脱敏诊断文本。entries 为调用方当前筛选后可见的记录（可为空）。
        /// scope 用于说明导出范围（例如“当前筛选：失败；显示 3 / 共 40 条”）。
        /// </summary>
        public static string Build(IReadOnlyList<OperationLogEntry> entries,
            DateTimeOffset generatedAt, string knownAccount = null, string scope = null)
        {
            IReadOnlyList<OperationLogEntry> list = entries ?? Array.Empty<OperationLogEntry>();
            var text = new StringBuilder();
            text.AppendLine("UNCAD 操作诊断导出（本地生成，不上传）");
            text.AppendLine("生成时间: " + generatedAt.ToString("yyyy-MM-dd HH:mm:ss zzz",
                CultureInfo.InvariantCulture));
            text.AppendLine("范围: " + (string.IsNullOrWhiteSpace(scope)
                ? "最近操作记录" : Sanitize(scope.Trim(), knownAccount)));
            text.AppendLine("记录数: " + list.Count);
            text.AppendLine(RedactionNotice);
            text.AppendLine(new string('-', 72));
            for (int index = 0; index < list.Count; index++)
            {
                OperationLogEntry entry = list[index];
                if (entry == null) continue;
                text.AppendLine("[" + (index + 1) + "] "
                    + entry.Timestamp.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss",
                        CultureInfo.InvariantCulture)
                    + " · " + Sanitize(DescribeCommand(entry.Command), knownAccount)
                    + " · " + Sanitize(DescribeResult(entry.Result), knownAccount)
                    + " · " + entry.DurationMs.ToString(CultureInfo.InvariantCulture) + " ms");
                text.AppendLine("操作ID: " + (string.IsNullOrWhiteSpace(entry.OperationId)
                    ? "（旧记录无操作ID）" : Sanitize(entry.OperationId, knownAccount)));
                text.AppendLine("摘要: " + Sanitize(entry.Summary, knownAccount));
                text.AppendLine("事务: " + Sanitize(DescribeTransaction(entry.TransactionResult), knownAccount));
                text.AppendLine("阶段: " + DescribeStages(entry.Stages, knownAccount));
                text.AppendLine(entry.HasSeparateCounts
                    ? $"机台 {entry.MachineCount} · 已确认回路 {entry.CircuitCount} · 待确认图框 {entry.PendingFrameCount} · 文件 {entry.OutputPaths.Count}"
                    : "机台/回路数: " + entry.MachineCount.ToString(CultureInfo.InvariantCulture));
                text.AppendLine("输出: " + Sanitize(DescribeOutputs(entry.OutputPaths), knownAccount));
                if (!string.IsNullOrWhiteSpace(entry.Detail))
                    text.AppendLine("明细: " + Sanitize(DiagnosticDetail(entry), knownAccount));
                text.AppendLine();
            }
            return text.ToString();
        }

        private static string DiagnosticDetail(OperationLogEntry entry)
        {
            // 旧版 U1DATA 在结果前写入文件名或主机名，未必有盘符可供路径匹配。
            if (!string.Equals(entry.Command?.Trim(), "U1DATA", StringComparison.OrdinalIgnoreCase))
                return entry.Detail;
            int split = -1;
            foreach (string status in new[] { "已更新", "旧快照已隔离", "使用旧快照", "无可用数据" })
                split = Math.Max(split, entry.Detail.LastIndexOf(" · " + status, StringComparison.Ordinal));
            return split < 0 ? entry.Detail : "<台账来源>" + entry.Detail.Substring(split);
        }

        /// <summary>写入 UTF-8（无 BOM）文本文件；目录不存在时创建。失败抛出，由调用方显示原因。</summary>
        public static void WriteToFile(string path, IReadOnlyList<OperationLogEntry> entries,
            DateTimeOffset generatedAt, string knownAccount = null, string scope = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("导出路径不能为空。", nameof(path));
            string fullPath = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(fullPath, Build(entries, generatedAt, knownAccount, scope),
                new UTF8Encoding(false));
        }

        internal static string DescribeCommand(string command)
            => string.IsNullOrWhiteSpace(command) ? "—" : command.Trim();

        internal static string DescribeResult(string result)
        {
            string value = (result ?? "").Trim();
            if (value.Length == 0) return "—";
            if (string.Equals(value, "SUCCESS", StringComparison.OrdinalIgnoreCase)) return "成功";
            if (string.Equals(value, "FAILED", StringComparison.OrdinalIgnoreCase)) return "失败";
            if (string.Equals(value, "CANCELLED", StringComparison.OrdinalIgnoreCase)) return "已取消";
            return value;
        }

        internal static string DescribeTransaction(string transaction)
        {
            string value = (transaction ?? "").Trim();
            if (value.Length == 0) return "未上报";
            if (string.Equals(value, OperationTransactionResult.Committed,
                    StringComparison.OrdinalIgnoreCase)) return "已提交";
            if (string.Equals(value, OperationTransactionResult.RolledBack,
                    StringComparison.OrdinalIgnoreCase)) return "已回滚";
            if (string.Equals(value, OperationTransactionResult.Failed,
                    StringComparison.OrdinalIgnoreCase)) return "事务失败";
            if (string.Equals(value, OperationTransactionResult.NotApplicable,
                    StringComparison.OrdinalIgnoreCase)) return "不适用（无事务）";
            return Sanitize(value);
        }

        internal static string DescribeStageResult(string result)
        {
            string value = (result ?? "").Trim();
            if (value.Length == 0) return "—";
            if (string.Equals(value, OperationStageResult.Success,
                    StringComparison.OrdinalIgnoreCase)) return "成功";
            if (string.Equals(value, OperationStageResult.Failed,
                    StringComparison.OrdinalIgnoreCase)) return "失败";
            if (string.Equals(value, OperationStageResult.Cancelled,
                    StringComparison.OrdinalIgnoreCase)) return "已取消";
            return value;
        }

        internal static string DescribeStages(IReadOnlyList<OperationStageRecord> stages, string knownAccount = null)
        {
            if (stages == null || stages.Count == 0) return "（旧记录无阶段）";
            return string.Join("；", stages.Select(stage =>
                Sanitize(stage.Name, knownAccount) + " "
                + stage.DurationMs.ToString(CultureInfo.InvariantCulture) + "ms ["
                + Sanitize(DescribeStageResult(stage.Result), knownAccount) + "]"));
        }

        internal static string DescribeOutputs(IReadOnlyList<string> outputPaths)
        {
            if (outputPaths == null || outputPaths.Count == 0) return "无";
            return string.Join("；", outputPaths.Select(SanitizeOutput));
        }

        private static string ReplaceToken(string text, string token, string replacement)
        {
            string value = (token ?? "").Trim();
            if (value.Length == 0 || text.Length == 0) return text;
            try
            {
                return Regex.Replace(text, Regex.Escape(value), replacement,
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            catch (ArgumentException)
            {
                return text;
            }
        }
    }
}
