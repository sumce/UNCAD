using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    public class BundleLoadingTests
    {
        private const string UpgradeIdentity = "{41F7BA86-67B4-4C2C-BE9C-13FAF437F264}";

        [Fact]
        public void Manifest_HasVersionSpecificProductAndStableUpgradeIdentity()
        {
            XElement package = LoadManifest();
            // D-032/D-039：AppVersion 必须与 VersionLabel 一致，或为
            // “label+第四位”的四段式（开发版直接用 label，含 -dev 后缀）。
            string appVersion = (string)package.Attribute("AppVersion");
            Assert.True(
                string.Equals(appVersion, ProductMetadata.VersionLabel, StringComparison.Ordinal)
                || appVersion != null && appVersion.StartsWith(
                    ProductMetadata.VersionLabel + ".", StringComparison.Ordinal),
                "AppVersion '" + appVersion + "' 与 VersionLabel '"
                + ProductMetadata.VersionLabel + "' 不一致");
            Assert.Equal("UNCAD", (string)package.Attribute("Name"));
            Assert.Equal("Online", (string)package.Attribute("LicenseMode"));
            Assert.Equal("", (string)package.Attribute("LicenseExpiresUtc"));
            Assert.Equal("", (string)package.Attribute("CustomerCode"));
            Assert.Equal("https://www.unsiao.com", (string)package.Attribute("Website"));
            Assert.Equal("UNSIAO.Ltd", (string)package.Element("CompanyDetails")?.Attribute("Name"));
            Assert.Equal("https://www.unsiao.com", (string)package.Element("CompanyDetails")?.Attribute("Website"));
            string productCode = (string)package.Attribute("ProductCode");
            string upgradeCode = (string)package.Attribute("UpgradeCode");
            Assert.True(Guid.TryParse(productCode, out Guid productId));
            Assert.Equal(Guid.Parse(UpgradeIdentity), Guid.Parse(upgradeCode));
            Assert.NotEqual(Guid.Empty, productId);
            Assert.NotEqual(Guid.Parse(UpgradeIdentity), productId);
            Assert.NotEqual(Guid.Parse("{414BF7AA-041D-482C-8869-D2C0FC970DCD}"), productId);
            Assert.NotEqual(Guid.Parse("{ED3A8883-ED40-4CB7-A915-A1F092B4C355}"), productId); // 3.10.0
            Assert.NotEqual(Guid.Parse("{18E62BEF-1561-4484-B66B-8899FA2B56D6}"), productId); // 3.10.1
            Assert.NotEqual(Guid.Parse("{4DE49457-B0F1-4430-A47D-91E6CA603ED8}"), productId); // 3.10.2.0 candidate
            Assert.NotEqual(Guid.Parse("{66FD0C4C-CFD6-4638-AEFD-E5DF9F8A08D8}"), productId); // 3.10.2.1
            Assert.NotEqual(Guid.Parse("{D5175250-9B30-4304-B8C9-788CC8CCE2AC}"), productId); // 3.10.3.0
            Assert.NotEqual(Guid.Parse("{D52BF64A-ED88-49EF-A9DA-CB01346ADE67}"), productId); // first 3.10.4-dev build
            Assert.NotEqual(Guid.Parse("{0B6B4FB9-8C17-4E36-BF3D-E46A28D7DD93}"), productId); // XWORK trial
        }

        [Fact]
        public void ManifestAppVersion_AgreesModuleVersionLabel()
        {
            XElement package = LoadManifest();
            string appVersion = (string)package.Attribute("AppVersion");
            Assert.NotNull(appVersion);
            // D-032 版本策略：X.Y.Z 只在**加功能**时递增；不加功能（修 bug、测试/基建、
            // 文档、清理）保持前三段不变，只把第四位 +1，例如 2.6.9 → 2.6.9.1。
            // 因此这里只要求 AppVersion 的前三段等于用户可见的 VersionLabel。
            // installer.ps1 对 DLL FileVersion 用同一口径，这是保持"包 = 运行的程序"
            // 同一版本的接合点（D-010）。
            Assert.True(
                appVersion == ProductMetadata.VersionLabel
                    || appVersion.StartsWith(ProductMetadata.VersionLabel + ".",
                        StringComparison.Ordinal),
                "Package AppVersion='" + appVersion + "' does not agree with ProductMetadata.VersionLabel='" +
                ProductMetadata.VersionLabel + "'.");
        }

        [Fact]
        public void ReleaseNoteDocument_ExistsForVersionLabel()
        {
            string path = RepoFile("docs", "RELEASE-" + ProductMetadata.VersionLabel + ".md");
            if (ProductMetadata.VersionLabel.EndsWith("-dev",
                StringComparison.OrdinalIgnoreCase))
            {
                // D-039：开发版没有发布页；去掉 -dev 切正式版时本测试会重新要求它。
                Assert.False(File.Exists(path),
                    "开发版不应有发布页: " + path);
                return;
            }
            Assert.True(File.Exists(path),
                "Release note document is missing: docs/RELEASE-" + ProductMetadata.VersionLabel + ".md");
            Assert.NotEmpty(File.ReadAllText(path).Trim());
        }

        [Fact]
        public void Manifest_DeclaresEveryCanonicalCommandForOnDemandLoading()
        {
            XElement entry = LoadManifest().Element("Components")
                ?.Element("ComponentEntry");
            Assert.NotNull(entry);
            Assert.Equal("True", (string)entry.Attribute("LoadOnAutoCADStartup"));
            Assert.Equal("True", (string)entry.Attribute("LoadOnCommandInvocation"));
            string[] declared = (entry.Element("Commands")
                ?.Elements("Command").Select(item => (string)item.Attribute("Global"))
                ?? Enumerable.Empty<string>()).ToArray();
            Assert.Equal(declared.Length,
                declared.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(CommandIds.Registered.OrderBy(command => command),
                declared.OrderBy(command => command), StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public void Installer_UnblocksDownloadedBundleAndExplainsUserScope()
        {
            string script = File.ReadAllText(RepoFile("installer.ps1"));
            Assert.Contains("Unblock-BundleFiles $SourceBundle", script);
            Assert.Contains("Unblock-BundleFiles $stage", script);
            Assert.Contains("Unblock-BundleFiles $destination", script);
            Assert.Contains("current Windows user only", script);
            Assert.Contains("use AutoCAD RIBBON if hidden", script);
            Assert.Contains("$unexpectedCommands", script);
            Assert.Contains("$duplicateCommands", script);
            Assert.Contains("Assert-BundleChecksums $BundlePath", script);
            Assert.Contains("\"U1DWG\"", script);
        }

        [Fact]
        public void Installer_PublicCommandAllowListMatchesRegisteredCommands()
        {
            string script = File.ReadAllText(RepoFile("installer.ps1"));
            Match block = Regex.Match(script,
                @"\$expectedCommands\s*=\s*@\((?<body>[\s\S]*?)\)\s*foreach\s*\(\$requiredCommand",
                RegexOptions.CultureInvariant);
            Assert.True(block.Success, "installer.ps1 expected-command block was not found.");
            string[] commands = Regex.Matches(block.Groups["body"].Value,
                    "\"(?<command>[^\"]+)\"", RegexOptions.CultureInvariant)
                .Cast<Match>().Select(item => item.Groups["command"].Value)
                .ToArray();

            Assert.Equal(CommandIds.Registered.OrderBy(item => item),
                commands.OrderBy(item => item), StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public void Installer_RecoversInterruptedInstallAndReportsRollbackFailure()
        {
            string script = File.ReadAllText(RepoFile("installer.ps1"));

            Assert.Contains("Recover-InterruptedInstall $parent $destination", script);
            Assert.Contains("Previous installation was restored and verified.", script);
            Assert.Contains("安装失败且回滚未完成", script);
            Assert.Contains("-AllowMissingChecksums", script);
            Assert.DoesNotContain("Move-Item -LiteralPath $backup -Destination $destination -ErrorAction SilentlyContinue", script);
        }

        [Fact]
        public void Installer_ClearsStaleCommandRegistrationCacheOnInstallAndUninstall()
        {
            string script = File.ReadAllText(RepoFile("installer.ps1"));

            // 缓存清理函数必须存在,并在安装成功与卸载时都被调用;
            // 覆盖 HKCU 与 HKLM 两个注册表分支。
            Assert.Contains("function Clear-CommandRegistrationCache", script);
            Assert.Contains("Applications\\UNCAD", script);
            int install = script.IndexOf("Restart AutoCAD 2022.", StringComparison.Ordinal);
            int installCall = script.IndexOf("Clear-CommandRegistrationCache", install,
                StringComparison.Ordinal);
            Assert.True(installCall > install,
                "Install path must clear the stale command registration cache.");
            int uninstall = script.IndexOf("function Uninstall-Bundle", StringComparison.Ordinal);
            int uninstallCall = script.IndexOf("Clear-CommandRegistrationCache", uninstall,
                StringComparison.Ordinal);
            Assert.True(uninstallCall > uninstall,
                "Uninstall path must clear the stale command registration cache.");
            Assert.Contains("\"HKCU:\"", script);
            Assert.Contains("\"HKLM:\"", script);
        }

        [Fact]
        public void CadIntegrationRunner_TrustsOnlyItsTemporaryFixtureInsideAnIsolatedProfile()
        {
            string script = File.ReadAllText(RepoFile("tests", "UNCAD.CadIntegration", "run.ps1"));
            Assert.DoesNotContain("SECURELOAD", script, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("/isolate \"{0}\" \"{1}\" /i \"{2}\" /s \"{3}\"", script);
            Assert.Contains("$profileKey, $profileDir, $drawingPath, $scriptPath", script);
            Assert.Contains("$trustedDir = Join-Path $runDir 'bin'", script);
            Assert.Contains("['UNCAD_CAD_BIN'] = $trustedDir", script);
            Assert.Contains("if ($consoleExitCode -ne 0)", script);
            Assert.Contains("if ($resultValue -ne 'PASS')", script);
            int verify = script.IndexOf("(getvar \"ROAMABLEROOTPREFIX\")", StringComparison.Ordinal);
            int trust = script.IndexOf("(setvar \"TRUSTEDPATHS\" (getenv \"UNCAD_CAD_BIN\"))",
                StringComparison.Ordinal);
            int load = script.IndexOf("(if uc_isolated (command \"_.NETLOAD\"", StringComparison.Ordinal);
            int restore = script.IndexOf("(if uc_isolated (setvar \"TRUSTEDPATHS\" uc_trust))",
                StringComparison.Ordinal);
            int run = script.IndexOf("(if uc_isolated (command (getenv \"UNCAD_CAD_COMMAND\"))",
                StringComparison.Ordinal);
            Assert.True(verify >= 0 && verify < trust && trust < load && load < restore && restore < run,
                "Verify isolation before temporarily trusting the fixture, then restore trust before the test.");
        }

        [Fact]
        public void OfflineGuideImagesAreLocalAndIncludedInTheRelease()
        {
            var guide = File.ReadAllText(RepoFile("快速上手.html"));
            var release = File.ReadAllText(RepoFile("release.ps1"));
            Assert.Contains("快速上手.html", release);
            Assert.DoesNotContain("<script", guide, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("https:", guide, StringComparison.OrdinalIgnoreCase);
            var images = Regex.Matches(guide, "<img src=\"([^\"]+)\"");
            Assert.True(images.Count >= 3);
            foreach (Match image in images)
            {
                string path = image.Groups[1].Value;
                Assert.Matches(@"^docs/assets/[a-z-]+\.png$", path);
                Assert.True(File.Exists(RepoFile(path)), path);
                Assert.Contains("\"" + Path.GetFileName(path) + "\"", release);
            }
            foreach (var command in new[] { "XWORK", "XTRACE", "XDIFF", "XCHECK", "XSEARCH", "U1LX" })
                Assert.Contains(command, guide);
        }

        [Fact]
        public void PackageTestsUseTheShippedTemplateAndOnlyAddTheCompiledFixture()
        {
            string runner = File.ReadAllText(RepoFile("tests", "UNCAD.CadIntegration", "run.ps1"));
            Assert.Contains("$InputDrawing = Join-Path $PackageBundle 'Resources\\XFrameTemplate.dwg'", runner);
            int copy = runner.IndexOf("Get-ChildItem -LiteralPath $PackageBundle", StringComparison.Ordinal);
            int fixture = runner.IndexOf("Copy-Item -LiteralPath $assembly -Destination $trustedDir", StringComparison.Ordinal);
            int verify = runner.IndexOf("Packaged plugin does not match its isolated copy", StringComparison.Ordinal);
            int other = runner.IndexOf("Get-ChildItem -LiteralPath (Split-Path -LiteralPath $assembly)", StringComparison.Ordinal);
            Assert.True(copy > 0 && copy < fixture && fixture < verify && verify < other);
            Assert.Contains("['UNCAD_CAD_PACKAGE_HASH'] = $hash", runner);
            string suite = File.ReadAllText(RepoFile("tests", "UNCAD.CadIntegration", "test-package.ps1"));
            int expected = suite.IndexOf("Package ZIP SHA-256 mismatch", StringComparison.Ordinal);
            int expand = suite.IndexOf("Expand-Archive", StringComparison.Ordinal);
            int check = suite.IndexOf("-Mode VerifyPackage", StringComparison.Ordinal);
            int run = suite.IndexOf("-PackageBundle $bundle", StringComparison.Ordinal);
            Assert.True(expected >= 0 && expected < expand && expand < check && check < run);
            Assert.Contains("'UNCAD_PACKAGE_SELFTEST'", suite);
        }

        [Fact]
        public void Release_RejectsStaleOrMismatchedBuildOutput()
        {
            string script = File.ReadAllText(RepoFile("release.ps1"));

            Assert.Contains("-NoBuild rejected: source is newer than UNCAD.dll", script);
            Assert.Contains("Bundle UNCAD.dll does not match the verified build output", script);
            Assert.Contains("Get-FileHash $buildOutput -Algorithm SHA256", script);
            Assert.Contains("Assert-TreeMatches (Split-Path -Parent $buildOutput) $bundle \"DLL payload\" \"*.dll\"", script);
            Assert.DoesNotContain("Web\\QuickLine3D", script);
        }

        [Fact]
        public void ReleaseScript_AssertsVersionLabelAgreesWithPackageAndReleaseNote()
        {
            string script = File.ReadAllText(RepoFile("release.ps1"));

            // D-010: release.ps1 must own the join between the user-facing label,
            // the bundle manifest AppVersion, and the release note document.
            Assert.Contains("ProductMetadata.VersionLabel was not found", script);
            Assert.Contains("Release version mismatch:", script);
            Assert.Contains("Release note document is missing:", script);
            Assert.Contains("Release note document is empty:", script);
        }

        [Fact]
        public void PackagePipeline_UsesExplicitPayloadAllowList()
        {
            string[] expected =
            {
                "PackageContents.xml", "UNCAD.dll", "NPOI.dll", "NPOI.OOXML.dll",
                "NPOI.OpenXml4Net.dll", "NPOI.OpenXmlFormats.dll",
                "ICSharpCode.SharpZipLib.dll", "BouncyCastle.Crypto.dll",
                "EmbedIO.dll", "Swan.Lite.dll", "System.ValueTuple.dll",
                "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll",
                "Microsoft.Web.WebView2.Wpf.dll",
                "Wpf.Ui.dll", "Wpf.Ui.Abstractions.dll",
                "runtimes\\win-x64\\native\\WebView2Loader.dll",
                // 3.9.0（D-062）：内嵌 LA 批量打印（MIT，vendored）的托管/原生依赖、
                // 随包 PIA2/PIA3 绘图仪模板与 MIT 许可声明。
                "UNCAD.BatchPlot.dll", "PianNoCN.dll", "Newtonsoft.Json.dll",
                "PdfSharp.dll", "PdfSharp.Charting.dll", "QRCoder.dll",
                "Docnet.Core.dll", "pdfium.dll",
                "System.Resources.Extensions.dll", "System.Memory.dll",
                "System.Buffers.dll", "System.Numerics.Vectors.dll",
                "System.Runtime.CompilerServices.Unsafe.dll",
                "LICENSE-LA-BatchPlot.txt",
                "Plotters\\README.md",
                "Plotters\\PIA2\\LA_dwf.pc3", "Plotters\\PIA2\\LA_jpg.pc3",
                "Plotters\\PIA2\\LA_pdf.pc3", "Plotters\\PIA2\\LA_png.pc3",
                "Plotters\\PIA2\\PMP Files\\LA_dwf.pmp",
                "Plotters\\PIA2\\PMP Files\\LA_jpg.pmp",
                "Plotters\\PIA2\\PMP Files\\LA_pdf.pmp",
                "Plotters\\PIA2\\PMP Files\\LA_png.pmp",
                "Plotters\\PIA3\\LA_pdf.pc3",
                "Plotters\\PIA3\\PMP Files\\LA_pdf.pmp",
                // D-078。U1U 浏览器页面与本机服务依赖随包发布；
                // 独立进程 WebV（UNCAD.Preview.exe）仍然退役。
                "BOQ_Template.xlsx", "Resources\\XFrameTemplate.dwg",
                "Web\\QuickLineOrbit\\index.html",
                "Web\\QuickLineOrbit\\styles.css",
                "Web\\QuickLineOrbit\\app.js",
                "Web\\QuickLineOrbit\\LICENSE-Web.txt",
                "Web\\QuickLineOrbit\\vendor\\three\\LICENSE.txt",
                "Web\\QuickLineOrbit\\vendor\\three\\OrbitControls.js",
                "Web\\QuickLineOrbit\\vendor\\three\\three.core.min.js",
                "Web\\QuickLineOrbit\\vendor\\three\\three.module.min.js",
            };
            string build = File.ReadAllText(RepoFile("build.ps1"));
            string installer = File.ReadAllText(RepoFile("installer.ps1"));

            Assert.Equal(expected.OrderBy(item => item),
                PowerShellArray(build, "bundlePayloadFiles").OrderBy(item => item),
                StringComparer.OrdinalIgnoreCase);
            Assert.Equal(expected.OrderBy(item => item),
                PowerShellArray(installer, "payloadFiles").OrderBy(item => item),
                StringComparer.OrdinalIgnoreCase);
            Assert.Contains("Unexpected bundle payload file", build);
            Assert.Contains("Unexpected bundle payload file", installer);
            Assert.Contains("bundle/UNCAD.bundle/checksums.sha256",
                File.ReadAllText(RepoFile(".gitignore")));
        }

        [Fact]
        public void PackagePipeline_ShipsLocalPreviewPageButNoWebVProcess()
        {
            // D-078。U1U 的 Web 3D 页面（Web/QuickLineOrbit，Vue + three.js）
            // 随包发布；独立进程 WebV（UNCAD.Preview.exe）仍然退役，3D 路径
            // 不得依赖 System.Management 预热或 OpenTK。
            string build = File.ReadAllText(RepoFile("build.ps1"));
            string installer = File.ReadAllText(RepoFile("installer.ps1"));
            string release = File.ReadAllText(RepoFile("release.ps1"));
            string csproj = File.ReadAllText(RepoFile("src", "UNCAD", "UNCAD.csproj"));

            Assert.Contains("WebView2Loader.dll", build);
            Assert.Contains("WebView2Loader.dll", installer);
            Assert.Contains("Microsoft.Web.WebView2", csproj);
            Assert.Contains("QuickLineOrbit", build);
            Assert.Contains("QuickLineOrbit", installer);
            Assert.Contains("Web\\**\\*", csproj);
            Assert.Contains("Join-Path $bundle \"Web\"", release);
            // 脚本注释里提到退役进程名是允许的；不得出现在 payload 清单或工程引用里
            //（payload 清单由 PackagePipeline_UsesExplicitPayloadAllowList 锁死）。
            Assert.DoesNotContain("UNCAD.Preview.csproj", build);
            Assert.DoesNotContain("UNCAD.Preview.csproj", installer);
            Assert.DoesNotContain("UNCAD.Preview", csproj);
            Assert.DoesNotContain("QuickLine3D", build);
            Assert.DoesNotContain("QuickLine3D", installer);
            Assert.DoesNotContain("QuickLine3D", csproj);
            Assert.DoesNotContain("System.Management", csproj);
            Assert.DoesNotContain("UNCAD.Assets.StartupSplash.html", csproj);
            Assert.DoesNotContain("OpenTK", csproj);
            Assert.DoesNotContain("OpenTK", installer);
            Assert.DoesNotContain("UNCAD_TEMPORARY_LICENSE", csproj);
            Assert.DoesNotContain("UNCAD_JSWY_LICENSE", csproj);
        }

        [Fact]
        public void LegacyReleaseScripts_AreDisabled()
        {
            string temporary = File.ReadAllText(RepoFile("release-temp.ps1"));
            string customer = File.ReadAllText(RepoFile("release-jswy.ps1"));

            Assert.Contains("Trial releases are disabled", temporary);
            Assert.Contains("Customer-specific releases are disabled", customer);
            Assert.Contains("release.ps1", temporary);
            Assert.Contains("release.ps1", customer);
        }

        [Fact]
        public void UnifiedRelease_ContainsNoCustomerOrExpiryMetadata()
        {
            string script = File.ReadAllText(RepoFile("release.ps1"));

            Assert.Contains("$productName = \"UNCAD\"", script);
            Assert.Contains("UNCAD-v", script);
            Assert.Contains("artifacts\\Pro", script);
            Assert.Contains("LicenseMode -ne \"Online\"", script);
            Assert.Contains("supplied by pro.key", script);
            Assert.Contains("$verifyArgs = @{ Mode = \"VerifyPackage\" }", script);
            Assert.Contains("SkipAutoCadCheck = $true", script);
            Assert.Contains("Remove-Item $stage -Recurse -Force", script);
            Assert.DoesNotContain("UNCAD-JSWY", script);
            Assert.DoesNotContain("UNCAD-JSHY", script);
        }

        private static XElement LoadManifest()
            => XDocument.Load(RepoFile("bundle", "UNCAD.bundle",
                "PackageContents.xml")).Root;

        private static string[] PowerShellArray(string script, string variable)
        {
            Match block = Regex.Match(script, @"\$" + Regex.Escape(variable)
                + @"\s*=\s*@\((?<body>[\s\S]*?)\)", RegexOptions.CultureInvariant);
            Assert.True(block.Success, "$" + variable + " array was not found.");
            return Regex.Matches(block.Groups["body"].Value,
                    "\"(?<value>[^\"]+)\"", RegexOptions.CultureInvariant)
                .Cast<Match>().Select(match => match.Groups["value"].Value).ToArray();
        }

        private static string RepoFile(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            return parts.Aggregate(root, Path.Combine);
        }
    }
}
