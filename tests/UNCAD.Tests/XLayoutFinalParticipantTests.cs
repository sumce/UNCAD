using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.Text;
using UNCAD.Features.XLayout;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// XL-005/XL-010/XL-013 的纯逻辑口径：
    /// - 提示框句柄必须由“实际参与评估的集合”产生（排除原件/副本后不残留旧告警）；
    /// - 缺回路 + 待确认并存时颜色仍按现场口径取黄，就绪排序仍按缺回路等级；
    /// - 提交后失败文案明确“已提交”，不得写成“执行失败”。
    /// </summary>
    public sealed class XLayoutFinalParticipantTests
    {
        private const string Machine = "MEDPC01";
        private const string Circuit = "AC Rack";
        private const string UpA = "3N-11B1A-PP-02";
        private const string UpB = "3N-31D2A-PP-03";

        private static MachineRow Row(string circuit, string upstream)
            => new MachineRow
            {
                MachineId = Machine, CircuitName = circuit, Fr = upstream,
                Region = "AMHS", Batch = "B1", Seq = "7"
            };

        private static XLayoutFrameItem Item(string circuit, string upstream, int x,
            string handle, bool keyed = true)
            => new XLayoutFrameItem(Machine, circuit,
                new FrameRectangle(handle, x, 0, x + 800, 400), handle,
                upstream ?? "", keyed && upstream != null
                    ? CircuitIdentityKey.Of(new MachineRow
                        { MachineId = Machine, CircuitName = circuit, Fr = upstream })
                    : "");

        private static XLayoutWorkbookContext Workbook(params MachineRow[] rows)
        {
            var byMachine = new Dictionary<string, List<MachineRow>>(
                IdentityTextNormalizer.Comparer);
            foreach (MachineRow row in rows)
            {
                string key = IdentityTextNormalizer.Key(row.MachineId);
                if (!byMachine.TryGetValue(key, out List<MachineRow> bucket))
                    byMachine[key] = bucket = new List<MachineRow>();
                bucket.Add(row);
            }
            return new XLayoutWorkbookContext(true, byMachine, rows.ToList(),
                new Dictionary<string, string>());
        }

        [Fact]
        public void WarningHandles_FollowTheEvaluatedParticipantSet()
        {
            XLayoutWorkbookContext workbook = Workbook(Row(Circuit, UpA), Row(Circuit, UpB));
            XLayoutFrameItem originalA = Item(Circuit, UpA, 0, "h1");
            XLayoutFrameItem originalB = Item(Circuit, UpB, 2000, "h2");
            XLayoutFrameItem copyB = Item(Circuit, UpB, 4000, "h3");

            // 初始选中集：A、B(原件)、B(副本) —— B 两张都应画黄框，A 不受影响。
            var allWarning = new Dictionary<string, XLayoutMarkerKind>(StringComparer.OrdinalIgnoreCase);
            XLayoutCircuitStatus.Evaluate(new[] { originalA, originalB, copyB },
                workbook, allWarning);
            Assert.Equal(2, allWarning.Count);
            Assert.Equal(XLayoutMarkerKind.Duplicate, allWarning["h2"]);
            Assert.Equal(XLayoutMarkerKind.Duplicate, allWarning["h3"]);

            // 最终参与集：排除原件 B 只留副本 —— 副本顶替 UpB 行，不再是重复；
            // 以最终集重新评估后旧副本黄框句柄必须消失（XL-005）。
            var finalWarning = new Dictionary<string, XLayoutMarkerKind>(StringComparer.OrdinalIgnoreCase);
            XLayoutCircuitStatus.Evaluate(new[] { originalA, copyB }, workbook, finalWarning);
            Assert.DoesNotContain("h3", finalWarning.Keys);
            Assert.Empty(finalWarning);
        }

        [Fact]
        public void MissingPlusPending_YellowColorWins_ReadinessRankStillMissing()
        {
            // 台账两条同名回路；图上只有一个未记录上游编号的同名图框：
            // 既缺回路（应有 2，只画了 1）又待确认（哪一条说不清）。
            XLayoutWorkbookContext workbook = Workbook(Row(Circuit, UpA), Row(Circuit, UpB));
            var warning = new Dictionary<string, XLayoutMarkerKind>(StringComparer.OrdinalIgnoreCase);

            Dictionary<string, XLayoutMachineSummary> summaries =
                XLayoutCircuitStatus.Evaluate(
                    new[] { Item(Circuit, null, 0, "h1", keyed: false) }, workbook, warning);

            XLayoutMachineSummary summary = Assert.Single(summaries.Values);
            Assert.Equal(1, summary.UnresolvedCircuitCount);
            Assert.Contains("同名回路缺 1 张", Assert.Single(summary.MissingCircuitNames));
            Assert.Equal(1, summary.MissingCircuitCount);
            // 现场口径（2026-11-02）：红只留给“缺回路”，重复/待确认/未知为黄；
            // 两者并存时颜色取黄（提醒先做 U1F/U1U 指认）。
            Assert.Equal(XLayoutLabelStatus.Warning, summary.LabelStatus);
            // 排序等级仍按缺回路（D-045）：完整 0 > 重复/多出/待确认 1 > 缺回路 2。
            Assert.Equal(2, summary.ReadinessRank);
            Assert.Contains("待确认 1", summary.StatusText, StringComparison.Ordinal);
            Assert.Contains("缺少回路 1", summary.StatusText, StringComparison.Ordinal);
            Assert.Equal(XLayoutMarkerKind.Pending, warning["h1"]);
        }

        [Fact]
        public void PostCommitFailure_IsReportedAsCommittedPostProcessingFailure()
        {
            string heading = XLayoutSafetyDiagnostics.PostCommitFailureHeading;
            string message = XLayoutSafetyDiagnostics.DescribePostCommitFailure(
                new InvalidOperationException("报表写入失败"));

            Assert.Contains("已提交", heading, StringComparison.Ordinal);
            Assert.Contains("后处理失败", heading, StringComparison.Ordinal);
            Assert.DoesNotContain("执行失败", heading, StringComparison.Ordinal);
            Assert.Contains("图框已写入图纸", message, StringComparison.Ordinal);
            Assert.Contains("不会重复移动", message, StringComparison.Ordinal);
            Assert.Contains("报表写入失败", message, StringComparison.Ordinal);
        }

        [Fact]
        public void OwnershipDiagnostics_ReportHandleAndTypeAndTrimToShownLimit()
        {
            var issues = new List<XLayoutOwnershipIssue>
            {
                new XLayoutOwnershipIssue
                {
                    Handle = "A1", EntityType = "LINE", Outcome = XLayoutOwnershipOutcome.CrossFrame,
                    FrameHandles = new[] { "F1", "F2" },
                    Message = "跨框图元 LINE（句柄 A1）"
                },
                new XLayoutOwnershipIssue
                {
                    Handle = "A2", EntityType = "TEXT", Outcome = XLayoutOwnershipOutcome.Ambiguous,
                    FrameHandles = new[] { "F1" },
                    Message = "归属歧义图元 TEXT（句柄 A2）"
                },
                new XLayoutOwnershipIssue
                {
                    Handle = "F9", EntityType = "INSERT",
                    Outcome = XLayoutOwnershipOutcome.Unassigned,
                    IsStationaryFrameWarning = true,
                    Message = "未参与图框（句柄 F9）无法纳入碰撞预检"
                }
            };

            string summary = XLayoutSafetyDiagnostics.FormatOwnershipSummary(issues, maxShown: 1);
            Assert.Contains("跨框/歧义图元 2 个", summary, StringComparison.Ordinal);
            Assert.Contains("LINE A1", summary, StringComparison.Ordinal);
            Assert.Contains("等", summary, StringComparison.Ordinal);
            Assert.DoesNotContain("TEXT A2", summary, StringComparison.Ordinal);
            Assert.Contains("未参与图框无法纳入碰撞预检 1 个", summary, StringComparison.Ordinal);
        }

        [Fact]
        public void CollisionReport_ListsHandlesAndTruncates()
        {
            FrameRectangle target = new FrameRectangle("A", 0, 0, 100, 100);
            FrameRectangle stationary = new FrameRectangle("B", 50, 50, 150, 150);
            var collisions = Enumerable.Range(0, 3).Select(index =>
                new XLayoutTargetCollision
                {
                    MovingHandle = "A" + index,
                    StationaryHandle = "B" + index,
                    Target = target,
                    Stationary = stationary,
                    Detail = "移动图框 A" + index + " 与静止图框 B" + index + " 重叠"
                }).ToList();

            string report = XLayoutSafetyDiagnostics.FormatCollisionReport(collisions, maxShown: 2);
            Assert.Contains("3 处", report, StringComparison.Ordinal);
            Assert.Contains("A0", report, StringComparison.Ordinal);
            Assert.Contains("B0", report, StringComparison.Ordinal);
            Assert.Contains("A1", report, StringComparison.Ordinal);
            Assert.DoesNotContain("A2", report, StringComparison.Ordinal);
            Assert.Contains("等共 3 处", report, StringComparison.Ordinal);
        }
    }
}
