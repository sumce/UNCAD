using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Geometry;
using UNCAD.Core.Text;

namespace UNCAD.Core.Dwg
{
    /// <summary>
    /// XL-001/XL-003：XLAYOUT 实体归属判定结果。归属判定是全空间图框（参与 +
    /// 未参与）对所有实体的索引；只有唯一归属参与图框的实体才进入可移动集，
    /// 跨框或锚点歧义的实体保持原位并报告句柄/类型。
    /// </summary>
    public enum XLayoutOwnershipOutcome
    {
        /// <summary>唯一归属一张参与排版的图框，可随它移动。</summary>
        Movable,
        /// <summary>归属未参与排版的静止图框，保持原位（正常情况，不逐条报告）。</summary>
        Stationary,
        /// <summary>几何跨越多个图框，无法安全归属；报告并保持原位。</summary>
        CrossFrame,
        /// <summary>锚点落在重叠图框内（含未参与图框），无法唯一归属；报告并保持原位。</summary>
        Ambiguous,
        /// <summary>不属于任何图框，不参与排版（正常情况，不报告）。</summary>
        Unassigned
    }

    /// <summary>归属索引里的一张图框：参与排版（IsSelected）或静止。</summary>
    public sealed class XLayoutOwnershipFrame
    {
        public XLayoutOwnershipFrame(string handle, FrameRectangle boundary, bool isSelected)
        {
            Handle = handle ?? "";
            Boundary = boundary;
            IsSelected = isSelected;
        }

        public string Handle { get; }
        public FrameRectangle Boundary { get; }
        public bool IsSelected { get; }
    }

    /// <summary>待归属图元的纯几何/语义描述（由 Cad 层从真实实体读出）。</summary>
    public sealed class XLayoutOwnershipEntity
    {
        public string Handle { get; set; } = "";
        public string EntityType { get; set; } = "";
        /// <summary>是否有锚点（文字插入点、块插入点、标注文字位置或几何中心）。</summary>
        public bool HasAnchor { get; set; }
        public double AnchorX { get; set; }
        public double AnchorY { get; set; }
        /// <summary>
        /// 锚点是否具有归属权威：文字/多行文字/MText/块插入点/表格中心为 true。
        /// 长文本锚点在框内但外包框伸进邻框时仍随锚点归属（不把长文本当跨框连接）；
        /// 线、多段线、引线、标注等几何按外包框判定，跨框即报告。
        /// </summary>
        public bool AnchorIsAuthoritative { get; set; }
        public bool HasBounds { get; set; }
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
    }

    /// <summary>归属判定结论（可单测的纯数据）。</summary>
    public sealed class XLayoutOwnershipDecision
    {
        internal XLayoutOwnershipDecision(XLayoutOwnershipOutcome outcome, string ownerHandle,
            IEnumerable<string> frameHandles, string detail)
        {
            Outcome = outcome;
            OwnerHandle = ownerHandle ?? "";
            FrameHandles = (frameHandles ?? Enumerable.Empty<string>())
                .Where(handle => !string.IsNullOrWhiteSpace(handle))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(handle => handle, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Detail = detail ?? "";
        }

        public XLayoutOwnershipOutcome Outcome { get; }
        /// <summary>Movable/Stationary 时命中的图框句柄。</summary>
        public string OwnerHandle { get; }
        /// <summary>与判定相关的图框句柄（按句柄排序）。</summary>
        public IReadOnlyList<string> FrameHandles { get; }
        public string Detail { get; }
        public bool IsMovable => Outcome == XLayoutOwnershipOutcome.Movable;
        /// <summary>需要报告给用户的异常归属（跨框/歧义）。</summary>
        public bool IsDiagnostic => Outcome == XLayoutOwnershipOutcome.CrossFrame
            || Outcome == XLayoutOwnershipOutcome.Ambiguous;
    }

    /// <summary>跨框/歧义实体诊断条目（收集器产出，Feature 过滤并报告）。</summary>
    public sealed class XLayoutOwnershipIssue
    {
        public string Handle { get; set; } = "";
        public string EntityType { get; set; } = "";
        public XLayoutOwnershipOutcome Outcome { get; set; }
        public IReadOnlyList<string> FrameHandles { get; set; } = Array.Empty<string>();
        public string Message { get; set; } = "";
        /// <summary>未参与图框自身无法纳入索引（旋转/边界读取失败）的提醒。</summary>
        public bool IsStationaryFrameWarning { get; set; }
    }

