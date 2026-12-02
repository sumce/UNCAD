using System;
using System.IO;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// 单芯接地线（裸 1*N）在 U1U 里的口径（源码契约）：它由规划器固定映射到
    /// 8.5「设备接地独立连接」，不是“未匹配固定清单”——U1U 按现有清单/记录找
    /// 电缆型号的几路都查不到它是正常的，不得因此打“暂未匹配固定清单”的假警告。
    /// 规则本身见 FillRowDiffBuilderTests.IsGroundingCableModel_MatchesAnyBareSingleCore。
    /// </summary>
    public sealed class GroundingCableContractTests
    {
        [Fact]
        public void UpdateCableResolution_DoesNotWarnUnmatchedForAGroundingCable()
        {
            string stage = File.ReadAllText(PathOf("src", "UNCAD", "Features", "Fill",
                "FillMachinePickStage.cs"));
            int method = stage.IndexOf("internal static void ResolveUpdateCableFromExistingTable(",
                StringComparison.Ordinal);
            int earlyReturn = stage.IndexOf(
                "if (TableFillPlanner.IsGroundingCableModel(originalModel)) return;",
                method, StringComparison.Ordinal);
            int warning = stage.IndexOf("电缆型号暂未匹配固定清单：", earlyReturn,
                StringComparison.Ordinal);

            Assert.True(method >= 0);
            Assert.True(earlyReturn > method, "接地线提前返回必须在该方法内");
            Assert.True(warning > earlyReturn, "假警告必须排在接地线提前返回之后");
        }

        private static string PathOf(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            return Path.Combine(root, Path.Combine(parts));
        }
    }
}
