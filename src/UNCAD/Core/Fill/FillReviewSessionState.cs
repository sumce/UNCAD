namespace UNCAD.Core.Fill
{
    /// <summary>一次核对会话的失效与单次提交门。仅由 CAD UI 线程使用。</summary>
    internal sealed class FillReviewSessionState
    {
        internal bool IsInvalid { get; private set; }
        internal bool IsFinished { get; private set; }
        internal bool IsQueued { get; private set; }

        internal void Invalidate() => IsInvalid = true;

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
