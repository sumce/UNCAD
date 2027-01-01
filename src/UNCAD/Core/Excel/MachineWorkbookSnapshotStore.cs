using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UNCAD.Core.Text;

namespace UNCAD.Core.Excel
{
    /// <summary>Metadata for the last explicit machine-workbook refresh.</summary>
    internal sealed class MachineWorkbookSnapshotInfo
    {
        public string SourceKey { get; set; }
        public string SourceDisplay { get; set; }
        public string WorkbookHash { get; set; }
        public string RefreshedUtc { get; set; }
        public int RowCount { get; set; }
        // Independent from the last successful import time and content hash.
        internal string ReviewId { get; set; }
        internal bool RefreshIncomplete { get; set; }
        internal bool EmptyRefreshRejected { get; set; }
        internal const string EmptyRefreshHint =
            "刷新未得到有效回路，未替换快照。请检查机台 ID、回路名称和删除线后重新刷新。";
        public int MissingMachineIdRowCount { get; set; }
        public IReadOnlyList<int> MissingMachineIdRowNumbers { get; set; }
        /// <summary>D-056：同机台「同名且同上游编号」重复行提示（刷新时回填，不落库）。</summary>
        public IReadOnlyList<string> DuplicateCircuitKeyNotes { get; set; }

        internal bool IsSameSnapshot(MachineWorkbookSnapshotInfo other)
            => other != null && SourceKey == other.SourceKey && WorkbookHash == other.WorkbookHash
                && RefreshedUtc == other.RefreshedUtc && RowCount == other.RowCount
                && RefreshIncomplete == other.RefreshIncomplete
                && ReviewId == other.ReviewId && EmptyRefreshRejected == other.EmptyRefreshRejected;

        internal void EnsureReviewable()
        {
            if (RefreshIncomplete && !EmptyRefreshRejected)
                throw new InvalidDataException("台账刷新未确认完成或交付协调不可用。旧数据仅供查阅，请重新显式刷新并核对。");
            if (EmptyRefreshRejected)
                throw new InvalidDataException("旧快照已保留，暂停核对。" + EmptyRefreshHint);
        }

        internal string MissingMachineIdWarning
        {
            get
            {
                if (MissingMachineIdRowCount <= 0) return "";
                string rows = string.Join("、", (MissingMachineIdRowNumbers
                    ?? Array.Empty<int>()).Select(row =>
                        row.ToString(CultureInfo.InvariantCulture)));
                if (MissingMachineIdRowCount > (MissingMachineIdRowNumbers?.Count ?? 0))
                    rows += (rows.Length > 0 ? "、" : "") + "等";
                return "另有 " + MissingMachineIdRowCount
                    + " 行回路名称非空但 U_机台ID 为空，未导入（Excel 行 "
                    + rows + "）。请将在线表 U_ 列填充到新增回路行后重新刷新。";
            }
        }

        /// <summary>D-056：重复身份键告警文案（空串=无重复）。</summary>
        internal string DuplicateCircuitKeyWarning
            => (DuplicateCircuitKeyNotes == null || DuplicateCircuitKeyNotes.Count == 0)
                ? ""
                : string.Join(" ", DuplicateCircuitKeyNotes);
    }

    internal sealed class MachineWorkbookSnapshotChangedException : InvalidOperationException
    {
        internal MachineWorkbookSnapshotChangedException()
            : base("机台数据快照已刷新、隔离或移除，请关闭当前核对窗口并重新执行命令。") { }
    }

    /// <summary>
    /// Persists the parsed machine workbook in SQLite.  The XLSX is an input to
    /// a refresh only; command paths query this store and never inspect the source
    /// file or its current timestamp.
    /// </summary>
    internal sealed class MachineWorkbookSnapshotStore
    {
        private const string CreateSourcesSql = @"
CREATE TABLE IF NOT EXISTS machine_sources (
    source_key TEXT NOT NULL PRIMARY KEY,
    source_display TEXT NOT NULL,
    workbook_hash TEXT NOT NULL,
    refreshed_utc TEXT NOT NULL,
    row_count INTEGER NOT NULL,
    review_id TEXT NOT NULL DEFAULT '',
    empty_refresh INTEGER NOT NULL DEFAULT 0,
    review_epoch TEXT NOT NULL DEFAULT ''
)";

        private const string CreateRowsSql = @"
CREATE TABLE IF NOT EXISTS machine_rows (
    source_key TEXT NOT NULL,
    source_row INTEGER NOT NULL,
    machine_id TEXT NOT NULL,
    circuit_name TEXT NOT NULL,
    region TEXT NOT NULL,
    cable TEXT NOT NULL,
    fr TEXT NOT NULL,
    detail TEXT NOT NULL,
    batch TEXT NOT NULL,
    seq TEXT NOT NULL,
    dia TEXT NOT NULL,
    upstream_type TEXT NOT NULL,
    downstream_axis TEXT NOT NULL,
    upstream_axis TEXT NOT NULL,
    device_floor TEXT NOT NULL,
    panel_floor TEXT NOT NULL,
    facility_switch TEXT NOT NULL,
    cable_length TEXT NOT NULL DEFAULT '',
    sheet_name TEXT NOT NULL DEFAULT '',
    excel_row INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (source_key, source_row),
    FOREIGN KEY (source_key) REFERENCES machine_sources(source_key)
)";

