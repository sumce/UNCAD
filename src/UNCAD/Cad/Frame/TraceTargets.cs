using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad.QuickLine;
using UNCAD.Cad.Search;
using UNCAD.Core.Trace;

namespace UNCAD.Cad.Frame
{
    /// <summary>一次扫描内可定位的实体。只接受已经扫描的键，定位前重新校验所有者和存活状态。</summary>
    internal sealed class TraceTargets
    {
        private readonly Dictionary<string, ObjectId> _ids =
            new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Extents3d> _legs =
            new Dictionary<string, Extents3d>(StringComparer.OrdinalIgnoreCase);

        internal string Register(ObjectId id)
        {
            string handle = id.Handle.ToString();
            _ids[handle] = id;
            return handle;
        }

        internal void Register(QuickLineCadSegment item)
        {
            _ids[item.Key] = item.LineId;
            var box = new Extents3d();
            box.AddPoint(item.StartPoint);
            box.AddPoint(item.EndPoint);
            _legs[item.Key] = box;
        }

        internal Extents3d Bounds(CadContext ctx, WorkDrawing drawing, TraceFrame frame, TraceEvidence part)
        {
            if (ctx.CurrentSpaceId != drawing.Space)
                throw new InvalidOperationException("空间已切换，请回到原空间。");
            if (part == null || part.Handle == frame.Handle || !part.CanLocate)
                return drawing.Bounds(ctx.Db, frame.Handle);
            using (var tr = ctx.Db.TransactionManager.StartOpenCloseTransaction())
            {
                Extents3d Read(string key)
                {
                    if (!_ids.TryGetValue(key, out var id) || !id.IsValid || id.IsErased
                        || !(tr.GetObject(id, OpenMode.ForRead) is Entity entity) || entity.OwnerId != drawing.Space)
                        throw new InvalidOperationException("对象已变化，请按 F5 重新核对。");
                    if (_legs.TryGetValue(key, out var bounds)) return bounds;
                    return DrawingSearchSnapshot.AnnotationBounds(tr, entity);
                }
                var result = Read(part.Handle.Length == 0 ? part.Line : part.Handle);
                if (part.Handle.Length > 0 && part.Line.Length > 0 && part.Handle != part.Line)
                    result.AddExtents(Read(part.Line));
                return result;
            }
        }
    }
}
