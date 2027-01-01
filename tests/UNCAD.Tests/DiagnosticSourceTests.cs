using System;
using System.IO;
using System.Linq;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Features.Shared;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("OperationLogDirectory")]
    public sealed class DiagnosticSourceTests
    {
        private const string Boundary = "；提交边界=CAD 图纸未修改，Excel 已写入（图框 1 个，清单 1 项）";

        [Theory]
        [InlineData(@"C:\目录\台账.xlsx Hidden.xlsx")]
        [InlineData(@"\\lab\test\标注.xlsx Hidden.xlsx")]
        [InlineData("https://example.invalid/book.xlsx?name=甲；回路123Hidden")]
        [InlineData("https://example.invalid/book.xlsx?name=甲；机台 M-01，图框 AA；Hidden")]
        [InlineData("https://example.invalid/a?name=甲；回路 23 Hidden#p")]
        [InlineData("relative/Hidden.xlsx")]
        public void CoverageDetail_OmitsKnownSourceAndPreservesTheActualResult(string source)
        {
            var report = CircuitCoverageGuard.LoadSource(source, true, _ => false,
                _ => throw new Exception(), out _, true);
            Assert.Equal(source, report.Source);
            Assert.Contains("尚未刷新", report.LogDetail);
            Assert.DoesNotContain("Hidden", report.LogDetail);
            var failed = CircuitCoverageReport.ReadFailure(source, "读取出错 " + source);
            Assert.DoesNotContain("Hidden", failed.LogDetail);
            Assert.Contains("读取出错", failed.LogDetail);
            string legacy = "整机回路校验=未校验（无快照：机台数据尚未刷新到 SQLite（源: " + source + "）。）";
            foreach (string raw in new[] { legacy, report.LogDetail })
            {
                string logged = DiagnosticRedaction.ForLog(raw + Boundary);
                foreach (string text in new[] { logged, OperationDiagnosticExport.Sanitize(raw + Boundary),
                    OperationDiagnosticExport.Sanitize(logged) })
                {
                    Assert.DoesNotContain("Hidden", text);
                    Assert.Contains("无快照", text);
                    Assert.EndsWith(Boundary, text);
                }
            }
        }

        [Theory]
        [InlineData(@"C:\台账.xlsx Hidden.xlsx")]
        [InlineData(@"\\lab\目录\台账.xlsx Hidden")]
        [InlineData(@"D:\台账.xlsx 机台 Hidden.xlsx")]
        [InlineData("https://example.invalid/a?q=A；回路123Hidden")]
        [InlineData("?name=甲；回路 123Hidden")]
        [InlineData("https://example.invalid/a?q=甲；机台 Hidden.xlsx")]
        public void LogAndExport_DoNotSplitASourceAtAnExtensionOrPseudoField(string source)
        {
            string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            OperationLog.SetDirectoryForTests(dir);
            try
            {
                const string context = "；机台 M-03，图框 C11；共 12 个有效回路";
                string detail = "读取 " + source + context;
                var ex = new InvalidOperationException("未写入 " + source);
                new FileLogger(dir, () => "INFO", () => 30).Error(detail, ex);
                using (var op = OperationLog.Begin("U1S", "检查"))
                {
                    op.Output("BOQ", @"C:\out\Hidden.xlsx");
                    op.Fail(detail, ex);
                }
                var item = Assert.Single(OperationLog.ReadRecent());
                Assert.Contains(@"C:\out\Hidden.xlsx", item.OutputPaths.Single());
                foreach (string text in new[] { item.Detail, File.ReadAllText(Directory.GetFiles(dir, "*.log").Single()),
                    OperationDiagnosticExport.Build(new[] { item }, DateTimeOffset.Now) })
                {
                    Assert.DoesNotContain("Hidden", text);
                    Assert.Contains(context, text);
                    Assert.Contains("InvalidOperationException", text);
                    Assert.Contains("未写入", text);
                }
                Assert.Equal("读取 " + context, DiagnosticRedaction.ForLog("读取 " + context));
            }
            finally
            {
                OperationLog.ResetDirectoryForTests();
                Directory.Delete(dir, true);
            }
        }

        [Theory]
        [InlineData(true, "已更新")]
        [InlineData(false, "使用旧快照")]
        public void Refresh_OnlyDisplaysTheSourceLabelLocally(bool updated, string state)
        {
            const string name = "台账.xlsx Hidden.xlsx";
            string source = Path.Combine(Path.GetTempPath(), name);
            var result = new MachineRefreshOutcome(source, new MachineWorkbookSourceResult
            {
                Updated = updated, Snapshot = new MachineWorkbookSnapshotInfo { RowCount = 23 },
                Warning = updated ? null : "无法读取 " + source
            });
            Assert.Contains(name, result.Summary);
            var old = new OperationLogEntry { Command = "U1DATA", Detail = name + " · " + state + " · 23 个有效回路" };
            foreach (string text in new[] { result.LogSummary, OperationDiagnosticExport.Build(new[] { old }, DateTimeOffset.Now) })
            {
                Assert.DoesNotContain("Hidden", text);
                Assert.Contains(state, text);
                Assert.Contains("23 个有效回路", text);
            }
        }

        [Theory]
        [InlineData("<路径> Hidden.xlsx")]
        [InlineData("<网址>；回路123Hidden")]
        public void Export_RechecksPartiallyMaskedLegacySources(string partial)
        {
            var old = new OperationLogEntry
            {
                Detail = "整机回路校验=未校验（无快照：机台数据尚未刷新到 SQLite（源: "
                    + partial + "）。）" + Boundary
            };
            string text = OperationDiagnosticExport.Build(new[] { old }, DateTimeOffset.Now);
            Assert.DoesNotContain("Hidden", text);
            Assert.Contains(Boundary, text);
            Assert.Contains("Hidden", old.Detail);
        }
    }
}
