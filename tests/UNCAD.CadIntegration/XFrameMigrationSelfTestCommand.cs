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
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;
using UNCAD.Features.Fill;

namespace UNCAD.CadIntegration
{
#pragma warning disable 618 // AutoCAD 2022 direct Table access matches the production writer.
    /// <summary>
    /// UNCAD_XFRAME_SELFTEST（Issue #38）——按当前受认可的迁移契约重写：
    ///   1) 已有用户 BOQ 表必须保留：同一句柄、不删除、不改变行列数/行高/列宽/位置/单元格内容；
    ///   2) 只有选集缺表时才从模板克隆 BOQ 表/制图信息表（缺什么补什么）；
    ///   3) 旧图框身份迁移：旧定义（frame_20260812 / xframe_v2 / xframe）升级为
    ///      FRAME_20261119，插入变换不变；新定义已有的属性值保留，新属性补齐，
    ///      新定义没有的旧属性（FRAMEINFO_JSON / BRIDGE_FRAME_INFO）移除；
    ///      PROJECT_NAME 自定义值保留，缺失/占位值（POWER）回落默认名；
    ///   4) 制图信息写入：默认模板写「楼层」「日期」，其余列保留手工值，
    ///      写后不改表尺寸/位置；写入目标同时覆盖保留表和克隆表。
    /// 迁移与写入在临时图纸副本里程序化构造夹具（不依赖客户图纸），真实 AutoCAD 2022
    /// 运行；断言逐条写 %UNCAD_XFRAME_SELFTEST_REPORT% 并在控制台输出。
    ///
    /// 失败路径自证：%UNCAD_XFRAME_SELFTEST_SABOTAGE% 可设
    ///   StaleRule         —— 追加旧断言（既有 BOQ 表必须被替换/删除）；应 FAIL，复现 Issue #38。
    ///   DropAttributeValue—— 迁移后清掉保留属性值；属性保留断言应 FAIL。
    ///   SkipInfoWrite     —— 跳过制图信息写入；写入断言应 FAIL。
    ///   ResizeTable       —— 写后改列宽；尺寸不变断言应 FAIL。
    ///   MoveTable         —— 迁移后平移既有 BOQ 表；位置不变断言应 FAIL。
    /// 仅用于验证断言可失败，不是修复/绕过开关。
    /// </summary>
    public sealed class XFrameMigrationSelfTestCommand
    {
        private const string CommandName = "UNCAD_XFRAME_SELFTEST";
        private const string ResultVariable = "UNCAD_CAD_INTEGRATION_RESULT";
        private const string ReportVariable = "UNCAD_XFRAME_SELFTEST_REPORT";
        private const string SabotageVariable = "UNCAD_XFRAME_SELFTEST_SABOTAGE";

        private const string LegacyA = FrameRegionCollector.SupportedFrameName;
        private const string LegacyB = FrameRegionCollector.XFrameV2Name;
        private const string LegacyC = FrameRegionCollector.XFrameName;
        private const string StaleJsonTag = "FRAMEINFO_JSON";
        private const string StaleBridgeTag = "BRIDGE_FRAME_INFO";
        private const string ProjectNameTag = XFrameMigrationService.ProjectNameTag;

        private static readonly List<string> Report = new List<string>();
        private static readonly List<string> Failures = new List<string>();
        private static string _stage = "init";
        private static string _sabotage = "";

        [CommandMethod(CommandName)]
        public void Run()
        {
            string outcome;
            try
            {
                outcome = RunCore();
            }
            catch (System.Exception ex)
            {
                Info("异常[" + _stage + "]: " + ex);
                outcome = "FAIL\r\n" + CommandName + " [" + _stage + "] " + ex;
            }
            finally
            {
                Dump();
            }
            WriteResult(outcome);
        }

