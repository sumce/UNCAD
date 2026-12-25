using System;
using UNCAD.UI;

namespace UNCAD.Features.Shared
{
    /// <summary>批量只读命令复用原进度窗，按批次节流；取消只在帧与帧之间生效。</summary>
    internal sealed class ReadProgress : IDisposable
    {
        private ProgressWindow _window;
        private bool _cancelled;

        internal void Report(int count, int total)
        {
            if (total < 8) return;
            if (_window == null)
            {
                _window = new ProgressWindow("工程量核对");
                _window.EnableSafeCancel("只读核对，可随时取消。", () => _cancelled = true);
                _window.Show();
            }
            if (count == 0 || count == total || count % Math.Max(1, total / 100) == 0)
                _window.Update(count == 0 ? "正在读取图面标注…" : "正在核对图框…", count, total);
            if (_cancelled) throw new OperationCanceledException();
        }

        public void Dispose() => _window?.CloseByOwner();
    }
}
