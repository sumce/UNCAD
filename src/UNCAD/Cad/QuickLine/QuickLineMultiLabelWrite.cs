using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Geometry;

namespace UNCAD.Cad.QuickLine
{
    public static partial class QuickLineCadService
    {
        /// <summary>在填充写事务内执行已确认的预检结果。返回写入后的实体，供同一事务的避让使用。</summary>
        internal static QuickLineCadSegment[] SplitMultiLabelLine(CadContext ctx, Transaction tr,
            QuickLineCadSegment[] parts, FrameRectangle boundary)
        {
            if (parts.Length < 2 || parts.Any(p => p.ProportionalPartCount != parts.Length
                || p.LineId != parts[0].LineId || !RouteAnnotationCorrection.EditableLabel(p))
                || parts.Select(p => p.LabelId).Distinct().Count() != parts.Length) return null;
            ObjectId id = parts[0].LineId;
            if (!id.IsValid || id.IsErased || !(tr.GetObject(id, OpenMode.ForRead) is Line source)
                || source.OwnerId != ctx.CurrentSpaceId || !RouteAnnotationCorrection.Writable(source, tr)
                || source.StartPoint.DistanceTo(parts[0].Start) > 1e-6
                || source.EndPoint.DistanceTo(parts[parts.Length - 1].End) > 1e-6
                || !source.ExtensionDictionary.IsNull || source.GetPersistentReactorIds().Count != 0
                || ParallelAnnotationMetadata.TryRead(source, out _, out _)) return null;

            // 整组先验完再改。原线句柄留给已有关联的那一段，其余按位置匹配，不给老图补关联。
            var texts = new Entity[parts.Length];
            var moves = new Vector3d[parts.Length];
            Vector3d axis = (source.EndPoint - source.StartPoint).GetNormal();
            int keep = 0;
            for (int i = 0; i < parts.Length; ++i)
            {
                QuickLineCadSegment part = parts[i];
                if (part.PartIndex != i + 1 || i > 0 && part.Start.DistanceTo(parts[i - 1].End) > 1e-6)
                    return null;
                Entity label = tr.GetObject(part.LabelId, OpenMode.ForRead) as Entity;
                if (!RouteAnnotationCorrection.Standalone(label)
                    || label.OwnerId != source.OwnerId || label.HasFields
                    || !RouteAnnotationCorrection.Writable(label, tr)
                    || (label is DBText single ? single.TextString : ((MText)label).Contents) != part.LabelText)
                    return null;
                var references = GetTextReferences(label);
                if (references.Count == 0 || references[0].DistanceTo(part.OriginalLabelCenter) > 1e-4)
                    return null;
                bool linked = string.Equals(QuickLineMetadataStore.ReadAssociatedLineHandle(label),
                    id.Handle.ToString(), StringComparison.OrdinalIgnoreCase);
                if (linked == part.IsGeometricLabel) return null;
                if (linked) keep = i;
                // 只沿原线平移，保留字高、格式、角度、所在侧和垂直偏移。
                moves[i] = axis * (part.Midpoint - references[0]).DotProduct(axis);
                if (boundary != null)
                {
                    Point3d center = references[0] + moves[i];
                    Point3d anchor = (label is DBText text ? GetTextInsertionPoint(text)
                        : ((MText)label).Location) + moves[i];
                    if (!boundary.Contains(center.X, center.Y) || !boundary.Contains(anchor.X, anchor.Y))
                        return null;
                }
                texts[i] = label;
            }

            var actual = new QuickLineCadSegment[parts.Length];
            if (!source.IsWriteEnabled) source.UpgradeOpen();
            source.StartPoint = parts[keep].Start;
            source.EndPoint = parts[keep].End;
            for (int i = 0; i < parts.Length; ++i)
            {
                var part = parts[i];
                ObjectId childId = id;
                if (i != keep)
                {
                    using var child = new Line(part.Start, part.End)
                    {
                        Normal = source.Normal, Thickness = source.Thickness
                    };
                    child.SetPropertiesFrom(source);
                    childId = ctx.AddToCurrentSpace(tr, child);
                }
                if (moves[i].Length > 1e-7)
                {
                    if (!texts[i].IsWriteEnabled) texts[i].UpgradeOpen();
                    texts[i].TransformBy(Matrix3d.Displacement(moves[i]));
                }
                actual[i] = new QuickLineCadSegment(childId, part.Start, part.End, part.LabelId,
                    part.LabelText, part.LabelMillimetres, part.HasCompletionMarker, part.LabelKind)
                    { IsGeometricLabel = part.IsGeometricLabel };
            }
            return actual;
        }
    }
}
