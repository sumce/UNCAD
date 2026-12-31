using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;

namespace UNCAD.Infra
{
    /// <summary>任务阶段结果常量（UX-005）。</summary>
    public static class OperationStageResult
    {
        public const string Success = "SUCCESS";
        public const string Failed = "FAILED";
        public const string Cancelled = "CANCELLED";
    }

    /// <summary>事务结果常量（UX-005）：只记录业务层真实报告的结果，不猜测。</summary>
    public static class OperationTransactionResult
    {
        public const string Committed = "COMMITTED";
        public const string RolledBack = "ROLLED_BACK";
        public const string Failed = "FAILED";
        public const string NotApplicable = "NOT_APPLICABLE";
    }

    /// <summary>一次操作内的一个阶段记录（UX-005）。只读展示，不参与业务判断。</summary>
    public sealed class OperationStageRecord
    {
        internal OperationStageRecord()
        {
            Name = "";
            Result = "";
        }

        /// <summary>阶段名，例如“读取图框身份”“预检”“写入图纸”“提交变更”。</summary>
        public string Name { get; internal set; }
        /// <summary>阶段开始时间（本地时间并带 UTC 偏移）。</summary>
        public DateTimeOffset Started { get; internal set; }
        /// <summary>阶段耗时（毫秒）；操作结束时未闭合的阶段按收尾时间计。</summary>
        public long DurationMs { get; internal set; }
        /// <summary>阶段结果：SUCCESS / FAILED / CANCELLED。</summary>
        public string Result { get; internal set; }
    }

    /// <summary>一次用户操作的操作记录（JSONL 一行）。只读模型，供“最近操作记录”界面显示。</summary>
    public sealed class OperationLogEntry
    {
        internal OperationLogEntry()
        {
            OperationId = "";
            Command = "";
            Summary = "";
            Result = "";
            Detail = "";
            OutputPaths = Array.Empty<string>();
            Stages = Array.Empty<OperationStageRecord>();
            TransactionResult = "";
        }

        /// <summary>本次操作的唯一 ID（GUID N 格式）；旧记录可能为空。</summary>
        public string OperationId { get; internal set; }
        /// <summary>操作开始时间（本地时间并带 UTC 偏移）。</summary>
        public DateTimeOffset Timestamp { get; internal set; }
        /// <summary>命令标识（优先取 Log.Command 作用域标签）。</summary>
        public string Command { get; internal set; }
        /// <summary>用户可读的操作摘要。</summary>
        public string Summary { get; internal set; }
        /// <summary>结果：SUCCESS / FAILED / CANCELLED。</summary>
        public string Result { get; internal set; }
        /// <summary>完成/失败细节；失败时包含异常类型与消息。</summary>
        public string Detail { get; internal set; }
        /// <summary>旧记录只有混合计数，不可将其解释为独立机台数。</summary>
        public bool HasSeparateCounts { get; internal set; }
        public int MachineCount { get; internal set; }
        public int CircuitCount { get; internal set; }
        public IReadOnlyList<string> PendingFrameHandles { get; internal set; } = Array.Empty<string>();
        public int PendingFrameCount => PendingFrameHandles.Count;
        /// <summary>输出文件（kind: path 形式，去重）。</summary>
        public IReadOnlyList<string> OutputPaths { get; internal set; }
        /// <summary>耗时（毫秒）。</summary>
        public long DurationMs { get; internal set; }
        /// <summary>执行线程号，便于和文件日志对照。</summary>
        public int ThreadId { get; internal set; }
        /// <summary>任务阶段（按开始顺序，含命令执行全程）；旧记录为空列表。</summary>
        public IReadOnlyList<OperationStageRecord> Stages { get; internal set; }
        /// <summary>事务结果：COMMITTED / ROLLED_BACK / FAILED / NOT_APPLICABLE；未上报为空。</summary>
        public string TransactionResult { get; internal set; }
    }

    /// <summary>
    /// 操作记录：把一次用户操作以 JSONL 追加到 %APPDATA%\UNCAD\history\operations-YYYYMM.jsonl，
    /// 默认保留 6 个月（U1SET 可改 UNC_HISTORY_RETENTION_MONTHS）。
    /// 只做本地审计，不联网；写入失败只 Log.Warn，绝不影响命令主流程。并发写入用静态锁串行化。
    /// </summary>
    public static class OperationLog
    {
        internal const int DefaultRetentionMonths = 6;
        private const int MaxRetentionMonths = 120;
        private const string FilePrefix = "operations-";
        private const string FileSuffix = ".jsonl";
        private static readonly object Sync = new object();
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static string _overrideDirectory;
        private static int? _overrideRetentionMonths;

