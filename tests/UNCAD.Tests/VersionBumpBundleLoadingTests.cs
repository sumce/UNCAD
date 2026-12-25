using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Xunit;

namespace UNCAD.Tests
{
    // The existing hosted filter includes BundleLoadingTests. No CAD API is called.
    public sealed class VersionBumpBundleLoadingTests : IDisposable
    {
        private const string Props = "src/UNCAD.Version.props";
        private const string Manifest = "bundle/UNCAD.bundle/PackageContents.xml";
        private const string Metadata = "src/UNCAD/Infra/ProductMetadata.cs";
        private const string Script = "scripts/Bump-Version.ps1";
        private const string Journal = ".uncad-version-transaction";
        private static readonly string Repo = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        private readonly string root = Path.Combine(Path.GetTempPath(), "uncad-version-" + Guid.NewGuid().ToString("N"));
        private readonly string label;
        private readonly string current;
        private readonly string sourceLabel;

        public VersionBumpBundleLoadingTests()
        {
            var version = XDocument.Load(Path.Combine(Repo, Props)).Root.Element("PropertyGroup");
            sourceLabel = version.Element("Version").Value;
            bool dev = sourceLabel.EndsWith("-dev", StringComparison.Ordinal);
            label = dev ? sourceLabel.Substring(0, sourceLabel.Length - 4) : sourceLabel;
            current = version.Element("AssemblyVersion").Value;
            foreach (string path in new[] { Props, Manifest, Metadata, Script,
                "src/UNCAD/UNCAD.csproj", "src/UNCAD.BatchPlot/UNCAD.BatchPlot.csproj",
                "README.md" })
            {
                string target = Local(path);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(Path.Combine(Repo, path), target);
            }
            string note = "docs/RELEASE-" + label + ".md";
            Directory.CreateDirectory(Path.GetDirectoryName(Local(note)));
            if (dev)
            {
                // Bump-Version operates on stable releases. Exercise all its normal
                // checks on a stable fixture, leaving the real dev checkout intact.
                foreach (string path in new[] { Props, Metadata, Manifest })
                {
                    string value = path == Manifest ? current : label;
                    File.WriteAllText(Local(path), File.ReadAllText(Local(path)).Replace(sourceLabel, value));
                }
                File.WriteAllText(Local(note), "Stable version test fixture");
            }
            else File.Copy(Path.Combine(Repo, note), Local(note));
        }

        private string Local(string path) => Path.GetFullPath(Path.Combine(root, path));
        private string FeatureLabel => (new Version(label).Major + 1) + ".0.0";
        private Dictionary<string, byte[]> Snapshot() => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(p => p, File.ReadAllBytes);
        private void AssertUnchanged(Dictionary<string, byte[]> before)
        {
            var after = Snapshot();
            Assert.Equal(before.Keys.OrderBy(p => p), after.Keys.OrderBy(p => p));
            foreach (var pair in before) Assert.Equal(pair.Value, after[pair.Key]);
        }

        private (int Exit, string Output) Run(string args)
        {
            var info = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + Local(Script) + "\" " + args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = root
            };
            using (var p = Process.Start(info))
            {
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(30000))
                {
                    p.Kill();
                    p.WaitForExit();
                    throw new TimeoutException("Version script did not exit.");
                }
                return (p.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
            }
        }

        private void Success(string args)
        {
            var r = Run(args);
            Assert.True(r.Exit == 0, r.Output);
        }

        private void Failure(string args, string expected)
        {
            var r = Run(args);
            Assert.NotEqual(0, r.Exit);
            Assert.Contains(expected, r.Output);
        }

        [Fact]
        public void SharedVersionMatchesBothBuiltAssembliesAndManifest()
        {
            string appVersion = (string)XDocument.Load(Path.Combine(Repo, Manifest)).Root.Attribute("AppVersion");
            Assert.Equal(UNCAD.Infra.ProductMetadata.VersionLabel, sourceLabel);
            Assert.Equal(label, new Version(current).ToString(3));
            Assert.Equal(sourceLabel == label ? current : sourceLabel, appVersion);
            foreach (string name in new[] { "UNCAD.dll", "UNCAD.BatchPlot.dll" })
            {
                string dll = Path.Combine(AppContext.BaseDirectory, name);
                Assert.Equal(current, AssemblyName.GetAssemblyName(dll).Version.ToString());
                Assert.Equal(current, FileVersionInfo.GetVersionInfo(dll).FileVersion);
            }
            Success("-Kind Verify");
        }