        private static string RunCore()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            var ctx = new CadContext(document);
            _sabotage = (Environment.GetEnvironmentVariable(SabotageVariable) ?? "").Trim();
            if (_sabotage.Length > 0 && !new[]
                {
                    "StaleRule", "DropAttributeValue", "SkipInfoWrite", "ResizeTable",
                    "MoveTable"
                }.Contains(_sabotage, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("未识别的破坏模式 " + _sabotage
                    + "（可用 StaleRule / DropAttributeValue / SkipInfoWrite / ResizeTable / MoveTable）");

            Info("=== " + CommandName + " 图框迁移自检（#38 当前契约） ===");
            Info("机器: " + Environment.MachineName + "；OS: " + Environment.OSVersion
                + "；AutoCAD: " + Application.Version);
            Info("图纸: " + document.Name);
            Info("破坏模式: " + (_sabotage.Length == 0 ? "无（正常判定）" : _sabotage));
            Info("覆盖层级: Features.XFrameMigrationService.Migrate + CadDrawingInfoTableWriter.Write；"
                + "不含 UI / BOQ Excel 输出。");

            _stage = "template layout";
            TemplateLayout template = ReadTemplateLayout();

            _stage = "build fixture";
            Fixture fixture;
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                fixture = BuildFixture(ctx, transaction, template);
                transaction.Commit();
            }
            Info("");
            Info("=== 夹具 ===");
            Info("  旧图框 A（" + LegacyA + "，带既有 BOQ 表 + 既有制图信息表）→ "
                + fixture.FrameA.Handle);
            Info("  旧图框 B（" + LegacyB + "，无表，缺表克隆路径）→ " + fixture.FrameB.Handle);
            Info("  旧图框 C（" + LegacyC + "，事务回滚路径）→ " + fixture.FrameC.Handle);
            Info("  既有 BOQ 表 → " + fixture.BoqA.Handle + "（" + fixture.BoqSnapshot.Rows
                + " 行 × " + fixture.BoqSnapshot.Columns + " 列）");
            Info("  既有制图信息表 → " + fixture.InfoA.Handle);
            Info("  模板表位置: BOQ " + Describe(template.BoqPosition)
                + "；制图信息 " + Describe(template.InfoPosition));
            Info("  模板表几何: BOQ " + template.BoqSnapshot.Describe()
                + "；制图信息 " + template.InfoSnapshot.Describe());

            _stage = "fixture assertions";
            Check("F0-legacy-fixture", fixture.LegacyBeforeA && fixture.LegacyBeforeB
                && fixture.LegacyBeforeC,
                "迁移前三张图框都被 IsLegacyFrame 识别为旧图框");
            Check("F1-existing-table-layout", fixture.BoqSnapshot.Rows == 13
                && fixture.BoqSnapshot.Columns == 6
                && !fixture.BoqIsInfo && fixture.InfoIsCurrent,
                "夹具既有 BOQ 表为 13×6 普通清单表；既有制图信息表为当前 6 列布局");

            // ---------------- 迁移：A（有表）与 B（缺表）在同一事务 ----------------
            _stage = "migration";
            FillSelection selectionA = new FillSelection
            {
                SourceIds = new[] { fixture.FrameA, fixture.BoqA, fixture.InfoA },
                FrameBlockIds = new[] { fixture.FrameA },
                TableIds = new[] { fixture.BoqA },
                DrawingInfoTableIds = new[] { fixture.InfoA }
            };
            var selectionB = new FillSelection
            {
                SourceIds = new[] { fixture.FrameB },
                FrameBlockIds = new[] { fixture.FrameB },
                TableIds = Array.Empty<ObjectId>(),
                DrawingInfoTableIds = Array.Empty<ObjectId>()
            };
            XFrameMigrationResult result;
            HashSet<ObjectId> tablesBefore = fixture.TableHandlesBefore;
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                result = XFrameMigrationService.Migrate(ctx, transaction, new[] { selectionA, selectionB });

                if (_sabotage == "DropAttributeValue")
                {
                    // 人为模拟"迁移丢属性值"的回归。
                    SetAttribute(transaction, fixture.FrameA, FrameBlockFiller.TagDevice, "");
                }
                if (_sabotage == "MoveTable")
                {
                    // 人为模拟"迁移乱动既有用户表"的回归。
                    Table moved = (Table)transaction.GetObject(fixture.BoqA, OpenMode.ForWrite, true);
                    moved.Position = new Point3d(moved.Position.X + 1000, moved.Position.Y, 0);
                }

                Check("M1-migration-counts", result.Frames == 2 && result.BoqTables == 1
                    && result.DrawingInfoTables == 1,
                    "迁移计数: 图框=" + result.Frames + "（期望 2），新克隆 BOQ 表="
                    + result.BoqTables + "（期望 1，仅 B），新克隆制图信息表="
                    + result.DrawingInfoTables + "（期望 1，仅 B）");

                string definitionA = DefinitionName(transaction, fixture.FrameA);
                string definitionB = DefinitionName(transaction, fixture.FrameB);
                Dictionary<string, string> afterA = Attributes(transaction, fixture.FrameA);
                Dictionary<string, string> afterB = Attributes(transaction, fixture.FrameB);

                // ---- 图框身份与插入变换 ----
                Check("M2-frame-identity", definitionA == FrameRegionCollector.CurrentFrameName
                    && definitionB == FrameRegionCollector.CurrentFrameName
                    && !FrameRegionCollector.IsLegacyFrame(transaction,
                        (BlockReference)transaction.GetObject(fixture.FrameA, OpenMode.ForRead))
                    && !FrameRegionCollector.IsLegacyFrame(transaction,
                        (BlockReference)transaction.GetObject(fixture.FrameB, OpenMode.ForRead)),
                    "A/B 定义均升级为 " + FrameRegionCollector.CurrentFrameName + "（实际 "
                    + definitionA + " / " + definitionB + "），且不再是旧图框");
                Check("M3-frame-transform", TransformUnchanged(transaction, fixture.FrameA,
                        fixture.TransformA) && TransformUnchanged(transaction, fixture.FrameB,
                        fixture.TransformB),
                    "A/B 图框插入点与块变换在迁移中不变");

                // ---- A：有既有表，属性保留/补齐/清理 ----
                Check("M4-attributes-preserved-A",
                    AttributeEquals(afterA, fixture.BeforeA, FrameBlockFiller.TagDevice)
                    && AttributeEquals(afterA, fixture.BeforeA, FrameBlockFiller.TagPower)
                    && AttributeEquals(afterA, fixture.BeforeA, FrameBlockFiller.TagCable)
                    && AttributeEquals(afterA, fixture.BeforeA, ProjectNameTag),
                    "A 保留 MACHINEID-DEVICE/POWER、CABLE_INFO 与自定义 PROJECT_NAME："
                    + DescribeAttribute(afterA, fixture.BeforeA, FrameBlockFiller.TagDevice)
                    + "；" + DescribeAttribute(afterA, fixture.BeforeA, ProjectNameTag));
                string[] definitionTags = DefinitionTags(transaction, fixture.FrameA);
                Check("M5-attributes-added-A",
                    afterA.ContainsKey(FrameBlockFiller.TagInfo2)
                    && afterA.ContainsKey(FrameInfoJsonBlockWriter.FrameInfoTag)
                    && definitionTags.Contains(FrameBlockFiller.TagInfo2,
                        StringComparer.OrdinalIgnoreCase)
                    && definitionTags.Contains(FrameInfoJsonBlockWriter.FrameInfoTag,
                        StringComparer.OrdinalIgnoreCase),
                    "A 补齐新定义属性 INFO2/FRAMEINFO（新定义标签: "
                    + string.Join(", ", definitionTags) + "）");
                Check("M6-stale-attributes-removed-A",
                    !afterA.ContainsKey(StaleJsonTag) && !afterA.ContainsKey(StaleBridgeTag)
                    && afterA.Keys.All(tag => definitionTags.Contains(tag,
                        StringComparer.OrdinalIgnoreCase)),
                    "A 移除 FRAMEINFO_JSON/BRIDGE_FRAME_INFO 且不出现新定义外属性（实际属性: "
                    + string.Join(", ", afterA.Keys) + "）");

                // ---- B：缺表；属性同样迁移，PROJECT_NAME 回落默认 ----
                Check("M7-attributes-B",
                    AttributeEquals(afterB, fixture.BeforeB, FrameBlockFiller.TagDevice)
                    && AttributeEquals(afterB, fixture.BeforeB, FrameBlockFiller.TagPower)
                    && AttributeEquals(afterB, fixture.BeforeB, FrameBlockFiller.TagCable)
                    && afterB.TryGetValue(ProjectNameTag, out string projectB)
                    && projectB == XFrameMigrationService.DefaultProjectName
                    && afterB.ContainsKey(FrameBlockFiller.TagInfo2)
                    && afterB.ContainsKey(FrameInfoJsonBlockWriter.FrameInfoTag)
                    && !afterB.ContainsKey(StaleBridgeTag) && !afterB.ContainsKey(StaleJsonTag),
                    "B 属性值保留、缺失属性补齐、旧属性移除；PROJECT_NAME="
                    + (afterB.TryGetValue(ProjectNameTag, out string actualProjectB)
                        ? actualProjectB : "<缺失>") + "（期望默认名）");

                // ---- 既有用户 BOQ 表：必须原样保留 ----
                Table oldBoq = transaction.GetObject(fixture.BoqA, OpenMode.ForRead, true) as Table;
                bool oldBoqAlive = oldBoq != null && !oldBoq.IsErased;
                Check("M8-existing-boq-retained",
                    selectionA.TableIds.Length == 1
                    && selectionA.TableIds[0] == fixture.BoqA
                    && oldBoqAlive
                    && selectionA.SourceIds.Contains(fixture.BoqA)
                    && !selectionA.SourceIds.Contains(selectionB.TableIds.FirstOrDefault()),
                    "既有 BOQ 表保留同一句柄 " + fixture.BoqA.Handle + "（选集 " + selectionA.TableIds.Length
                    + " 个，未误删、未被克隆表替换）");
                if (oldBoqAlive)
                {
                    string boqMismatch = fixture.BoqSnapshot.Compare(oldBoq);
                    Check("M9-existing-boq-geometry", boqMismatch == null,
                        "既有 BOQ 表行列几何/位置/全部单元格内容不变" + (boqMismatch == null ? ""
                            : "（差异: " + boqMismatch + "）"));
                }
                else
                {
                    Check("M9-existing-boq-geometry", false, "既有 BOQ 表已被删除，无法比对几何");
                }

                // ---- 既有制图信息表：保留，先于显式写入 ----
                Table oldInfo = transaction.GetObject(fixture.InfoA, OpenMode.ForRead, true) as Table;
                bool oldInfoAlive = oldInfo != null && !oldInfo.IsErased;
                Check("M10-existing-info-retained",
                    selectionA.DrawingInfoTableIds.Length == 1
                    && selectionA.DrawingInfoTableIds[0] == fixture.InfoA
                    && oldInfoAlive,
                    "既有制图信息表保留同一句柄 " + fixture.InfoA.Handle);
                if (oldInfoAlive)
                {
                    string infoMismatch = fixture.InfoSnapshot.Compare(oldInfo);
                    Check("M11-existing-info-untouched-by-migration", infoMismatch == null,
                        "迁移本身不改写既有制图信息表的单元格/几何（写入在下一步显式执行）"
                        + (infoMismatch == null ? "" : "（差异: " + infoMismatch + "）"));
                }

                // ---- B 的克隆表：只在缺表时创建，位置按图框变换落位 ----
                ObjectId clonedBoq = selectionB.TableIds.FirstOrDefault();
                ObjectId clonedInfo = selectionB.DrawingInfoTableIds.FirstOrDefault();
                Table cloneBoq = clonedBoq.IsNull ? null
                    : transaction.GetObject(clonedBoq, OpenMode.ForRead, true) as Table;
                Table cloneInfo = clonedInfo.IsNull ? null
                    : transaction.GetObject(clonedInfo, OpenMode.ForRead, true) as Table;
                Point3d expectedBoq = template.BoqPosition.TransformBy(fixture.TransformB);
                Point3d expectedInfo = template.InfoPosition.TransformBy(fixture.TransformB);
                string cloneBoqMismatch = cloneBoq == null ? "未创建"
                    : template.BoqSnapshot.CompareShape(cloneBoq);
                string cloneInfoMismatch = cloneInfo == null ? "未创建"
                    : template.InfoSnapshot.CompareShape(cloneInfo);
                Check("M12-clone-only-when-missing",
                    cloneBoq != null && !cloneBoq.IsErased && clonedBoq != fixture.BoqA
                    && !CadDrawingInfoTableWriter.IsDrawingInfoTable(cloneBoq)
                    && cloneInfo != null && !cloneInfo.IsErased
                    && CadDrawingInfoTableWriter.IsCurrentDrawingInfoTable(cloneInfo)
                    && selectionB.TableIds.Length == 1
                    && selectionB.DrawingInfoTableIds.Length == 1,
                    "B 缺表时各克隆 1 张表（BOQ=" + (clonedBoq.IsNull ? "<无>" : clonedBoq.Handle)
                    + "，制图信息=" + (clonedInfo.IsNull ? "<无>" : clonedInfo.Handle)
                    + "）；A 未产生克隆");
                Check("M13-clone-geometry", cloneBoqMismatch == null && cloneInfoMismatch == null,
                    "克隆表沿用模板行列几何（BOQ" + (cloneBoqMismatch == null ? "一致" : ": " + cloneBoqMismatch)
                    + "；制图信息" + (cloneInfoMismatch == null ? "一致" : ": " + cloneInfoMismatch) + "）");
                Check("M14-clone-position",
                    cloneBoq != null && cloneBoq.Position.DistanceTo(expectedBoq) <= 0.01
                    && cloneInfo != null && cloneInfo.Position.DistanceTo(expectedInfo) <= 0.01,
                    "克隆表按图框变换落位（BOQ 期望 " + Describe(expectedBoq) + " 实际 "
                    + (cloneBoq == null ? "<无>" : Describe(cloneBoq.Position)) + "；制图信息期望 "
                    + Describe(expectedInfo) + " 实际 "
                    + (cloneInfo == null ? "<无>" : Describe(cloneInfo.Position)) + "）");

                // ---- 当前空间不出现计划外表 ----
                HashSet<ObjectId> tablesAfter = TableHandles(transaction);
                var unexpected = tablesAfter.Except(tablesBefore)
                    .Where(id => id != clonedBoq && id != clonedInfo).ToArray();
                var missing = tablesBefore.Except(tablesAfter).ToArray();
                Check("M15-no-extra-tables", unexpected.Length == 0 && missing.Length == 0,
                    "迁移只新增 B 的 2 张克隆表（新增=" + (tablesAfter.Count - tablesBefore.Count)
                    + "，意外新增=" + unexpected.Length + "，丢失=" + missing.Length + "）");

                // ---- 制图信息写入：默认模板写楼层/日期，保留手工列，尺寸不变 ----
                TableSnapshot infoAEngineSnapshot = TableSnapshot.Capture(oldInfo);
                TableSnapshot infoBEngineSnapshot = cloneInfo == null ? null
                    : TableSnapshot.Capture(cloneInfo);
                DateTime now = new DateTime(2026, 9, 3, 6, 0, 0, DateTimeKind.Utc);
                var machine = new MachineRow
                {
                    MachineId = "XF-M1",
                    CircuitName = "驱动回路",
                    DeviceFloor = "3F",
                    PanelFloor = "2F"
                };
                if (_sabotage != "SkipInfoWrite")
                    CadDrawingInfoTableWriter.Write(transaction,
                        new[] { fixture.InfoA, clonedInfo }.Where(id => !id.IsNull).ToArray(),
                        machine, now);
                if (_sabotage == "ResizeTable")
                {
                    Table resized = (Table)transaction.GetObject(fixture.InfoA, OpenMode.ForWrite, true);
                    resized.Columns[1].Width = resized.Columns[1].Width + 500;
                }

                Table infoAAfter = (Table)transaction.GetObject(fixture.InfoA, OpenMode.ForRead, true);
                Table infoBAfter = clonedInfo.IsNull ? null
                    : transaction.GetObject(clonedInfo, OpenMode.ForRead, true) as Table;
                Check("M16-info-write-values",
                    CellText(infoAAfter, 1, 1) == "3F/2F"
                    && CellText(infoAAfter, 1, 4) == "2026-09-03"
                    && CellText(infoAAfter, 1, 2) == "MANUAL-DRAFTER"
                    && CellText(infoAAfter, 1, 3) == "MANUAL-CHECKER"
                    && CellText(infoAAfter, 1, 5) == "V1"
                    && infoBAfter != null
                    && CellText(infoBAfter, 1, 1) == "3F/2F"
                    && CellText(infoBAfter, 1, 4) == "2026-09-03",
                    "制图信息写入: 保留表 A 楼层=" + CellText(infoAAfter, 1, 1) + " 日期="
                    + CellText(infoAAfter, 1, 4) + " 制图=" + CellText(infoAAfter, 1, 2)
                    + "；克隆表 B 楼层=" + (infoBAfter == null ? "<无>"
                        : CellText(infoBAfter, 1, 1)) + " 日期="
                    + (infoBAfter == null ? "<无>" : CellText(infoBAfter, 1, 4)));
                string infoWriteMismatch = infoAEngineSnapshot == null ? "保留表未捕获"
                    : infoAEngineSnapshot.ComparePlacement(infoAAfter);
                string infoBWriteMismatch = infoBEngineSnapshot == null || infoBAfter == null ? "克隆表未捕获"
                    : infoBEngineSnapshot.ComparePlacement(infoBAfter);
                Check("M17-info-write-keeps-geometry",
                    infoWriteMismatch == null && infoBWriteMismatch == null,
                    "写入制图信息后两表行列几何/位置不变（A: "
                    + (infoWriteMismatch ?? "一致") + "；B: " + (infoBWriteMismatch ?? "一致") + "）");

                // Issue #38 的旧断言（既有 BOQ 表必须被替换并删除）—— 仅在 StaleRule 破坏模式下执行，
                // 用来证明旧断言在现行迁移行为下会失败。
                if (_sabotage == "StaleRule")
                {
                    bool staleHeld = oldBoq != null && oldBoq.IsErased
                        && selectionA.TableIds.Length > 0
                        && selectionA.TableIds[0] != fixture.BoqA;
                    Check("STALE-boq-must-be-replaced", staleHeld,
                        "旧断言要求既有 BOQ 表被替换/删除；实际图框 A 的 BOQ 表"
                        + (oldBoqAlive ? "仍保留句柄 " + fixture.BoqA.Handle : "已被删除")
                        + "——Issue #38 所述过时断言按现行为必然失败");
                }

                transaction.Commit();
            }

