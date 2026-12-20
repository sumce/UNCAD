using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Geometry;
using UNCAD.Core.Text;

namespace UNCAD.Core.Dwg
{
    /// <summary>
    /// 排版时不移动的图框：未参与图框 + 被取消勾选（不在最终参与集）的图框。
    /// 用于事务前的静止图框碰撞预检，也是目标交换合法性的判据——只有这些
    /// 图框的位置算“被占用”，参与移动的图框互相对调目标不算碰撞。
    /// </summary>
    public sealed class XLayoutStationaryFrame
    {
        public XLayoutStationaryFrame(string handle, FrameRectangle boundary,
            bool excludedFromArrangement = false)
        {
            Handle = handle ?? "";
            Boundary = boundary;
            ExcludedFromArrangement = excludedFromArrangement;
        }

        public string Handle { get; }
        public FrameRectangle Boundary { get; }
        /// <summary>曾被选中但最终未参与排版（选择窗取消勾选/筛选排除）。</summary>
        public bool ExcludedFromArrangement { get; }
    }

    /// <summary>一张参与图框的最终移动计划（事务前算好，事务内只执行）。</summary>
    public sealed class XLayoutMoveOperation
    {
        internal XLayoutMoveOperation(XLayoutPlacement placement, FrameRectangle target,
            double displacementX, double displacementY, double displacementZ, bool inPlace)
        {
            Placement = placement;
            Target = target;
            DisplacementX = displacementX;
            DisplacementY = displacementY;
            DisplacementZ = displacementZ;
            InPlace = inPlace;
        }

        public XLayoutPlacement Placement { get; }
        public string Handle => Placement?.Item?.Handle ?? "";
        /// <summary>最终目标矩形（WCS 平面）。</summary>
        public FrameRectangle Target { get; }
        public double DisplacementX { get; }
        public double DisplacementY { get; }
        /// <summary>
        /// XL-011：Z 位移 = 目标标高（排版原点 Z）− 图框当前标高；不是每次叠加
        /// origin.Z。重复排版时图框已在原点 Z，位移为 0，不会持续累加。
        /// </summary>
        public double DisplacementZ { get; }
        /// <summary>XY 与 Z 位移都已在容差内：整框跳过。</summary>
        public bool InPlace { get; }
    }

    /// <summary>移动目标与静止图框的碰撞条目。</summary>
    public sealed class XLayoutTargetCollision
    {
        public string MovingHandle { get; set; } = "";
        public string StationaryHandle { get; set; } = "";
        public FrameRectangle Target { get; set; }
        public FrameRectangle Stationary { get; set; }
        public bool StationaryExcludedFromArrangement { get; set; }
        public string Detail { get; set; } = "";
    }

    /// <summary>
    /// XL-002/XL-011：事务前的移动计划 + 静止图框碰撞预检。
    /// - 目标矩形 = 图框原边界 + 布局平移量 + 排版原点；
    /// - XY 为 WCS 平面相对平移；Z 为绝对目标标高（见
    ///   <see cref="XLayoutMoveOperation.DisplacementZ"/>）；
    /// - 参与移动的图框之间不互判碰撞（合法目标交换不拦截）；目标与未参与/
    ///   被取消勾选的静止图框正面积重叠才算碰撞（擦边不算）。
    /// </summary>
    public sealed class XLayoutMovePlan
    {
        private XLayoutMovePlan(double originX, double originY, double originZ,
            IReadOnlyList<XLayoutMoveOperation> operations,
            IReadOnlyList<XLayoutStationaryFrame> stationaryFrames,
            IReadOnlyList<XLayoutTargetCollision> collisions)
        {
            OriginX = originX;
            OriginY = originY;
            OriginZ = originZ;
            Operations = operations ?? Array.Empty<XLayoutMoveOperation>();
            StationaryFrames = stationaryFrames;
            Collisions = collisions ?? Array.Empty<XLayoutTargetCollision>();
        }