        /// <summary>操作记录目录（测试可重定向）。目录不可写时退到临时目录，仍不可用则记录变成空操作。</summary>
        public static string Directory
        {
            get
            {
                lock (Sync)
                    return _overrideDirectory ?? ResolveDirectory();
            }
        }

        /// <summary>开始一次操作记录。未成功的分支应在返回前显式调用 Cancel 或 Fail。</summary>
        public static OperationLogScope Begin(string command, string summary = null)
            => new OperationLogScope(command, summary);

        /// <summary>读取最近 max 条操作记录（新的在前），跳过损坏行；读取失败返回空列表。</summary>
        public static IReadOnlyList<OperationLogEntry> ReadRecent(int max = 200)
        {
            if (max <= 0) return Array.Empty<OperationLogEntry>();
            var entries = new List<OperationLogEntry>();
            string directory = Directory;
            if (directory.Length == 0) return entries;
            try
            {
                string[] files = System.IO.Directory.GetFiles(directory,
                    FilePrefix + "*" + FileSuffix);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (int index = files.Length - 1; index >= 0 && entries.Count < max; index--)
                {
                    List<string> lines = ReadLines(files[index]);
                    for (int line = lines.Count - 1; line >= 0 && entries.Count < max; line--)
                    {
                        OperationLogEntry entry = TryParse(lines[line]);
                        if (entry != null) entries.Add(entry);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("读取操作记录失败: " + ex.Message);
            }
            return entries;
        }

        /// <summary>用资源管理器打开操作记录目录；失败只写日志，不打断命令。</summary>
        public static void OpenFolder()
        {
            try
            {
                string directory = Directory;
                if (directory.Length == 0) return;
                System.IO.Directory.CreateDirectory(directory);
                Process.Start(new ProcessStartInfo
                {
                    FileName = directory,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Log.Warn("打开操作记录目录失败: " + ex.Message);
            }
        }

        internal static void SetDirectoryForTests(string directory)
        {
            lock (Sync) _overrideDirectory = string.IsNullOrWhiteSpace(directory) ? null : directory;
        }

        internal static void ResetDirectoryForTests()
        {
            lock (Sync)
            {
                _overrideDirectory = null;
                _overrideRetentionMonths = null;
            }
        }

        internal static void SetRetentionMonthsForTests(int? months)
        {
            lock (Sync) _overrideRetentionMonths = months;
        }

        /// <summary>删除超过保留月数的 operations-YYYYMM.jsonl；返回删除数量（测试可直接调用）。</summary>
        internal static int PurgeOldHistory(DateTime now)
        {
            string directory = Directory;
            if (directory.Length == 0) return 0;
            int months = SafeRetentionMonths(ConfiguredRetentionMonths());
            DateTime cutoff = new DateTime(now.Year, now.Month, 1).AddMonths(-(months - 1));
            int removed = 0;
            lock (Sync)
            {
                try
                {
                    foreach (string file in System.IO.Directory.GetFiles(directory,
                        FilePrefix + "*" + FileSuffix))
                    {
                        if (!TryParseFileMonth(Path.GetFileNameWithoutExtension(file),
                            out DateTime month)) continue;
                        if (month >= cutoff) continue;
                        try
                        {
                            File.Delete(file);
                            removed++;
                        }
                        catch { /* 被占用时下次再清理 */ }
                    }
                }
                catch { /* 目录读取失败不影响写记录 */ }
            }
            return removed;
        }

        internal static void Append(OperationLogEntry entry)
        {
            if (entry == null) return;
            string directory = Directory;
            if (directory.Length == 0)
            {
                Log.Warn("操作记录目录不可用，已跳过记录: " + entry.Command);
                return;
            }
            DateTime now = entry.Timestamp.LocalDateTime;
            lock (Sync)
            {
                try
                {
                    PurgeOldHistoryLocked(now);
                    System.IO.Directory.CreateDirectory(directory);
                    string path = Path.Combine(directory, FileNameFor(now));
                    File.AppendAllText(path, Serialize(entry) + Environment.NewLine, Utf8NoBom);
                }
                catch (Exception ex)
                {
                    // 记录失败只提示，不影响已经完成的命令。
                    Log.Warn("写入操作记录失败: " + ex.Message);
                }
            }
        }

        private static void PurgeOldHistoryLocked(DateTime now)
        {
            // 已在 Sync 锁内；复用公开清理逻辑会重入同一把锁（lock 可重入），保持顺序简单。
            int months = SafeRetentionMonths(ConfiguredRetentionMonths());
            DateTime cutoff = new DateTime(now.Year, now.Month, 1).AddMonths(-(months - 1));
            try
            {
                foreach (string file in System.IO.Directory.GetFiles(Directory,
                    FilePrefix + "*" + FileSuffix))
                {
                    if (!TryParseFileMonth(Path.GetFileNameWithoutExtension(file),
                        out DateTime month)) continue;
                    if (month >= cutoff) continue;
                    try { File.Delete(file); } catch { }
                }
            }
            catch { }
        }

        private static int ConfiguredRetentionMonths()
        {
            lock (Sync)
                if (_overrideRetentionMonths.HasValue)
                    return SafeRetentionMonths(_overrideRetentionMonths.Value);
            try
            {
                return SafeRetentionMonths(Settings.GetDouble(
                    ConfigKeys.HistoryRetentionMonths, DefaultRetentionMonths));
            }
            catch { return DefaultRetentionMonths; }
        }

        private static int SafeRetentionMonths(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return DefaultRetentionMonths;
            int months = (int)value;
            if (months < 1) return DefaultRetentionMonths;
            return months > MaxRetentionMonths ? MaxRetentionMonths : months;
        }

        internal static string FileNameFor(DateTime date)
            => FilePrefix + date.ToString("yyyyMM", CultureInfo.InvariantCulture) + FileSuffix;

        private static bool TryParseFileMonth(string nameWithoutExtension, out DateTime month)
        {
            month = default;
            if (string.IsNullOrEmpty(nameWithoutExtension)
                || !nameWithoutExtension.StartsWith(FilePrefix,
                    StringComparison.OrdinalIgnoreCase)
                || nameWithoutExtension.Length != FilePrefix.Length + 6)
                return false;
            return DateTime.TryParseExact(
                nameWithoutExtension.Substring(FilePrefix.Length), "yyyyMM",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out month);
        }

        private static List<string> ReadLines(string path)
        {
            var lines = new List<string>();
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                        if (line.Trim().Length > 0) lines.Add(line);
                }
            }
            catch { /* 读取失败按空文件处理 */ }
            return lines;
        }

        private static string Serialize(OperationLogEntry entry)
        {
            var payload = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["timestamp"] = entry.Timestamp.ToString("o", CultureInfo.InvariantCulture),
                ["command"] = DiagnosticRedaction.ForLog(entry.Command),
                ["summary"] = DiagnosticRedaction.ForLog(entry.Summary),
                ["result"] = DiagnosticRedaction.ForLog(entry.Result),
                ["detail"] = DiagnosticRedaction.ForLog(entry.Detail),
                ["machineCount"] = entry.MachineCount,
                ["circuitCount"] = entry.CircuitCount,
                ["pendingFrameHandles"] = entry.PendingFrameHandles.Select(DiagnosticRedaction.ForLog).ToArray(),
                ["outputPaths"] = entry.OutputPaths?.Select(DiagnosticRedaction.ForLocalOutput).ToArray() ?? Array.Empty<string>(),
                ["durationMs"] = entry.DurationMs,
                ["threadId"] = entry.ThreadId,
                ["operationId"] = DiagnosticRedaction.ForLog(entry.OperationId),
                ["transactionResult"] = DiagnosticRedaction.ForLog(entry.TransactionResult),
                ["stages"] = SerializeStages(entry.Stages)
            };
            return Json.Serialize(payload);
        }

        private static object[] SerializeStages(IReadOnlyList<OperationStageRecord> stages)
        {
            if (stages == null || stages.Count == 0) return Array.Empty<object>();
            var items = new object[stages.Count];
            for (int index = 0; index < stages.Count; index++)
            {
                OperationStageRecord stage = stages[index];
                if (stage == null)
                {
                    items[index] = new Dictionary<string, object>(StringComparer.Ordinal);
                    continue;
                }
                items[index] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["name"] = DiagnosticRedaction.ForLog(stage.Name),
                    ["started"] = stage.Started.ToString("o", CultureInfo.InvariantCulture),
                    ["durationMs"] = stage.DurationMs,
                    ["result"] = DiagnosticRedaction.ForLog(stage.Result)
                };
            }
            return items;
        }