    internal static class XLayoutOwnershipGeometry
    {
        public static bool ContainsStrict(FrameRectangle boundary, double x, double y)
        {
            if (boundary == null) return false;
            double tolerance = Math.Max(1e-6,
                Math.Max(boundary.Width, boundary.Height) * 1e-9);
            return x > boundary.MinX + tolerance && x < boundary.MaxX - tolerance
                && y > boundary.MinY + tolerance && y < boundary.MaxY - tolerance;
        }

        /// <summary>
        /// 与图框内部相交：有面积的图元要求正面积重叠（相邻图框共享边界时，
        /// 本框内贴边的图元不会被误判成跨入邻框）；线/点这类退化外包框在某个
        /// 轴上宽度为 0，该轴只要求坐标落在图框内，另一轴仍要求正重叠。
        /// </summary>
        public static bool OverlapsInterior(FrameRectangle boundary,
            double minX, double minY, double maxX, double maxY)
        {
            if (boundary == null) return false;
            double tolerance = Math.Max(1e-6,
                Math.Max(boundary.Width, boundary.Height) * 1e-9);
            return OverlapsAxis(minX, maxX, boundary.MinX, boundary.MaxX, tolerance)
                && OverlapsAxis(minY, maxY, boundary.MinY, boundary.MaxY, tolerance);
        }

        private static bool OverlapsAxis(double min, double max,
            double boundaryMin, double boundaryMax, double tolerance)
        {
            if (max - min <= tolerance)
            {
                double value = (min + max) / 2d;
                return value >= boundaryMin - tolerance
                    && value <= boundaryMax + tolerance;
            }
            return Math.Min(boundaryMax, max) - Math.Max(boundaryMin, min) > tolerance;
        }
    }

    /// <summary>
    /// XL-001/XL-003 的纯归属解析器：全空间图框索引 vs 初始候选 vs 移动集。
    /// 规则：
    /// 1. 未参与图框绝不属于移动集——锚点/外包框落在未参与图框内即保持原位；
    /// 2. 文字/块/表格的锚点权威（长文本不当作跨框连接），但锚点落在重叠
    ///    图框（含未参与框）时按歧义报告，不移动；
    /// 3. 线/多段线/引线/标注等几何按外包框判定，正面积跨越多个图框即跨框
    ///    报告，不移动（相邻框共享边界不算跨框）；
    /// 4. 不属于任何图框的图元静默忽略。
    /// </summary>
    public static class XLayoutOwnershipResolver
    {
        public static XLayoutOwnershipDecision Resolve(
            IReadOnlyList<XLayoutOwnershipFrame> frames,
            XLayoutOwnershipEntity entity)
        {
            if (frames == null || entity == null) return Unassigned();
            XLayoutOwnershipFrame[] all = frames
                .Where(frame => frame?.Boundary != null).ToArray();
            if (all.Length == 0) return Unassigned();

            if (entity.HasAnchor && entity.AnchorIsAuthoritative)
            {
                XLayoutOwnershipFrame[] atAnchor = OwnersAtPoint(all, entity.AnchorX, entity.AnchorY);
                if (atAnchor.Length > 0) return DecideAtAnchor(atAnchor, entity);
            }

            if (entity.HasBounds)
            {
                XLayoutOwnershipFrame[] overlapping = all.Where(frame =>
                    XLayoutOwnershipGeometry.OverlapsInterior(frame.Boundary,
                        entity.MinX, entity.MinY, entity.MaxX, entity.MaxY)).ToArray();
                if (overlapping.Length > 0) return DecideByBounds(overlapping);
            }

            if (entity.HasAnchor)
            {
                XLayoutOwnershipFrame[] atAnchor = OwnersAtPoint(all, entity.AnchorX, entity.AnchorY);
                if (atAnchor.Length > 0) return DecideAtAnchor(atAnchor, entity);
            }
            return Unassigned();
        }

        private static XLayoutOwnershipFrame[] OwnersAtPoint(
            XLayoutOwnershipFrame[] frames, double x, double y)
            => frames.Where(frame => frame.Boundary.Contains(x, y)).ToArray();

