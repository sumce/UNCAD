using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;
using ZwcadBatchPlot;

namespace UNCAD.Tests
{
    /// <summary>模拟 CAD 排队及回调，验证文档归属和失败清理，不加载桌面或实际绘图仪。</summary>
    public sealed class BatchPlotPreviewTests
    {
        [Fact]
        public async Task SecondPanelCannotPrepareOrReleaseUntilFirstPanelHasRestored()
        {
            var events = new List<string>();
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task Second() => PendingPlotPreview.RunAsync(() => events.Add("second prepare"), Dispatch,
                () => events.Add("second preview"), () => Record(events, "second restore"));

            Task reentrant = null;
            var first = PendingPlotPreview.RunAsync(() =>
            {
                events.Add("first prepare");
                // HideForCadInput/DoEvents 可在准备阶段重入另一个面板。
                reentrant = Second();
            }, Dispatch, () => events.Add("first preview"), () =>
            {
                events.Add("first restore");
                return ready.Task;
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() => reentrant);
            await Assert.ThrowsAsync<InvalidOperationException>(Second);
            ready.SetResult(true);
            await first;
            await Second();
            Assert.Equal(new[] { "first prepare", "first preview", "first restore",
                "second prepare", "second preview", "second restore" }, events);
        }

        [Fact]
        public async Task AuthorizationFailureRemainsInsideCommandAndCleanupRunsOnce()
        {
            var events = new List<string>();
            var denial = new UnauthorizedAccessException();
            var error = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                PendingPlotPreview.RunAsync(() => events.Add("prepare"), execute =>
                {
                    execute();
                    execute();
                    return Record(events, "command returned");
                }, () =>
                {
                    events.Add("authorize");
                    throw denial;
                }, () => Record(events, "restore")));
            Assert.Same(denial, error);
            Assert.Equal(new[] { "prepare", "authorize", "command returned", "restore" }, events);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task FailedOrSkippedDispatchCannotConsumeANewerRequest(bool failed)
        {
            Action stale = null;
            var events = new List<string>();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                PendingPlotPreview.RunAsync(() => events.Add("prepare"), execute =>
                {
                    stale = execute;
                    if (failed) throw new InvalidOperationException();
                    return Task.CompletedTask;
                }, () => events.Add("stale"), () => Record(events, "restore")));
            await PendingPlotPreview.RunAsync(stale, Dispatch, () => events.Add("next"),
                () => Record(events, "next restore"));
            Assert.Equal(new[] { "prepare", "restore", "next", "next restore" }, events);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task OriginalDocumentMustStillBeActiveAndAliveWhenCommandRuns(bool disposed)
        {
            var original = new string('A', 3);
            var current = original;
            var events = new List<string>();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                PendingPlotPreview.RunAsync(() => PlotterService.CheckTarget(original, current, false),
                    execute =>
                    {
                        // 切到同名新文档或者原对象已释放，两者都要拒绝。
                        if (!disposed) current = new string('A', 3);
                        return Dispatch(execute);
                    }, () =>
                    {
                        PlotterService.CheckTarget(original, current, disposed);
                        events.Add("preview");
                    }, () => Record(events, "restore")));
            Assert.Equal(new[] { "restore" }, events);
        }

        [Fact]
        public async Task FailureDuringPreparationOrRestorationDoesNotLeaveBusyFlag()
        {
            var events = new List<string>();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                PendingPlotPreview.RunAsync(() => throw new OperationCanceledException(), Dispatch,
                    () => events.Add("preview"), () => Record(events, "restore")));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                PendingPlotPreview.RunAsync(() => { }, Dispatch, () => events.Add("next"),
                    () => throw new InvalidOperationException()));
            await PendingPlotPreview.RunAsync(() => { }, Dispatch, () => events.Add("last"),
                () => Record(events, "last restore"));
            Assert.Equal(new[] { "restore", "next", "last", "last restore" }, events);
        }

        [Fact]
        public void ReusedDocumentIsNeverOwnedEvenWhenOpenedThroughAnotherPath()
        {
            var source = new string('A', 3);
            var existing = new string('B', 3);
            var before = new[] { source, existing };
            Assert.False(PlotterService.IsNewDocument(before, source));
            Assert.False(PlotterService.IsNewDocument(before, existing));
            Assert.True(PlotterService.IsNewDocument(before, new string('B', 3)));
        }

        private static Task Dispatch(Action execute)
        {
            execute();
            return Task.CompletedTask;
        }

        private static Task Record(List<string> events, string entry)
        {
            events.Add(entry);
            return Task.CompletedTask;
        }
    }
}
