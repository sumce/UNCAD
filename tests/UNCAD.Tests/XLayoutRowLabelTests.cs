using System;
using System.Collections.Generic;
using UNCAD.Features.XLayout;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// XL-004：托管行首标签按“行句柄集合”复用/清理的纯匹配逻辑。
    /// 同签名复用旧标签（移动原点/改状态/改文字/改颜色不会新建）；
    /// 行组成变化时仅清理全部参与的标签，局部参与的标签保留未参与框的归属；
    /// 同一行若遗留多个托管标签只留一个，其余清理。
    /// </summary>
    public sealed class XLayoutRowLabelTests
    {
        private static HashSet<string> Participants(params string[] handles)
            => new HashSet<string>(handles, StringComparer.OrdinalIgnoreCase);

        private static IEnumerable<(string[] Handles, string Label)> Existing(
            params (string signature, string label)[] items)
        {
            foreach ((string signature, string label) in items)
                yield return (signature.Split(';'), label);
        }

        [Fact]
        public void SameRowSignature_ReusesExistingLabel()
        {
            XLayoutRowLabel.MatchExisting(new[] { "A;B" }, Participants("A", "B"),
                Existing(("A;B", "L1")), out var reused, out var stale, out var retained);

            Assert.Equal("L1", reused[0]);
            Assert.Empty(stale);
            Assert.Empty(retained);
        }

        [Fact]
        public void PartialSelection_LeavesSharedLabelWithB_AndReusesAIndependently()
        {
            XLayoutRowLabel.MatchExisting(new[] { "A" }, Participants("A"),
                Existing(("a;B", "old-AB"), ("A", "old-A"), ("C", "outside")),
                out var reused, out var stale, out var retained);

            Assert.Equal("old-A", reused[0]);
            Assert.Empty(stale);
            var shared = Assert.Single(retained);
            Assert.Equal("old-AB", shared.Label);
            Assert.Equal(new[] { "B" }, shared.RemainingHandles);

            XLayoutRowLabel.MatchExisting(new[] { "B" }, Participants("B"),
                Existing((XLayoutRowLabel.Signature(shared.RemainingHandles), shared.Label),
                    ("A", "old-A")), out reused, out stale, out retained);
            Assert.Equal("old-AB", reused[0]);
            Assert.Empty(stale);
            Assert.Empty(retained);
        }

        [Fact]
        public void PartialSelection_RemovesAllParticipatingOwnersAcrossRows()
        {
            XLayoutRowLabel.MatchExisting(new[] { "A", "C" }, Participants("A", "C"),
                Existing(("A;B;C;D", "shared")), out var reused, out var stale,
                out var retained);

            Assert.Empty(reused);
            Assert.Empty(stale);
            Assert.Equal(new[] { "B", "D" }, Assert.Single(retained).RemainingHandles);
        }

        [Fact]
        public void DuplicateManagedLabelsForSameRow_KeepOneAndCleanTheRest()
        {
            XLayoutRowLabel.MatchExisting(new[] { "A" }, Participants("A"),
                Existing(("A", "first"), ("A", "second")),
                out var reused, out var stale, out _);

            Assert.Equal("first", reused[0]);
            Assert.Equal(new[] { "second" }, stale);
        }

        [Fact]
        public void ModeChangeRowSplit_CleansSingleOldRowAndCreatesNewRows()
        {
            // 换模式：旧的合并行 A+B 变成 A、B 两行；旧标签清理，两行都新建。
            XLayoutRowLabel.MatchExisting(new[] { "A", "B" }, Participants("A", "B"),
                Existing(("A;B", "merged")),
                out var reused, out var stale, out _);

            Assert.Empty(reused);
            Assert.Equal(new[] { "merged" }, stale);
        }

        [Fact]
        public void RowWithoutExistingLabel_IsCreated()
        {
            XLayoutRowLabel.MatchExisting(new[] { "A" }, Participants("A"), Existing(),
                out var reused, out var stale, out _);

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
