using System;
using System.IO;
using Xunit;

namespace UNCAD.Tests
{
    public class XLayoutFeatureContractTests
    {
        [Fact]
        public void Feature_UsesSharedFrameCollectionAndRunsBeforeSummary()
        {
            string source = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "XLayout", "XLayoutFeature.cs"));
            Assert.Contains("CommandMethod(CommandIds.XLayout", source);
            Assert.Contains("CollectForLayout", source);
            Assert.Contains("FrameIdentityReader.Read", source);
            Assert.Contains("XLayoutLayout.Arrange", source);
            Assert.Contains("transaction.Commit();", source);
            // 3.0 WPF 窗体（D-038）：统计窗必须走新窗体，WinForms 版已删除。
            Assert.Contains("XLayoutSummaryWindow", source);
            Assert.DoesNotContain("XLayoutSummaryForm", source);
            // 3.0 大批量响应性（2026-11-02）：写入必须边写边刷 + 跳过已在位图框。
            Assert.Contains("QueueForGraphicsFlush", source);
            Assert.Contains("UpdateScreen", source);
            // XL-002：跳过已在位图框 + 目标碰撞预检在 Core 移动计划里算好。
            Assert.Contains("XLayoutMovePlan.Build", source);
            Assert.Contains("XLayoutManagedWriter.Apply", source);
            Assert.Contains("PromptRetryAfterCollision", source);
            // XL-001：XLAYOUT 走独立的全空间安全采集；不直接改动共享 CollectForLayout。
            Assert.Contains("FrameRegionCollector.CollectForLayoutSafe", source);
            Assert.DoesNotContain("FrameRegionCollector.CollectForLayout(ctx", source);
            Assert.Contains("PromptPointOptions", source);
            Assert.Contains("AllowNone = true", source);
            Assert.Contains("layoutOrigin.X", source);
            Assert.Contains("layoutOrigin.Y", source);
            // D-057：标签字高/离框距离与图框间距改为 U1SET「图框与排版」可配
            //（XLayoutRuntimeOptions 一次快照），默认值即旧常量 25000 / 300000。
            Assert.Contains("XLayoutSettings.Current()", source);
            Assert.Contains("layout.Spacing", source);
            string writer = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "XLayout", "XLayoutManagedWriter.cs"));
            Assert.Contains("layout.LabelTextHeight", writer);
            Assert.Contains("layout.LabelLeftDistance", writer);
            Assert.Contains("layout.LabelClearanceGap", writer);
            string options = File.ReadAllText(RepoFile("src", "UNCAD", "Core", "Dwg",
                "XLayoutRuntimeOptions.cs"));
            Assert.Contains("DefaultLabelTextHeight = 25000d", options);
            Assert.Contains("DefaultLabelLeftDistance = 300000d", options);
            Assert.Contains("DefaultLabelClearanceGap", options);
            Assert.Contains("Placement.TranslationX", writer);
            Assert.Contains("Item.Boundary.MinX", writer);
            Assert.Contains("AttachmentPoint.BaseLeft", writer);
            Assert.Contains("EntityFactory.DBText", writer);
            Assert.DoesNotContain("label.AdjustAlignment(ctx.Db)", source + writer);
        }

        [Fact]
        public void Feature_ReportsFailuresInUiAndKeepsCommandLineForCadPromptsOnly()
        {
            string source = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "XLayout", "XLayoutFeature.cs"));

            Assert.Contains("ReportFailure(ctx", source);
            Assert.Contains("ctx.Operation?.Fail", source);
            Assert.Contains("ctx.Operation?.Cancel", source);
            Assert.Contains("XLayoutFailureWindow", source);
            Assert.Contains("Log.Error(\"[XLAYOUT]", source);
            Assert.DoesNotContain("ctx.Write(", source);
            // XL-013：提交后失败单独报“已提交，后处理失败”，不混进“执行失败”。
            Assert.Contains("ReportPostCommitFailure", source);
            Assert.Contains("排版已提交，后处理失败", source);
        }

        [Fact]
        public void LayoutSafety_CollectsFullSpaceOwnershipAndReportsCrossFrameEntities()
        {
            string collector = File.ReadAllText(RepoFile("src", "UNCAD", "Cad",
                "FrameRegionCollector.cs"));
            string resolver = File.ReadAllText(RepoFile("src", "UNCAD", "Core", "Dwg",
                "XLayoutOwnership.cs"));
            string feature = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "XLayout", "XLayoutFeature.cs"));

            // 全空间归属索引：未选图框进 StationaryFrames；只有唯一归属参与框的
            // 实体才进 group.EntityIds；跨框/歧义产出带句柄/类型的诊断。
            Assert.Contains("CollectForLayoutSafe", collector);
            Assert.Contains("StationaryFrames", collector);
            Assert.Contains("XLayoutOwnershipResolver.Resolve", collector);
            Assert.Contains("OwnershipIssues", collector);
            Assert.Contains("IsManagedHelper(entity)", collector);
            Assert.Contains("XLayoutManagedEntity.ApplicationName", collector);
            Assert.Contains("XLayoutOwnershipOutcome.CrossFrame", resolver);
            Assert.Contains("XLayoutOwnershipOutcome.Ambiguous", resolver);
            Assert.Contains("AnchorIsAuthoritative", resolver);
            Assert.Contains("未随框移动", resolver);
            // Feature：碰撞预检在事务前；警告句柄取最终参与集；静止图框含取消勾选。
            Assert.Contains("BuildStationaryFrames", feature);
            Assert.Contains("XLayoutCircuitStatus.Evaluate(arrangedItems, workbook, warningHandles)",
                feature);
            Assert.Contains("ActiveOwnershipIssues", feature);
            Assert.Contains("regions.TotalFrameCount", feature);
            // XL-011：拾取点是 UCS 坐标，先转 WCS 再当排版原点；Z 用绝对目标标高。
            Assert.Contains("ResolveLayoutOrigin", feature);
            Assert.Contains("CurrentUserCoordinateSystem", feature);
            Assert.Contains("TransformBy(currentUserCoordinateSystem)", feature);
        }

        [Fact]
        public void ManagedRowLabelsAndMarkers_UseIdentityAndCleanupInsteadOfAppending()
        {
            string writer = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "XLayout", "XLayoutManagedWriter.cs"));
            string rowLabel = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "XLayout", "XLayoutRowLabel.cs"));
            string marker = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "XLayout", "XLayoutDuplicateMarker.cs"));
            string managed = File.ReadAllText(RepoFile("src", "UNCAD", "Core", "Dwg",
                "XLayoutManagedEntity.cs"));

            // 托管身份：行标签、原位历史文字和黄框共用 RegApp。
            Assert.Contains("ApplicationName = \"UNCAD_XLAYOUT\"", managed);
            Assert.Contains("RowLabelKind = \"ROW_LABEL\"", managed);
            Assert.Contains("RowLabelHistoryKind = \"ROW_LABEL_HISTORY\"", managed);
            Assert.Contains("DuplicateMarkerKind = \"DUPLICATE_CIRCUIT\"", managed);
            Assert.Contains("XLayoutManagedEntity.RowLabelKind", rowLabel);
            Assert.Contains("XLayoutManagedEntity.DuplicateMarkerKind", marker);
            // 黄框清理不再受 WarningMarker 开关控制；开关只决定重画。
            Assert.Contains("result.MarkersErased = RemoveManagedMarkers", writer);
            Assert.Contains("if (layout.WarningMarker && warningHandles != null)", writer);
            // 行标签复用/更新而非无条件追加；历史无 XData 文字不按颜色/文字删除。
            Assert.Contains("RowLabelsReused", writer);
            Assert.Contains("RowLabelsUpdated", writer);
            Assert.Contains("RowLabelsErased", writer);
            Assert.DoesNotContain("ColorIndex", rowLabel);
            // 托管辅助实体从归属收集中排除，避免被 TransformBy 或当成跨框图元。
            string collector = File.ReadAllText(RepoFile("src", "UNCAD", "Cad",
                "FrameRegionCollector.cs"));
            Assert.Contains("managedHelperIds", collector);
            Assert.Contains("entity is DBText || entity is Line", collector);
        }

        [Fact]
        public void IdentityConflictDiagnosticsIncludeDeviceBlockProvenance()
        {
            string collector = File.ReadAllText(RepoFile("src", "UNCAD", "Cad",
                "Frame", "FillSelectionCollector.cs"));

            Assert.Contains("DEVICENAME 候选块诊断", collector);
            Assert.Contains("block.Handle", collector);
            Assert.Contains("block.Position", collector);
            Assert.Contains("AttributeReference", collector);
            Assert.Contains("AttributeDefinition 默认值", collector);
            Assert.Contains("attributePosition", collector);
        }

        [Fact]
        public void LayoutIdentityComesFromFrameAttributesOnly()
        {
            // D-045 修订（2026-11-22，XLAYOUT 现场报告「全图报 DEVICENAME 冲突、
            // 单机正常」）：布局身份只读图框自身属性，设备块 DEVICENAME 不参与，
            // 「图框属性与设备块不一致」在布局路径结构性不可能发生。
            string feature = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "XLayout", "XLayoutFeature.cs"));
            string reader = File.ReadAllText(RepoFile("src", "UNCAD", "Cad",
                "Frame", "FrameIdentityReader.cs"));
            string collector = File.ReadAllText(RepoFile("src", "UNCAD", "Cad",
                "Frame", "FillSelectionCollector.cs"));

            Assert.Contains("FrameIdentityReader.ReadLayoutIdentity(readTransaction", feature);
            Assert.DoesNotContain("FrameIdentityReader.ReadIdentity(", feature);
            Assert.Contains("internal static ExistingFillIdentity ReadLayoutIdentity", reader);
            Assert.Contains("out _, false)", reader);
            Assert.Contains("bool includeDeviceBlocks", collector);
            Assert.Contains("if (includeDeviceBlocks)", collector);
        }

        [Fact]
        public void ExportAndLayoutUseAnchorOwnershipForAllEntities()
        {
            string collector = File.ReadAllText(RepoFile("src", "UNCAD", "Cad",
                "FrameRegionCollector.cs"));
            Assert.Contains("CollectCore(ctx, selectedIds, false, true)", collector);
            Assert.Contains("CollectCore(ctx, selectedIds, true, true)", collector);
            Assert.Contains("if (useAnchorOwnership)", collector);
            Assert.Contains("TryAnchor(entity, out Point3d anchor, includeAllEntities)", collector);
            Assert.Contains("SelectAnchorOwner(owners, anchor)", collector);
            Assert.Contains("group.Boundary.Intersects(minX, minY, maxX, maxY)", collector);
        }

        [Fact]
        public void LayoutFallsBackToInsertPointForDisplacedBlockGeometry()
        {
            string collector = File.ReadAllText(RepoFile("src", "UNCAD", "Cad",
                "FrameRegionCollector.cs"));
            Assert.Contains("entity is BlockReference block && !(entity is Table)", collector);
            Assert.Contains("TryAssignAtAnchor(boundaryIndex, block.Position, id)", collector);
            Assert.Contains("anchor = block.Position", collector);
            Assert.Contains("FindAnchorOwner(boundaryIndex, anchor", collector);
            Assert.Contains("TryAssignByBounds(boundaryIndex, entity, id, includeAllEntities)",
                collector);
        }

        private static string RepoFile(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            return Path.Combine(root, Path.Combine(parts));
        }
    }
}
