using System;
using System.Text.RegularExpressions;

namespace UNCAD.Infra
{
    /// <summary>文件日志、操作记录和旧记录导出的共同边界。只处理诊断副本，不改业务数据。</summary>
    internal static class DiagnosticRedaction
    {
        private static Regex Pattern(string pattern) => new Regex(pattern,
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(150));

        // 旧版无快照明细可能已经替换了网址或路径的前半段。按生产格式重查整段，
        // 不把来源内的空格、扩展名或伪字段当作边界，保留之后的真实提交状态。
        private static readonly Regex SnapshotSource = Pattern(
            @"（源: [^\r\n]*）。）(?=；提交边界=| \| |$)");

        // 自由文本只认明确的后续诊断。单独的“回路123”或“.xlsx ”都可能是来源的一部分。
        private const string NextField =
            @"(?:；提交边界=CAD |(?:[，；。] *| +)机台 [^，；。\r\n""<>|\\/?&#]+(?![^\r\n""<>|]*[\\?&#])(?:，图框 |（\d+ 条回路）| 缺少 )"
            + @"|[，；。] *(?:共 +\d+ +个有效回路|有效回路 +\d+)(?=[，；。\r\n""<>|]|$))";
        private static readonly Regex Address = Pattern(
            @"(?:(?:https?|ftp|file)://|\?[\p{L}\d_%~.-]+=)[^\r\n""<>|]*?"
            + @"(?=[\r\n""<>|]|$|" + NextField + @")");

        private static readonly Regex Credential = Pattern(
            @"(?<![a-z0-9_])(?:(?:authorization[""']?\s*[:=]\s*[""']?(?:(?:basic|bearer)\s+)?)"
            + @"|bearer\s+|(?:(?:(?:access|refresh|id)[_-]?)?token|password|passwd|pwd|api[_-]?key"
            + @"|(?:client[_-]?)?secret|sig(?:nature)?|密码|密钥|令牌)[""']?\s*[:=：]\s*)"
            + @"(?:""[^""\r\n]*""|'[^'\r\n]*'|[^\s<>，；。]+)");

        private static readonly Regex LocalPath = Pattern(
            @"(?:[a-z]:[\\/]|\\\\|(?<![:/])//)[^\r\n""|<>]*?"
            + @"(?=[\r\n""|<>]|$|" + NextField + @")");
        private static readonly Regex Email = Pattern(
            @"[a-z0-9._%+\-]+@[a-z0-9.\-]+\.[a-z]{2,}");

        internal static string ForLog(string value) => Clean(value, false, null);

        // 仅结构化的本地文件输出需要保留原路径，供本机任务中心定位。网络地址不得原样落盘。
        internal static string ForLocalOutput(string value) => Clean(value, true, null);

        internal static string ForExport(string value, string knownAccount)
            => Clean(value, false, knownAccount ?? "");

        private static string Clean(string value, bool localOutput, string exportAccount)
        {
            if (string.IsNullOrEmpty(value)) return "";
            try
            {
                string text = localOutput ? value : SnapshotSource.Replace(value, "（源: <台账来源>）。）");
                text = Address.Replace(text, "<网址>");
                if (!localOutput)
                {
                    // 无法可靠分割路径与紧跟的账号时整体隐藏，仍提示此处含账号。
                    text = LocalPath.Replace(text, match => !Email.IsMatch(match.Value) ? "<路径>"
                        : exportAccount == "" ? "<路径><邮箱>" : "<路径><账号>");
                }
                text = Credential.Replace(text, "<凭证>");
                if (localOutput) return text;
                if (!string.IsNullOrWhiteSpace(exportAccount))
                    text = Pattern(Regex.Escape(exportAccount.Trim())).Replace(text, "<账号>");
                return Email.Replace(text, exportAccount == null ? "<账号>" : "<邮箱>");
            }
            catch (RegexMatchTimeoutException)
            {
                // 不能安全处理超长输入时不回退原文。
                return "<诊断内容已隐藏>";
            }
        }
    }
}
