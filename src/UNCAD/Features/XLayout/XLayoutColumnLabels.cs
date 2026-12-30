using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Core.Dwg;
using UNCAD.Core.Geometry;

namespace UNCAD.Features.XLayout
{
    internal static partial class XLayoutManagedWriter
    {
        // 与行首共用一次选择集扫描，按独立的 XData 类型和整列所有者匹配。
        // 切回普通排列也要解除本次参与图框的列头归属。
        private static void SyncColumnLabels(CadContext ctx, Transaction transaction,
            XLayoutMovePlan plan, XLayoutRuntimeOptions layout, ISet<string> targetHandles,
            WriteResult result, IEnumerable<DBText> labels)
        {
            var columns = plan.Operations.Where(o => o.Placement.ColumnIndex >= 0)
                .GroupBy(o => o.Placement.ColumnIndex).OrderBy(g => g.Key)
                .Select(g => new
                {
                    Text = g.First().Placement.ColumnLabel,
                    Handles = g.Select(o => o.Handle).ToArray(),
                    Left = g.Min(o => o.Target.MinX),
                    Right = g.Max(o => o.Target.MaxX),
                    Height = g.Min(o => o.Target.Height)
                }).ToList();
            var existing = new List<(string[] Handles, DBText Label)>();
            var obstacles = new List<FrameRectangle>();
            foreach (DBText label in labels)
            {
                if (label.IsErased || !XLayoutRowLabel.TryGetColumnHandles(label, out string[] owners))
                    continue;
                existing.Add((owners, label));
                if (owners.All(targetHandles.Contains) || columns.Count == 0) continue;
                Point3d p = label.AlignmentPoint;
                double half = MeasureTextWidth(label, label.TextString, label.Height) / 2;
                obstacles.Add(new FrameRectangle(label.Handle.ToString(), p.X - half,
                    p.Y, p.X + half, p.Y + 1.5 * label.Height));
            }
            if (columns.Count == 0 && existing.Count == 0) return;
            XLayoutRowLabel.MatchExisting(columns.Select(c => XLayoutRowLabel.Signature(c.Handles))
                .ToList(), targetHandles, existing, out var reused, out var stale, out var retained);
            foreach (var (label, remaining) in retained)
            {
                if (!label.IsWriteEnabled) label.UpgradeOpen();
                if (!XLayoutRowLabel.SetColumn(label, remaining))
                    throw new InvalidOperationException("无法保留未排版图框的上游列头，未提交排版。");
            }
            foreach (DBText label in stale)
            {
                if (!label.IsWriteEnabled) label.UpgradeOpen();
                label.Erase();
                result.ColumnLabelsErased++;
            }
            if (columns.Count == 0) return;

            obstacles.AddRange(plan.StationaryFrames.Select(frame => frame.Boundary)
                .Where(bounds => bounds != null && bounds.MaxY >= plan.OriginY));
            obstacles.Sort((a, b) => a.MinY.CompareTo(b.MinY));
            double inset = plan.Operations.Max(o => XLayoutLabelGeometry.ResolveMarkerInset(
                o.Target.Width, o.Target.Height, layout.Spacing));
            double margin = Math.Max(inset, layout.LabelClearanceGap);
            var style = StyleManager.GetDrawingStandardStyle(ctx, transaction);
            for (int i = 0; i < columns.Count; ++i)
            {
                var column = columns[i];
                double width = column.Right - column.Left;
                double centre = column.Left + width / 2;
                double height = XLayoutLabelGeometry.ResolveLabelTextHeight(
                    layout.LabelTextHeight, column.Height);
                // 实测文字宽度再收紧，长盘号不能压到相邻列。空首行也以矩阵顶端为准。
                if (!reused.TryGetValue(i, out DBText text))
                {
                    text = EntityFactory.DBText(ctx, column.Text, new Point3d(centre,
                        plan.OriginY + margin, plan.OriginZ), height, 0,
                        AttachmentPoint.BottomCenter, colorIndex: 7, textStyleId: style);
                    ctx.AddToCurrentSpace(transaction, text);
                    if (!XLayoutRowLabel.SetColumn(text, column.Handles))
                        throw new InvalidOperationException("无法记录上游列头归属，未提交排版。");
                }
                else
                {
                    if (!text.IsWriteEnabled) text.UpgradeOpen();
                    if (text.TextString != column.Text) text.TextString = column.Text;
                    if (text.Justify != AttachmentPoint.BottomCenter) text.Justify = AttachmentPoint.BottomCenter;
                    if (text.Height != height) text.Height = height;
                }
                double measured = MeasureTextWidth(text, column.Text, height);
                if (measured > width * 0.9) text.Height = height *= width * 0.9 / measured;
                double bottom = plan.OriginY + margin + height * 0.25;
                foreach (var obstacle in obstacles)
                {
                    if (obstacle.MinY > bottom + height * 1.5) break;
                    if (obstacle.MaxY >= bottom && obstacle.MaxX > column.Left
                        && obstacle.MinX < column.Right)
                        bottom = obstacle.MaxY + height * 0.5;
                }
                var anchor = new Point3d(centre, bottom, plan.OriginZ);
                if (text.AlignmentPoint.DistanceTo(anchor) > PositionTolerance)
                    text.AlignmentPoint = anchor;
                result.ColumnLabels++;
            }
        }
    }
}
