using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Geometry;

namespace UNCAD.Cad
{
    /// <summary>
    /// 3.3.0（D-054 特性④）：一条 U1Q/U1C 平行标注输出实体的归属信息——
    /// KIND（U1Q/U1C）+ 宿主电缆段句柄集（SOURCE 首成员 + RUN 全部成员，
    /// D-050；单段标注只有 SOURCE）。按图框归组由调用方把 scope 限制在该框
    /// 实体集内实现。
    /// </summary>
    public sealed class ParallelAnnotationOwnershipEntry
    {
        public ObjectId EntityId { get; set; }
        /// <summary>元数据 KIND（「U1Q」=桥架、「U1C」=线管；其它=无法判定）。</summary>
        public string Kind { get; set; } = "";
        /// <summary>SOURCE（首成员）句柄。</summary>
        public string SourceHandle { get; set; } = "";
        /// <summary>全部宿主句柄（SOURCE + RUN 去重，顺序稳定）。</summary>
        public List<string> HostHandles { get; } = new List<string>();
        // 归属查询仍保留去重后的宿主，整趟替换还需识别缺首项、空成员和重复成员。
        internal bool InvalidRun { get; set; }
    }

    /// <summary>
    /// 3.3.0（D-054 特性④）：归属识别 API——收集当前空间（或给定实体范围）内
    /// 带 ParallelAnnotationMetadata 的输出，并解析到扫描所得的宿主电缆段。
    /// 消费方：图层矫正（特性①按 KIND 移层）、后续叠加展示（本期不画）。
    /// </summary>
    public static class ParallelAnnotationOwnership
    {
        /// <summary>
        /// 收集输出实体。scopeEntityIds 非空时只收范围内的实体（按图框归组），
        /// filterBoundaries 非空时按图框外扩边界预筛，全为 null 时收当前空间全部输出。
        /// </summary>
        public static List<ParallelAnnotationOwnershipEntry> Collect(
            CadContext ctx, Transaction transaction,
            ICollection<ObjectId> scopeEntityIds = null,
            IReadOnlyList<FrameRectangle> filterBoundaries = null)
            => Collect(ctx, transaction, scopeEntityIds, filterBoundaries, false);

        // 替换路径用残缺归属否决局部重做；预览留给几何复核。写入侧仍只接收有效归属。
        internal static List<ParallelAnnotationOwnershipEntry> Collect(
            CadContext ctx, Transaction transaction, ICollection<ObjectId> scopeEntityIds,
            IReadOnlyList<FrameRectangle> filterBoundaries, bool includeIncomplete)
        {
            var result = new List<ParallelAnnotationOwnershipEntry>();
            if (ctx == null || transaction == null) return result;
            BlockTableRecord space;
            try
            {
                space = transaction.GetObject(ctx.Db.CurrentSpaceId,
                    OpenMode.ForRead, false) as BlockTableRecord;
            }
            catch
            {
                return result;
            }
            if (space == null) return result;

            FrameSpatialFilter spatialFilter = FrameSpatialFilter.Create(filterBoundaries);
            foreach (ObjectId id in space)
            {
                if (scopeEntityIds != null && !scopeEntityIds.Contains(id))
                    continue;
                if (!QuickLineCadService.IsParallelOutputClass(id)) continue;
                Entity entity;
                try
                {
                    entity = transaction.GetObject(id, OpenMode.ForRead, true)
                        as Entity;
                }
                catch { continue; }
                if (entity == null || entity.IsErased) continue;
                if (spatialFilter != null && !spatialFilter.MayOverlap(entity)) continue;
                try
                {
                    bool complete = ParallelAnnotationMetadata.TryRead(entity,
                        out string kind, out string sourceHandle, out string runHandles);
                    if (!complete && (!includeIncomplete || string.IsNullOrEmpty(kind)
                            || string.IsNullOrWhiteSpace(runHandles))) continue;
                    var entry = new ParallelAnnotationOwnershipEntry
                    {
                        EntityId = id,
                        Kind = kind,
                        SourceHandle = sourceHandle ?? ""
                    };
                    AddHandle(entry.HostHandles, entry.SourceHandle);
                    if (!string.IsNullOrWhiteSpace(runHandles))
                    {
                        string[] recorded = runHandles.Split(
                            new[] { ParallelAnnotationMetadata.RunHandleSeparator },
                            StringSplitOptions.None);
                        foreach (string runHandle in recorded)
                            AddHandle(entry.HostHandles, runHandle);
                        entry.InvalidRun = !complete || !string.Equals(recorded[0].Trim(),
                            entry.SourceHandle, StringComparison.OrdinalIgnoreCase)
                            || entry.HostHandles.Count != recorded.Length;
                    }
                    result.Add(entry);
                }
                catch { continue; }
            }
            return result;
        }

        /// <summary>
        /// 输出 → 宿主电缆段映射：宿主句柄在 scanned 里能找到的段（找不到的
        /// 句柄——源线已删/别的图纸——直接跳过，不猜测）。
        /// </summary>
        public static Dictionary<string, List<QuickLineCadSegment>> MapHostSegments(
            IReadOnlyList<ParallelAnnotationOwnershipEntry> entries,
            IReadOnlyList<QuickLineCadSegment> scanned)
        {
            var segmentsByHandle = new Dictionary<string, List<QuickLineCadSegment>>(
                StringComparer.OrdinalIgnoreCase);
            foreach (QuickLineCadSegment segment in scanned ?? Array.Empty<QuickLineCadSegment>())
            {
                if (segment == null) continue;
                // 折线各腿可共用一个句柄。手画开洞相反，多件原实体对应一条逻辑段。
                foreach (ObjectId physical in segment.PhysicalIds)
                {
                    string handle = physical.Handle.ToString();
                    if (!segmentsByHandle.TryGetValue(handle, out List<QuickLineCadSegment> parts))
                    {
                        parts = new List<QuickLineCadSegment>();
                        segmentsByHandle.Add(handle, parts);
                    }
                    parts.Add(segment);
                }
            }
            var result = new Dictionary<string, List<QuickLineCadSegment>>(
                StringComparer.OrdinalIgnoreCase);
            foreach (ParallelAnnotationOwnershipEntry entry in entries ?? Array.Empty<ParallelAnnotationOwnershipEntry>())
            {
                if (entry == null) continue;
                var hosts = new List<QuickLineCadSegment>();
                var seen = new HashSet<QuickLineCadSegment>();
                foreach (string handle in entry.HostHandles)
                    if (segmentsByHandle.TryGetValue(handle,
                            out List<QuickLineCadSegment> segments))
                        foreach (QuickLineCadSegment host in segments)
                            if (seen.Add(host)) hosts.Add(host);
                result[entry.EntityId.Handle.ToString()] = hosts;
            }
            return result;
        }

        private static void AddHandle(List<string> target, string handle)
        {
            string value = (handle ?? "").Trim();
            if (value.Length == 0) return;
            if (!target.Contains(value, StringComparer.OrdinalIgnoreCase))
                target.Add(value);
        }
    }
}
