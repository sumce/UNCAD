using System;
using System.Collections.Generic;
using System.IO;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;

namespace UNCAD.Core.Submission
{
    // D-021 的机台键仅用于定位。DATA、标题、图框仍保留各自原文。
    // D-056 折叠范围更宽，不能据此认领另一台机器的清单。
    internal static class MachineOutputPath
    {
        internal static string Key(string id)
        {
            string source = OutputLayout.ValidateMachineId(id);
            string key = IdentityTextNormalizer.Key(source).ToUpperInvariant();
            if (!IdentityTextNormalizer.Equals(source, key))
                throw new InvalidDataException("机台 ID 大小写转换后身份不一致：" + source);
            return OutputLayout.ValidateMachineId(key);
        }

        internal static void CheckBatch(IEnumerable<string> ids)
        {
            var owners = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                string key = CircuitIdentityKey.NormalizeIdentityText(Key(id));
                if (owners.TryGetValue(key, out string other)
                    && !IdentityTextNormalizer.Equals(id, other))
                    throw Conflict(other, id);
                owners[key] = id;
            }
        }

        internal static string DirectoryName(string root, string key)
            => UniqueExisting(root, key, true) ?? key;

        internal static string WorkbookName(string folder, string machine)
            => UniqueExisting(folder, Key(machine), false) ?? BoqWorkbookWriter.BuildFileName(machine);

        private static string MachineFromFile(string file)
        {
            if (!file.StartsWith(BoqWorkbookWriter.OutputPrefix, StringComparison.OrdinalIgnoreCase)
                || !file.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) return null;
            return Path.GetFileNameWithoutExtension(file).Substring(BoqWorkbookWriter.OutputPrefix.Length);
        }

        // 检查完整一层目录，不能看见精确拼写就提前返回。无访问权限不是空目录。
        private static string UniqueExisting(string parent, string key, bool directory)
        {
            string folded = CircuitIdentityKey.NormalizeIdentityText(key);
            string found = null;
            try
            {
                foreach (string path in Directory.EnumerateFileSystemEntries(parent))
                {
                    string name = Path.GetFileName(path);
                    string actual = directory ? name : MachineFromFile(name);
                    if (actual == null) continue;
                    if (!IdentityTextNormalizer.Equals(actual, key))
                    {
                        if (CircuitIdentityKey.NormalizeIdentityText(actual) == folded)
                            throw Conflict(key, name);
                        continue;
                    }
                    if (found != null) throw Conflict(found, name);
                    FileAttributes attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0
                        || ((attributes & FileAttributes.Directory) != 0) != directory)
                        throw new IOException("机台输出位置不是预期的普通目录或文件：" + path);
                    found = name;
                }
            }
            catch (DirectoryNotFoundException) when (found == null && !Directory.Exists(parent))
            {
                if (File.Exists(parent)) throw new IOException("机台输出目录被文件占用：" + parent);
            }
            return found;
        }

        private static InvalidDataException Conflict(string first, string second)
            => new InvalidDataException("机台输出归属冲突：" + first + " / " + second
                + "。已停止写入，请核对原清单、单价及备注；不会自动合并或改名。");

        internal static bool IsLegacyAlias(string path, string machine)
        {
            string name = MachineFromFile(Path.GetFileName(path));
            if (name == null) return false;
            string folder = Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(path)));
            return IdentityTextNormalizer.Equals(folder, machine)
                && (folder != Key(machine) || name != Key(machine));
        }

        // 防止复核后新增同义文件、旧路径消失后自动转向另一份清单。
        internal static void ValidateDestination(string path, string machine = null)
        {
            string name = MachineFromFile(Path.GetFileName(path));
            if (name == null) return;
            if (machine != null && !IdentityTextNormalizer.Equals(name, machine))
                throw Conflict(name, machine);
            string folder = Path.GetDirectoryName(path);
            if (!IdentityTextNormalizer.Equals(Path.GetFileName(folder), name)) return;
            string current = BoqWorkbookWriter.ComposeTargetPath(Path.GetDirectoryName(folder), name);
            if (!string.Equals(current, path, StringComparison.Ordinal))
                throw new BoqExternalModificationException("机台清单路径已改变，请重新复核：" + current);
        }
    }
}
