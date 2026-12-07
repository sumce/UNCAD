using UNCAD.Core.QuickLine;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// 3.8.0.16 回归锁（现场“Xauto 之后横着的毫米标识别不到（设备预留）”：
    /// Xauto 开洞换线只改挂本来就指向被替换线的 U1LX 关联；无关联/垃圾关联
    /// 的几何配对文字（含横排设备预留标）不得被补写关联，否则下一次 U1F/U1U
    /// 的 D-043 排除口会把预留标判成在役 U1L 标注而拒绝吸收）。
    /// </summary>
    public sealed class HopLabelRelinkPolicyTests
    {
        [Fact]
        public void AssociationToTheReplacedLine_IsRelinked()
        {
            Assert.True(HopLabelRelinkPolicy.ShouldRelink("A7CF2", "A7CF2"));
            // 句柄大小写/首尾空白不影响（CAD 句柄是十六进制文本）。
            Assert.True(HopLabelRelinkPolicy.ShouldRelink(" a7cf2 ", "A7CF2"));
        }

        [Fact]
        public void GarbageAssociation_IsNeverPromoted()
        {
            // 3.3.3.1 现场形态：ObjectId.Null 存出来的字面量 "0"，线已删除的
            // 悬空句柄也解析不出活线——都不该被补写成本段的新关联。
            Assert.False(HopLabelRelinkPolicy.ShouldRelink("0", "A7CF2"));
            Assert.False(HopLabelRelinkPolicy.ShouldRelink("00", "A7CF2"));
            Assert.False(HopLabelRelinkPolicy.ShouldRelink(null, "A7CF2"));
            Assert.False(HopLabelRelinkPolicy.ShouldRelink("", "A7CF2"));
            Assert.False(HopLabelRelinkPolicy.ShouldRelink("   ", "A7CF2"));
        }

        [Fact]
        public void AssociationToAnotherEntity_IsNotRetargeted()
        {
            Assert.False(HopLabelRelinkPolicy.ShouldRelink("A7CF2", "B1C3D"));
            Assert.False(HopLabelRelinkPolicy.ShouldRelink("A7CF2", null));
            Assert.False(HopLabelRelinkPolicy.ShouldRelink("A7CF2", ""));
        }
    }
}