        public double OriginX { get; }
        public double OriginY { get; }
        public double OriginZ { get; }
        public IReadOnlyList<XLayoutMoveOperation> Operations { get; }
        internal IReadOnlyList<XLayoutStationaryFrame> StationaryFrames { get; }
        public IReadOnlyList<XLayoutTargetCollision> Collisions { get; }
        public int InPlaceCount => Operations.Count(operation => operation.InPlace);
        public int MovingCount => Operations.Count(operation => !operation.InPlace);
        public bool HasCollisions => Collisions.Count > 0;

        public static XLayoutMovePlan Build(IReadOnlyList<XLayoutPlacement> placements,
            double originX, double originY, double originZ,
            IEnumerable<XLayoutStationaryFrame> stationaryFrames = null,
            IDictionary<string, double> sourceElevationByHandle = null,
            double tolerance = 1e-9)
        {
            if (tolerance < 0d) throw new ArgumentOutOfRangeException(nameof(tolerance));
            var operations = new List<XLayoutMoveOperation>();
            foreach (XLayoutPlacement placement in placements ?? Array.Empty<XLayoutPlacement>())
            {
                if (placement?.Item?.Boundary == null) continue;
                FrameRectangle boundary = placement.Item.Boundary;
                double targetX = boundary.MinX + placement.TranslationX + originX;
                double targetY = boundary.MinY + placement.TranslationY + originY;
                var target = new FrameRectangle(placement.Item.Handle ?? "",
                    targetX, targetY,
                    targetX + boundary.Width, targetY + boundary.Height);
                double sourceZ = 0d;
                string handle = placement.Item.Handle ?? "";
                if (sourceElevationByHandle != null
                    && sourceElevationByHandle.TryGetValue(handle, out double elevation)
                    && !double.IsNaN(elevation) && !double.IsInfinity(elevation))
                    sourceZ = elevation;
                double dx = placement.TranslationX + originX;
                double dy = placement.TranslationY + originY;
                double dz = originZ - sourceZ;
                bool inPlace = Math.Sqrt(dx * dx + dy * dy + dz * dz) <= tolerance;
                operations.Add(new XLayoutMoveOperation(placement, target, dx, dy, dz, inPlace));
            }

            XLayoutStationaryFrame[] stationary = (stationaryFrames
                    ?? Enumerable.Empty<XLayoutStationaryFrame>())
                .Where(frame => frame?.Boundary != null && frame.Handle.Length > 0)
                .ToArray();
            var collisions = new List<XLayoutTargetCollision>();
            foreach (XLayoutMoveOperation operation in operations)
            {
                // 已在位的图框不移动；仅改 Z 的图框不平移 XY 足迹，二者都不做
                // 2D 碰撞判定（否则原本就重叠的静止框会让重复排版永远被拦截）。
                if (operation.InPlace) continue;
                if (Math.Abs(operation.DisplacementX) <= tolerance
                    && Math.Abs(operation.DisplacementY) <= tolerance) continue;
                foreach (XLayoutStationaryFrame frame in stationary)
                {
                    if (string.Equals(frame.Handle, operation.Handle,
                        StringComparison.OrdinalIgnoreCase)) continue;
                    if (!XLayoutMovePlanGeometry.OverlapsInterior(
                        operation.Target, frame.Boundary)) continue;
                    collisions.Add(new XLayoutTargetCollision
                    {
                        MovingHandle = operation.Handle,
                        StationaryHandle = frame.Handle,
                        Target = operation.Target,
                        Stationary = frame.Boundary,
                        StationaryExcludedFromArrangement = frame.ExcludedFromArrangement,
                        Detail = "移动图框 " + operation.Handle + " 的目标位置 "
                            + XLayoutMovePlanGeometry.Describe(operation.Target)
                            + " 与静止图框 " + frame.Handle + " "
                            + XLayoutMovePlanGeometry.Describe(frame.Boundary)
                            + (frame.ExcludedFromArrangement ? "（已选中但未参与排版）" : "")
                            + " 重叠"
                    });
                }
            }
            return new XLayoutMovePlan(originX, originY, originZ, operations, stationary, collisions);
        }
    }

