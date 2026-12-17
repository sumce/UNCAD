using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UNCAD.Features.Fill;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("OperationLogDirectory")] // Both fixtures replace the process-wide history directory.
    public sealed class OperationLogTests : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(),
            "uncad-history-tests", Guid.NewGuid().ToString("N"));

        public OperationLogTests()
        {
            OperationLog.ResetDirectoryForTests();
            OperationLog.SetDirectoryForTests(_directory);
            OperationLog.SetRetentionMonthsForTests(6);
        }

        public void Dispose()
        {
            OperationLog.ResetDirectoryForTests();
            try { Directory.Delete(_directory, true); } catch { }
        }

        private string CurrentFile => Path.Combine(_directory,
            OperationLog.FileNameFor(DateTime.Now));

        [Fact]
        public void Complete_WritesOneJsonLineWithFixedFields()
        {
            using (OperationLogScope scope = OperationLog.Begin("U1F", "生成清单"))
            {
                scope.Machine("M-01", "回路1");
                scope.Machine("M-01", "回路2");
                scope.Machine("M-02", "回路1");
                scope.Machine("M-01", "回路1");
                scope.Output("BOQ", @"C:\out\[BOQ]M-01.xlsx");
                scope.Output("BOQ", @"C:\out\[BOQ]M-01.xlsx");
                scope.Complete("写入 3 行");
            }

            Assert.True(File.Exists(CurrentFile));
            Assert.Single(File.ReadAllLines(CurrentFile));
            OperationLogEntry entry = Assert.Single(OperationLog.ReadRecent(10));
            Assert.Equal("U1F", entry.Command);
            Assert.Equal("生成清单", entry.Summary);
            Assert.Equal("SUCCESS", entry.Result);
            Assert.Equal("写入 3 行", entry.Detail);
            Assert.Equal(3, entry.MachineCount);
            Assert.Single(entry.OutputPaths);
            Assert.StartsWith("BOQ: ", entry.OutputPaths[0]);
            Assert.True(entry.DurationMs >= 0);
            Assert.True(entry.ThreadId > 0);
            Assert.True((DateTimeOffset.Now - entry.Timestamp).Duration()
                < TimeSpan.FromMinutes(1));
        }

        [Fact]
        public void RepeatedFillCommand_CancelsOnlyTheNewOperationBeforeCommandBaseCompletesIt()
        {
            using (var pending = OperationLog.Begin("U1F"))
            {
                FillReviewSession.CancelDuplicateCommand(pending, pending);
                Assert.Empty(OperationLog.ReadRecent(10));
                using (var incoming = OperationLog.Begin("U1U"))
                {
                    FillReviewSession.CancelDuplicateCommand(incoming, pending);
                    incoming.Complete(); // CommandBase 在 Execute 返回后补记成功。
                }
                var duplicate = Assert.Single(OperationLog.ReadRecent(10));
                Assert.Equal("U1U", duplicate.Command);
                Assert.Equal("CANCELLED", duplicate.Result);
                Assert.Contains("未提交", duplicate.Detail);

                pending.Complete("核对提交完成");
                var entries = OperationLog.ReadRecent(10);
                Assert.Equal(2, entries.Count);
                Assert.Contains(entries, item => item.Command == "U1F" && item.Result == "SUCCESS");
            }
        }

        [Fact]
        public void DisposeWithoutTerminalCall_StillRecordsOneEntry()
        {
            using (OperationLog.Begin("U1L", "画线")) { }

            OperationLogEntry entry = Assert.Single(OperationLog.ReadRecent(10));
            Assert.Equal("U1L", entry.Command);
            Assert.Equal("SUCCESS", entry.Result);
            Assert.Single(File.ReadAllLines(CurrentFile));
        }

        [Fact]
        public void Fail_RecordsFailureDetailAndExceptionMessage()
        {
            using (OperationLogScope scope = OperationLog.Begin("U1U", "更新清单"))
            {
                scope.Fail("写入 CAD 表格失败",
                    new InvalidOperationException("目标表格已损坏"));
                scope.Complete("重复调用不应覆盖失败");
            }

            OperationLogEntry entry = Assert.Single(OperationLog.ReadRecent(10));
            Assert.Equal("FAILED", entry.Result);
            Assert.Contains("写入 CAD 表格失败", entry.Detail);
            Assert.Contains("InvalidOperationException: 目标表格已损坏", entry.Detail);
        }

        [Fact]
        public void Cancel_RecordsCancelledResultAndDetail()
        {
            using (OperationLogScope scope = OperationLog.Begin("U1L", "画线"))
                scope.Cancel("用户取消（ESC）");

            OperationLogEntry entry = Assert.Single(OperationLog.ReadRecent(10));
            Assert.Equal("CANCELLED", entry.Result);
            Assert.Contains("用户取消", entry.Detail);
        }

        [Fact]
        public void ReadRecent_ReturnsNewestFirstAndHonorsMax()
        {
            foreach (string command in new[] { "U1L", "U1Q1", "U1C" })
                using (OperationLogScope scope = OperationLog.Begin(command))
                    scope.Complete();

            IReadOnlyList<OperationLogEntry> two = OperationLog.ReadRecent(2);
            Assert.Equal(2, two.Count);
            Assert.Equal("U1C", two[0].Command);
            Assert.Equal("U1Q1", two[1].Command);
            Assert.Equal(3, OperationLog.ReadRecent(200).Count);
        }

        [Fact]
        public void ConcurrentWrites_ProduceOneValidJsonLineEach()
        {
            const int count = 40;
            Parallel.For(0, count, index =>
            {
                using (OperationLogScope scope = OperationLog.Begin("U1F", "并发" + index))
                {
                    scope.Machine("M-" + index, "C1");
                    scope.Complete();
                }
            });

            string[] lines = File.ReadAllLines(CurrentFile);
            Assert.Equal(count, lines.Length);
            Assert.Equal(count, OperationLog.ReadRecent(1000).Count);
            Assert.All(lines, line => Assert.StartsWith("{", line));
        }

        [Fact]
        public void PurgeOldHistory_RemovesOnlyFilesOlderThanRetentionMonths()
        {
            Directory.CreateDirectory(_directory);
            string old = Path.Combine(_directory, "operations-202001.jsonl");
            string justOutside = Path.Combine(_directory, "operations-202605.jsonl");
            string inside = Path.Combine(_directory, "operations-202607.jsonl");
            string current = Path.Combine(_directory, OperationLog.FileNameFor(
                new DateTime(2026, 11, 1)));
            string unrelated = Path.Combine(_directory, "operations-bad.jsonl");
            foreach (string file in new[] { old, justOutside, inside, current, unrelated })
                File.WriteAllText(file, "{}");

            int removed = OperationLog.PurgeOldHistory(new DateTime(2026, 11, 15));

            Assert.Equal(2, removed);
            Assert.False(File.Exists(old));
            Assert.False(File.Exists(justOutside));
            Assert.True(File.Exists(inside));
            Assert.True(File.Exists(current));
            Assert.True(File.Exists(unrelated));
        }

        [Fact]
        public void ReadRecent_SkipsCorruptedLines()
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(CurrentFile,
                "not-json" + Environment.NewLine
                + "{\"command\":\"U1R\",\"summary\":\"\",\"result\":\"SUCCESS\","
                + "\"detail\":\"\",\"machineCount\":0,\"outputPaths\":[],"
                + "\"durationMs\":1,\"threadId\":1,"
                + "\"timestamp\":\"2026-11-01T10:00:00.0000000+08:00\"}"
                + Environment.NewLine);

            OperationLogEntry entry = Assert.Single(OperationLog.ReadRecent(10));
            Assert.Equal("U1R", entry.Command);
        }

        [Fact]
        public void WriteFailure_DoesNotThrowOrBreakTheCommand()
        {
            string blocked = Path.Combine(_directory, "blocked");
            Directory.CreateDirectory(_directory);
            File.WriteAllText(blocked, "not a directory");
            OperationLog.SetDirectoryForTests(blocked);

            using (OperationLogScope scope = OperationLog.Begin("U1F", "写失败"))
                scope.Complete();

            Assert.Empty(OperationLog.ReadRecent(10));
        }

        // ---------- UX-005：任务 ID / 阶段 / 事务结果 / 脱敏诊断 ----------

        [Fact]
        public void OperationId_IsUniqueAndRoundTripsThroughJsonl()
        {
            using (OperationLog.Begin("U1F"))
                using (OperationLog.Begin("U1U")) { }
            IReadOnlyList<OperationLogEntry> entries = OperationLog.ReadRecent(10);
            Assert.Equal(2, entries.Count);
            Assert.False(string.IsNullOrWhiteSpace(entries[0].OperationId));
            Assert.False(string.IsNullOrWhiteSpace(entries[1].OperationId));
            Assert.NotEqual(entries[0].OperationId, entries[1].OperationId);
            Assert.True(entries[0].OperationId.Length >= 16);
        }

        [Fact]
        public void Stages_RecordOrderDurationAndOverallOutcome()
        {
            using (OperationLogScope scope = OperationLog.Begin("U1U", "更新清单"))
            {
                using (scope.BeginStage("预检"))
                    System.Threading.Thread.Sleep(20);
                using (scope.BeginStage("写入图纸"))
                {
                    // 模拟异常退出时仍未闭合的阶段：收尾必须按整体失败闭合，不能永远“进行中”。
                }
                scope.Transaction(OperationTransactionResult.Committed);
                scope.Complete("写入 2 个图框");
            }

            OperationLogEntry entry = Assert.Single(OperationLog.ReadRecent(10));
            Assert.Equal(OperationTransactionResult.Committed, entry.TransactionResult);
            Assert.Equal(new[] { "命令执行", "预检", "写入图纸" },
                entry.Stages.Select(stage => stage.Name).ToArray());
            Assert.All(entry.Stages, stage => Assert.Equal(
                OperationStageResult.Success, stage.Result));
            Assert.True(entry.Stages[1].DurationMs >= 10,
                "预检阶段应记录真实耗时，实际=" + entry.Stages[1].DurationMs);
            Assert.True(entry.Stages[0].DurationMs >= entry.Stages[1].DurationMs);
        }

        [Fact]
        public void OpenStage_IsClosedWithCancelledOrFailedOutcome()
        {
            using (OperationLogScope scope = OperationLog.Begin("XLAYOUT", "排版"))
            {
                scope.BeginStage("写入图纸");
                scope.Cancel("用户取消（ESC）");
            }
            OperationLogEntry cancelled = Assert.Single(OperationLog.ReadRecent(10));
            Assert.Equal("CANCELLED", cancelled.Result);
            OperationStageRecord open = cancelled.Stages.Last();
            Assert.Equal("写入图纸", open.Name);
            Assert.Equal(OperationStageResult.Cancelled, open.Result);

            using (OperationLogScope scope = OperationLog.Begin("U1F", "生成清单"))
            {
                scope.BeginStage("写入");
                scope.Fail("写入失败", new InvalidOperationException("boom"));
            }
            OperationLogEntry failed = OperationLog.ReadRecent(10)[0];
            Assert.Equal(OperationStageResult.Failed, failed.Stages.Last().Result);
            Assert.Equal(OperationStageResult.Failed, failed.Stages[0].Result);
        }

        [Fact]
        public void LegacyJsonLineWithoutNewFields_StillParses()
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(CurrentFile,
                "{\"command\":\"U1R\",\"summary\":\"旧记录\",\"result\":\"SUCCESS\","
                + "\"detail\":\"\",\"machineCount\":0,\"outputPaths\":[],"
                + "\"durationMs\":1,\"threadId\":1,"
                + "\"timestamp\":\"2026-11-01T10:00:00.0000000+08:00\"}"
                + Environment.NewLine);

            OperationLogEntry entry = Assert.Single(OperationLog.ReadRecent(10));
            Assert.Equal("U1R", entry.Command);
            Assert.Equal("", entry.OperationId);
            Assert.Equal("", entry.TransactionResult);
            Assert.Empty(entry.Stages);
        }

        [Fact]
        public void DiagnosticExport_RedactsPathsAccountAndBusinessOutputs()
        {
            const string account = "alice@example.test";
            string outputFile = @"C:\out\UNCAD输出\M-2F-01\[BOQ]M-2F-01.xlsx";
            using (OperationLogScope scope = OperationLog.Begin("U1U", "更新清单"))
            {
                scope.Machine("M-2F-01", "AC Rack 2-1");
                scope.Output("BOQ", outputFile);
                scope.Transaction(OperationTransactionResult.RolledBack);
                using (scope.BeginStage("写入图纸"))
                    scope.Fail("写入失败：输出目录 " + Path.GetDirectoryName(outputFile)
                        + " 被占用；账号 " + account + " 无权写入");
            }

            OperationLogEntry entry = Assert.Single(OperationLog.ReadRecent(10));
            string report = OperationDiagnosticExport.Build(new[] { entry },
                new DateTimeOffset(2026, 12, 15, 9, 30, 0, TimeSpan.FromHours(8)),
                account, "当前筛选：全部；显示 1 / 共 1 条");

            Assert.Contains(OperationDiagnosticExport.RedactionNotice, report);
            Assert.Contains("记录数: 1", report);
            Assert.Contains("范围: 当前筛选：全部；显示 1 / 共 1 条", report);
            Assert.Contains(entry.OperationId, report);
            Assert.Contains("事务: 已回滚", report);
            Assert.Contains("写入图纸", report);
            Assert.Contains("<账号>", report);
            Assert.Contains("<路径>", report);
            Assert.Contains("BOQ: <输出文件已脱敏>", report);
            // 账号、原始路径、机台/回路与业务文件名都不得出现在诊断文本里。
            Assert.DoesNotContain(account, report);
            Assert.DoesNotContain(@"C:\out", report);
            Assert.DoesNotContain("UNCAD输出", report);
            Assert.DoesNotContain("M-2F-01", report);
            Assert.DoesNotContain("[BOQ]", report);
        }

        [Fact]
        public void DiagnosticExport_SanitizesUncEmailAndOutputWithoutKind()
        {
            string text = OperationDiagnosticExport.Sanitize(
                @"共享 \\fileserver\proj\图纸\a.xlsx 与 bob@corp.test 以及 C:\Users\demo\秘密.txt");
            Assert.DoesNotContain("fileserver", text);
            Assert.DoesNotContain("bob@corp.test", text);
            Assert.DoesNotContain(@"C:\Users", text);
            Assert.Contains("<路径>", text);
            Assert.Contains("<邮箱>", text);
            Assert.Equal("<输出文件已脱敏>",
                OperationDiagnosticExport.SanitizeOutput(@"\\server\share\M-01.pdf"));
            Assert.Equal("<输出文件已脱敏>",
                OperationDiagnosticExport.SanitizeOutput(@"C:\out\M-01\file.pdf"));
            Assert.Equal("PDF: <输出文件已脱敏>",
                OperationDiagnosticExport.SanitizeOutput(@"PDF: C:\out\M-01\file.pdf"));
        }

        [Fact]
        public void DiagnosticExport_LegacyEntryStillExportsAndWritesUtf8()
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(CurrentFile,
                "{\"command\":\"U1R\",\"summary\":\"旧记录\",\"result\":\"FAILED\","
                + "\"detail\":\"输出 C:\\\\old\\\\secret.xlsx 失败\","
                + "\"machineCount\":0,\"outputPaths\":[\"BOQ: C:\\\\old\\\\[BOQ]M-01.xlsx\"],"
                + "\"durationMs\":9,\"threadId\":1,"
                + "\"timestamp\":\"2026-11-01T10:00:00.0000000+08:00\"}"
                + Environment.NewLine);
            IReadOnlyList<OperationLogEntry> entries = OperationLog.ReadRecent(10);
            string report = OperationDiagnosticExport.Build(entries,
                new DateTimeOffset(2026, 12, 15, 9, 30, 0, TimeSpan.FromHours(8)));
            Assert.Contains("（旧记录无操作ID）", report);
            Assert.Contains("（旧记录无阶段）", report);
            Assert.Contains("事务: 未上报", report);
            Assert.Contains("BOQ: <输出文件已脱敏>", report);
            Assert.DoesNotContain("secret", report);
            Assert.DoesNotContain("M-01", report);

            string exportPath = Path.Combine(_directory, "diag", "report.txt");
            OperationDiagnosticExport.WriteToFile(exportPath, entries,
                new DateTimeOffset(2026, 12, 15, 9, 30, 0, TimeSpan.FromHours(8)));
            byte[] bytes = File.ReadAllBytes(exportPath);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB
                && bytes[2] == 0xBF, "导出应为无 BOM UTF-8");
            string saved = File.ReadAllText(exportPath);
            Assert.Contains("UNCAD 操作诊断导出", saved);
            Assert.DoesNotContain("secret", saved);
        }
    }
}
