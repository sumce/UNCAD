using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>在隔离临时仓库运行真实 PowerShell 报告，不调用 CAD，不依赖生产文件大小。</summary>
    public sealed class ArchitectureHealthReportTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OversizeFile_IsReportedButDoesNotFail(bool strict)
        {
            WithFixture(root =>
            {
                WriteSource(root, "Features/Fill/AtThreshold.cs", 800);
                WriteSource(root, "Features/Fill/AboveThreshold.cs", 801);
                WriteSource(root, "Features/Fill/obj/Generated.cs", 1000);
                var result = RunReport(root, strict);
                Assert.True(result.ExitCode == 0, result.Output);
                Assert.Contains("Architecture report: 0 violation(s).", result.Output);
                Assert.Contains("Source size report: 1 advisory item(s)", result.Output);
                Assert.Contains("AboveThreshold.cs (801 lines)", result.Output);
                Assert.DoesNotContain("AtThreshold.cs", result.Output);
                Assert.DoesNotContain("Generated.cs", result.Output);
            });
        }

        [Fact]
        public void StrictMode_StillFailsOnRealDependencyViolation()
        {
            WithFixture(root =>
            {
                WriteSource(root, "Features/Fill/AboveThreshold.cs", 801);
                string bad = Path.Combine(root, "src", "UNCAD", "Core", "Forbidden.cs");
                Directory.CreateDirectory(Path.GetDirectoryName(bad));
                File.WriteAllText(bad, "using Autodesk.AutoCAD.DatabaseServices;");
                var result = RunReport(root, true);
                Assert.Equal(1, result.ExitCode);
                Assert.Contains("Architecture report: 1 violation(s).", result.Output);
                Assert.Contains("Core -> using Autodesk", result.Output);
                Assert.Contains("AboveThreshold.cs (801 lines)", result.Output);
            });
        }

        private static void WriteSource(string root, string relative, int lines)
        {
            string file = Path.Combine(root, "src", "UNCAD",
                relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllLines(file, Enumerable.Repeat("// fixture", lines));
        }

        private static void WithFixture(Action<string> body)
        {
            string repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            string temp = Path.Combine(Path.GetTempPath(), "UNCAD-architecture-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(temp, "scripts"));
                File.Copy(Path.Combine(repo, "scripts", "check-architecture.ps1"),
                    Path.Combine(temp, "scripts", "check-architecture.ps1"));
                body(temp);
            }
            finally
            {
                if (Directory.Exists(temp)) Directory.Delete(temp, true);
            }
        }

        private static (int ExitCode, string Output) RunReport(string root, bool strict)
        {
            string script = Path.Combine(root, "scripts", "check-architecture.ps1");
            var start = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \""
                    + script + "\"" + (strict ? " -FailOnViolation" : ""),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (var process = Process.Start(start))
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30000))
                {
                    process.Kill();
                    process.WaitForExit();
                    throw new TimeoutException("Architecture report did not exit within 30 seconds.");
                }
                return (process.ExitCode,
                    stdout.GetAwaiter().GetResult() + "\n" + stderr.GetAwaiter().GetResult());
            }
        }
    }
}