            // ---------------- 幂等：重复迁移不覆盖自定义属性、不重建表 ----------------
            _stage = "idempotency";
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                SetAttribute(transaction, fixture.FrameA, ProjectNameTag, "CUSTOM PROJECT 2");
                HashSet<ObjectId> tablesBeforeRepeat = TableHandles(transaction);
                Table boqBeforeRepeat = (Table)transaction.GetObject(fixture.BoqA, OpenMode.ForRead, true);
                string boqBeforeRepeatMismatch = fixture.BoqSnapshot.Compare(boqBeforeRepeat);
                XFrameMigrationResult repeated = XFrameMigrationService.Migrate(ctx, transaction,
                    new[] { selectionA, selectionB });
                HashSet<ObjectId> tablesAfterRepeat = TableHandles(transaction);
                Dictionary<string, string> repeatedA = Attributes(transaction, fixture.FrameA);
                Table boqAfterRepeat = (Table)transaction.GetObject(fixture.BoqA, OpenMode.ForRead, true);
                Check("M18-idempotent-counts", repeated.Frames == 0 && repeated.BoqTables == 0
                    && repeated.DrawingInfoTables == 0,
                    "重复迁移计数全 0（图框=" + repeated.Frames + "，BOQ=" + repeated.BoqTables
                    + "，制图信息=" + repeated.DrawingInfoTables + "）");
                Check("M19-idempotent-preserves-custom",
                    repeatedA.TryGetValue(ProjectNameTag, out string repeatProject)
                    && repeatProject == "CUSTOM PROJECT 2"
                    && tablesBeforeRepeat.SetEquals(tablesAfterRepeat)
                    && boqBeforeRepeatMismatch == null
                    && fixture.BoqSnapshot.Compare(boqAfterRepeat) == null
                    && selectionA.TableIds.Length == 1
                    && selectionA.TableIds[0] == fixture.BoqA,
                    "重复迁移保留自定义 PROJECT_NAME="
                    + (repeatedA.TryGetValue(ProjectNameTag, out string repeatProject2)
                        ? repeatProject2 : "<缺失>") + "、表句柄集合与既有 BOQ 表内容不变");
                transaction.Commit();
            }