        private static XLayoutOwnershipDecision DecideAtAnchor(
            XLayoutOwnershipFrame[] owners, XLayoutOwnershipEntity entity)
        {
            XLayoutOwnershipFrame[] stationary = owners.Where(frame => !frame.IsSelected).ToArray();
            if (stationary.Length > 0)
            {
                // 全部命中都是未参与图框：正常静止归属（不报告）。
                if (stationary.Length == owners.Length)
                    return new XLayoutOwnershipDecision(XLayoutOwnershipOutcome.Stationary,
                        stationary[0].Handle, owners.Select(frame => frame.Handle),
                        "锚点位于未参与图框内");
                // 参与框与未参与框重叠：归属不确定，报告并保持原位。
                return new XLayoutOwnershipDecision(XLayoutOwnershipOutcome.Ambiguous, "",
                    owners.Select(frame => frame.Handle),
                    "锚点位于重叠图框内（含未参与图框 " + string.Join("、",
                        stationary.Select(frame => frame.Handle)) + "）");
            }

            // 全为参与图框：若锚点严格落在其中一张内部（只是擦到另一张的
            // 容差边界），按严格内部图框归属；否则视为重叠歧义。
            XLayoutOwnershipFrame[] strict = owners
                .Where(frame => XLayoutOwnershipGeometry.ContainsStrict(
                    frame.Boundary, entity.AnchorX, entity.AnchorY)).ToArray();
            if (strict.Length == 1)
                return Movable(strict[0].Handle);
            if (owners.Length == 1) return Movable(owners[0].Handle);
            return new XLayoutOwnershipDecision(XLayoutOwnershipOutcome.Ambiguous, "",
                owners.Select(frame => frame.Handle), "锚点位于重叠图框内");
        }

        private static XLayoutOwnershipDecision DecideByBounds(
            XLayoutOwnershipFrame[] overlapping)
        {
            if (overlapping.Length == 1)
            {
                return overlapping[0].IsSelected
                    ? Movable(overlapping[0].Handle)
                    : new XLayoutOwnershipDecision(XLayoutOwnershipOutcome.Stationary,
                        overlapping[0].Handle, new[] { overlapping[0].Handle },
                        "位于未参与图框 " + overlapping[0].Handle + " 内");
            }

            bool hasSelected = overlapping.Any(frame => frame.IsSelected);
            if (!hasSelected)
            {
                return new XLayoutOwnershipDecision(XLayoutOwnershipOutcome.Stationary, "",
                    overlapping.Select(frame => frame.Handle), "位于未参与图框内");
            }

            bool hasStationary = overlapping.Any(frame => !frame.IsSelected);
            return new XLayoutOwnershipDecision(XLayoutOwnershipOutcome.CrossFrame, "",
                overlapping.Select(frame => frame.Handle),
                hasStationary ? "跨越图框（含未参与图框）" : "跨越图框");
        }

        private static XLayoutOwnershipDecision Movable(string handle)
            => new XLayoutOwnershipDecision(XLayoutOwnershipOutcome.Movable, handle,
                new[] { handle }, "唯一归属参与图框 " + handle);

        private static XLayoutOwnershipDecision Unassigned()
            => new XLayoutOwnershipDecision(XLayoutOwnershipOutcome.Unassigned, "",
                Array.Empty<string>(), "不属于任何图框");
    }

    /// <summary>归属诊断文案（纯逻辑，供 Feature 日志/提示与测试共用）。</summary>
    public static class XLayoutOwnershipDiagnostics
    {
        public static string Describe(XLayoutOwnershipEntity entity,
            XLayoutOwnershipDecision decision)
        {
            string type = string.IsNullOrWhiteSpace(entity?.EntityType)
                ? "图元" : entity.EntityType.Trim();
            string handle = string.IsNullOrWhiteSpace(entity?.Handle)
                ? "未知" : entity.Handle.Trim();
            string frames = decision != null && decision.FrameHandles.Count > 0
                ? "图框 " + string.Join("、", decision.FrameHandles) : "";
            if (decision == null)
                return "图元 " + type + "（句柄 " + handle + "）归属未判定，未移动。";
            switch (decision.Outcome)
            {
                case XLayoutOwnershipOutcome.CrossFrame:
                    return "跨框图元 " + type + "（句柄 " + handle + "）：外包框与"
                        + frames + " 正面积重叠，无法安全归属，未随框移动"
                        + "（可能为跨框连接/引线/标注，请人工核对）。";
                case XLayoutOwnershipOutcome.Ambiguous:
                    return "归属歧义图元 " + type + "（句柄 " + handle + "）："
                        + decision.Detail + (frames.Length > 0 ? "（" + frames + "）" : "")
                        + "，未移动。";
                default:
                    return "图元 " + type + "（句柄 " + handle + "）：" + decision.Detail + "。";
            }
        }

        public static string DescribeStationaryFrameWarning(string handle, string reason)
        {
            string normalized = string.IsNullOrWhiteSpace(handle) ? "未知" : handle.Trim();
            return "未参与图框（句柄 " + normalized + "）未纳入归属/碰撞预检："
                + (string.IsNullOrWhiteSpace(reason) ? "边界读取失败" : reason.Trim())
                + "；该框及其内容仍不会被移动，请人工核对目标位置。";
        }
    }
}
