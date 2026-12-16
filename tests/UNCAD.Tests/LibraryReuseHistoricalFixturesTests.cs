using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using UNCAD.Core.ConfigShare;
using UNCAD.Core.Fill;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// #23: the frozen historical fixtures under tools/LibraryReusePoc/fixtures are
    /// read by the real production codecs (ConfigShareCodec, FrameInfoJsonCodec,
    /// OperationLog), not by a PoC reimplementation. A migration away from
    /// JavaScriptSerializer / WindowsSqlite would have to keep these assertions green.
    /// </summary>
    [Collection("OperationLogDirectory")] // Both fixtures replace the process-wide history directory.
    public sealed class LibraryReuseHistoricalFixturesTests
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        [Fact]
        public void ConfigShare_HistoricalV1CodeDecodesToFrozenItems()
        {
            Dictionary<string, object> fixture = LoadFixture("configshare-v1-historical.json");
            var expected = (Dictionary<string, object>)fixture["expected"];
            ConfigSharePayload payload = ConfigShareCodec.Decode((string)fixture["code"]);

            Assert.Equal(Convert.ToInt32(expected["version"], CultureInfo.InvariantCulture),
                payload.Version);
            Assert.Equal((string)expected["product"], payload.Product);
            Assert.Equal((string)expected["appVersion"], payload.AppVersion);
            Assert.Equal((string)expected["createdUtc"],
                payload.CreatedUtc.ToString("o", CultureInfo.InvariantCulture));
            Assert.Equal((string)expected["checksum"], payload.Checksum);
            var items = (Dictionary<string, object>)expected["items"];
            Assert.Equal(items.Count, payload.Items.Count);
            foreach (KeyValuePair<string, object> item in items)
                Assert.Equal((string)item.Value, payload.Items[item.Key]);
        }

        [Theory]
        [InlineData("frameinfo-v1-flat-historical.json")]
        [InlineData("frameinfo-v1-casefold-historical.json")]
        [InlineData("frameinfo-v2-pre-substitutions-historical.json")]
        public void FrameInfo_HistoricalPayloadsParseToFrozenFields(string fixtureName)
        {
            Dictionary<string, object> fixture = LoadFixture(fixtureName);
            FrameInfoJsonRecord record = FrameInfoJsonCodec.Parse((string)fixture["payload"]);

            Assert.NotNull(record);
            AssertExpectedProperties(record, (Dictionary<string, object>)fixture["expected"]);
            if (fixture.TryGetValue("expectedChange", out object rawChange))
            {
                FrameInfoJsonChange change = Assert.Single(record.Changes);
                AssertExpectedProperties(change, (Dictionary<string, object>)rawChange);
            }
            else
            {
                Assert.Empty(record.Changes);
            }
            // Pre-D-060 v2 payloads and v1 payloads carry no substitutions key.
            Assert.Empty(record.Substitutions);
        }

        [Fact]
        public void OperationLog_HistoricalJsonlKeepsLegacySinglePathFallback()
        {
            string[] lines = File.ReadAllLines(FixturePath("operationlog-historical.jsonl"))
                .Where(line => line.Trim().Length > 0).ToArray();
            string directory = Path.Combine(Path.GetTempPath(),
                "uncad-library-reuse-fixtures", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            OperationLog.ResetDirectoryForTests();
            OperationLog.SetDirectoryForTests(directory);
            try
            {
                File.WriteAllLines(Path.Combine(directory,
                    OperationLog.FileNameFor(DateTime.Now)), lines);

                IReadOnlyList<OperationLogEntry> entries = OperationLog.ReadRecent(10);

                Assert.Equal(2, entries.Count); // corrupt row skipped
                OperationLogEntry failed = entries[0];
                Assert.Equal("2026-09-02T03:05:00.0000000+08:00",
                    failed.Timestamp.ToString("o", CultureInfo.InvariantCulture));
                Assert.Equal("U1U", failed.Command);
                Assert.Equal("更新", failed.Summary);
                Assert.Equal("FAILED", failed.Result);
                Assert.Equal("异常: 磁盘已满", failed.Detail);
                Assert.Equal(1, failed.MachineCount);
                Assert.Equal(long.MaxValue, failed.DurationMs);
                Assert.Equal(8, failed.ThreadId);
                Assert.Equal(new[] { @"BOQ: D:\out\x.xlsx" }, failed.OutputPaths);

                OperationLogEntry success = entries[1];
                Assert.Equal("2026-09-02T03:04:05.0000000+00:00",
                    success.Timestamp.ToString("o", CultureInfo.InvariantCulture));
                Assert.Equal("U1F", success.Command);
                Assert.Equal("生成清单 <机台>", success.Summary);
                Assert.Equal("SUCCESS", success.Result);
                Assert.Equal("写入 3 行", success.Detail);
                Assert.Equal(2, success.MachineCount);
                Assert.Equal(1234, success.DurationMs);
                Assert.Equal(7, success.ThreadId);
                Assert.Equal(new[] { @"BOQ: D:\out\机台.xlsx", @"DWG: D:\out\机台\机台.dwg" },
                    success.OutputPaths);
            }
            finally
            {
                OperationLog.ResetDirectoryForTests();
                try { Directory.Delete(directory, true); } catch { }
            }
        }

        private static void AssertExpectedProperties(object target,
            Dictionary<string, object> expected)
        {
            foreach (KeyValuePair<string, object> pair in expected)
            {
                PropertyInfo property = target.GetType().GetProperty(pair.Key,
                    BindingFlags.Public | BindingFlags.Instance);
                Assert.True(property != null, "Unknown fixture property: " + pair.Key);
                Assert.Equal((string)pair.Value,
                    Convert.ToString(property.GetValue(target),
                        CultureInfo.InvariantCulture) ?? "");
            }
        }

        private static Dictionary<string, object> LoadFixture(string name)
            => (Dictionary<string, object>)Json.DeserializeObject(
                File.ReadAllText(FixturePath(name)));

        private static string FixturePath(string name)
            => Path.Combine(RepoDir(), "tools", "LibraryReusePoc", "fixtures", name);

        private static string RepoDir()
            => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
    }
}
