using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;
using UNCAD.Core.Geometry;
using UNCAD.Features.XLayout;

namespace UNCAD.CadIntegration
{
    /// <summary>
    /// UNCAD_XLAYOUT_SELFTEST（#41/#42/#44）：在真实 AutoCAD 数据库上跑 XLAYOUT 的
    /// 归属/移动/托管标签/黄框/绝对 Z 链路（不弹选择窗，直接驱动采集器 + Core
    /// 移动计划 + 写事务执行器）：
    /// 1) 重叠图框只选 A，未选 B 及其内容不进入移动集；B 的锚点落在 A 内也不移动；
    /// 2) 跨框线/歧义锚点报告句柄并保持原位；长文本锚点在 A 内随 A 移动；
    /// 3) 目标位置与静止图框重叠在事务前报碰撞；合法原点无碰撞；
    /// 4) 同原点连续执行 10 次：托管行标签/黄框数量与位置稳定、图框不重复移动；
    ///    非零 Z 用绝对目标标高，不累加；
    /// 5) 黄框开关关→开：旧托管黄框被清理，标签位置不跳；历史手工文字/黄线保留；
    /// 6) A 异地排版保留原位机台号和原色，重复排版及返回原位均不叠字；
    /// 7) A+B 合排后仅重排 A：原标签只归 B，B 的黄框和原标签保留原实体；
    /// 8) XY 稀疏矩阵重复排版、拆列、切换模式时，行列归属及手工文字互不干扰。
    /// </summary>
    public sealed class XLayoutSafetySelfTestCommand
    {
        private const string MachineId = "MACHINE-LONG";
        private const double FrameWidth = 1000d;
        private const double FrameHeight = 600d;
        private const double LayoutSpacing = 5000d;
        private const double LabelHeight = 100d;
        private const double LabelDistance = 500d;
        private const double LabelGap = 50d;
        private const double TargetOriginX = 10000d;
        private const double TargetOriginY = 5000d;
        private const double TargetOriginZ = 1000d;
        private const double CollisionOriginX = 20000d;
        private const double CollisionOriginY = 5000d;

        [CommandMethod("UNCAD_XLAYOUT_SELFTEST")]
        public void Run()
        {
            string result = "PASS";
            try { RunCore(); }
            catch (System.Exception ex) { result = ex.ToString(); }
            string path = Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT");
            if (!string.IsNullOrEmpty(path)) System.IO.File.WriteAllText(path, result);
            Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\n" + result + "\n");
        }

        private sealed class Fixture
        {
            public ObjectId FrameA, FrameB, FrameC;
            public string HandleA, HandleB, HandleC;
            public ObjectId LineA, LineB, LineCross, LegacyYellowLine, ManualLabel;
            public string HandleLineA, HandleLineB, HandleLineCross, HandleLegacyYellow, HandleManualLabel;
            public ObjectId TextOverlap, TextLong;
            public string HandleTextOverlap, HandleTextLong;
        }

