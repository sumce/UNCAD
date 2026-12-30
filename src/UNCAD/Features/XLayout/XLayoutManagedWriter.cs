using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Core.Dwg;
using UNCAD.Core.Geometry;
using UNCAD.Infra;

namespace UNCAD.Features.XLayout
{
    /// <summary>
    /// XLAYOUT 写事务内的执行器（XL-002/XL-004/XL-006/XL-011/XL-012）：
    /// 1. 无论提示框开关如何，先清除本次参与图框范围内的旧托管提示框（未参与框
    ///    的托管标记保留）；
    /// 2. 移走的行在原处保留行首文字，原位排版按图框句柄复用标签，
    ///    局部参与的原标签留给未参与框；
    /// 3. 按事务前计划平移图框实体（XY 为 WCS 平面平移，Z 为绝对目标标高）；
    /// 4. 提示框开关只决定是否重画新提示框。三色提示框沿用原 XData 身份。
    /// 调用方负责事务提交与提交后处理；本类不碰任何 UI/进度窗。
    /// </summary>
    internal static partial class XLayoutManagedWriter
    {
        private const short DuplicateMarkerColorIndex = 2; // ACI 黄色
        private const short ConflictMarkerColorIndex = 1; // ACI 红色
        private const short PendingMarkerColorIndex = 30; // ACI 橙色
        private const double PositionTolerance = 1e-6;

        internal sealed class WriteResult
        {
            public int MovedFrames { get; set; }
            public int SkippedInPlace { get; set; }
            public int MovableEntities { get; set; }
            public int MarkersErased { get; set; }
            public int DuplicateMarkers { get; set; }
            public int ConflictMarkers { get; set; }
            public int PendingMarkers { get; set; }
            public int MarkersDrawn => DuplicateMarkers + ConflictMarkers + PendingMarkers;
            public int RowLabelsCreated { get; set; }
            public int RowLabelsUpdated { get; set; }
            public int RowLabelsReused { get; set; }
            public int RowLabelsErased { get; set; }
            public int RowLabelsPreserved { get; set; }
            public int ColumnLabels { get; set; }
            public int ColumnLabelsErased { get; set; }
            public List<string> Notes { get; } = new List<string>();
        }

        private sealed class PlannedRow
        {
            public FrameRectangle FirstTarget;
            public (double X, double Y)? MatrixOrigin;
            public double Left => MatrixOrigin?.X ?? FirstTarget.MinX;
            public double AnchorY => FirstTarget.MinY + FirstTarget.Height / 2d;
            public List<string> Handles = new List<string>();
            public string Signature = "";
            public string Text = "";
            public short ColorIndex;
            public double TextHeight;
        }

        internal static WriteResult Apply(CadContext ctx, Transaction transaction,
            XLayoutMovePlan plan,
            IReadOnlyDictionary<string, FrameRegionGroup> entityGroupsByHandle,
            Func<IReadOnlyList<XLayoutPlacement>, short> rowLabelColor,
            XLayoutRuntimeOptions layout,
            IReadOnlyDictionary<string, XLayoutMarkerKind> warningHandles,
            Action<int, int, int> onProgress = null)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            if (transaction == null) throw new ArgumentNullException(nameof(transaction));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            layout = layout ?? XLayoutRuntimeOptions.Default;

            var result = new WriteResult();
            var targetHandles = new HashSet<string>(
                plan.Operations.Select(operation => operation.Handle)
                    .Where(handle => !string.IsNullOrEmpty(handle)),
                StringComparer.OrdinalIgnoreCase);

            // 托管元数据（行标签/提示框）共用 RegApp；注册失败就不写任何图形，
            // 否则下一轮无法识别这些实体，会退化成无法清理的重复标签和提示线。
            if (!XLayoutDuplicateMarker.EnsureApplication(ctx.Db, transaction))
                throw new InvalidOperationException("无法注册 XLAYOUT 托管元数据（RegApp "
                    + XLayoutManagedEntity.ApplicationName + "），未写入图形。");