    internal static class XLayoutMovePlanGeometry
    {
        public static bool OverlapsInterior(FrameRectangle left, FrameRectangle right)
        {
            if (left == null || right == null) return false;
            double tolerance = Math.Max(1e-6,
                Math.Min(Math.Max(left.Width, left.Height), Math.Max(right.Width, right.Height)) * 1e-9);
            double overlapX = Math.Min(left.MaxX, right.MaxX) - Math.Max(left.MinX, right.MinX);
            double overlapY = Math.Min(left.MaxY, right.MaxY) - Math.Max(left.MinY, right.MinY);
            return overlapX > tolerance && overlapY > tolerance;
        }

        public static string Describe(FrameRectangle rectangle)
            => "X[" + TextFormatter.FormatNum(rectangle.MinX) + ".."
                + TextFormatter.FormatNum(rectangle.MaxX) + "] Y["
                + TextFormatter.FormatNum(rectangle.MinY) + ".."
                + TextFormatter.FormatNum(rectangle.MaxY) + "]";
    }

    /// <summary>碰撞/归属诊断的展示格式化（纯逻辑）。</summary>
    public static class XLayoutSafetyDiagnostics
    {
        /// <summary>XL-013：提交后失败标题（不能写成“执行失败”）。</summary>
        public const string PostCommitFailureHeading = "XLAYOUT 排版已提交，后处理失败";

        public static string FormatCollisionReport(
            IReadOnlyList<XLayoutTargetCollision> collisions, int maxShown = 10)
        {
            if (collisions == null || collisions.Count == 0) return "";
            int shown = Math.Max(1, maxShown);
            var lines = new List<string>
            {
                "检测到 " + collisions.Count + " 处目标位置与静止图框重叠，本次未写入任何图形："
            };
            lines.AddRange(collisions.Take(shown).Select(collision => collision.Detail + "。"));
            if (collisions.Count > shown)
                lines.Add("…等共 " + collisions.Count + " 处（完整清单见文件日志）。");
            return string.Join(Environment.NewLine, lines);
        }

        public static string FormatOwnershipSummary(
            IReadOnlyList<XLayoutOwnershipIssue> issues, int maxShown = 5)
        {
            if (issues == null || issues.Count == 0) return "";
            int shown = Math.Max(1, maxShown);
            int entityIssues = issues.Count(issue => !issue.IsStationaryFrameWarning);
            var parts = new List<string>();
            if (entityIssues > 0)
            {
                parts.Add("未随框移动的跨框/歧义图元 " + entityIssues + " 个（"
                    + string.Join("、", issues.Where(issue => !issue.IsStationaryFrameWarning)
                        .Take(shown).Select(issue => issue.EntityType + " " + issue.Handle))
                    + (entityIssues > shown ? " 等" : "") + "，详情见文件日志）");
            }
            int frameWarnings = issues.Count(issue => issue.IsStationaryFrameWarning);
            if (frameWarnings > 0)
                parts.Add("未参与图框无法纳入碰撞预检 " + frameWarnings + " 个（详情见文件日志）");
            return string.Join("；", parts);
        }

        /// <summary>
        /// XL-013 提交后失败的说明文案：明确“图形已提交”，并说明重跑 XLAYOUT
        /// 不会重复移动（移动计划按绝对目标计算，幂等）。
        /// </summary>
        public static string DescribePostCommitFailure(Exception ex)
        {
            return "图框已写入图纸（写事务已提交），但后续步骤（统计/报表/定位/窗口）失败。"
                + Environment.NewLine
                + "不要为“重试后处理”而按旧原点再次排版：重复执行 XLAYOUT 不会重复移动"
                + "已在目标位置的图框（XY 重新对齐到目标、Z 为绝对目标标高）。"
                + Environment.NewLine + (ex?.ToString() ?? "未提供异常详情。");
        }
    }
}