        private static void RunCore()
        {
            var ctx = new CadContext(Application.DocumentManager.MdiActiveDocument);
            Database database = ctx.Db;
            ClearCurrentSpace(database);
            ObjectId definition = EnsureFrameDefinition(database);
            Fixture fixture = CreateFixture(ctx, database, definition);

            var options = XLayoutRuntimeOptions.Create(LayoutSpacing, LabelHeight,
                LabelDistance, warningMarker: true, labelClearanceGap: LabelGap);

            // ---- 1) 全空间归属：只选 A；B/C 未参与，B 的锚点落在 A 内。 ----
            FrameRegionCollection single = FrameRegionCollector.CollectForLayoutSafe(
                ctx, new[] { fixture.FrameA });
            Require(single.Errors.Count == 0, "single collect errors: "
                + string.Join(" | ", single.Errors));
            Require(single.Groups.Count == 1, "single selection movable groups = "
                + single.Groups.Count);
            FrameRegionGroup groupA = single.Groups[0];
            Require(HandleEq(groupA.Handle, fixture.HandleA), "group A handle");
            Require(Math.Abs(groupA.Elevation - 5000d) < 1e-6, "frame A elevation = "
                + groupA.Elevation);
            Require(groupA.EntityIds.Contains(fixture.LineA), "A-only line movable");
            Require(groupA.EntityIds.Contains(fixture.TextLong), "long text anchored in A movable");
            Require(groupA.EntityIds.Contains(fixture.FrameA), "frame A movable");
            Require(!groupA.EntityIds.Contains(fixture.LineB), "B-only line must not move with A");
            Require(!groupA.EntityIds.Contains(fixture.TextOverlap),
                "overlap text must not move with A");
            Require(!groupA.EntityIds.Contains(fixture.LineCross),
                "cross-frame line must not move with A");
            Require(!groupA.EntityIds.Contains(fixture.FrameB), "unselected frame B not movable");
            Require(!groupA.EntityIds.Contains(fixture.FrameC), "unselected frame C not movable");
            Require(single.StationaryFrames.Count == 2, "stationary frame count = "
                + single.StationaryFrames.Count);
            Require(single.TotalFrameCount == 3, "total frame count = "
                + single.TotalFrameCount);
            Require(single.StationaryFrames.Any(frame => HandleEq(frame.Handle, fixture.HandleB))
                && single.StationaryFrames.Any(frame => HandleEq(frame.Handle, fixture.HandleC)),
                "stationary handles B/C");
            XLayoutOwnershipIssue overlapIssue = single.OwnershipIssues.FirstOrDefault(issue =>
                HandleEq(issue.Handle, fixture.HandleTextOverlap));
            Require(overlapIssue != null
                && overlapIssue.Outcome == XLayoutOwnershipOutcome.Ambiguous,
                "overlap text reported as ambiguous");
            XLayoutOwnershipIssue crossIssue = single.OwnershipIssues.FirstOrDefault(issue =>
                HandleEq(issue.Handle, fixture.HandleLineCross));
            Require(crossIssue != null
                && crossIssue.Outcome == XLayoutOwnershipOutcome.CrossFrame,
                "cross-frame line reported");
            Require(crossIssue.FrameHandles.Count >= 2, "cross-frame names >= 2 frames");
            Require(!single.OwnershipIssues.Any(issue =>
                HandleEq(issue.Handle, fixture.HandleLineB)), "B-only line must not be reported");
            Require(!single.OwnershipIssues.Any(issue =>
                HandleEq(issue.Handle, fixture.HandleManualLabel)),
                "manual legacy text must not be reported");
            Require(!single.OwnershipIssues.Any(issue =>
                HandleEq(issue.Handle, fixture.HandleLegacyYellow)),
                "legacy unmarked yellow line must not be reported");

            // ---- 2) 全选：B 也进移动集，B-only 内容随 B；重叠区仍歧义。 ----
            FrameRegionCollection all = FrameRegionCollector.CollectForLayoutSafe(
                ctx, new[] { fixture.FrameA, fixture.FrameB });
            Require(all.Groups.Count == 2, "select-all groups = " + all.Groups.Count);
            FrameRegionGroup allA = all.Groups.First(group => HandleEq(group.Handle, fixture.HandleA));
            FrameRegionGroup allB = all.Groups.First(group => HandleEq(group.Handle, fixture.HandleB));
            Require(allB.EntityIds.Contains(fixture.LineB), "B-only line movable when B selected");
            Require(!allB.EntityIds.Contains(fixture.TextOverlap),
                "overlap text still ambiguous when both selected");
            Require(!allB.EntityIds.Contains(fixture.TextLong), "long text anchored in A stays with A");
            Require(all.StationaryFrames.Count == 1
                && HandleEq(all.StationaryFrames[0].Handle, fixture.HandleC),
                "select-all stationary = C only");
            Require(all.OwnershipIssues.Any(issue =>
                HandleEq(issue.Handle, fixture.HandleTextOverlap)), "overlap issue remains");

            // ---- 3) 事务前碰撞预检：原点 20000,5000 与静止框 C 重叠。 ----
            XLayoutFrameItem itemA = Item(groupA, "A");
            IReadOnlyList<XLayoutPlacement> collisionPlacements = XLayoutLayout.Arrange(
                new[] { itemA }, XLayoutArrangeContext.Empty,
                XLayoutArrangeMode.MachineReadiness, options.Spacing);
            List<XLayoutStationaryFrame> stationaries = single.StationaryFrames
                .Select(frame => new XLayoutStationaryFrame(frame.Handle, frame.Boundary))
                .ToList();
            XLayoutMovePlan collisionPlan = XLayoutMovePlan.Build(collisionPlacements,
                CollisionOriginX, CollisionOriginY, TargetOriginZ, stationaries,
                new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                {
                    [groupA.Handle] = groupA.Elevation
                });
            Require(collisionPlan.HasCollisions, "target collision with stationary C detected");
            Require(collisionPlan.Collisions.Any(collision =>
                    HandleEq(collision.MovingHandle, fixture.HandleA)
                    && HandleEq(collision.StationaryHandle, fixture.HandleC)),
                "collision names moving A and stationary C");

            // ---- 4) 正常原点：计划 + 写事务。 ----
            IReadOnlyList<XLayoutPlacement> placements = XLayoutLayout.Arrange(
                new[] { itemA }, XLayoutArrangeContext.Empty,
                XLayoutArrangeMode.MachineReadiness, options.Spacing);
            XLayoutMovePlan plan = XLayoutMovePlan.Build(placements,
                TargetOriginX, TargetOriginY, TargetOriginZ, stationaries,
                new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                {
                    [groupA.Handle] = groupA.Elevation
                });
            Require(!plan.HasCollisions, "normal origin has no collision");
            XLayoutMoveOperation operation = plan.Operations.Single();
            AssertRect(operation.Target, TargetOriginX, TargetOriginY - FrameHeight,
                TargetOriginX + FrameWidth, TargetOriginY, "plan target");
            Require(Math.Abs(operation.DisplacementX - TargetOriginX) < 1e-6
                && Math.Abs(operation.DisplacementY - (TargetOriginY - FrameHeight)) < 1e-6
                && Math.Abs(operation.DisplacementZ - (TargetOriginZ - 5000d)) < 1e-6,
                "plan displacements dx=" + operation.DisplacementX + " dy="
                + operation.DisplacementY + " dz=" + operation.DisplacementZ);

            var warningHandles = DuplicateMarkers(groupA.Handle);
            var groupsByHandle = new Dictionary<string, FrameRegionGroup>(
                StringComparer.OrdinalIgnoreCase) { [groupA.Handle] = groupA };
            XLayoutManagedWriter.WriteResult firstWrite = Apply(ctx, database, plan,
                groupsByHandle, options, warningHandles);
            Require(firstWrite.MovedFrames == 1, "first write moved frames = "
                + firstWrite.MovedFrames);
            Require(firstWrite.RowLabelsCreated == 1 && firstWrite.RowLabelsErased == 0,
                "first write label counts created=" + firstWrite.RowLabelsCreated
                + " erased=" + firstWrite.RowLabelsErased);
            Require(firstWrite.MarkersDrawn == 1 && firstWrite.MarkersErased == 0,
                "first write marker counts drawn=" + firstWrite.MarkersDrawn
                + " erased=" + firstWrite.MarkersErased);
            AssertMovedState(database, fixture, operation.Target, options, expectMarkers: true);

            // ---- 5) 同原点连续 10 次：托管标签/黄框数量+位置稳定，图框不再移动。 ----
            string firstLabelHandle = "";
            Point3d firstLabelPosition = Point3d.Origin;
            FrameRectangle firstMarkerBounds = null;
            SnapshotManaged(database, out int labelCount, out Point3d labelPosition,
                out string labelHandle, out int markerCount, out FrameRectangle markerBounds);
            Require(labelCount == 1 && markerCount == 4, "managed helpers after run 1: labels="
                + labelCount + " markers=" + markerCount);
            firstLabelHandle = labelHandle;
            firstLabelPosition = labelPosition;
            firstMarkerBounds = markerBounds;
            for (int run = 2; run <= 10; run++)
            {
                FrameRegionCollection repeatRegions = FrameRegionCollector.CollectForLayoutSafe(
                    ctx, new[] { fixture.FrameA });
                Require(repeatRegions.Groups.Count == 1, "run " + run + " groups");
                FrameRegionGroup repeatGroup = repeatRegions.Groups[0];
                XLayoutFrameItem repeatItem = Item(repeatGroup, "A");
                IReadOnlyList<XLayoutPlacement> repeatPlacements = XLayoutLayout.Arrange(
                    new[] { repeatItem }, XLayoutArrangeContext.Empty,
                    XLayoutArrangeMode.MachineReadiness, options.Spacing);
                XLayoutMovePlan repeatPlan = XLayoutMovePlan.Build(repeatPlacements,
                    TargetOriginX, TargetOriginY, TargetOriginZ,
                    repeatRegions.StationaryFrames.Select(frame =>
                        new XLayoutStationaryFrame(frame.Handle, frame.Boundary)).ToList(),
                    new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                    {
                        [repeatGroup.Handle] = repeatGroup.Elevation
                    });
                Require(!repeatPlan.HasCollisions, "run " + run + " collision");
                Require(repeatPlan.InPlaceCount == 1 && repeatPlan.MovingCount == 0,
                    "run " + run + " should be in place: inPlace="
                    + repeatPlan.InPlaceCount + " moving=" + repeatPlan.MovingCount);
                XLayoutManagedWriter.WriteResult repeatWrite = Apply(ctx, database,
                    repeatPlan, new Dictionary<string, FrameRegionGroup>(
                        StringComparer.OrdinalIgnoreCase) { [repeatGroup.Handle] = repeatGroup },
                    options, DuplicateMarkers(repeatGroup.Handle));
                Require(repeatWrite.MovedFrames == 0 && repeatWrite.SkippedInPlace == 1,
                    "run " + run + " moved=" + repeatWrite.MovedFrames
                    + " skipped=" + repeatWrite.SkippedInPlace);
                Require(repeatWrite.RowLabelsCreated == 0 && repeatWrite.RowLabelsErased == 0
                    && repeatWrite.RowLabelsReused == 1,
                    "run " + run + " labels created=" + repeatWrite.RowLabelsCreated
                    + " erased=" + repeatWrite.RowLabelsErased
                    + " updated=" + repeatWrite.RowLabelsUpdated
                    + " reused=" + repeatWrite.RowLabelsReused);
                Require(repeatWrite.MarkersDrawn == 1 && repeatWrite.MarkersErased == 4,
                    "run " + run + " markers drawn=" + repeatWrite.MarkersDrawn
                    + " erased=" + repeatWrite.MarkersErased);

                SnapshotManaged(database, out int repeatLabels, out Point3d repeatLabelPosition,
                    out string repeatLabelHandle, out int repeatMarkers,
                    out FrameRectangle repeatMarkerBounds);
                Require(repeatLabels == 1 && repeatMarkers == 4,
                    "run " + run + " managed counts labels=" + repeatLabels
                    + " markers=" + repeatMarkers);
                Require(HandleEq(repeatLabelHandle, firstLabelHandle),
                    "run " + run + " row label handle changed");
                Require(repeatLabelPosition.DistanceTo(firstLabelPosition) < 1e-6,
                    "run " + run + " row label position drifted to "
                    + repeatLabelPosition + " from " + firstLabelPosition);
                RequireRect(repeatMarkerBounds, firstMarkerBounds, "run " + run + " marker bounds");
                AssertMovedState(database, fixture, operation.Target, options,
                    expectMarkers: true, skipManagedSnapshot: true);
            }

            // ---- 6) 黄框开→关：旧托管黄框清理、标签位置不跳、历史手工实体不删。 ----
            XLayoutRuntimeOptions markersOff = XLayoutRuntimeOptions.Create(LayoutSpacing,
                LabelHeight, LabelDistance, warningMarker: false,
                labelClearanceGap: LabelGap);
            FrameRegionCollection offRegions = FrameRegionCollector.CollectForLayoutSafe(
                ctx, new[] { fixture.FrameA });
            FrameRegionGroup offGroup = offRegions.Groups[0];
            IReadOnlyList<XLayoutPlacement> offPlacements = XLayoutLayout.Arrange(
                new[] { Item(offGroup, "A") }, XLayoutArrangeContext.Empty,
                XLayoutArrangeMode.MachineReadiness, markersOff.Spacing);
            XLayoutMovePlan offPlan = XLayoutMovePlan.Build(offPlacements,
                TargetOriginX, TargetOriginY, TargetOriginZ,
                offRegions.StationaryFrames.Select(frame =>
                    new XLayoutStationaryFrame(frame.Handle, frame.Boundary)).ToList(),
                new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                {
                    [offGroup.Handle] = offGroup.Elevation
                });
            XLayoutManagedWriter.WriteResult offWrite = Apply(ctx, database, offPlan,
                new Dictionary<string, FrameRegionGroup>(StringComparer.OrdinalIgnoreCase)
                {
                    [offGroup.Handle] = offGroup
                }, markersOff, DuplicateMarkers(offGroup.Handle));
            Require(offWrite.MarkersErased == 4 && offWrite.MarkersDrawn == 0,
                "toggle off erased=" + offWrite.MarkersErased + " drawn="
                + offWrite.MarkersDrawn);
            Require(offWrite.RowLabelsReused == 1 && offWrite.RowLabelsUpdated == 0,
                "toggle off label reused=" + offWrite.RowLabelsReused
                + " updated=" + offWrite.RowLabelsUpdated);
            SnapshotManaged(database, out int offLabels, out Point3d offLabelPosition,
                out string offLabelHandle, out int offMarkers, out FrameRectangle offMarkerBounds);
            Require(offLabels == 1 && offMarkers == 0, "toggle off labels=" + offLabels
                + " markers=" + offMarkers);
            Require(HandleEq(offLabelHandle, firstLabelHandle),
                "toggle off row label handle changed");
            Require(offLabelPosition.DistanceTo(firstLabelPosition) < 1e-6,
                "toggle off row label position jumped to " + offLabelPosition);
            AssertLegacyEntitiesPreserved(database, fixture);
            AssertMovedState(database, fixture, operation.Target, options,
                expectMarkers: false, skipManagedSnapshot: true);

            // 再开：黄框恢复 4 条，标签仍复用且位置不变。
            XLayoutManagedWriter.WriteResult onWrite = Apply(ctx, database, offPlan,
                new Dictionary<string, FrameRegionGroup>(StringComparer.OrdinalIgnoreCase)
                {
                    [offGroup.Handle] = offGroup
                }, options, DuplicateMarkers(offGroup.Handle));
            Require(onWrite.MarkersDrawn == 1 && onWrite.MarkersErased == 0,
                "toggle back on drawn=" + onWrite.MarkersDrawn + " erased="
                + onWrite.MarkersErased);
            SnapshotManaged(database, out int onLabels, out Point3d onLabelPosition,
                out _, out int onMarkers, out FrameRectangle onMarkerBounds);
            Require(onLabels == 1 && onMarkers == 4, "toggle on labels=" + onLabels
                + " markers=" + onMarkers);
            Require(onLabelPosition.DistanceTo(firstLabelPosition) < 1e-6,
                "toggle on row label position jumped to " + onLabelPosition);
            RequireRect(onMarkerBounds, firstMarkerBounds, "toggle on marker bounds");
            AssertLegacyEntitiesPreserved(database, fixture);

            AssertRowHistoryAndPartialOwnership(ctx, fixture, options, markersOff,
                firstLabelPosition, firstLabelHandle);

            // ---- 8) XL-011 旋转 UCS：拾取点按 UCS→WCS 转换；边界/位移为 WCS。 ----
            AssertUcsOriginContract();
            Require(XLayoutFeature.ShouldRetryAfterCollision(PromptStatus.OK, "R")
                && XLayoutFeature.ShouldRetryAfterCollision(PromptStatus.Keyword, "r")
                && !XLayoutFeature.ShouldRetryAfterCollision(PromptStatus.OK, "C")
                && !XLayoutFeature.ShouldRetryAfterCollision(PromptStatus.None, "")
                && !XLayoutFeature.ShouldRetryAfterCollision(PromptStatus.Cancel, "R"),
                "retry only when R is explicitly selected");
            AssertMarkerColors(ctx, fixture, options);
            AssertStationaryBounds(ctx, definition);
            AssertDetachedGraphicOwnership(ctx, definition);
            AssertMatrixLabels(ctx, definition);
        }

