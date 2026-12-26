using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using ZwcadBatchPlot;
using Store = ZwcadBatchPlot.SignatureLibraryStore;

namespace UNCAD.Tests
{
    /// <summary>合成图片、显式库路径和安装器 AST，测试不加载 CAD、不访问本机签章库。</summary>
    public sealed class BatchPlotSignatureStorageTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "uncad-sign-" + Guid.NewGuid().ToString("N"));
        private string User => Path.Combine(root, "user", "AcadBatchPlot");
        private string Index => Path.Combine(User, "Signatures.json");
        private string Plugin => Path.Combine(root, "user", "Plugins", "UNCAD.bundle");
        private string Machine => Path.Combine(root, "shared", "Plugins");
        private SignatureImageFiles Files => new SignatureImageFiles(User, Plugin, true);

        public BatchPlotSignatureStorageTests() => Directory.CreateDirectory(root);

        public void Dispose() => Directory.Delete(root, true);

        private static string MakeImage(string dir, string name, Color color)
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, name);
            using var bitmap = new Bitmap(6, 4);
            bitmap.SetPixel(1, 2, color);
            bitmap.Save(path, ImageFormat.Png);
            return path;
        }

        private SignatureItem Import(string kind = Store.SignatureKind)
        {
            string path = MakeImage(root, Guid.NewGuid().ToString("N") + ".png", Color.Red);
            return Store.ImportImage(path, kind, "示例", false);
        }

        private SignatureLibrary InitialLibrary()
        {
            var library = Store.Load(Index);
            library.Items.Add(Import());
            Store.Save(library, Index);
            return Store.Load(Index);
        }

        [Fact]
        public void HostedWritesUnderUserDataAndStandaloneKeepsItsPluginDirectory()
        {
            Assert.Equal(User, Files.Root);
            Assert.False(Directory.Exists(Plugin));
            var standalone = new SignatureImageFiles(User, Plugin, false);
            Assert.Equal(Plugin, standalone.Root);
            var stamp = Import(Store.StampKind);
            var library = Store.Load(Index);
            library.Items.Add(stamp);
            Assert.Empty(Files.Locate(stamp, out _));
            Store.Save(library, Index);
            var path = Path.Combine(User, "签章", stamp.ImageFile);
            Assert.Equal(path, Files.Locate(stamp, out _));
            // 打印入口只传文件名，未传 Kind。
            Assert.Equal(path, Files.Locate(new SignatureItem { ImageFile = stamp.ImageFile }, out _));
            Assert.Empty(Directory.GetFiles(Plugin, "*", SearchOption.AllDirectories));
        }

        [Theory]
        [InlineData("import")]
        [InlineData("replace")]
        [InlineData("delete")]
        public void LockedIndexKeepsOriginalAndRemovesOnlyNewFiles(string operation)
        {
            var library = InitialLibrary();
            var item = library.Items.Single();
            string old = Files.Locate(item, out _);
            var original = File.ReadAllBytes(old);
            var json = File.ReadAllBytes(Index);
            string backup = Path.ChangeExtension(old, Store.OriginalBackupSuffix);
            File.WriteAllText(backup, "原始备份");
            string next = MakeImage(root, "new.png", Color.Blue);
            if (operation == "import") library.Items.Add(Import());
            if (operation == "replace") Store.ReplaceImage(item, next, false);
            if (operation == "delete") Store.DeleteItem(library, item);
            using (File.Open(Index, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.ThrowsAny<IOException>(() => Store.Save(library, Index));

            Assert.Equal(json, File.ReadAllBytes(Index));
            Assert.Equal(original, File.ReadAllBytes(old));
            Assert.Equal("原始备份", File.ReadAllText(backup));
            Assert.Equal(Path.GetFileName(old), item.ImageFile);
            Assert.Equal(new[] { old, backup, Index }.OrderBy(x => x),
                Directory.GetFiles(User, "*", SearchOption.AllDirectories).OrderBy(x => x));
        }

        [Fact]
        public void ReplacementKeepsSlotIdentityAndDoesNotReuseAnotherImagesBackup()
        {
            var library = InitialLibrary();
            var item = library.Items.Single();
            string old = Files.Locate(item, out _);
            File.Copy(old, Path.ChangeExtension(old, Store.OriginalBackupSuffix));
            string path = MakeImage(root, "new.png", Color.Blue);
            Store.ReplaceImage(item, path, false);
            Store.Save(library, Index);
            var saved = Store.Load(Index).Items.Single();
            Assert.Equal(item.Id, saved.Id);
            string current = Files.Locate(saved, out _);
            Assert.NotEqual(old, current);
            Assert.False(File.Exists(Path.ChangeExtension(current, Store.OriginalBackupSuffix)));
            using var bitmap = new Bitmap(current);
            Assert.Equal(Color.Blue.ToArgb(), bitmap.GetPixel(1, 2).ToArgb());
        }

        [Fact]
        public void DeleteKeepsSharedImageAndRejectsStaleEditor()
        {
            var library = InitialLibrary();
            var stale = Store.Load(Index);
            var item = library.Items.Single();
            string image = Files.Locate(item, out _);
            library.Items.Add(new SignatureItem { Id = "shared", ImageFile = item.ImageFile });
            Store.DeleteItem(library, item);
            Store.Save(library, Index);
            Assert.True(File.Exists(image));
            stale.Items.Add(Import());
            Assert.Throws<IOException>(() => Store.Save(stale, Index));
            Assert.Equal("shared", Store.Load(Index).Items.Single().Id);
            Store.DeleteItem(library, library.Items.Single());
            Store.Save(library, Index);
            Assert.False(File.Exists(image));
        }

        [Fact]
        public void CollisionDoesNotOverwriteAttachmentOrLeavePartialBatch()
        {
            var library = InitialLibrary();
            var first = Import();
            var second = Import();
            library.Items.Add(first);
            library.Items.Add(second);
            string attachment = MakeImage(Files.DirectoryFor(second.Kind), second.ImageFile, Color.Blue);
            var before = File.ReadAllBytes(attachment);
            Assert.ThrowsAny<IOException>(() => Store.Save(library, Index));
            Assert.Equal(before, File.ReadAllBytes(attachment));
            Assert.Empty(Files.Locate(first, out _));
            Assert.Single(Store.Load(Index).Items);
        }

        [Fact]
        public void OnlyUnambiguousLeafImagesCanBeReadOrRetired()
        {
            string location = Path.Combine(Plugin, "签名");
            var item = new SignatureItem { ImageFile = "a.png" };
            string pluginImage = MakeImage(location, item.ImageFile, Color.Blue);
            Assert.Equal(pluginImage, Files.Locate(item, out _));
            string userImage = MakeImage(Path.Combine(User, "签章"), item.ImageFile, Color.Red);
            Assert.Empty(Files.Locate(item, out bool conflict));
            Assert.True(conflict);
            File.Copy(pluginImage, userImage, true);
            Assert.Equal(userImage, Files.Locate(item, out _));
            string outside = MakeImage(User, "external.png", Color.Blue);
            var library = InitialLibrary();
            foreach (var name in new[] { outside, @"..\external.png", "../external.png", "a.png:x.png", "a.orig.png" })
            {
                var unsafeItem = new SignatureItem { ImageFile = name };
                Assert.Empty(Files.Locate(unsafeItem, out _));
                library.Items.Add(unsafeItem);
                Store.DeleteItem(library, unsafeItem);
            }
            Store.Save(library, Index);
            Assert.True(File.Exists(outside));
        }

        [Fact]
        public void ProcessingBeforeCommitStoresOriginalAndFinalImageTogether()
        {
            var library = Store.Load(Index);
            var item = Import();
            library.Items.Add(item);
            Store.ApplyImageProcessing(item, new ImageProcessSettings { TargetWidthPx = 12 });
            Store.ApplyImageProcessing(item, new ImageProcessSettings { TargetWidthPx = 18 });
            Store.Save(library, Index);
            string current = Files.Locate(item, out _);
            using var original = new Bitmap(Path.ChangeExtension(current, Store.OriginalBackupSuffix));
            using var resized = new Bitmap(current);
            Assert.Equal(6, original.Width);
            Assert.Equal(18, resized.Width);
        }

        [Fact]
        public void UpgradeArchivesOnlyLocalAssetsAndRollsBackOnVerificationFailure()
        {
            var original = MakeImage(Path.Combine(Plugin, "签名"), "a.png", Color.Blue);
            string active = MakeImage(Path.Combine(User, "签名"), "a.png", Color.Red);
            string shared = MakeImage(Path.Combine(Machine, "UNCAD.bundle", "签章"), "b.png", Color.Green);
            var blue = File.ReadAllBytes(original);
            var red = File.ReadAllBytes(active);
            var green = File.ReadAllBytes(shared);
            File.WriteAllText(Path.Combine(Plugin, "签名", "附件.txt"), "用户附件");
            File.Copy(original, Path.Combine(Plugin, "签名", "a.orig.png"));

            RunInstallerFixture();

            string archived = Directory.GetFiles(User, "a.png", SearchOption.AllDirectories).Single(p => p != active);
            Assert.Equal(blue, File.ReadAllBytes(archived));
            Assert.Equal(red, File.ReadAllBytes(active));
            Assert.Equal(blue, File.ReadAllBytes(Path.ChangeExtension(archived, Store.OriginalBackupSuffix)));
            Assert.Equal("用户附件", File.ReadAllText(Path.Combine(Path.GetDirectoryName(archived), "附件.txt")));
            var item = new SignatureItem { ImageFile = "a.png" };
            Assert.Empty(Files.Locate(item, out bool conflict));
            Assert.True(conflict);
            File.Delete(active);
            Assert.Equal(archived, Files.Locate(item, out _));
            item.ImageFile = "b.png";
            Assert.Empty(Files.Locate(item, out _));
            var machineFiles = new SignatureImageFiles(User, Path.Combine(Machine, "UNCAD.bundle"), true, Machine);
            Assert.Equal(green, File.ReadAllBytes(machineFiles.Locate(item, out _)));
        }

        private void RunInstallerFixture()
        {
            // 和 scripts/test-installer-commands.ps1 一样只提取函数，不执行脚本入口。
            // 环境、目录、检测、注册表与包校验全部隔离。实际运行原脚本的升级、恢复及归档顺序。
            const string script = """
                $ErrorActionPreference = 'Stop'
                Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1')
                $tokens = $null
                $errors = $null
                $tree = [Management.Automation.Language.Parser]::ParseFile(
                    (Join-Path $PSScriptRoot 'installer.ps1'), [ref]$tokens, [ref]$errors)
                if ($errors.Count) { throw ($errors -join [Environment]::NewLine) }
                foreach ($name in 'Save-InstalledPlotAssets', 'Recover-InterruptedInstall', 'Install-Bundle', 'Assert-BundleChecksums') {
                    $fn = $tree.Find({
                        param($node)
                        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
                    }, $false)
                    Set-Item -Path "function:$name" -Value $fn.Body.GetScriptBlock()
                }
                $env:APPDATA = Join-Path $PSScriptRoot 'user'
                $UserBundle = Join-Path $env:APPDATA 'Plugins\UNCAD.bundle'
                $MachineBundle = Join-Path $PSScriptRoot 'shared\Plugins\UNCAD.bundle'
                $SourceBundle = Join-Path $PSScriptRoot 'source'
                [void][IO.Directory]::CreateDirectory($SourceBundle)
                foreach ($folder in $SourceBundle, $UserBundle, $MachineBundle) {
                    foreach ($marker in 'PackageContents.xml','UNCAD.dll','UNCAD.BatchPlot.dll') {
                        [IO.File]::WriteAllText((Join-Path $folder $marker), 'fixture')
                    }
                }
                function Assert-AutoCADClosed {}
                function Get-AutoCAD2022Path { 'isolated' }
                function Assert-NoScopeConflict {}
                function Unblock-BundleFiles {}
                function Get-PackageInfo { [pscustomobject]@{ Name = 'UNCAD'; Version = '1' } }
                function Assert-TargetUnlocked {}
                function Compare-BundleFiles {}
                function Clear-CommandRegistrationCache {}
                function Write-SetupLog {
                    param($Message)
                    if ($simulate -and $Message -like 'Previous UNCAD signature folders preserved*') {
                        throw 'injected failure after archive verification'
                    }
                }

                $allowed = 'PackageContents.xml','UNCAD.dll','UNCAD.BatchPlot.dll'
                $checksums = foreach ($file in $allowed) {
                    (Get-FileHash -LiteralPath (Join-Path $MachineBundle $file)).Hash + '  ' + $file
                }
                [IO.File]::WriteAllLines((Join-Path $MachineBundle 'checksums.sha256'), [string[]]$checksums)
                try { Assert-BundleChecksums $MachineBundle $allowed; throw 'unexpected package file accepted' }
                catch { if ($_.Exception.Message -notlike 'Unexpected bundle payload file*') { throw } }
                $images = @(Save-InstalledPlotAssets $MachineBundle $MachineBundle -CheckOnly)
                Assert-BundleChecksums $MachineBundle $allowed -RecoveryImages $images
                $extra = Join-Path $MachineBundle '签章\not-an-image.dll'
                [IO.File]::WriteAllText($extra, 'test')
                $images = @(Save-InstalledPlotAssets $MachineBundle $MachineBundle -CheckOnly)
                try { Assert-BundleChecksums $MachineBundle $allowed -RecoveryImages $images; throw 'unexpected dll accepted' }
                catch { if ($_.Exception.Message -notlike 'Unexpected bundle payload file*') { throw } }
                [IO.File]::Delete($extra)

                $simulate = $true
                try { Install-Bundle User; throw 'missing rollback' }
                catch { if ($_.Exception.Message -notlike 'injected failure*') { throw } }
                if (-not [IO.File]::Exists((Join-Path $UserBundle '签名\a.png'))) { throw 'old image lost' }
                $simulate = $false
                # 验证迁移已成功、随后删除旧备份失败的回滚分支。
                function Remove-Item {
                    [CmdletBinding()]
                    param([string]$LiteralPath, [switch]$Recurse, [switch]$Force)
                    if ($LiteralPath -like '*.bundle.backup.*') { throw 'fixture cleanup failure' }
                    Microsoft.PowerShell.Management\Remove-Item @PSBoundParameters
                }
                try { Install-Bundle User; throw 'missing rollback after cleanup error' }
                catch { if ($_.Exception.Message -notlike 'fixture cleanup failure*') { throw } }
                Microsoft.PowerShell.Management\Remove-Item -LiteralPath 'function:Remove-Item'
                if (-not [IO.File]::Exists((Join-Path $UserBundle '签名\a.png'))) { throw 'old image not restored' }
                $other = Join-Path $PSScriptRoot 'foreign'
                [void][IO.Directory]::CreateDirectory($other)
                try { Save-InstalledPlotAssets $other $UserBundle; throw 'foreign path permitted' }
                catch { if ($_.Exception.Message -notlike 'Invalid UNCAD installation path*') { throw } }

                $junction = Join-Path $UserBundle '签章'
                [void](New-Item -ItemType Junction -Path $junction -Target $other)
                try {
                    try { Save-InstalledPlotAssets $UserBundle $UserBundle; throw 'junction accepted' }
                    catch { if ($_.Exception.Message -notlike 'Signature folders must*') { throw } }
                }
                finally { [IO.Directory]::Delete($junction) }

                Install-Bundle User
                # 模拟先前中断升级后，已放好新包、上次备份目录尚在的情形。
                [IO.Directory]::Move($MachineBundle, ($MachineBundle + '.backup.20261225000001'))
                [void][IO.Directory]::CreateDirectory($MachineBundle)
                Recover-InterruptedInstall (Split-Path -Parent $MachineBundle) $MachineBundle
                """;
            string repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            File.Copy(Path.Combine(repo, "installer.ps1"), Path.Combine(root, "installer.ps1"));
            string path = Path.Combine(root, "fixture.ps1");
            File.WriteAllText(path, script, new UTF8Encoding(true));
            var start = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + path + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                WorkingDirectory = root
            };
            using var p = Process.Start(start);
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(30000))
            {
                p.Kill();
                p.WaitForExit();
                throw new TimeoutException("Installer fixture timed out.");
            }
            Assert.True(p.ExitCode == 0, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
        }
    }
}
