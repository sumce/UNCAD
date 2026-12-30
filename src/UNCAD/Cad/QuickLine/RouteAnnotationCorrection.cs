using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Fill;
using UNCAD.Core.QuickLine;

namespace UNCAD.Cad.QuickLine
{
    /// <summary>在调用者的写事务中使用最终几何。只调整标注位置。</summary>
    internal static class RouteAnnotationCorrection
    {
        // Xauto 的规划按物理线保护分量。标注按 U1U 的洞口整弦、折线各腿处理。
        // 不把未选择的直线或被桥架、线管认领的偏移线带回来。
        internal static void UseAnnotationSegments(IReadOnlyList<XAutoScopeDescriptor> scopes,
            IReadOnlyList<QuickLineCadSegment> grouped)
        {
            var byOwner = grouped.Where(s => s.IsManualHop && s.PhysicalIds.Count > 1)
                .ToDictionary(s => s.LineId);
            var legs = grouped.Where(s => s.PartIndex > 0).ToLookup(s => s.LineId);
            foreach (var scope in scopes)
            {
                var members = new HashSet<ObjectId>(scope.Segments.Select(s => s.LineId));
                var merged = new List<QuickLineCadSegment>();
                var consumed = new HashSet<ObjectId>();
                foreach (var id in members)
                {
                    if (legs.Contains(id))
                    {
                        merged.AddRange(legs[id]);
                        consumed.Add(id);
                        continue;
                    }
                    if (scope.IsFrameless || !byOwner.TryGetValue(id, out var hop)
                        || !hop.PhysicalIds.All(p => p.ObjectClass.DxfName == "ARC"
                            || members.Contains(p))) continue;
                    merged.Add(hop);
                    consumed.UnionWith(hop.PhysicalIds);
                }
                if (merged.Count == 0) continue;
                // 整条弦与交叉线竞争时，判标结果可能与物理扫描不同。跨组冲突留给核对。
                var perLabel = scope.Segments.Where(s => !consumed.Contains(s.LineId)
                    && !s.LabelId.IsNull).ToLookup(s => s.LabelId);
                foreach (var piece in merged.Where(s => !s.LabelId.IsNull))
                    foreach (var other in perLabel[piece.LabelId])
                        other.HasAmbiguousLabel = piece.HasAmbiguousLabel = true;
                scope.Segments.RemoveAll(s => consumed.Contains(s.LineId));
                scope.Segments.AddRange(merged);
            }
        }

        internal static string Apply(CadContext ctx, Transaction tr,
            IReadOnlyList<XAutoScopeDescriptor> scopes)
        {
            if (scopes == null || scopes.Count == 0) return "";
            DrawingObstacleIndex.Populate(ctx, tr, scopes);
            var handled = new HashSet<ObjectId>();
            int shifted = 0, unresolved = 0;
            foreach (var scope in scopes)
            {
                if (scope.CollisionMap == null) continue;
                XAutoEndpointBlockMigrator.AvoidAnnotations(ctx, tr, scope);
                int before = shifted;
                foreach (var s in scope.Segments.OrderBy(s => s.Key, StringComparer.Ordinal))
                {
                    if (!EditableLabel(s) || !handled.Add(s.LabelId)) continue;
                    Entity text = tr.GetObject(s.LabelId, OpenMode.ForRead) as Entity;
                    if (!Writable(text, tr) || !Standalone(text) || IsPossibleReserve(s, text)
                        || !DrawingObstacleIndex.TryTextBox(text, out var bounds, out var center,
                            out var w, out var h, out var angle, out var textHeight, out var anchor))
                        continue;
                    if (!scope.CollisionMap.TryGetBox(bounds.Key, out _)) continue;
                    var a = new QuickLinePoint(s.Start.X, s.Start.Y);
                    var b = new QuickLinePoint(s.End.X, s.End.Y);
                    if (scope.MovesById.TryGetValue(s.Key, out var move))
                    {
                        a = move.NewStart;
                        b = move.NewEnd;
                    }
                    var delta = XAutoLabelAvoidance.Plan(new QuickLineSegment(s.Key, a, b),
                        bounds, textHeight, scope.CollisionMap, center, w, h, angle, anchor);
                    if (!delta.HasValue) { unresolved++; continue; }
                    double dx = delta.Value.X, dy = delta.Value.Y;
                    if (Math.Abs(dx) + Math.Abs(dy) < 1e-7) continue;
                    if (!text.IsWriteEnabled) text.UpgradeOpen();
                    text.TransformBy(Matrix3d.Displacement(new Vector3d(dx, dy, 0)));
                    scope.CollisionMap.TranslateBox(bounds.Key, dx, dy);
                    shifted++;
                }
                // 文字移开后可能才有完整的轴号/上游信息块空位。继续用同一张已更新的
                // 障碍表处理一次，不把第二轮工作留给下一次命令。
                int axis = scope.AdjustedAxisBlocks, info = scope.AdjustedInfoLabels;
                if (shifted != before || axis + info > 0)
                {
                    XAutoEndpointBlockMigrator.AvoidAnnotations(ctx, tr, scope);
                    scope.AdjustedAxisBlocks += axis;
                    scope.AdjustedInfoLabels += info;
                }
            }
            return "避让毫米标 " + shifted + "、上下游轴号 " + scopes.Sum(s => s.AdjustedAxisBlocks)
                + "、上游信息 " + scopes.Sum(s => s.AdjustedInfoLabels)
                + (unresolved > 0 ? "，未找到安全位置的毫米标 " + unresolved + " 个已保留" : "");
        }

        internal static bool EditableLabel(QuickLineCadSegment s)
            => s != null && s.HasMillimetreLabel && !s.HasAmbiguousLabel && !s.IsDimension
                && !s.LabelId.IsErased && s.LabelId.IsValid && s.RestoredLabelIds.Count == 0
                && (!s.IsManualHop || s.IsCompleteManualHop);

        internal static bool Standalone(Entity entity)
            => !(entity is AttributeReference) && (entity is DBText || entity is MText);

        internal static bool Writable(Entity entity, Transaction tr)
        {
            if (entity == null || entity.IsErased || !entity.Visible) return false;
            var layer = tr.GetObject(entity.LayerId, OpenMode.ForRead) as LayerTableRecord;
            return layer != null && !layer.IsLocked && !layer.IsOff && !layer.IsFrozen;
        }

        // D-043：保留可能是设备预留的手写标记原位。
        internal static bool IsPossibleReserve(QuickLineCadSegment s, Entity text)
            => s.IsGeometricLabel && DeviceReserveMarker.IsHorizontal(
                text is DBText single ? single.Rotation : ((MText)text).Rotation)
                && DeviceReserveMarker.TryParseMillimeters(s.LabelText, out _);
    }
}