        private static void AssertMatrixLabels(CadContext ctx, ObjectId definition)
        {
            const double left = 600000, top = 50000, splitLeft = 650000;
            const double step = FrameWidth + LayoutSpacing;
            const XLayoutArrangeMode matrix = XLayoutArrangeMode.MachineByUpstream;
            var options = XLayoutRuntimeOptions.Create(LayoutSpacing, LabelHeight, LabelDistance,
                warningMarker: false, labelClearanceGap: LabelGap);
            var frames = new ObjectId[3];
            var owners = new string[3];
            var manualPoint = new Point3d(left + FrameWidth / 2, top + 3000, TargetOriginZ);
            ObjectId manual;
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                for (int i = 0; i < frames.Length; i++)
                {
                    frames[i] = AddFrame(ctx, tr, definition, 500000 + step * i, 0, 0);
                    owners[i] = Handle(tr, frames[i]);
                }
                manual = AddText(ctx, tr, StyleManager.GetDrawingStandardStyle(ctx, tr),
                    "UP-1", manualPoint, LabelHeight);
                tr.Commit();
            }

            // A/C 共用右列，B 独占左列。首行左格为空，B 的行首和列头具有相同的所有者。
            XLayoutManagedWriter.WriteResult Arrange(XLayoutArrangeMode mode, double x,
                params ObjectId[] selection)
            {
                var regions = FrameRegionCollector.CollectForLayoutSafe(ctx, selection);
                Require(regions.Groups.Count == selection.Length, "XY frame selection");
                var items = regions.Groups.Select(g =>
                {
                    int index = Array.IndexOf(frames, g.FrameId);
                    return new XLayoutFrameItem("XY-" + index, "C", g.Boundary, g.Handle,
                        index == 1 ? "UP-1" : "UP-2");
                });
                var placements = XLayoutLayout.Arrange(items, XLayoutArrangeContext.Empty,
                    mode, options.Spacing);
                var plan = XLayoutMovePlan.Build(placements, x, top, TargetOriginZ,
                    regions.StationaryFrames.Select(f => new XLayoutStationaryFrame(f.Handle, f.Boundary)),
                    regions.Groups.ToDictionary(g => g.Handle, g => g.Elevation));
                Require(!plan.HasCollisions, "XY fixture collision");
                return Apply(ctx, ctx.Db, plan, regions.Groups.ToDictionary(g => g.Handle), options, null);
            }

            Dictionary<string, (ObjectId Id, Point3d Point)> Snapshot(bool initial = false)
            {
                var found = new Dictionary<string, (ObjectId Id, Point3d Point)>();
                using var tr = ctx.Db.TransactionManager.StartTransaction();
                var space = (BlockTableRecord)tr.GetObject(ctx.Db.CurrentSpaceId, OpenMode.ForRead);
                var legacy = Read<DBText>(tr, manual);
                Require(legacy.TextString == "UP-1" && legacy.Position.DistanceTo(manualPoint) < 1e-6
                    && !XLayoutRowLabel.TryGetColumnHandles(legacy, out _)
                    && !XLayoutRowLabel.TryRead(legacy, out _, out _, out _), "XY changed manual text");
                foreach (ObjectId id in space)
                {
                    if (id.IsErased || !(tr.GetObject(id, OpenMode.ForRead) is DBText label)) continue;
                    bool column = XLayoutRowLabel.TryGetColumnHandles(label, out var cols);
                    bool row = XLayoutRowLabel.TryRead(label, out var rows, out var origin, out var history);
                    Require(!column || !row, "XY mixed row and column metadata");
                    string[] handles = column ? cols : rows;
                    if (!handles.Any(owners.Contains)) continue;
                    if (history)
                    {
                        Require(!initial, "XY repeat left a historical row");
                        continue;
                    }
                    string key = (column ? "C:" : "R:") + XLayoutRowLabel.Signature(handles);
                    Require(!found.ContainsKey(key), "duplicate XY label " + key);
                    if (column)
                    {
                        Require(label.Justify == AttachmentPoint.BottomCenter
                            && label.TextString == (handles.Contains(owners[1]) ? "UP-1" : "UP-2")
                            && label.AlignmentPoint.Y > top
                            && Math.Abs(label.AlignmentPoint.Z - TargetOriginZ) < 1e-6,
                            "XY column alignment " + key);
                    }
                    else if (initial)
                        Require(origin.HasValue && Math.Abs(origin.Value.X - left) < 1e-6
                            && label.Position.X < left, "sparse XY row not at grid left");
                    found.Add(key, (id, column ? label.AlignmentPoint : label.Position));
                }
                return found;
            }