        private const string CreateIdentityIndexSql = @"
CREATE INDEX IF NOT EXISTS idx_machine_rows_identity
ON machine_rows(source_key, machine_id COLLATE NOCASE, circuit_name)";

        private const string SelectColumns =
            "source_row, machine_id, circuit_name, region, cable, fr, detail, batch, seq, dia, "
            + "upstream_type, downstream_axis, upstream_axis, device_floor, panel_floor, facility_switch, cable_length, sheet_name, excel_row";

        private readonly string _databasePath;
        private readonly object _writeGate = new object();
        private readonly object _schemaGate = new object();
        private bool _schemaReady;

        // SQLite limits a prepared statement to a finite number of bound
        // parameters (999 on the Windows build shipped with AutoCAD 2022).
        // Keep room for the source key so large XSTS/XLAYOUT selections are
        // split into predictable, read-only batches.
        private const int MaxMachineIdsPerQuery = 900;

        internal static MachineWorkbookSnapshotStore Default { get; } =
            new MachineWorkbookSnapshotStore(DefaultPath());

        internal MachineWorkbookSnapshotStore(string databasePath)
        {
            if (string.IsNullOrWhiteSpace(databasePath))
                throw new ArgumentException("SQLite 数据库路径不能为空。", nameof(databasePath));
            _databasePath = Path.GetFullPath(databasePath);
        }

        internal string DatabasePath => _databasePath;

        // Only this live cache owner can issue one batch after a successful
        // explicit refresh. Cold readers and lower-level imports have no receipt.
        private readonly object _receiptGate = new object();
        private MachineWorkbookSnapshotInfo _receipt;
        private EventWaitHandle _stop;

        internal void ForgetReceipt(string key, MachineWorkbookSnapshotInfo observed = null)
        {
            lock (_receiptGate)
            {
                if (_receipt?.SourceKey != key || (observed != null && !ReferenceEquals(observed, _receipt)))
                    return;
                _receipt = null;
                _stop?.Dispose();
                _stop = null;
            }
        }

        internal void PublishReceipt(MachineWorkbookSnapshotInfo info, EventWaitHandle stop)
        {
            lock (_receiptGate)
            {
                _stop?.Dispose();
                _receipt = info;
                _stop = stop;
            }
        }

        internal bool CanReviewDelivery(MachineWorkbookSnapshotInfo info)
        {
            lock (_receiptGate)
            {
                if (_receipt == null || !_receipt.IsSameSnapshot(info)) return false;
                if (!(_stop?.WaitOne(0) ?? false)) return true;
                ForgetReceipt(info.SourceKey, _receipt);
                return false;
            }
        }

        internal void RevokeReview(MachineWorkbookSnapshotInfo info)
        {
            lock (_receiptGate)
                if (_receipt != null && _receipt.IsSameSnapshot(info)) ForgetReceipt(info.SourceKey, _receipt);
        }

        internal EventWaitHandle ClaimReceipt(MachineWorkbookSnapshotInfo info)
        {
            lock (_receiptGate)
            {
                if (_receipt == null || !_receipt.IsSameSnapshot(info))
                    throw new InvalidOperationException("本次 BOQ 交付没有可用的新刷新。请在本进程执行 U1DATA 或 U1SET 刷新成功后重新核对。");
                _receipt = null;
                var stop = _stop;
                _stop = null;
                return stop;
            }
        }

        internal WindowsSqliteConnection ProtectDelivery(MachineWorkbookSnapshotInfo expected)
        {
            if (!File.Exists(_databasePath)) throw new MachineWorkbookSnapshotChangedException();
            var connection = Open();
            try
            {
                connection.Execute("PRAGMA busy_timeout=0");
                connection.Execute("BEGIN IMMEDIATE");
                VerifyDelivery(connection, expected);
                return connection;
            }
            catch { connection.Dispose(); throw; }
        }

        internal void VerifyDelivery(WindowsSqliteConnection connection, MachineWorkbookSnapshotInfo expected)
        {
            var current = ReadSnapshotInfo(connection, expected.SourceKey, ownsAdmission: true);
            EnsureSameSnapshot(expected, current);
            current.EnsureReviewable();
        }

