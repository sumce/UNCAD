using System;
using System.Collections.Generic;
using System.Linq;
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
        private readonly IReadOnlyList<TraceFrame> _frames;
        private readonly Dictionary<string, ObjectId> _ids =
            new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Extents3d> _legs =
            new Dictionary<string, Extents3d>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, IReadOnlyList<ObjectId>> _hops =
            new Dictionary<string, IReadOnlyList<ObjectId>>(StringComparer.OrdinalIgnoreCase);

        internal TraceTargets(IReadOnlyList<TraceFrame> frames) => _frames = frames;

        internal string Register(ObjectId id)
        {
            string handle = id.Handle.ToString();
            _ids[handle] = id;
            return handle;
        }

        internal string Register(QuickLineCadSegment item)
        {
            string key = item.Key;
            _ids[key] = item.LineId;
            if (item.IsManualHop)
            {
                foreach (ObjectId source in item.PhysicalIds)
                    _hops[Register(source)] = item.PhysicalIds;
            }
            var box = new Extents3d();
            box.AddPoint(item.StartPoint);
            box.AddPoint(item.EndPoint);
            _legs[key] = box;
            return key;
        }

        internal Extents3d Bounds(CadContext ctx, WorkDrawing drawing, TraceFrame frame, TraceEvidence part)
        {
            if (ctx.CurrentSpaceId != drawing.Space)
                throw new InvalidOperationException("空间已切换，请回到原空间。");
            // 句柄在同图刷新后可以相同，必须同时核实本轮快照、明细归属和图框仍在。
            if (!_frames.Contains(frame) || (part != null && !frame.Parts.Contains(part)))
                throw new InvalidOperationException("明细与当前图框不符，请重新选择。");
            var owner = drawing.Bounds(ctx.Db, frame.Handle);
            if (part == null || part.Handle == frame.Handle || !part.CanLocate) return owner;
            using (var tr = ctx.Db.TransactionManager.StartOpenCloseTransaction())
            {
                Extents3d Read(string key)
                {
                    if (!_ids.TryGetValue(key, out var id) || !id.IsValid || id.IsErased
                        || !(tr.GetObject(id, OpenMode.ForRead) is Entity entity) || entity.OwnerId != drawing.Space)
                        throw new InvalidOperationException("对象已变化，请按 F5 重新核对。");
                    if (_hops.TryGetValue(key, out var sources))
                    {
                        // 定位时连原弧一起显示，且任一实体失效都必须刷新，不能只认首段。
                        var full = new Extents3d();
                        foreach (ObjectId source in sources)
                        {
                            if (!source.IsValid || source.IsErased
                                || !(tr.GetObject(source, OpenMode.ForRead) is Entity piece)
                                || piece.OwnerId != drawing.Space)
                                throw new InvalidOperationException("对象已变化，请按 F5 重新核对。");
                            full.AddExtents(piece.GeometricExtents);
                        }
                        return full;
                    }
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
