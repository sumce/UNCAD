using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Dwg;
using UNCAD.Core.Geometry;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// XL-002/XL-011：事务前移动计划、静止图框碰撞预检、合法目标交换与绝对
    /// 目标 Z（重复排版不累加）。全部为纯逻辑回归。
    /// </summary>
    public sealed class XLayoutMovePlanTests
    {
        private static XLayoutPlacement Place(string handle, double translationX,
            double translationY, int row = 0)
        {
            var item = new XLayoutFrameItem("M1", "C1",
                new FrameRectangle(handle, 0, 0, 1000, 500), handle);
            return new XLayoutPlacement(item, translationX, translationY, row, "M1");
        }

        private static XLayoutStationaryFrame Stationary(string handle,
            double minX, double minY, double maxX, double maxY,
            bool excluded = false)
            => new XLayoutStationaryFrame(handle,
                new FrameRectangle(handle, minX, minY, maxX, maxY), excluded);

        [Fact]
        public void Build_ComputesTargetAndDisplacementFromOrigin()
        {
            XLayoutPlacement placement = Place("A", 0, -500);

            XLayoutMovePlan plan = XLayoutMovePlan.Build(new[] { placement },
                100, 200, 0);

            XLayoutMoveOperation operation = Assert.Single(plan.Operations);
            Assert.Equal(100, operation.Target.MinX);
            Assert.Equal(-300, operation.Target.MinY);
            Assert.Equal(1100, operation.Target.MaxX);
            Assert.Equal(200, operation.Target.MaxY);
            Assert.Equal(100, operation.DisplacementX);
            Assert.Equal(-300, operation.DisplacementY);
            Assert.Equal(0, operation.DisplacementZ);
            Assert.False(operation.InPlace);
            Assert.Equal(1, plan.MovingCount);
            Assert.Equal(0, plan.InPlaceCount);
        }

        [Fact]
        public void RepeatAtSameOrigin_IsInPlaceAndNeverAccumulatesZ()
        {
            // 第一次：原点 Z=1000，图框原标高 5000 → 位移 Z=-4000。
            XLayoutPlacement first = Place("A", 0, -500);
            var elevations = new Dictionary<string, double> { ["A"] = 5000d };
            XLayoutMovePlan firstPlan = XLayoutMovePlan.Build(new[] { first },
                100, 200, 1000, null, elevations);
            XLayoutMoveOperation firstOperation = Assert.Single(firstPlan.Operations);
            Assert.Equal(-4000, firstOperation.DisplacementZ);

            // 图框已落到目标位置、标高 = 1000；第二次在同一原点：布局给出
            // 相对于新源位置的平移，最终位移必须为 0（不叠加 origin.Z）。
            var movedItem = new XLayoutFrameItem("M1", "C1",
                new FrameRectangle("A", 100, -300, 1100, 200), "A");
            var second = new XLayoutPlacement(movedItem, -100, -200, 0, "M1");
            var movedElevations = new Dictionary<string, double> { ["A"] = 1000d };
            XLayoutMovePlan secondPlan = XLayoutMovePlan.Build(new[] { second },
                100, 200, 1000, null, movedElevations);
            XLayoutMoveOperation secondOperation = Assert.Single(secondPlan.Operations);

            Assert.Equal(0, secondOperation.DisplacementX);
            Assert.Equal(0, secondOperation.DisplacementY);
            Assert.Equal(0, secondOperation.DisplacementZ);
            Assert.True(secondOperation.InPlace);
            Assert.Equal(1, secondPlan.InPlaceCount);
            Assert.Equal(0, secondPlan.MovingCount);
            Assert.Equal(100, secondOperation.Target.MinX);
            Assert.Equal(-300, secondOperation.Target.MinY);
        }

        [Fact]
        public void ZOnlyChange_IsNotInPlaceAndSkips2DCollisionPrecheck()
        {
            // 目标 XY 与当前位置一致（仅 Z 变化），静止框正压在 XY 足迹上。
            XLayoutPlacement placement = Place("A", 0, 0);
            var elevations = new Dictionary<string, double> { ["A"] = 0d };

            XLayoutMovePlan plan = XLayoutMovePlan.Build(new[] { placement },
                0, 0, 1000, new[] { Stationary("S", 0, -400, 1000, 100) }, elevations);

            XLayoutMoveOperation operation = Assert.Single(plan.Operations);
            Assert.False(operation.InPlace);
            Assert.Equal(1000, operation.DisplacementZ);
            Assert.Equal(0, operation.DisplacementX);
            Assert.Equal(0, operation.DisplacementY);
            Assert.Empty(plan.Collisions);
        }

        [Fact]
        public void InPlaceFrameOverlappingStationaryFrame_DoesNotBlockRepeatRun()
        {
            XLayoutPlacement placement = Place("A", 0, 0);

            XLayoutMovePlan plan = XLayoutMovePlan.Build(new[] { placement },
                0, 0, 0, new[] { Stationary("S", 0, -400, 1000, 100) });

            XLayoutMoveOperation operation = Assert.Single(plan.Operations);
            Assert.True(operation.InPlace);
            Assert.Empty(plan.Collisions);
            Assert.False(plan.HasCollisions);
        }

        [Fact]
        public void TargetOverlappingStationaryFrame_IsReportedBeforeTransaction()
        {
            XLayoutPlacement placement = Place("A", 5000, -500);

            XLayoutMovePlan plan = XLayoutMovePlan.Build(new[] { placement },
                0, 0, 0, new[]
                {
                    Stationary("S", 5500, -400, 6500, 100),
                    Stationary("FAR", 90000, 0, 91000, 500)
                });

            XLayoutTargetCollision collision = Assert.Single(plan.Collisions);
            Assert.True(plan.HasCollisions);
            Assert.Equal("A", collision.MovingHandle);
            Assert.Equal("S", collision.StationaryHandle);
            Assert.Equal(5000, collision.Target.MinX);
            Assert.Equal(5500, collision.Stationary.MinX);
            string report = XLayoutSafetyDiagnostics.FormatCollisionReport(plan.Collisions);
            Assert.Contains("A", report, System.StringComparison.Ordinal);
            Assert.Contains("S", report, System.StringComparison.Ordinal);
            Assert.Contains("未写入任何图形", report, System.StringComparison.Ordinal);
        }

        [Fact]
        public void TargetTouchingStationaryBorder_IsNotACollision()
        {
            XLayoutPlacement placement = Place("A", 5000, -500);

            XLayoutMovePlan plan = XLayoutMovePlan.Build(new[] { placement },
                0, 0, 0, new[] { Stationary("S", 6000, 0, 7000, 500) });

            Assert.Empty(plan.Collisions);
        }

        [Fact]
        public void LegalTargetSwapBetweenMovingFrames_IsAllowedWhenNoStationaryFrameOccupiesTargets()
        {
            // A 的目标是 B 的当前位置，B 的目标是 A 的当前位置——两者都在移动集，
            // 静止集合为空（或只有别处图框），预检不得误拦截。
            XLayoutPlacement a = Place("A", 2000, 0);
            XLayoutPlacement b = Place("B", -2000, 0);

            XLayoutMovePlan plan = XLayoutMovePlan.Build(new[] { a, b }, 0, 0, 0,
                new[] { Stationary("FAR", 90000, 0, 91000, 500) });

            Assert.Empty(plan.Collisions);
            Assert.Equal(2, plan.MovingCount);
            XLayoutMoveOperation operationA = plan.Operations.Single(
                operation => operation.Handle == "A");
            Assert.Equal(2000, operationA.Target.MinX);
            Assert.Equal(3000, operationA.Target.MaxX);
        }

        [Fact]
        public void SelectedButDeselectedFrameIsStationaryForCollisionAndFlagged()
        {
            // 已选中但选择窗取消勾选的图框最终不移动：它占据的目标位置必须拦截。
            XLayoutPlacement placement = Place("A", 5000, -500);

            XLayoutMovePlan plan = XLayoutMovePlan.Build(new[] { placement },
                0, 0, 0, new[] { Stationary("B", 5500, -400, 6500, 100, excluded: true) });

            XLayoutTargetCollision collision = Assert.Single(plan.Collisions);
            Assert.True(collision.StationaryExcludedFromArrangement);
            Assert.Contains("已选中但未参与排版", collision.Detail,
                System.StringComparison.Ordinal);
        }

        [Fact]
        public void Build_EmptyPlacements_ProducesEmptyPlan()
        {
            XLayoutMovePlan plan = XLayoutMovePlan.Build(null, 0, 0, 0);
            Assert.Empty(plan.Operations);
            Assert.Empty(plan.Collisions);
            Assert.False(plan.HasCollisions);
        }
    }
}
