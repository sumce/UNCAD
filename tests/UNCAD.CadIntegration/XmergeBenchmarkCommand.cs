using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Features.XLayout;

namespace UNCAD.CadIntegration
{
    // Independent of the current drawing. Build one frame and one circuit per DWG,
    // time the import only, then check the destination and every source hash.
    public sealed partial class XmergeSelfTestCommand
    {
        [CommandMethod("UNCAD_XMERGE_BENCHMARK")]
        public void Benchmark()
        {
            string root = Path.Combine(Path.GetTempPath(), "uncad-merge-bench-" + Guid.NewGuid().ToString("N"));
            string report = Environment.GetEnvironmentVariable("UNCAD_XMERGE_BENCHMARK_REPORT");
            string result = Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT");
            if (!int.TryParse(Environment.GetEnvironmentVariable("UNCAD_XMERGE_BENCHMARK_COUNT"), out int count))
                count = 420;
            count = Math.Max(2, Math.Min(count, 1000));
            int stride = int.TryParse(Environment.GetEnvironmentVariable("UNCAD_XMERGE_CONFLICT_STRIDE"),
                out int n) ? Math.Max(0, n) : 2;
            const int extra = 30;
            void Record(string line)
            {
                if (!string.IsNullOrEmpty(report)) File.AppendAllText(report, line + Environment.NewLine);
            }
            Directory.CreateDirectory(root);
            try
            {
                var paths = new string[count];
                int conflicts = 0;
                Record($"version={typeof(XmergeService).Assembly.GetName().Version} files={count} stride={stride}");
                for (int i = 0; i < count; ++i)
                {
                    string path = Path.Combine(root, "source-" + i.ToString("D4") + ".dwg");
                    bool conflict = i > 0 && stride > 0 && i % stride == 0;
                    if (conflict) ++conflicts;
                    CreateSource(path, "xframe", "M" + (i / 5).ToString("D3"), "Circuit" + (i % 5),
                        width: conflict ? 120 : 100, extraLines: extra);
                    paths[i] = path;
                }
                var checks = paths.Select(FileHash).ToArray();
                using (var db = new Database(true, true))
                using (Process proc = Process.GetCurrentProcess())
                {
                    long before = proc.WorkingSet64;
                    Record($"ready conflicts={conflicts} beforeMB={before / 1048576}");
                    var clock = Stopwatch.StartNew();
                    XmergeResult merged = XmergeService.Merge(db, paths);
                    clock.Stop();
                    proc.Refresh();
                    Record($"elapsedMs={clock.ElapsedMilliseconds} peakMB={proc.PeakWorkingSet64 / 1048576} " +
                        $"workingMB={proc.WorkingSet64 / 1048576} entities={merged.EntityCount} frames={merged.FrameCount}");
                    Record($"attempts={merged.SourceCloneAttempts} isolated={merged.IsolatedFileCount} " +
                        $"reused={merged.ReusedDefinitionCount}");
                    Require(merged.SourceCloneAttempts == count + (conflicts > 0 ? 1 : 0)
                        && merged.ReusedDefinitionCount == Math.Max(0, conflicts - 1),
                        "one alternate definition should require at most one additional attempt");
                    Require(merged.FileCount == count && merged.FrameCount == count
                        && merged.EntityCount == count * (extra + 5) && merged.UnplacedEntityCount == 0
                        && merged.SkippedFiles.Length == 0 && CurrentEntityCount(db) == merged.EntityCount,
                        "batch source/frame/entity counts");
                    Require(checks.SequenceEqual(paths.Select(FileHash)), "benchmark modified input");
                    Record("PASS");
                }
                if (!string.IsNullOrEmpty(result)) File.WriteAllText(result, "PASS");
            }
            catch (System.Exception ex)
            {
                Record("FAIL " + ex);
                if (!string.IsNullOrEmpty(result)) File.WriteAllText(result, "FAIL\r\n" + ex);
                throw;
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }
}
