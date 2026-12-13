using System;
using System.IO;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>保留 U1F/U1U 七阶段编排契约；源文件长度由非阻断性健康报告提示。</summary>
    public sealed class FillFeatureStageContractTests
    {
        [Fact]
        public void FillFeature_PreservesDocumentedSevenStages()
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            string source = File.ReadAllText(Path.Combine(root, "src", "UNCAD",
                "Features", "Fill", "FillFeature.cs"));
            for (int stage = 1; stage <= 7; stage++)
                Assert.Contains("阶段" + stage + "：", source);
        }
    }
}
