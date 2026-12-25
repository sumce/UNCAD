using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Dwg;
using UNCAD.Core.Text;
using UNCAD.Core.Work;

namespace UNCAD.Cad.Frame
{
    /// <summary>
    /// XWORK 的只读 CAD 快照。仅在宿主命令线程构建，不把事务、块引用或选择集交给窗口。
    /// 刷新或交接只能复用同数据库、同空间内仍然有效的原始图框对象。
    /// </summary>
    internal sealed class WorkDrawing
    {
        private readonly Dictionary<string, FrameRegionGroup> _regions =
            new Dictionary<string, FrameRegionGroup>(StringComparer.OrdinalIgnoreCase);
        private readonly List<WorkFrame> _frames = new List<WorkFrame>();
        private readonly List<string> _issues = new List<string>();
        private readonly List<string> _seeds = new List<string>();

        private WorkDrawing(ObjectId space) { Space = space; }

        internal ObjectId Space { get; }
        internal IReadOnlyList<WorkFrame> Frames => _frames;
        internal IReadOnlyList<string> Issues => _issues;
        internal int BlankFrames { get; private set; }
        internal IReadOnlyList<string> InitialHandles => _seeds;
        internal IReadOnlyList<string> MachineIds { get; private set; }
        internal string PickedSource { get; private set; } = "";

        internal static WorkDrawing Read(Database db, ObjectId space, IEnumerable<ObjectId> pick,
            bool allowSingleSource = false)
        {
            var selected = new HashSet<ObjectId>(pick);
            var result = new WorkDrawing(space);
            FrameRegionCollection regions = FrameRegionCollector.CollectIdentities(db, space);
            result._issues.AddRange(regions.Errors);
            var ids = new HashSet<string>(IdentityTextNormalizer.Comparer);
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var definitions = new CadBlockDefinitionReader(tr);
                if (allowSingleSource && selected.Count == 1 && !regions.Groups.Any(g => selected.Contains(g.FrameId)))
                {
                    var source = selected.Single();
                    if (!source.IsNull && source.IsValid && !source.IsErased
                        && !regions.RejectedFrames.ContainsKey(source.Handle.ToString()))
                    {
                        var frameId = FrameRegionCollector.UniqueOwner(tr, space, source, regions.Groups);
                        result.PickedSource = source.Handle.ToString();
                        selected = new HashSet<ObjectId> { frameId };
                    }
                }
                // 先读初选。未命中图框则无需解析其余机台。
                foreach (var group in regions.Groups.Where(g => selected.Contains(g.FrameId)))
                {
                    if (!result.TryRead(tr, definitions, group, out WorkFrame seed)) continue;
                    ids.Add(seed.Item.MachineId);
                    result._seeds.Add(group.Handle);
                    result._regions.Add(group.Handle, group);
                    result._frames.Add(seed);
                }
                if (ids.Count == 0)
                    throw new InvalidOperationException("请点选已填机台与回路的图框外框。空图框请先用 U1F 定义。"
                        + (result._issues.Count == 0 ? "" : " " + result._issues[0]));
                foreach (var group in regions.Groups.Where(g => !selected.Contains(g.FrameId)))
                {
                    if (!result.TryRead(tr, definitions, group, out WorkFrame frame)
                        || !ids.Contains(frame.Item.MachineId)) continue;
                    result._regions.Add(group.Handle, group);
                    result._frames.Add(frame);
                }
                tr.Commit();
            }
            result.MachineIds = ids.ToArray();
            return result;
        }

        private bool TryRead(Transaction tr, CadBlockDefinitionReader definitions,
            FrameRegionGroup group, out WorkFrame frame)
        {
            frame = null;
            try
            {
                var id = FrameIdentityReader.ReadIdentity(tr, group, definitions, out string note, out var record, skipBlank: true);
                if (id == null)
                {
                    BlankFrames++;
                    return false;
                }
                if (string.IsNullOrWhiteSpace(id.MachineId) || string.IsNullOrWhiteSpace(id.DeviceName))
                    throw new InvalidOperationException("机台号或回路名为空");
                frame = new WorkFrame(new XLayoutFrameItem(id.MachineId, id.DeviceName,
                    group.Boundary, group.Handle, id.UpstreamId, id.CircuitKey), note, record);
                return true;
            }
            catch (Exception ex)
            {
                _issues.Add("图框 " + group.Handle + "  " + ex.Message);
                return false;
            }
        }

        internal ObjectId[] Resolve(Database db, IEnumerable<string> handles)
        {
            var ids = new List<ObjectId>();
            if (db.CurrentSpaceId != Space)
                throw new InvalidOperationException("空间已切换，请重新选择图框。");
            using (Transaction tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (string handle in handles.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!_regions.TryGetValue(handle, out var group) ||
                        !group.FrameId.IsValid || group.FrameId.IsErased ||
                        !(tr.GetObject(group.FrameId, OpenMode.ForRead) is BlockReference frame)
                        || frame.OwnerId != Space || !FrameRegionCollector.IsSupportedFrame(tr, frame))
                        throw new InvalidOperationException("图框已变化，请按 F5 刷新或重新选择。");
                    ids.Add(group.FrameId);
                }
            }
            if (ids.Count == 0) throw new InvalidOperationException("请先勾选图框。");
            return ids.ToArray();
        }

        internal Extents3d Bounds(Database db, string handle)
        {
            Resolve(db, new[] { handle });
            var group = _regions[handle];
            var r = group.Boundary;
            return new Extents3d(new Point3d(r.MinX, r.MinY, group.Elevation),
                new Point3d(r.MaxX, r.MaxY, group.Elevation));
        }
    }
}
