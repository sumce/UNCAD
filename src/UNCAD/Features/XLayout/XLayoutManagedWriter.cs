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
    /// 1. 无论黄框开关如何，先清除本次参与图框范围内的旧托管黄框（未参与框
    ///    的托管标记保留）；
    /// 2. 托管行首标签按“行句柄集合”复用/更新；行组成变化或范围外旧标签清理，
    ///    无 XData 的历史 DBText 绝不删除；
    /// 3. 按事务前计划平移图框实体（XY 为 WCS 平面平移，Z 为绝对目标标高）；
    /// 4. 黄框开关只决定是否重画新黄框；托管标签/黄框都带 XData 身份。
    /// 调用方负责事务提交与提交后处理；本类不碰任何 UI/进度窗。
    /// </summary>
    internal static class XLayoutManagedWriter
    {
        private const short DuplicateMarkerColorIndex = 2;
        private const double PositionTolerance = 1e-6;

        internal sealed class WriteResult
        {
            public int MovedFrames { get; set; }
            public int SkippedInPlace { get; set; }
            public int MovableEntities { get; set; }
            public int MarkersErased { get; set; }
            public int MarkersDrawn { get; set; }
            public int RowLabelsCreated { get; set; }
            public int RowLabelsUpdated { get; set; }
            public int RowLabelsReused { get; set; }
            public int RowLabelsErased { get; set; }
            public List<string> Notes { get; } = new List<string>();
        }

        private sealed class ManagedRowLabel
        {
            public DBText Label;
            public string Signature = "";
        }

        private sealed class PlannedRow
        {
            public XLayoutPlacement First;
            public FrameRectangle FirstTarget;
            public List<XLayoutPlacement> Placements = new List<XLayoutPlacement>();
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
            ISet<string> warningHandles,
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

            // 托管元数据（行标签/黄框）共用 RegApp；注册失败就不写任何图形，
            // 否则下一轮无法识别这些实体，会退化成无法清理的重复标签/黄线。
            if (!XLayoutDuplicateMarker.EnsureApplication(ctx.Db, transaction))
                throw new InvalidOperationException("无法注册 XLAYOUT 托管元数据（RegApp "
                    + XLayoutManagedEntity.ApplicationName + "），未写入图形。");

            // XL-006：旧托管黄框在本次参与范围内一律清理；开关只决定是否重建。
            result.MarkersErased = RemoveManagedMarkers(ctx, transaction, targetHandles);

            // XL-004：托管行首标签复用/更新/清理；历史无标记文字不动。
            SyncRowLabels(ctx, transaction, plan, rowLabelColor ?? (_ => (short)3),
                layout, targetHandles, result);

            MoveFrames(transaction, plan, entityGroupsByHandle, result, onProgress);

            if (layout.WarningMarker && warningHandles != null)
            {
                foreach (XLayoutMoveOperation operation in plan.Operations)
                {
                    if (!warningHandles.Contains(operation.Handle)) continue;
                    DrawMarker(ctx, transaction, operation, layout, plan.OriginZ, result);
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
                Log.Warn("XLAYOUT 扫描旧黄色提示框失败：" + ex.Message);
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
            double originZ, WriteResult result)
        {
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
                    points[(index + 1) % points.Length], DuplicateMarkerColorIndex);
                ctx.AddToCurrentSpace(transaction, line);
                if (!XLayoutDuplicateMarker.Set(line, operation.Handle))
                    throw new InvalidOperationException(
                        "无法写入 XLAYOUT 黄色提示框托管元数据（句柄 "
                        + operation.Handle + "），未提交排版。");
            }
            result.MarkersDrawn++;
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
                    First = first.Placement,
                    FirstTarget = first.Target,
                    Placements = placements,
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

        private static void SyncRowLabels(CadContext ctx, Transaction transaction,
            XLayoutMovePlan plan,
            Func<IReadOnlyList<XLayoutPlacement>, short> rowLabelColor,
            XLayoutRuntimeOptions layout, ISet<string> targetHandles, WriteResult result)
        {
            List<PlannedRow> rows = BuildRows(plan, rowLabelColor, layout, result);
            List<DBText> managed = FindManagedRowLabels(ctx, transaction);
            var scoped = new List<ManagedRowLabel>();
            foreach (DBText label in managed)
            {
                if (!XLayoutRowLabel.TryGetHandles(label, out string[] handles)) continue;
                if (!handles.Any(handle => targetHandles.Contains(handle))) continue;
                scoped.Add(new ManagedRowLabel
                {
                    Label = label,
                    Signature = XLayoutRowLabel.Signature(handles)
                });
            }

            XLayoutRowLabel.MatchExisting(
                rows.Select(row => row.Signature).ToList(),
                scoped.Select(candidate => new KeyValuePair<string, DBText>(
                    candidate.Signature, candidate.Label)),
                out Dictionary<int, DBText> reusedByIndex, out List<DBText> stale);
            var reused = new Dictionary<PlannedRow, DBText>();
            foreach (KeyValuePair<int, DBText> pair in reusedByIndex)
                reused[rows[pair.Key]] = pair.Value;
            foreach (DBText label in stale)
            {
                if (!label.IsErased)
                {
                    if (!label.IsWriteEnabled) label.UpgradeOpen();
                    label.Erase();
                }
                result.RowLabelsErased++;
            }

            foreach (PlannedRow row in rows)
            {
                double gap = RowLabelGap(row, layout);
                if (reused.TryGetValue(row, out DBText existing))
                    UpdateRowLabel(transaction, existing, row, layout, gap, plan.OriginZ, result);
                else
                    CreateRowLabel(ctx, transaction, row, layout, gap, plan.OriginZ, result);
            }
        }

        /// <summary>
        /// 标签净距 = max(配置净距, 黄框外扩量)。黄框外扩量按图框尺寸/间距计算，
        /// 与黄框开关/该框是否告警无关——这样开关或状态变化时标签位置不跳。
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

        private static void UpdateRowLabel(Transaction transaction, DBText label,
            PlannedRow row, XLayoutRuntimeOptions layout, double gap,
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

            double width = MeasureTextWidth(label, row.Text, row.TextHeight);
            double anchorX = XLayoutLabelGeometry.ResolveAnchorX(row.FirstTarget.MinX,
                width, layout.LabelLeftDistance, gap);
            double anchorY = row.FirstTarget.MinY + row.FirstTarget.Height / 2d;
            Point3d current = label.Position;
            if (Math.Abs(current.X - anchorX) > PositionTolerance
                || Math.Abs(current.Y - anchorY) > PositionTolerance
                || Math.Abs(current.Z - originZ) > PositionTolerance)
            {
                label.Position = new Point3d(anchorX, anchorY, originZ);
                changed = true;
            }

            bool identityOk = XLayoutRowLabel.TryGetHandles(label, out string[] existing)
                && string.Equals(XLayoutRowLabel.Signature(existing), row.Signature,
                    StringComparison.OrdinalIgnoreCase);
            if (!identityOk)
            {
                if (!XLayoutRowLabel.Set(label, row.Handles))
                    throw new InvalidOperationException(
                        "无法更新 XLAYOUT 行首标签托管元数据，未提交排版。");
                changed = true;
            }
            if (changed) result.RowLabelsUpdated++;
            else result.RowLabelsReused++;
        }

        private static void CreateRowLabel(CadContext ctx, Transaction transaction,
            PlannedRow row, XLayoutRuntimeOptions layout, double gap,
            double originZ, WriteResult result)
        {
            ObjectId textStyle = StyleManager.GetDrawingStandardStyle(ctx, transaction);
            double anchorY = row.FirstTarget.MinY + row.FirstTarget.Height / 2d;
            Point3d provisional = new Point3d(
                row.FirstTarget.MinX - layout.LabelLeftDistance, anchorY, originZ);
            DBText label = EntityFactory.DBText(ctx, row.Text, provisional,
                row.TextHeight, 0d, AttachmentPoint.BaseLeft,
                colorIndex: row.ColorIndex, textStyleId: textStyle);
            ctx.AddToCurrentSpace(transaction, label);
            if (!XLayoutRowLabel.Set(label, row.Handles))
                throw new InvalidOperationException(
                    "无法写入 XLAYOUT 行首标签托管元数据，未提交排版。");
            double width = MeasureTextWidth(label, row.Text, row.TextHeight);
            double anchorX = XLayoutLabelGeometry.ResolveAnchorX(row.FirstTarget.MinX,
                width, layout.LabelLeftDistance, gap);
            if (Math.Abs(provisional.X - anchorX) > PositionTolerance)
                label.Position = new Point3d(anchorX, anchorY, originZ);
            result.RowLabelsCreated++;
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