            // XL-006：旧托管提示框在本次参与范围内一律清理；开关只决定是否重建。
            result.MarkersErased = RemoveManagedMarkers(ctx, transaction, targetHandles);

            // XL-004：只在有明确归属的行首文字中匹配当前行和旧位置。
            var labels = FindManagedRowLabels(ctx, transaction);
            SyncRowLabels(ctx, transaction, plan, rowLabelColor ?? (_ => (short)3),
                layout, targetHandles, result, labels);
            SyncColumnLabels(ctx, transaction, plan, layout, targetHandles, result, labels);

            MoveFrames(transaction, plan, entityGroupsByHandle, result, onProgress);

            if (layout.WarningMarker && warningHandles != null)
            {
                foreach (XLayoutMoveOperation operation in plan.Operations)
                {
                    if (!warningHandles.TryGetValue(operation.Handle,
                            out XLayoutMarkerKind kind) || kind == XLayoutMarkerKind.None) continue;
                    DrawMarker(ctx, transaction, operation, layout, plan.OriginZ, kind, result);
                }
            }
            return result;
        }

        private static int RemoveManagedMarkers(CadContext ctx, Transaction transaction,
            ISet<string> targetHandles)
        {
            if (targetHandles == null || targetHandles.Count == 0) return 0;
            var labels = new List<Entity>();
            try
            {
                var filter = new SelectionFilter(new TypedValue[]
                {
                    new TypedValue((int)DxfCode.Start, "LINE"),
                    new TypedValue((int)DxfCode.ExtendedDataRegAppName,
                        XLayoutManagedEntity.ApplicationName)
                });
                PromptSelectionResult matches = ctx.Ed.SelectAll(filter);
                if (matches.Status != PromptStatus.OK || matches.Value == null) return 0;
                foreach (SelectedObject selected in matches.Value)
                {
                    if (selected == null || selected.ObjectId.IsNull) continue;
                    Entity entity;
                    try
                    {
                        entity = transaction.GetObject(selected.ObjectId,
                            OpenMode.ForRead, true) as Entity;
                    }
                    catch { continue; }
                    if (entity == null || entity.IsErased) continue;
                    if (entity.OwnerId != ctx.CurrentSpaceId) continue;
                    if (!XLayoutDuplicateMarker.TryGetSourceHandle(entity,
                        out string sourceHandle)) continue;
                    if (!targetHandles.Contains(sourceHandle)) continue;
                    labels.Add(entity);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("XLAYOUT 扫描旧提示框失败：" + ex.Message);
                return 0;
            }
            int erased = 0;
            foreach (Entity entity in labels)
            {
                if (!entity.IsWriteEnabled) entity.UpgradeOpen();
                entity.Erase();
                erased++;
            }
            return erased;
        }

        private static void MoveFrames(Transaction transaction, XLayoutMovePlan plan,
            IReadOnlyDictionary<string, FrameRegionGroup> entityGroupsByHandle,
            WriteResult result, Action<int, int, int> onProgress)
        {
            var moved = new HashSet<ObjectId>();
            int total = plan.Operations.Count;
            foreach (XLayoutMoveOperation operation in plan.Operations)
            {
                if (operation.InPlace)
                {
                    result.SkippedInPlace++;
                    continue;
                }
                if (entityGroupsByHandle == null
                    || !entityGroupsByHandle.TryGetValue(operation.Handle ?? "",
                        out FrameRegionGroup group) || group == null)
                {
                    Log.Warn("XLAYOUT 移动计划缺少图框实体集：" + (operation.Handle ?? ""));
                    continue;
                }
                var displacement = new Vector3d(operation.DisplacementX,
                    operation.DisplacementY, operation.DisplacementZ);
                foreach (ObjectId id in group.EntityIds)
                {
                    if (!moved.Add(id)) continue;
                    Entity entity = transaction.GetObject(id, OpenMode.ForWrite, true) as Entity;
                    if (entity == null || entity.IsErased) continue;
                    entity.TransformBy(Matrix3d.Displacement(displacement));
                }
                result.MovedFrames++;
                onProgress?.Invoke(result.MovedFrames, total, result.SkippedInPlace);
            }
            result.MovableEntities = moved.Count;
        }

        private static void DrawMarker(CadContext ctx, Transaction transaction,
            XLayoutMoveOperation operation, XLayoutRuntimeOptions layout,
            double originZ, XLayoutMarkerKind kind, WriteResult result)
        {
            short color;
            switch (kind)
            {
                case XLayoutMarkerKind.Duplicate:
                    color = DuplicateMarkerColorIndex;
                    result.DuplicateMarkers++;
                    break;
                case XLayoutMarkerKind.UpstreamConflict:
                    color = ConflictMarkerColorIndex;
                    result.ConflictMarkers++;
                    break;
                case XLayoutMarkerKind.Pending:
                    color = PendingMarkerColorIndex;
                    result.PendingMarkers++;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
            FrameRectangle target = operation.Target;
            double inset = XLayoutLabelGeometry.ResolveMarkerInset(
                target.Width, target.Height, layout.Spacing);
            Point3d[] points =
            {
                new Point3d(target.MinX - inset, target.MinY - inset, originZ),
                new Point3d(target.MaxX + inset, target.MinY - inset, originZ),
                new Point3d(target.MaxX + inset, target.MaxY + inset, originZ),
                new Point3d(target.MinX - inset, target.MaxY + inset, originZ)
            };
            for (int index = 0; index < points.Length; index++)
            {
                Line line = EntityFactory.Line(ctx, points[index],
                    points[(index + 1) % points.Length], color);
                ctx.AddToCurrentSpace(transaction, line);
                if (!XLayoutDuplicateMarker.Set(line, operation.Handle))
                    throw new InvalidOperationException(
                        "无法写入 XLAYOUT 提示框托管元数据（句柄 "
                        + operation.Handle + "），未提交排版。");
            }
        }

        private static List<PlannedRow> BuildRows(XLayoutMovePlan plan,
            Func<IReadOnlyList<XLayoutPlacement>, short> rowLabelColor,
            XLayoutRuntimeOptions layout, WriteResult result)
        {
            var rows = new List<PlannedRow>();
            foreach (IGrouping<int, XLayoutMoveOperation> group in plan.Operations
                .Where(operation => operation?.Placement?.Item?.Boundary != null)
                .GroupBy(operation => operation.Placement.RowIndex))
            {
                List<XLayoutMoveOperation> operations = group.ToList();
                XLayoutMoveOperation first = operations
                    .OrderBy(operation => operation.Placement.TranslationX
                        + operation.Placement.Item.Boundary.MinX)
                    .ThenBy(operation => operation.Placement.Item.Handle,
                        StringComparer.OrdinalIgnoreCase)
                    .First();
                List<XLayoutPlacement> placements = operations
                    .Select(operation => operation.Placement).ToList();
                var row = new PlannedRow
                {
                    FirstTarget = first.Target,
                    // 空列仍占据横向空间，所有机台标签都以矩阵左边界为基准。
                    MatrixOrigin = first.Placement.ColumnIndex >= 0
                        ? (plan.OriginX, first.Target.MaxY) : ((double, double)?)null,
                    Handles = placements.Select(placement => placement.Item.Handle ?? "")
                        .Where(handle => handle.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    Text = string.IsNullOrWhiteSpace(first.Placement.RowLabel)
                        ? first.Placement.Item.MachineId
                        : first.Placement.RowLabel,
                    ColorIndex = rowLabelColor(placements)
                };
                row.Signature = XLayoutRowLabel.Signature(row.Handles);
                row.TextHeight = XLayoutLabelGeometry.ResolveLabelTextHeight(
                    layout.LabelTextHeight, row.FirstTarget.Height);
                if (row.TextHeight < layout.LabelTextHeight - 1e-9
                    && result != null && !result.Notes.Any(note =>
                        note.Contains("标签字高")))
                    result.Notes.Add("行首标签字高 " + layout.LabelTextHeight
                        + " 超过部分首框高度，已按首框高度自适应。");
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>原行移走时只改 XData，保留原文字、颜色、字高和位置。整行返回
        /// 时允许原文字再次参加匹配，局部选择只拆分活动标签的归属。</summary>
        private static List<(string[] Handles, DBText Label)> CollectCurrentLabels(
            IEnumerable<DBText> labels, XLayoutMovePlan plan, ISet<string> targetHandles,
            List<DBText> stationary, WriteResult result)
        {
            var operations = plan.Operations.ToDictionary(operation => operation.Handle,
                StringComparer.OrdinalIgnoreCase);
            var managed = new List<(string[] Handles, DBText Label)>();
            foreach (DBText label in labels)
            {
                if (!XLayoutRowLabel.TryRead(label, out string[] handles, out var recorded,
                    out bool historical)) continue;
                if (!handles.All(targetHandles.Contains))
                {
                    stationary.Add(label);
                    if (!historical) managed.Add((handles, label));
                    continue;
                }
                var former = XLayoutLabelGeometry.FormerRowOrigin(
                    handles.Select(handle => operations[handle]).ToList(), plan.OriginX, recorded);
                if (!former.HasValue)
                {
                    managed.Add((handles, label));
                    continue;
                }

                stationary.Add(label);
                if (historical) continue;
                if (!label.IsWriteEnabled) label.UpgradeOpen();
                if (!XLayoutRowLabel.Set(label, handles, former, historical: true))
                    throw new InvalidOperationException("无法保留原位置的行首标签，未提交排版。");
                result.RowLabelsPreserved++;
            }
            return managed;
        }

        private static void SyncRowLabels(CadContext ctx, Transaction transaction,
            XLayoutMovePlan plan,
            Func<IReadOnlyList<XLayoutPlacement>, short> rowLabelColor,
            XLayoutRuntimeOptions layout, ISet<string> targetHandles, WriteResult result,
            List<DBText> labels)
        {
            List<PlannedRow> rows = BuildRows(plan, rowLabelColor, layout, result);
            var stationary = new List<DBText>();
            var managed = CollectCurrentLabels(labels,
                plan, targetHandles, stationary, result);

            XLayoutRowLabel.MatchExisting(
                rows.Select(row => row.Signature).ToList(), targetHandles, managed,
                out Dictionary<int, DBText> reusedByIndex, out List<DBText> stale,
                out var retained);
            RetainSharedLabels(plan, retained, result);
            foreach (DBText label in stale)
            {
                if (!label.IsErased)
                {
                    if (!label.IsWriteEnabled) label.UpgradeOpen();
                    label.Erase();
                }
                result.RowLabelsErased++;
            }

            // 同一原点换序时，新行首可能正好落到另一机台的原位文字上。
            // 用最大字高划分水平带，只需在本带和上下相邻带内检查文字是否重叠。
            double bandHeight = Math.Max(stationary.Select(text => text.Height).DefaultIfEmpty(1d).Max(),
                rows.Select(row => row.TextHeight).DefaultIfEmpty(1d).Max());
            var byBand = stationary.ToLookup(label => Math.Floor(label.Position.Y / bandHeight));
            for (int index = 0; index < rows.Count; index++)
            {
                PlannedRow row = rows[index];
                double band = Math.Floor(row.AnchorY / bandHeight);
                var occupied = byBand[band - 1].Concat(byBand[band]).Concat(byBand[band + 1])
                    .Where(text => text.Position.Y < row.AnchorY + row.TextHeight
                        && text.Position.Y + text.Height > row.AnchorY);
                if (reusedByIndex.TryGetValue(index, out DBText existing))
                    UpdateRowLabel(existing, row, layout, occupied, plan.OriginZ, result);
                else
                    CreateRowLabel(ctx, transaction, row, layout, occupied, plan.OriginZ, result);
            }
        }

        private static void RetainSharedLabels(XLayoutMovePlan plan,
            List<(DBText Label, string[] RemainingHandles)> retained, WriteResult result)
        {
            if (retained.Count == 0) return;
            // 旧版标签只有句柄。第一次拆行时首框可能参与移动，也可能留在原地，
            // 因此从移动计划与碰撞预检的原始边界共同确定行首，以后沿用该坐标。
            var sources = plan.Operations.ToDictionary(operation => operation.Handle,
                operation => operation.Placement.Item.Boundary, StringComparer.OrdinalIgnoreCase);
            foreach (var frame in plan.StationaryFrames) sources[frame.Handle] = frame.Boundary;
            foreach (var (label, remainingHandles) in retained)
            {
                if (!XLayoutRowLabel.TryRead(label, out string[] previous, out var origin, out _))
                    throw new InvalidOperationException("无法读取原行标签归属，未提交排版。");
                if (!origin.HasValue)
                {
                    FrameRectangle first = previous.Where(sources.ContainsKey)
                        .Select(handle => sources[handle]).OrderBy(frame => frame.MinX).First();
                    origin = (first.MinX, first.MaxY);
                }
                if (!label.IsWriteEnabled) label.UpgradeOpen();
                if (!XLayoutRowLabel.Set(label, remainingHandles, origin))
                    throw new InvalidOperationException(
                        "无法保留未参与排版图框的行首标签归属，未提交排版。");
                result.RowLabelsUpdated++;
            }
        }

        /// <summary>
        /// 标签净距 = max(配置净距, 提示框外扩量)。提示框外扩量按图框尺寸/间距计算，
        /// 与提示框开关/该框是否告警无关——这样开关或状态变化时标签位置不跳。
        /// </summary>
        private static double RowLabelGap(PlannedRow row, XLayoutRuntimeOptions layout)
        {
            double inset = XLayoutLabelGeometry.ResolveMarkerInset(
                row.FirstTarget.Width, row.FirstTarget.Height, layout.Spacing);
            return XLayoutLabelGeometry.ResolveRowGap(layout.LabelClearanceGap, inset,
                warningMarker: true);
        }

        private static List<DBText> FindManagedRowLabels(CadContext ctx,
            Transaction transaction)
        {
            var labels = new List<DBText>();
            try
            {
                var filter = new SelectionFilter(new TypedValue[]
                {
                    new TypedValue((int)DxfCode.Start, "TEXT"),
                    new TypedValue((int)DxfCode.ExtendedDataRegAppName,
                        XLayoutManagedEntity.ApplicationName)
                });
                PromptSelectionResult matches = ctx.Ed.SelectAll(filter);
                if (matches.Status != PromptStatus.OK || matches.Value == null) return labels;
                foreach (SelectedObject selected in matches.Value)
                {
                    if (selected == null || selected.ObjectId.IsNull) continue;
                    Entity entity;
                    try
                    {
                        entity = transaction.GetObject(selected.ObjectId,
                            OpenMode.ForRead, true) as Entity;
                    }
                    catch { continue; }
                    if (entity == null || entity.IsErased || !(entity is DBText text)) continue;
                    if (entity.OwnerId != ctx.CurrentSpaceId) continue;
                    labels.Add(text);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("XLAYOUT 扫描托管行首标签失败：" + ex.Message);
            }
            return labels;
        }

        private static void UpdateRowLabel(DBText label,
            PlannedRow row, XLayoutRuntimeOptions layout, IEnumerable<DBText> occupied,
            double originZ, WriteResult result)
        {
            if (label == null || label.IsErased) return;
            if (!label.IsWriteEnabled) label.UpgradeOpen();
            bool changed = false;
            if (!string.Equals(label.TextString ?? "", row.Text, StringComparison.Ordinal))
            {
                label.TextString = row.Text;
                changed = true;
            }
            if (Math.Abs(label.Height - row.TextHeight) > PositionTolerance)
            {
                label.Height = row.TextHeight;
                changed = true;
            }
            if (label.ColorIndex != row.ColorIndex)
            {
                label.ColorIndex = row.ColorIndex;
                changed = true;
            }

            double anchorX = RowLabelX(label, row, layout, occupied);
            Point3d current = label.Position;
            if (Math.Abs(current.X - anchorX) > PositionTolerance
                || Math.Abs(current.Y - row.AnchorY) > PositionTolerance
                || Math.Abs(current.Z - originZ) > PositionTolerance)
            {
                label.Position = new Point3d(anchorX, row.AnchorY, originZ);
                changed = true;
            }

            bool identityOk = XLayoutRowLabel.TryRead(label, out string[] existing,
                    out var recorded, out bool historical) && !historical
                && (!row.MatrixOrigin.HasValue || recorded.HasValue
                    && Math.Abs(recorded.Value.X - row.MatrixOrigin.Value.X) <= PositionTolerance
                    && Math.Abs(recorded.Value.Y - row.MatrixOrigin.Value.Y) <= PositionTolerance)
                && string.Equals(XLayoutRowLabel.Signature(existing), row.Signature,
                    StringComparison.OrdinalIgnoreCase);
            if (!identityOk)
            {
                if (!XLayoutRowLabel.Set(label, row.Handles, row.MatrixOrigin))
                    throw new InvalidOperationException(
                        "无法更新 XLAYOUT 行首标签托管元数据，未提交排版。");
                changed = true;
            }
            if (changed) result.RowLabelsUpdated++;
            else result.RowLabelsReused++;
        }

        private static void CreateRowLabel(CadContext ctx, Transaction transaction,
            PlannedRow row, XLayoutRuntimeOptions layout, IEnumerable<DBText> occupied,
            double originZ, WriteResult result)
        {
            ObjectId textStyle = StyleManager.GetDrawingStandardStyle(ctx, transaction);
            Point3d provisional = new Point3d(
                row.Left - layout.LabelLeftDistance, row.AnchorY, originZ);
            DBText label = EntityFactory.DBText(ctx, row.Text, provisional,
                row.TextHeight, 0d, AttachmentPoint.BaseLeft,
                colorIndex: row.ColorIndex, textStyleId: textStyle);
            ctx.AddToCurrentSpace(transaction, label);
            if (!XLayoutRowLabel.Set(label, row.Handles, row.MatrixOrigin))
                throw new InvalidOperationException(
                    "无法写入 XLAYOUT 行首标签托管元数据，未提交排版。");
            double anchorX = RowLabelX(label, row, layout, occupied);
            if (Math.Abs(provisional.X - anchorX) > PositionTolerance)
                label.Position = new Point3d(anchorX, row.AnchorY, originZ);
            result.RowLabelsCreated++;
        }

        private static double RowLabelX(DBText label, PlannedRow row,
            XLayoutRuntimeOptions layout, IEnumerable<DBText> occupied)
        {
            double width = MeasureTextWidth(label, row.Text, row.TextHeight);
            double gap = RowLabelGap(row, layout);
            double anchor = XLayoutLabelGeometry.ResolveAnchorX(row.Left,
                width, layout.LabelLeftDistance, gap);
            var spans = occupied.Select(text => (text.Position.X,
                text.Position.X + MeasureTextWidth(text, text.TextString, text.Height)));
            return XLayoutLabelGeometry.AvoidOverlap(anchor, width, row.TextHeight,
                row.Left - gap, spans);
        }

        /// <summary>真实文字外包框宽度；读不到时退回估算（保证不压框的保守值）。</summary>
        private static double MeasureTextWidth(DBText label, string text, double height)
        {
            try
            {
                if (label != null && label.Database != null)
                {
                    Extents3d extents = label.GeometricExtents;
                    double width = extents.MaxPoint.X - extents.MinPoint.X;
                    if (!double.IsNaN(width) && !double.IsInfinity(width) && width > 1e-6)
                        return width;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("XLAYOUT 读取行首标签文字外包框失败，改用估算宽度：" + ex.Message);
            }
            return XLayoutLabelGeometry.EstimateTextWidth(text, height);
        }
    }
}