        private static OperationLogEntry TryParse(string line)
        {
            try
            {
                var payload = Json.DeserializeObject(line) as Dictionary<string, object>;
                if (payload == null) return null;
                if (!DateTimeOffset.TryParse(Convert.ToString(payload["timestamp"],
                        CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out DateTimeOffset timestamp))
                    timestamp = DateTimeOffset.MinValue;
                var entry = new OperationLogEntry
                {
                    Timestamp = timestamp,
                    Command = Convert.ToString(payload["command"], CultureInfo.InvariantCulture)
                        ?? "",
                    Summary = Convert.ToString(payload["summary"], CultureInfo.InvariantCulture)
                        ?? "",
                    Result = Convert.ToString(payload["result"], CultureInfo.InvariantCulture)
                        ?? "",
                    Detail = Convert.ToString(payload["detail"], CultureInfo.InvariantCulture)
                        ?? "",
                    MachineCount = ReadInt(payload, "machineCount"),
                    HasSeparateCounts = payload.ContainsKey("circuitCount"),
                    CircuitCount = ReadInt(payload, "circuitCount"),
                    PendingFrameHandles = ReadStrings(payload, "pendingFrameHandles"),
                    OutputPaths = ReadStrings(payload, "outputPaths"),
                    DurationMs = ReadLong(payload, "durationMs"),
                    ThreadId = ReadInt(payload, "threadId"),
                    OperationId = ReadString(payload, "operationId"),
                    TransactionResult = ReadString(payload, "transactionResult"),
                    Stages = ReadStages(payload, "stages")
                };
                return entry;
            }
            catch { return null; }
        }

        private static int ReadInt(IDictionary<string, object> payload, string key)
        {
            if (!payload.TryGetValue(key, out object raw) || raw == null) return 0;
            try { return Convert.ToInt32(raw, CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        private static string ReadString(IDictionary<string, object> payload, string key)
        {
            if (!payload.TryGetValue(key, out object raw) || raw == null) return "";
            return Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "";
        }

        private static IReadOnlyList<OperationStageRecord> ReadStages(
            IDictionary<string, object> payload, string key)
        {
            if (!payload.TryGetValue(key, out object raw) || raw == null)
                return Array.Empty<OperationStageRecord>();
            object[] items = raw as object[];
            if (items == null) return Array.Empty<OperationStageRecord>();
            var stages = new List<OperationStageRecord>();
            foreach (object item in items)
            {
                if (!(item is Dictionary<string, object> stage)) continue;
                DateTimeOffset started = DateTimeOffset.MinValue;
                DateTimeOffset.TryParse(ReadString(stage, "started"),
                    CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out started);
                stages.Add(new OperationStageRecord
                {
                    Name = ReadString(stage, "name"),
                    Started = started,
                    DurationMs = Math.Max(0, ReadLong(stage, "durationMs")),
                    Result = ReadString(stage, "result")
                });
            }
            return stages;
        }

        private static long ReadLong(IDictionary<string, object> payload, string key)
        {
            if (!payload.TryGetValue(key, out object raw) || raw == null) return 0;
            try { return Convert.ToInt64(raw, CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        private static IReadOnlyList<string> ReadStrings(
            IDictionary<string, object> payload, string key)
        {
            if (!payload.TryGetValue(key, out object raw) || raw == null)
                return Array.Empty<string>();
            if (raw is object[] array)
                return array.Select(item => Convert.ToString(item,
                    CultureInfo.InvariantCulture) ?? "").ToArray();
            string single = Convert.ToString(raw, CultureInfo.InvariantCulture);
            return string.IsNullOrEmpty(single)
                ? (IReadOnlyList<string>)Array.Empty<string>()
                : new[] { single };
        }

        private static string ResolveDirectory()
        {
            var candidates = new[]
            {
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "UNCAD", "history"),
                Path.Combine(Path.GetTempPath(), "UNCAD", "history")
            };
            foreach (string candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                try
                {
                    System.IO.Directory.CreateDirectory(candidate);
                    return candidate;
                }
                catch { /* 换下一个候选目录 */ }
            }
            return "";
        }
    }

    /// <summary>
    /// 单次操作记录作用域：收集机台/输出后一次性落盘。同一实例可多线程调用，重复 Complete/Fail 只记一次。
    /// </summary>
    public sealed class OperationLogScope : IDisposable
    {
        private readonly object _lock = new object();
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
        private readonly string _operationId = Guid.NewGuid().ToString("N");
        private readonly List<StageState> _stages = new List<StageState>();
        private readonly HashSet<string> _machines =
            new HashSet<string>(IdentityTextNormalizer.Comparer);
        private readonly HashSet<string> _circuits = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _pendingFrameHandles =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _outputPaths = new List<string>();
        private readonly HashSet<string> _uniqueOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly string _command;
        private readonly string _summary;
        private readonly int _threadId;
        private string _result;
        internal bool WasCancelled { get { lock (_lock) return _result == "CANCELLED"; } }
        private string _detail;
        private string _transactionResult = "";
        private bool _written;

        internal OperationLogScope(string command, string summary)
        {
            string tag = Log.CurrentCommand;
            _command = (command ?? "").Trim();
            if (_command.Length == 0) _command = tag;
            _summary = (summary ?? "").Trim();
            _threadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            // 每个操作至少有一个覆盖全程的“命令执行”阶段；业务层可继续 BeginStage 细分。
            _stages.Add(new StageState { Name = "命令执行", Started = _startedAt });
        }

        /// <summary>本次操作的唯一 ID（写入 JSONL，用于任务记录与文件日志关联）。</summary>
        public string OperationId => _operationId;

        /// <summary>
        /// 开始一个具名阶段（using 结束即闭合；异常/取消时由收尾统一闭合为整体结果）。
        /// 阶段只做可观测性登记，不改变命令正常流程；可嵌套/多线程调用。
        /// </summary>
        public IDisposable BeginStage(string name)
        {
            string stageName = (name ?? "").Trim();
            if (stageName.Length == 0) stageName = "阶段";
            var state = new StageState { Name = stageName, Started = DateTimeOffset.Now };
            lock (_lock) _stages.Add(state);
            return new StageHandle(this, state);
        }

        /// <summary>记录业务层真实报告的事务结果（COMMITTED/ROLLED_BACK/FAILED/NOT_APPLICABLE）。</summary>
        public void Transaction(string result)
        {
            string value = (result ?? "").Trim();
            if (value.Length == 0) return;
            lock (_lock) _transactionResult = value;
        }

        internal void EndStage(StageState state, string result)
        {
            if (state == null) return;
            lock (_lock)
            {
                if (state.Ended.HasValue) return;
                DateTimeOffset endedAt = DateTimeOffset.Now;
                state.Ended = endedAt;
                state.DurationMs = Math.Max(0,
                    (long)(endedAt - state.Started).TotalMilliseconds);
                state.Result = string.IsNullOrWhiteSpace(result)
                    ? OperationStageResult.Success : result;
            }
        }

        /// <summary>保留旧调用签名。已知回路上游时使用三参数重载。</summary>
        public void Machine(string machineId, string circuit = null)
            => Machine(machineId, circuit, null);

        /// <summary>独立登记机台、已确认回路。D-056 的键只在本次内存中去重。</summary>
        public void Machine(string machineId, string circuit, string upstreamId)
        {
            string machine = (machineId ?? "").Trim();
            if (machine.Length == 0) return;
            string key = null;
            if (!string.IsNullOrWhiteSpace(circuit))
            {
                try { key = CircuitIdentityKey.Of(machine, circuit, upstreamId); }
                catch (Exception ex)
                {
                    // 即使旧图的身份文本无法规范化，记录失败也不能改变已经完成的出图。
                    Log.Warn("操作记录无法统计回路：" + ex.Message);
                }
            }
            lock (_lock)
            {
                _machines.Add(machine);
                if (key != null) _circuits.Add(key);
            }
        }

        /// <summary>同名且身份未确认的图框按句柄回查，不把它当成已确认回路。</summary>
        public void PendingFrame(string machineId, string frameHandle)
        {
            lock (_lock)
            {
                if (!string.IsNullOrWhiteSpace(machineId)) _machines.Add(machineId.Trim());
                if (!string.IsNullOrWhiteSpace(frameHandle)) _pendingFrameHandles.Add(frameHandle.Trim());
            }
        }

        /// <summary>登记一个输出文件；同一路径只记一次。</summary>
        public void Output(string kind, string path)
        {
            string normalizedPath = (path ?? "").Trim();
            if (normalizedPath.Length == 0) return;
            string label = string.IsNullOrWhiteSpace(kind)
                ? normalizedPath
                : kind.Trim() + ": " + normalizedPath;
            lock (_lock)
            {
                if (_uniqueOutputs.Add(normalizedPath)) _outputPaths.Add(label);
            }
        }

        /// <summary>标记成功并立即落盘；重复调用只保留第一次结果。</summary>
        public void Complete(string detail = null)
            => Finish("SUCCESS", detail);

        /// <summary>标记用户取消（ESC/空选择）并落盘；取消不算失败，Result=CANCELLED。</summary>
        public void Cancel(string detail = null)
            => Finish("CANCELLED", detail);

        /// <summary>标记失败并立即落盘；异常只记录类型和消息，完整堆栈在文件日志。</summary>
        public void Fail(string detail, Exception ex = null)
        {
            string failure = (detail ?? "").Trim();
            if (ex != null)
            {
                string exceptionText = ex.GetType().Name + ": " + ex.Message;
                failure = failure.Length == 0 ? exceptionText : failure + " | " + exceptionText;
            }
            Finish("FAILED", failure);
        }

        private void Finish(string result, string detail)
        {
            OperationLogEntry entry;
            lock (_lock)
            {
                if (_written) return;
                _written = true;
                _result = result;
                _detail = detail ?? "";
                _stopwatch.Stop();
                DateTimeOffset endedAt = DateTimeOffset.Now;
                var stages = new List<OperationStageRecord>(_stages.Count);
                foreach (StageState stage in _stages)
                {
                    // 操作收尾时仍未闭合的阶段（例如异常跳出的写入阶段）按整体结果闭合，
                    // 不能留下永远“进行中”的假象。
                    if (!stage.Ended.HasValue)
                    {
                        stage.Ended = endedAt;
                        stage.DurationMs = Math.Max(0,
                            (long)(endedAt - stage.Started).TotalMilliseconds);
                        stage.Result = result;
                    }
                    stages.Add(new OperationStageRecord
                    {
                        Name = stage.Name,
                        Started = stage.Started,
                        DurationMs = stage.DurationMs,
                        Result = stage.Result
                    });
                }
                entry = new OperationLogEntry
                {
                    OperationId = _operationId,
                    Timestamp = endedAt,
                    Command = _command,
                    Summary = _summary,
                    Result = _result,
                    Detail = _detail,
                    MachineCount = _machines.Count,
                    HasSeparateCounts = true,
                    CircuitCount = _circuits.Count,
                    PendingFrameHandles = _pendingFrameHandles.OrderBy(h => h, StringComparer.OrdinalIgnoreCase).ToArray(),
                    OutputPaths = _outputPaths.ToArray(),
                    DurationMs = _stopwatch.ElapsedMilliseconds,
                    ThreadId = _threadId,
                    Stages = stages,
                    TransactionResult = _transactionResult
                };
            }
            OperationLog.Append(entry);
        }

        /// <summary>
        /// using 结束仍未 Complete/Fail 时补一条成功记录（与 Cad/CommandBase 的约定一致：
        /// 成功路径显式 Complete，异常路径先 Fail 再抛出，这里只是兜底，保证操作不丢记录）。
        /// </summary>
        public void Dispose()
        {
            lock (_lock)
            {
                if (_written) return;
            }
            Finish("SUCCESS", null);
        }

        internal sealed class StageState
        {
            public string Name { get; set; } = "";
            public DateTimeOffset Started { get; set; }
            public DateTimeOffset? Ended { get; set; }
            public long DurationMs { get; set; }
            public string Result { get; set; } = "";
        }

        private sealed class StageHandle : IDisposable
        {
            private readonly OperationLogScope _scope;
            private readonly StageState _state;
            private bool _disposed;

            internal StageHandle(OperationLogScope scope, StageState state)
            {
                _scope = scope;
                _state = state;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _scope.EndStage(_state, OperationStageResult.Success);
            }
        }
    }
}
