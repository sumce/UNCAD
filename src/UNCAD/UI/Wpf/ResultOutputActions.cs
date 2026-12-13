using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using UNCAD.Infra;

namespace UNCAD.UI
{
    /// <summary>结果页只导航到已存在的输出目录；不创建目录、不打开 CAD 文档、不重试写入。</summary>
    internal static class ResultOutputActions
    {
        internal static void OpenDirectory(TextBlock feedback, string path, bool containingFile)
        {
            string error = TryOpenDirectory(path, containingFile, directory =>
            {
                using (Process.Start(new ProcessStartInfo
                {
                    FileName = directory,
                    UseShellExecute = true
                })) { }
            });

            feedback.Text = error ?? "已请求打开目录。";
            feedback.Visibility = Visibility.Visible;
            if (error != null) Log.Warn("打开输出目录失败：" + error);
        }

        // 注入启动器：测试真实文件系统检查，但不启动资源管理器或其他程序。
        // 返回 null 仅表示启动请求未抛异常，不表示外部窗口已经打开。
        internal static string TryOpenDirectory(string path, bool containingFile, Action<string> launch)
        {
            if (string.IsNullOrWhiteSpace(path))
                return containingFile ? "当前行没有本次生成的文件。" : "未设置输出目录。";
            try
            {
                // 仅接受完整的本地/UNC 文件系统路径，避免将 URL、命令或驱动器相对路径交给 Shell。
                string value = path.Trim();
                bool drive = value.Length >= 3 && char.IsLetter(value[0]) && value[1] == ':'
                    && (value[2] == '\\' || value[2] == '/');
                bool unc = value.StartsWith(@"\\", StringComparison.Ordinal)
                    && !value.StartsWith(@"\\?\", StringComparison.Ordinal)
                    && !value.StartsWith(@"\\.\", StringComparison.Ordinal);
                if (!drive && !unc)
                    return "输出路径不是完整的本地或 UNC 路径。";

                string fullPath = Path.GetFullPath(value);
                if (containingFile && !File.Exists(fullPath))
                    return "成果文件不存在或不可访问，可能已被移动或删除。";
                string directory = containingFile ? Path.GetDirectoryName(fullPath) : fullPath;
                if (!Directory.Exists(directory))
                    return "输出目录不存在或不可访问，请检查路径与权限。";

                launch(directory);
                return null;
            }
            catch (Exception ex)
            {
                return "无法打开输出目录：" + ex.Message;
            }
        }
    }
}
