using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Dwg;

namespace UNCAD.Features.XLayout
{
    /// <summary>D-066：只认写入器的完整记录。未知字段或第二份身份不能授权改字或删线。</summary>
    internal static class XLayoutManagedData
    {
        internal static bool TryRead(Entity entity, bool marker, out string[] owners,
            out (double X, double Y)? origin, out bool historical)
        {
            owners = Array.Empty<string>();
            origin = null;
            historical = false;
            if (marker ? !(entity is Line) : !(entity is DBText)) return false;
            try
            {
                using (var data = entity.GetXDataForApplication(XLayoutManagedEntity.ApplicationName))
                    return TryParse(data?.AsArray(), marker, out owners, out origin, out historical);
            }
            catch { return false; }
        }

        internal static bool TryParse(TypedValue[] fields, bool marker, out string[] owners,
            out (double X, double Y)? origin, out bool historical)
        {
            owners = Array.Empty<string>();
            origin = null;
            historical = false;
            if (fields == null || (fields.Length != 3 && fields.Length != 4)
                || fields[0].TypeCode != (int)DxfCode.ExtendedDataRegAppName
                || !string.Equals(fields[0].Value as string, XLayoutManagedEntity.ApplicationName,
                    StringComparison.OrdinalIgnoreCase)
                || fields[1].TypeCode != (int)DxfCode.ExtendedDataAsciiString
                || fields[2].TypeCode != (int)DxfCode.ExtendedDataAsciiString
                || !(fields[2].Value is string handles)) return false;

            string kind = fields[1].Value as string;
            bool history = string.Equals(kind, XLayoutManagedEntity.RowLabelHistoryKind,
                StringComparison.OrdinalIgnoreCase);
            string expected = marker ? XLayoutManagedEntity.DuplicateMarkerKind : XLayoutManagedEntity.RowLabelKind;
            if (history ? marker || fields.Length != 4
                : !string.Equals(kind, expected, StringComparison.OrdinalIgnoreCase)) return false;

            string[] parsed = handles.Split(XLayoutManagedEntity.HandleSeparator);
            if (marker && (parsed.Length != 1 || fields.Length != 3)) return false;
            // 同一十六进制句柄可能有多种拼写。保留原文，拒绝一份记录中的重复归属。
            var unique = new HashSet<ulong>();
            for (int i = 0; i < parsed.Length; i++)
            {
                parsed[i] = parsed[i].Trim();
                if (!ulong.TryParse(parsed[i], NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out ulong handle) || handle == 0
                    || !unique.Add(handle)) return false;
            }
            // 旧活动标签没有原点。拆行保留的活动标签和历史标签可以携带一个原点。
            if (fields.Length == 4)
            {
                if (fields[3].TypeCode != (int)DxfCode.ExtendedDataXCoordinate
                    || !(fields[3].Value is Point3d point)
                    || double.IsNaN(point.X) || double.IsInfinity(point.X)
                    || double.IsNaN(point.Y) || double.IsInfinity(point.Y)) return false;
                origin = (point.X, point.Y);
            }
            owners = parsed;
            historical = history;
            return true;
        }
    }
}
