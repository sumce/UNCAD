using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// Issue #21 test-tier inventory. tests/test-tiers.json is the reviewed
    /// classification of every tests/UNCAD.Tests *Tests.cs class; scripts/ci-local.ps1
    /// executes the hosted tiers from it. These tests keep the inventory complete
    /// and stop a class from being admitted to a hosted tier with unsupported
    /// discovery or without the reviewed behavior areas.
    /// </summary>
    public sealed class TestTierManifestTests
    {
        private static readonly string[] HostedTiers = { "SourceContract", "PureBehavior" };
        private static readonly string[] AllTiers =
        {
            "PureBehavior", "SourceContract", "WindowsIO-WPF", "CADRuntime", "RealIntegration"
        };
        private static readonly string[] RequiredAreas =
        {
            "boq", "identity", "rollback", "cache", "concurrency"
        };

        [Fact]
        public void EveryTestClass_IsClassifiedExactlyOnce()
        {
            Dictionary<string, object> manifest = LoadManifest();
            Dictionary<string, object>[] entries = Classes(manifest);
            List<TestSource> discovered = DiscoverTestSources();

            string[] missing = discovered
                .Where(source => entries.All(entry => (string)entry["name"] != source.ClassName))
                .Select(source => source.ClassName).ToArray();
            Assert.True(missing.Length == 0,
                "Unclassified test class(es): " + string.Join(", ", missing) +
                ". Add each new *Tests.cs class to tests/test-tiers.json with a reviewed tier " +
                "(PureBehavior, SourceContract, WindowsIO-WPF, CADRuntime or RealIntegration).");

            string[] unknown = entries
                .Select(entry => (string)entry["name"])
                .Where(name => discovered.All(source => source.ClassName != name)).ToArray();
            Assert.True(unknown.Length == 0,
                "tests/test-tiers.json lists test class(es) with no source: " + string.Join(", ", unknown));
            Assert.Equal(discovered.Count, entries.Length);
            Assert.Equal(entries.Length, entries.Select(entry => (string)entry["name"]).Distinct().Count());

            foreach (TestSource source in discovered)
            {
                Dictionary<string, object>[] matches = entries
                    .Where(entry => (string)entry["name"] == source.ClassName).ToArray();
                Assert.True(matches.Length == 1,
                    "Test class " + source.ClassName + " must appear exactly once in tests/test-tiers.json.");
                Assert.Equal(source.FileName, (string)matches[0]["file"]);
                Assert.Contains((string)matches[0]["tier"], AllTiers);
            }

            foreach (Dictionary<string, object> entry in entries)
            {
                string name = (string)entry["name"];
                string file = (string)entry["file"];
                Assert.True(File.Exists(Path.Combine(TestRoot, file)),
                    "Manifest entry " + name + " points to missing file " + file + ".");
                Assert.Contains("public", File.ReadAllText(Path.Combine(TestRoot, file)));
            }
        }

        [Fact]
        public void HostedTiers_UseOnlyFactAndInlineData_AndCoverRequiredAreas()
        {
            Dictionary<string, object> manifest = LoadManifest();
            string[] hostedTiers = Strings(manifest["hostedTiers"]);
            Assert.Equal(HostedTiers.OrderBy(tier => tier), hostedTiers.OrderBy(tier => tier));

            Dictionary<string, object> tiers = (Dictionary<string, object>)manifest["tiers"];
            Assert.Equal(AllTiers.OrderBy(tier => tier), tiers.Keys.OrderBy(tier => tier));

            Dictionary<string, object>[] entries = Classes(manifest);
            Dictionary<string, object>[] hosted = entries
                .Where(entry => hostedTiers.Contains((string)entry["tier"])).ToArray();
            Assert.NotEmpty(hosted);

            foreach (Dictionary<string, object> entry in hosted)
            {
                string file = Path.Combine(TestRoot, (string)entry["file"]);
                string text = File.ReadAllText(file);
                Assert.False(
                    Regex.IsMatch(text, @"(?m)^\s*\[(MemberData|ClassData|Fact\s*\(|Theory\s*\()"),
                    "Hosted test source uses unsupported discovery: " + entry["file"]);
                Assert.True(
                    Regex.IsMatch(text, @"(?m)^\s*\[(Fact|InlineData)\b"),
                    "Hosted test source has no Fact/InlineData cases: " + entry["file"]);
            }

            foreach (string area in RequiredAreas)
            {
                Dictionary<string, object>[] covered = hosted
                    .Where(entry => entry.ContainsKey("area") && (string)entry["area"] == area)
                    .ToArray();
                Assert.True(covered.Length > 0,
                    "Hosted tiers must cover behavior area: " + area);
            }
        }

        [Theory]
        [InlineData("BoqWorkbookWriterTests")]
        [InlineData("CircuitMatcherTests")]
        [InlineData("ExistingFillIdentityResolverTests")]
        [InlineData("FileBatchRollbackTests")]
        [InlineData("AtomicFileWriterTests")]
        [InlineData("MachineWorkbookSnapshotStoreTests")]
        [InlineData("FillWorkbookSnapshotTests")]
        [InlineData("OperationLogTests")]
        [InlineData("FileUpdateLockTests")]
        [InlineData("OutputLayoutTests")]
        [InlineData("PdfPlotPipelineTests")]
        public void RequiredBehaviorCoverage_StaysInHostedPureBehavior(string className)
        {
            Dictionary<string, object> entry = Assert.Single(Classes(LoadManifest()),
                item => (string)item["name"] == className);
            Assert.Equal("PureBehavior", (string)entry["tier"]);
        }

        [Theory]
        [InlineData("QuickLineCadServiceTests", "CADRuntime")]
        [InlineData("RealWorkbookSanitizedFixtureTests", "RealIntegration")]
        [InlineData("SettingsWindowTests", "WindowsIO-WPF")]
        [InlineData("FillOrbitPreviewWindowTests", "WindowsIO-WPF")]
        public void RuntimeDependentSuites_StayOutOfHostedTiers(string className, string tier)
        {
            Dictionary<string, object> entry = Assert.Single(Classes(LoadManifest()),
                item => (string)item["name"] == className);
            Assert.Equal(tier, (string)entry["tier"]);
            Assert.DoesNotContain(tier, HostedTiers);
        }

        [Fact]
        public void HostedTiers_KeepTheOriginalContractAndBehaviorSuites()
        {
            var tiers = Classes(LoadManifest()).ToDictionary(
                entry => (string)entry["name"], entry => (string)entry["tier"]);
            foreach (string name in new[]
            {
                "LayerGuardTests", "BundleLoadingTests", "CommandAuditTests",
                "ConfigKeysTests", "FillFeatureStageContractTests", "ArchitectureHealthReportTests",
                "VersionBumpBundleLoadingTests", "DependencyBundleLoadingTests",
                "DependencyReproducibilityTests", "TestTierManifestTests"
            })
                Assert.Equal("SourceContract", tiers[name]);
            foreach (string name in new[]
            {
                "BlockNameNormalizerTests", "CircuitIdentityKeyTests", "BoqFeatureNameTests",
                "StatCalculatorTests", "TextParserTests", "CableReservePolicyTests"
            })
                Assert.Equal("PureBehavior", tiers[name]);
        }

        [Fact]
        public void HostedWorkflow_RunsBothTiersAndCiLocalReadsTheManifest()
        {
            string ciLocal = File.ReadAllText(Path.Combine(Root, "scripts", "ci-local.ps1"));
            Assert.Contains("tests\\test-tiers.json", ciLocal);
            Assert.Contains("ConvertFrom-Json", ciLocal);
            Assert.Contains("$manifest.hostedTiers", ciLocal);

            string workflow = File.ReadAllText(Path.Combine(Root, ".github", "workflows",
                "build-hosted.yml"));
            foreach (string tier in HostedTiers)
            {
                Assert.Matches(@"-HostedTier\s+" + tier + @"\b", workflow);
            }
            Assert.Contains("hosted-test-evidence", workflow);
        }

        private sealed class TestSource
        {
            public string ClassName { get; set; }
            public string FileName { get; set; }
        }

        private static List<TestSource> DiscoverTestSources()
        {
            var sources = new List<TestSource>();
            foreach (string path in Directory.GetFiles(TestRoot, "*Tests.cs", SearchOption.AllDirectories))
            {
                if (path.IndexOf("\\bin\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    path.IndexOf("\\obj\\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                string text = File.ReadAllText(path);
                MatchCollection matches = Regex.Matches(text,
                    @"(?m)^\s*public\s+(?:sealed\s+|static\s+|abstract\s+|partial\s+)*class\s+(\w+)");
                Assert.True(matches.Count == 1,
                    "Expected exactly one public test class in " + Path.GetFileName(path) + ".");
                sources.Add(new TestSource
                {
                    ClassName = matches[0].Groups[1].Value,
                    FileName = Path.GetFileName(path)
                });
            }
            return sources;
        }

        private static Dictionary<string, object> LoadManifest()
        {
            string path = Path.Combine(Root, "tests", "test-tiers.json");
            Assert.True(File.Exists(path), "Missing test tier manifest: " + path);
            return (Dictionary<string, object>)new JavaScriptSerializer()
                .DeserializeObject(File.ReadAllText(path));
        }

        private static Dictionary<string, object>[] Classes(Dictionary<string, object> manifest)
            => ((object[])manifest["classes"]).Cast<Dictionary<string, object>>().ToArray();

        private static string[] Strings(object value)
            => ((object[])value).Select(item => (string)item).ToArray();

        private static string Root => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", ".."));

        private static string TestRoot => Path.Combine(Root, "tests", "UNCAD.Tests");
    }
}
