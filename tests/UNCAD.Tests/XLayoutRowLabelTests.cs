using System.Collections.Generic;
using UNCAD.Features.XLayout;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// XL-004：托管行首标签按“行句柄集合”复用/清理的纯匹配逻辑。
    /// 同签名复用旧标签（移动原点/改状态/改文字/改颜色不会新建）；
    /// 行组成变化（换模式/排除原件副本/局部排版）让旧签名全部进清理列表；
    /// 同一行若遗留多个托管标签只留一个，其余清理。
    /// </summary>
    public sealed class XLayoutRowLabelTests
    {
        private static List<KeyValuePair<string, string>> Existing(
            params (string signature, string label)[] items)
        {
            var result = new List<KeyValuePair<string, string>>();
            foreach ((string signature, string label) in items)
                result.Add(new KeyValuePair<string, string>(signature, label));
            return result;
        }

        [Fact]
        public void SameRowSignature_ReusesExistingLabel()
        {
            XLayoutRowLabel.MatchExisting(new[] { "A;B" }, Existing(("A;B", "L1")),
                out Dictionary<int, string> reused, out List<string> stale);

            Assert.Equal("L1", reused[0]);
            Assert.Empty(stale);
        }

        [Fact]
        public void ChangedRowComposition_ReusesMatchingRowAndCleansOldLabel()
        {
            // 旧行 A+B 被拆成只有 A 参与：旧的 A+B 标签清理，A 的新标签复用同签名旧标签。
            XLayoutRowLabel.MatchExisting(new[] { "A" },
                Existing(("A;B", "old-AB"), ("A", "old-A")),
                out Dictionary<int, string> reused, out List<string> stale);

            Assert.Equal("old-A", reused[0]);
            Assert.Equal(new[] { "old-AB" }, stale);
        }

        [Fact]
        public void DuplicateManagedLabelsForSameRow_KeepOneAndCleanTheRest()
        {
            XLayoutRowLabel.MatchExisting(new[] { "A" },
                Existing(("A", "first"), ("A", "second")),
                out Dictionary<int, string> reused, out List<string> stale);

            Assert.Equal("first", reused[0]);
            Assert.Equal(new[] { "second" }, stale);
        }

        [Fact]
        public void ModeChangeRowSplit_CleansSingleOldRowAndCreatesNewRows()
        {
            // 换模式：旧的合并行 A+B 变成 A、B 两行；旧标签清理，两行都新建。
            XLayoutRowLabel.MatchExisting(new[] { "A", "B" },
                Existing(("A;B", "merged")),
                out Dictionary<int, string> reused, out List<string> stale);

            Assert.Empty(reused);
            Assert.Equal(new[] { "merged" }, stale);
        }

        [Fact]
        public void RowWithoutExistingLabel_IsCreated()
        {
            XLayoutRowLabel.MatchExisting(new[] { "A" }, Existing(),
                out Dictionary<int, string> reused, out List<string> stale);

            Assert.Empty(reused);
            Assert.Empty(stale);
        }

        [Fact]
        public void Signature_IsCanonicalAcrossOrderCaseAndWhitespace()
        {
            string left = XLayoutRowLabel.Signature(new[] { "b", " A ", "A" });
            string right = XLayoutRowLabel.Signature(new[] { "a", "B" });

            Assert.Equal("A;b", left);
            Assert.Equal(left, right, ignoreCase: true);
        }
    }
}
