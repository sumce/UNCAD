using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Dwg;
using UNCAD.Features.XLayout;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// XL-004：只对本次位置的候选标签按“行句柄集合”复用/清理。
    /// 同签名复用旧标签（原位改状态/改文字/改颜色不会新建）；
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
        public void RowAndColumnWithSameOwnerAreSeparate_AndHistoryRequiresAnOrigin()
        {
            Assert.True(XLayoutManagedEntity.IsKnownKind("column_label"));
            var column = XLayoutRowLabel.EncodeValues(XLayoutManagedEntity.ColumnLabelKind,
                new[] { " B ", "A", "a" });
            Assert.Equal(new[] { "COLUMN_LABEL", "A;B" }, column);
            Assert.True(XLayoutRowLabel.TryParseValues(column, true, false,
                out var handles, out bool historical));
            Assert.Equal(new[] { "A", "B" }, handles);
            Assert.False(historical);
            Assert.False(XLayoutRowLabel.TryParseValues(column, false, true, out _, out _));

            var row = new[] { "ROW_LABEL", "A;B" };
            Assert.True(XLayoutRowLabel.TryParseValues(row, false, false, out handles, out historical));
            Assert.Equal(new[] { "A", "B" }, handles);
            Assert.False(historical);
            Assert.False(XLayoutRowLabel.TryParseValues(row, true, false, out _, out _));
            var history = new[] { "ROW_LABEL_HISTORY", "A;B" };
            Assert.True(XLayoutRowLabel.TryParseValues(history, false, true, out _, out historical));
            Assert.True(historical);
            Assert.False(XLayoutRowLabel.TryParseValues(history, false, false, out _, out _));
            Assert.False(XLayoutRowLabel.TryParseValues(history, true, true, out _, out _));
            Assert.False(XLayoutRowLabel.TryParseValues(new[] { "DUPLICATE_CIRCUIT", "A" },
                true, false, out _, out _));
        }

        [Theory]
        [InlineData("ROW_LABEL", false, false)]
        [InlineData("ROW_LABEL_HISTORY", false, true)]
        [InlineData("COLUMN_LABEL", true, false)]
        public void LargeOwnerSetsRoundTripWithoutSplittingHandlesOrAcceptingLostChunks(
            string kind, bool column, bool history)
        {
            var owners = Enumerable.Range(0x10000, 464).Select(i => i.ToString("X")).ToArray();
            var values = XLayoutRowLabel.EncodeValues(kind, owners.Reverse());
            Assert.True(values.Count > 3);
            Assert.All(values, part => Assert.InRange(part.Length, 1, 240));
            Assert.Equal(owners, values.Skip(2).SelectMany(part => part.Split(';')).ToArray());
            Assert.True(XLayoutRowLabel.TryParseValues(values, column, history,
                out var restored, out bool historical));
            Assert.Equal(owners, restored);
            Assert.Equal(history, historical);
            Assert.False(XLayoutRowLabel.TryParseValues(values.Take(values.Count - 1).ToArray(),
                column, history, out var truncated, out _));
            Assert.Empty(truncated);
            Assert.False(XLayoutRowLabel.TryParseValues(values, !column, history, out _, out _));
        }

        [Fact]
        public void ExactChunkLimitAndLegacyLongSingleValueRemainReadable()
        {
            var owners = Enumerable.Range(0x10000, 39).Select(i => i.ToString("X"))
                .Concat(new[] { "100000" }).ToArray();
            var values = XLayoutRowLabel.EncodeValues("ROW_LABEL", owners);
            Assert.Equal(240, values[1].Length);
            var more = XLayoutRowLabel.EncodeValues("ROW_LABEL", owners.Concat(new[] { "FF" }));
            Assert.Equal(240, more[2].Length);
            Assert.Equal("FF", more[3]);
            var old = Enumerable.Range(0x1000000, 32).Select(i => i.ToString("X")).ToArray();
            var legacy = new[] { "ROW_LABEL", string.Join(";", old) };
            Assert.Equal(255, legacy[1].Length);
            Assert.True(XLayoutRowLabel.TryParseValues(legacy, false, false, out var handles, out _));
            Assert.Equal(old, handles);
            Assert.Empty(XLayoutRowLabel.EncodeValues("COLUMN_LABEL", Array.Empty<string>()));
            Assert.False(XLayoutRowLabel.TryParseValues(new[] { "ROW_LABEL", "A", "COLUMN_LABEL", "B" },
                false, false, out _, out _));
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
