using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Xml.Linq;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// Issue #22 reproducibility contracts: profile-specific NuGet lock files,
    /// locked restore wiring in CI/release, SDK policy, vendored three.js
    /// provenance and the x64 native payloads (pdfium + WebView2 loader).
    /// File-only; no AutoCAD runtime, WPF or network access.
    /// </summary>
    public sealed class DependencyReproducibilityTests
    {
        private static readonly string[] LockedProjects =
        {
            "src/UNCAD", "src/UNCAD.BatchPlot", "tests/UNCAD.Tests", "tests/UNCAD.CadIntegration"
        };

        [Fact]
        public void LockFiles_ExistForBothProfilesAndCoverTheWholeSolution()
        {
            foreach (string project in LockedProjects)
            {
                foreach (string profile in new[] { "packages.lock.json", "packages.hosted.lock.json" })
                {
                    Dictionary<string, Dictionary<string, object>> entries =
                        LoadLock(project + "/" + profile);
                    Assert.NotEmpty(entries);
                }
            }

            Dictionary<string, Dictionary<string, object>> pianNo = LoadLock(
                "vendor/la-batchplot/src/PianNoCN/packages.lock.json");
            Assert.Contains("SharpZipLib@1.3.3", pianNo.Keys);
            Assert.Equal("Direct", (string)pianNo["SharpZipLib@1.3.3"]["type"]);

            // Neither lock file may be git-ignored (they are intentional build inputs).
            string ignore = File.ReadAllText(Path.Combine(Root, ".gitignore"));
            Assert.DoesNotContain("packages.lock.json", ignore);
            Assert.DoesNotContain("packages.hosted.lock.json", ignore);
        }

        [Fact]
        public void AutoCadNuGetPackages_ExistOnlyInTheHostedProfileLocks()
        {
            foreach (string project in LockedProjects)
            {
                Dictionary<string, Dictionary<string, object>> local = LoadLock(project + "/packages.lock.json");
                Assert.DoesNotContain(local.Keys, key => key.StartsWith("AutoCAD.NET@", StringComparison.Ordinal));

                Dictionary<string, Dictionary<string, object>> hosted =
                    LoadLock(project + "/packages.hosted.lock.json");
                foreach (string package in new[] { "AutoCAD.NET", "AutoCAD.NET.Core", "AutoCAD.NET.Model" })
                {
                    string key = package + "@24.1.51000";
                    Assert.True(hosted.ContainsKey(key), project + " hosted lock is missing " + key);
                    Assert.Equal("Direct", (string)hosted[key]["type"]);
                }
            }

            // The non-AutoCAD direct packages must match the declared versions in both profiles.
            AssertDirect(local: true, "src/UNCAD", "Microsoft.Web.WebView2", "1.0.4191.47");
            AssertDirect(local: true, "src/UNCAD", "NPOI", "2.5.6");
            AssertDirect(local: true, "src/UNCAD", "WPF-UI", "4.0.2");
            AssertDirect(local: true, "src/UNCAD.BatchPlot", "Docnet.Core", "2.6.0");
            AssertDirect(local: true, "src/UNCAD.BatchPlot", "Newtonsoft.Json", "13.0.3");
            AssertDirect(local: true, "src/UNCAD.BatchPlot", "PDFsharp", "1.50.5147");
            AssertDirect(local: true, "src/UNCAD.BatchPlot", "QRCoder", "1.4.3");
            AssertDirect(local: true, "src/UNCAD.BatchPlot", "SharpZipLib", "1.3.3");
            AssertDirect(local: true, "tests/UNCAD.Tests", "xunit", "2.9.2");
            AssertDirect(local: true, "tests/UNCAD.Tests", "xunit.runner.visualstudio", "2.8.2");
            AssertDirect(local: true, "tests/UNCAD.Tests", "Microsoft.NET.Test.Sdk", "17.11.1");
        }

        [Fact]
        public void DirectoryBuildProps_SelectsProfileLockFilesAndExcludesWpfTempProjects()
        {
            XElement props = XDocument.Load(Path.Combine(Root, "Directory.Build.props")).Root;
            XElement lockSetting = Assert.Single(props.Descendants("RestorePackagesWithLockFile"),
                item => (string)item.Parent.Attribute("Condition") !=
                    "'$(MSBuildProjectName)' == 'PianNoCN'");
            Assert.Equal("true", lockSetting.Value);
            string condition = (string)lockSetting.Parent.Attribute("Condition");
            Assert.NotNull(condition);
            foreach (string project in new[] { "UNCAD", "UNCAD.BatchPlot", "UNCAD.Tests", "UNCAD.CadIntegration" })
            {
                Assert.Contains("'" + project + "'", condition);
            }
            Assert.DoesNotContain("_wpftmp", condition);

            XElement lockPath = Assert.Single(props.Descendants("NuGetLockFilePath"));
            Assert.Equal("packages.hosted.lock.json", lockPath.Value);
            Assert.Contains("UseAutoCadNuGet", (string)lockPath.Attribute("Condition"));
            Assert.Contains("'true'", (string)lockPath.Attribute("Condition"));

            // PianNoCN is multi-target and profile-independent: one lock file for both profiles.
            XElement pianNo = Assert.Single(props.Descendants("RestorePackagesWithLockFile"),
                item => (string)item.Parent.Attribute("Condition") == "'$(MSBuildProjectName)' == 'PianNoCN'");
            Assert.Equal("true", pianNo.Value);

            Dictionary<string, object> global = LoadJson("global.json");
            Dictionary<string, object> sdk = (Dictionary<string, object>)global["sdk"];
            Assert.Equal("10.0.100", sdk["version"]);
            Assert.Equal("latestMajor", sdk["rollForward"]);
            Assert.Equal(false, sdk["allowPrerelease"]);
        }

        [Theory]
        [InlineData(".github/workflows/build-hosted.yml", "dotnet build")]
        [InlineData(".github/workflows/release.yml", "release.ps1")]
        [InlineData(".github/workflows/tests.yml", "ci-local.ps1")]
        public void LockedRestore_PrecedesTheBuildOrTestStep(string workflow, string consumer)
        {
            string text = File.ReadAllText(Path.Combine(Root, workflow));
            Match[] restores = Regex.Matches(text,
                @"(?m)^\s*(?:run:\s*)?dotnet\s+restore\s+UNCAD\.slnx[^\r\n]*").Cast<Match>().ToArray();
            Assert.NotEmpty(restores);
            foreach (Match restore in restores)
                Assert.Matches(@"(--locked-mode|RestoreLockedMode\s*=\s*true)", restore.Value);
            if (workflow.EndsWith("build-hosted.yml", StringComparison.Ordinal))
                Assert.Contains(restores, item => !item.Value.Contains("UseAutoCadNuGet=true"));
            Match finalRestore = restores.Last();
            Assert.Equal(!workflow.EndsWith("tests.yml", StringComparison.Ordinal),
                finalRestore.Value.Contains("UseAutoCadNuGet=true"));
            Assert.True(text.IndexOf(consumer, finalRestore.Index, StringComparison.Ordinal) > finalRestore.Index,
                workflow + " must run " + consumer + " after the final locked restore.");
        }

        [Fact]
        public void ThreeJsProvenance_MatchesTheVendoredFiles()
        {
            Dictionary<string, object> provenance = LoadJson("docs/three-js-provenance.json");
            Dictionary<string, object> upstream = (Dictionary<string, object>)provenance["upstream"];
            Assert.Equal("https://github.com/mrdoob/three.js", upstream["repository"]);
            Assert.Equal("r185", upstream["tag"]);
            Assert.Equal("2431a09f46f34c560bc8e44b33be0e567723d5b9", upstream["commit"]);
            Assert.Equal("0.185.1", upstream["npmVersion"]);
            Assert.Equal("2431a09f46f34c560bc8e44b33be0e567723d5b9", upstream["npmGitHead"]);
            Assert.Equal("MIT", provenance["license"]);

            Dictionary<string, object>[] files = ((object[])provenance["files"])
                .Cast<Dictionary<string, object>>().ToArray();
            Assert.Equal(4, files.Length);
            foreach (Dictionary<string, object> file in files)
            {
                string path = (string)file["path"];
                string fullPath = Path.Combine(Root, path);
                Assert.True(File.Exists(fullPath), "Missing vendored file: " + path);
                string actual = LfSha256(fullPath);
                Assert.Equal((string)file["sha256LfNormalized"], actual);
                bool identical = (bool)file["identicalToUpstream"];
                if (identical)
                {
                    Assert.Equal((string)file["upstreamSha256LfNormalized"], actual);
                }
                else
                {
                    Assert.NotEqual((string)file["upstreamSha256LfNormalized"], actual);
                    Assert.False(string.IsNullOrWhiteSpace((string)file["modification"]));
                }
            }

            string threeDirectory = Path.Combine(Root,
                "src", "UNCAD", "Web", "QuickLineOrbit", "vendor", "three");
            string core = File.ReadAllText(Path.Combine(threeDirectory, "three.core.min.js"));
            Assert.Contains("\"185\"", core);
            string orbit = File.ReadAllText(Path.Combine(threeDirectory, "OrbitControls.js"));
            Assert.Contains("from './three.module.min.js';", orbit);
            Assert.DoesNotContain("from 'three';", orbit);
            string licence = File.ReadAllText(Path.Combine(threeDirectory, "LICENSE.txt"));
            Assert.Contains("MIT License", licence);
            Assert.Contains("three.js authors", licence);
        }

        [Fact]
        public void SemanticGuardWorkflow_RestoresTheHostedProfileInLockedMode()
        {
            string workflow = File.ReadAllText(Path.Combine(Root, ".github", "workflows",
                "architecture-semantic.yml"));
            Assert.Contains("dotnet build $project", workflow);
            Assert.Contains("-p:UseAutoCadNuGet=true", workflow);
            Assert.Contains("-p:RestoreLockedMode=true", workflow);
        }

        [Fact]
        public async Task DependencyInventory_RejectsAssetsFromTheOtherRestoreProfile()
        {
            string assets = File.ReadAllText(Path.Combine(Root, "src", "UNCAD", "obj", "project.assets.json"));
            string wrongProfile = assets.Contains("AutoCAD.NET/") ? "Local" : "Hosted";
            string output = Path.Combine(Path.GetTempPath(), "uncad-deps-" + Guid.NewGuid().ToString("N"));
            string script = Path.Combine(Root, "scripts", "Get-DependencyInventory.ps1");
            var start = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \""
                    + script + "\" -NoRestore -Profile " + wrongProfile + " -OutputDirectory \"" + output + "\"",
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            try
            {
                using (var process = Process.Start(start))
                {
                    var stderr = process.StandardError.ReadToEndAsync();
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    if (!process.WaitForExit(30000))
                    {
                        process.Kill();
                        throw new TimeoutException("Dependency inventory did not terminate.");
                    }
                    string diagnostics = (await stderr) + (await stdout);
                    Assert.NotEqual(0, process.ExitCode);
                    Assert.Contains("Restore profile mismatch", diagnostics);
                    Assert.False(File.Exists(Path.Combine(output, "sbom.cdx.json")));
                }
            }
            finally
            {
                if (Directory.Exists(output)) Directory.Delete(output, true);
            }
        }

        [Fact]
        public void NativePayloads_AreX64Dlls()
        {
            string baseDirectory = AppContext.BaseDirectory;
            AssertX64Dll(Path.Combine(baseDirectory, "pdfium.dll"));
            AssertX64Dll(Path.Combine(baseDirectory, "runtimes", "win-x64", "native", "WebView2Loader.dll"));

            // BatchPlot explicitly uses bin/ without a configuration or framework subdirectory.
            AssertX64Dll(Path.Combine(Root, "src", "UNCAD.BatchPlot", "bin", "pdfium.dll"));
        }

        private static void AssertDirect(bool local, string project, string id, string version)
        {
            string lockPath = project + "/" + (local ? "packages.lock.json" : "packages.hosted.lock.json");
            Dictionary<string, Dictionary<string, object>> entries = LoadLock(lockPath);
            string key = id + "@" + version;
            Assert.True(entries.ContainsKey(key), lockPath + " is missing " + key);
            Assert.Equal("Direct", (string)entries[key]["type"]);
        }

        private static Dictionary<string, Dictionary<string, object>> LoadLock(string relativePath)
        {
            Dictionary<string, object> root = LoadJson(relativePath);
            Assert.Equal(1, Convert.ToInt32(root["version"]));
            var dependencies = (Dictionary<string, object>)root["dependencies"];
            Assert.NotEmpty(dependencies);
            var entries = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            foreach (object frameworkValue in dependencies.Values)
            {
                var packages = (Dictionary<string, object>)frameworkValue;
                Assert.NotEmpty(packages);
                foreach (KeyValuePair<string, object> package in packages)
                {
                    var entry = (Dictionary<string, object>)package.Value;
                    string type = (string)entry["type"];
                    // Project-to-project references are recorded in the same graph.
                    if (type == "Project") continue;
                    Assert.Contains(type, new[] { "Direct", "Transitive" });
                    string resolved = (string)entry["resolved"];
                    Assert.False(string.IsNullOrWhiteSpace(resolved),
                        relativePath + ": " + package.Key + " has no resolved version.");
                    if (type == "Direct")
                    {
                        Assert.False(string.IsNullOrWhiteSpace((string)entry["requested"]),
                            relativePath + ": direct " + package.Key + " has no requested range.");
                    }
                    string contentHash = (string)entry["contentHash"];
                    Assert.False(string.IsNullOrWhiteSpace(contentHash),
                        relativePath + ": " + package.Key + " has no contentHash.");
                    Assert.Equal(64, Convert.FromBase64String(contentHash).Length);
                    entries[package.Key + "@" + resolved] = entry;
                }
            }
            return entries;
        }

        private static Dictionary<string, object> LoadJson(string relativePath)
        {
            string path = Path.Combine(Root, relativePath);
            Assert.True(File.Exists(path), "Missing dependency file: " + path);
            return (Dictionary<string, object>)new JavaScriptSerializer()
                .DeserializeObject(File.ReadAllText(path));
        }

        private static string LfSha256(string path)
        {
            string normalized = File.ReadAllText(path).Replace("\r\n", "\n");
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(normalized)))
                    .Replace("-", "").ToLowerInvariant();
            }
        }

        private static void AssertX64Dll(string path)
        {
            Assert.True(File.Exists(path), "Missing native payload: " + path);
            byte[] bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length > 0x100, "Native payload is too small: " + path);
            Assert.Equal((byte)'M', bytes[0]);
            Assert.Equal((byte)'Z', bytes[1]);
            int pe = BitConverter.ToInt32(bytes, 0x3C);
            Assert.True(pe > 0 && pe + 24 < bytes.Length, "Invalid PE header: " + path);
            Assert.Equal((byte)'P', bytes[pe]);
            Assert.Equal((byte)'E', bytes[pe + 1]);
            Assert.Equal(0, bytes[pe + 2]);
            Assert.Equal(0, bytes[pe + 3]);
            Assert.Equal((ushort)0x8664, BitConverter.ToUInt16(bytes, pe + 4));
            Assert.True((BitConverter.ToUInt16(bytes, pe + 22) & 0x2000) != 0,
                "Native payload is not a DLL: " + path);
        }

        private static string Root => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", ".."));
    }
}
