namespace UNCAD.Core.Fill
{
    internal enum FillReviewBlock
    {
        None,
        OtherDrawing,
        OtherSpace,
        CommandBusy,
        DrawingChanged,
        SettingsChanged,
        WorkbookChanged,
        VerificationFailed
    }

    /// <summary>一次核对会话的失效与单次提交门。仅由 CAD UI 线程使用。</summary>
    internal sealed class FillReviewSessionState
    {
        internal FillReviewBlock InvalidReason { get; private set; }
        internal bool IsInvalid => InvalidReason != FillReviewBlock.None;
        internal bool IsFinished { get; private set; }
        internal bool IsQueued { get; private set; }

        internal static bool RequiresNewPlan(FillReviewBlock reason)
            => reason == FillReviewBlock.DrawingChanged || reason == FillReviewBlock.SettingsChanged
                || reason == FillReviewBlock.WorkbookChanged;

        internal void Invalidate(FillReviewBlock reason = FillReviewBlock.DrawingChanged)
        {
            if (!IsInvalid && RequiresNewPlan(reason)) InvalidReason = reason;
        }

        internal bool TryQueue()
        {
            if (IsInvalid || IsFinished || IsQueued) return false;
            IsQueued = true;
            return true;
        }

        internal bool TryFinish()
        {
            if (IsFinished) return false;
            IsFinished = true;
            return true;
        }
    }
}
