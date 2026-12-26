using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using ZwcadBatchPlot;

namespace UNCAD.Tests
{
    public sealed class BatchPlotShortcutTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "uncad-alias-" + Guid.NewGuid().ToString("N"));
        private string Target => Path.Combine(_root, "acad.pgp");
        private const string Before = "; 原有别名\r\nAB, *ZBP_SHOW_PANEL\r\nab, *LINE\r\n";
        private const string Start = ";>>> ZBP COMMAND ALIASES >>>";
        private const string End = ";<<< ZBP COMMAND ALIASES <<<";
        private readonly Dictionary<string, string> _aliases = new Dictionary<string, string> { ["ZBP_SHOW_PANEL"] = "ab" };

        public BatchPlotShortcutTests() => Directory.CreateDirectory(_root);

        [Fact]
        public void DeclineAfterReadingTheConflictingCommandLeavesAllFilesAndSettingsIntact()
        {
            File.WriteAllText(Target, Before);
            var original = File.ReadAllBytes(Target);
            string prompt = null;
            bool saved = false;
            Assert.False(CommandAliasManager.ApplyAt(Target, _aliases, text => { prompt = text; return false; },
                () => saved = true, out var message));
            Assert.Empty(message);
            Assert.Contains(Target, prompt);
            Assert.Contains("AB", prompt);
            Assert.Contains("LINE", prompt);
            Assert.Contains("REINIT", prompt);
            Assert.False(saved);
            Assert.Equal(original, File.ReadAllBytes(Target));
            Assert.Single(Directory.GetFiles(_root));
        }

        [Theory]
        [InlineData(65001)]
        [InlineData(1200)]
        [InlineData(1201)]
        [InlineData(936)]
        public void ConfirmPreservesExistingBytesAndFirstBackupAndRemovingRestoresTheOriginal(int codePage)
        {
            var encoding = Encoding.GetEncoding(codePage);
            File.WriteAllText(Target, Before, encoding);
            var original = File.ReadAllBytes(Target);
            var saved = 0;
            Assert.True(CommandAliasManager.ApplyAt(Target, _aliases, _ => true, () => saved++, out var message), message);
            var changed = File.ReadAllBytes(Target);
            Assert.Equal(original, changed.Take(original.Length));
            Assert.Contains("*ZBP_SHOW_PANEL", encoding.GetString(changed.Skip(original.Length).ToArray()));
            Assert.Equal(original, File.ReadAllBytes(Target + ".zbpbak"));
            _aliases.Clear();
            Assert.True(CommandAliasManager.ApplyAt(Target, _aliases, _ => true, () => saved++, out message), message);
            Assert.Equal(original, File.ReadAllBytes(Target));
            Assert.Equal(original, File.ReadAllBytes(Target + ".zbpbak"));
            Assert.Equal(2, saved);
            Assert.Equal(2, Directory.GetFiles(_root).Length);
        }

        [Theory]
        [InlineData(Start + "\nMY, *MOVE\n")]
        [InlineData(Start + "\nAB, *ZBP_SHOW_PANEL\n" + Start + "\n" + End)]
        [InlineData("; please keep " + Start + "\nMY, *MOVE\n" + End)]
        [InlineData(End + "\r\nMY, *MOVE")]
        public void UnclearBlockOwnershipCannotTruncateUserAliases(string damaged)
        {
            File.WriteAllText(Target, Before + damaged);
            bool saved = false;
            Assert.False(CommandAliasManager.ApplyAt(Target, _aliases, _ => true, () => saved = true, out var message));
            Assert.Contains("标记", message);
            Assert.False(saved);
            Assert.Equal(Before + damaged, File.ReadAllText(Target));
            Assert.Single(Directory.GetFiles(_root));
        }

        [Fact]
        public void DocumentChangedDuringPromptOrFailedSettingsSaveNeverOverwritesPgp()
        {
            File.WriteAllText(Target, Before);
            bool saved = false;
            Assert.False(CommandAliasManager.ApplyAt(Target, _aliases, _ =>
            {
                File.WriteAllText(Target, "新内容");
                return true;
            }, () => saved = true, out var message));
            Assert.Contains("变化", message);
            Assert.False(saved);
            Assert.Equal("新内容", File.ReadAllText(Target));
            Assert.False(CommandAliasManager.ApplyAt(Target, _aliases, _ => true,
                () => throw new IOException("无法保存快捷键配置"), out message));
            Assert.Contains("无法保存快捷键配置", message);
            Assert.Equal("新内容", File.ReadAllText(Target));
            Assert.Single(Directory.GetFiles(_root));
        }

        public void Dispose() => Directory.Delete(_root, true);
    }
}