            string a = "C:" + owners[0], b = "C:" + owners[1], c = "C:" + owners[2];
            string shared = "C:" + XLayoutRowLabel.Signature(new[] { owners[0], owners[2] });
            var first = Arrange(matrix, left, frames);
            var initial = Snapshot(true);
            Require(first.ColumnLabels == 2 && initial.Count == 5
                && initial[b].Id != initial["R:" + owners[1]].Id
                && Math.Abs(initial[b].Point.X - left - FrameWidth / 2) < 1e-6
                && Math.Abs(initial[shared].Point.X - left - step - FrameWidth / 2) < 1e-6,
                "XY first layout or same-owner labels");
            var repeat = Arrange(matrix, left, frames);
            var again = Snapshot(true);
            Require(repeat.ColumnLabels == 2 && repeat.ColumnLabelsErased == 0
                && repeat.RowLabelsCreated == 0 && again.Count == initial.Count
                && initial.All(p => again[p.Key].Id == p.Value.Id
                    && again[p.Key].Point.DistanceTo(p.Value.Point) < 1e-6), "XY repeat drift or duplicate");

            var split = Arrange(matrix, splitLeft, frames[0]);
            var partial = Snapshot();
            Require(split.ColumnLabels == 1 && split.ColumnLabelsErased == 0 && partial.Count == 6
                && partial[b].Id == initial[b].Id && partial[c].Id == initial[shared].Id
                && partial[c].Point.DistanceTo(initial[shared].Point) < 1e-6
                && partial[a].Id != partial[c].Id, "XY split lost stationary owners");
            var one = Arrange(XLayoutArrangeMode.MachineIdOrder, splitLeft, frames[0]);
            var remaining = Snapshot();
            Require(one.ColumnLabels == 0 && one.ColumnLabelsErased == 1 && remaining.Count == 5
                && !remaining.ContainsKey(a) && remaining[b].Id == initial[b].Id
                && remaining[c].Id == initial[shared].Id, "partial XY exit erased unrelated labels");
            var all = Arrange(XLayoutArrangeMode.MachineIdOrder, 690000, frames);
            var final = Snapshot();
            Require(all.ColumnLabels == 0 && all.ColumnLabelsErased == 2 && final.Count == 3
                && owners.All(h => final.ContainsKey("R:" + h)), "XY exit left column labels");
        }

