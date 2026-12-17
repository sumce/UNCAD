using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Dwg;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;

namespace UNCAD.CadIntegration
{
#pragma warning disable 618 // AutoCAD 2022 direct Layer/entity access.
    /// <summary>
    /// UNCAD_XLAYOUT_GEOMETRY_SELFTEST（Issue #45）：真实 AutoCAD 2022 上的 XLAYOUT 行为回归。
    /// 合成 DWG 夹具覆盖：重叠/相邻图框、跨框连线、混合模板（当前 + 旧定义）、
    /// 同名多上游（FRAMEINFO）、未选对象、锁定图层；断言：
    ///   - CollectForLayout 收集与身份读取（含同名上游区分、身份键配对）；
    ///   - 选中框排版写入：位置按 placement+origin 落位、未选图框/独立对象/句柄/
    ///     实体数不变、颜色不变；
    ///   - 同一批图框连续 10 次排版：第 2 次起零位移、位置/数量稳定（幂等）；
    ///   - 事务回滚不落盘；锁定图层实体导致写入失败后回滚、解锁后可重试；
    ///   - 记录跨框图元归属，以及 %UNCAD_XLAYOUT_PROBE%=1 时对 XL-001/XL-002/XL-003
    ///     现状（未选重叠框是否被吸收/移动、目标位置碰撞是否有预检）的实测观察
    ///     ——观察项只报告不判定，安全写入路径由 #55 的 UNCAD_XLAYOUT_SELFTEST 另行验证。
    /// 本分支 的完整 XLayoutFeature 写路径含 UI（选择窗口、取点、标签/黄框），
    /// 无法在 Core Console 无头驱动；本自检直接调用其 Core 层（CollectForLayout、
    /// ReadLayoutIdentity、CircuitMatcher、XLayoutLayout.Arrange）并执行与写事务
    /// 同构的 TransformBy + Commit，不声称覆盖 UI/标签/黄框实现。
    /// </summary>
    public sealed class XLayoutSelfTestCommand
    {
        private const string CommandName = "UNCAD_XLAYOUT_GEOMETRY_SELFTEST";
        private const string ResultVariable = "UNCAD_CAD_INTEGRATION_RESULT";
        private const string ReportVariable = "UNCAD_XLAYOUT_SELFTEST_REPORT";
        private const string ProbeVariable = "UNCAD_XLAYOUT_PROBE";
        private const double OriginX = 5000;
        private const double OriginY = 5000;
        private const double Spacing = 1000;

        private static readonly List<string> Report = new List<string>();
        private static readonly List<string> Failures = new List<string>();
        private const double Bx = 7000000;
        private const double By = 7000000;

        [CommandMethod(CommandName)]
        public void Run()
        {
            Report.Clear();
            Failures.Clear();
            string outcome;
            try
            {
                outcome = RunCore();
            }
            catch (System.Exception ex)
            {
                Info("异常: " + ex);
                outcome = "FAIL\r\n" + CommandName + " " + ex;
                foreach (string failure in Failures) Info("  - " + failure);
                Dump();
                WriteResult(outcome);
                return;
            }
            Dump();
            WriteResult(outcome);
        }

        private static string RunCore()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            var ctx = new CadContext(document);
            bool probe = string.Equals((Environment.GetEnvironmentVariable(ProbeVariable)
                ?? "").Trim(), "1", StringComparison.Ordinal);
            Info("=== " + CommandName + " XLAYOUT 行为回归（#45） ===");
            Info("AutoCAD: " + Application.Version);
            Info("探针模式: " + (probe ? "开" : "关"));

            Fixture fixture;
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                fixture = BuildFixture(ctx, transaction);
                transaction.Commit();
            }
            Info("夹具: 图框 F1=" + fixture.F1.Handle + " F2=" + fixture.F2.Handle
                + " F3=" + fixture.F3.Handle + "（重叠） F4=" + fixture.F4.Handle
                + "（旧模板） F5=" + fixture.F5.Handle + " F6=" + fixture.F6.Handle
                + "（同名多上游） F7=" + fixture.F7.Handle + "（锁定层）");
            ObjectId[] allFrames = fixture.AllFrames;
            using (Transaction readTransaction = ctx.Db.TransactionManager.StartTransaction())
            {
                Info("夹具边界: " + string.Join("; ", allFrames.Select(id =>
                {
                    FrameRectangle boundary = FrameRegionCollector.ReadBoundary(
                        readTransaction,
                        (BlockReference)readTransaction.GetObject(id, OpenMode.ForRead));
                    return id.Handle + "=[" + boundary.MinX.ToString("0",
                            CultureInfo.InvariantCulture) + ","
                        + boundary.MinY.ToString("0", CultureInfo.InvariantCulture) + ".."
                        + boundary.MaxX.ToString("0", CultureInfo.InvariantCulture) + ","
                        + boundary.MaxY.ToString("0", CultureInfo.InvariantCulture) + "]";
                })));
                readTransaction.Commit();
            }

