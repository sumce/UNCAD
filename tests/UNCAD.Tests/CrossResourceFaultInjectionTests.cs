using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Submission;
using UNCAD.Core.Text;
using UNCAD.Features.Submit;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// #34：CAD 事务 + BOQ 文件跨资源边界的故障注入矩阵（真实临时文件 + 现有接缝）。
    /// 覆盖：CAD 提交失败、BOQ 替换失败、第二机台写入失败、Excel 占用、外部修改、
    /// 共享目录不可用、异常退出残留、CAD Undo 后重跑对账；验证不误报成功、外部
    /// 修订不被自动覆盖、未知临时文件不被删除、无法安全恢复时保留备份并给出人工路径。
    /// </summary>
    [Collection("OperationLogDirectory")]
    public sealed class CrossResourceFaultInjectionTests : IDisposable
    {
        private const string M1 = "M01";
        private const string M2 = "M02";
        private readonly string _root;
        private readonly string _template;

        public CrossResourceFaultInjectionTests()
        {
            _root = Path.Combine(Path.GetTempPath(),
                "uncad_fault_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _template = Path.Combine(_root, "template.xlsx");
            CreateWorkbook(_template, 0d);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
            catch { }
        }

        [Fact]
        public void BatchTargets_CountMachinesOnceAcrossFramesAndIdSpellings()
        {
            var targets = BoqWorkbookWriter.ComposeTargetPaths(_root,
                new[] { M1, "m 01", M1, M2 });
            Assert.Equal(new[] { BoqWorkbookWriter.ComposeTargetPath(_root, M1),
                BoqWorkbookWriter.ComposeTargetPath(_root, M2) }, targets);
        }

        // ---------------- 1. CAD 提交失败：BOQ 批次完全未动 ----------------

        [Fact]
        public void CadCommitFailure_BoqBatchIsUntouched_AndOutcomeIsNotSuccess()
        {
            string m1 = Target(M1, 7d);
            string m2 = Target(M2, 8d);
            IReadOnlyList<string> targets = AutomaticSubmissionService.TargetPaths(
                _root, new[] { M1, M2 });

            // CAD 写事务抛异常 → 未提交；本批 BOQ 从未 BeginWrite，只做快照/回滚。
            using (var batch = new FileBatchRollback(targets))
                batch.Rollback();

            Assert.Equal(7d, ReadQuantity(m1));
            Assert.Equal(8d, ReadQuantity(m2));
            Assert.Empty(Directory.GetFiles(_root, "*.uncad-batch-*.bak", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(_root, "*.tmp", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(_root, "*.uncad.lock", SearchOption.AllDirectories));

            CadBoqOutcome outcome = CadBoqOutcome.CadNotCommittedBoqUntouched;
            Assert.Equal("FAILED", CrossResourceOutcomeText.OperationResult(outcome));
            Assert.False(CrossResourceOutcomeText.ReportsSuccess(outcome));
            string detail = CrossResourceOutcomeText.Detail(outcome,
                "整机回路校验=已通过", targets);
            Assert.Contains("CAD 未提交", detail);
            Assert.Contains("受影响文件=", detail);
            Assert.Contains("下一步=", detail);
        }

        // ---------------- 2. 第二台机台写入失败：第一台已写入的被回滚 ----------------

        [Fact]
        public void SecondMachineExternalChange_IsNotOverwritten_AndFirstMachineIsRolledBack()
        {
            string m1 = Target(M1, 7d);
            string m2 = Target(M2, 8d);
            IReadOnlyList<string> targets = AutomaticSubmissionService.TargetPaths(
                _root, new[] { M1, M2 });

            using (var batch = new FileBatchRollback(targets))
            {
                // 批次快照之后，用户用 Excel 改了第二台机台的清单（外部修订）。
                CreateWorkbook(m2, 99d);
                IOException error = Assert.ThrowsAny<IOException>(() =>
                    AutomaticSubmissionService.WriteMachineGroups(_root, Groups(
                            Record(M1, "12"), Record(M2, "22")),
                        _template, false, batch, null));
                Assert.Contains("外部修改", error.Message);

                // 第一台已写入新值，回滚必须恢复旧值；第二台外部修订不得被覆盖。
                batch.Rollback();
            }

            Assert.Equal(7d, ReadQuantity(m1));
            Assert.Equal(99d, ReadQuantity(m2));
            AssertNoLockOrTempResidue();
        }

        // ---------------- 3. Excel 占用第二台目标：不覆盖、回滚第一台 ----------------

        [Fact]
        public void LockedSecondMachineWorkbook_RollsBackFirstMachine_WithActionableError()
        {
            string m1 = Target(M1, 7d);
            string m2 = Target(M2, 8d);
            IReadOnlyList<string> targets = AutomaticSubmissionService.TargetPaths(
                _root, new[] { M1, M2 });

            using (var batch = new FileBatchRollback(targets))
            {
                using (new FileStream(m2, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    IOException error = Assert.ThrowsAny<IOException>(() =>
                        AutomaticSubmissionService.WriteMachineGroups(_root, Groups(
                                Record(M1, "12"), Record(M2, "22")),
                            _template, false, batch, null));
                    Assert.Contains("占用", error.Message);
                    Assert.Contains(m2, error.Message);
                    batch.Rollback();
                }
            }

            Assert.Equal(7d, ReadQuantity(m1));
            Assert.Equal(8d, ReadQuantity(m2));
            AssertNoLockOrTempResidue();
        }

        // ---------------- 4. 共享目录/机台文件夹不可用：第一台回滚、不误删外部状态 ----------------

        [Fact]
        public void SecondMachineFolderUnavailable_ShareDisconnect_RollsBackFirstMachine()
        {
            string m1 = Target(M1, 7d);
            string m2 = Target(M2, 8d);
            // 模拟 U1U 批量"计划侧机台 → 实际写盘机台路径"不一致的晚纳入路径：
            // 批次初始只保护第一台；第二台的共享目录在写盘前不可用。
            using (var batch = new FileBatchRollback(new[] { m1 }))
            {
                Directory.Delete(Path.GetDirectoryName(m2), true);
                File.WriteAllText(Path.GetDirectoryName(m2), "share unavailable");
                IOException error = Assert.ThrowsAny<IOException>(() =>
                    AutomaticSubmissionService.WriteMachineGroups(_root, Groups(
                            Record(M1, "12"), Record(M2, "22")),
                        _template, false, batch, null));
                batch.Rollback();
                Assert.NotNull(error);
            }

            Assert.Equal(7d, ReadQuantity(m1));
            // 模拟的外部状态（机台目录被占位文件取代）保持原样，UNCAD 不猜测删除。
            Assert.True(File.Exists(Path.GetDirectoryName(m2)));
            Assert.False(File.Exists(m2));
            AssertNoLockOrTempResidue();
        }

        // ---------------- 5. 恢复被阻断：保留旧版备份，给出人工处置路径 ----------------

        [Fact]
        public void RollbackBlocked_RetainsOriginalBackup_AndReportsUnsafeManualPath()
        {
            string m1 = Target(M1, 7d);
            string m2 = Target(M2, 8d);
            IReadOnlyList<string> targets = AutomaticSubmissionService.TargetPaths(
                _root, new[] { M1, M2 });

            FileStream hold = null;
            string backup;
            try
            {
                using (var batch = new FileBatchRollback(targets))
                {
                    CreateWorkbook(m2, 99d);
                    Assert.ThrowsAny<IOException>(() =>
                        AutomaticSubmissionService.WriteMachineGroups(_root, Groups(
                                Record(M1, "12"), Record(M2, "22")),
                            _template, false, batch, null));

                    // 第一台在恢复期间被占用 → 回滚不能安全替换，必须保留旧版备份。
                    hold = new FileStream(m1, FileMode.Open, FileAccess.Read, FileShare.Read);
                    AggregateException rollback = Assert.Throws<AggregateException>(
                        () => batch.Rollback());
                    Assert.Contains("无法完整恢复", rollback.ToString());
                    hold.Dispose();
                    hold = null;

                    backup = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(m1),
                        "*.uncad-batch-*.bak"));
                    Assert.Equal(7d, ReadQuantity(backup));
                    Assert.Equal(12d, ReadQuantity(m1));
                    Assert.Equal(99d, ReadQuantity(m2));
                }
            }
            finally { hold?.Dispose(); }

            // 不可安全恢复的结果映射为 FAILED + 受影响文件 + 人工路径（备份可手工恢复）。
            CadBoqOutcome outcome = CadBoqOutcome.CadCommittedBoqUnsafe;
            Assert.Equal("FAILED", CrossResourceOutcomeText.OperationResult(outcome));
            Assert.False(CrossResourceOutcomeText.ReportsSuccess(outcome));
            string detail = CrossResourceOutcomeText.Detail(outcome,
                "整机回路校验=已通过", new[] { m1, m2 }, "回滚异常=目标被占用");
            Assert.Contains("未能安全恢复", detail);
            Assert.Contains("受影响文件=" + m1, detail);
            Assert.Contains(m2, detail);
            Assert.Contains("保留备份", detail);
            Assert.Contains("下一步=", detail);
            Assert.Contains("手工恢复", detail);
        }

        // ---------------- 6. 异常退出残留：重跑可恢复，未知临时文件不被删除 ----------------

        [Fact]
        public void AbnormalExitResidue_RerunRecovers_UnknownTempFilesAreNeverDeleted()
        {
            string m1 = Target(M1, 12d);
            string m2 = Target(M2, 8d);
            IReadOnlyList<string> targets = AutomaticSubmissionService.TargetPaths(
                _root, new[] { M1, M2 });

            // 模拟"CAD 已提交、第一台 BOQ 已替换后进程被终止"：
            // 旧版备份、旧隐藏锁文件、旧版 verify 备份都留在磁盘上。
            string crashBackup = m1 + ".uncad-batch-deadbeef.bak";
            CreateWorkbook(crashBackup, 7d);
            string crashVerify = m1 + ".uncad-verify-deadbeef.bak";
            CreateWorkbook(crashVerify, 7d);
            File.WriteAllText(m1 + ".uncad.lock", "");
            // 不是 UNCAD 本轮创建的文件：任何清理都不得碰它们。
            string unknownTmp = Path.Combine(_root, "user-note.tmp");
            string unknownBak = Path.Combine(_root, "manual-backup.bak");
            File.WriteAllText(unknownTmp, "keep-me");
            File.WriteAllText(unknownBak, "keep-me-too");

            // 重跑（例如 U1S/下一次 U1U）：从当前 CAD 重新生成两台 BOQ。
            using (var batch = new FileBatchRollback(targets))
            {
                AutomaticSubmissionService.WriteMachineGroups(_root, Groups(
                        Record(M1, "22"), Record(M2, "33")),
                    _template, false, batch, null);
                batch.Complete();
            }

            Assert.Equal(22d, ReadQuantity(m1));
            Assert.Equal(33d, ReadQuantity(m2));
            // 未知临时/备份文件仍在原处、内容未变；崩溃残留备份也未被自动删除。
            Assert.Equal("keep-me", File.ReadAllText(unknownTmp));
            Assert.Equal("keep-me-too", File.ReadAllText(unknownBak));
            Assert.True(File.Exists(crashBackup));
            Assert.True(File.Exists(crashVerify));
            Assert.Equal(7d, ReadQuantity(crashBackup));
            // 本轮没有留下新的锁文件/临时文件；崩溃残留与未知文件按原样保留。
            Assert.Empty(Directory.GetFiles(_root, "*.uncad.lock", SearchOption.AllDirectories));
            Assert.Equal(new[] { unknownTmp }, Directory.GetFiles(_root, "*.tmp",
                SearchOption.AllDirectories));
        }

        // ---------------- 7. CAD Undo 与 BOQ 不同步：重跑对账恢复一致 ----------------

        [Fact]
        public void RerunAfterCadUndo_ReconvergesBoq()
        {
            string m1 = Target(M1, 7d);
            // 第一次 U1F/U1U：CAD 与 BOQ 都写成 12。
            using (var batch = new FileBatchRollback(
                AutomaticSubmissionService.TargetPaths(_root, new[] { M1 })))
            {
                AutomaticSubmissionService.WriteMachineGroups(_root, Groups(Record(M1, "12")),
                    _template, false, batch, null);
                batch.Complete();
            }
            Assert.Equal(12d, ReadQuantity(m1));

            // 用户在 AutoCAD 里 UNDO 了图框（CAD 回到 7），BOQ 仍是 12。
            // 没有自动反向同步；人工路径是重跑 U1S/U1U 让 BOQ 按当前 CAD 重算。
            using (var batch = new FileBatchRollback(
                AutomaticSubmissionService.TargetPaths(_root, new[] { M1 })))
            {
                AutomaticSubmissionService.WriteMachineGroups(_root, Groups(Record(M1, "7")),
                    _template, false, batch, null);
                batch.Complete();
            }
            Assert.Equal(7d, ReadQuantity(m1));

            // 连续重跑幂等：结果保持与当前 CAD 一致，不产生额外文件。
            using (var batch = new FileBatchRollback(
                AutomaticSubmissionService.TargetPaths(_root, new[] { M1 })))
            {
                AutomaticSubmissionService.WriteMachineGroups(_root, Groups(Record(M1, "7")),
                    _template, false, batch, null);
                batch.Complete();
            }
            Assert.Equal(7d, ReadQuantity(m1));
            AssertNoLockOrTempResidue();
        }

        // ---------------- 8. 不误报成功：结果映射 ----------------

        [Fact]
        public void OutcomeMapping_NeverReportsSuccessUnlessCadAndFilesCommitted()
        {
            Assert.Equal("SUCCESS", CrossResourceOutcomeText.OperationResult(
                CadBoqOutcome.CadCommittedBoqWritten));
            Assert.Equal("SUCCESS", CrossResourceOutcomeText.OperationResult(
                CadBoqOutcome.CadCommittedBoqSkipped));
            Assert.Equal("SUCCESS", CrossResourceOutcomeText.OperationResult(
                CadBoqOutcome.FileOnlyWritten));

            // CAD 已提交但 BOQ 失败（已恢复/未恢复）绝不能报告成功。
            Assert.Equal("FAILED", CrossResourceOutcomeText.OperationResult(
                CadBoqOutcome.CadCommittedBoqRestored));
            Assert.Equal("FAILED", CrossResourceOutcomeText.OperationResult(
                CadBoqOutcome.CadCommittedBoqUnsafe));
            // CAD 已提交、但台账读取失败/未知机台导致 BOQ 未生成：也是失败结果。
            Assert.Equal("FAILED", CrossResourceOutcomeText.OperationResult(
                CadBoqOutcome.CadCommittedBoqUnverified));
            Assert.Equal("FAILED", CrossResourceOutcomeText.OperationResult(
                CadBoqOutcome.CadNotCommittedBoqUntouched));
            Assert.Equal("FAILED", CrossResourceOutcomeText.OperationResult(
                CadBoqOutcome.FileWriteFailed));

            Assert.False(CrossResourceOutcomeText.ReportsSuccess(
                CadBoqOutcome.CadCommittedBoqRestored));
            Assert.False(CrossResourceOutcomeText.ReportsSuccess(
                CadBoqOutcome.CadCommittedBoqUnsafe));

            string restored = CrossResourceOutcomeText.Detail(
                CadBoqOutcome.CadCommittedBoqRestored, "整机回路校验=已通过", new[] { "x.xlsx" });
            Assert.Contains("CAD 图纸已提交", restored);
            Assert.Contains("已恢复为修改前版本", restored);
            Assert.Contains("重跑 U1S", restored);

            string skipped = CrossResourceOutcomeText.Detail(
                CadBoqOutcome.CadCommittedBoqSkipped, "整机回路校验=未通过（缺回路）");
            Assert.Contains("BOQ 未生成", skipped);
            Assert.Contains("U1S", skipped);

            string unverified = CrossResourceOutcomeText.Detail(
                CadBoqOutcome.CadCommittedBoqUnverified,
                "整机回路校验=未校验（读取失败：快照损坏）");
            Assert.Contains("整机回路未校验/读取失败", unverified);
            Assert.Contains("未校验（读取失败", unverified);
            Assert.Contains("检查/刷新机台数据", unverified);
        }

        [Fact]
        public void CrossResourceFailure_IsPersistedAsFailed_AndCommandBaseCompleteCannotRewriteIt()
        {
            // #34：异常被命令自己吞掉时，必须先把操作记录落成 FAILED；CommandBase
            // 之后兜底的 Complete 只能被忽略，不能把"CAD 已提交但 BOQ 失败"改成 SUCCESS。
            OperationLog.SetDirectoryForTests(Path.Combine(_root, "history"));
            try
            {
                using (OperationLogScope scope = OperationLog.Begin("U1U", "更新清单"))
                {
                    scope.Fail(CrossResourceOutcomeText.Detail(
                            CadBoqOutcome.CadCommittedBoqRestored,
                            "整机回路校验=已通过", new[] { @"C:\out\[BOQ]M01.xlsx" }),
                        new IOException("BOQ 写后校验失败"));
                    scope.Complete("兜底完成不得覆盖失败");
                }

                OperationLogEntry entry = Assert.Single(OperationLog.ReadRecent(10));
                Assert.Equal("FAILED", entry.Result);
                Assert.Contains("CAD 图纸已提交", entry.Detail);
                Assert.Contains("受影响文件=", entry.Detail);
                Assert.Contains("IOException", entry.Detail);
                Assert.DoesNotContain("兜底完成", entry.Detail);
            }
            finally { OperationLog.ResetDirectoryForTests(); }
        }

        [Fact]
        public void Review_SameTargetKeepsOriginalRevisionEvenAfterAnExternalSave()
        {
            string target = Target(M1, 1d);
            var original = AutomaticSubmissionService.CaptureTargetRevisions(_root, new[] { M1 });
            CreateWorkbook(target, 2d);
            var after = AutomaticSubmissionService.ResolveReviewedTarget(
                _root, M1, original, _ => throw new InvalidOperationException());
            Assert.Same(original, after);
            Assert.Throws<BoqExternalModificationException>(() =>
                AutomaticSubmissionService.ValidateTargetRevisions(after, requireWritable: true));
        }

        [Fact]
        public void Review_NewTargetRequiresConfirmationAndPinsBeforeThePrompt()
        {
            string target = Target(M2, 1d);
            var original = AutomaticSubmissionService.CaptureTargetRevisions(_root, new[] { M1 });
            Assert.Null(AutomaticSubmissionService.ResolveReviewedTarget(
                _root, M2, original, _ => false));
            var after = AutomaticSubmissionService.ResolveReviewedTarget(
                _root, M2, original, path =>
                {
                    Assert.Equal(target, path);
                    CreateWorkbook(path, 2d);
                    return true;
                });
            Assert.Throws<BoqExternalModificationException>(() =>
                AutomaticSubmissionService.ValidateTargetRevisions(after, requireWritable: true));
        }

        [Fact]
        public void Review_UnchangedFileOpenedReadOnlyAfterReview_FailsBeforeCadTransaction()
        {
            string target = Target(M1, 1d);
            var before = AutomaticSubmissionService.CaptureTargetRevisions(_root, new[] { M1 });
            using (File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                AutomaticSubmissionService.ValidateTargetRevisions(before);
                Assert.Throws<IOException>(() =>
                    AutomaticSubmissionService.ValidateTargetRevisions(before, requireWritable: true));
            }
            AutomaticSubmissionService.ValidateTargetRevisions(before, requireWritable: true);
        }

        // ---------------- helpers ----------------

        private string Target(string machineId, double quantity)
        {
            string target = BoqWorkbookWriter.ComposeTargetPath(_root, machineId);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            CreateWorkbook(target, quantity);
            return target;
        }

        private static List<IGrouping<string, SubmissionRecord>> Groups(
            params SubmissionRecord[] records)
            => records.GroupBy(record => record.MachineId.Trim(),
                IdentityTextNormalizer.Comparer).ToList();

        private static SubmissionRecord Record(string machineId, string quantity)
            => new SubmissionRecord
            {
                MachineId = machineId,
                DeviceName = "设备",
                Materials = new List<SubmissionMaterial>
                {
                    new SubmissionMaterial { Code = "1.1", Quantity = quantity }
                }
            };

        private void AssertNoLockOrTempResidue()
        {
            Assert.Empty(Directory.GetFiles(_root, "*.uncad.lock", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(_root, "*.tmp", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(_root, "*.uncad-batch-*.bak",
                SearchOption.AllDirectories));
        }

        private static void CreateWorkbook(string path, double quantity)
        {
            var workbook = new XSSFWorkbook();
            try
            {
                ISheet sheet = workbook.CreateSheet("Sheet1");
                IRow row = sheet.CreateRow(0);
                row.CreateCell(0).SetCellValue("1.1");
                row.CreateCell(11).SetCellValue(quantity);
                sheet.CreateRow(4).CreateCell(11).SetCellValue("设备");
                using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write,
                    FileShare.None))
                    workbook.Write(stream);
            }
            finally { workbook.Close(); }
        }

        private static double ReadQuantity(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite))
            {
                var workbook = new XSSFWorkbook(stream);
                try
                {
                    return workbook.GetSheet("Sheet1").GetRow(0).GetCell(11).NumericCellValue;
                }
                finally { workbook.Close(); }
            }
        }
    }
}
