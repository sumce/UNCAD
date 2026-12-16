using UNCAD.Core.Fill;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class FillReviewSessionStateTests
    {
        [Fact]
        public void ValidSession_QueuesAndFinishesOnlyOnce()
        {
            var state = new FillReviewSessionState();
            Assert.True(state.TryQueue());
            Assert.False(state.TryQueue());
            Assert.True(state.TryFinish());
            Assert.False(state.TryFinish());
            Assert.False(state.TryQueue());
        }

        [Fact]
        public void StaleSession_CannotQueue()
        {
            var state = new FillReviewSessionState();
            state.Invalidate();
            Assert.True(state.IsInvalid);
            Assert.False(state.TryQueue());
            Assert.True(state.TryFinish());
        }

        [Fact]
        public void QueuedSession_CanBecomeStaleBeforeCallback()
        {
            var state = new FillReviewSessionState();
            Assert.True(state.TryQueue());
            state.Invalidate();
            Assert.True(state.IsInvalid);
            Assert.False(state.TryQueue());
        }

        [Fact]
        public void CancelledSession_CannotQueue()
        {
            var state = new FillReviewSessionState();
            Assert.True(state.TryFinish());
            Assert.False(state.TryQueue());
        }
    }
}
