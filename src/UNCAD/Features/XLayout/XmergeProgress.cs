using System;
using System.Diagnostics;
using UNCAD.Infra;
using UNCAD.UI;

namespace UNCAD.Features.XLayout
{
    /// <summary>只在安全点处理取消。AutoCAD 的数据库操作始终留在命令线程。</summary>
    internal sealed class XmergeProgress : IDisposable
    {
        private readonly Stopwatch _lastUpdate = new Stopwatch();
        private bool _cancelled;
        private XmergeStage? _stage;
        internal ProgressWindow Window { get; private set; }

        internal void Report(XmergeStage stage, int current, int total, string name)
        {
            ThrowIfCancelled();
            if (Window == null)
            {
                if (total < 8 || (stage != XmergeStage.Sources && stage != XmergeStage.Layout)) return;
                Window = new ProgressWindow("XMERGE · 合并图纸");
                Window.EnableSafeCancel("写入前可取消。源图和当前图纸都会保持原样。", () => _cancelled = true);
            }
            if (!Window.IsVisible) Window.Show();
            if (stage == XmergeStage.Committing)
            {
                Window.EnterCommitBoundary("正在一次性写入当前图纸，请等待提交完成。");
                Window.SetStage("4 / 4  写入当前图纸（不可取消）");
                Window.SetIndeterminate("写入并校验 " + total + " 个实体…");
                return;
            }
            if (_stage != stage)
            {
                Window.SetStage(stage == XmergeStage.Sources ? "1 / 4  读取并校验 DWG"
                    : stage == XmergeStage.Layout ? "2 / 4  排列图框" : "3 / 4  核对排版结果");
                _stage = stage;
            }
            else if (current != total && _lastUpdate.ElapsedMilliseconds < 120) return;
            string status = stage == XmergeStage.Sources ? (current == 0 ? "正在读取 " : "已处理 ") + name
                : stage == XmergeStage.Layout ? "按机台排列图框  " + name
                : current == total ? "核对完成，准备写入。" : "正在核对图框、标注和图形…";
            Window.Update(status, current, total);
            _lastUpdate.Restart();
            ThrowIfCancelled();
        }

        internal void HideForConfirmation() => Window?.Hide();

        private void ThrowIfCancelled()
        {
            if (_cancelled) throw new OperationCanceledException("已取消合并，当前图纸未写入任何对象。");
        }

        public void Dispose()
        {
            try { Window?.CloseByOwner(); }
            catch (Exception ex) { Log.Warn("XMERGE 进度窗关闭失败，" + ex.Message); }
        }
    }
}
