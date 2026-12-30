using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Dwg;
using UNCAD.Infra;

namespace UNCAD.Features.XLayout
{
    /// <summary>
    /// XLAYOUT 行首和列头文字的 XData。历史标签和拆行后留在原处的活动标签记录
    /// 原行左上角，避免把后续第一张剩余图框当成原行首。
    /// </summary>
    internal static class XLayoutRowLabel
    {
        private const int MaxChunkLength = 240;

        internal static bool TryGetHandles(Entity entity, out string[] handles)
        {
            if (TryRead(entity, out handles, out _, out bool historical) && !historical)
                return true;
            handles = Array.Empty<string>();
            return false;
        }

        internal static bool TryRead(Entity entity, out string[] handles,
            out (double X, double Y)? rowOrigin, out bool historical)
            => TryReadLabel(entity, false, out handles, out rowOrigin, out historical);

        internal static bool TryGetColumnHandles(Entity entity, out string[] handles)
            => TryReadLabel(entity, true, out handles, out _, out _);

        private static bool TryReadLabel(Entity entity, bool column, out string[] handles,
            out (double X, double Y)? rowOrigin, out bool historical)
        {
            handles = Array.Empty<string>();
            rowOrigin = null;
            historical = false;
            if (entity == null) return false;
            try
            {
                using (ResultBuffer data = entity.GetXDataForApplication(
                    XLayoutManagedEntity.ApplicationName))
                {
                    if (data == null) return false;
                    var values = new List<string>();
                    foreach (TypedValue value in data)
                    {
                        if (value.TypeCode == (int)DxfCode.ExtendedDataAsciiString)
                            values.Add(Convert.ToString(value.Value,
                                CultureInfo.InvariantCulture) ?? "");
                        else if (value.TypeCode == (int)DxfCode.ExtendedDataXCoordinate
                            && value.Value is Point3d point)
                            rowOrigin = (point.X, point.Y);
                    }
                    return TryParseValues(values, column, rowOrigin.HasValue, out handles, out historical);
                }
            }
            catch { return false; }
        }

        internal static bool Set(Entity entity, IEnumerable<string> handles,
            (double X, double Y)? rowOrigin = null, bool historical = false)
            => SetLabel(entity, handles, historical
                ? XLayoutManagedEntity.RowLabelHistoryKind : XLayoutManagedEntity.RowLabelKind, rowOrigin);

        internal static bool SetColumn(Entity entity, IEnumerable<string> handles)
            => SetLabel(entity, handles, XLayoutManagedEntity.ColumnLabelKind, null);

        private static bool SetLabel(Entity entity, IEnumerable<string> handles,
            string kind, (double X, double Y)? rowOrigin)
        {
            if (entity == null) return false;
            try
            {
                var values = EncodeValues(kind, handles);
                if (values.Count == 0) return false;
                using (var data = new ResultBuffer(
                    new TypedValue((int)DxfCode.ExtendedDataRegAppName,
                        XLayoutManagedEntity.ApplicationName)))
                {
                    foreach (string value in values)
                        data.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, value));
                    if (rowOrigin.HasValue)
                    {
                        var origin = rowOrigin.Value;
                        data.Add(new TypedValue((int)DxfCode.ExtendedDataXCoordinate,
                            new Point3d(origin.X, origin.Y, 0d)));
                    }
                    entity.XData = data;
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("XLAYOUT 标签元数据写入失败: " + ex.Message);
                return false;
            }
        }

        // 短签名沿用旧版 [类型, 签名]。大批量时按完整句柄切片，记录原签名
        // 长度以拒绝缺片数据，避免局部重排误删仍有其他所有者的标签。
        internal static IReadOnlyList<string> EncodeValues(string kind, IEnumerable<string> handles)
        {
            string joined = Signature(handles);
            if (joined.Length == 0 || joined.Any(c =>
                c != XLayoutManagedEntity.HandleSeparator && !Uri.IsHexDigit(c)))
                return Array.Empty<string>();
            if (joined.Length <= MaxChunkLength) return new[] { kind, joined };
            var values = new List<string> { kind, "LEN=" + joined.Length.ToString(CultureInfo.InvariantCulture) };
            int start = 0;
            while (joined.Length - start > MaxChunkLength)
            {
                int end = joined.LastIndexOf(XLayoutManagedEntity.HandleSeparator,
                    start + MaxChunkLength, MaxChunkLength + 1);
                if (end <= start) return Array.Empty<string>();
                values.Add(joined.Substring(start, end - start));
                start = end + 1;
            }
            values.Add(joined.Substring(start));
            return values;
        }

        internal static bool TryParseValues(IReadOnlyList<string> values, bool column,
            bool hasOrigin, out string[] handles, out bool historical)
        {
            handles = Array.Empty<string>();
            historical = false;
            if (values == null || values.Count < 2 || string.IsNullOrEmpty(values[1])) return false;
            bool history = string.Equals(values[0], XLayoutManagedEntity.RowLabelHistoryKind,
                StringComparison.OrdinalIgnoreCase);
            if (history)
            {
                if (column || !hasOrigin) return false;
            }
            else if (!string.Equals(values[0], column ? XLayoutManagedEntity.ColumnLabelKind
                : XLayoutManagedEntity.RowLabelKind, StringComparison.OrdinalIgnoreCase)) return false;

            string joined = values[1];
            if (joined.StartsWith("LEN=", StringComparison.Ordinal))
            {
                if (values.Count < 4 || !int.TryParse(joined.Substring(4), NumberStyles.None,
                        CultureInfo.InvariantCulture, out int length)) return false;
                joined = string.Join(XLayoutManagedEntity.HandleSeparator.ToString(), values.Skip(2));
                if (joined.Length != length) return false;
            }
            else if (values.Count != 2) return false;

            string[] parsed = joined.Split(XLayoutManagedEntity.HandleSeparator)
                .Select(handle => handle.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (parsed.Any(handle => handle.Length == 0 || !handle.All(Uri.IsHexDigit))) return false;
            handles = parsed;
            historical = history;
            return true;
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
