using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UNCAD.Core.Excel;

namespace UNCAD.Infra
{
    internal enum MachineDataRefreshStartStatus
    {
        Started,
        NoSource,
        AlreadyRunning,
        Rejected
    }

    /// <summary>只有成功替换快照才算更新。失败时区分保留旧快照与没有可用数据。</summary>
    internal sealed class MachineRefreshOutcome
    {
        internal MachineWorkbookSnapshotInfo Snapshot { get; }
        internal bool Updated { get; }
        internal bool HasWarning { get; }
        internal string State => Updated ? "已更新"
            : Snapshot?.EmptyRefreshRejected == true && Snapshot.RowCount > 0 ? "旧快照已隔离"
            : Snapshot?.RowCount > 0 ? "使用旧快照" : "无可用数据";
        internal const string EmptyHint = "快照中没有可用回路，请检查机台 ID、回路名称和删除线后重新刷新。";
        internal string Summary { get; }
        internal string LogSummary { get; }

        internal MachineRefreshOutcome(string source, MachineWorkbookSourceResult result,
            MachineWorkbookSnapshotInfo previous = null, string failure = null)
        {
            Snapshot = result?.Snapshot ?? previous;
            Updated = result?.Updated == true && !result.UsedCachedFallback && Snapshot?.RowCount > 0
                && !Snapshot.EmptyRefreshRejected && !Snapshot.RefreshIncomplete;
            string details = string.Join(" ", new[] { failure, result?.Warning,
                Snapshot?.RowCount == 0 ? EmptyHint : null,
                Snapshot?.RefreshIncomplete == true ? "旧数据仅供查看，交付前请重新刷新并核对。" : null,
                Snapshot?.MissingMachineIdWarning, Snapshot?.DuplicateCircuitKeyWarning }
                .Where(text => !string.IsNullOrWhiteSpace(text)));
            HasWarning = !Updated || details.Length > 0;
            string status = State + (Snapshot == null ? "" : " · " + Snapshot.RowCount + " 个有效回路");
            string label = SourceLabel(source);
            Summary = label + " · " + status + (details.Length == 0 ? "" : "。" + details);
            // 本机界面仍显示来源。日志不拼接文件名，并在追加异常前剔除已知来源。
            if (!string.IsNullOrWhiteSpace(source)) details = details.Replace(source, "<台账来源>");
            if (!string.IsNullOrWhiteSpace(label)) details = details.Replace(label, "<台账来源>");
            LogSummary = status + (details.Length == 0 ? "" : "。" + details);
        }

        internal static string SourceLabel(string source)
        {
            if (MachineWorkbookSource.IsRemote(source)) return new Uri(source).Host;
            try { return Path.GetFileName(source); }
            catch (ArgumentException) { return "本地文件"; }
        }

        internal void FinishOperation(OperationLogScope operation)
        {
            if (Updated) operation?.Complete(LogSummary);
            else operation?.Fail(LogSummary);
        }
    }

    /// <summary>
    /// U1SET / U1DATA 显式刷新共用入口。按 SQLite 来源键合并下载与导入。
    /// 仅在用户发起时入队，不建立启动任务、通知队列或任何 CAD 后台回调。
    /// </summary>
    internal sealed class MachineDataRefreshCoordinator
    {
        private readonly Func<string, MachineWorkbookSourceResult> _refresh;
        private readonly Func<string, MachineWorkbookSnapshotInfo> _readSnapshot;
        private readonly Action<Action> _queue;
        private readonly Func<string, MachineRefreshAdmission> _admit;
        private readonly object _gate = new object();
        private sealed class Request
        {
            internal readonly TaskCompletionSource<MachineRefreshOutcome> Completion =
                new TaskCompletionSource<MachineRefreshOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly Queue<OperationLogScope> Commands = new Queue<OperationLogScope>();
        }
        private readonly Dictionary<string, Request> _running =
            new Dictionary<string, Request>(StringComparer.Ordinal);
        // 来回切换来源仍可查阅对应失败原因。限制保留量，避免长期驻留的 CAD 进程无限累积。
        private readonly LinkedList<KeyValuePair<string, Task<MachineRefreshOutcome>>> _recent =
            new LinkedList<KeyValuePair<string, Task<MachineRefreshOutcome>>>();
        private const int RecentLimit = 8;

        internal static MachineDataRefreshCoordinator Default { get; } =
            new MachineDataRefreshCoordinator(MachineWorkbookSource.Refresh,
                work =>
                {
                    if (!ThreadPool.QueueUserWorkItem(_ => work()))
                        throw new InvalidOperationException("无法调度台账刷新。");
                },
                source => MachineWorkbookSource.TryGetSnapshot(source, out var snapshot) ? snapshot : null,
                source => MachineRefreshAdmission.Start(MachineWorkbookSnapshotStore.Default, source));

        internal MachineDataRefreshCoordinator(
            Func<string, MachineWorkbookSourceResult> refresh,
            Action<Action> queue,
            Func<string, MachineWorkbookSnapshotInfo> readSnapshot = null,
            Func<string, MachineRefreshAdmission> admit = null)
        {
            _refresh = refresh ?? throw new ArgumentNullException(nameof(refresh));
            _queue = queue ?? throw new ArgumentNullException(nameof(queue));
            _readSnapshot = readSnapshot;
            _admit = admit;
        }

