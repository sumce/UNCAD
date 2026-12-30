using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// XLAYOUT 排列方案（D-045，2026-11-03）：按机台完整性 / 按机台 ID 序 /
    /// 按上游编号同行；行内回路按 Excel 行序（缺失映射退回图上位置）；
    /// 行首标签 RowLabel：机台模式=机台 ID，上游模式=上游编号。
    /// </summary>
    public sealed class XLayoutLayoutArrangeTests
    {
        private static XLayoutFrameItem Item(string machine, string circuit,
            int x, string handle)
            => new XLayoutFrameItem(machine, circuit,
                new FrameRectangle(handle, x, 0, x + 800, 400), handle);

        private static XLayoutArrangeContext Context()
        {
            var context = new XLayoutArrangeContext();
            // 机台就绪等级：MA 完整 / MB 重复 / MC 缺回路 / MD 无基准。
            context.ReadinessRank["MA"] = 0;
            context.ReadinessRank["MB"] = 1;
            context.ReadinessRank["MC"] = 2;
            context.ReadinessRank["MD"] = 3;
            return context;
        }

        [Fact]
        public void MachineReadiness_RanksCompleteBeforeDuplicatedBeforeMissing()
        {
            var context = Context();
            var items = new[]
            {
                Item("MC", "C1", 0, "h1"),   // 缺回路
                Item("MA", "A1", 0, "h2"),   // 完整
                Item("MB", "B1", 0, "h3"),   // 重复
                Item("MD", "D1", 0, "h4")    // 无基准
            };

            var placements = XLayoutLayout.Arrange(items, context,
                XLayoutArrangeMode.MachineReadiness);

            string[] rowOrder = placements
                .GroupBy(placement => placement.RowIndex)
                .OrderBy(group => group.Key)
                .Select(group => group.First().RowLabel)
                .ToArray();
            // 完整 > 重复 > 缺回路 > 无基准。
            Assert.Equal(new[] { "MA", "MB", "MC", "MD" }, rowOrder);
            // 机台模式的行首标签 = 机台 ID。
            Assert.All(placements, placement =>
                Assert.Equal(placement.Item.MachineId, placement.RowLabel));
        }

        [Fact]
        public void MachineIdOrder_IgnoresReadinessAndSortsByName()
        {
            var context = Context();
            var items = new[]
            {
                Item("MC", "C1", 0, "h1"),
                Item("MA", "A1", 0, "h2"),
                Item("MB", "B1", 0, "h3")
            };

            var placements = XLayoutLayout.Arrange(items, context,
                XLayoutArrangeMode.MachineIdOrder);

            string[] rowOrder = placements
                .GroupBy(placement => placement.RowIndex)
                .OrderBy(group => group.Key)
                .Select(group => group.First().RowLabel)
                .ToArray();
            Assert.Equal(new[] { "MA", "MB", "MC" }, rowOrder);
        }

        [Fact]
        public void UpstreamMode_GroupsSameUpstreamIntoOneRow()
        {
            var context = Context();
            context.UpstreamOf[XLayoutArrangeContext.MakeKey("MA", "A1")] = "P-01";
            context.UpstreamOf[XLayoutArrangeContext.MakeKey("MB", "B1")] = "P-01";
            context.UpstreamOf[XLayoutArrangeContext.MakeKey("MC", "C1")] = "P-02";
            // MD 无上游编号 → 归"未配上游"行，排最后。
            var items = new[]
            {
                Item("MC", "C1", 0, "h1"),
                Item("MD", "D1", 0, "h2"),
                Item("MB", "B1", 0, "h3"),
                Item("MA", "A1", 0, "h4")
            };

            var placements = XLayoutLayout.Arrange(items, context,
                XLayoutArrangeMode.Upstream);

            var rows = placements
                .GroupBy(placement => placement.RowIndex)
                .OrderBy(group => group.Key)
                .ToList();
            Assert.Equal(3, rows.Count);
            // P-01 行跨两个机台（同上游一行）；未配上游排最后且用兜底标签。
            Assert.Equal(new[] { "P-01", "P-02", "未配上游" },
                rows.Select(row => row.First().RowLabel).ToArray());
            Assert.Equal(2, rows[0].Count());
            Assert.Contains(rows[0], placement => placement.Item.MachineId == "MA");
            Assert.Contains(rows[0], placement => placement.Item.MachineId == "MB");
        }

        [Fact]
        public void RowMembers_FollowExcelRowOrderBeforeDrawingPosition()
        {
            var context = Context();
            // Excel 行序故意与图上 X 位置相反：行序应优先于位置。
            context.RowOrder[XLayoutArrangeContext.MakeKey("MA", "A2")] = 0;
            context.RowOrder[XLayoutArrangeContext.MakeKey("MA", "A1")] = 1;
            var items = new[]
            {
                Item("MA", "A1", 0, "h1"),    // Excel 第二行，图上最左
                Item("MA", "A2", 2000, "h2")  // Excel 第一行，图上在右
            };

            var placements = XLayoutLayout.Arrange(items, context,
                XLayoutArrangeMode.MachineReadiness);

            Assert.Equal("A2", placements[0].Item.DeviceName);
            Assert.Equal("A1", placements[1].Item.DeviceName);
        }

        [Fact]
        public void RowMembers_ExcelOrderMatchesAcrossCaseAndInnerWhitespace()
        {
            var context = Context();
            // D-021（3.3.3.2 回归锁）：工作簿侧身份 "MQ-01"，图上侧
            // "M Q-01"/"mq-01"（内部空格 + 大小写差异）。行序映射必须照常
            // 命中——旧比较器只 Trim() 且区分大小写，命中失败会静默退回
            // 图上位置序。
            context.RowOrder[XLayoutArrangeContext.MakeKey("MQ-01", "C1")] = 0;
            context.RowOrder[XLayoutArrangeContext.MakeKey("MQ-01", "C2")] = 1;
            var items = new[]
            {
                Item("M Q-01", "C2", 0, "h1"),   // Excel 第二行，图上最左
                Item("mq-01", "C1", 2000, "h2")  // Excel 第一行，图上在右
            };

            var placements = XLayoutLayout.Arrange(items, context,
                XLayoutArrangeMode.MachineReadiness);

            Assert.Equal("C1", placements[0].Item.DeviceName);
            Assert.Equal("C2", placements[1].Item.DeviceName);
        }

        [Fact]
        public void UpstreamMode_GroupsAcrossCaseAndInnerWhitespace()
        {
            var context = Context();
            // D-021（3.3.3.2 回归锁）：上游映射必须跨内部空格/大小写命中，
            // 否则该回路被错分进"未配上游"行（旧比较器只忽略大小写）。
            context.UpstreamOf[XLayoutArrangeContext.MakeKey("MQ-01", "C1")] = "P-01";
            var items = new[]
            {
                Item("M Q-01", "c1", 0, "h1")    // 命中 P-01
            };

            var placements = XLayoutLayout.Arrange(items, context,
                XLayoutArrangeMode.Upstream);

            Assert.Single(placements);
            Assert.Equal("P-01", placements[0].RowLabel);
        }

        [Fact]
        public void RowMembers_WithoutSnapshotFallbackToDrawingPosition()
        {
            var items = new[]
            {
                Item("MA", "A1", 0, "h1"),
                Item("MA", "A2", 2000, "h2")
            };

            // 空 context（快照不可用）：退回按图上位置排。
            var placements = XLayoutLayout.Arrange(items, XLayoutArrangeContext.Empty,
                XLayoutArrangeMode.MachineReadiness);

            Assert.Equal("A1", placements[0].Item.DeviceName);
            Assert.Equal("A2", placements[1].Item.DeviceName);
        }

        private static XLayoutFrameItem MatrixItem(string machine, string circuit, string upstream,
            string handle, double width = 100, double height = 40, double x = 0,
            string key = "")
            => new XLayoutFrameItem(machine, circuit,
                new FrameRectangle(handle, x + width, 300 + height, x, 300),
                handle, upstream, key);

        [Fact]
        public void MachineByUpstream_LeavesHolesAndUsesWidestOccupiedCellAndTallestRow()
        {
            var context = Context();
            context.ReadinessRank["MA"] = 9;
            var frames = new[]
            {
                MatrixItem("MC", "C2", "P-2", "C2", 90, 20, 75),
                MatrixItem("MA", "A", "P-10", "A", 160, 35, -400),
                MatrixItem("MB", "B2", "P-10", "B2", 130, 55, -200),
                MatrixItem("MB", "B1", "P-2", "B1", 100, 100, 0),
                MatrixItem("M C", "C1", "P-2", "C1", 40, 80, -80)
            };
            var placements = XLayoutLayout.Arrange(frames, context,
                XLayoutArrangeMode.MachineByUpstream, spacing: 10);
            Assert.Equal(new[] { "A", "B1", "B2", "C1", "C2" },
                placements.Select(p => p.Item.Handle));
            Assert.Equal(new[] { 0, 1, 1, 2, 2 }, placements.Select(p => p.RowIndex));
            Assert.Equal(new[] { 1, 0, 1, 0, 0 }, placements.Select(p => p.ColumnIndex));
            Assert.Equal(new[] { "P-10", "P-2", "P-10", "P-2", "P-2" },
                placements.Select(p => p.ColumnLabel));
            // P-2 最宽一格为 40 + 10 + 90，P-10 列起点为 150。
            var plan = XLayoutMovePlan.Build(placements, 1000, 2000, 25);
            Assert.Equal(new[] { 1150d, 1000, 1150, 1000, 1050 },
                plan.Operations.Select(p => p.Target.MinX));
            Assert.Equal(new[] { 2000d, 1955, 1955, 1845, 1845 },
                plan.Operations.Select(p => p.Target.MaxY));
            Assert.All(plan.Operations, p => Assert.Equal(p.Placement.Item.Boundary.Width,
                p.Target.Width));
        }

        [Fact]
        public void MachineByUpstream_KeepsEveryDuplicateInExcelOrderAndNormalizesSlotNotes()
        {
            var context = new XLayoutArrangeContext();
            context.RowOrder[XLayoutArrangeContext.MakeKey("M", "Pump")] = 2;
            context.RowOrder[XLayoutArrangeContext.MakeKey("M", "Fan")] = 1;
            var frames = new[]
            {
                MatrixItem("M", "Pump", "Ｐ-２ 40-42（41/G）", "F2"),
                MatrixItem("M", "Pump", "p-2(8/F)", "F1"),
                MatrixItem("M", "Fan", "P-2", "F3", x: 900),
                MatrixItem("M", "Last", "P-12", "F4", x: -900)
            };
            var placements = XLayoutLayout.Arrange(frames, context,
                XLayoutArrangeMode.MachineByUpstream, spacing: 0);
            Assert.Equal(new[] { "F3", "F1", "F2", "F4" }, placements.Select(p => p.Item.Handle));
            Assert.Equal(new[] { "P-2", "P-2", "P-2", "P-12" }, placements.Select(p => p.ColumnLabel));
            Assert.Equal(new[] { 0d, 100, 200, 300 },
                placements.Select(p => p.Item.Boundary.MinX + p.TranslationX));
            Assert.All(XLayoutLayout.Arrange(frames, spacing: 0), old =>
            {
                Assert.Equal(-1, old.ColumnIndex);
                Assert.Empty(old.ColumnLabel);
            });
        }

        [Fact]
        public void MachineByUpstream_UsesResolvedKeysAndSeparatesConflictsMissingAndPending()
        {
            var context = new XLayoutArrangeContext();
            context.AddRow(new MachineRow { MachineId = "M", CircuitName = "Pump", Fr = "2N-D10-1" }, 0);
            context.AddRow(new MachineRow { MachineId = "M", CircuitName = "Pump", Fr = "2N-D2-10" }, 1);
            context.AddRow(new MachineRow { MachineId = "M", CircuitName = "Fan", Fr = "2N-D1-1" }, 2);
            var frames = new[]
            {
                MatrixItem("M", "Pump", "", "A"),
                MatrixItem("M", "Pump", "2N-D10-1", "B", key: CircuitIdentityKey.Of("M", "Pump", "2N-D10-1")),
                MatrixItem("M", "Pump", "2N-D2-10", "C", key: CircuitIdentityKey.Of("M", "Pump", "2N-D2-10")),
                MatrixItem("M", "Unknown", "", "D"),
                MatrixItem("M", "Fan", "2N-D2-2", "E")
            };
            var result = XLayoutLayout.Arrange(frames, context, XLayoutArrangeMode.MachineByUpstream);
            Assert.Equal(new[] { "E", "C", "B", "D", "A" }, result.Select(p => p.Item.Handle));
            Assert.Equal(new[] { "2N-D2-2", "2N-D2-10", "2N-D10-1",
                XLayoutLayout.UnassignedUpstreamLabel, XLayoutLayout.AmbiguousUpstreamLabel },
                result.Select(p => p.ColumnLabel));
        }

        [Fact]
        public void MachineByUpstream_EmptyInputAndUnusableGeometryAreHandledBeforeMoves()
        {
            const XLayoutArrangeMode mode = XLayoutArrangeMode.MachineByUpstream;
            Assert.Empty(XLayoutLayout.Arrange(null, null, mode));
            var invalid = new[] { MatrixItem("M", "C", "P", "BAD", width: double.NaN) };
            Assert.Throws<ArgumentException>(() => XLayoutLayout.Arrange(invalid, null, mode));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                XLayoutLayout.Arrange(null, null, mode, spacing: double.PositiveInfinity));
        }

        [Fact]
        public void ModeValues_RoundTripThroughSettingStrings()
        {
            Assert.True(XLayoutArrangeModes.TryParseValue("machine-id",
                out XLayoutArrangeMode byId));
            Assert.Equal(XLayoutArrangeMode.MachineIdOrder, byId);
            Assert.True(XLayoutArrangeModes.TryParseValue("upstream",
                out XLayoutArrangeMode upstream));
            Assert.Equal(XLayoutArrangeMode.Upstream, upstream);
            Assert.True(XLayoutArrangeModes.TryParseValue("machine-by-upstream",
                out XLayoutArrangeMode matrix));
            Assert.Equal(XLayoutArrangeMode.MachineByUpstream, matrix);
            Assert.Equal("machine-by-upstream", XLayoutArrangeModes.Value(matrix));
            Assert.Equal("XY · 机台行 × 上游列", XLayoutArrangeModes.DisplayName(matrix));
            Assert.True(XLayoutArrangeModes.TryParseValue("", out _));
            Assert.Equal(XLayoutArrangeMode.MachineReadiness,
                XLayoutArrangeModes.TryParseValue("garbage", out XLayoutArrangeMode fallback)
                    ? fallback : fallback);
            Assert.Equal("readiness", XLayoutArrangeModes.Value(default));
            Assert.False(XLayoutArrangeModes.TryParseValue("garbage", out _));
        }
    }
}
