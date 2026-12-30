using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.QuickLine;

namespace UNCAD.Cad.QuickLine
{
    /// <summary>
    /// A line discovered by the U1LX CAD scanner and its nearest millimetre
    /// annotation.  The object contains value data copied from AutoCAD so it
    /// can be used after the scan transaction has been disposed.
    /// </summary>
    public sealed class QuickLineCadSegment
    {
        public QuickLineCadSegment(ObjectId lineId, Point3d startPoint, Point3d endPoint,
            ObjectId labelId, string labelText, double? labelMillimetres,
            bool hasCompletionMarker = false, string labelKind = "",
            bool isPolyline = false, bool isBridgePolyline = false,
            bool isDimension = false, int partIndex = 0)
        {
            LineId = lineId;
            StartPoint = startPoint;
            EndPoint = endPoint;
            LabelId = labelId;
            LabelText = labelText ?? string.Empty;
            LabelMillimetres = labelMillimetres;
            HasCompletionMarker = hasCompletionMarker;
            LabelKind = labelKind ?? string.Empty;
            IsPolyline = isPolyline;
            IsBridgePolyline = isBridgePolyline;
            IsDimension = isDimension;
            PartIndex = Math.Max(0, partIndex);
            RestoredLabelIds = Array.Empty<ObjectId>();
            PhysicalIds = new[] { lineId };
        }

        public ObjectId LineId { get; }
        public ObjectId Id => LineId;
        /// <summary>
        /// 3.8.0.2：带拐角的多段线按段拆开时，这是同一实体里的第几段（从 1 起）；
        /// 0 = 整个实体就是一段。
        /// </summary>
        public int PartIndex { get; }
        /// <summary>一线多标预检产生的总段数。0 为普通段，不能对折线的虚拟腿作断线操作。</summary>
        internal int ProportionalPartCount { get; set; }
        internal Point3d OriginalLabelCenter { get; set; }
        /// <summary>
        /// 3.8.0.2：线段在识别链里的唯一键——普通线段就是实体句柄；多段线拆出的
        /// 段是「句柄/序号」。识别、连通性、3D 重建、整趟宿主都按它认线段。
        /// </summary>
        public string Key => PartIndex > 0
            ? LineId.Handle.ToString() + "/" + PartIndex.ToString(
                System.Globalization.CultureInfo.InvariantCulture)
            : LineId.Handle.ToString();
        public Point3d StartPoint { get; }
        public Point3d Start => StartPoint;
        public Point3d EndPoint { get; }
        public Point3d End => EndPoint;
        public ObjectId LabelId { get; }
        public string LabelText { get; }
        public double? LabelMillimetres { get; }
        public bool HasMillimetreLabel => !LabelId.IsNull && LabelMillimetres.HasValue;
        /// <summary>有候选标但归属不唯一。不能当成无标段直接补写。</summary>
        public bool HasAmbiguousLabel { get; internal set; }
        /// <summary>文字按位置匹配，包括复制失联及指向另一图框的旧关联。</summary>
        public bool IsGeometricLabel { get; internal set; }
        /// <summary>手画开洞的只读逻辑段，或 Xauto 须保护的开洞组成线。</summary>
        public bool IsManualHop { get; internal set; }
        /// <summary>本段已覆盖整条开洞弦，含整根多段线。仅保护的左右单腿为 false。</summary>
        public bool IsCompleteManualHop { get; internal set; }
        /// <summary>多图元洞口不允许按组成线之一写入。单一 U1R 多段线仍沿用原有规则。</summary>
        internal bool IsCompositeHop => IsManualHop && (!IsCompleteManualHop || PhysicalIds.Count > 1);
        /// <summary>按路径顺序保存原直段及独立圆弧。普通线只含自身。</summary>
        public IReadOnlyList<ObjectId> PhysicalIds { get; internal set; }
        /// <summary>各洞口的弦，用于避让；不计入实测长度。</summary>
        public IReadOnlyList<QuickLineSegment> ManualHopSpans { get; internal set; }
            = Array.Empty<QuickLineSegment>();
        /// <summary>
        /// 3.3.0（D-054）：实体是开放 LWPOLYLINE 而不是 Line（U1R/Xauto 开洞后
        /// 的线是带 bulge 的开放 Polyline；起点=首顶点、终点=末顶点）。
        /// </summary>
        public bool IsPolyline { get; }
        /// <summary>带 bulge 的开洞 Polyline（U1R/Xauto 开洞产物）。</summary>
        public bool IsBridgePolyline { get; }
        /// <summary>
        /// 3.8.0.1：这一段来自线性标注的两个尺寸界线原点（旧图框用标注代替
        /// 短线），不是真实的 Line/Polyline 实体；图层矫正不要动它。
        /// </summary>
        public bool IsDimension { get; }
        /// <summary>Extra stale-associated labels restored to this joined path for fill correction.</summary>
        internal IReadOnlyList<ObjectId> RestoredLabelIds { get; set; }
        /// <summary>
        /// True when U1LX has explicitly confirmed this label. Values ending
        /// in 00mm can still be treated as editable placeholders.
        /// </summary>
        public bool HasCompletionMarker { get; }
        /// <summary>CAD source kind used for diagnostics (DBText/MText/Dimension/Attribute).</summary>
        public string LabelKind { get; }
        public Point3d MidPoint => StartPoint + (EndPoint - StartPoint) / 2.0;
        public Point3d Midpoint => MidPoint;
        public double Length => StartPoint.DistanceTo(EndPoint);

        /// <summary>Returns the endpoint nearest the supplied pick point.</summary>
        public bool IsNearStart(Point3d point, double tolerance)
            => point.DistanceTo(StartPoint) <= Math.Max(0.0, tolerance);

        /// <summary>Returns the endpoint nearest the supplied pick point.</summary>
        public bool IsNearEnd(Point3d point, double tolerance)
            => point.DistanceTo(EndPoint) <= Math.Max(0.0, tolerance);
    }
}
