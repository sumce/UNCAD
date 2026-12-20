using System.Linq;
using UNCAD.Core.Geometry;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class ParallelRunOwnershipIndexTests
    {
        [Fact]
        public void BothOutputsAndEveryMemberReferToOneCompleteRun()
        {
            var index = new ParallelRunOwnershipIndex();
            index.Register(new[] { "A", "B" }, true);
            index.Register(new[] { "a", "b" }, true);
            foreach (string picked in new[] { "a", "B" })
            {
                Assert.True(index.TryExpand(picked, out var members));
                Assert.Equal(new[] { "A", "B" }, members);
            }
            Assert.True(index.CoversPreviousRun(Run("B", "A", "C"), out _));
            Assert.False(index.CoversPreviousRun(Run("B"), out var missing));
            Assert.Equal("A", missing);
        }

        [Fact]
        public void ConflictingOrDamagedRecordsBlockEveryAffectedMemberOnly()
        {
            var index = new ParallelRunOwnershipIndex();
            index.Register(new[] { "A", "B" }, true);
            index.Register(new[] { "B", "C" }, true);
            index.Register(new[] { "D", "E" }, false);
            foreach (string picked in new[] { "A", "B", "C", "D", "E" })
                Assert.False(index.TryExpand(picked, out _));
            Assert.True(index.TryExpand("F", out var fresh));
            Assert.Equal(new[] { "F" }, fresh);
        }

        private static ParallelRun Run(params string[] handles)
            => new ParallelRun
            {
                Members = handles.Select(h => new ParallelRunMember { Handle = h }).ToList()
            };
    }
}
