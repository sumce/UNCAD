using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using UNCAD.Infra;
using Xunit;
using CadFlags = Autodesk.AutoCAD.Runtime.CommandFlags;

namespace UNCAD.Tests
{
    /// <summary>
    /// 直接验两个交付程序集，避免只扫源码时漏掉条件编译、同名覆盖和注册标志漂移。
    /// 只读取 PE 元数据，不运行插件初始化器或加载 AutoCAD 原生模块。
    /// </summary>
    public sealed class CompiledCommandTests
    {
        // 将 SDK 常量嵌入测试，不让 CLR 在独立测试进程中绑定 accoremgd.dll。
        private enum Flag
        {
            Modal = (int)CadFlags.Modal,
            UsePickSet = (int)CadFlags.UsePickSet,
            Session = (int)CadFlags.Session,
            NoHistory = (int)CadFlags.NoHistory
        }

        [Fact]
        public void MainCommands_MatchCatalogAndPickFirstContract()
        {
            var main = Read("UNCAD.dll");
            Assert.Equal(CommandIds.Registered.OrderBy(id => id, StringComparer.Ordinal),
                main.Keys.OrderBy(id => id, StringComparer.Ordinal));

            var modal = new HashSet<string>(new[]
            {
                "U1A", "U1B", "U1DATA", "U1HELP", "U1L", "U1LX", "U1R",
                "U1SET", "U1UL", "UNC_LOGIN", "UNL", "UNLX", "UNR", "Xmerge"
            }, StringComparer.OrdinalIgnoreCase);
            foreach (var pair in main)
                CheckFlags(pair.Key, pair.Value, pair.Key == CommandIds.BatchPlot ? Flag.Session
                    : modal.Contains(pair.Key) ? Flag.Modal : Flag.UsePickSet);
        }

        [Fact]
        public void EmbeddedCommands_HaveDistinctNamesAndUseTheCorrectDocumentContext()
        {
            var main = Read("UNCAD.dll");
            var embedded = Read("UNCAD.BatchPlot.dll");
            Assert.Empty(main.Keys.Intersect(embedded.Keys, StringComparer.OrdinalIgnoreCase));
            // D-062 的内部和兼容入口不加入主插件的命令目录。
            var expected = new Dictionary<string, Flag>(StringComparer.OrdinalIgnoreCase);
            void Pair(string suffix, Flag flags)
            {
                expected.Add("ZBP_" + suffix, flags);
                expected.Add("_ZBP_INTERNAL_" + suffix, flags);
            }
            foreach (var name in new[] { "MANAGE_LIBRARY", "RECTANGLE_BATCH_PLOT", "SETTINGS",
                "SHORTCUT_SETTINGS", "SHOW_PANEL", "SIGNATURE_LIBRARY", "SINGLE_PLOT",
                "STAMP_LIBRARY", "THREE_POINT_LIBRARY" }) Pair(name, Flag.Session);
            foreach (var name in new[] { "ABOUT", "ADD_TITLE_BLOCK", "INSTALL_AUTOLOAD",
                "OPEN_CONFIG", "UNINSTALL_AUTOLOAD" }) Pair(name, Flag.Modal);
            foreach (var name in new[] { "INSTALL_RIBBON", "RIBBON", "SIGN_IMPORT", "SIGN_LIST",
                "SIGN_SLOT" }) expected.Add("ZBP_" + name, Flag.Modal);
            expected.Add("_ZBP_INTERNAL_PREVIEW", Flag.NoHistory);
            expected.Add("_ZBP_INTERNAL_PROFILE_RECTANGLE_SCAN", Flag.Modal);
            expected.Add("_ZBP_INTERNAL_VERIFY_RECTANGLE_BATCH", Flag.Modal);
            Assert.Equal(expected.Keys.OrderBy(k => k, StringComparer.Ordinal),
                embedded.Keys.OrderBy(k => k, StringComparer.Ordinal));
            foreach (var pair in embedded) CheckFlags(pair.Key, pair.Value, expected[pair.Key]);
        }

        [Fact]
        public void EveryCompiledNameHasOneAuditRowWithMatchingEntryAndFlags()
        {
            var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            var report = File.ReadAllText(Path.Combine(root, "docs", "COMMAND-LOGIC.md"));
            var rows = Regex.Matches(report, @"(?m)^\| `(?<id>[a-zA-Z0-9_]+)` \| `(?<entry>\w+)` · (?<flag>\w+) \|")
                .Cast<Match>().Select(m => m.Groups["id"].Value + " " + m.Groups["entry"].Value
                    + " " + m.Groups["flag"].Value);
            var expected = new List<string>();
            Read("UNCAD.dll", expected);
            Read("UNCAD.BatchPlot.dll", expected);
            Assert.Equal(expected.OrderBy(v => v, StringComparer.Ordinal), rows.OrderBy(v => v, StringComparer.Ordinal));
        }

        private static void CheckFlags(string id, Flag actual, Flag expected)
            => Assert.True(actual == expected, $"{id} 应注册为 {expected}，实际为 {actual}");

        private static Dictionary<string, Flag> Read(string name, ICollection<string> entries = null)
        {
            var commands = new Dictionary<string, Flag>(StringComparer.OrdinalIgnoreCase);
            using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, name));
            using var pe = new PEReader(file);
            var reader = pe.GetMetadataReader();
            foreach (var handle in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(handle);
                foreach (var methodHandle in type.GetMethods())
                {
                    var method = reader.GetMethodDefinition(methodHandle);
                    foreach (var attrHandle in method.GetCustomAttributes())
                    {
                        var attr = reader.GetCustomAttribute(attrHandle);
                        if (attr.Constructor.Kind != HandleKind.MemberReference) continue;
                        var ctor = reader.GetMemberReference((MemberReferenceHandle)attr.Constructor);
                        if (ctor.Parent.Kind != HandleKind.TypeReference) continue;
                        var reference = reader.GetTypeReference((TypeReferenceHandle)ctor.Parent);
                        if (!reader.StringComparer.Equals(reference.Name, "CommandMethodAttribute")
                            || !reader.StringComparer.Equals(reference.Namespace, "Autodesk.AutoCAD.Runtime"))
                            continue;
                        // 项目只用 (name) 和 (name, flags)。出现其它签名需要明确审核。
                        var args = reader.GetBlobReader(attr.Value);
                        Assert.Equal(1, args.ReadUInt16());
                        string id = args.ReadSerializedString();
                        Assert.False(string.IsNullOrWhiteSpace(id), name);
                        Assert.True(args.RemainingBytes == 2 || args.RemainingBytes == 6, id);
                        var flags = args.RemainingBytes == 6 ? (Flag)args.ReadInt32() : Flag.Modal;
                        Assert.Equal(0, args.ReadUInt16());
                        var sig = reader.GetBlobReader(method.Signature);
                        var header = sig.ReadSignatureHeader();
                        Assert.True((type.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.Public
                            && (method.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public
                            && !header.IsGeneric && sig.ReadCompressedInteger() == 0
                            && sig.ReadSignatureTypeCode() == SignatureTypeCode.Void, id + " 必须公开、无参且返回 void");
                        Assert.False(commands.ContainsKey(id), name + " 重复注册 " + id);
                        commands.Add(id, flags);
                        entries?.Add(id + " " + reader.GetString(method.Name) + " " + flags);
                    }
                }
            }
            return commands;
        }
    }
}
