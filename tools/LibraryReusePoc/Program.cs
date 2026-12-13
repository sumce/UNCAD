using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SQLitePCL;
using UNCAD.Core.ConfigShare;
using UNCAD.Core.Excel;

internal static class Program
{
    private static int differences;
    private const string Sample = "机台🌐'\"<>&\\回路";
    private static readonly JavaScriptSerializer Legacy = new JavaScriptSerializer();

    private static int Main()
    {
        if (!Environment.Is64BitProcess || Environment.OSVersion.Platform != PlatformID.Win32NT)
        {
            Console.Error.WriteLine("Windows x64 / .NET Framework 4.8 required.");
            return 1;
        }

        string directory = Path.Combine(Path.GetTempPath(), "UNCAD-reuse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            // Only the disposable test process sets SQLitePCL's process-wide provider.
            raw.SetProvider(new SQLite3Provider_winsqlite3());
            Console.WriteLine("SQLite version number: " + raw.sqlite3_libversion_number());
            SqliteProbe(Path.Combine(directory, "机台 数据🌐.db"));
            JsonProbe();
            // A difference is a migration blocker, not a test infrastructure error.
            Console.WriteLine("Compatibility differences: " + differences);
            return differences == 0 ? 0 : 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            // Do not silently hide a leaked database handle.
            Directory.Delete(directory, true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Compare(bool same, string name)
    {
        Console.WriteLine((same ? "MATCH " : "DIFF  ") + name);
        if (!same) differences++;
    }

    private static void CheckRaw(int code, string operation)
        => Require(code == raw.SQLITE_OK, operation + ": " + code);

    private static void SqliteProbe(string path)
    {
        var timer = Stopwatch.StartNew();
        using (var baseline = new WindowsSqliteConnection(path))
        {
            baseline.Execute("CREATE TABLE sample(id INTEGER PRIMARY KEY, value TEXT, n INTEGER)");
            baseline.Execute("BEGIN IMMEDIATE");
            using (var insert = baseline.Prepare("INSERT INTO sample VALUES(?, ?, ?)"))
            {
                for (int i = 1; i <= 1000; i++)
                {
                    insert.Bind(1, i);
                    insert.Bind(2, Sample);
                    insert.Bind(3, i);
                    Require(insert.Step() == WindowsSqliteConnection.SqliteDone, "baseline insert");
                    insert.Reset();
                }
            }
            baseline.Execute("COMMIT");
            baseline.Execute("INSERT INTO sample VALUES(1001, NULL, 9223372036854775807)");
            using (var read = baseline.Prepare("SELECT value,n FROM sample WHERE id=1001"))
            {
                Require(read.Step() == WindowsSqliteConnection.SqliteRow &&
                    read.Text(0) == "" && read.Int64(1) == long.MaxValue, "baseline null/int64");
            }
        }
        Console.WriteLine("Baseline create + 1000 inserts (ms, indicative only): " + timer.ElapsedMilliseconds);

        // Low-level candidate opens the exact same file; no schema migration.
        int rc = raw.sqlite3_open_v2(path, out var db, raw.SQLITE_OPEN_READONLY, null);
        using (db)
        {
            CheckRaw(rc, "raw open");
            CheckRaw(raw.sqlite3_busy_timeout(db, 5000), "raw busy timeout");
            CheckRaw(raw.sqlite3_prepare_v2(db, "SELECT value FROM sample WHERE id=1", out var stmt), "raw prepare");
            using (stmt)
            {
                Require(raw.sqlite3_step(stmt) == raw.SQLITE_ROW, "raw row");
                Compare(raw.sqlite3_column_text(stmt, 0).utf8_to_string() == Sample, "raw Unicode");
                Require(raw.sqlite3_step(stmt) == raw.SQLITE_DONE, "raw done");
            }
            Compare(raw.sqlite3_exec(db, "DELETE FROM sample") == raw.SQLITE_READONLY, "raw read-only write rejection");
        }

        var settings = new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 1
        };
        using (var candidate = new SqliteConnection(settings.ToString()))
        {
            candidate.Open();
            using (var query = candidate.CreateCommand())
            {
                query.CommandText = "SELECT value,n FROM sample WHERE id=1";
                using (var reader = query.ExecuteReader())
                {
                    Require(reader.Read(), "ADO.NET row");
                    Compare(reader.GetString(0) == Sample && reader.GetInt64(1) == 1, "ADO.NET Unicode/integer");
                }
                query.CommandText = "SELECT value,n FROM sample WHERE id=1001";
                using (var reader = query.ExecuteReader())
                {
                    Require(reader.Read(), "ADO.NET null row");
                    // Explicit adapter is necessary: baseline maps SQL NULL text to empty.
                    Compare((reader.IsDBNull(0) ? "" : reader.GetString(0)) == "" &&
                        reader.GetInt64(1) == long.MaxValue, "ADO.NET adapted null/int64");
                }
            }

            using (var tx = candidate.BeginTransaction())
            using (var update = candidate.CreateCommand())
            {
                update.Transaction = tx;
                update.CommandText = "UPDATE sample SET value=$value WHERE id=1";
                update.Parameters.AddWithValue("$value", "未提交");
                Require(update.ExecuteNonQuery() == 1, "ADO.NET update");
                tx.Rollback();
            }
            using (var baseline = new WindowsSqliteConnection(path))
            {
                using (var read = baseline.Prepare("SELECT value FROM sample WHERE id=1"))
                {
                    Require(read.Step() == WindowsSqliteConnection.SqliteRow, "baseline rollback row");
                    Compare(read.Text(0) == Sample, "rollback visible to baseline");
                }
                baseline.Execute("BEGIN IMMEDIATE");
                var busy = Stopwatch.StartNew();
                try
                {
                    using (var command = candidate.CreateCommand())
                    {
                        command.CommandTimeout = 1;
                        command.CommandText = "UPDATE sample SET n=9 WHERE id=1";
                        command.ExecuteNonQuery();
                    }
                    Compare(false, "busy writer rejected");
                }
                catch (SqliteException ex)
                {
                    Compare(ex.SqliteErrorCode == 5 || ex.SqliteErrorCode == 6, "busy writer rejected");
                    Console.WriteLine("Busy elapsed ms: " + busy.ElapsedMilliseconds);
                }
                finally { baseline.Execute("ROLLBACK"); }
            }
            using (var command = candidate.CreateCommand())
            {
                command.CommandText = "SELECT COUNT(*) FROM sample";
                Compare(Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1001,
                    "row count after failures");
            }
        }
        // Also prove that a new ADO.NET read-only connection cannot write.
        settings.Mode = SqliteOpenMode.ReadOnly;
        using (var readOnly = new SqliteConnection(settings.ToString()))
        {
            readOnly.Open();
            using (var command = readOnly.CreateCommand())
            {
                command.CommandText = "DELETE FROM sample";
                try { command.ExecuteNonQuery(); Compare(false, "ADO.NET read-only write rejection"); }
                catch (SqliteException ex) { Compare(ex.SqliteErrorCode == 8, "ADO.NET read-only write rejection"); }
            }
        }
    }

    private static JObject ParseCandidate(string json)
    {
        using (var input = new StringReader(json))
        using (var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None })
            return JObject.Load(reader);
    }

    private static string Hash(string text)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text)))
                .Replace("-", "").ToLowerInvariant();
    }

    private static void JsonProbe()
    {
        var payload = new ConfigSharePayload
        {
            AppVersion = "3.9.0",
            CreatedUtc = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            Items = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["A"] = Sample, ["B"] = "2026-01-02T03:04:05Z", ["C"] = ""
            }
        };
        string code = ConfigShareCodec.Encode(payload);
        Require(ConfigShareCodec.Decode(code).Items["A"] == Sample, "baseline config decode");
        string json = Encoding.UTF8.GetString(Convert.FromBase64String(code));
        JObject candidate = ParseCandidate(json);
        string oldHash = (string)candidate["checksum"];
        candidate.Remove("checksum");
        string candidateHash = Hash(candidate.ToString(Formatting.None));
        Compare(oldHash == candidateHash, "config canonical SHA256");
        candidate["checksum"] = candidateHash;
        string newCode = Convert.ToBase64String(Encoding.UTF8.GetBytes(candidate.ToString(Formatting.None)));
        try
        {
            Compare(ConfigShareCodec.Decode(newCode).Items["A"] == Sample, "new config -> old decoder");
        }
        catch (ConfigShareFormatException) { Compare(false, "new config -> old decoder"); }

        // Synthetic protocol-shaped samples, not customer DWG or historical captures.
        var fixtures = new Dictionary<string, string>
        {
            ["frame-v1"] = "{\"MachineId\":\"机台\",\"deviceName\":null,\"seq\":12,\"changes\":[{\"timestampUtc\":\"2026-01-02T03:04:05Z\",\"before\":\"旧\",\"after\":\"新\"}]}",
            ["frame-v2"] = "{\"schemaVersion\":\"2\",\"identity\":{\"machineId\":\"机台\",\"deviceName\":\"回路\"},\"cable\":{\"measuredM\":\"1.20\"},\"meta\":{\"filledUtc\":\"2026-01-02T03:04:05Z\"},\"changes\":[]}",
            ["jsonl"] = "{\"timestamp\":\"2026-01-02T03:04:05.0000000+00:00\",\"command\":\"U1F\",\"summary\":\"<测试>\",\"result\":\"SUCCESS\",\"detail\":\"\",\"machineCount\":1,\"durationMs\":9223372036854775807,\"threadId\":1,\"outputPaths\":[\"C:\\\\out\\\\机台.xlsx\"]}",
            ["number-null-case"] = "{\"a\":null,\"A\":1.25,\"long\":9223372036854775807,\"exponent\":1e3,\"array\":[null,\"日期\"]}",
            ["escaping"] = "{\"value\":\"<>&'\\\"\\u2028\\n中文🌐\"}"
        };
        foreach (var fixture in fixtures)
        {
            object old = Legacy.DeserializeObject(fixture.Value);
            string baseline = Legacy.Serialize(old);
            string candidateJson = ParseCandidate(fixture.Value).ToString(Formatting.None);
            Compare(baseline == candidateJson, fixture.Key + " byte representation");
            Compare(baseline == Legacy.Serialize(Legacy.DeserializeObject(candidateJson)),
                fixture.Key + " legacy reader roundtrip");
        }
        // Neither candidate parser result nor the executable's redirects prove
        // compatibility inside acad.exe; see ADR for the separate host gate.
    }
}
