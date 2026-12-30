using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace UNCAD.Core.Excel
{
    /// <summary>选择同批两份 Excel 中的任意一份。只配对同目录同前缀的另一份，不能跨版本拼表。</summary>
    internal sealed class UpstreamPositionFiles
    {
        private const string Panels = "I-Line盘位索引.xlsx";
        private const string Ports = "母线插接口分层台账.xlsx";
        internal UpstreamPositionFiles(string file)
        {
            string suffix = new[] { Panels, Ports }.FirstOrDefault(s =>
                file?.EndsWith(s, StringComparison.OrdinalIgnoreCase) == true);
            if (suffix == null) throw new InvalidDataException(
                "请选择 I-Line盘位索引.xlsx 或 母线插接口分层台账.xlsx，保留两份文件的相同前缀。");
            string prefix = file.Substring(0, file.Length - suffix.Length);
            PanelPath = prefix + Panels;
            PortPath = prefix + Ports;
        }
        internal string PanelPath { get; }
        internal string PortPath { get; }
    }

    internal sealed class UpstreamPositionInfo
    {
        internal string PanelPath;
        internal int Upper;
        internal int Lower;
        internal int Panels;
        internal int Ports;
        internal bool Enabled;
        internal string Refreshed;
    }

    /// <summary>
    /// 按机台来源隔离本地定位快照。导入独立于机台刷新，写事务只覆盖完整验过的两份表。
    /// U1U 只打开已存在的本地库，每批保留同一读视图，按编号点查。
    /// </summary>
    internal sealed class UpstreamPositionStore
    {
        private readonly string _directory;
        internal static UpstreamPositionStore Default { get; } = new UpstreamPositionStore(
            Path.GetDirectoryName(MachineWorkbookSnapshotStore.Default.DatabasePath));

        internal UpstreamPositionStore(string directory) => _directory = directory;

        private string FileFor(string machineSource)
            => Path.Combine(_directory, "positions-" + MachineWorkbookSnapshotStore.SourceKey(machineSource) + ".db");

        internal UpstreamPositionSession Open(string machineSource, bool allowBundled = false)
        {
            if (string.IsNullOrWhiteSpace(machineSource)) return allowBundled ? UpstreamPositionSession.Bundled() : null;
            string path = FileFor(machineSource);
            // 已导入的库即使停用或没有命中也不掺入另一张底图。
            if (!File.Exists(path)) return allowBundled ? UpstreamPositionSession.Bundled() : null;
            var db = new WindowsSqliteConnection(path);
            try { return new UpstreamPositionSession(db); }
            catch { db.Dispose(); throw; }
        }

        internal UpstreamPositionInfo Status(string machineSource)
        {
            using var session = Open(machineSource);
            return session?.Info;
        }

        internal void SetEnabled(string machineSource, bool enabled)
        {
            string path = FileFor(machineSource);
            if (!File.Exists(path)) throw new FileNotFoundException("请先导入定位表。");
            using var db = new WindowsSqliteConnection(path);
            db.Execute("UPDATE position_info SET enabled=" + (enabled ? "1" : "0"));
        }

        internal void Import(string machineSource, UpstreamPositionFiles files, int upper, int lower)
        {
            if (string.IsNullOrWhiteSpace(machineSource)) throw new InvalidOperationException("请先选择机台台账。");
            foreach (string file in new[] { files.PanelPath, files.PortPath })
                if (!File.Exists(file)) throw new FileNotFoundException("同目录未找到 " + Path.GetFileName(file));
            string p = MachineWorkbookSnapshotStore.HashFile(files.PanelPath);
            string b = MachineWorkbookSnapshotStore.HashFile(files.PortPath);
            var panels = UpstreamPositionWorkbook.Read(files.PanelPath, false, upper, lower);
            var ports = UpstreamPositionWorkbook.Read(files.PortPath, true, upper, lower);
            if (p != MachineWorkbookSnapshotStore.HashFile(files.PanelPath)
                || b != MachineWorkbookSnapshotStore.HashFile(files.PortPath))
                throw new IOException("读取时定位表已变化，请保存后重试。");

            Directory.CreateDirectory(_directory);
            using var db = new WindowsSqliteConnection(FileFor(machineSource));
            db.Execute("PRAGMA journal_mode=WAL");
            db.Execute("BEGIN IMMEDIATE");
            // 任何异常都由连接释放时回滚，保留原快照和启用状态。
            db.Execute(@"CREATE TABLE IF NOT EXISTS position_info (
                panel_path TEXT, upper_floor INTEGER, lower_floor INTEGER, panels INTEGER,
                ports INTEGER, enabled INTEGER, refreshed TEXT)");
            db.Execute(@"CREATE TABLE IF NOT EXISTS positions (
                id TEXT PRIMARY KEY, is_port INTEGER, reference TEXT, floor_no INTEGER,
                axis TEXT, dx TEXT, dy TEXT, bl TEXT, evidence TEXT, note TEXT, row_no INTEGER)");
            db.Execute("DELETE FROM position_info");
            db.Execute("DELETE FROM positions");
            using (var insert = db.Prepare("INSERT INTO positions VALUES (?,?,?,?,?,?,?,?,?,?,?)"))
                foreach (UpstreamPositionRow row in panels.Concat(ports))
                {
                    insert.Bind(1, row.Key);
                    insert.Bind(2, row.IsPort ? 1 : 0);
                    insert.Bind(3, row.Reference);
                    insert.Bind(4, row.Floor);
                    insert.Bind(5, row.Axis);
                    insert.Bind(6, row.X.ToString("R", CultureInfo.InvariantCulture));
                    insert.Bind(7, row.Y.ToString("R", CultureInfo.InvariantCulture));
                    insert.Bind(8, row.BlMetres?.ToString("R", CultureInfo.InvariantCulture) ?? "");
                    insert.Bind(9, row.Evidence);
                    insert.Bind(10, row.Note);
                    insert.Bind(11, row.Row);
                    insert.CheckStep(insert.Step());
                    insert.Reset();
                }
            using (var put = db.Prepare("INSERT INTO position_info VALUES (?,?,?,?,?,1,?)"))
            {
                put.Bind(1, files.PanelPath);
                put.Bind(2, upper);
                put.Bind(3, lower);
                put.Bind(4, panels.Count);
                put.Bind(5, ports.Count);
                put.Bind(6, DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
                put.CheckStep(put.Step());
            }
            db.Execute("COMMIT");
        }
    }

    internal sealed class UpstreamPositionSession : IDisposable
    {
        private readonly WindowsSqliteConnection _db;
        private readonly Dictionary<string, UpstreamPositionRow> _loaded =
            new Dictionary<string, UpstreamPositionRow>(StringComparer.Ordinal);

        internal static UpstreamPositionSession Bundled()
            => FabReference.Available ? new UpstreamPositionSession() : null;

        private UpstreamPositionSession()
        {
            Info = new UpstreamPositionInfo
            {
                Upper = 2, Lower = 1, Panels = FabReference.Panels, Ports = FabReference.Ports,
                Enabled = true, PanelPath = "内置 FAB 定位库"
            };
        }

        internal UpstreamPositionSession(WindowsSqliteConnection db)
        {
            _db = db;
            db.Execute("PRAGMA query_only=ON");
            db.Execute("BEGIN");
            using var meta = db.Prepare(
                "SELECT panel_path,upper_floor,lower_floor,panels,ports,enabled,refreshed FROM position_info");
            int result = meta.Step();
            meta.CheckStep(result);
            if (result == WindowsSqliteConnection.SqliteRow)
                Info = new UpstreamPositionInfo
                {
                    PanelPath = meta.Text(0), Upper = (int)meta.Int64(1), Lower = (int)meta.Int64(2),
                    Panels = (int)meta.Int64(3), Ports = (int)meta.Int64(4),
                    Enabled = meta.Int64(5) == 1, Refreshed = meta.Text(6)
                };
        }

        internal UpstreamPositionInfo Info { get; }
        internal UpstreamPositionRow Find(string key)
        {
            if (Info?.Enabled != true || string.IsNullOrEmpty(key)) return null;
            if (_db == null) return FabReference.Find(key);
            if (_loaded.TryGetValue(key, out var hit)) return hit;
            using var lookup = _db.Prepare(@"SELECT is_port,reference,floor_no,axis,dx,dy,bl,evidence,note,row_no
                FROM positions WHERE id=?");
            lookup.Bind(1, key);
            int result = lookup.Step();
            lookup.CheckStep(result);
            if (result == WindowsSqliteConnection.SqliteRow)
            {
                double Number(int column) => double.Parse(lookup.Text(column), NumberStyles.Float,
                    CultureInfo.InvariantCulture);
                hit = new UpstreamPositionRow
                {
                    Key = key, IsPort = lookup.Int64(0) == 1, Reference = lookup.Text(1),
                    Floor = (int)lookup.Int64(2), Axis = lookup.Text(3),
                    X = Number(4), Y = Number(5), BlMetres = lookup.Text(6) == "" ? (double?)null : Number(6),
                    Evidence = lookup.Text(7), Note = lookup.Text(8), Row = (int)lookup.Int64(9)
                };
            }
            _loaded[key] = hit;
            return hit;
        }

        public void Dispose() => _db?.Dispose();
    }
}
