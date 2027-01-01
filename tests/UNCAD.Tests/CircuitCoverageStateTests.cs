using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UNCAD.Cad;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.Submission;
using UNCAD.Features.DwgExport;
using UNCAD.Features.Shared;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// #32：整机回路校验显式状态回归——缺快照、未配置、损坏/查询异常、未知机台、
    /// 关闭设置、同名回路、快照刷新竞态；空期望绝不能被当成已验证通过。
    /// 加载与评估走可注入接缝（LoadSource / EvaluateCoverage），真实 SQLite 临时库。
    /// </summary>
    public sealed class CircuitCoverageStateTests : IDisposable
    {
        private readonly string _root;
        private readonly string _source;
        private readonly string _databasePath;
        private readonly MachineWorkbookSnapshotStore _store;

        public CircuitCoverageStateTests()
        {
            _root = Path.Combine(Path.GetTempPath(),
                "uncad_cov_state_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _source = Path.Combine(_root, "machine.xlsx");
            _databasePath = Path.Combine(_root, "machine.db");
            _store = new MachineWorkbookSnapshotStore(_databasePath);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
            catch { }
        }

        // ---------------- 加载阶段状态 ----------------

        [Fact]
        public void LoadSource_NoRefreshYet_IsNoSnapshot_NotVerifiedPass()
        {
            CircuitCoverageReport report = CircuitCoverageGuard.LoadSource(_source, true,
                path => _store.HasSnapshot(path),
                path => FillWorkbookSnapshot.Load(path, _store),
                out FillWorkbookSnapshot workbook);

            Assert.Null(workbook);
            Assert.Equal(CircuitCoverageState.NoSnapshot, report.State);
            Assert.True(report.SourceConfigured);
            Assert.False(report.IsVerifiedPass);
            Assert.False(report.AllowsAutomaticBoq);
            // 历史约定：无快照的 U1S/U1DWG 不拦截，但必须显式标记未校验。
            Assert.True(report.AllowsFormalSubmit);
            Assert.True(report.AllowsDwgExportDirectly);
            Assert.Contains("未校验（无快照", report.LogDetail);
            Assert.Contains("尚未刷新", report.Reason);
        }

        [Fact]
        public void LoadSource_UnconfiguredSource_IsNoSnapshot_NotVerifiedPass()
        {
            CircuitCoverageReport report = CircuitCoverageGuard.LoadSource("", true,
                path => _store.HasSnapshot(path),
                path => FillWorkbookSnapshot.Load(path, _store),
                out FillWorkbookSnapshot workbook);

            Assert.Null(workbook);
            Assert.Equal(CircuitCoverageState.NoSnapshot, report.State);
            Assert.False(report.SourceConfigured);
            Assert.False(report.IsVerifiedPass);
            Assert.Contains("未配置机台数据源", report.Reason);
            Assert.Contains("未校验（无快照", report.LogDetail);
        }

        [Fact]
        public void LoadSource_DisabledSetting_IsDisabledBySetting_NotVerifiedPass()
        {
            Seed(Row("M1", "C1", "PP-01"));
            CircuitCoverageReport report = CircuitCoverageGuard.LoadSource(_source,
                requireAllCircuits: false,
                path => _store.HasSnapshot(path),
                path => FillWorkbookSnapshot.Load(path, _store),
                out FillWorkbookSnapshot workbook);

            Assert.Null(workbook);
            Assert.Equal(CircuitCoverageState.DisabledBySetting, report.State);
            Assert.True(report.IsUnverified);
            Assert.False(report.IsVerifiedPass);
            Assert.Contains("未校验（已关闭整机回路校验", report.LogDetail);
            // 关闭校验属于用户主动禁用：各命令照旧放行，但不得显示成"已通过"。
            Assert.True(report.AllowsFormalSubmit);
            Assert.True(report.AllowsAutomaticBoq);
            Assert.True(report.AllowsDwgExportDirectly);
            Assert.False(report.AbortsBeforeWrite);
        }

        [Fact]
        public void Submit_DisabledGateStillUsesAvailableSnapshotForSameNameColumns()
        {
            Seed(Row("M1", "ECS", "PP-01"), Row("M1", "ECS", "PP-02"));
            CircuitCoverageReport report = CircuitCoverageGuard.LoadSource(_source, false,
                path => _store.HasSnapshot(path),
                path => FillWorkbookSnapshot.Load(path, _store),
                out FillWorkbookSnapshot workbook, pinForSubmit: true);

            Assert.Equal(CircuitCoverageState.DisabledBySetting, report.State);
            Assert.True(report.AllowsFormalSubmit);
            Assert.NotNull(workbook);
            var pinned = workbook.CaptureRowsForMachines(new[] { "M1" });
            var record = new SubmissionRecord
            {
                MachineId = "M1", DeviceName = "ECS",
                CircuitKey = Selection("M1", "ECS", "PP-02").CircuitKey
            };
            BoqDeviceLabels.Apply(new[] { record }, pinned);
            Assert.Equal("ECS（上游 PP-02）", record.DeviceLabel);
        }

        [Fact]
        public void LoadSource_CorruptSnapshotDatabase_IsReadFailure_NotPass()
        {
            Seed(Row("M1", "C1", "PP-01"));
            File.WriteAllText(_databasePath, "this is not a sqlite database");

            CircuitCoverageReport report = CircuitCoverageGuard.LoadSource(_source, true,
                path => _store.HasSnapshot(path),
                path => FillWorkbookSnapshot.Load(path, _store),
                out FillWorkbookSnapshot workbook);

            Assert.Null(workbook);
            Assert.Equal(CircuitCoverageState.ReadFailure, report.State);
            Assert.False(report.IsVerifiedPass);
            Assert.False(report.AllowsFormalSubmit);
            Assert.False(report.AllowsAutomaticBoq);
            Assert.Contains("未校验（读取失败", report.LogDetail);
            Assert.False(string.IsNullOrWhiteSpace(report.Reason));
        }

        [Fact]
        public void LoadSource_SnapshotLoaderThrows_IsReadFailure_NotPass()
        {
            CircuitCoverageReport report = CircuitCoverageGuard.LoadSource(_source, true,
                path => true,
                path => throw new InvalidDataException("模拟快照解析失败"),
                out FillWorkbookSnapshot workbook);

            Assert.Null(workbook);
            Assert.Equal(CircuitCoverageState.ReadFailure, report.State);
            Assert.Contains("模拟快照解析失败", report.Reason);
            Assert.False(report.AllowsFormalSubmit);
            Assert.Contains("未校验（读取失败", report.LogDetail);
        }

        [Fact]
        public void LoadSource_ValidSnapshot_ReturnsNullReportAndWorkbook()
        {
            Seed(Row("M1", "C1", "PP-01"));
            CircuitCoverageReport report = CircuitCoverageGuard.LoadSource(_source, true,
                path => _store.HasSnapshot(path),
                path => FillWorkbookSnapshot.Load(path, _store),
                out FillWorkbookSnapshot workbook);

            Assert.Null(report);
            Assert.NotNull(workbook);
            Assert.Equal("C1", Assert.Single(workbook.FindRows("M1")).CircuitName);
        }

        // ---------------- 评估阶段状态 ----------------

        [Fact]
        public void EvaluateCoverage_QueryException_IsReadFailure_NotPass()
        {
            Seed(Row("M1", "C1", "PP-01"));
            FillWorkbookSnapshot snapshot = FillWorkbookSnapshot.Load(_source, _store);
            // 快照加载成功后数据库损坏：查询抛异常，必须标记读取失败而不是静默跳过。
            File.WriteAllText(_databasePath, "corrupted after load");

            CircuitCoverageReport report = FillCoverageGate.EvaluateCoverage(snapshot,
                new[] { Selection("M1", "C1", "PP-01") }, requireAllCircuits: true,
                source: _source);

            Assert.Equal(CircuitCoverageState.ReadFailure, report.State);
            Assert.False(report.IsVerifiedPass);
            Assert.False(report.AllowsFormalSubmit);
            Assert.False(report.AllowsAutomaticBoq);
            CircuitCoverageResult machine = Assert.Single(report.Machines);
            Assert.Equal(CircuitCoverageState.ReadFailure, machine.State);
            Assert.False(machine.Complete);
            Assert.Contains("未校验（读取失败", report.LogDetail);
        }

        [Fact]
        public void EvaluateCoverage_UnknownMachine_EmptyExpectedIsNotVerifiedPass()
        {
            Seed(Row("M1", "C1", "PP-01"));
            FillWorkbookSnapshot snapshot = FillWorkbookSnapshot.Load(_source, _store);

            CircuitCoverageReport report = FillCoverageGate.EvaluateCoverage(snapshot,
                new[] { Selection("M-NOT-IN-LEDGER", "C1", "PP-01") },
                requireAllCircuits: true, source: _source);

            Assert.Equal(CircuitCoverageState.UnknownMachine, report.State);
            Assert.False(report.IsVerifiedPass);
            Assert.False(report.AllowsFormalSubmit);
            Assert.False(report.AllowsAutomaticBoq);
            Assert.False(report.AllowsDwgExportDirectly);
            CircuitCoverageResult machine = Assert.Single(report.Machines);
            Assert.Equal(CircuitCoverageState.UnknownMachine, machine.State);
            Assert.Empty(machine.Expected);
            Assert.False(machine.Complete);
            Assert.Contains("未知机台", report.LogDetail);
            Assert.DoesNotContain("已通过", report.LogDetail);
        }

        [Fact]
        public void EvaluateCoverage_UnknownMachineMatchingAnotherCircuitNameRemainsUnknown()
        {
            Seed(Row("M1", "M02", "PP-01"));
            var workbook = FillWorkbookSnapshot.Load(_source, _store);
            Assert.Equal("M1", Assert.Single(workbook.FindRows("M02")).MachineId);
            var report = FillCoverageGate.EvaluateCoverage(workbook,
                new[] { Selection("M02", "M02", "PP-01") }, true);

            Assert.Equal(CircuitCoverageState.UnknownMachine, report.State);
            Assert.False(report.AllowsFormalSubmit);
            Assert.False(report.AllowsDwgExportDirectly);
            Assert.Empty(Assert.Single(report.Machines).Expected);
        }

        [Fact]
        public void EvaluateCoverage_NoSelections_IsUnknown_NotVerifiedPass()
        {
            Seed(Row("M1", "C1", "PP-01"));
            FillWorkbookSnapshot snapshot = FillWorkbookSnapshot.Load(_source, _store);

            CircuitCoverageReport report = FillCoverageGate.EvaluateCoverage(snapshot,
                Array.Empty<CircuitSelection>(), requireAllCircuits: true, source: _source);

            Assert.Equal(CircuitCoverageState.UnknownMachine, report.State);
            Assert.False(report.IsVerifiedPass);
            Assert.False(report.AllowsFormalSubmit);
            Assert.DoesNotContain("已通过", report.LogDetail);
        }

        [Fact]
        public void EvaluateCoverage_DisabledSetting_IsDisabled_NotVerifiedPass()
        {
            Seed(Row("M1", "C1", "PP-01"));
            FillWorkbookSnapshot snapshot = FillWorkbookSnapshot.Load(_source, _store);

            CircuitCoverageReport report = FillCoverageGate.EvaluateCoverage(snapshot,
                new[] { Selection("M1", "C1", "PP-01") }, requireAllCircuits: false,
                source: _source);

            Assert.Equal(CircuitCoverageState.DisabledBySetting, report.State);
            Assert.True(report.IsUnverified);
            Assert.False(report.IsVerifiedPass);
            Assert.Empty(report.Machines);
            Assert.Contains("未校验（已关闭整机回路校验", report.LogDetail);
        }

        [Fact]
        public void EvaluateCoverage_RefreshRace_IsSnapshotStale_AndAborts()
        {
            Seed(Row("M1", "C1", "PP-01"));
            FillWorkbookSnapshot snapshot = FillWorkbookSnapshot.Load(_source, _store);
            // 校验窗口内 U1DATA 刷新了同一数据源：旧代次快照不得继续被当作可用。
            _store.RefreshRows(_source, new[]
            {
                Row("M1", "C1", "PP-01"),
                Row("M1", "C2", "PP-02")
            }, "hash-2");

            CircuitCoverageReport report = FillCoverageGate.EvaluateCoverage(snapshot,
                new[] { Selection("M1", "C1", "PP-01") }, requireAllCircuits: true,
                source: _source);

            Assert.Equal(CircuitCoverageState.SnapshotStale, report.State);
            Assert.True(report.AbortsBeforeWrite);
            Assert.False(report.IsVerifiedPass);
            Assert.False(report.AllowsFormalSubmit);
            Assert.False(report.AllowsAutomaticBoq);
            Assert.False(report.AllowsDwgExportDirectly);
            Assert.Contains("未校验（快照已刷新", report.LogDetail);
        }

        [Fact]
        public void EmptyRefresh_RejectsWarmCacheAndStaysIsolatedUntilSuccessfulRefresh()
        {
            Seed(Row("M1", "C1", "PP-01"));
            var selected = new[] { Selection("M1", "C1", "PP-01") };
            var snapshot = FillWorkbookSnapshot.Load(_source, _store);
            Assert.True(FillCoverageGate.EvaluateCoverage(snapshot, selected, true).IsVerifiedPass);
            var writer = new MachineWorkbookSnapshotStore(_databasePath);
            Assert.Throws<InvalidDataException>(() => writer.RefreshRows(_source, Array.Empty<MachineRow>()));
            Assert.True(_store.TryGetSnapshot(_source, out var retained));
            Assert.False(snapshot.MatchesReview(retained));
            Assert.Throws<MachineWorkbookSnapshotChangedException>(() =>
                snapshot.CaptureRowsForMachines(new[] { "M1" }));
            var stale = FillCoverageGate.EvaluateCoverage(snapshot, selected, true);
            Assert.True(stale.AbortsBeforeWrite);
            Assert.False(stale.IsVerifiedPass);
            var blocked = CircuitCoverageGuard.LoadSource(_source, true, _store.HasSnapshot,
                path => FillWorkbookSnapshot.Load(path, _store), out var unavailable);
            Assert.Null(unavailable);
            Assert.False(blocked.IsVerifiedPass);
            Assert.False(blocked.AllowsFormalSubmit);
            Assert.Contains("旧快照", blocked.Reason);
            Seed(Row("M1", "C1", "PP-01"));
            Assert.Throws<MachineWorkbookSnapshotChangedException>(() => snapshot.ValidateCurrent());
            var current = FillWorkbookSnapshot.Load(_source, _store);
            Assert.True(FillCoverageGate.EvaluateCoverage(current, selected, true).IsVerifiedPass);
        }

        [Fact]
        public void EvaluateCoverage_VerifiedPass_RequiresEveryExpectedCircuit()
        {
            Seed(Row("M1", "C1", "PP-01"), Row("M1", "C2", "PP-02"));
            FillWorkbookSnapshot snapshot = FillWorkbookSnapshot.Load(_source, _store);

            CircuitCoverageReport report = FillCoverageGate.EvaluateCoverage(snapshot,
                new[]
                {
                    Selection("M1", "C1", "PP-01"),
                    Selection("M1", "C2", "PP-02")
                }, requireAllCircuits: true, source: _source);

            Assert.Equal(CircuitCoverageState.VerifiedPass, report.State);
            Assert.True(report.IsVerifiedPass);
            Assert.True(report.AllowsFormalSubmit);
            Assert.True(report.AllowsAutomaticBoq);
            Assert.True(report.AllowsDwgExportDirectly);
            Assert.False(report.AbortsBeforeWrite);
            Assert.StartsWith("整机回路校验=已通过", report.LogDetail);
            Assert.Contains("来源", report.LogDetail);
        }

        [Fact]
        public void DwgSelection_MixedWhitespaceHasOneStatusAndForcesAllFramesTogether()
        {
            Seed(Row("M01", "A", "P1"), Row("M01", "B", "P2"),
                Row("M01", "C", "P3"), Row("M02", "A", "P4"));
            var selections = new[]
            {
                Selection("M01", "A", "P1"), Selection("M 01", "B", "P2"),
                Selection("M02", "A", "P4")
            };
            var report = FillCoverageGate.EvaluateCoverage(
                FillWorkbookSnapshot.Load(_source, _store), selections, true);
            var frames = selections.Select(item => new DwgExportFrame(
                new FrameRegionGroup { Boundary = new FrameRectangle("F", 0, 0, 10, 10) },
                item.MachineId, item.CircuitName, item.CircuitKey, item.UpstreamId)).ToList();
            // 选择窗的首条机台原文与校验分组不同，仍应命中同一条缺回路结果。
            frames.Reverse();
            var choices = DwgExportFeature.BuildDwgExportChoices(frames, report);
            Assert.Equal(2, choices.Count);
            var incomplete = Assert.Single(choices, choice => !choice.Complete);
            Assert.Equal("M 01", incomplete.MachineId);
            Assert.Equal(2, incomplete.CircuitCount);
            Assert.Equal("C", Assert.Single(incomplete.MissingNames));
            Assert.False(incomplete.Export);
            // 即使选择窗漏回已核验机台，执行层仍必须保留全部通过项。
            var defaults = DwgExportFeature.SelectFrames(frames, Array.Empty<string>(), report);
            Assert.Equal("M02", Assert.Single(defaults).MachineId);
            incomplete.Export = true;
            Assert.Equal(frames, DwgExportFeature.SelectFrames(frames,
                new[] { incomplete.MachineId }, report));

            var exported = new List<DwgExportMachine>
                { new DwgExportMachine { MachineId = "M02", FilePath = "M02.dwg" } };
            var rows = DwgExportFeature.DeliveryRows(frames, exported, report);
            Assert.Equal("已核验导出", rows[0].DeliveryStatus);
            Assert.Equal("本次跳过", rows[1].DeliveryStatus);
            Assert.Contains("C", rows[1].CoverageDetails);
            Assert.Empty(rows[1].FilePath);
            exported.Add(new DwgExportMachine { MachineId = "M01", FilePath = "M01.dwg" });
            var forced = DwgExportFeature.DeliveryRows(frames, exported, report)[1];
            Assert.Equal("强制部分导出", forced.DeliveryStatus);
            Assert.Equal("M01.dwg", forced.FilePath);
            Assert.Contains("P1", forced.FrameDetails);
            Assert.Contains("P2", forced.FrameDetails);
            var uncheckedRow = DwgExportFeature.DeliveryRows(frames, exported,
                CircuitCoverageReport.Disabled(_source))[1];
            Assert.Equal("未校验导出", uncheckedRow.DeliveryStatus);
            Assert.Contains("已关闭", uncheckedRow.CoverageDetails);
        }

        [Fact]
        public void EvaluateCoverage_SameNameCircuits_KeyedComparisonDoesNotCollapse()
        {
            Seed(Row("M1", "ECS", "PP-01"), Row("M1", "ECS", "PP-02"),
                Row("M1", "LP", "PP-03"));
            FillWorkbookSnapshot snapshot = FillWorkbookSnapshot.Load(_source, _store);

            // 同名 ECS 只画一条（上游 PP-02）：另一条 PP-01 必须报缺，不能塌缩成通过。
            CircuitCoverageReport partial = FillCoverageGate.EvaluateCoverage(snapshot,
                new[]
                {
                    Selection("M1", "LP", "PP-03"),
                    Selection("M1", "ECS", "PP-02")
                }, requireAllCircuits: true, source: _source);
            Assert.Equal(CircuitCoverageState.IncompleteCircuits, partial.State);
            Assert.False(partial.IsVerifiedPass);
            Assert.False(partial.AllowsFormalSubmit);
            CircuitCoverageResult machine = Assert.Single(partial.Machines);
            // 机台期望 = 两条同名 ECS + 一条 LP；缺的只能是上游 PP-01 那条 ECS。
            Assert.Equal(3, machine.Expected.Count);
            string missing = Assert.Single(machine.Missing);
            Assert.Contains("ECS", missing);
            Assert.Contains("PP-01", missing);

            // 两条同名都画上才通过。
            CircuitCoverageReport complete = FillCoverageGate.EvaluateCoverage(snapshot,
                new[]
                {
                    Selection("M1", "LP", "PP-03"),
                    Selection("M1", "ECS", "PP-01"),
                    Selection("M1", "ECS", "PP-02")
                }, requireAllCircuits: true, source: _source);
            Assert.Equal(CircuitCoverageState.VerifiedPass, complete.State);
            Assert.True(complete.IsVerifiedPass);
            Assert.Empty(Assert.Single(complete.Machines).Missing);
        }

        [Fact]
        public void EvaluateCoverage_LegacyFrameWithoutKey_OnSameNameMachineIsNotVerified()
        {
            Seed(Row("M1", "ECS", "PP-01"), Row("M1", "ECS", "PP-02"));
            FillWorkbookSnapshot snapshot = FillWorkbookSnapshot.Load(_source, _store);

            // 老图框无键、同名双回路：只能确定"待确认"，不得猜成通过或具体缺哪条。
            CircuitCoverageReport report = FillCoverageGate.EvaluateCoverage(snapshot,
                new[]
                {
                    new CircuitSelection { MachineId = "M1", CircuitName = "ECS" },
                    Selection("M1", "ECS", "PP-02")
                }, requireAllCircuits: true, source: _source);

            Assert.Equal(CircuitCoverageState.IncompleteCircuits, report.State);
            Assert.False(report.IsVerifiedPass);
            Assert.NotEmpty(Assert.Single(report.Machines).Missing);
        }

        [Fact]
        public void DwgResult_UsesMatchedUpstreamsAndShowsPendingFramesSeparately()
        {
            var expected = new[] { Selection("M1", "主电源", "DP-01"),
                Selection("M1", "主电源", "DP-02"), Selection("M1", "主电源", "DP-03"),
                Selection("M1", "照明", "DP-04") };
            var selected = new[] { Selection("M1", "主电源", "DP-01"),
                Selection("M1", "主电源", "DP-02"),
                new CircuitSelection { MachineId = "M1", CircuitName = "主电源" },
                new CircuitSelection { MachineId = "M1", CircuitName = "照明" } };
            for (int i = 0; i < selected.Length; i++) selected[i].Handle = "F" + i;
            var coverage = CircuitCoverageReport.ForMachines("test",
                new[] { CircuitCoverage.Evaluate("M1", expected, selected) });
            var frames = selected.Select(s => new DwgExportFrame(
                new FrameRegionGroup { Handle = s.Handle, Boundary = new FrameRectangle(s.Handle, 0, 0, 1, 1) },
                s.MachineId, s.CircuitName, s.CircuitKey, s.UpstreamId)).ToList();
            var choice = Assert.Single(DwgExportFeature.BuildDwgExportChoices(frames, coverage));
            Assert.Equal(3, choice.CircuitCount);
            Assert.Contains("待确认", choice.StatusText);
            var row = Assert.Single(DwgExportFeature.DeliveryRows(frames,
                new[] { new DwgExportMachine { MachineId = "M1", FilePath = "M1.dwg" } }, coverage));
            Assert.Equal(3, row.Circuits.Count);
            Assert.Contains(row.Circuits, text => text.Contains("DP-01"));
            Assert.Contains(row.Circuits, text => text.Contains("DP-02"));
            Assert.Contains(row.Circuits, text => text.Contains("DP-04"));
            Assert.Contains("F2（待确认）", row.FrameDetails);
            Assert.DoesNotContain("F3（待确认）", row.FrameDetails);
        }

        [Fact]
        public void EvaluateCoverage_ReadFailureOnOneMachine_BlocksSubmitForWholeReport()
        {
            Seed(Row("M1", "C1", "PP-01"), Row("M2", "C2", "PP-02"));
            FillWorkbookSnapshot snapshot = FillWorkbookSnapshot.Load(_source, _store);
            // M1 读得到；损坏数据库后 M2 查询也失败。先查缓存 M1 再损坏再评估 M2？
            // 直接损坏后评估两台：两台都 ReadFailure，整体必须是读取失败。
            File.WriteAllText(_databasePath, "corrupted");
            CircuitCoverageReport report = FillCoverageGate.EvaluateCoverage(snapshot,
                new[]
                {
                    Selection("M1", "C1", "PP-01"),
                    Selection("M2", "C2", "PP-02")
                }, requireAllCircuits: true, source: _source);

            Assert.Equal(CircuitCoverageState.ReadFailure, report.State);
            Assert.False(report.AllowsFormalSubmit);
            Assert.All(report.Machines,
                machine => Assert.Equal(CircuitCoverageState.ReadFailure, machine.State));
        }

        // ---------------- 命令策略矩阵 ----------------

        [Fact]
        public void StatePolicyMatrix_DistinguishesPassFromUnverifiedAndBlocked()
        {
            Assert.True(Report(CircuitCoverageState.VerifiedPass).AllowsFormalSubmit);
            Assert.False(Report(CircuitCoverageState.IncompleteCircuits).AllowsFormalSubmit);
            Assert.False(Report(CircuitCoverageState.UnknownMachine).AllowsFormalSubmit);
            Assert.False(Report(CircuitCoverageState.ReadFailure).AllowsFormalSubmit);
            Assert.False(Report(CircuitCoverageState.SnapshotStale).AllowsFormalSubmit);
            Assert.True(Report(CircuitCoverageState.NoSnapshot).AllowsFormalSubmit);
            Assert.True(Report(CircuitCoverageState.DisabledBySetting).AllowsFormalSubmit);

            // U1F/U1U 自动 BOQ：只有已通过或关闭设置才自动写；缺回路/未知/读取失败/竞态都不写。
            Assert.True(Report(CircuitCoverageState.VerifiedPass).AllowsAutomaticBoq);
            Assert.True(Report(CircuitCoverageState.DisabledBySetting).AllowsAutomaticBoq);
            Assert.False(Report(CircuitCoverageState.IncompleteCircuits).AllowsAutomaticBoq);
            Assert.False(Report(CircuitCoverageState.UnknownMachine).AllowsAutomaticBoq);
            Assert.False(Report(CircuitCoverageState.ReadFailure).AllowsAutomaticBoq);
            Assert.False(Report(CircuitCoverageState.SnapshotStale).AllowsAutomaticBoq);
            Assert.False(Report(CircuitCoverageState.NoSnapshot).AllowsAutomaticBoq);

            // U1DWG 直接导出：仅已通过或无快照/关闭设置的历史放行；其余进选择窗。
            Assert.True(Report(CircuitCoverageState.VerifiedPass).AllowsDwgExportDirectly);
            Assert.True(Report(CircuitCoverageState.NoSnapshot).AllowsDwgExportDirectly);
            Assert.True(Report(CircuitCoverageState.DisabledBySetting).AllowsDwgExportDirectly);
            Assert.False(Report(CircuitCoverageState.IncompleteCircuits).AllowsDwgExportDirectly);
            Assert.False(Report(CircuitCoverageState.UnknownMachine).AllowsDwgExportDirectly);
            Assert.False(Report(CircuitCoverageState.ReadFailure).AllowsDwgExportDirectly);
            Assert.False(Report(CircuitCoverageState.SnapshotStale).AllowsDwgExportDirectly);

            // 只有快照刷新竞态要求整条命令在写入前中止。
            Assert.True(Report(CircuitCoverageState.SnapshotStale).AbortsBeforeWrite);
            foreach (CircuitCoverageState state in Enum.GetValues(typeof(CircuitCoverageState))
                .Cast<CircuitCoverageState>().Where(value => value != CircuitCoverageState.SnapshotStale))
                Assert.False(Report(state).AbortsBeforeWrite, state.ToString());
        }

        [Fact]
        public void LogDetail_UnverifiedStatesNeverClaimPassed()
        {
            foreach (CircuitCoverageState state in new[]
            {
                CircuitCoverageState.UnknownMachine,
                CircuitCoverageState.NoSnapshot,
                CircuitCoverageState.ReadFailure,
                CircuitCoverageState.SnapshotStale,
                CircuitCoverageState.DisabledBySetting
            })
            {
                string detail = Report(state).LogDetail;
                Assert.StartsWith("整机回路校验=未校验", detail);
                Assert.DoesNotContain("已通过", detail);
            }
            Assert.StartsWith("整机回路校验=未通过（缺回路",
                Report(CircuitCoverageState.IncompleteCircuits).LogDetail);
            Assert.StartsWith("整机回路校验=已通过",
                Report(CircuitCoverageState.VerifiedPass).LogDetail);
        }

        [Fact]
        public void U1sHardGate_BlocksIncompleteUnknownAndReadFailure_AllowsLegacyAndVerified()
        {
            Seed(Row("M1", "C1", "PP-01"), Row("M2", "C2", "PP-02"));
            FillWorkbookSnapshot snapshot = FillWorkbookSnapshot.Load(_source, _store);
            // 测试宿主没有 AutoCAD 程序集/命令行：ctx 传 null，只验证门禁决策与报告；
            // 输出写不出去时 ReportCoverage 仍写文件日志，不影响判定。
            const UNCAD.Cad.CadContext ctx = null;

            // 已校验通过 → 放行。
            Assert.True(FillCoverageGate.EnsureCircuitCoverage(ctx, snapshot, "U1S",
                new[] { Selection("M1", "C1", "PP-01") }, true, out var passed));
            Assert.Equal(CircuitCoverageState.VerifiedPass, passed.State);

            // 缺回路 → 阻止（D-033 硬门禁保持）。
            Assert.False(FillCoverageGate.EnsureCircuitCoverage(ctx, snapshot, "U1S",
                new[] { Selection("M1", "C2", "PP-01") }, true, out var incomplete));
            Assert.Equal(CircuitCoverageState.IncompleteCircuits, incomplete.State);

            // 未知机台 → 阻止；空期望绝不当作通过。
            Assert.False(FillCoverageGate.EnsureCircuitCoverage(ctx, snapshot, "U1S",
                new[] { Selection("M-GHOST", "X1", "PP-09") }, true, out var unknown));
            Assert.Equal(CircuitCoverageState.UnknownMachine, unknown.State);

            // 关闭设置 → 按历史约定放行，但显式未校验。
            Assert.True(FillCoverageGate.EnsureCircuitCoverage(ctx, snapshot, "U1S",
                new[] { Selection("M1", "C2", "PP-01") }, false, out var disabled));
            Assert.Equal(CircuitCoverageState.DisabledBySetting, disabled.State);

            // 无快照（未配置/未刷新）→ 历史约定放行，但显式未校验。
            Assert.True(FillCoverageGate.EnsureCircuitCoverage(ctx, null, "U1S",
                new[] { Selection("M1", "C1", "PP-01") }, true, out var noSnapshot));
            Assert.Equal(CircuitCoverageState.NoSnapshot, noSnapshot.State);

            // 查询异常 → 阻止（正式提交对读取失败不再静默放行）。M1 已缓存，损坏后查 M2。
            File.WriteAllText(_databasePath, "corrupted after M1 cached");
            Assert.False(FillCoverageGate.EnsureCircuitCoverage(ctx, snapshot, "U1S",
                new[] { Selection("M2", "C2", "PP-02") }, true, out var readFailure));
            Assert.Equal(CircuitCoverageState.ReadFailure, readFailure.State);
            Assert.False(readFailure.AllowsFormalSubmit);
        }

        private static CircuitCoverageReport Report(CircuitCoverageState state)
        {
            switch (state)
            {
                case CircuitCoverageState.VerifiedPass:
                    return CircuitCoverageReport.ForMachines("ledger.xlsx",
                        new[]
                        {
                            new CircuitCoverageResult("M1",
                                new[] { "C1" }, new[] { "C1" }, Array.Empty<string>(),
                                CircuitCoverageState.VerifiedPass)
                        });
                case CircuitCoverageState.IncompleteCircuits:
                    return CircuitCoverageReport.ForMachines("ledger.xlsx",
                        new[]
                        {
                            new CircuitCoverageResult("M1",
                                new[] { "C1", "C2" }, new[] { "C1" }, new[] { "C2" },
                                CircuitCoverageState.IncompleteCircuits)
                        });
                case CircuitCoverageState.UnknownMachine:
                    return CircuitCoverageReport.ForMachines("ledger.xlsx",
                        new[]
                        {
                            CircuitCoverageResult.UnknownMachine("M1",
                                new[] { new CircuitSelection { MachineId = "M1", CircuitName = "C1" } },
                                "机台 M1 在机台数据中没有回路（未知机台或台账为空）。")
                        });
                case CircuitCoverageState.NoSnapshot:
                    return CircuitCoverageReport.NoSnapshot("ledger.xlsx",
                        "机台数据尚未刷新到 SQLite。", true);
                case CircuitCoverageState.ReadFailure:
                    return CircuitCoverageReport.ReadFailure("ledger.xlsx",
                        "快照读取失败。");
                case CircuitCoverageState.SnapshotStale:
                    return CircuitCoverageReport.Stale("ledger.xlsx",
                        "机台数据在本次操作期间已刷新或移除。");
                case CircuitCoverageState.DisabledBySetting:
                    return CircuitCoverageReport.Disabled("ledger.xlsx");
                case CircuitCoverageState.UserForcedOutput:
                    return CircuitCoverageReport.ForMachines("ledger.xlsx",
                        new[]
                        {
                            new CircuitCoverageResult("M1",
                                new[] { "C1", "C2" }, new[] { "C1" }, new[] { "C2" },
                                CircuitCoverageState.UserForcedOutput)
                        });
                default:
                    throw new ArgumentOutOfRangeException(nameof(state));
            }
        }

        // ---------------- helpers ----------------

        private void Seed(params MachineRow[] rows)
            => _store.RefreshRows(_source, rows.Select((row, index) =>
            {
                row.SourceRow = index;
                return row;
            }), "hash-1");

        private static MachineRow Row(string machine, string circuit, string upstream)
            => new MachineRow
            {
                MachineId = machine,
                CircuitName = circuit,
                Fr = upstream,
                Cable = "ZB-YJVR-3*2.5"
            };

        private static CircuitSelection Selection(string machine, string circuit,
            string upstream)
            => new CircuitSelection
            {
                MachineId = machine,
                CircuitName = circuit,
                UpstreamId = upstream,
                CircuitKey = CircuitIdentityKey.Of(new MachineRow
                {
                    MachineId = machine,
                    CircuitName = circuit,
                    Fr = upstream
                })
            };
    }
}
