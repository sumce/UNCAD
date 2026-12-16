using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Core.Dwg;
using UNCAD.Infra;

namespace UNCAD.Features.XLayout
{
    /// <summary>
    /// XL-004：XLAYOUT 托管行首标签的身份读写。标签挂 XData（RegApp
    /// <see cref="XLayoutManagedEntity.ApplicationName"/>，Kind=ROW_LABEL），
    /// 并记录本行参与图框的句柄集合。重复执行按句柄集合/位置/文字/颜色/字高
    /// 复用或更新。仅全部参与的旧标签允许清理，未标记的历史 DBText 保留。
    /// </summary>
    internal static class XLayoutRowLabel
    {
        internal static bool TryGetHandles(Entity entity, out string[] handles)
        {
            handles = Array.Empty<string>();
            if (entity == null) return false;
            try
            {
                using (ResultBuffer data = entity.GetXDataForApplication(
                    XLayoutManagedEntity.ApplicationName))
                {
                    if (data == null) return false;
                    var values = new List<string>();
                    foreach (TypedValue value in data)
                        if (value.TypeCode == (int)DxfCode.ExtendedDataAsciiString)
                            values.Add(Convert.ToString(value.Value,
                                CultureInfo.InvariantCulture) ?? "");
                    int kind = values.FindIndex(value =>
                        string.Equals(value, XLayoutManagedEntity.RowLabelKind,
                            StringComparison.OrdinalIgnoreCase));
                    if (kind < 0 || kind + 1 >= values.Count) return false;
                    string[] parsed = values[kind + 1]
                        .Split(new[] { XLayoutManagedEntity.HandleSeparator },
                            StringSplitOptions.RemoveEmptyEntries)
                        .Select(handle => handle.Trim())
                        .Where(handle => handle.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    if (parsed.Length == 0) return false;
                    handles = parsed;
                    return true;
                }
            }
            catch { return false; }
        }

        internal static bool Set(Entity entity, IEnumerable<string> handles)
        {
            if (entity == null) return false;
            string joined = Signature(handles);
            if (joined.Length == 0) return false;
            try
            {
                entity.XData = new ResultBuffer(
                    new TypedValue((int)DxfCode.ExtendedDataRegAppName,
                        XLayoutManagedEntity.ApplicationName),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString,
                        XLayoutManagedEntity.RowLabelKind),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, joined));
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("XLAYOUT 行首标签元数据写入失败: " + ex.Message);
                return false;
            }
        }

        /// <summary>行句柄集合的规范签名（去重、按序数忽略大小写排序、分号连接）。</summary>
        internal static string Signature(IEnumerable<string> handles)
            => string.Join(XLayoutManagedEntity.HandleSeparator.ToString(),
                (handles ?? Enumerable.Empty<string>())
                    .Select(handle => (handle ?? "").Trim())
                    .Where(handle => handle.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(handle => handle, StringComparer.OrdinalIgnoreCase));

        /// <summary>
        /// 只有全部所有者都参与本次排版的标签才按整行签名复用或清理。
        /// 局部排版时原标签留给未参与框，仅移除已参与框的归属。范围外标签不动。
        /// </summary>
        internal static void MatchExisting<T>(IReadOnlyList<string> plannedSignatures,
            ISet<string> targetHandles, IEnumerable<(string[] Handles, T Label)> existing,
            out Dictionary<int, T> reused, out List<T> stale,
            out List<(T Label, string[] RemainingHandles)> retained)
        {
            reused = new Dictionary<int, T>();
            stale = new List<T>();
            retained = new List<(T, string[])>();
            var queues = new Dictionary<string, Queue<int>>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < (plannedSignatures?.Count ?? 0); index++)
            {
                string signature = plannedSignatures[index] ?? "";
                if (!queues.TryGetValue(signature, out Queue<int> queue))
                {
                    queue = new Queue<int>();
                    queues[signature] = queue;
                }
                queue.Enqueue(index);
            }
            foreach (var candidate in existing)
            {
                string[] owners = candidate.Handles;
                if (!owners.Any(targetHandles.Contains)) continue;
                string[] remaining = owners.Where(handle => !targetHandles.Contains(handle)).ToArray();
                if (remaining.Length > 0)
                {
                    retained.Add((candidate.Label, remaining));
                    continue;
                }
                if (queues.TryGetValue(Signature(owners), out Queue<int> queue)
                    && queue.Count > 0)
                    reused[queue.Dequeue()] = candidate.Label;
                else
                    stale.Add(candidate.Label);
            }
        }
    }
}
