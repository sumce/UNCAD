using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Dwg;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Core.Text;

namespace UNCAD.Cad
{
    /// <summary>一次 U1B 绘制的产出实体（均为新实体 ObjectId；标注可空=用户跳过）。</summary>
    public sealed class HoseDrawResult
    {
        public ObjectId OutlineId { get; set; }
        public ObjectId LeaderId { get; set; }
        public ObjectId TextId { get; set; }
        internal Matrix3d PlaneToWorld { get; set; } = Matrix3d.Identity;
        /// <summary>中心线折线长度（图形单位=毫米口径），供标注默认值取整。</summary>
        public double CenterlineLength { get; set; }
    }

    /// <summary>
    /// U1B 软管绘制服务（3.3.3，D-054 Amendment）。在调用方传入的写事务里生成
    /// 平面软管：闭合 LWPolyline 轮廓（HoseOutlinePlanner：双线偏移+外拐角圆弧
    /// +内拐角截断+首尾半圆端帽，凸度进顶点——**不用** ConstantWidth，管壁是
    /// 真实轮廓线）+ 可选引线（路径长度中点→点击点）+ 可选标注文字。
    /// 全部实体落在法定图层 U_HOSE（缺层幂等创建，色号 3 绿；建层失败回退当前
    /// 图层不阻断），实体色 ACI 3，挂 ParallelAnnotationMetadata KIND="U1B"
    /// （SOURCE=轮廓自身句柄，把一趟输出组在一起——图层矫正与归属链由此认得；
    /// 扫描器 TryRead 命中即跳过，管子/引线不会被当成电缆路由）。事务归调用方
    /// （一次 U 连同管子/引线/文本全回退）。
    /// </summary>
    public static class HoseCadService
    {
        /// <summary>软管实体色（ACI 3 绿，与 U_HOSE 图层默认色同族）。</summary>
        public const short HoseColorIndex = UncadLayerStandard.HoseColorIndex;

        // 标注可被用户改成裸毫米数。仍然按原归属排除，不按文本或图层猜测。
        internal static bool IsHoseLabel(Entity entity)
            => (entity is DBText || entity is MText)
                && ParallelAnnotationMetadata.TryRead(entity, out string kind, out _)
                && string.Equals(kind, UncadLayerStandard.HoseAnnotationKind,
                    StringComparison.OrdinalIgnoreCase);

        private static void SetOwnership(Entity entity, string source)
        {
            ParallelAnnotationMetadata.Set(entity, UncadLayerStandard.HoseAnnotationKind,
                source);
            // Set 兼容可选元数据，写失败时不会抛错。U1B 缺归属会把引线混入
            // 电缆扫描，因此写后读回，任一失败交由外层事务一起回滚。
            if (!ParallelAnnotationMetadata.TryRead(entity, out string kind, out string actual)
                || kind != UncadLayerStandard.HoseAnnotationKind || actual != source)
                throw new InvalidOperationException("软管归属写入失败，已放弃绘制。");
        }

        /// <summary>
        /// 生成软管轮廓（不含标注）。path 至少 2 点；规划失败（退化路径/非法直径）
        /// 返回 null——调用方礼貌退出。事务归调用方。
        /// </summary>
        public static HoseDrawResult DrawOutline(CadContext ctx, Transaction transaction,
            IReadOnlyList<QuickLinePoint> path, double diameter)
            => DrawOutline(ctx, transaction, path, diameter, Matrix3d.Identity);

        internal static HoseDrawResult DrawOutline(CadContext ctx, Transaction transaction,
            IReadOnlyList<QuickLinePoint> path, double diameter, Matrix3d planeToWorld)
        {
            if (ctx == null || transaction == null) return null;
            if (!HoseOutlinePlanner.TryPlan(path, diameter,
                    out List<HoseOutlineVertex> outline, out double length))
                return null;

            // U_HOSE 缺层幂等创建；失败回退当前图层（不让图层规范阻断绘制）。
            ObjectId hoseLayerId = LayerGovernorService.EnsureLayer(ctx, transaction,
                UncadLayerStandard.HoseLayerName);
            if (!ParallelAnnotationMetadata.EnsureApplication(ctx.Db, transaction))
                throw new InvalidOperationException("无法登记软管归属，已放弃绘制。");

            var polyline = new Polyline(outline.Count);
            polyline.SetDatabaseDefaults(ctx.Db);
            for (int i = 0; i < outline.Count; i++)
                polyline.AddVertexAt(i,
                    new Point2d(outline[i].Point.X, outline[i].Point.Y),
                    outline[i].Bulge, 0.0, 0.0);
            polyline.Closed = true;
            polyline.ColorIndex = HoseColorIndex;
            if (!hoseLayerId.IsNull) polyline.LayerId = hoseLayerId;
            ObjectId outlineId = ctx.AddToCurrentSpace(transaction, polyline);
            polyline.TransformBy(planeToWorld);

            // U1B 没有宿主电缆线，SOURCE 用轮廓自身句柄把三个实体归为一组。
            SetOwnership(polyline, outlineId.Handle.ToString());
            return new HoseDrawResult
            {
                OutlineId = outlineId,
                PlaneToWorld = planeToWorld,
                CenterlineLength = length
            };
        }

