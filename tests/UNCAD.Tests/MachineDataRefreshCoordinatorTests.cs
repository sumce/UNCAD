using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UNCAD.Core.Excel;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// U1DATA 和 U1SET 共用显式刷新任务。D-041 允许下载，仍无启动刷新和上传。
    /// </summary>
    public sealed class MachineDataRefreshCoordinatorTests
    {
        [Fact]
        public void ManualRefresh_QueuesTheConfiguredLocalSource()
        {
            var queued = new List<Action>();
            string requested = null;
            var coordinator = new MachineDataRefreshCoordinator(source =>
            {
                requested = source;
                return new MachineWorkbookSourceResult
                {
                    Updated = true,
                    Snapshot = new MachineWorkbookSnapshotInfo { RowCount = 12 }
                };
            }, queued.Add);

            Assert.Equal(MachineDataRefreshStartStatus.NoSource,
                coordinator.TryStartManualRefresh(""));
            Assert.Equal(MachineDataRefreshStartStatus.NoSource,
                coordinator.TryStartManualRefresh("   "));

            Assert.Equal(MachineDataRefreshStartStatus.Started,
                coordinator.TryStartManualRefresh(@"C:\data\machines.xlsx"));
            Assert.Equal(MachineDataRefreshStartStatus.AlreadyRunning,
                coordinator.TryStartManualRefresh(@"C:\data\machines.xlsx"));
            Action work = Assert.Single(queued);
            work();
            Assert.Equal(@"C:\data\machines.xlsx", requested);

            // 刷新完成后允许再次刷新。
            Assert.Equal(MachineDataRefreshStartStatus.Started,
                coordinator.TryStartManualRefresh(@"C:\data\machines.xlsx"));
        }

        [Fact]
        public void RefreshFailure_OnlyLogsAndAllowsRetry()
        {
            var queued = new List<Action>();
            int calls = 0;
            var coordinator = new MachineDataRefreshCoordinator(_ =>
            {
                calls++;
                if (calls == 1) throw new InvalidDataException("bad workbook");
                return new MachineWorkbookSourceResult
                {
                    Updated = true,
                    Snapshot = new MachineWorkbookSnapshotInfo { RowCount = 3 }
                };
            }, queued.Add);

            coordinator.TryStartManualRefresh(@"C:\data\machines.xlsx");
            Assert.Single(queued)();   // 失败不得抛出：后台异常只写日志

            Assert.Equal(MachineDataRefreshStartStatus.Started,
                coordinator.TryStartManualRefresh(@"C:\data\machines.xlsx"));
            queued[1]();
            Assert.Equal(2, calls);
        }

        [Fact]
        public async Task SameSourceSharesTask_DifferentSourceFinishingFirstKeepsItsStatus()
        {
            var queued = new List<Action>();
            var coordinator = new MachineDataRefreshCoordinator(source => new MachineWorkbookSourceResult
            {
                Updated = true,
                Snapshot = new MachineWorkbookSnapshotInfo { RowCount = source.Contains("one") ? 1 : 2 }
            }, queued.Add);
            const string first = "https://test.invalid/one.xlsx";
            const string second = "https://test.invalid/One.xlsx";
            Assert.Equal(MachineDataRefreshStartStatus.Started, coordinator.TryStartManualRefresh(first, out var one));
            Assert.Equal(MachineDataRefreshStartStatus.AlreadyRunning,
                coordinator.TryStartManualRefresh(first + "#sheet", out var joined));
            Assert.Same(one, joined);
            Assert.Equal(MachineDataRefreshStartStatus.Started, coordinator.TryStartManualRefresh(second, out var two));
            Assert.Equal(2, queued.Count);
            queued[1]();
            Assert.False(one.IsCompleted);
            Assert.Same(one, coordinator.Current(first));
            queued[0]();
            Assert.Same(two, coordinator.Current(second));
            Assert.Same(one, coordinator.Current(first));
            Assert.Equal(2, (await two).Snapshot.RowCount);
            Assert.Equal(1, (await joined).Snapshot.RowCount);
        }

        [Fact]
        public async Task ParsingOrQueueFailure_PreservesOnlySameSourceSnapshotAndAllowsRetry()
        {
            var coordinator = new MachineDataRefreshCoordinator(
                source => throw new InvalidDataException("格式错误"), work => work(),
                source => source.StartsWith("C:") ? new MachineWorkbookSnapshotInfo { RowCount = 18 } : null);
            coordinator.TryStartManualRefresh(@"C:\data\one.xlsx", out var task);
            var old = await task;
            Assert.False(old.Updated);
            Assert.Equal("使用旧快照", old.State);
            Assert.Contains("18 个有效回路", old.Summary);
            coordinator.TryStartManualRefresh(@"D:\data\two.xlsx", out var failed);
            Assert.Equal("无可用数据", (await failed).State);
            // D-073: two failed dispatches must be rejected. Only a retry that
            // actually reaches the queue can report Started.
            Action pending = null;
            bool available = false;
            var invalidQueue = new MachineDataRefreshCoordinator(_ => new MachineWorkbookSourceResult
            {
                Updated = true,
                Snapshot = new MachineWorkbookSnapshotInfo { RowCount = 1 }
            }, work =>
            {
                if (!available) throw new InvalidOperationException("queue");
                pending = work;
            });
            Assert.Equal(MachineDataRefreshStartStatus.Rejected,
                invalidQueue.TryStartManualRefresh("test.xlsx", out var queued));
            Assert.Contains("queue", (await queued).Summary);
            Assert.Equal(MachineDataRefreshStartStatus.Rejected, invalidQueue.TryStartManualRefresh("test.xlsx"));
            Assert.False((await invalidQueue.Current("test.xlsx")).Updated);
            Assert.Null(pending);
            available = true;
            Assert.Equal(MachineDataRefreshStartStatus.Started, invalidQueue.TryStartManualRefresh("test.xlsx"));
            Assert.NotNull(pending);
            Assert.False(invalidQueue.Current("test.xlsx").IsCompleted);
            pending();
            Assert.True((await invalidQueue.Current("test.xlsx")).Updated);
        }

        [Fact]
        public void EmptyWorkbook_IsNotPresentedAsAUsableRefreshOrFallback()
        {
            var empty = new MachineWorkbookSnapshotInfo { RowCount = 0, MissingMachineIdRowCount = 2 };
            var result = new MachineWorkbookSourceResult { Snapshot = empty, Updated = true };
            foreach (var outcome in new[]
            {
                new MachineRefreshOutcome("data.xlsx", result),
                new MachineRefreshOutcome("data.xlsx", null, empty, "刷新失败")
            })
            {
                Assert.False(outcome.Updated);
                Assert.True(outcome.HasWarning);
                Assert.Equal("无可用数据", outcome.State);
                Assert.Contains("机台 ID", outcome.Summary);
                Assert.Contains("0 个有效回路", outcome.Summary);
            }
        }

        [Fact]
        public void Refresh_DoesNotCreateNoticesBecauseThePipelineWasRemoved()
        {
            // 2.10.0 删除了后台通知队列：协调器不再暴露 TryTakeNotice/EnqueueNotice，
            // 刷新结果只通过 Log 记录。这里用源码契约锁住"不会重新引入通知管线"。
            string source = File.ReadAllText(Repo("src", "UNCAD", "Infra",
                "MachineDataRefreshCoordinator.cs"));
            Assert.DoesNotContain("TryTakeNotice", source);
            Assert.DoesNotContain("EnqueueNotice", source);
            Assert.DoesNotContain("MachineLedgerReporter", source);
            Assert.Contains("MachineWorkbookSource.Refresh", source);
        }

        [Fact]
        public void U1Data_RemoteSourceRefreshesViaCoordinator_NoRejectionBranch()
        {
            string source = File.ReadAllText(Repo("src", "UNCAD", "Features", "ConfigCenter",
                "MachineDataRefreshFeature.cs"));
            // D-041：网络地址与本地文件走同一条刷新链路，不再有拒绝分支。
            Assert.DoesNotContain("不再支持网络机台数据源", source);
            Assert.Contains("MachineDataRefreshCoordinator.Default", source);
            Assert.Contains("MachineWorkbookSource.IsRemote(source)", source);
        }

        [Fact]
        public void Bootstrap_ReadsNoWorkbookAndHasNoRefreshPipeline()
        {
            string source = File.ReadAllText(Repo("src", "UNCAD", "Bootstrap.cs"));
            Assert.DoesNotContain("MachineWorkbookSource.Refresh", source);
            Assert.DoesNotContain("MachineWorkbookSource.IsRemote", source);
            Assert.DoesNotContain("MachineDataRefreshCoordinator", source);
            Assert.Contains("云端上传/台账上报保持移除", source);
            Assert.Contains("启动时不自动刷新", source);
        }

        private static string Repo(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            return Path.Combine(new string[] { root }.Concat(parts).ToArray());
        }
    }
}
