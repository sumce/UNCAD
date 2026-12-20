using System.Linq;
using UNCAD.Features.Unl;
using UNCAD.Features.XAuto;
using UNCAD.Infra;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class DrawingCommandGuidanceTests
    {
        [Theory]
        [InlineData("U1F", "重定义", "旧记录", "预留标记")]
        [InlineData("U1U", "沿用记录", "有效替代项", "预留")]
        [InlineData("U1S", "仅提交 BOQ", "不修改 CAD", "补选")]
        public void RibbonAndHelpDescribeWriteScope(string command, string action,
            string effect, string reminder)
        {
            RibbonItemDefinition button = Assert.Single(RibbonCatalog.CommandItems,
                item => item.Command == command);
            CommandHelpEntry help = CommandHelpCatalog.Find(command);
            Assert.Contains(action, button.Text);
            Assert.Contains(effect, button.ToolTip);
            Assert.Contains(action, help.Name);
            Assert.Contains(reminder, help.Notes);
        }

        [Fact]
        public void DistanceDefaultDistinguishesExistingFromUnlabelledSegments()
        {
            Assert.Equal("回车保留 3000mm", QuickLineFeature.DefaultAction(true, 3000));
            Assert.Equal("回车按图长 2700mm 新建", QuickLineFeature.DefaultAction(false, 2700));
            Assert.Contains("已填写段保留", CommandHelpCatalog.Find("U1LX").Notes);
        }

        [Fact]
        public void HelpCoversUnlinkedLabelsOptionalHoseLabelsAndPlaceholders()
        {
            string align = CommandHelpCatalog.Find("U1UL").Notes;
            Assert.Contains("无关联旧标也会归位", align);
            Assert.Contains("不补写关联", align);
            string hose = CommandHelpCatalog.Find("U1B").Notes;
            Assert.Contains("跳过标注，保留软管", hose);
            Assert.Contains("1500 mm", hose);
            Assert.Contains("Ruanguan", hose);
            Assert.Contains("2000 mm 占位值", CommandHelpCatalog.Find("U1C").Function);
        }

        [Fact]
        public void HelpDistinguishesPreservedHiddenChecksFromExplicitScopeChanges()
        {
            Assert.Contains("勾选状态跨搜索保留", CommandHelpCatalog.Find("XLAYOUT").Notes);
            Assert.Contains("取消筛选外的勾选", CommandHelpCatalog.Find("U1PDF").Notes);
            Assert.Contains("完整机台固定勾选", CommandHelpCatalog.Find("U1DWG").Notes);
            Assert.Contains("保存来源并刷新", CommandHelpCatalog.Find("U1SET").Notes);
            Assert.Contains("清空旧清单", CommandHelpCatalog.Find("U1U").Notes);
        }

        [Fact]
        public void Xauto_ExpandsAllKnownDiagnosticsWithoutChangingThePlan()
        {
            string[] report = { "旧标注 4B1", "跳过线段 AC", "交叉 D×E", "交叉 F×G" };
            Assert.Equal(report.Take(3), XAutoFeature.PreflightDetails(report, false));
            Assert.Equal(report, XAutoFeature.PreflightDetails(report, true));
            Assert.Empty(XAutoFeature.PreflightDetails(new string[0], false));
            Assert.Contains("查看全部", CommandHelpCatalog.Find("Xauto").Notes);
        }
    }
}