        [Fact]
        public void PatchUpdatesOnlySharedPropsAndManifest()
        {
            var before = Snapshot();
            string next = label + "." + (new Version(current).Revision + 1);
            Success("-Kind Patch");
            Success("-Kind Verify");
            Assert.Equal(next, XDocument.Load(Local(Props)).Root.Element("PropertyGroup").Element("AssemblyVersion").Value);
            Assert.Equal(next, (string)XDocument.Load(Local(Manifest)).Root.Attribute("AppVersion"));
            var after = Snapshot();
            Assert.Equal(before.Keys.OrderBy(p => p), after.Keys.OrderBy(p => p));
            foreach (var pair in before.Where(p => p.Key != Local(Props) && p.Key != Local(Manifest)))
                Assert.Equal(pair.Value, after[pair.Key]);
        }

        [Fact]
        public void FeatureChangesLabelAndCreatesUnverifiedNote()
        {
            string next = FeatureLabel;
            var before = Snapshot();
            Success("-Kind Feature -Label " + next);
            Success("-Kind Verify");
            Assert.Equal(next + ".0", (string)XDocument.Load(Local(Manifest)).Root.Attribute("AppVersion"));
            Assert.Contains("VersionLabel = \"" + next + "\"", File.ReadAllText(Local(Metadata)));
            string note = File.ReadAllText(Local("docs/RELEASE-" + next + ".md"));
            Assert.Contains("NOT VERIFIED", note);
            Assert.DoesNotContain("全部通过", note);
            foreach (var pair in before.Where(p => p.Key != Local(Props) && p.Key != Local(Manifest) && p.Key != Local(Metadata)))
                Assert.Equal(pair.Value, File.ReadAllBytes(pair.Key));
        }

        [Fact]
        public void WhatIfAndVerifyLeaveEveryByteUnchanged()
        {
            var before = Snapshot();
            Success("-Kind Verify");
            Success("-Kind Patch -WhatIf");
            Success("-Kind Feature -Label " + FeatureLabel + " -WhatIf");
            AssertUnchanged(before);
        }

        [Theory]
        [InlineData("0.0.0")]
        [InlineData("3.09.0")]
        [InlineData("99999.0.0")]
        [InlineData("3.9")]
        public void InvalidOrNonIncreasingFeatureLeavesEveryByteUnchanged(string invalid)
        {
            var before = Snapshot();
            var result = Run("-Kind Feature -Label " + invalid);
            Assert.NotEqual(0, result.Exit);
            AssertUnchanged(before);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MissingOrDuplicateFieldFailsBeforeAnyWrite(bool duplicate)
        {
            string text = File.ReadAllText(Local(Manifest));
            string field = "AppVersion=\"" + current + "\"";
            File.WriteAllText(Local(Manifest), text.Replace(field, duplicate ? field + " " + field : ""));
            var before = Snapshot();
            Failure("-Kind Patch", "Expected exactly one match");
            AssertUnchanged(before);
        }

        [Fact]
        public void ExistingFeatureNoteIsNotOverwritten()
        {
            File.WriteAllText(Local("docs/RELEASE-" + FeatureLabel + ".md"), "Existing notes");
            var before = Snapshot();
            Failure("-Kind Feature -Label " + FeatureLabel, "Release note already exists");
            AssertUnchanged(before);
        }

        [Fact]
        public void LaterFileLockedRollsBackEarlierReplacement()
        {
            var before = Snapshot();
            using (var locked = new FileStream(Local(Manifest), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var result = Run("-Kind Patch");
                Assert.NotEqual(0, result.Exit);
                Assert.Contains("Version:", result.Output); // Reached the staged write plan.
                AssertUnchanged(before);
            }
            Success("-Kind Verify");
        }

        [Fact]
        public void ConcurrentOperationIsRejected()
        {
            var before = Snapshot();
            string key;
            using (var sha = SHA256.Create())
                key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(root.ToUpperInvariant()))).Replace("-", "");
            using (var mutex = new Mutex(false, "UNCAD-Version-" + key))
            {
                Assert.True(mutex.WaitOne(0));
                try { Failure("-Kind Patch", "Another version operation"); }
                finally { mutex.ReleaseMutex(); }
            }
            AssertUnchanged(before);
        }

        [Fact]
        public void InterruptedTransactionBlocksVerifyAndPreservesRecovery()
        {
            Directory.CreateDirectory(Local(Journal));
            File.WriteAllText(Local(Journal + "/0.original"), "recovery data");
            var before = Snapshot();
            Failure("-Kind Verify", "Interrupted transaction");
            Failure("-Kind Patch", "Interrupted transaction");
            AssertUnchanged(before);
        }

        public void Dispose() => Directory.Delete(root, true);
    }
}
