using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
#if ACAD_CORE
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
#else
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;
#endif
#else
using ZwSoft.ZwCAD.ApplicationServices;
using CadApp = ZwSoft.ZwCAD.ApplicationServices.Application;
#endif

namespace ZwcadBatchPlot;

/// <summary>
/// 两个非模态面板共用一个打印引擎。只共享占用状态，文档、回调和清理由本次预览独占。
/// </summary>
internal static class PendingPlotPreview
{
    private static int _busy;

    public static Task StartAsync(Window panel, Document source, PlotJob job, string device,
        string style, Action preparePaper)
    {
        var documents = CadApp.DocumentManager;
        var wasVisible = panel.IsVisible;
        var closed = false;
        var openedByUs = false;
        Document? target = null;
        void OnClosed(object sender, EventArgs args) => closed = true;

        void CheckDocument(Document expected)
        {
            if (closed) throw new OperationCanceledException();
            PlotterService.CheckTarget(expected, documents.MdiActiveDocument, source.IsDisposed || expected.IsDisposed);
        }

        void Prepare()
        {
            CheckDocument(source);
            if (!documents.IsApplicationContext || !string.IsNullOrEmpty(source.CommandInProgress))
                throw new InvalidOperationException("请先结束正在执行的 CAD 命令，再启动打印预览。");

            panel.Closed += OnClosed;
            // 隐藏窗口会泵消息，可能重入另一面板、切图或关闭窗口。
            CadWindowFocus.HideForCadInput(panel);
            CheckDocument(source);
            preparePaper();
            CheckDocument(source);
            target = PlotterService.PrepareJobDocument(job, source, out openedByUs);
            CheckDocument(target);
        }

        async Task Dispatch(Action execute) => await documents.ExecuteInCommandContextAsync(_ =>
        {
            execute();
            return Task.CompletedTask;
        }, null);

        void Preview()
        {
            CheckDocument(target!);
            BatchPlotCommands.RunInternalPreview(() =>
            {
                // 授权期间也可能切图，禁止把已关闭的 DWG 当成重新打开的同名图。
                CheckDocument(target!);
                PlotterService.Preview(job, device, style, target!);
            });
        }

        // 必须等文档命令退回应用上下文才能关图。即使关图失败也要恢复窗口。
        Task Finish() => panel.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                if (target != null) PlotterService.ReleaseTemporaryDocument(source, target, openedByUs);
            }
            finally
            {
                panel.Closed -= OnClosed;
                if (!closed && wasVisible && !panel.IsVisible) CadWindowFocus.RestoreDialog(panel);
            }
        }, DispatcherPriority.ApplicationIdle).Task;

        return RunAsync(Prepare, Dispatch, Preview, Finish);
    }

    internal static async Task RunAsync(Action prepare, Func<Action, Task> dispatch, Action preview, Func<Task> finish)
    {
        // 先占用再隐藏、注册纸张和开图。忙时不触碰正在运行的请求，也不执行本次清理。
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new InvalidOperationException("已有打印预览正在进行，请在预览结束后重试。");

        var invoked = false;
        try
        {
            prepare();
            ExceptionDispatchInfo? failure = null;
            await dispatch(() =>
            {
                // 异常不能逸出 AutoCAD 命令回调。延迟至退出命令上下文再交给面板报告。
                if (invoked) return;
                invoked = true;
                try { preview(); }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            });
            if (!invoked) throw new InvalidOperationException("CAD 未执行打印预览，请重试。");
            failure?.Throw();
        }
        finally
        {
            // 投递失败后迟到的回调不能再访问已释放的文档。
            invoked = true;
            try { await finish(); }
            finally { Interlocked.Exchange(ref _busy, 0); }
        }
    }
}
