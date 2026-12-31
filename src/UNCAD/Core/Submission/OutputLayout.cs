using System;
using System.Collections.Generic;
using System.IO;

namespace UNCAD.Core.Submission
{
    /// <summary>
    /// 输出目录布局与写占用预检的唯一实现（纯逻辑，可单测；不读注册表、不依赖 AutoCAD）。
    ///
    /// 布局（D-042，2026-11-03）：一切输出都落在机台自己的文件夹里，BOQ/DWG/PDF
    /// 同夹、不按图纸名分层：
    /// <code>
    /// &lt;root&gt;\&lt;机台&gt;\[BOQ]&lt;机台&gt;.xlsx
    /// &lt;root&gt;\&lt;机台&gt;\&lt;机台&gt;.dwg
    /// &lt;root&gt;\&lt;机台&gt;\&lt;机台&gt;_&lt;回路&gt;.pdf
    /// </code>
    ///
    /// root 为空时默认 &lt;我的文档&gt;\UNCAD输出；把该默认值写回 UNC_SUBMIT_FOLDER 由
    /// Features 层负责（Core 不碰注册表）。
    /// </summary>
    internal static class OutputLayout
    {
        /// <summary>未配置输出目录时的默认根目录名（位于"我的文档"下）。</summary>
        internal const string DefaultRootFolderName = "UNCAD输出";

        /// <summary>默认输出根目录 &lt;我的文档&gt;\UNCAD输出；无法确定"我的文档"时给出中文原因。</summary>
        internal static string DefaultRootDirectory()
        {
            string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrWhiteSpace(documents))
                throw new DirectoryNotFoundException(
                    "无法确定输出文件夹（我的文档不可用），请先在 U1SET 中设置输出文件夹。");
            return Path.Combine(documents, DefaultRootFolderName);
        }

        /// <summary>
        /// 把配置值归一化为完整输出根目录：空值→默认 &lt;我的文档&gt;\UNCAD输出；
        /// 相对路径→当前目录下的完整路径。只做路径计算，不创建目录。
        /// </summary>
        internal static string NormalizeRoot(string configured)
        {
            string value = (configured ?? "").Trim();
            return Path.GetFullPath(value.Length == 0 ? DefaultRootDirectory() : value);
        }

        /// <summary>配置值为空（需要使用默认输出根目录）时返回 true。</summary>
        internal static bool UsesDefaultRoot(string configured)
            => (configured ?? "").Trim().Length == 0;

        /// <summary>机台输出目录 &lt;root&gt;\&lt;机台&gt;（BOQ/DWG/PDF 共用同一个机台文件夹）。</summary>
        internal static string ResolveMachineDirectory(string root, string machineId)
        {
            string key = MachineOutputPath.Key(machineId);
            string parent = NormalizeRoot(root);
            return CombineChild(parent, MachineOutputPath.DirectoryName(parent, key));
        }

        internal static string ValidateMachineId(string machineId)
        {
            string machine = (machineId ?? "").Trim();
            if (machine.Length == 0)
                throw new ArgumentException("机台ID不能为空。", nameof(machineId));
            ValidatePathPart(machine, "机台ID");
            return machine;
        }

        private static void ValidatePathPart(string value, string label)
        {
            if (value == "." || value == ".." || value.EndsWith(".", StringComparison.Ordinal)
                || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || Path.IsPathRooted(value))
                throw new InvalidDataException(label + "不能作为文件夹或文件名：" + value);

            // Windows 保留设备名即使附带扩展名也不是普通文件/目录。
            string stem = value.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL"
                || stem == "CONIN$" || stem == "CONOUT$"
                || (stem.Length == 4
                    && (stem.StartsWith("COM", StringComparison.Ordinal)
                        || stem.StartsWith("LPT", StringComparison.Ordinal))
                    && "123456789¹²³".IndexOf(stem[3]) >= 0))
                throw new InvalidDataException(label + "是 Windows 保留设备名称：" + value);
        }

        // 词法边界校验；不将已存在的 junction / symlink 当作普通路径穿越输入处理。
        internal static string CombineChild(string directory, string name)
        {
            string parent = Path.GetFullPath(directory);
            string prefix = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(Path.Combine(parent, name));
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(full, prefix + name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("输出路径不在预期目录内：" + name);
            return full;
        }

        /// <summary>BOQ 目标文件：&lt;root&gt;\&lt;机台&gt;\[BOQ]&lt;机台&gt;.xlsx（与 BoqWorkbookWriter 同一套命名）。</summary>
        internal static string ComposeBoqPath(string root, string machineId)
            => BoqWorkbookWriter.ComposeTargetPath(
                Path.GetFullPath(string.IsNullOrWhiteSpace(root)
                    ? DefaultRootDirectory() : root.Trim()),
                machineId);

        /// <summary>DWG 目标文件：&lt;root&gt;\&lt;机台&gt;\&lt;机台&gt;.dwg（按机台一份，与 U1DWG 粒度一致）。</summary>
        internal static string ComposeDwgPath(string root, string machineId)
            => Path.Combine(ResolveMachineDirectory(root, machineId),
                (machineId ?? "").Trim() + ".dwg");

        /// <summary>整批合并时文件直接落在输出根目录。只接受单个文件名。</summary>
        internal static string ComposeCombinedPdfPath(string root, string fileName)
        {
            string name = (fileName ?? "").Trim();
            if (name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4).TrimEnd();
            if (name.Length == 0) throw new ArgumentException("请填写合并后的 PDF 文件名。");
            ValidatePathPart(name, "合并文件名");
            return CombineChild(NormalizeRoot(root), name + ".pdf");
        }

        /// <summary>按机台或逐框出图时，PDF 与该机台的 BOQ 和 DWG 同目录。</summary>
        internal static string ComposePdfPath(string root, string machineId, string fileName)
        {
            string name = (fileName ?? "").Trim();
            if (name.Length == 0)
                throw new ArgumentException("PDF 文件名不能为空。", nameof(fileName));
            ValidatePathPart(name, "PDF 文件名");
            return CombineChild(ResolveMachineDirectory(root, machineId), name);
        }

        /// <summary>
        /// 写占用预检：对每个已存在的目标文件以 FileShare.None 试打开一次，
        /// 被其它程序（Excel、AutoCAD 等）占用时抛出带中文原因与路径的 IOException。
        /// 必须在 CAD 事务/写盘之前调用；目标文件尚不存在时无需预检。
        /// </summary>
        internal static void ValidateNotLocked(IEnumerable<string> paths)
        {
            foreach (string path in paths ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(path.Trim());
                }
                catch (Exception ex)
                {
                    throw new IOException("输出路径无效：" + path + "（" + ex.Message + "）", ex);
                }
                if (!File.Exists(fullPath)) continue;   // 目标还不存在：创建时由写盘逻辑报错
                try
                {
                    using (new FileStream(fullPath, FileMode.Open, FileAccess.ReadWrite,
                        FileShare.None))
                    {
                    }
                }
                catch (UnauthorizedAccessException ex)
                {
                    throw new IOException("没有权限写入输出文件：" + fullPath
                        + "。请关闭占用该文件的程序，或用有写权限的账号重试。", ex);
                }
                catch (IOException ex)
                {
                    throw new IOException("输出文件正被其他程序占用：" + fullPath
                        + "。请先关闭占用该文件的程序（例如 Excel 或 AutoCAD）后重试。", ex);
                }
            }
        }
    }
}
