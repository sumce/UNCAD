using System.Linq;
using UNCAD.Core.Geometry;
using UNCAD.Core.Dwg;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class XLayoutDiagnosticTests
    {
        [Fact]
        public void LayoutDoesNotAskForADeviceBlockItCannotUse()
        {
            Assert.False(UNCAD.Core.Fill.ExistingFillIdentityResolver.TryResolve(
                new[] { "M1-POWER" }, new[] { "M1" }, new string[0], out _, out string reason));
            string text = XLayoutDiagnostics.DescribeFrameIdentityFailure(
                "FA", null, 1, 2, 49, reason);
            Assert.Contains("MACHINEID-DEVICE", text);
            Assert.Contains("排除", text);
            Assert.DoesNotContain("设备块", text);
        }

        [Fact]
        public void DescribeFrameIdentityFailureIncludesLocationAndHandle()
        {
            var boundary = new FrameRectangle("208AE", 100, 200, 500, 800);
            string message = XLayoutDiagnostics.DescribeFrameIdentityFailure(
                "208AE", boundary, 3, 12, 7, "框选内容中未读取到设备名称");

            Assert.Contains("第 3/12 个图框", message);
            Assert.Contains("句柄 208AE", message);
            Assert.Contains("中心(300,500)", message);
            Assert.Contains("范围X[100..500] Y[200..800]", message);
            Assert.Contains("包含实体 7 个", message);
            Assert.Contains("未读取到设备名称", message);
        }

        [Fact]
        public void FormatFailuresKeepsEveryDiagnosticInsteadOfTruncatingTheList()
        {
            string[] failures = Enumerable.Range(1, 25)
                .Select(index => "frame-" + index)
                .ToArray();

            string report = XLayoutDiagnostics.FormatFailures(failures);

            Assert.Contains("诊断条目：25", report);
            Assert.Contains("frame-1", report);
            Assert.Contains("frame-20", report);
            Assert.Contains("frame-21", report);
            Assert.Contains("frame-25", report);
            Assert.Equal(25, report.Split('\n').Count(line =>
                line.StartsWith("frame-")));
        }
    }
}