        // 只查询已提交的任务。打开设置或切换来源不会触发刷新。
        internal Task<MachineRefreshOutcome> Current(string source)
        {
            if (string.IsNullOrWhiteSpace(source)) return null;
            string key = MachineWorkbookSnapshotStore.SourceKey(source);
            lock (_gate)
            {
                if (_running.TryGetValue(key, out var active)) return active.Completion.Task;
                return _recent.FirstOrDefault(item => item.Key == key).Value;
            }
        }

        internal MachineDataRefreshStartStatus TryStartManualRefresh(string source)
            => TryStartManualRefresh(source, out _);

        // 多个 CAD 进程共用 SQLite。完成通知只在快照版本仍相符时展示。
        // 仅读本地快照头，不打开源工作簿。返回进行中的任务供窗口观察。
        internal Task<MachineRefreshOutcome> ReadStatus(string source,
            out MachineWorkbookSnapshotInfo snapshot, out MachineRefreshOutcome outcome)
        {
            var task = Current(source);
            bool running = task != null && !task.IsCompleted;
            outcome = running ? null : task?.Result;
            snapshot = _readSnapshot == null ? outcome?.Snapshot : _readSnapshot(source);
            if (outcome != null && (snapshot == null
                ? outcome.Snapshot != null : !snapshot.IsSameSnapshot(outcome.Snapshot)))
                outcome = null;
            // The in-memory outcome may have expired or belong to a different
            // CAD process. Never present the retained rows as a fresh success.
            if (!running && outcome == null && snapshot?.EmptyRefreshRejected == true)
                outcome = new MachineRefreshOutcome(source, null, snapshot,
                    MachineWorkbookSnapshotInfo.EmptyRefreshHint);
            if (!running && outcome == null && snapshot?.RefreshIncomplete == true)
                outcome = new MachineRefreshOutcome(source, null, snapshot,
                    "刷新未完成或协调不可用。");
            return running ? task : null;
        }

        internal MachineDataRefreshStartStatus TryStartManualRefresh(string source,
            out Task<MachineRefreshOutcome> task, OperationLogScope command = null,
            Action beforeQueue = null)
        {
            task = null;
            string value = (source ?? "").Trim();
            if (value.Length == 0) return MachineDataRefreshStartStatus.NoSource;
            string key = MachineWorkbookSnapshotStore.SourceKey(value);
            Request request;
            bool started;
            lock (_gate)
            {
                started = !_running.TryGetValue(key, out request);
                if (started) _running.Add(key, request = new Request());
                if (command != null) request.Commands.Enqueue(command);
                task = request.Completion.Task;
            }
            if (!started)
            {
                beforeQueue?.Invoke();
                return MachineDataRefreshStartStatus.AlreadyRunning;
            }
            // Persist intent before a source check, queue, download or parse.
            // Do not hold the dictionary lock over IO or a synchronous test queue.
            MachineRefreshAdmission admission = null;
            try
            {
                admission = _admit?.Invoke(value);
                beforeQueue?.Invoke();
                _queue(() => Refresh(value, key, request, admission));
            }
            catch (Exception ex)
            {
                admission?.Dispose();
                Finish(key, request, Failure(value, ex));
                return MachineDataRefreshStartStatus.Rejected;
            }
            return MachineDataRefreshStartStatus.Started;
        }

        private void Refresh(string source, string key, Request request, MachineRefreshAdmission admission)
        {
            MachineRefreshOutcome outcome;
            try
            {
                using (admission)
                    outcome = new MachineRefreshOutcome(source, admission == null
                        ? _refresh(source) : admission.Run(source, null));
                if (outcome.HasWarning) Log.Warn("机台数据刷新：" + outcome.LogSummary);
                else Log.Info("机台数据刷新：" + outcome.LogSummary);
            }
            catch (Exception ex) { outcome = Failure(source, ex); }
            Finish(key, request, outcome);
        }

        private MachineRefreshOutcome Failure(string source, Exception ex)
        {
            Log.Error("机台数据刷新未获确认，暂停 BOQ 交付", ex);
            MachineWorkbookSnapshotInfo previous = null;
            try { previous = _readSnapshot?.Invoke(source); }
            catch (Exception readError) { Log.Warn("无法读取上一次快照：" + readError.Message); }
            return new MachineRefreshOutcome(source, null, previous, "刷新失败：" + ex.Message);
        }

        private void Finish(string key, Request request, MachineRefreshOutcome outcome)
        {
            // 每次显式 U1DATA 各自收尾。先写记录再唤醒界面，不持锁做文件 IO。
            while (true)
            {
                OperationLogScope operation;
                lock (_gate)
                {
                    if (request.Commands.Count == 0)
                    {
                        if (!request.Completion.TrySetResult(outcome)) return;
                        _running.Remove(key);
                        var previous = _recent.FirstOrDefault(item => item.Key == key);
                        if (previous.Value != null) _recent.Remove(previous);
                        _recent.AddFirst(new KeyValuePair<string, Task<MachineRefreshOutcome>>(key, request.Completion.Task));
                        if (_recent.Count > RecentLimit) _recent.RemoveLast();
                        return;
                    }
                    operation = request.Commands.Dequeue();
                }
                try { using (operation) outcome.FinishOperation(operation); }
                catch (Exception ex) { Log.Warn("机台数据刷新记录失败：" + ex.Message); }
            }
        }
    }
}