        private static void AssertDetachedGraphicOwnership(CadContext ctx, ObjectId definition)
        {
            ObjectId first, second, graphic, upstream;
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                first = AddFrame(ctx, tr, definition, 400000, 0, 0);
                second = AddFrame(ctx, tr, definition, 410000, 0, 0);
                var blocks = (BlockTable)tr.GetObject(ctx.Db.BlockTableId, OpenMode.ForWrite);
                ObjectId Displaced(string name)
                {
                    var symbol = new BlockTableRecord { Name = name };
                    var symbolId = blocks.Add(symbol);
                    tr.AddNewlyCreatedDBObject(symbol, true);
                    var line = new Line(new Point3d(-10000, 0, 0), new Point3d(-9950, 30, 0));
                    symbol.AppendEntity(line);
                    tr.AddNewlyCreatedDBObject(line, true);
                    return ctx.AddToCurrentSpace(tr, new BlockReference(new Point3d(410200, 200, 0), symbolId));
                }
                graphic = Displaced("OffsetGraphic");
                upstream = Displaced("upstream_info_offset_test");
                tr.Commit();
            }
            var layout = FrameRegionCollector.CollectForLayout(ctx, new[] { first, second });
            Require(layout.Groups.Single(g => g.FrameId == first).EntityIds.Contains(graphic)
                && layout.Groups.Single(g => g.FrameId == second).EntityIds.Contains(upstream),
                "detached graphic or upstream insert was assigned to the wrong frame");
            var onlyFirst = FrameRegionCollector.CollectForLayoutSafe(ctx, new[] { first });
            var onlySecond = FrameRegionCollector.CollectForLayoutSafe(ctx, new[] { second });
            Require(onlyFirst.Groups.Single().EntityIds.Contains(graphic)
                && !onlySecond.Groups.Single().EntityIds.Contains(graphic)
                && onlySecond.Groups.Single().EntityIds.Contains(upstream),
                "the neighbour stole a static graphic or lost its identity block");
        }

        private static void AssertStationaryBounds(CadContext ctx, ObjectId definition)
        {
            ObjectId selected, rotated, shared, local, openBorder, ownTable, overlapTable;
            using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
            {
                selected = AddFrame(ctx, tr, definition, 200000, 0, 0);
                rotated = AddFrame(ctx, tr, definition, 201000, 0, 0);
                ((BlockReference)tr.GetObject(rotated, OpenMode.ForWrite)).Rotation = Math.PI / 2;
                // 旋转后静止框覆盖 X=200400..201000，Y=0..1000。
                shared = AddLine(ctx, tr, new Point3d(200500, 100, 0), new Point3d(200700, 100, 0));
                local = AddLine(ctx, tr, new Point3d(200010, 100, 0), new Point3d(200100, 100, 0));
                ObjectId AddTable(double x)
                {
                    var table = new Table();
                    table.SetDatabaseDefaults(ctx.Db);
                    table.SetSize(3, 2);
                    table.SetColumnWidth(60);
                    table.SetRowHeight(30);
                    table.Position = new Point3d(x, 400, 0);
                    table.Cells[2, 1].TextString = "1.5";
                    table.GenerateLayout();
                    return ctx.AddToCurrentSpace(tr, table);
                }
                ownTable = AddTable(200100);
                overlapTable = AddTable(200500);

                var blocks = (BlockTable)tr.GetObject(ctx.Db.BlockTableId, OpenMode.ForWrite);
                var malformed = new BlockTableRecord { Name = FrameRegionCollector.XFrameName };
                ObjectId id = blocks.Add(malformed);
                tr.AddNewlyCreatedDBObject(malformed, true);
                var diagonal = new Line(Point3d.Origin, new Point3d(400, 300, 0));
                malformed.AppendEntity(diagonal);
                tr.AddNewlyCreatedDBObject(diagonal, true);
                openBorder = AddFrame(ctx, tr, id, 220000, 0, 0);
                tr.Commit();
            }
            var regions = FrameRegionCollector.CollectForLayoutSafe(ctx, new[] { selected });
            var active = regions.Groups.Single();
            Require(active.EntityIds.Contains(local) && !active.EntityIds.Contains(shared),
                "rotated stationary frame protects its contents");
            var stationary = regions.StationaryFrames;
            AssertRect(stationary.Single(x => x.FrameId == rotated).Boundary,
                200400, 0, 201000, 1000, "rotated stationary frame");
            AssertRect(stationary.Single(x => x.FrameId == openBorder).Boundary,
                220000, 0, 220400, 300, "stationary insert extents");
            var placements = XLayoutLayout.Arrange(new[] { Item(active, "Test") });
            bool Collision(double x) => XLayoutMovePlan.Build(placements, x, 600, 0,
                stationary.Select(f => new XLayoutStationaryFrame(f.Handle, f.Boundary))).HasCollisions;
            Require(Collision(200700) && Collision(220000) && !Collision(210000),
                "protect only occupied destinations");
            var invalid = FrameRegionCollector.CollectForLayoutSafe(ctx, new[] { rotated, openBorder });
            Require(invalid.Groups.Count == 0 && invalid.RejectedFrames.Count == 2,
                "stationary bounds must not authorize moving invalid frames");
            var mixed = new[] { selected, rotated, openBorder };
            var stats = FrameRegionCollector.CollectForStatistics(ctx, mixed);
            var valid = stats.Groups.Single();
            Require(stats.SelectedFrameCount == 3 && stats.RejectedFrames.Count == 2
                && valid.EntityIds.Contains(ownTable) && !valid.EntityIds.Contains(overlapTable),
                "XSTS must keep the valid table without counting the overlap");
            var write = FrameRegionCollector.Collect(ctx, mixed);
            Require(write.Errors.Count == 2 && !write.Groups.Single().EntityIds.Contains(ownTable),
                "mixed invalid selection must still stop the write path");
        }

        // 同一对实际图框连续重排。读回每张图框的四条 LINE，覆盖配对、着色与旧线清理。
        private static void AssertMarkerColors(CadContext ctx, Fixture fixture,
            XLayoutRuntimeOptions options)
        {
            MachineRow Row(string circuit, string upstream) => new MachineRow
                { MachineId = MachineId, CircuitName = circuit, Fr = upstream };
            var rows = new List<MachineRow> { Row("Pump", "PP-A"),
                Row("Fan", "PP-B"), Row("Fan", "PP-C") };
            var workbook = new XLayoutWorkbookContext(true,
                new Dictionary<string, List<MachineRow>>
                {
                    [IdentityTextNormalizer.Key(MachineId)] = rows
                }, rows, null);

            XLayoutManagedWriter.WriteResult Arrange(MachineRow first, MachineRow second)
            {
                FrameRegionCollection regions = FrameRegionCollector.CollectForLayoutSafe(
                    ctx, new[] { fixture.FrameA, fixture.FrameB });
                Require(regions.Errors.Count == 0 && regions.Groups.Count == 2,
                    "marker fixture collection");
                var groups = regions.Groups.ToDictionary(group => group.Handle,
                    StringComparer.OrdinalIgnoreCase);
                var items = regions.Groups.Select(group =>
                {
                    MachineRow row = HandleEq(group.Handle, fixture.HandleA) ? first : second;
                    return new XLayoutFrameItem(MachineId, row.CircuitName, group.Boundary,
                        group.Handle, row.Fr, string.IsNullOrEmpty(row.Fr)
                            ? "" : CircuitIdentityKey.Of(row));
                }).ToList();
                var markers = new Dictionary<string, XLayoutMarkerKind>(StringComparer.OrdinalIgnoreCase);
                var summaries = XLayoutCircuitStatus.Evaluate(items, workbook, markers);
                var placements = XLayoutLayout.Arrange(items,
                    XLayoutCircuitStatus.BuildArrangeContext(workbook, summaries),
                    XLayoutArrangeMode.MachineReadiness, options.Spacing);
                var plan = XLayoutMovePlan.Build(placements, 80000d, TargetOriginY, TargetOriginZ,
                    regions.StationaryFrames.Select(frame =>
                        new XLayoutStationaryFrame(frame.Handle, frame.Boundary)).ToList(),
                    regions.Groups.ToDictionary(group => group.Handle, group => group.Elevation,
                        StringComparer.OrdinalIgnoreCase));
                Require(!plan.HasCollisions, "marker fixture collision");
                return Apply(ctx, ctx.Db, plan, groups, options, markers);
            }

            void Check(string owner, int color)
            {
                var ids = new HashSet<ObjectId>();
                SnapshotManaged(ctx.Db, out _, out _, out _, out int count, out _,
                    markerOwner: owner, markerIds: ids);
                Require(count == (color == 0 ? 0 : 4), "marker line count for " + owner + ": " + count);
                using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId id in ids)
                    {
                        var line = (Line)transaction.GetObject(id, OpenMode.ForRead);
                        Require(line.ColorIndex == color, "ACI for " + owner
                            + ": expected " + color + ", actual " + line.ColorIndex);
                    }
                }
            }

            var duplicate = Arrange(rows[0], rows[0]);
            Require(duplicate.DuplicateMarkers == 2 && duplicate.MarkersDrawn == 2,
                "both members of a duplicate pair must be outlined");
            Check(fixture.HandleA, 2);
            Check(fixture.HandleB, 2);
            var mixed = Arrange(Row("Pump", "PP-OLD"), Row("Fan", ""));
            Require(mixed.MarkersErased == 8 && mixed.ConflictMarkers == 1
                && mixed.PendingMarkers == 1 && mixed.MarkersDrawn == 2, "mixed marker counts");
            Check(fixture.HandleA, 1);
            Check(fixture.HandleB, 30);
            var resolved = Arrange(rows[1], rows[2]);
            Require(resolved.MarkersErased == 8 && resolved.MarkersDrawn == 0,
                "legitimate same-name circuits must have no markers");
            Check(fixture.HandleA, 0);
            Check(fixture.HandleB, 0);
            AssertLegacyEntitiesPreserved(ctx.Db, fixture);
        }

        private static void AssertRowHistoryAndPartialOwnership(CadContext ctx, Fixture fixture,
            XLayoutRuntimeOptions markersOn, XLayoutRuntimeOptions markersOff,
            Point3d firstPosition, string firstHandle)
        {
            double originY = TargetOriginY;
            XLayoutManagedWriter.WriteResult Arrange(double originX,
                XLayoutRuntimeOptions options, short color, params ObjectId[] selection)
            {
                FrameRegionCollection regions = FrameRegionCollector.CollectForLayoutSafe(
                    ctx, selection);
                Require(regions.Errors.Count == 0 && regions.Groups.Count == selection.Length,
                    "partial row collection: " + string.Join(" | ", regions.Errors));
                var groups = regions.Groups.ToDictionary(group => group.Handle,
                    StringComparer.OrdinalIgnoreCase);
                var placements = XLayoutLayout.Arrange(regions.Groups.Select(group =>
                    Item(group, HandleEq(group.Handle, fixture.HandleA) ? "A" : "B")).ToList(),
                    XLayoutArrangeContext.Empty, XLayoutArrangeMode.MachineReadiness, options.Spacing);
                var plan = XLayoutMovePlan.Build(placements, originX, originY, TargetOriginZ,
                    regions.StationaryFrames.Select(frame =>
                        new XLayoutStationaryFrame(frame.Handle, frame.Boundary)).ToList(),
                    regions.Groups.ToDictionary(group => group.Handle, group => group.Elevation,
                        StringComparer.OrdinalIgnoreCase));
                Require(!plan.HasCollisions, "partial row collision");
                return Apply(ctx, ctx.Db, plan, groups, options,
                    DuplicateMarkers(groups.Keys.ToArray()), color);
            }

            // 模拟异地排版时机台由绿转红。旧文字仍为绿色，且退出活动标签集合。
            const double newOriginX = 40000d;
            Point3d newPosition = firstPosition + new Vector3d(newOriginX - TargetOriginX, 0, 0);
            string movedHandle = null;
            for (int run = 0; run < 2; run++)
            {
                Arrange(newOriginX, markersOn, 1, fixture.FrameA);
                Require(HandleEq(AssertMachineLabelAt(ctx.Db, firstPosition, 3), firstHandle),
                    "original label replaced after move");
                string active = AssertMachineLabelAt(ctx.Db, newPosition, 1, fixture.HandleA);
                Require(run == 0 || HandleEq(active, movedHandle), "repeat replaced active label");
                movedHandle = active;
            }
            Arrange(TargetOriginX, markersOn, 3, fixture.FrameA);
            string returned = AssertMachineLabelAt(ctx.Db, firstPosition, 3, fixture.HandleA);
            Require(HandleEq(returned, firstHandle), "return did not reactivate original label");
            Require(HandleEq(AssertMachineLabelAt(ctx.Db, newPosition, 1), movedHandle),
                "red label lost on return");

            // 合排 A+B 时也保留 A 原位标签。再单独移走 A 时，合排行标签只改归属。
            var joined = Arrange(30000d, markersOn, 3, fixture.FrameA, fixture.FrameB);
            Require(HandleEq(AssertMachineLabelAt(ctx.Db, firstPosition, 3), returned),
                "original A label lost after joining A+B");
            Require(joined.RowLabelsCreated == 1 && joined.MarkersDrawn == 2,
                "expected A+B in one row with two markers");
            string both = XLayoutRowLabel.Signature(new[] { fixture.HandleA, fixture.HandleB });
            var originalLines = new HashSet<ObjectId>();
            SnapshotManaged(ctx.Db, out int shared, out Point3d position, out string original,
                out int lines, out FrameRectangle bounds, both, fixture.HandleB, originalLines);
            Require(shared == 1 && lines == 4, "missing shared label or B marker");

            string labelA = null;
            for (int run = 0; run < 2; run++)
            {
                var write = Arrange(50000d, markersOff, 3, fixture.FrameA);
                Require(write.RowLabelsErased == 0 && write.MarkersDrawn == 0
                    && write.MarkersErased == (run == 0 ? 4 : 0)
                    && write.RowLabelsCreated == (run == 0 ? 1 : 0)
                    && write.RowLabelsUpdated == (run == 0 ? 1 : 0)
                    && write.RowLabelsReused == run, "partial write counters run " + run);
                SnapshotManaged(ctx.Db, out int countA, out _, out string currentA,
                    out int linesA, out _, fixture.HandleA, fixture.HandleA);
                Require(countA == 1 && linesA == 0 && !HandleEq(currentA, original)
                    && (run == 0 || HandleEq(currentA, labelA)), "A label or markers changed");
                labelA = currentA;
                var remainingLines = new HashSet<ObjectId>();
                SnapshotManaged(ctx.Db, out int countB, out Point3d currentPos, out string currentB,
                    out _, out FrameRectangle currentBounds, fixture.HandleB, fixture.HandleB,
                    remainingLines);
                Require(countB == 1 && HandleEq(currentB, original)
                    && currentPos.DistanceTo(position) < 1e-6, "B lost its original label");
                Require(originalLines.SetEquals(remainingLines), "B marker lines replaced");
                RequireRect(currentBounds, bounds, "B marker bounds");
                AssertLegacyEntitiesPreserved(ctx.Db, fixture);
            }

            // B 占用 A 旧行时，A 的绿色文字留在原处，B 的新标签要避开它。
            Arrange(TargetOriginX, markersOff, 1, fixture.FrameB);
            Require(HandleEq(AssertMachineLabelAt(ctx.Db, firstPosition, 3), firstHandle),
                "another row changed the historical label");
            SnapshotManaged(ctx.Db, out int activeB, out Point3d positionB, out _,
                out _, out _, fixture.HandleB);
            Require(activeB == 1 && positionB.DistanceTo(firstPosition) > LabelHeight,
                "new label overlaps old row");
            AssertMachineLabelAt(ctx.Db, positionB, 1, fixture.HandleB);

            // A 先移走后，B 回到原行首必须认回共用的原标签，不能把第二列当作行首。
            Arrange(30000d, markersOff, 3, fixture.FrameB);
            Require(HandleEq(AssertMachineLabelAt(ctx.Db, position, 3, fixture.HandleB), original),
                "partial row lost its original anchor on return");

            // 仅下移 1 mm，基线不同但字形仍会重叠。
            originY -= 1d;
            Arrange(30000d, markersOff, 1, fixture.FrameB);
            AssertMachineLabelAt(ctx.Db, position, 3);
            SnapshotManaged(ctx.Db, out int shiftedCount, out Point3d shifted, out _,
                out _, out _, fixture.HandleB);
            Require(shiftedCount == 1 && Math.Abs(shifted.X - position.X) > LabelHeight
                && Math.Abs(shifted.Y - position.Y + 1d) < 1e-6, "nearby rows overlap");
        }

        // 直接数落在该位置的文字，避免只检查活动标签而漏掉重叠的历史文字。
        private static string AssertMachineLabelAt(Database database, Point3d position,
            short color, string activeOwner = null)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)transaction.GetObject(
                    database.CurrentSpaceId, OpenMode.ForRead);
                DBText label = null;
                foreach (ObjectId id in space)
                {
                    if (!(transaction.GetObject(id, OpenMode.ForRead, true) is DBText text)
                        || text.IsErased || text.Position.DistanceTo(position) > 1e-6) continue;
                    Require(label == null, "overlapping labels at " + position);
                    label = text;
                }
                Require(label != null && label.TextString == MachineId && label.ColorIndex == color
                    && Math.Abs(label.Height - LabelHeight) < 1e-6, "unexpected label at " + position);
                bool active = XLayoutRowLabel.TryGetHandles(label, out string[] owners);
                Require(activeOwner == null ? !active
                    : active && HandleEq(XLayoutRowLabel.Signature(owners), activeOwner),
                    "unexpected label ownership at " + position);
                return label.Handle.ToString();
            }
        }

        private static void AssertUcsOriginContract()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            Editor editor = document.Editor;
            Matrix3d original = editor.CurrentUserCoordinateSystem;
            try
            {
                Matrix3d rotated = Matrix3d.Displacement(new Vector3d(1000, 2000, 0))
                    * Matrix3d.Rotation(Math.PI / 2d, Vector3d.ZAxis, Point3d.Origin);
                editor.CurrentUserCoordinateSystem = rotated;
                Matrix3d ucs = editor.CurrentUserCoordinateSystem;
                CoordinateSystem3d axes = ucs.CoordinateSystem3d;
                Require(Math.Abs(axes.Xaxis.X) < 1e-6
                    && Math.Abs(axes.Xaxis.Y - 1d) < 1e-6,
                    "rotated UCS not active: xaxis=" + axes.Xaxis);
                var local = new Point3d(10, 20, 30);
                Point3d expected = axes.Origin + axes.Xaxis * 10d + axes.Yaxis * 20d
                    + axes.Zaxis * 30d;
                Point3d actual = XLayoutFeature.ResolveLayoutOrigin(local, ucs);
                Require(actual.DistanceTo(expected) < 1e-6,
                    "UCS->WCS origin conversion actual=" + actual + " expected=" + expected
                    + " axes origin=" + axes.Origin + " x=" + axes.Xaxis + " y=" + axes.Yaxis);
                Require(actual.DistanceTo(local) > 1000,
                    "UCS->WCS conversion was identity");
            }
            finally
            {
                editor.CurrentUserCoordinateSystem = original;
            }
        }

        private static Fixture CreateFixture(CadContext ctx, Database database, ObjectId definition)
        {
            var fixture = new Fixture();
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                ObjectId style = StyleManager.GetDrawingStandardStyle(ctx, transaction);
                // A（选中，Z=5000）与 B（未选中，与 A 重叠）以及 C（未选中，碰撞目标）。
                fixture.FrameA = AddFrame(ctx, transaction, definition, 0, 0, 5000);
                fixture.FrameB = AddFrame(ctx, transaction, definition, 500, 0, 0);
                fixture.FrameC = AddFrame(ctx, transaction, definition, 20500, 4400, 0);
                fixture.HandleA = Handle(transaction, fixture.FrameA);
                fixture.HandleB = Handle(transaction, fixture.FrameB);
                fixture.HandleC = Handle(transaction, fixture.FrameC);

                fixture.LineA = AddLine(ctx, transaction,
                    new Point3d(100, 100, 5000), new Point3d(400, 100, 5000));
                fixture.HandleLineA = Handle(transaction, fixture.LineA);
                fixture.LineB = AddLine(ctx, transaction,
                    new Point3d(1200, 100, 0), new Point3d(1400, 100, 0));
                fixture.HandleLineB = Handle(transaction, fixture.LineB);
                fixture.TextOverlap = AddText(ctx, transaction, style, "OVERLAP",
                    new Point3d(700, 300, 0), 50);
                fixture.HandleTextOverlap = Handle(transaction, fixture.TextOverlap);
                // 长文本：锚点在 A 内（x=200，B 从 500 开始），外包框伸进 B。
                fixture.TextLong = AddText(ctx, transaction, style,
                    "LONG-LABEL-0123456789-ABCDEFGHIJ", new Point3d(200, 500, 5000), 50);
                fixture.HandleTextLong = Handle(transaction, fixture.TextLong);
                // 跨框图元：从 A 附近横跨到 C。
                fixture.LineCross = AddLine(ctx, transaction,
                    new Point3d(100, 200, 5000), new Point3d(21000, 4700, 0));
                fixture.HandleLineCross = Handle(transaction, fixture.LineCross);
                // 历史手工黄线（无托管 XData）与手工文字：不得被清理/移动。
                fixture.LegacyYellowLine = ctx.AddToCurrentSpace(transaction, EntityFactory.Line(ctx,
                    new Point3d(0, -300, 5000), new Point3d(1000, -300, 5000), colorIndex: 2));
                fixture.HandleLegacyYellow = Handle(transaction, fixture.LegacyYellowLine);
                fixture.ManualLabel = AddText(ctx, transaction, style, MachineId,
                    new Point3d(-2000, 300, 5000), 50);
                fixture.HandleManualLabel = Handle(transaction, fixture.ManualLabel);
                transaction.Commit();
            }
            return fixture;
        }

        private static XLayoutFrameItem Item(FrameRegionGroup group, string circuit)
            => new XLayoutFrameItem(MachineId, circuit, group.Boundary, group.Handle);

        private static Dictionary<string, XLayoutMarkerKind> DuplicateMarkers(params string[] handles)
            => handles.ToDictionary(handle => handle, _ => XLayoutMarkerKind.Duplicate,
                StringComparer.OrdinalIgnoreCase);

        private static XLayoutManagedWriter.WriteResult Apply(CadContext ctx, Database database,
            XLayoutMovePlan plan, IReadOnlyDictionary<string, FrameRegionGroup> groups,
            XLayoutRuntimeOptions options, IReadOnlyDictionary<string, XLayoutMarkerKind> warningHandles,
            short color = 3)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                XLayoutManagedWriter.WriteResult result = XLayoutManagedWriter.Apply(ctx,
                    transaction, plan, groups, row => color, options, warningHandles);
                transaction.Commit();
                return result;
            }
        }

        private static void AssertMovedState(Database database, Fixture fixture,
            FrameRectangle target, XLayoutRuntimeOptions options, bool expectMarkers,
            bool skipManagedSnapshot = false)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                BlockReference frameA = Read<BlockReference>(transaction, fixture.FrameA);
                Point3d expectedA = new Point3d(target.MinX, target.MinY, TargetOriginZ);
                Require(frameA.Position.DistanceTo(expectedA) < 1e-6,
                    "frame A at " + frameA.Position + " expected " + expectedA);
                BlockReference frameB = Read<BlockReference>(transaction, fixture.FrameB);
                Require(frameB.Position.DistanceTo(new Point3d(500, 0, 0)) < 1e-6,
                    "unselected frame B moved to " + frameB.Position);
                BlockReference frameC = Read<BlockReference>(transaction, fixture.FrameC);
                Require(frameC.Position.DistanceTo(new Point3d(20500, 4400, 0)) < 1e-6,
                    "unselected frame C moved to " + frameC.Position);

                Line lineA = Read<Line>(transaction, fixture.LineA);
                Require(lineA.StartPoint.DistanceTo(new Point3d(100 + target.MinX,
                        100 + target.MinY, TargetOriginZ)) < 1e-6
                    && lineA.EndPoint.DistanceTo(new Point3d(400 + target.MinX,
                        100 + target.MinY, TargetOriginZ)) < 1e-6,
                    "A-only line moved to " + lineA.StartPoint + ".." + lineA.EndPoint);

                Line lineB = Read<Line>(transaction, fixture.LineB);
                Require(lineB.StartPoint.DistanceTo(new Point3d(1200, 100, 0)) < 1e-6,
                    "B-only line moved to " + lineB.StartPoint);
                Line lineCross = Read<Line>(transaction, fixture.LineCross);
                Require(lineCross.StartPoint.DistanceTo(new Point3d(100, 200, 5000)) < 1e-6
                    && lineCross.EndPoint.DistanceTo(new Point3d(21000, 4700, 0)) < 1e-6,
                    "cross-frame line moved to " + lineCross.StartPoint);
                DBText overlap = Read<DBText>(transaction, fixture.TextOverlap);
                Require(overlap.Position.DistanceTo(new Point3d(700, 300, 0)) < 1e-6,
                    "overlap text moved to " + overlap.Position);
                DBText longText = Read<DBText>(transaction, fixture.TextLong);
                Require(longText.Position.DistanceTo(new Point3d(200 + target.MinX,
                        500 + target.MinY, TargetOriginZ)) < 1e-6,
                    "long label anchored in A moved to " + longText.Position);
                AssertLegacyEntitiesPreserved(transaction, fixture);

                if (skipManagedSnapshot) return;
                DBText rowLabel = null;
                var markerLines = new List<Line>();
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(
                    database.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead, true) as Entity;
                    if (entity == null || entity.IsErased) continue;
                    if (entity is DBText text
                        && XLayoutRowLabel.TryGetHandles(text, out string[] handles))
                    {
                        if (handles.Any(handle => HandleEq(handle, fixture.HandleA)))
                            rowLabel = text;
                    }
                    else if (entity is Line line
                        && XLayoutDuplicateMarker.TryGetSourceHandle(line,
                            out string sourceHandle)
                        && HandleEq(sourceHandle, fixture.HandleA))
                        markerLines.Add(line);
                }
                Require(rowLabel != null, "managed row label for A not found");
                Require(string.Equals(rowLabel.TextString, MachineId, StringComparison.Ordinal),
                    "row label text = " + rowLabel.TextString);
                Require(Math.Abs(rowLabel.Height - LabelHeight) < 1e-6,
                    "row label height = " + rowLabel.Height);
                Require(Math.Abs(rowLabel.Position.Z - TargetOriginZ) < 1e-6,
                    "row label Z = " + rowLabel.Position.Z);
                double inset = XLayoutLabelGeometry.ResolveMarkerInset(FrameWidth,
                    FrameHeight, options.Spacing);
                double gap = XLayoutLabelGeometry.ResolveRowGap(LabelGap, inset, true);
                Extents3d labelExtents = rowLabel.GeometricExtents;
                Require(labelExtents.MaxPoint.X <= target.MinX - gap + 0.5,
                    "row label right edge " + labelExtents.MaxPoint.X
                    + " crosses clearance boundary " + (target.MinX - gap));
                Require(labelExtents.MinPoint.X < target.MinX - gap,
                    "row label not left of frame");
                if (expectMarkers)
                {
                    Require(markerLines.Count == 4, "marker lines = " + markerLines.Count);
                    double minX = markerLines.Min(line => Math.Min(line.StartPoint.X,
                        line.EndPoint.X));
                    double maxX = markerLines.Max(line => Math.Max(line.StartPoint.X,
                        line.EndPoint.X));
                    double minY = markerLines.Min(line => Math.Min(line.StartPoint.Y,
                        line.EndPoint.Y));
                    double maxY = markerLines.Max(line => Math.Max(line.StartPoint.Y,
                        line.EndPoint.Y));
                    AssertRect(new FrameRectangle("markers", minX, minY, maxX, maxY),
                        target.MinX - inset, target.MinY - inset,
                        target.MaxX + inset, target.MaxY + inset, "marker bounds");
                    Require(markerLines.All(line => Math.Abs(line.StartPoint.Z - TargetOriginZ)
                        < 1e-6 && Math.Abs(line.EndPoint.Z - TargetOriginZ) < 1e-6),
                        "marker Z is not absolute target Z");
                }
                else
                {
                    Require(markerLines.Count == 0, "expected no markers, found "
                        + markerLines.Count);
                }
            }
        }

        private static void AssertLegacyEntitiesPreserved(Database database, Fixture fixture)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
                AssertLegacyEntitiesPreserved(transaction, fixture);
        }

        private static void AssertLegacyEntitiesPreserved(Transaction transaction, Fixture fixture)
        {
            Entity legacyLine = transaction.GetObject(fixture.LegacyYellowLine,
                OpenMode.ForRead, true) as Entity;
            Require(legacyLine != null && !legacyLine.IsErased, "legacy yellow line was deleted");
            Line line = (Line)legacyLine;
            Require(line.ColorIndex == 2 && !XLayoutDuplicateMarker.TryGetSourceHandle(line, out _),
                "legacy yellow line was changed or claimed");
            Require(line.StartPoint.DistanceTo(new Point3d(0, -300, 5000)) < 1e-6
                && line.EndPoint.DistanceTo(new Point3d(1000, -300, 5000)) < 1e-6,
                "legacy yellow line was moved");
            DBText manual = transaction.GetObject(fixture.ManualLabel,
                OpenMode.ForRead, true) as DBText;
            Require(manual != null && !manual.IsErased, "legacy manual text was deleted");
            Require(manual.TextString == MachineId && !XLayoutRowLabel.TryGetHandles(manual, out _),
                "legacy manual label was changed or claimed");
            Require(manual.Position.DistanceTo(new Point3d(-2000, 300, 5000)) < 1e-6,
                "legacy manual text was moved");
        }

        private static void SnapshotManaged(Database database, out int labelCount,
            out Point3d labelPosition, out string labelHandle, out int markerCount,
            out FrameRectangle markerBounds, string labelSignature = null,
            string markerOwner = null, ISet<ObjectId> markerIds = null)
        {
            labelCount = 0;
            labelPosition = Point3d.Origin;
            labelHandle = "";
            markerCount = 0;
            markerBounds = null;
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(
                    database.CurrentSpaceId, OpenMode.ForRead);
                double minX = double.MaxValue, minY = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue;
                foreach (ObjectId id in space)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead, true) as Entity;
                    if (entity == null || entity.IsErased) continue;
                    if (entity is DBText text
                        && XLayoutRowLabel.TryGetHandles(text, out string[] owners)
                        && (labelSignature == null
                            || HandleEq(XLayoutRowLabel.Signature(owners), labelSignature)))
                    {
                        labelCount++;
                        labelPosition = text.Position;
                        labelHandle = entity.Handle.ToString();
                    }
                    else if (entity is Line line
                        && XLayoutDuplicateMarker.TryGetSourceHandle(line, out string owner)
                        && (markerOwner == null || HandleEq(owner, markerOwner)))
                    {
                        markerIds?.Add(id);
                        markerCount++;
                        minX = Math.Min(minX, Math.Min(line.StartPoint.X, line.EndPoint.X));
                        maxX = Math.Max(maxX, Math.Max(line.StartPoint.X, line.EndPoint.X));
                        minY = Math.Min(minY, Math.Min(line.StartPoint.Y, line.EndPoint.Y));
                        maxY = Math.Max(maxY, Math.Max(line.StartPoint.Y, line.EndPoint.Y));
                    }
                }
                if (markerCount > 0)
                    markerBounds = new FrameRectangle("markers", minX, minY, maxX, maxY);
            }
        }

        private static void AssertRect(FrameRectangle actual, double minX, double minY,
            double maxX, double maxY, string what)
        {
            Require(actual != null, what + " missing");
            Require(Math.Abs(actual.MinX - minX) < 1e-6 && Math.Abs(actual.MinY - minY) < 1e-6
                && Math.Abs(actual.MaxX - maxX) < 1e-6 && Math.Abs(actual.MaxY - maxY) < 1e-6,
                what + " = X[" + actual.MinX + ".." + actual.MaxX + "] Y["
                + actual.MinY + ".." + actual.MaxY + "], expected X[" + minX + ".." + maxX
                + "] Y[" + minY + ".." + maxY + "]");
        }

        private static void RequireRect(FrameRectangle actual, FrameRectangle expected,
            string what)
        {
            Require(actual != null && expected != null, what + " missing");
            Require(Math.Abs(actual.MinX - expected.MinX) < 1e-6
                && Math.Abs(actual.MinY - expected.MinY) < 1e-6
                && Math.Abs(actual.MaxX - expected.MaxX) < 1e-6
                && Math.Abs(actual.MaxY - expected.MaxY) < 1e-6,
                what + " = X[" + actual.MinX + ".." + actual.MaxX + "] Y["
                + actual.MinY + ".." + actual.MaxY + "], expected X[" + expected.MinX
                + ".." + expected.MaxX + "] Y[" + expected.MinY + ".." + expected.MaxY + "]");
        }

        private static T Read<T>(Transaction transaction, ObjectId id) where T : Entity
        {
            T entity = transaction.GetObject(id, OpenMode.ForRead, true) as T;
            Require(entity != null && !entity.IsErased, typeof(T).Name + " missing");
            return entity;
        }

        private static string Handle(Transaction transaction, ObjectId id)
            => transaction.GetObject(id, OpenMode.ForRead, true).Handle.ToString();

        private static bool HandleEq(string left, string right)
            => string.Equals((left ?? "").Trim(), (right ?? "").Trim(),
                StringComparison.OrdinalIgnoreCase);

        private static void ClearCurrentSpace(Database database)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(
                    database.CurrentSpaceId, OpenMode.ForWrite);
                foreach (ObjectId id in space.Cast<ObjectId>().ToArray())
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForWrite, true) as Entity;
                    if (entity != null && !entity.IsErased) entity.Erase();
                }
                transaction.Commit();
            }
        }

        private static ObjectId EnsureFrameDefinition(Database database)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var blocks = (BlockTable)transaction.GetObject(database.BlockTableId,
                    OpenMode.ForWrite);
                foreach (ObjectId id in blocks.Cast<ObjectId>().ToArray())
                {
                    var record = transaction.GetObject(id, OpenMode.ForRead, true)
                        as BlockTableRecord;
                    if (record == null || record.IsLayout) continue;
                    if (!FrameRegionCollector.IsSupportedFrameName(record.Name)) continue;
                    record.UpgradeOpen();
                    record.Erase();
                }
                var frame = new BlockTableRecord { Name = "frame" };
                ObjectId frameId = blocks.Add(frame);
                transaction.AddNewlyCreatedDBObject(frame, true);
                var border = new Polyline(4) { Closed = true };
                border.AddVertexAt(0, new Point2d(0, 0), 0, 0, 0);
                border.AddVertexAt(1, new Point2d(FrameWidth, 0), 0, 0, 0);
                border.AddVertexAt(2, new Point2d(FrameWidth, FrameHeight), 0, 0, 0);
                border.AddVertexAt(3, new Point2d(0, FrameHeight), 0, 0, 0);
                frame.AppendEntity(border);
                transaction.AddNewlyCreatedDBObject(border, true);
                transaction.Commit();
                return frameId;
            }
        }

        private static ObjectId AddFrame(CadContext ctx, Transaction transaction,
            ObjectId definition, double x, double y, double z)
        {
            var block = new BlockReference(new Point3d(x, y, z), definition)
            {
                LayerId = ctx.CurrentLayerId
            };
            return ctx.AddToCurrentSpace(transaction, block);
        }

        private static ObjectId AddLine(CadContext ctx, Transaction transaction,
            Point3d start, Point3d end)
        {
            Line line = EntityFactory.Line(ctx, start, end);
            return ctx.AddToCurrentSpace(transaction, line);
        }

        private static ObjectId AddText(CadContext ctx, Transaction transaction,
            ObjectId style, string text, Point3d position, double height)
        {
            DBText label = EntityFactory.DBText(ctx, text, position, height, 0d,
                AttachmentPoint.BaseLeft, colorIndex: 3, textStyleId: style);
            return ctx.AddToCurrentSpace(transaction, label);
        }

        private static void Require(bool condition, string what)
        {
            if (!condition) throw new InvalidOperationException("FAILED: " + what);
        }
    }
}
