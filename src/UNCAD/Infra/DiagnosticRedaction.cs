using System;
using System.Text.RegularExpressions;

namespace UNCAD.Infra
{
    /// <summary>文件日志、操作记录和旧记录导出的共同边界。只处理诊断副本，不改业务数据。</summary>
    internal static class DiagnosticRedaction
    {
        private static Regex Pattern(string pattern) => new Regex(pattern,
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(150));

        // 中文标点和空格都可能在目录或查询值内。只有明确的下一个字段才提前结束，
        // 后面仍有查询、片段或路径分隔符时按来源的一部分处理。
        private const string NextField =
            @"[，；。] *(?:机台|回路|图框|有效回路|账号|剩余|共|异常|长度|标高|相别)(?=[ :：\d])"
            + @"(?![^\r\n""<>|]*[\\?&#]|[^\r\n""<>|]*\S/\S)";
        private static readonly Regex Address = Pattern(
            @"(?:(?:https?|ftp|file)://|\?[\p{L}\d_%~.-]+=)[^\r\n""<>|]*?"
            + @"(?=[\r\n""<>|]|$|" + NextField + @")");

        private static readonly Regex Credential = Pattern(
            @"(?<![a-z0-9_])(?:(?:authorization[""']?\s*[:=]\s*[""']?(?:(?:basic|bearer)\s+)?)"
            + @"|bearer\s+|(?:(?:(?:access|refresh|id)[_-]?)?token|password|passwd|pwd|api[_-]?key"
            + @"|(?:client[_-]?)?secret|sig(?:nature)?|密码|密钥|令牌)[""']?\s*[:=：]\s*)"
            + @"(?:""[^""\r\n]*""|'[^'\r\n]*'|[^\s<>，；。]+)");

        // 允许目录中有空格。常见文件扩展名后有空格时，保留后面的业务说明。
        private static readonly Regex LocalPath = Pattern(
            @"(?:[a-z]:[\\/]|\\\\|(?<![:/])//)[^\r\n""|<>]*?"
            + @"(?:\.(?:xlsx?|xlsm|dwg|pdf|txt|dxf|dll|cs)(?=\s|[，；。][^\\/\s，；。]*@)"
            + @"(?![^\r\n""|<>:]*[^:\s][\\/])"
            + @"|(?=[\r\n""|<>]|$|" + NextField + @"))");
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
                string text = Address.Replace(value, "<网址>");
                if (!localOutput) text = LocalPath.Replace(text, "<路径>");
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
