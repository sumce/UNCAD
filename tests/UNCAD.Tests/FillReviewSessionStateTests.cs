using UNCAD.Core.Fill;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class FillReviewSessionStateTests
    {
        [Fact]
        public void TemporaryBlocksCanClear_ChangesRequiringRecalculationAreSticky()
        {
            foreach (var temporary in new[] { FillReviewBlock.OtherDrawing, FillReviewBlock.OtherSpace,
                FillReviewBlock.CommandBusy, FillReviewBlock.VerificationFailed })
            {
                var state = new FillReviewSessionState();
                state.Invalidate(temporary);
                Assert.False(state.IsInvalid);
            }
            foreach (var permanent in new[] { FillReviewBlock.DrawingChanged, FillReviewBlock.SettingsChanged,
                FillReviewBlock.WorkbookChanged })
            {
                var state = new FillReviewSessionState();
                state.Invalidate(permanent);
                state.Invalidate(FillReviewBlock.None);
                state.Invalidate(FillReviewBlock.CommandBusy);
                Assert.Equal(permanent, state.InvalidReason);
                Assert.False(state.TryQueue());
            }
        }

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