        /// <summary>
        /// 补画标注：引线（path 长度中点→labelPoint）+ 单行 DBText（底边中点贴
        /// labelPoint，可直接编辑）。文字内容调用方已定（默认值见
        /// HoseAnnotationDefaults）。与轮廓同事务。
        /// </summary>
        public static void DrawAnnotation(CadContext ctx, Transaction transaction,
            HoseDrawResult result, IReadOnlyList<QuickLinePoint> path,
            Point3d labelPoint, string labelText, double textHeight)
        {
            if (ctx == null || transaction == null || result == null
                || result.OutlineId.IsNull || path == null || path.Count < 2
                || string.IsNullOrWhiteSpace(labelText)) return;

            ObjectId hoseLayerId = LayerGovernorService.EnsureLayer(ctx, transaction,
                UncadLayerStandard.HoseLayerName);
            ObjectId styleId = StyleManager.GetDrawingStandardStyle(ctx, transaction);

            QuickLinePoint mid = HoseOutlinePlanner.PointAtDistance(path,
                result.CenterlineLength / 2.0);
            var leader = new Line(new Point3d(mid.X, mid.Y, 0), labelPoint)
            {
                ColorIndex = HoseColorIndex
            };
            if (!hoseLayerId.IsNull) leader.LayerId = hoseLayerId;
            result.LeaderId = ctx.AddToCurrentSpace(transaction, leader);
            leader.TransformBy(result.PlaneToWorld);

            var text = EntityFactory.DBText(ctx, labelText, labelPoint,
                textHeight, 0.0, AttachmentPoint.BottomCenter, HoseColorIndex,
                styleId);
            if (!hoseLayerId.IsNull) text.LayerId = hoseLayerId;
            result.TextId = ctx.AddToCurrentSpace(transaction, text);
            text.TransformBy(result.PlaneToWorld);

            string source = result.OutlineId.Handle.ToString();
            SetOwnership(leader, source);
            SetOwnership(text, source);
        }

        /// <summary>
        /// 按 U1U 的电缆→软管管径映射结果同步更新框内 U1B 软管标注文字的型号（保留
        /// 1500mm 或用户手工改过的长度数值，语义与 RuanguanBlockWriter 完全一致）。
        /// </summary>
        public static int UpdateAnnotationDiameters(Transaction transaction,
            IReadOnlyList<ParallelAnnotationOwnershipEntry> frameOutputs,
            string diameter)
        {
            string normalizedDiameter = ConduitDiameter.NormalizeOrEmpty(diameter);
            if (transaction == null || frameOutputs == null
                || frameOutputs.Count == 0 || normalizedDiameter.Length == 0)
            {
                return 0;
            }

            int updated = 0;
            var visited = new HashSet<ObjectId>();
            foreach (ParallelAnnotationOwnershipEntry entry in frameOutputs)
            {
                if (entry == null || entry.EntityId.IsNull || !visited.Add(entry.EntityId)
                    || !string.Equals(entry.Kind, UncadLayerStandard.HoseAnnotationKind,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                Entity entity;
                try
                {
                    entity = transaction.GetObject(entry.EntityId, OpenMode.ForRead, false)
                        as Entity;
                }
                catch { continue; }
                if (entity == null || entity.IsErased) continue;

                if (entity is DBText dbText)
                {
                    if (!RuanguanLabelFormatter.TryBuild(normalizedDiameter,
                            dbText.TextString, out string label, out _)
                        || string.Equals(dbText.TextString, label,
                            StringComparison.Ordinal))
                        continue;
                    dbText.UpgradeOpen();
                    dbText.TextString = label;
                    updated++;
                }
                else if (entity is MText mText)
                {
                    string clean = TextParser.CleanMText(mText.Contents ?? string.Empty);
                    if (!RuanguanLabelFormatter.TryBuild(normalizedDiameter,
                            clean, out string label, out _)
                        || string.Equals(clean, label, StringComparison.Ordinal))
                        continue;
                    mText.UpgradeOpen();
                    mText.Contents = label;
                    updated++;
                }
            }
            return updated;
        }
    }
}