            if (probe)
            {
                RunProbe(ctx, fixture, SnapshotAll(ctx));
                Info("=== 探针完成（只报告现状，不产生 PASS/FAIL 判定） ===");
                return "PASS";
            }

            // ---------------- 1) CollectForLayout（重叠/相邻/混合模板） ----------------
            FrameRegionCollection all = FrameRegionCollector.CollectForLayout(ctx, allFrames);
            Check("C1-collect-no-errors", all.Errors.Count == 0,
                "CollectForLayout 无错误（实际 " + all.Errors.Count + " 条"
                + (all.Errors.Count > 0 ? ": " + string.Join("; ", all.Errors) : "") + "）");
            var frameIds = new HashSet<ObjectId>(allFrames);
            var frameGroups = all.Groups.Where(group =>
                frameIds.Contains(group.FrameId)).ToList();
            Check("C2-collect-frames", frameGroups.Count == allFrames.Length,
                "收集到图框分组 " + frameGroups.Count + " 个（期望 " + allFrames.Length
                + "）；全部组 " + all.Groups.Count + " 个");

            // ---------------- 2) 身份读取（含同名多上游） ----------------
            var identities = new Dictionary<string, ExistingFillIdentity>(
                StringComparer.OrdinalIgnoreCase);
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                var definitions = new CadBlockDefinitionReader(transaction);
                foreach (FrameRegionGroup group in all.Groups)
                {
                    try
                    {
                        identities[group.Handle] = FrameIdentityReader
                            .ReadLayoutIdentity(transaction, group, definitions);
                    }
                    catch (System.Exception ex)
                    {
                        identities[group.Handle] = null;
                        Info("  身份读取失败 " + group.Handle + ": " + ex.Message);
                    }
                }
                transaction.Commit();
            }
            string HandleOf(ObjectId frameId) => frameId.Handle.ToString();
            Check("C3-identity-count", identities.Values.All(identity => identity != null),
                "全部图框身份可读（可读 " + identities.Values.Count(identity => identity != null)
                + " / " + identities.Count + "）");
            string hF5 = HandleOf(fixture.F5), hF6 = HandleOf(fixture.F6);
            ExistingFillIdentity id5 = identities.TryGetValue(hF5, out var v5) ? v5 : null;
            ExistingFillIdentity id6 = identities.TryGetValue(hF6, out var v6) ? v6 : null;
            Check("C4-same-name-upstream",
                id5 != null && id6 != null
                && id5.MachineId == "XL-SAME" && id6.MachineId == "XL-SAME"
                && id5.DeviceName == "AC Rack" && id6.DeviceName == "AC Rack"
                && id5.UpstreamId == "3N-PP-01" && id6.UpstreamId == "3N-PP-02"
                && !string.Equals(id5.CircuitKey, id6.CircuitKey, StringComparison.Ordinal),
                "同名多上游身份: F5=" + Describe(id5) + "；F6=" + Describe(id6));

            // ---------------- 3) 配对（同名按身份键） ----------------
            var sameExpected = new List<CircuitSelection>
            {
                new CircuitSelection { MachineId = "XL-SAME", CircuitName = "AC Rack",
                    UpstreamId = "3N-PP-01",
                    CircuitKey = CircuitIdentityKey.Of("XL-SAME", "AC Rack", "3N-PP-01") },
                new CircuitSelection { MachineId = "XL-SAME", CircuitName = "AC Rack",
                    UpstreamId = "3N-PP-02",
                    CircuitKey = CircuitIdentityKey.Of("XL-SAME", "AC Rack", "3N-PP-02") }
            };
            var sameDrawn = new List<CircuitSelection>
            {
                new CircuitSelection { MachineId = id5?.MachineId ?? "",
                    CircuitName = id5?.DeviceName ?? "",
                    UpstreamId = id5?.UpstreamId ?? "",
                    CircuitKey = id5?.CircuitKey ?? "" },
                new CircuitSelection { MachineId = id6?.MachineId ?? "",
                    CircuitName = id6?.DeviceName ?? "",
                    UpstreamId = id6?.UpstreamId ?? "",
                    CircuitKey = id6?.CircuitKey ?? "" }
            };
            CircuitMatchResult sameMatch = CircuitMatcher.Pair("XL-SAME", sameExpected,
                sameDrawn, true);
            Check("C5-same-name-pairing",
                sameMatch.Complete && sameMatch.Pairs.Count == 2
                && sameMatch.Pairs.All(pair => pair.ByKey),
                "同名回路按身份键配对: complete=" + sameMatch.Complete + "，pairs="
                + sameMatch.Pairs.Count + "，byKey="
                + sameMatch.Pairs.Count(pair => pair.ByKey));

            // ---------------- 4) 状态快照 ----------------
            // 写入/幂等测试选中除"锁定层探针 F7"外的全部图框；F3（重叠）也选中，
            // 否则本分支 的 XL-001 会把未选重叠框吸收进 F1 组（由探针单列观察）。
            ObjectId[] selectedFrames =
            {
                fixture.F1, fixture.F2, fixture.F3, fixture.F5, fixture.F6
            };
            Snapshot before = SnapshotAll(ctx);
            var expectedPositions = new Dictionary<ObjectId, Point3d>();
            var unselectedOwned = new HashSet<ObjectId>(allFrames.Where(id =>
                !selectedFrames.Contains(id)));
            Info("初始图框位置: " + DescribeFrames(ctx, allFrames));

            // ---------------- 5) 排版写入（与生产同一套 Core 输出） ----------------
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                var groups = CollectSelected(ctx, transaction, selectedFrames);
                Info("写入组: " + string.Join(" | ", groups.Select(pair =>
                    pair.Key + "=" + string.Join(",", pair.Value.EntityIds.Select(
                        id => id.Handle.ToString())))));
                var items = groups.Select(pair => new XLayoutFrameItem(
                    ReadMachine(transaction, pair.Value),
                    ReadCircuit(transaction, pair.Value),
                    pair.Value.Boundary, pair.Value.Handle)).ToList();
                IReadOnlyList<XLayoutPlacement> placements = XLayoutLayout.Arrange(items,
                    XLayoutArrangeContext.Empty, XLayoutArrangeMode.MachineReadiness, Spacing);
                foreach (XLayoutPlacement placement in placements)
                {
                    FrameRegionGroup group = groups[placement.Item.Handle];
                    expectedPositions[group.FrameId] = before.Positions[group.FrameId]
                        + new Vector3d(placement.TranslationX + OriginX,
                            placement.TranslationY + OriginY, 0);
                    ApplyTranslation(transaction, group,
                        placement.TranslationX + OriginX, placement.TranslationY + OriginY);
                }
                transaction.Commit();
            }
            Snapshot after = SnapshotAll(ctx);
            Check("W1-selected-moved",
                selectedFrames.All(id => Moved(before, after, id)
                    && after.Positions[id].DistanceTo(expectedPositions[id]) <= 0.001),
                "选中图框均按 placement+origin 移动: " + DescribeFrames(ctx, selectedFrames));
            Check("W2-unselected-unchanged",
                unselectedOwned.All(id => Unchanged(before, after, id))
                && fixture.StandaloneIds.All(id => Unchanged(before, after, id)),
                "未选图框（F4 旧模板 / F7 锁定层探针）与框外独立对象位置不变");
            Check("W3-entity-set-stable",
                before.Handles.SetEquals(after.Handles),
                "写入前后实体句柄集合一致（前 " + before.Handles.Count + "，后 "
                + after.Handles.Count + "）");
            Check("W4-colors-unchanged",
                before.Colors.Count == after.Colors.Count
                && before.Colors.All(pair => after.Colors.TryGetValue(pair.Key,
                    out int color) && color == pair.Value),
                "未显式改色：全部实体颜色索引保持（" + before.Colors.Count + " 个实体）");

            // ---------------- 6) 连续 10 次同批排版：幂等 ----------------
            int stableChanges = 0;
            for (int run = 1; run <= 10; run++)
            {
                using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
                {
                    var groups = CollectSelected(ctx, transaction, selectedFrames);
                    var items = groups.Select(pair => new XLayoutFrameItem(
                        ReadMachine(transaction, pair.Value),
                        ReadCircuit(transaction, pair.Value),
                        pair.Value.Boundary, pair.Value.Handle)).ToList();
                    IReadOnlyList<XLayoutPlacement> placements = XLayoutLayout.Arrange(items,
                        XLayoutArrangeContext.Empty, XLayoutArrangeMode.MachineReadiness,
                        Spacing);
                    foreach (XLayoutPlacement placement in placements)
                    {
                        FrameRegionGroup group = groups[placement.Item.Handle];
                        ApplyTranslation(transaction, group,
                            placement.TranslationX + OriginX,
                            placement.TranslationY + OriginY);
                    }
                    transaction.Commit();
                }
                Snapshot current = SnapshotAll(ctx);
                if (!current.Handles.SetEquals(after.Handles)
                    || selectedFrames.Any(id => !Unchanged(after, current, id)))
                    stableChanges++;
            }
            Snapshot afterTen = SnapshotAll(ctx);
            Check("R1-repeat10-idempotent",
                stableChanges == 0 && afterTen.Handles.SetEquals(after.Handles)
                && selectedFrames.All(id => Unchanged(after, afterTen, id)),
                "同批图框连续 10 次排版：位置漂移次数 " + stableChanges
                + "；句柄/位置稳定");

            // ---------------- 7) 事务回滚不落盘 ----------------
            Snapshot beforeRollback = SnapshotAll(ctx);
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                FrameRegionGroup group = CollectSelected(ctx, transaction,
                    new[] { fixture.F1 })[HandleOf(fixture.F1)];
                ApplyTranslation(transaction, group, 12345, 6789);
                // 不 Commit：Dispose 触发回滚。
            }
            Snapshot afterRollback = SnapshotAll(ctx);
            Check("R2-transaction-rollback",
                Unchanged(beforeRollback, afterRollback, fixture.F1)
                && beforeRollback.Handles.SetEquals(afterRollback.Handles),
                "未提交事务回滚：F1 位置与实体集合不变");

            // ---------------- 8) 锁定图层失败 -> 回滚 -> 解锁重试 ----------------
            string lockedLayer = "XL_LOCKED";
            Snapshot beforeLocked = SnapshotAll(ctx);
            string lockedError = "";
            try
            {
                using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
                {
                    FrameRegionGroup group = CollectSelected(ctx, transaction,
                        new[] { fixture.F7 })[HandleOf(fixture.F7)];
                    Check("L1-locked-entity-owned",
                        group.EntityIds.Any(id => id == fixture.LockedLine),
                        "锁定图层实体被归入 F7（框内对象）");
                    ApplyTranslation(transaction, group, 2000, 3000);
                    transaction.Commit();
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
                when (ex.ErrorStatus == ErrorStatus.OnLockedLayer)
            {
                lockedError = ex.Message;
            }
            Snapshot afterLocked = SnapshotAll(ctx);
            Check("L2-locked-write-fails-and-rolls-back", lockedError.Length > 0
                && Unchanged(beforeLocked, afterLocked, fixture.F7)
                && Unchanged(beforeLocked, afterLocked, fixture.LockedLine)
                && beforeLocked.Handles.SetEquals(afterLocked.Handles),
                "锁定层实体写入失败（" + lockedError + "）且 F7/锁定线位置与实体集合保持");
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                LayerTable layers = (LayerTable)transaction.GetObject(ctx.Db.LayerTableId,
                    OpenMode.ForRead);
                if (layers.Has(lockedLayer))
                {
                    LayerTableRecord layer = (LayerTableRecord)transaction.GetObject(
                        layers[lockedLayer], OpenMode.ForWrite);
                    layer.IsLocked = false;
                }
                transaction.Commit();
            }
            string retryError = "";
            try
            {
                using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
                {
                    FrameRegionGroup group = CollectSelected(ctx, transaction,
                        new[] { fixture.F7 })[HandleOf(fixture.F7)];
                    ApplyTranslation(transaction, group, 2000, 3000);
                    transaction.Commit();
                }
            }
            catch (System.Exception ex)
            {
                retryError = ex.Message;
            }
            Snapshot afterRetry = SnapshotAll(ctx);
            Check("L3-unlock-retry-succeeds", retryError.Length == 0
                && Moved(afterLocked, afterRetry, fixture.F7)
                && Moved(afterLocked, afterRetry, fixture.LockedLine),
                "解锁后重试成功" + (retryError.Length > 0 ? "（失败: " + retryError + "）" : ""));

            // ---------------- 9) 共享采集器观察项（不判定） ----------------
            string crossOwner = "";
            foreach (FrameRegionGroup group in all.Groups)
                if (group.EntityIds.Contains(fixture.CrossLine))
                    crossOwner = group.Handle;
            Info("观察: 跨框连线 " + fixture.CrossLine.Handle + " 归属组="
                + (crossOwner.Length == 0 ? "<未归属>" : crossOwner));
            Info("观察: 设置 %UNCAD_XLAYOUT_PROBE%=1 可复测 XL-001/XL-002/XL-003 现状");

            if (Failures.Count == 0)
            {
                Info("=== 结果: PASS（" + Report.Count(line => line.StartsWith("PASS ",
                    StringComparison.Ordinal)) + " 条断言通过） ===");
                return "PASS";
            }
            Info("=== 结果: FAIL（" + Failures.Count + " 条断言失败） ===");
            foreach (string failure in Failures) Info("  - " + failure);
            return "FAIL\r\n" + CommandName + ": " + string.Join(" | ", Failures);
        }

        // ------------------------------------------------------------------ probe

        /// <summary>
        /// XL-001/XL-002/XL-003 现状探针：仅 F1 选中（F3 重叠 F1），观察
        /// CollectForLayout 是否把未选 F3 吸收进 F1 组/移动，以及目标位置碰撞
        /// 直接平移的结果。此处未调用安全移动计划，不能用于判断生产路径的碰撞保护。
        /// </summary>
        private static void RunProbe(CadContext ctx, Fixture fixture, Snapshot before)
        {
            Info("--- 探针 XL-001/XL-002/XL-003（现状观察，不判定） ---");
            string f1Handle = fixture.F1.Handle.ToString();
            ObjectId[] onlyF1 = { fixture.F1 };
            FrameRegionCollection probe = FrameRegionCollector.CollectForLayout(ctx, onlyF1);
            FrameRegionGroup f1Group = probe.Groups.FirstOrDefault(group =>
                string.Equals(group.Handle, f1Handle, StringComparison.OrdinalIgnoreCase));
            bool absorbed = f1Group != null && f1Group.EntityIds.Contains(fixture.F3);
            Info("XL-001a 只选 F1 时 CollectForLayout 返回组=" + probe.Groups.Count
                + "，错误=" + probe.Errors.Count + "；未选 F3 被吸收进 F1 组="
                + (absorbed ? "是" : "否"));
            Info("XL-001b F1 组实体句柄: " + (f1Group == null ? "<无>"
                : string.Join(",", f1Group.EntityIds.Select(id => id.Handle.ToString()))));
            if (f1Group != null)
            {
                using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
                {
                    var item = new XLayoutFrameItem(
                        ReadMachine(transaction, f1Group),
                        ReadCircuit(transaction, f1Group),
                        f1Group.Boundary, f1Group.Handle);
                    IReadOnlyList<XLayoutPlacement> placements = XLayoutLayout.Arrange(
                        new[] { item }, XLayoutArrangeContext.Empty,
                        XLayoutArrangeMode.MachineReadiness, Spacing);
                    foreach (XLayoutPlacement placement in placements)
                        ApplyTranslation(transaction, f1Group,
                            placement.TranslationX + OriginX,
                            placement.TranslationY + OriginY);
                    transaction.Commit();
                }
            }
            Snapshot afterProbe = SnapshotAll(ctx);
            Info("XL-001c 只选 F1 排版后 F3 是否移动="
                + (Moved(before, afterProbe, fixture.F3) ? "是（未选图框被移动）" : "否"));
            Info("XL-001d F1 位置: " + DescribePosition(ctx, fixture.F1)
                + "；F3 位置: " + DescribePosition(ctx, fixture.F3));
            Info("XL-003a 跨框连线归属: " + (f1Group != null
                && f1Group.EntityIds.Contains(fixture.CrossLine) ? "F1 组" : "非 F1 组")
                + "；连线位置是否随 F1 移动="
                + (Moved(before, afterProbe, fixture.CrossLine) ? "是" : "否"));

            // XL-002：把 F1 排到 F4 当前所在区域，示范直接写入的几何效果。
            Snapshot beforeCollision = SnapshotAll(ctx);
            Point3d f4Position = ReadPosition(ctx, fixture.F4);
            Point3d f1Position = ReadPosition(ctx, fixture.F1);
            double dx = f4Position.X - f1Position.X;
            double dy = f4Position.Y - f1Position.Y;
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                FrameRegionGroup group = CollectSelected(ctx, transaction,
                    new[] { fixture.F1 })[f1Handle];
                ApplyTranslation(transaction, group, dx, dy);
                transaction.Commit();
            }
            Snapshot afterCollision = SnapshotAll(ctx);
            Info("XL-002a 将 F1 移到静止 F4 位置（位移 " + dx.ToString("0",
                    CultureInfo.InvariantCulture) + "," + dy.ToString("0",
                    CultureInfo.InvariantCulture) + "）直接写入完成="
                + Moved(beforeCollision, afterCollision, fixture.F1)
                + "；F4 位置被覆盖=" + (ReadPosition(ctx, fixture.F1)
                    .DistanceTo(ReadPosition(ctx, fixture.F4)) < 1 ? "是" : "否"));
        }

        // ---------------------------------------------------------------- fixture

        private sealed class Fixture
        {
            public ObjectId F1, F2, F3, F4, F5, F6, F7;
            public ObjectId CrossLine, CrossLabel;
            public ObjectId StandaloneLine, StandaloneText, StandaloneInsert;
            public ObjectId LockedLine;
            public ObjectId[] StandaloneIds => new[]
            {
                StandaloneLine, StandaloneText, StandaloneInsert
            };
            public ObjectId[] AllFrames => new[] { F1, F2, F3, F4, F5, F6, F7 };
        }

        private static Fixture BuildFixture(CadContext ctx, Transaction transaction)
        {
            Database db = ctx.Db;
            ObjectId current = XLayoutFixtureBuilder.EnsureCurrentDefinition(ctx, transaction);
            ObjectId legacy = XLayoutFixtureBuilder.EnsureLegacyDefinition(ctx, transaction);
            var fixture = new Fixture();
            fixture.F1 = XLayoutFixtureBuilder.InsertFrame(ctx, transaction, current,
                new Point3d(Bx, By, 0), "XL-A", "C-01");
            // The current template's border is larger than 84x59.4k and extends
            // downward/rightward from the insertion point; measure it instead of guessing.
            FrameRectangle probe = FrameRegionCollector.ReadBoundary(transaction,
                (BlockReference)transaction.GetObject(fixture.F1, OpenMode.ForRead));
            double width = probe.Width;
            double height = probe.Height;
            fixture.F2 = XLayoutFixtureBuilder.InsertFrame(ctx, transaction, current,
                new Point3d(Bx + width + 2000, By, 0), "XL-A", "C-02");
            fixture.F3 = XLayoutFixtureBuilder.InsertFrame(ctx, transaction, current,
                new Point3d(Bx - 40000, By, 0), "XL-A", "C-03");   // overlaps F1
            fixture.F4 = XLayoutFixtureBuilder.InsertFrame(ctx, transaction, legacy,
                new Point3d(Bx, By - height - 20000 - 59400, 0), "XL-B", "L-01");
            fixture.F5 = XLayoutFixtureBuilder.InsertFrame(ctx, transaction, current,
                new Point3d(Bx + 3 * width, By, 0), "XL-SAME", "AC Rack", "3N-PP-01");
            fixture.F6 = XLayoutFixtureBuilder.InsertFrame(ctx, transaction, current,
                new Point3d(Bx + 4 * width + 10000, By, 0), "XL-SAME", "AC Rack",
                "3N-PP-02");
            double f7x = Bx + 3 * width;
            double f7y = By - 3 * height - 20000;
            fixture.F7 = XLayoutFixtureBuilder.InsertFrame(ctx, transaction, current,
                new Point3d(f7x, f7y, 0), "XL-F", "LOCK-01");

            // Cross-frame connection: line starts inside F1 and ends inside F2.
            fixture.CrossLine = ctx.AddToCurrentSpace(transaction, new Line(
                new Point3d(Bx + 20000, By - 20000, 0),
                new Point3d(Bx + width + 22000, By - 20000, 0)));
            fixture.CrossLabel = ctx.AddToCurrentSpace(transaction, new DBText
            {
                Position = new Point3d(Bx + 20000, By - 18000, 0),
                Height = 500,
                TextString = "3000mm"
            });

            // Standalone objects far outside every frame (must never move).
            double standaloneX = Bx + 7 * width;
            fixture.StandaloneLine = ctx.AddToCurrentSpace(transaction, new Line(
                new Point3d(standaloneX, By, 0),
                new Point3d(standaloneX + 5000, By, 0)));
            fixture.StandaloneText = ctx.AddToCurrentSpace(transaction, new DBText
            {
                Position = new Point3d(standaloneX, By - 5000, 0),
                Height = 500,
                TextString = "UNSELECTED"
            });
            BlockTable blocks = (BlockTable)transaction.GetObject(db.BlockTableId,
                OpenMode.ForWrite);
            var mark = new BlockTableRecord { Name = "XL_MARK" };
            ObjectId markId = blocks.Add(mark);
            transaction.AddNewlyCreatedDBObject(mark, true);
            var circle = new Circle(new Point3d(0, 0, 0), new Vector3d(0, 0, 1), 500);
            mark.AppendEntity(circle);
            transaction.AddNewlyCreatedDBObject(circle, true);
            fixture.StandaloneInsert = ctx.AddToCurrentSpace(transaction,
                new BlockReference(new Point3d(standaloneX + 10000, By, 0), markId));

            // Locked layer + entity inside F7.
            LayerTable layers = (LayerTable)transaction.GetObject(db.LayerTableId,
                OpenMode.ForWrite);
            const string lockedLayer = "XL_LOCKED";
            if (!layers.Has(lockedLayer))
            {
                var layer = new LayerTableRecord { Name = lockedLayer };
                layers.Add(layer);
                transaction.AddNewlyCreatedDBObject(layer, true);
            }
            LayerTableRecord locked = (LayerTableRecord)transaction.GetObject(
                layers[lockedLayer], OpenMode.ForWrite);
            locked.IsLocked = true;
            var lockedLine = new Line(
                new Point3d(f7x + 20000, f7y - 20000, 0),
                new Point3d(f7x + 40000, f7y - 20000, 0))
            {
                Layer = lockedLayer
            };
            fixture.LockedLine = ctx.AddToCurrentSpace(transaction, lockedLine);
            return fixture;
        }

        // ------------------------------------------------------- layout simulation

        private static Dictionary<string, FrameRegionGroup> CollectSelected(CadContext ctx,
            Transaction transaction, ObjectId[] frameIds)
        {
            FrameRegionCollection collection = FrameRegionCollector.CollectForLayout(ctx,
                frameIds);
            if (collection.Errors.Count > 0)
                throw new InvalidOperationException("CollectForLayout 错误: "
                    + string.Join("; ", collection.Errors));
            var wanted = new HashSet<string>(frameIds.Select(id => id.Handle.ToString()),
                StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<string, FrameRegionGroup>(
                StringComparer.OrdinalIgnoreCase);
            foreach (FrameRegionGroup group in collection.Groups)
                if (wanted.Contains(group.Handle)) result[group.Handle] = group;
            if (result.Count != frameIds.Length)
                throw new InvalidOperationException("未能收集全部选中图框: "
                    + result.Count + " / " + frameIds.Length);
            return result;
        }

        private static string ReadMachine(Transaction transaction, FrameRegionGroup group)
        {
            BlockReference frame = transaction.GetObject(group.FrameId, OpenMode.ForRead,
                true) as BlockReference;
            return ReadAttribute(transaction, frame, FrameBlockFiller.TagPower)
                .Replace("-POWER", "").Trim();
        }

        private static string ReadCircuit(Transaction transaction, FrameRegionGroup group)
        {
            BlockReference frame = transaction.GetObject(group.FrameId, OpenMode.ForRead,
                true) as BlockReference;
            string composite = ReadAttribute(transaction, frame,
                FrameBlockFiller.TagDevice);
            string machine = ReadMachine(transaction, group);
            return composite.StartsWith(machine + "-", StringComparison.OrdinalIgnoreCase)
                ? composite.Substring(machine.Length + 1).Trim() : composite;
        }

        private static string ReadAttribute(Transaction transaction, BlockReference block,
            string tag)
        {
            if (block == null) return "";
            foreach (ObjectId id in block.AttributeCollection)
            {
                AttributeReference attribute = transaction.GetObject(id, OpenMode.ForRead,
                    true) as AttributeReference;
                if (attribute != null && string.Equals(attribute.Tag, tag,
                    StringComparison.OrdinalIgnoreCase))
                    return attribute.TextString ?? "";
            }
            return "";
        }

        private static void ApplyTranslation(Transaction transaction,
            FrameRegionGroup group, double x, double y)
        {
            var displacement = new Vector3d(x, y, 0);
            foreach (ObjectId id in group.EntityIds)
            {
                Entity entity = transaction.GetObject(id, OpenMode.ForWrite, true)
                    as Entity;
                if (entity == null) continue;
                entity.TransformBy(Matrix3d.Displacement(displacement));
            }
        }

        // -------------------------------------------------------------- snapshots

        private sealed class Snapshot
        {
            public HashSet<ObjectId> Handles = new HashSet<ObjectId>();
            public Dictionary<ObjectId, Point3d> Positions = new Dictionary<ObjectId, Point3d>();
            public Dictionary<ObjectId, int> Colors = new Dictionary<ObjectId, int>();
        }

        private static Snapshot SnapshotAll(CadContext ctx)
        {
            var snapshot = new Snapshot();
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(
                    ctx.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space.Cast<ObjectId>())
                {
                    DBObject item = transaction.GetObject(id, OpenMode.ForRead, true);
                    snapshot.Handles.Add(id);
                    if (item is Entity entity)
                    {
                        snapshot.Colors[id] = entity.ColorIndex;
                        Point3d? position = PrimaryPosition(transaction, entity);
                        if (position.HasValue) snapshot.Positions[id] = position.Value;
                    }
                }
                transaction.Commit();
            }
            return snapshot;
        }

        private static Point3d? PrimaryPosition(Transaction transaction, Entity entity)
        {
            if (entity is BlockReference block) return block.Position;
            if (entity is Line line) return line.StartPoint;
            if (entity is DBText text) return text.Position;
            if (entity is Table table) return table.Position;
            if (entity is Circle circle) return circle.Center;
            return null;
        }

        private static bool Moved(Snapshot before, Snapshot after, ObjectId id)
        {
            if (!before.Positions.TryGetValue(id, out Point3d oldPosition)
                || !after.Positions.TryGetValue(id, out Point3d newPosition))
                return false;
            return oldPosition.DistanceTo(newPosition) > 0.001;
        }

        private static bool Unchanged(Snapshot before, Snapshot after, ObjectId id)
        {
            if (!before.Positions.TryGetValue(id, out Point3d oldPosition)
                || !after.Positions.TryGetValue(id, out Point3d newPosition))
                return false;
            return oldPosition.DistanceTo(newPosition) <= 0.001;
        }

        private static Point3d ReadPosition(CadContext ctx, ObjectId id)
        {
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                DBObject item = transaction.GetObject(id, OpenMode.ForRead, true);
                Point3d? position = item is Entity entity
                    ? PrimaryPosition(transaction, entity) : null;
                transaction.Commit();
                return position ?? Point3d.Origin;
            }
        }

        private static string DescribePosition(CadContext ctx, ObjectId id)
        {
            Point3d p = ReadPosition(ctx, id);
            return "(" + p.X.ToString("0.##", CultureInfo.InvariantCulture) + ", "
                + p.Y.ToString("0.##", CultureInfo.InvariantCulture) + ")";
        }

        private static string DescribeFrames(CadContext ctx, IEnumerable<ObjectId> frames)
            => string.Join("; ", frames.Select(id => id.Handle + "@" + DescribePosition(ctx, id)));

        private static string Describe(ExistingFillIdentity identity)
            => identity == null ? "<null>"
                : identity.MachineId + "/" + identity.DeviceName + "/"
                    + (identity.UpstreamId ?? "") + "/" + (identity.CircuitKey ?? "");

        // ---------------------------------------------------------------- helpers

        private static void Check(string id, bool condition, string detail)
        {
            string line = (condition ? "PASS " : "FAIL ") + id + " — " + detail;
            Info(line);
            if (!condition) Failures.Add(id + " — " + detail);
        }

        private static void Info(string line)
        {
            Report.Add(line);
            try
            {
                Application.DocumentManager.MdiActiveDocument?.Editor
                    .WriteMessage("\n" + line);
            }
            catch
            {
            }
        }

        private static void Dump()
        {
            string path = (Environment.GetEnvironmentVariable(ReportVariable) ?? "").Trim();
            if (path.Length == 0)
                path = Path.Combine(Path.GetTempPath(), "uncad-xlayout-selftest-report.txt");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                File.WriteAllLines(path, Report, Encoding.UTF8);
            }
            catch
            {
            }
        }

        private static void WriteResult(string text)
        {
            string path = Environment.GetEnvironmentVariable(ResultVariable);
            try
            {
                if (!string.IsNullOrWhiteSpace(path)) File.WriteAllText(path, text);
            }
            catch
            {
            }
            Info(CommandName + ":" + (text == "PASS" ? "PASS" : "FAIL"));
        }
    }
#pragma warning restore 618
}
