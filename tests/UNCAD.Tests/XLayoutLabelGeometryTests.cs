using UNCAD.Core.Dwg;
using UNCAD.Core.Geometry;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// XL-012：行首标签净距（真实文字外包框 + 可配置净距）、黄框外扩按间距钳制。
    /// 既有短标签位置必须保持：只有“文字宽度 + 净距”超过标签离框距离时才左移。
    /// </summary>
    public sealed class XLayoutLabelGeometryTests
    {
        [Theory]
        [InlineData(5000, 600, 0, true)]
        [InlineData(0, -500, 0, true)]
        [InlineData(0, 600, 300, false)]
        public void OnlyMovingTheRowInPlanLeavesItsOldLabel(
            double x, double y, double z, bool keepOld)
        {
            var item = new XLayoutFrameItem("M1", "C1",
                new FrameRectangle("A", 0, 0, 1000, 600), "A");
            var placement = new XLayoutPlacement(item, 0, -600, 0, "M1");
            var plan = XLayoutMovePlan.Build(new[] { placement }, x, y, z);

            var former = XLayoutLabelGeometry.FormerRowOrigin(plan.Operations, x, null);
            Assert.Equal(keepOld, former.HasValue);
            if (keepOld)
            {
                Assert.Equal((0d, 600d), former.Value);
                Assert.Null(XLayoutLabelGeometry.FormerRowOrigin(
                    plan.Operations, x, (x, y)));
            }
        }

        [Fact]
        public void ChangingFirstFrameAtTheSameRowOriginDoesNotLeaveAnotherLabel()
        {
            var a = new XLayoutFrameItem("M1", "C1",
                new FrameRectangle("A", 0, 0, 1000, 600), "A");
            var b = new XLayoutFrameItem("M1", "C2",
                new FrameRectangle("B", 1200, 200, 2200, 600), "B");
            var plan = XLayoutMovePlan.Build(new[]
            {
                new XLayoutPlacement(b, -1200, -600, 0, "M1"),
                new XLayoutPlacement(a, 1200, -600, 0, "M1")
            }, 0, 600, 0);

            Assert.Null(XLayoutLabelGeometry.FormerRowOrigin(plan.Operations, 0, null));
        }

        [Fact]
        public void SwappedRow_AvoidsPreviousLabelsAndKeepsFrameClearance()
        {
            var occupied = new[] { (200d, 300d), (80d, 180d) };
            Assert.Equal(320d, XLayoutLabelGeometry.AvoidOverlap(200, 100, 20, 420, occupied));
            Assert.Equal(-40d, XLayoutLabelGeometry.AvoidOverlap(200, 100, 20, 400, occupied));
            Assert.Equal(-50d, XLayoutLabelGeometry.AvoidOverlap(-50, 100, 20, 400, occupied));
        }

        [Fact]
        public void ShortLabel_KeepsLegacyAnchorPosition()
        {
            // 旧位置 = frameMinX - LabelLeftDistance = 300000 - 300000 = 0。
            double anchor = XLayoutLabelGeometry.ResolveAnchorX(
                300000, labelWidth: 100000, labelLeftDistance: 300000, clearanceGap: 5000);

            Assert.Equal(0, anchor);
        }

        [Fact]
        public void Label_AtExactLegacyLimitWithGap_FitsWithoutMoving()
        {
            // 宽度 295000 + 净距 5000 = 300000 = 旧左距：右边缘正好离框 5000。
            double anchor = XLayoutLabelGeometry.ResolveAnchorX(
                300000, 295000, 300000, 5000);

            Assert.Equal(0, anchor);
        }

        [Fact]
        public void LongLabel_ShiftsLeftSoRightEdgeKeepsClearanceGap()
        {
            double anchor = XLayoutLabelGeometry.ResolveAnchorX(
                300000, labelWidth: 320000, labelLeftDistance: 300000, clearanceGap: 5000);

            Assert.Equal(-25000, anchor);
            Assert.Equal(295000, anchor + 320000);   // 300000 - 5000
        }

        [Fact]
        public void ZeroGap_LetsTextEdgeReachFrameBorder()
        {
            double anchor = XLayoutLabelGeometry.ResolveAnchorX(
                300000, 300000, 300000, 0);

            Assert.Equal(0, anchor);
            Assert.Equal(300000, anchor + 300000);
        }

        [Fact]
        public void RepeatedResolution_IsStable()
        {
            double first = XLayoutLabelGeometry.ResolveAnchorX(12345, 9876, 5432, 500);
            for (int index = 0; index < 10; index++)
                Assert.Equal(first, XLayoutLabelGeometry.ResolveAnchorX(12345, 9876, 5432, 500));
        }

        [Fact]
        public void MarkerInset_KeepsLegacyValueWhenSpacingIsWide()
        {
            // 旧规则 max(1000, min(w,h)*0.01)：200000*0.01 = 2000。
            Assert.Equal(2000, XLayoutLabelGeometry.ResolveMarkerInset(300000, 200000, 10000));
        }

        [Fact]
        public void MarkerInset_IsClampedToSpacingShareSoNeighboursDoNotOverlap()
        {
            // 帧 1000000×500000 旧外扩 5000；间距 2000 时最多 2000*0.45 = 900。
            Assert.Equal(900, XLayoutLabelGeometry.ResolveMarkerInset(1000000, 500000, 2000));
            // 间距 0 时不外扩（黄框贴图框边）。
            Assert.Equal(0, XLayoutLabelGeometry.ResolveMarkerInset(300000, 200000, 0));
        }

        [Fact]
        public void RowGap_UsesMarkerInsetWhenWhitespaceIsSmaller()
        {
            Assert.Equal(2000, XLayoutLabelGeometry.ResolveRowGap(0, 2000, true));
            Assert.Equal(5000, XLayoutLabelGeometry.ResolveRowGap(5000, 2000, true));
            Assert.Equal(0, XLayoutLabelGeometry.ResolveRowGap(0, 2000, false));
        }

        [Fact]
        public void LabelTextHeight_ClampsToFirstFrameHeightToAvoidRowOverlap()
        {
            Assert.Equal(100, XLayoutLabelGeometry.ResolveLabelTextHeight(100, 600));
            Assert.Equal(600, XLayoutLabelGeometry.ResolveLabelTextHeight(5000, 600));
            // 首框高度未知时保持配置值；非法配置值为 0。
            Assert.Equal(5000, XLayoutLabelGeometry.ResolveLabelTextHeight(5000, 0));
            Assert.Equal(5000, XLayoutLabelGeometry.ResolveLabelTextHeight(5000, double.NaN));
            Assert.Equal(0, XLayoutLabelGeometry.ResolveLabelTextHeight(double.NaN, 600));
        }

        [Fact]
        public void EstimatedTextWidth_TreatsCjkAsWiderThanAscii()
        {
            double ascii = XLayoutLabelGeometry.EstimateTextWidth("M1", 1000);
            double chinese = XLayoutLabelGeometry.EstimateTextWidth("机台", 1000);

            Assert.Equal(1240, ascii);
            Assert.Equal(2000, chinese);
            Assert.Equal(0, XLayoutLabelGeometry.EstimateTextWidth("", 1000));
            Assert.Equal(0, XLayoutLabelGeometry.EstimateTextWidth("M1", 0));
        }
    }
}
