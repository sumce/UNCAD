using System.Linq;
using UNCAD.Core.Dwg;
using UNCAD.Core.Geometry;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// XL-001/XL-003：全空间归属索引纯逻辑——未选图框绝不进入移动集，
    /// 重叠/相邻/跨框/长文本/块/标注逐一判定，跨框与歧义产出句柄/类型诊断。
    /// </summary>
    public sealed class XLayoutOwnershipResolverTests
    {
        private static XLayoutOwnershipFrame Frame(string handle, double minX,
            double minY, double maxX, double maxY, bool selected)
            => new XLayoutOwnershipFrame(handle, new FrameRectangle(handle,
                minX, minY, maxX, maxY), selected);

        private static XLayoutOwnershipEntity Text(string handle, double anchorX,
            double anchorY, double minX, double minY, double maxX, double maxY)
            => new XLayoutOwnershipEntity
            {
                Handle = handle,
                EntityType = "TEXT",
                HasAnchor = true,
                AnchorX = anchorX,
                AnchorY = anchorY,
                AnchorIsAuthoritative = true,
                HasBounds = true,
                MinX = minX,
                MinY = minY,
                MaxX = maxX,
                MaxY = maxY
            };

        private static XLayoutOwnershipEntity Geometry(string handle, string type,
            double minX, double minY, double maxX, double maxY,
            bool anchorAuthoritative = false, double? anchorX = null,
            double? anchorY = null)
            => new XLayoutOwnershipEntity
            {
                Handle = handle,
                EntityType = type,
                HasAnchor = true,
                AnchorX = anchorX ?? (minX + maxX) / 2d,
                AnchorY = anchorY ?? (minY + maxY) / 2d,
                AnchorIsAuthoritative = anchorAuthoritative,
                HasBounds = true,
                MinX = minX,
                MinY = minY,
                MaxX = maxX,
                MaxY = maxY
            };

        [Fact]
        public void UnselectedFrameIsNeverMovable_EntityInsideItStays()
        {
            XLayoutOwnershipFrame[] frames =
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 2000, 0, 3000, 1000, false)
            };

            XLayoutOwnershipDecision decision = XLayoutOwnershipResolver.Resolve(
                frames, Text("E1", 2500, 500, 2400, 450, 2600, 550));

            Assert.Equal(XLayoutOwnershipOutcome.Stationary, decision.Outcome);
            Assert.Equal("B", decision.OwnerHandle);
            Assert.False(decision.IsMovable);
            Assert.False(decision.IsDiagnostic);
        }

        [Fact]
        public void OverlapWithUnselectedFrame_AnchorInBothIsReportedAndNotMoved()
        {
            // 场景：A/B 重叠，只选 A，B 的锚点落在 A 内。B 不是图元，但其
            // 重叠区里的实体归属不确定，绝不能跟着 A 移走。
            XLayoutOwnershipFrame[] frames =
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 500, 0, 1500, 1000, false)
            };

            XLayoutOwnershipDecision decision = XLayoutOwnershipResolver.Resolve(
                frames, Text("E1", 700, 500, 650, 450, 750, 550));

            Assert.Equal(XLayoutOwnershipOutcome.Ambiguous, decision.Outcome);
            Assert.False(decision.IsMovable);
            Assert.True(decision.IsDiagnostic);
            Assert.Equal(new[] { "A", "B" }, decision.FrameHandles.ToArray());
        }

        [Fact]
        public void SingleSelection_EntityInsideSelectedFrameMovesWithIt()
        {
            XLayoutOwnershipFrame[] frames =
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 2000, 0, 3000, 1000, false)
            };

            XLayoutOwnershipDecision decision = XLayoutOwnershipResolver.Resolve(
                frames, Text("E1", 500, 500, 450, 450, 550, 550));

            Assert.Equal(XLayoutOwnershipOutcome.Movable, decision.Outcome);
            Assert.Equal("A", decision.OwnerHandle);
        }

        [Fact]
        public void SelectAllVersusSingle_SecondFrameContentFollowsSelection()
        {
            XLayoutOwnershipEntity entity = Text("E2", 2500, 500, 2400, 450, 2600, 550);

            XLayoutOwnershipDecision single = XLayoutOwnershipResolver.Resolve(new[]
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 2000, 0, 3000, 1000, false)
            }, entity);
            XLayoutOwnershipDecision all = XLayoutOwnershipResolver.Resolve(new[]
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 2000, 0, 3000, 1000, true)
            }, entity);

            Assert.Equal(XLayoutOwnershipOutcome.Stationary, single.Outcome);
            Assert.Equal(XLayoutOwnershipOutcome.Movable, all.Outcome);
            Assert.Equal("B", all.OwnerHandle);
        }

        [Fact]
        public void AdjacentFrames_TouchingSharedBorderIsNotCrossFrame()
        {
            XLayoutOwnershipFrame[] frames =
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 1000, 0, 2000, 1000, false)
            };

            // 线在 A 内，右端正好落在共享边界上：与 B 只有 0 面积接触。
            XLayoutOwnershipDecision decision = XLayoutOwnershipResolver.Resolve(
                frames, Geometry("L1", "LINE", 100, 500, 1000, 500));

            Assert.Equal(XLayoutOwnershipOutcome.Movable, decision.Outcome);
            Assert.Equal("A", decision.OwnerHandle);
        }

        [Fact]
        public void LineSpanningSelectedAndStationaryFrames_IsCrossFrameAndReported()
        {
            XLayoutOwnershipFrame[] frames =
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 2000, 0, 3000, 1000, false)
            };
            XLayoutOwnershipEntity entity = Geometry("L9", "LINE", 500, 500, 2500, 500);

            XLayoutOwnershipDecision decision = XLayoutOwnershipResolver.Resolve(frames, entity);

            Assert.Equal(XLayoutOwnershipOutcome.CrossFrame, decision.Outcome);
            Assert.False(decision.IsMovable);
            Assert.True(decision.IsDiagnostic);
            Assert.Equal(new[] { "A", "B" }, decision.FrameHandles.ToArray());
            string message = XLayoutOwnershipDiagnostics.Describe(entity, decision);
            Assert.Contains("L9", message, System.StringComparison.Ordinal);
            Assert.Contains("LINE", message, System.StringComparison.Ordinal);
            Assert.Contains("未随框移动", message, System.StringComparison.Ordinal);
            Assert.Contains("图框 A、B", message, System.StringComparison.Ordinal);
        }

        [Fact]
        public void LineSpanningTwoSelectedFrames_IsCrossFrameNotMoved()
        {
            XLayoutOwnershipFrame[] frames =
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 2000, 0, 3000, 1000, true)
            };

            XLayoutOwnershipDecision decision = XLayoutOwnershipResolver.Resolve(
                frames, Geometry("L9", "LINE", 500, 500, 2500, 500));

            Assert.Equal(XLayoutOwnershipOutcome.CrossFrame, decision.Outcome);
            Assert.False(decision.IsMovable);
        }

        [Fact]
        public void LongTextAnchoredInSelectedFrame_MayCrossNeighbourAndStillMoves()
        {
            // 长文本不是跨框连接：锚点在 A 内就随 A 走，即使外包框伸进 B。
            XLayoutOwnershipFrame[] frames =
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 2000, 0, 3000, 1000, false)
            };

            XLayoutOwnershipDecision decision = XLayoutOwnershipResolver.Resolve(
                frames, Text("T9", 900, 500, 900, 450, 2600, 550));

            Assert.Equal(XLayoutOwnershipOutcome.Movable, decision.Outcome);
            Assert.Equal("A", decision.OwnerHandle);
        }

        [Fact]
        public void DimensionSpanningFrames_IsCrossFrameEvenWhenTextAnchorIsInSelectedFrame()
        {
            // 标注/引线按外包框判定：跨框标注随单框移动会拉伸断开，必须报告。
            XLayoutOwnershipFrame[] frames =
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 2000, 0, 3000, 1000, false)
            };
            XLayoutOwnershipEntity dimension = Geometry("D1", "DIMENSION",
                100, 400, 2500, 600, anchorAuthoritative: false,
                anchorX: 600, anchorY: 500);

            XLayoutOwnershipDecision decision = XLayoutOwnershipResolver.Resolve(
                frames, dimension);

            Assert.Equal(XLayoutOwnershipOutcome.CrossFrame, decision.Outcome);
            Assert.False(decision.IsMovable);
        }

        [Fact]
        public void BlockInsertedInSelectedFrame_WithGeometryOverNeighbour_MovesWithInsertFrame()
        {
            XLayoutOwnershipFrame[] frames =
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 2000, 0, 3000, 1000, false)
            };
            XLayoutOwnershipEntity block = Geometry("B1", "INSERT",
                400, 400, 2500, 700, anchorAuthoritative: true,
                anchorX: 500, anchorY: 500);

            XLayoutOwnershipDecision decision = XLayoutOwnershipResolver.Resolve(frames, block);

            Assert.Equal(XLayoutOwnershipOutcome.Movable, decision.Outcome);
            Assert.Equal("A", decision.OwnerHandle);
        }

        [Fact]
        public void EntityInGapBetweenFrames_IsUnassignedAndNotReported()
        {
            XLayoutOwnershipFrame[] frames =
            {
                Frame("A", 0, 0, 1000, 1000, true)
            };

            XLayoutOwnershipDecision decision = XLayoutOwnershipResolver.Resolve(
                frames, Geometry("L1", "LINE", 2000, 2000, 3000, 3000));

            Assert.Equal(XLayoutOwnershipOutcome.Unassigned, decision.Outcome);
            Assert.False(decision.IsDiagnostic);
        }

        [Fact]
        public void TwoSelectedFramesOverlapping_AnchorInOverlapIsAmbiguous()
        {
            XLayoutOwnershipFrame[] frames =
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 500, 0, 1500, 1000, true)
            };

            XLayoutOwnershipDecision decision = XLayoutOwnershipResolver.Resolve(
                frames, Text("E1", 700, 500, 650, 450, 750, 550));

            Assert.Equal(XLayoutOwnershipOutcome.Ambiguous, decision.Outcome);
            Assert.False(decision.IsMovable);
            Assert.True(decision.IsDiagnostic);
        }

        [Fact]
        public void AnchorInsideOneFrameOnAnotherBorder_IsAmbiguousBeforeAndAfterUnchecking()
        {
            // B 可能未初选，也可能初选后取消勾选。归属在勾选窗之前算，两条路径必须一致。
            var anchor = Text("E1", 500, 500, 500, 450, 550, 550);
            foreach (bool initiallySelected in new[] { true, false })
            {
                var frames = new[]
                {
                    Frame("A", 0, 0, 1000, 1000, true),
                    Frame("B", 500, 0, 1500, 1000, initiallySelected)
                };
                var decision = XLayoutOwnershipResolver.Resolve(frames, anchor);
                Assert.Equal(XLayoutOwnershipOutcome.Ambiguous, decision.Outcome);
                Assert.False(decision.IsMovable);
                Assert.Equal(new[] { "A", "B" }, decision.FrameHandles.ToArray());

                // 文字外包框仍可跨过 B 的边，锚点明确只在 A 中时仍随 A 移动。
                var unique = XLayoutOwnershipResolver.Resolve(frames,
                    Text("E2", 499, 500, 499, 450, 550, 550));
                Assert.Equal(XLayoutOwnershipOutcome.Movable, unique.Outcome);
                Assert.Equal("A", unique.OwnerHandle);
            }
        }

        [Fact]
        public void PointExactlyOnSharedBorder_IsAmbiguousForBothSelectedFrames()
        {
            XLayoutOwnershipFrame[] frames =
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 1000, 0, 2000, 1000, true)
            };

            XLayoutOwnershipDecision decision = XLayoutOwnershipResolver.Resolve(
                frames, Text("T1", 1000, 500, 950, 450, 1050, 550));

            Assert.Equal(XLayoutOwnershipOutcome.Ambiguous, decision.Outcome);
            Assert.False(decision.IsMovable);
        }

        [Fact]
        public void EntityCrossingOnlyUnselectedFrames_IsQuietStationary()
        {
            XLayoutOwnershipFrame[] frames =
            {
                Frame("A", 0, 0, 1000, 1000, true),
                Frame("B", 2000, 0, 3000, 1000, false),
                Frame("C", 2500, 0, 3500, 1000, false)
            };

            XLayoutOwnershipDecision decision = XLayoutOwnershipResolver.Resolve(
                frames, Geometry("L1", "LINE", 2200, 500, 3200, 500));

            Assert.Equal(XLayoutOwnershipOutcome.Stationary, decision.Outcome);
            Assert.False(decision.IsDiagnostic);
        }
    }
}