            // ---------------- 事务回滚：迁移不落盘 ----------------
            _stage = "rollback";
            HashSet<ObjectId> tablesBeforeRollback;
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                tablesBeforeRollback = TableHandles(transaction);
            }
            int rolledFrames;
            int rolledBoq;
            int rolledInfo;
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                var rollbackSelection = new FillSelection
                {
                    SourceIds = new[] { fixture.FrameC },
                    FrameBlockIds = new[] { fixture.FrameC },
                    TableIds = Array.Empty<ObjectId>(),
                    DrawingInfoTableIds = Array.Empty<ObjectId>()
                };
                XFrameMigrationResult rolled = XFrameMigrationService.Migrate(ctx, transaction,
                    new[] { rollbackSelection });
                rolledFrames = rolled.Frames;
                rolledBoq = rolled.BoqTables;
                rolledInfo = rolled.DrawingInfoTables;
                // 事务内确实执行了迁移（用于证明回滚断言不是空跑）。
                Check("M20-rollback-transaction-really-migrated",
                    rolledFrames == 1 && rolledBoq == 1 && rolledInfo == 1
                    && rollbackSelection.TableIds.Length == 1
                    && rollbackSelection.DrawingInfoTableIds.Length == 1
                    && DefinitionName(transaction, fixture.FrameC)
                        == FrameRegionCollector.CurrentFrameName,
                    "回滚事务内迁移已执行（图框=" + rolledFrames + "，BOQ=" + rolledBoq
                    + "，制图信息=" + rolledInfo + "）");
                // 不 Commit：Dispose 触发回滚。
            }
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                HashSet<ObjectId> tablesAfterRollback = TableHandles(transaction);
                Check("M21-rollback-leaves-no-state",
                    DefinitionName(transaction, fixture.FrameC) == LegacyC
                    && FrameRegionCollector.IsLegacyFrame(transaction,
                        (BlockReference)transaction.GetObject(fixture.FrameC, OpenMode.ForRead))
                    && tablesBeforeRollback.SetEquals(tablesAfterRollback)
                    && Attributes(transaction, fixture.FrameC).Count == fixture.BeforeC.Count,
                    "回滚后图框 C 仍为旧定义 " + DefinitionName(transaction, fixture.FrameC)
                    + "（期望 " + LegacyC + "），表集合/属性未残留");
            }

            _stage = "result";
            if (Failures.Count == 0)
            {
                Info("");
                Info("=== 结果: PASS（" + ReportCount("PASS ") + " 条断言通过） ===");
                return "PASS";
            }
            Info("");
            Info("=== 结果: FAIL（" + Failures.Count + " 条断言失败） ===");
            foreach (string failure in Failures) Info("  - " + failure);
            return "FAIL\r\n" + CommandName + ": " + string.Join(" | ", Failures);
        }

        private static Fixture BuildFixture(CadContext ctx, Transaction transaction,
            TemplateLayout template)
        {
            Database db = ctx.Db;
            var fixture = new Fixture { Template = template };
            fixture.TableHandlesBefore = TableHandles(transaction);

            Point3d positionA = new Point3d(XFrameMigrationFixture.BaseX,
                XFrameMigrationFixture.BaseY, 0);
            Point3d positionB = new Point3d(XFrameMigrationFixture.BaseX
                + XFrameMigrationFixture.FrameGap, XFrameMigrationFixture.BaseY, 0);
            Point3d positionC = new Point3d(XFrameMigrationFixture.BaseX
                + 2 * XFrameMigrationFixture.FrameGap, XFrameMigrationFixture.BaseY, 0);

            fixture.FrameA = XFrameMigrationFixture.InsertLegacyFrame(ctx, transaction,
                LegacyA, positionA, new[]
                {
                    Pair(FrameBlockFiller.TagDevice, "OLD-A-DEVICE"),
                    Pair(FrameBlockFiller.TagPower, "OLD-A-POWER"),
                    Pair(FrameBlockFiller.TagCable, "电缆ZB-YJV-4*2.5mm²: 1234mm"),
                    Pair(StaleBridgeTag, "桥架200Wx100H 4.2M"),
                    Pair(StaleJsonTag, "{\"machineId\":\"OLD-A\"}"),
                    Pair(ProjectNameTag, "CUSTOM PROJECT")
                });
            fixture.FrameB = XFrameMigrationFixture.InsertLegacyFrame(ctx, transaction,
                LegacyB, positionB, new[]
                {
                    Pair(FrameBlockFiller.TagDevice, "OLD-B-DEVICE"),
                    Pair(FrameBlockFiller.TagPower, "OLD-B-POWER"),
                    Pair(FrameBlockFiller.TagCable, "电缆ZB-YJV-3*4mm²: 2000mm"),
                    Pair(StaleBridgeTag, "桥架200Wx100H 4.2M")
                });
            fixture.FrameC = XFrameMigrationFixture.InsertLegacyFrame(ctx, transaction,
                LegacyC, positionC, new[]
                {
                    Pair(FrameBlockFiller.TagDevice, "OLD-C-DEVICE"),
                    Pair(FrameBlockFiller.TagPower, "OLD-C-POWER"),
                    Pair(FrameBlockFiller.TagCable, "电缆ZB-YJV-3*4mm²: 2000mm")
                });

            // 既有用户表放在 A 框内；尺寸/位置由测试自定义，不来自模板。
            fixture.BoqA = XFrameMigrationFixture.InsertBoqTable(ctx, transaction,
                new Point3d(positionA.X + 12000, positionA.Y + 8000, 0));
            fixture.InfoA = XFrameMigrationFixture.InsertInfoTable(ctx, transaction,
                new Point3d(positionA.X + 1500, positionA.Y + 42000, 0));

            fixture.BeforeA = Attributes(transaction, fixture.FrameA);
            fixture.BeforeB = Attributes(transaction, fixture.FrameB);
            fixture.BeforeC = Attributes(transaction, fixture.FrameC);
            fixture.LegacyBeforeA = FrameRegionCollector.IsLegacyFrame(transaction,
                (BlockReference)transaction.GetObject(fixture.FrameA, OpenMode.ForRead));
            fixture.LegacyBeforeB = FrameRegionCollector.IsLegacyFrame(transaction,
                (BlockReference)transaction.GetObject(fixture.FrameB, OpenMode.ForRead));
            fixture.LegacyBeforeC = FrameRegionCollector.IsLegacyFrame(transaction,
                (BlockReference)transaction.GetObject(fixture.FrameC, OpenMode.ForRead));
            fixture.TransformA = ((BlockReference)transaction.GetObject(fixture.FrameA,
                OpenMode.ForRead)).BlockTransform;
            fixture.TransformB = ((BlockReference)transaction.GetObject(fixture.FrameB,
                OpenMode.ForRead)).BlockTransform;

            Table boq = (Table)transaction.GetObject(fixture.BoqA, OpenMode.ForRead, true);
            Table info = (Table)transaction.GetObject(fixture.InfoA, OpenMode.ForRead, true);
            fixture.BoqSnapshot = TableSnapshot.Capture(boq);
            fixture.InfoSnapshot = TableSnapshot.Capture(info);
            fixture.BoqIsInfo = CadDrawingInfoTableWriter.IsDrawingInfoTable(boq);
            fixture.InfoIsCurrent = CadDrawingInfoTableWriter.IsCurrentDrawingInfoTable(info);
            fixture.TableHandlesBefore = TableHandles(transaction);
            return fixture;
        }

        private static TemplateLayout ReadTemplateLayout()
        {
            string templatePath = Path.Combine(
                Path.GetDirectoryName(typeof(XFrameMigrationService).Assembly.Location) ?? "",
                "Resources", XFrameMigrationService.TemplateFileName);
            if (!File.Exists(templatePath))
                throw new FileNotFoundException("新版图框模板不存在，无法读取模板表格位置。", templatePath);
            using (var template = new Database(false, true))
            {
                template.ReadDwgFile(templatePath, FileOpenMode.OpenForReadAndAllShare, false, null);
                template.CloseInput(true);
                using (Transaction transaction = template.TransactionManager.StartTransaction())
                {
                    BlockTable blocks = (BlockTable)transaction.GetObject(
                        template.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord space = (BlockTableRecord)transaction.GetObject(
                        blocks[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    ObjectId boqId = ObjectId.Null;
                    ObjectId infoId = ObjectId.Null;
                    foreach (ObjectId id in space)
                    {
                        Table table = transaction.GetObject(id, OpenMode.ForRead, true) as Table;
                        if (table == null) continue;
                        if (CadDrawingInfoTableWriter.IsDrawingInfoTable(table)) infoId = id;
                        else if (table.Columns.Count >= 6 && table.Rows.Count >= 2) boqId = id;
                    }
                    if (boqId.IsNull || infoId.IsNull)
                        throw new InvalidDataException("新版图框模板必须同时包含 BOQ 表和制图信息表。");
                    Table boq = (Table)transaction.GetObject(boqId, OpenMode.ForRead, true);
                    Table info = (Table)transaction.GetObject(infoId, OpenMode.ForRead, true);
                    return new TemplateLayout
                    {
                        BoqPosition = boq.Position,
                        InfoPosition = info.Position,
                        BoqSnapshot = TableSnapshot.Capture(boq),
                        InfoSnapshot = TableSnapshot.Capture(info)
                    };
                }
            }
        }

        private static KeyValuePair<string, string> Pair(string key, string value)
            => new KeyValuePair<string, string>(key, value);

        private static void Check(string id, bool condition, string detail)
        {
            string line = (condition ? "PASS " : "FAIL ") + id + " — " + detail;
            Info(line);
            if (!condition) Failures.Add(id + " — " + detail);
        }

        private static int ReportCount(string prefix)
            => Report.Count(line => line.StartsWith(prefix, StringComparison.Ordinal));

        private static string Describe(Point3d point)
            => "(" + point.X.ToString("0.##", CultureInfo.InvariantCulture) + ", "
                + point.Y.ToString("0.##", CultureInfo.InvariantCulture) + ")";

        private static string DescribeAttribute(Dictionary<string, string> after,
            Dictionary<string, string> before, string tag)
        {
            string actual = after.TryGetValue(tag, out string value) ? value : "<缺失>";
            string expected = before.TryGetValue(tag, out string old) ? old : "<无>";
            return tag + "=\"" + actual + "\"（迁移前 \"" + expected + "\"）";
        }

        private static bool AttributeEquals(Dictionary<string, string> after,
            Dictionary<string, string> before, string tag)
        {
            if (!before.TryGetValue(tag, out string expected)) return true;
            return after.TryGetValue(tag, out string actual)
                && string.Equals(actual, expected, StringComparison.Ordinal);
        }

        private static bool TransformUnchanged(Transaction transaction, ObjectId frameId,
            Matrix3d before)
        {
            BlockReference frame = transaction.GetObject(frameId, OpenMode.ForRead, true)
                as BlockReference;
            if (frame == null) return false;
            Matrix3d now = frame.BlockTransform;
            Point3d originBefore = Point3d.Origin.TransformBy(before);
            Point3d originNow = Point3d.Origin.TransformBy(now);
            return originBefore.DistanceTo(originNow) <= 0.001;
        }

        private static string CellText(Table table, int row, int column)
        {
            if (table == null || row >= table.Rows.Count || column >= table.Columns.Count)
                return "";
            try { return TextParser.CleanMText(table.TextString(row, column) ?? "").Trim(); }
            catch { return ""; }
        }

        private static string DefinitionName(Transaction transaction, ObjectId id)
        {
            BlockReference block = transaction.GetObject(id, OpenMode.ForRead, true)
                as BlockReference;
            if (block == null) return "";
            BlockTableRecord definition = transaction.GetObject(
                block.IsDynamicBlock ? block.DynamicBlockTableRecord
                    : block.BlockTableRecord, OpenMode.ForRead, true) as BlockTableRecord;
            return definition?.Name ?? "";
        }

        private static string[] DefinitionTags(Transaction transaction, ObjectId frameId)
        {
            BlockReference block = transaction.GetObject(frameId, OpenMode.ForRead, true)
                as BlockReference;
            if (block == null) return Array.Empty<string>();
            var tags = new List<string>();
            foreach (ObjectId definitionId in FrameRegionCollector.DefinitionIds(block))
            {
                BlockTableRecord definition = transaction.GetObject(definitionId,
                    OpenMode.ForRead, true) as BlockTableRecord;
                if (definition == null) continue;
                foreach (ObjectId entityId in definition)
                {
                    AttributeDefinition attribute = transaction.GetObject(entityId,
                        OpenMode.ForRead, true) as AttributeDefinition;
                    if (attribute != null && !attribute.Constant && !string.IsNullOrEmpty(attribute.Tag))
                        tags.Add(attribute.Tag);
                }
            }
            return tags.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static Dictionary<string, string> Attributes(Transaction transaction,
            ObjectId frameId)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            BlockReference frame = transaction.GetObject(frameId, OpenMode.ForRead, true)
                as BlockReference;
            if (frame == null) return result;
            foreach (ObjectId id in frame.AttributeCollection)
            {
                AttributeReference attribute = transaction.GetObject(id,
                    OpenMode.ForRead, true) as AttributeReference;
                if (attribute != null) result[attribute.Tag ?? ""] = attribute.TextString ?? "";
            }
            return result;
        }

        private static void SetAttribute(Transaction transaction, ObjectId frameId,
            string tag, string value)
        {
            BlockReference frame = transaction.GetObject(frameId, OpenMode.ForRead, true)
                as BlockReference;
            if (frame == null) throw new InvalidOperationException("图框不存在: " + frameId);
            foreach (ObjectId id in frame.AttributeCollection)
            {
                AttributeReference attribute = transaction.GetObject(id,
                    OpenMode.ForRead, true) as AttributeReference;
                if (attribute == null || !string.Equals(attribute.Tag, tag,
                    StringComparison.OrdinalIgnoreCase)) continue;
                attribute.UpgradeOpen();
                attribute.TextString = value ?? "";
                return;
            }
            throw new InvalidOperationException("属性不存在: " + tag);
        }

        private static HashSet<ObjectId> TableHandles(Transaction transaction)
        {
            BlockTableRecord space = (BlockTableRecord)transaction.GetObject(
                Application.DocumentManager.MdiActiveDocument.Database.CurrentSpaceId,
                OpenMode.ForRead);
            return new HashSet<ObjectId>(space.Cast<ObjectId>().Where(id =>
                transaction.GetObject(id, OpenMode.ForRead, true) is Table));
        }

        private static void Info(string message)
        {
            try
            {
                Report.Add(message);
                Application.DocumentManager.MdiActiveDocument?.Editor
                    .WriteMessage("\n" + message);
            }
            catch
            {
                // Console output is best effort; the report file is authoritative.
            }
        }

        private static void Dump()
        {
            string path = (Environment.GetEnvironmentVariable(ReportVariable) ?? "").Trim();
            if (path.Length == 0)
                path = Path.Combine(Path.GetTempPath(), "uncad-xframe-selftest-report.txt");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                File.WriteAllLines(path, Report, Encoding.UTF8);
            }
            catch
            {
                // Never turn a reporting failure into a false PASS.
            }
        }

        private static void WriteResult(string outcome)
        {
            string path = Environment.GetEnvironmentVariable(ResultVariable);
            try
            {
                if (!string.IsNullOrWhiteSpace(path)) File.WriteAllText(path, outcome);
            }
            catch
            {
                // The harness also checks the report; keep the console message.
            }
            Info("\n" + CommandName + ":" + (outcome == "PASS" ? "PASS" : "FAIL"));
        }

        private sealed class Fixture
        {
            public TemplateLayout Template;
            public ObjectId FrameA;
            public ObjectId FrameB;
            public ObjectId FrameC;
            public ObjectId BoqA;
            public ObjectId InfoA;
            public Dictionary<string, string> BeforeA = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> BeforeB = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> BeforeC = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            public bool LegacyBeforeA;
            public bool LegacyBeforeB;
            public bool LegacyBeforeC;
            public Matrix3d TransformA;
            public Matrix3d TransformB;
            public TableSnapshot BoqSnapshot;
            public TableSnapshot InfoSnapshot;
            public bool BoqIsInfo;
            public bool InfoIsCurrent;
            public HashSet<ObjectId> TableHandlesBefore = new HashSet<ObjectId>();
        }

        private sealed class TemplateLayout
        {
            public Point3d BoqPosition;
            public Point3d InfoPosition;
            public TableSnapshot BoqSnapshot;
            public TableSnapshot InfoSnapshot;
        }

        /// <summary>Immutable capture of a table's dimensions, position and cell texts.</summary>
        private sealed class TableSnapshot
        {
            public int Rows;
            public int Columns;
            public double[] Widths;
            public double[] Heights;
            public Point3d Position;
            public string[] Cells;

            public static TableSnapshot Capture(Table table)
            {
                if (table == null) return null;
                int rows = table.Rows.Count;
                int columns = table.Columns.Count;
                var snapshot = new TableSnapshot
                {
                    Rows = rows,
                    Columns = columns,
                    Widths = Enumerable.Range(0, columns)
                        .Select(index => table.Columns[index].Width).ToArray(),
                    Heights = Enumerable.Range(0, rows)
                        .Select(index => table.Rows[index].Height).ToArray(),
                    Position = table.Position,
                    Cells = new string[rows * columns]
                };
                for (int row = 0; row < rows; row++)
                    for (int column = 0; column < columns; column++)
                        snapshot.Cells[row * columns + column] = CellText(table, row, column);
                return snapshot;
            }

            public string Describe()
                => Rows + "×" + Columns + " 位置 "
                    + XFrameMigrationSelfTestCommand.Describe(Position);

            /// <summary>Full comparison (dims + position + all cells); null on match.</summary>
            public string Compare(Table table)
            {
                if (table == null) return "表不存在或已删除";
                string geometry = ComparePlacement(table);
                if (geometry != null) return geometry;
                for (int row = 0; row < Rows; row++)
                    for (int column = 0; column < Columns; column++)
                    {
                        string actual = CellText(table, row, column);
                        string expected = Cells[row * Columns + column];
                        if (!string.Equals(actual, expected, StringComparison.Ordinal))
                            return "单元格[" + row + "," + column + "] 期望 \""
                                + expected + "\" 实际 \"" + actual + "\"";
                    }
                return null;
            }

            /// <summary>Rows/columns/widths/heights comparison, ignoring position and text.</summary>
            public string CompareShape(Table table)
            {
                if (table == null) return "表不存在或已删除";
                if (table.Rows.Count != Rows || table.Columns.Count != Columns)
                    return "行列数 " + table.Rows.Count + "×" + table.Columns.Count
                        + "，期望 " + Rows + "×" + Columns;
                for (int column = 0; column < Columns; column++)
                    if (Math.Abs(table.Columns[column].Width - Widths[column]) > 0.01)
                        return "列宽[" + column + "] 期望 " + Widths[column] + " 实际 "
                            + table.Columns[column].Width;
                for (int row = 0; row < Rows; row++)
                    if (Math.Abs(table.Rows[row].Height - Heights[row]) > 0.01)
                        return "行高[" + row + "] 期望 " + Heights[row] + " 实际 "
                            + table.Rows[row].Height;
                return null;
            }

            /// <summary>Shape + position comparison, ignoring cell text.</summary>
            public string ComparePlacement(Table table)
            {
                string shape = CompareShape(table);
                if (shape != null) return shape;
                if (table.Position.DistanceTo(Position) > 0.01)
                    return "位置 期望 " + XFrameMigrationSelfTestCommand.Describe(Position)
                        + " 实际 " + XFrameMigrationSelfTestCommand.Describe(table.Position);
                return null;
            }
        }
    }
#pragma warning restore 618
}
