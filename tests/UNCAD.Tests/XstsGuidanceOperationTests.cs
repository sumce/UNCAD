using System;
using System.IO;
using System.Linq;
using UNCAD.Core.Stat;
using UNCAD.Features.Stat;
using UNCAD.Infra;
using Xunit;
using static UNCAD.Tests.XstsGuidanceData;

namespace UNCAD.Tests
{
    [Collection("OperationLogDirectory")]
    public sealed class XstsGuidanceOperationTests : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(),
            "uncad-xsts-" + Guid.NewGuid().ToString("N"));

        public XstsGuidanceOperationTests()
        {
            Directory.CreateDirectory(_directory);
            OperationLog.SetDirectoryForTests(_directory);
            OperationLog.SetRetentionMonthsForTests(6);
        }

        public void Dispose()
        {
            OperationLog.ResetDirectoryForTests();
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        }

        private static XstsReport MixedReport()
            => XstsReportBuilder.Build(new[]
                {
                    Row("设备", "DP-A", "A1"), Row("设备", "DP-B", "A2"),
                    Row("设备", "DP-B", "A3"), Row("主电源", "", "A4"),
                    Row("控制", "", "A5"), Row("临时", "DP-X", "A6")
                },
                new[]
                {
                    Row("设备", "DP-A"), Row("设备", "DP-B"),
                    Row("主电源", "DP-01"), Row("主电源", "DP-02"), Row("控制", "DP-C")
                });

        [Theory]
        [InlineData(true, "CANCELLED", "已取消")]
        [InlineData(false, "FAILED", "未找到有效图框")]
        public void NoSelectionAndInvalidFrames_HaveDistinctFinalStates(bool cancelled,
            string status, string reason)
        {
            using (var operation = OperationLog.Begin("XSTS"))
            {
                Assert.Contains(reason, XstsFeature.StopWithoutFrames(operation, cancelled));
                operation.Complete(); // 模拟普通返回后的命令基类兜底。
            }
            var entry = Assert.Single(OperationLog.ReadRecent());
            Assert.Equal(status, entry.Result);
            Assert.Contains(reason, entry.Detail);
            Assert.Empty(entry.OutputPaths);
        }

        [Fact]
        public void Export_UsesVerifiedPairsWithoutCountingExtrasDuplicatesOrPendingAsConfirmed()
        {
            string target = Path.Combine(_directory, "report.xlsx");
            string summary;
            using (var operation = OperationLog.Begin("XSTS"))
            {
                Assert.True(XstsFeature.TryExportReport(MixedReport(), operation,
                    () => target, out string path, out summary));
                Assert.Equal(target, path);
                Assert.True(new FileInfo(path).Length > 0);
            }
            var entry = Assert.Single(OperationLog.ReadRecent());
            Assert.Equal("SUCCESS", entry.Result);
            Assert.Equal(summary, entry.Detail);
            Assert.Equal("Excel: " + target, Assert.Single(entry.OutputPaths));
            Assert.Equal(1, entry.MachineCount);
            Assert.Equal(3, entry.CircuitCount);
            Assert.Equal("A4", Assert.Single(entry.PendingFrameHandles));
            Assert.Contains("已选回路 4 / 应有 5", summary);
            Assert.Contains("已确认回路 3", summary);
            Assert.Contains("缺少 1，多出 1", summary);
            Assert.Contains("待确认 1 框", summary);
            Assert.Contains("图框 A4", summary);
            Assert.Contains("重复图框 1 个待核对", summary);
            Assert.DoesNotContain("有效已选", summary);
        }

        [Theory]
        [InlineData(true, "无法准备输出目录或文件")]
        [InlineData(false, "报告写入失败")]
        public void ExportFailure_KeepsCountsAndNeverClaimsTheOldFile(bool preflight, string reason)
        {
            string target = Path.Combine(_directory, "old.xlsx");
            File.WriteAllText(target, "原文件");
            using (File.Open(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var operation = OperationLog.Begin("XSTS"))
            {
                Assert.False(XstsFeature.TryExportReport(MixedReport(), operation,
                    () => preflight ? throw new IOException("文件已占用") : target,
                    out string path, out string message));
                Assert.Empty(path);
                Assert.Contains(reason, message);
                operation.Complete();
            }
            var entry = Assert.Single(OperationLog.ReadRecent());
            Assert.Equal("FAILED", entry.Result);
            Assert.Contains(reason, entry.Detail);
            Assert.Empty(entry.OutputPaths);
            Assert.Equal(3, entry.CircuitCount);
            Assert.Equal("A4", Assert.Single(entry.PendingFrameHandles));
            Assert.Equal("原文件", File.ReadAllText(target));
        }

        [Fact]
        public void TimestampCollision_PreservesEvenAnUnlockedExternalFile()
        {
            string target = Path.Combine(_directory, "external.xlsx");
            File.WriteAllText(target, "并发写入");
            using (var operation = OperationLog.Begin("XSTS"))
            {
                Assert.False(XstsFeature.TryExportReport(MixedReport(), operation,
                    () => target, out string path, out _));
                Assert.Empty(path);
            }
            var entry = Assert.Single(OperationLog.ReadRecent());
            Assert.Equal("FAILED", entry.Result);
            Assert.Empty(entry.OutputPaths);
            Assert.Equal("并发写入", File.ReadAllText(target));
            Assert.Empty(Directory.GetFiles(_directory, "*.tmp-*"));
        }

        [Fact]
        public void RepeatedWorkbookIdentity_ReportsRowsButCountsOneConfirmedCircuit()
        {
            var report = XstsReportBuilder.Build(
                new[] { Row("设备", "DP-A", "C1"), Row("设备", "DP-A", "C2") },
                new[] { Row("设备", "DP-A"), Row("设备", "DP-A") });
            using (var operation = OperationLog.Begin("XSTS"))
            {
                Assert.True(XstsFeature.TryExportReport(report, operation,
                    () => Path.Combine(_directory, "same-key.xlsx"), out _, out string summary));
                Assert.Contains("已选回路 2 / 应有 2", summary);
                Assert.Contains("已确认回路 1", summary);
            }
            Assert.Equal(1, Assert.Single(OperationLog.ReadRecent()).CircuitCount);
        }

        [Fact]
        public void NoBaseline_NamesTheUncertainSameNameFrameAndDoesNotClaimCoverage()
        {
            var report = XstsReportBuilder.Build(
                new[] { Row("电源", "", "B1"), Row("电源", "", "B2") }, null,
                XstsExpectedDataStatus.ReadFailed, "快照读取失败");
            using (var operation = OperationLog.Begin("XSTS"))
            {
                Assert.True(XstsFeature.TryExportReport(report, operation,
                    () => Path.Combine(_directory, "no-baseline.xlsx"), out _, out string summary));
                Assert.Contains("应有 无法判断", summary);
                Assert.Contains("快照读取失败", summary);
                Assert.DoesNotContain("覆盖完整", summary);
            }
            var entry = Assert.Single(OperationLog.ReadRecent());
            Assert.Equal(1, entry.MachineCount);
            Assert.Equal(0, entry.CircuitCount);
            Assert.Equal("B2", Assert.Single(entry.PendingFrameHandles));
            Assert.Equal(report.UnresolvedCircuitCount, entry.PendingFrameCount);
        }
    }
}