        internal MachineWorkbookSnapshotInfo RefreshFromFile(string source,
            string workbookPath)
        {
            if (string.IsNullOrWhiteSpace(workbookPath))
                throw new ArgumentException("机台数据 Excel 路径不能为空。", nameof(workbookPath));
            if (!File.Exists(workbookPath))
                throw new FileNotFoundException("机台数据 Excel 不存在。", workbookPath);

            // Parse completely before starting the write transaction.  Hashing both sides
            // prevents a workbook being saved halfway through the parse from
            // producing a snapshot whose rows and metadata describe different
            // versions. An invalid or unstable workbook cannot remove the last
            // valid snapshot.
            string key = SourceKey(source);
            var epoch = new MachineReviewEpoch(_databasePath, key);
            string observed = epoch.Read(out _);
            string local = epoch.LocalStop;
            var database = ObserveRejection(key);
            string beforeHash = HashFile(workbookPath);
            MachineWorkbookReadResult read =
                ExcelMachineReader.ReadRowsWithDiagnostics(workbookPath);
            string afterHash = HashFile(workbookPath);
            if (!string.Equals(beforeHash, afterHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("机台数据 Excel 在读取期间发生变化，请保存完成后重新点击“刷新”。");
            return Replace(source, read.Rows, afterHash, epoch, observed, local, database, read);
        }

        internal MachineWorkbookSnapshotInfo RefreshRows(string source,
            IEnumerable<MachineRow> rows, string workbookHash = "")
        {
            string key = SourceKey(source);
            var epoch = new MachineReviewEpoch(_databasePath, key);
            string observed = epoch.Read(out _);
            string local = epoch.LocalStop;
            var database = ObserveRejection(key);
            List<MachineRow> snapshot = (rows ?? Enumerable.Empty<MachineRow>())
                .Where(row => row != null).Select(Clone).ToList();
            return Replace(source, snapshot, workbookHash ?? "", epoch, observed, local, database);
        }

        internal bool HasSnapshot(string source)
            => TryGetSnapshot(source, out _);

        internal bool TryGetSnapshot(string source,
            out MachineWorkbookSnapshotInfo info)
        {
            info = ReadHeader(source, includeAliases: false)?.Info;
            return info != null;
        }

        // Observe only the receipt in scope before I/O. An old window failing
        // late must never clear a newer refresh published during that read.
        private T ReadForReview<T>(string key, MachineWorkbookSnapshotInfo expected,
            Func<T> read, Func<T, MachineWorkbookSnapshotInfo> header = null)
        {
            MachineWorkbookSnapshotInfo observed;
            lock (_receiptGate)
                observed = _receipt?.SourceKey == key &&
                    (expected == null || _receipt.IsSameSnapshot(expected)) ? _receipt : null;
            if (observed == null) return read();

            try
            {
                T result = read();
                if (header != null && !observed.IsSameSnapshot(header(result)))
                    ForgetReceipt(key, observed);
                return result;
            }
            catch
            {
                ForgetReceipt(key, observed);
                throw;
            }
        }

        // Read the header and all distinct raw ID spellings in one short read
        // transaction. Only ID strings are loaded; circuit rows stay on demand.
        internal MachineWorkbookSnapshotInfo ReadSnapshotHeader(string source,
            out List<string> aliases)
        {
            SnapshotHeader header = ReadHeader(source, includeAliases: true);
            aliases = header?.Aliases ?? new List<string>();
            return header?.Info;
        }

        private SnapshotHeader ReadHeader(string source, bool includeAliases)
        {
            string key = SourceKey(source);
            return ReadForReview(key, null, () =>
            {
                if (!File.Exists(_databasePath)) return null;
                using (WindowsSqliteConnection connection = Open())
                {
                    EnsureSchema(connection);
                    return includeAliases
                        ? ReadTransaction(connection, () => ReadHeaderAndAliases(connection, key))
                        : new SnapshotHeader { Info = ReadSnapshotInfo(connection, key) };
                }
            }, header => header?.Info);
        }

        private sealed class SnapshotHeader
        {
            internal MachineWorkbookSnapshotInfo Info;
            internal List<string> Aliases;

        }

        private SnapshotHeader ReadHeaderAndAliases(
            WindowsSqliteConnection connection, string key)
            => new SnapshotHeader
            {
                Info = ReadSnapshotInfo(connection, key),
                Aliases = ReadMachineAliases(connection, key)
            };

        private MachineWorkbookSnapshotInfo ReadSnapshotInfo(
            WindowsSqliteConnection connection, string key, bool ownsAdmission = false)
        {
            using (WindowsSqliteStatement statement = connection.Prepare(
                "SELECT source_key, source_display, workbook_hash, refreshed_utc, row_count, "
                + "review_id, empty_refresh, review_epoch FROM machine_sources WHERE source_key = ?"))
            {
                statement.Bind(1, key);
                int code = statement.Step();
                if (code == WindowsSqliteConnection.SqliteDone) return null;
                statement.CheckStep(code);
                var info = ReadInfo(statement);
                new MachineReviewEpoch(_databasePath, key).Check(info, statement.Text(7));
                if (!ownsAdmission)
                {
                    info.RefreshIncomplete = MachineRefreshAdmission.Suspended(_databasePath, key,
                        out string readyReview);
                    // Legacy snapshots without an intent remain readable. Only
                    // an exact Ready marker can preserve a live, unclaimed receipt.
                    if (readyReview != info.ReviewId)
                    {
                        lock (_receiptGate)
                            if (_receipt?.ReviewId == info.ReviewId) ForgetReceipt(key, _receipt);
                    }
                }
                return info;
            }
        }

        private static List<string> ReadMachineAliases(
            WindowsSqliteConnection connection, string key)
        {
            var result = new List<string>();
            using (WindowsSqliteStatement statement = connection.Prepare(
                "SELECT machine_id FROM machine_rows WHERE source_key = ? "
                + "GROUP BY machine_id COLLATE BINARY ORDER BY machine_id COLLATE NOCASE, MIN(source_row)"))
            {
                statement.Bind(1, key);
                while (true)
                {
                    int code = statement.Step();
                    if (code == WindowsSqliteConnection.SqliteDone) break;
                    statement.CheckStep(code);
                    string value = statement.Text(0);
                    if (!string.IsNullOrWhiteSpace(value)) result.Add(value);
                }
            }
            return result;
        }

        internal List<string> ReadMachineIds(string source)
        {
            ReadSnapshotHeader(source, out List<string> aliases);
            return DisplayMachineIds(aliases);
        }

        internal static List<string> DisplayMachineIds(IEnumerable<string> aliases)
            => aliases.Select(value => value.Trim())
                .GroupBy(IdentityTextNormalizer.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToList();

        private static T ReadTransaction<T>(WindowsSqliteConnection connection, Func<T> read)
        {
            connection.Execute("BEGIN");
            try
            {
                T result = read();
                connection.Execute("COMMIT");
                return result;
            }
            catch
            {
                TryRollback(connection);
                throw;
            }
        }

        private static void EnsureSameSnapshot(MachineWorkbookSnapshotInfo expected,
            MachineWorkbookSnapshotInfo current)
        {
            if (expected == null) return;
            if (!expected.IsSameSnapshot(current))
                throw new MachineWorkbookSnapshotChangedException();
        }

        internal void ValidateSnapshot(string source, MachineWorkbookSnapshotInfo expected)
        {
            TryGetSnapshot(source, out MachineWorkbookSnapshotInfo current);
            EnsureSameSnapshot(expected, current);
        }

        internal List<MachineRow> FindRows(string source, string keyword,
            MachineWorkbookSnapshotInfo expected = null, IReadOnlyList<string> aliases = null)
        {
            string key = SourceKey(source);
            string value = (keyword ?? "").Trim();
            if (value.Length == 0) return new List<MachineRow>();
            return ReadForReview(key, expected, () =>
            {
                if (!File.Exists(_databasePath))
                {
                    EnsureSameSnapshot(expected, null);
                    return new List<MachineRow>();
                }

                using (WindowsSqliteConnection connection = Open())
                {
                    EnsureSchema(connection);
                    return ReadTransaction(connection, () =>
                    {
                        if (expected != null)
                            EnsureSameSnapshot(expected, ReadSnapshotInfo(connection, key));
                        var wanted = new HashSet<string>(IdentityTextNormalizer.Comparer) { value };
                        List<MachineRow> rows = ReadMatchingMachines(connection, key, wanted,
                            aliases ?? ReadMachineAliases(connection, key));
                        if (rows.Count > 0) return rows;

                        // A circuit-name search is the uncommon fallback. Apply the
                        // same Core comparison to every candidate; a partial LIKE
                        // hit cannot hide another normalized match.
                        return QueryRows(connection, "SELECT " + SelectColumns
                            + " FROM machine_rows WHERE source_key = ? ORDER BY source_row", key)
                            .Where(row => IdentityTextNormalizer.Contains(row.CircuitName, value))
                            .ToList();
                    });
                }
            });
        }

        // 完整性核对传入已读取的快照，在取行的同一事务内校验。历史原始数据仍可读取。
        internal List<MachineRow> ReadRowsForMachines(string source,
            IEnumerable<string> machineIds, MachineWorkbookSnapshotInfo expected = null)
        {
            expected?.EnsureReviewable();
            string key = SourceKey(source);
            var wanted = new HashSet<string>((machineIds ?? Enumerable.Empty<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id)), IdentityTextNormalizer.Comparer);
            return ReadForReview(key, expected, () =>
            {
                if (!File.Exists(_databasePath))
                {
                    EnsureSameSnapshot(expected, null);
                    return new List<MachineRow>();
                }
                if (wanted.Count == 0 && expected == null) return new List<MachineRow>();

                using (WindowsSqliteConnection connection = Open())
                {
                    EnsureSchema(connection);
                    return ReadTransaction(connection, () =>
                    {
                        if (expected != null)
                            EnsureSameSnapshot(expected, ReadSnapshotInfo(connection, key));
                        if (wanted.Count == 0) return new List<MachineRow>();
                        return ReadMatchingMachines(connection, key, wanted, ReadMachineAliases(connection, key));
                    });
                }
            });
        }

        private static List<MachineRow> ReadMatchingMachines(
            WindowsSqliteConnection connection, string key, HashSet<string> wanted,
            IEnumerable<string> aliases)
        {
            // Expand normalized IDs to every stored spelling before indexed SQL
            // queries. SQLite NOCASE is ASCII-only; raw aliases also cover .NET
            // Unicode case comparisons and internal/edge whitespace.
            List<string> ids = aliases.Where(wanted.Contains).ToList();
            var result = new List<MachineRow>();
            for (int offset = 0; offset < ids.Count; offset += MaxMachineIdsPerQuery)
            {
                List<string> batch = ids.Skip(offset).Take(MaxMachineIdsPerQuery).ToList();
                string placeholders = string.Join(",", batch.Select(_ => "?"));
                using (WindowsSqliteStatement statement = connection.Prepare(
                    "SELECT " + SelectColumns + " FROM machine_rows WHERE source_key = ? "
                    + "AND machine_id COLLATE NOCASE IN (" + placeholders + ")"))
                {
                    statement.Bind(1, key);
                    for (int index = 0; index < batch.Count; index++)
                        statement.Bind(index + 2, batch[index]);
                    result.AddRange(ReadRows(statement));
                }
            }
            // Case aliases can overlap across SQL batches. Deduplicate only the
            // same physical source row, never distinct circuit rows.
            return result.Where(row => wanted.Contains(row.MachineId))
                .GroupBy(row => row.SourceRow).Select(group => group.First())
                .OrderBy(row => row.SourceRow).ToList();
        }

        internal List<MachineRow> ReadAllRows(string source)
        {
            string key = SourceKey(source);
            if (!File.Exists(_databasePath)) return new List<MachineRow>();
            using (WindowsSqliteConnection connection = Open())
            {
                EnsureSchema(connection);
                using (WindowsSqliteStatement statement = connection.Prepare(
                    "SELECT " + SelectColumns + " FROM machine_rows "
                    + "WHERE source_key = ? ORDER BY source_row"))
                {
                    statement.Bind(1, key);
                    return ReadRows(statement);
                }
            }
        }

        internal void Remove(string source)
        {
            if (!File.Exists(_databasePath)) return;
            string key = SourceKey(source);
            lock (_writeGate)
            using (WindowsSqliteConnection connection = Open())
            {
                EnsureSchema(connection);
                connection.Execute("BEGIN IMMEDIATE");
                try
                {
                    using (WindowsSqliteStatement statement = connection.Prepare(
                        "DELETE FROM machine_rows WHERE source_key = ?"))
                    {
                        statement.Bind(1, key);
                        StepDone(statement);
                    }
                    using (WindowsSqliteStatement statement = connection.Prepare(
                        "DELETE FROM machine_sources WHERE source_key = ?"))
                    {
                        statement.Bind(1, key);
                        StepDone(statement);
                    }
                    connection.Execute("COMMIT");
                }
                catch
                {
                    TryRollback(connection);
                    throw;
                }
            }
        }

        internal static string NormalizeSource(string source)
        {
            string value = (source ?? "").Trim();
            if (value.Length == 0)
                throw new ArgumentException("机台数据源不能为空。", nameof(source));
            if (Uri.TryCreate(value, UriKind.Absolute, out Uri uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return new UriBuilder(uri) { Fragment = "" }.Uri.AbsoluteUri;
            }
            string path = Path.GetFullPath(value).TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return path.ToUpperInvariant();
        }

        internal static string SourceKey(string source)
        {
            string normalized = NormalizeSource(source);
            using (SHA256 sha = SHA256.Create())
            {
                byte[] bytes = Encoding.UTF8.GetBytes(normalized);
                return BitConverter.ToString(sha.ComputeHash(bytes))
                    .Replace("-", "").ToLowerInvariant();
            }
        }

        // Read only. Starting schema migration here could block BEFORE we
        // discover the empty input and revoke via the independent record.
        private (string Id, Exception Error) ObserveRejection(string key)
        {
            if (!File.Exists(_databasePath)) return (null, null);
            try
            {
                using (var connection = Open())
                    return (HasColumn(connection, "machine_sources", "empty_refresh")
                        ? ReadRejectedId(connection, key) : null, null);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is IOException)
            {
                // Still detect empty data. Never approve good rows on a failed observation.
                return (null, ex);
            }
        }

        private static string ReadRejectedId(WindowsSqliteConnection connection, string key)
        {
            using (var query = connection.Prepare(
                "SELECT review_id FROM machine_sources WHERE source_key = ? AND empty_refresh = 1"))
            {
                query.Bind(1, key);
                int step = query.Step();
                if (step == WindowsSqliteConnection.SqliteDone) return null;
                query.CheckStep(step);
                return query.Text(0);
            }
        }

        private MachineWorkbookSnapshotInfo Replace(string source,
            IList<MachineRow> rows, string workbookHash, MachineReviewEpoch epoch,
            string observed, string local, (string Id, Exception Error) database,
            MachineWorkbookReadResult read = null)
        {
            string normalized = NormalizeSource(source);
            string key = SourceKey(normalized);
            var info = new MachineWorkbookSnapshotInfo
            {
                SourceKey = key,
                SourceDisplay = (source ?? "").Trim(),
                WorkbookHash = workbookHash ?? "",
                RefreshedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                RowCount = rows.Count,
                ReviewId = Guid.NewGuid().ToString("N"),
                MissingMachineIdRowCount = read?.MissingMachineIdRowCount ?? 0,
                MissingMachineIdRowNumbers = read?.MissingMachineIdRowNumbers,
                DuplicateCircuitKeyNotes = read?.DuplicateCircuitKeyNotes
            };
            if (rows.Count == 0)
            {
                RejectEmptyRefresh(key, info.ReviewId, epoch);
                throw new InvalidDataException(MachineWorkbookSnapshotInfo.EmptyRefreshHint
                    + info.MissingMachineIdWarning);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_databasePath));
            if (database.Error != null)
                throw new IOException("采集前无法核实台账隔离状态，请重新刷新。", database.Error);
            string generation = epoch.Prepare(observed);

            lock (_writeGate)
            using (WindowsSqliteConnection connection = Open())
            {
                EnsureSchema(connection);
                connection.Execute("BEGIN IMMEDIATE");
                try
                {
                    // SQLite can be the only successful rejection write. A later
                    // rejection must survive this replacement even in that case.
                    string rejected = ReadRejectedId(connection, key);
                    if (rejected != null && rejected != database.Id)
                    {
                        info.EmptyRefreshRejected = true;
                        info.ReviewId = rejected;
                    }
                    using (WindowsSqliteStatement deleteRows = connection.Prepare(
                        "DELETE FROM machine_rows WHERE source_key = ?"))
                    {
                        deleteRows.Bind(1, key);
                        StepDone(deleteRows);
                    }
                    using (WindowsSqliteStatement deleteSource = connection.Prepare(
                        "DELETE FROM machine_sources WHERE source_key = ?"))
                    {
                        deleteSource.Bind(1, key);
                        StepDone(deleteSource);
                    }
                    using (WindowsSqliteStatement insertSource = connection.Prepare(
                        "INSERT INTO machine_sources(source_key, source_display, workbook_hash, "
                        + "refreshed_utc, row_count, review_id, review_epoch, empty_refresh) VALUES (?, ?, ?, ?, ?, ?, ?, ?)"))
                    {
                        insertSource.Bind(1, key);
                        insertSource.Bind(2, info.SourceDisplay);
                        insertSource.Bind(3, info.WorkbookHash);
                        insertSource.Bind(4, info.RefreshedUtc);
                        insertSource.Bind(5, info.RowCount);
                        insertSource.Bind(6, info.ReviewId);
                        insertSource.Bind(7, generation);
                        insertSource.Bind(8, info.EmptyRefreshRejected ? 1 : 0);
                        StepDone(insertSource);
                    }

                    using (WindowsSqliteStatement insert = connection.Prepare(
                        "INSERT INTO machine_rows(source_key, source_row, machine_id, "
                        + "circuit_name, region, cable, fr, detail, batch, seq, dia, upstream_type, "
                        + "downstream_axis, upstream_axis, device_floor, panel_floor, facility_switch, cable_length, "
                        + "sheet_name, excel_row) "
                        + "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)"))
                    {
                        for (int index = 0; index < rows.Count; index++)
                        {
                            MachineRow row = rows[index] ?? new MachineRow();
                            insert.Bind(1, key);
                            insert.Bind(2, index);
                            insert.Bind(3, row.MachineId);
                            insert.Bind(4, row.CircuitName);
                            insert.Bind(5, row.Region);
                            insert.Bind(6, row.Cable);
                            insert.Bind(7, row.Fr);
                            insert.Bind(8, row.Detail);
                            insert.Bind(9, row.Batch);
                            insert.Bind(10, row.Seq);
                            insert.Bind(11, row.Dia);
                            insert.Bind(12, row.Next);
                            insert.Bind(13, row.DownstreamAxis);
                            insert.Bind(14, row.UpstreamAxis);
                            insert.Bind(15, row.DeviceFloor);
                            insert.Bind(16, row.PanelFloor);
                            insert.Bind(17, row.FacilitySwitch);
                            insert.Bind(18, row.CableLength);
                            insert.Bind(19, row.SheetName);
                            insert.Bind(20, row.ExcelRow);
                            StepDone(insert);
                            insert.Reset();
                        }
                    }
                    connection.Execute("COMMIT");
                }
                catch
                {
                    TryRollback(connection);
                    throw;
                }
            }
            // Keep concurrent good rows, but never acknowledge a rejection
            // that happened while these rows were being collected or committed.
            epoch.Recover(local);
            epoch.Check(info, generation);
            return info;
        }

        private void RejectEmptyRefresh(string key, string reviewId, MachineReviewEpoch epoch)
        {
            if (!File.Exists(_databasePath)) return;
            Exception recordFailure = null;
            Exception fallbackWarning = null;
            try { fallbackWarning = epoch.Revoke(reviewId); }
            catch (Exception ex) { recordFailure = ex; }
            try { MarkRejectedInDatabase(key, reviewId); }
            catch (Exception dbFailure)
            {
                if (fallbackWarning != null)
                    throw new InvalidDataException(MachineWorkbookSnapshotInfo.EmptyRefreshHint
                        + " 已写备用隔离记录，主库隔离失败：" + dbFailure.Message
                        + " 主记录故障：" + fallbackWarning.Message,
                        new AggregateException(dbFailure, fallbackWarning));
                if (recordFailure == null)
                    throw new InvalidDataException(MachineWorkbookSnapshotInfo.EmptyRefreshHint
                        + " 已写隔离记录，主库隔离失败：" + dbFailure.Message, dbFailure);
                epoch.Pause(reviewId);
                throw new InvalidDataException(MachineWorkbookSnapshotInfo.EmptyRefreshHint
                    + " 隔离未能落盘，其他进程可能仍使用旧快照。请停止所有进程的提交并重新刷新。"
                    + dbFailure.Message + " " + recordFailure.Message,
                    new AggregateException(dbFailure, recordFailure));
            }
            if (fallbackWarning != null)
                throw new InvalidDataException(MachineWorkbookSnapshotInfo.EmptyRefreshHint
                    + " 已写备用记录并隔离主库，主记录故障：" + fallbackWarning.Message, fallbackWarning);
            if (recordFailure != null)
                throw new InvalidDataException(MachineWorkbookSnapshotInfo.EmptyRefreshHint
                    + " 主库已隔离，独立记录写入失败：" + recordFailure.Message, recordFailure);
        }

        // Keep the existing SQLite barrier too, without changing good rows or import metadata.
        private void MarkRejectedInDatabase(string key, string reviewId)
        {
            lock (_writeGate)
            using (WindowsSqliteConnection connection = Open())
            {
                EnsureSchema(connection);
                using (WindowsSqliteStatement update = connection.Prepare(
                    "UPDATE machine_sources SET review_id = ?, empty_refresh = 1 WHERE source_key = ?"))
                {
                    update.Bind(1, reviewId);
                    update.Bind(2, key);
                    StepDone(update);
                }
            }
        }

        private WindowsSqliteConnection Open()
        {
            try { return new WindowsSqliteConnection(_databasePath); }
            catch (InvalidOperationException) { throw; }
            catch (Exception ex)
            {
                throw new IOException("无法打开机台数据 SQLite 缓存。", ex);
            }
        }

        private void EnsureSchema(WindowsSqliteConnection connection)
        {
            if (_schemaReady) return;
            lock (_schemaGate)
            {
                if (_schemaReady) return;
                // Serialize the check/ALTER sequence across stores and CAD processes.
                connection.Execute("BEGIN IMMEDIATE");
                try
                {
                    connection.Execute(CreateSourcesSql);
                    EnsureColumn(connection, "machine_sources", "review_id", "TEXT NOT NULL DEFAULT ''");
                    EnsureColumn(connection, "machine_sources", "empty_refresh", "INTEGER NOT NULL DEFAULT 0");
                    EnsureColumn(connection, "machine_sources", "review_epoch", "TEXT NOT NULL DEFAULT ''");
                    connection.Execute(CreateRowsSql);
                    // Existing users may have a SQLite snapshot from an earlier
                    // release. CREATE TABLE IF NOT EXISTS does not alter that table,
                    // so add the new optional metadata column in place and preserve
                    // all previously refreshed rows.
                    EnsureColumn(connection, "machine_rows", "batch",
                        "TEXT NOT NULL DEFAULT ''");
                    EnsureColumn(connection, "machine_rows", "cable_length",
                        "TEXT NOT NULL DEFAULT ''");
                    EnsureColumn(connection, "machine_rows", "sheet_name",
                        "TEXT NOT NULL DEFAULT ''");
                    EnsureColumn(connection, "machine_rows", "excel_row",
                        "INTEGER NOT NULL DEFAULT 0");
                    connection.Execute(CreateIdentityIndexSql);
                    connection.Execute("COMMIT");
                }
                catch
                {
                    TryRollback(connection);
                    throw;
                }
                _schemaReady = true;
            }
        }

        private static void EnsureColumn(WindowsSqliteConnection connection,
            string table, string column, string definition)
        {
            if (!HasColumn(connection, table, column))
                connection.Execute("ALTER TABLE " + table + " ADD COLUMN "
                    + column + " " + definition);
        }

        private static bool HasColumn(WindowsSqliteConnection connection, string table, string column)
        {
            using (WindowsSqliteStatement statement = connection.Prepare(
                "PRAGMA table_info(" + table + ")"))
            {
                while (true)
                {
                    int result = statement.Step();
                    if (result == WindowsSqliteConnection.SqliteDone) break;
                    statement.CheckStep(result);
                    if (string.Equals(statement.Text(1), column,
                        StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private static List<MachineRow> QueryRows(WindowsSqliteConnection connection,
            string sql, params string[] values)
        {
            using (WindowsSqliteStatement statement = connection.Prepare(sql))
            {
                for (int index = 0; index < values.Length; index++)
                    statement.Bind(index + 1, values[index]);
                return ReadRows(statement);
            }
        }

        private static List<MachineRow> ReadRows(WindowsSqliteStatement statement)
        {
            var result = new List<MachineRow>();
            while (true)
            {
                int resultCode = statement.Step();
                if (resultCode == WindowsSqliteConnection.SqliteDone) break;
                statement.CheckStep(resultCode);
                result.Add(new MachineRow
                {
                    SourceRow = (int)statement.Int64(0),
                    MachineId = statement.Text(1),
                    CircuitName = statement.Text(2),
                    Region = statement.Text(3),
                    Cable = statement.Text(4),
                    Fr = statement.Text(5),
                    Detail = statement.Text(6),
                    Batch = statement.Text(7),
                    Seq = statement.Text(8),
                    Dia = statement.Text(9),
                    Next = statement.Text(10),
                    DownstreamAxis = statement.Text(11),
                    UpstreamAxis = statement.Text(12),
                    DeviceFloor = statement.Text(13),
                    PanelFloor = statement.Text(14),
                    FacilitySwitch = statement.Text(15),
                    CableLength = statement.Text(16),
                    SheetName = statement.Text(17),
                    ExcelRow = (int)statement.Int64(18)
                });
            }
            return result;
        }

        private static MachineWorkbookSnapshotInfo ReadInfo(WindowsSqliteStatement statement)
            => new MachineWorkbookSnapshotInfo
            {
                SourceKey = statement.Text(0),
                SourceDisplay = statement.Text(1),
                WorkbookHash = statement.Text(2),
                RefreshedUtc = statement.Text(3),
                RowCount = (int)statement.Int64(4),
                ReviewId = statement.Text(5),
                EmptyRefreshRejected = statement.Int64(6) != 0
            };

        private static void StepDone(WindowsSqliteStatement statement)
        {
            int result = statement.Step();
            if (result == WindowsSqliteConnection.SqliteDone) return;
            statement.CheckStep(result);
            throw new InvalidOperationException("SQLite 写入未完成。");
        }

        private static void TryRollback(WindowsSqliteConnection connection)
        {
            try { connection.Execute("ROLLBACK"); }
            catch { }
        }

        private static string HashFile(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            {
                return BitConverter.ToString(sha.ComputeHash(stream))
                    .Replace("-", "").ToLowerInvariant();
            }
        }

        internal static MachineRow Clone(MachineRow source)
            => new MachineRow
            {
                SourceRow = source?.SourceRow ?? 0,
                SheetName = source?.SheetName ?? "",
                ExcelRow = source?.ExcelRow ?? 0,
                Region = source?.Region ?? "",
                MachineId = source?.MachineId ?? "",
                CircuitName = source?.CircuitName ?? "",
                Batch = source?.Batch ?? "",
                Cable = source?.Cable ?? "",
                Fr = source?.Fr ?? "",
                Detail = source?.Detail ?? "",
                Seq = source?.Seq ?? "",
                Dia = source?.Dia ?? "",
                Next = source?.Next ?? "",
                DownstreamAxis = source?.DownstreamAxis ?? "",
                UpstreamAxis = source?.UpstreamAxis ?? "",
                DeviceFloor = source?.DeviceFloor ?? "",
                PanelFloor = source?.PanelFloor ?? "",
                FacilitySwitch = source?.FacilitySwitch ?? "",
                CableLength = source?.CableLength ?? ""
            };

        private static string DefaultPath()
        {
            string root = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(root))
                root = Path.GetTempPath();
            return Path.Combine(root, "UNCAD", "cache", "machine-data.db");
        }
    }
}
