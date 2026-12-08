using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// D-062：LA 批量打印（MIT，`vendor/la-batchplot`）内嵌进 UNCAD 的接线契约。
    /// 锁住四件事：命令面（U1BP）、授权门禁、Bundle 第二组件、发布负载/许可声明。
    /// 上游源码的每个 [CommandMethod] 必须经过 <c>BatchPlotHost.EnsureAllowed</c>，
    /// 否则兼容命令 ZBP_* 会绕过 UNCAD 在线授权。
    /// </summary>
    public class BatchPlotIntegrationContractTests
    {
        [Fact]
        public void CommandContract_ExposesU1BpOnlyToUncadSurface()
        {
            Assert.Contains(CommandIds.BatchPlot, CommandIds.Registered);
            Assert.Contains(CommandIds.BatchPlot, CommandIds.Canonical);
            Assert.Equal("U1BP", CommandIds.BatchPlot);
            Assert.Equal("U1BP", CommandIds.BatchPlotFeatureCommands);

            string feature = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "BatchPlot", "BatchPlotFeature.cs"));
            Assert.Contains("[CommandMethod(CommandIds.BatchPlot", feature);
            Assert.Contains("ProductMetadata.EnsureCommandAllowed(CommandIds.BatchPlot)", feature);
            Assert.Contains("BatchPlotHost.Configure", feature);
        }

        [Fact]
        public void Vendor_IsMitLicensedWithProvenanceAndHostSeam()
        {
            string license = File.ReadAllText(RepoFile("vendor", "la-batchplot", "LICENSE"));
            Assert.Contains("MIT License", license);
            Assert.Contains("Copyright (c) 2026 lihao", license);
            string readme = File.ReadAllText(RepoFile("vendor", "la-batchplot", "README.md"));
            Assert.Contains("Edwardhehe/batchPrintZWCAD", readme);
            Assert.Contains("v1.15.14", readme);
            Assert.Contains("Local modifications", readme);
            Assert.True(File.Exists(RepoFile("vendor", "la-batchplot", "src", "Common",
                "Infrastructure", "BatchPlotHost.cs")));
            Assert.True(File.Exists(RepoFile("src", "UNCAD.BatchPlot",
                "UNCAD.BatchPlot.csproj")));
        }

        [Fact]
        public void EveryVendorCommandMethod_IsGatedByTheUncadLicenseSeam()
        {
            string commandsDirectory = RepoFile("vendor", "la-batchplot", "src",
                "Common", "Commands");
            string[] gates = Directory.GetFiles(commandsDirectory, "*.cs")
                .SelectMany(file => Regex.Matches(File.ReadAllText(file),
                    "BatchPlotHost\\.(?:EnsureAllowed|SkipInstall)\\(\"(?<command>[^\"]+)\"")
                    .Cast<Match>())
                .Select(match => match.Groups["command"].Value)
                .ToArray();
            string[] registrations = Directory.GetFiles(commandsDirectory, "*.cs")
                .SelectMany(file => Regex.Matches(File.ReadAllText(file),
                    "\\[CommandMethod\\(\"(?<command>[^\"]+)\"")
                    .Cast<Match>())
                .Select(match => match.Groups["command"].Value)
                .ToArray();

            Assert.NotEmpty(registrations);
            Assert.Equal(registrations.OrderBy(item => item, StringComparer.Ordinal),
                gates.OrderBy(item => item, StringComparer.Ordinal));
        }

        [Fact]
        public void HostedMode_DisablesUpstreamMenuAndAutoloadInstallers()
        {
            string commands = File.ReadAllText(RepoFile("vendor", "la-batchplot", "src",
                "Common", "Commands", "BatchPlotCommands.cs"));
            // 安装类命令在 UNCAD 宿主下自动跳过；菜单/PGP 只在独立运行时创建。
            Assert.Contains("BatchPlotHost.SkipInstall(\"ZBP_INSTALL_AUTOLOAD\"", commands);
            Assert.Contains("BatchPlotHost.SkipInstall(\"ZBP_UNINSTALL_AUTOLOAD\"", commands);
            Assert.Contains("if (!BatchPlotHost.HostedByUncad)", commands);
        }

        [Fact]
        public void BundleManifest_LoadsBatchPlotAsSecondComponent()
        {
            XElement package = XDocument.Load(RepoFile("bundle", "UNCAD.bundle",
                "PackageContents.xml")).Element("ApplicationPackage");
            XElement[] entries = package.Element("Components").Elements("ComponentEntry")
                .ToArray();
            Assert.Equal(2, entries.Length);
            Assert.Equal("./UNCAD.dll",
                (string)entries[0].Attribute("ModuleName"));
            Assert.Contains("U1BP", entries[0].Element("Commands").Elements("Command")
                .Select(item => (string)item.Attribute("Global")));
            Assert.Equal("./UNCAD.BatchPlot.dll",
                (string)entries[1].Attribute("ModuleName"));
            Assert.Equal("True", (string)entries[1].Attribute("LoadOnAutoCADStartup"));
        }

        [Fact]
        public void ReleasePipeline_ShipsBatchPlotPayloadAndLicense()
        {
            string build = File.ReadAllText(RepoFile("build.ps1"));
            string installer = File.ReadAllText(RepoFile("installer.ps1"));
            foreach (string file in new[]
            {
                "UNCAD.BatchPlot.dll", "pdfium.dll", "PianNoCN.dll",
                "LICENSE-LA-BatchPlot.txt", "Plotters\\PIA2\\LA_pdf.pc3"
            })
            {
                Assert.Contains(file, build);
                Assert.Contains(file, installer);
            }
            Assert.Contains("vendor\\la-batchplot\\LICENSE", build);
            Assert.Contains("Copy-Item -LiteralPath $plottersSource", build);
        }

        private static string RepoFile(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            return parts.Aggregate(root, Path.Combine);
        }
    }
}
