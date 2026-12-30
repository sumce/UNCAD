using System;
using System.IO;
using System.Linq;
using UNCAD.Core.Dwg;
using UNCAD.Core.Geometry;
using UNCAD.Core.Submission;
using UNCAD.Features.XLayout;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("OperationLogDirectory")]
    public sealed class XmergeFeatureContractTests
    {
        [Fact]
        public void Xmerge_OnlyConflictingValuesWithinOneAxisNeedReview()
        {
            var readings = new XmergeFrameReadings();
            Assert.True(readings.Capture("UPSTREAM_INFO", "P-01", "A"));
            Assert.True(readings.Capture("MACHINEID-POWER", "M1-POWER", "A"));
            Assert.False(readings.Capture("DS_INFO", "1/A", "A"));
            Assert.True(readings.Capture("ds", "11/A", "B"));
            Assert.True(readings.Capture(" DS ", " 11 / a ", "C"));
            readings.Capture("DS", "", "D");
            readings.Capture("US", "12/B", "E");
            Assert.Empty(readings.Conflicts());
            readings.Capture("DS", "12/B", "F");
            readings.Capture("DS", "12/B", "F");
            var ds = Assert.Single(readings.Conflicts());
            Assert.Equal("DS", ds.Tag);
            Assert.Equal("11/A (#B、#C)  ·  12/B (#F)", ds.Details);
            readings.Capture("US", "13/C", "10");
            Assert.Equal("12/B (#E)  ·  13/C (#10)", readings.Conflicts().Single(c => c.Tag == "US").Details);
            Assert.Equal(2, readings.Conflicts().Count());
        }

        [Theory]
        [InlineData("DS")]
        [InlineData("US")]
        [InlineData("UPSTREAM_INFO")]
        [InlineData("CABLE_INFO")]
        [InlineData("BRIDGE_FRAME_INFO")]
        [InlineData("CONDUIT_INFO")]
        public void Xmerge_DoesNotLoosenSubmissionValidation(string tag)
        {
            var source = new SubmissionSourceData();
            source.AddAttribute("MACHINEID-POWER", "M1-POWER");
            source.AddAttribute("MACHINEID-DEVICE", "M1-C1");
            source.AddAttribute(tag, "11/A");
            source.AddAttribute(tag, "12/B");
            var id = SubmissionRecordExtractor.ExtractIdentity(source, null);
            Assert.Equal(("M1", "C1"), id);
            var readings = new XmergeFrameReadings();
            Assert.True(readings.Capture(tag, "11/A", "1"));
            Assert.True(readings.Capture(tag, "12/B", "2"));
            Assert.Equal(tag, Assert.Single(readings.Conflicts()).Tag);
            var error = Assert.Throws<InvalidDataException>(() => SubmissionRecordExtractor.Extract(source));
            Assert.Contains("多个不同的 " + tag, error.Message);
        }

        [Fact]
        public void Xmerge_ReportsAllDifferencesIncludingDifferentDetailsOnTheSamePanel()
        {
            var readings = new XmergeFrameReadings();
            readings.Capture("UPSTREAM_INFO", @"PP-1(1/A)\P16 A", "1A");
            readings.Capture("upstream_info", @"pp-1(1/A)\P16A", "1B");
            Assert.Empty(readings.Conflicts());
            readings.Capture("UPSTREAM_INFO", @"PP-1(1/A)\P20 A", "2F");
            readings.Capture("DS", "1/A", "48");
            readings.Capture("DS", "2/A", "49");
            var issues = readings.Conflicts().ToArray();
            Assert.Equal(new[] { "UPSTREAM_INFO", "DS" }, issues.Select(i => i.Tag));
            Assert.Contains("16 A (#1A、#1B)", issues[0].Details);
            Assert.Contains("20 A (#2F)", issues[0].Details);
            var missing = new SubmissionSourceData();
            missing.AddAttribute("MACHINEID-POWER", "M1-POWER");
            missing.AddAttribute("MACHINEID-POWER", "M2-POWER");
            missing.AddAttribute("DEVICENAME", "C1");
            Assert.Throws<InvalidDataException>(() => SubmissionRecordExtractor.ExtractIdentity(missing, null));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Xmerge_AxisReviewOnlyAfterCommitAndListingFailureNeverReportsMergeFailure(bool fail)
        {
            var item = new XLayoutFrameItem("M1", "C1", new FrameRectangle("60", 50, 20, 150, 90));
            var placement = new XLayoutPlacement(item, 1200, -300, 0, "");
            var result = new XmergeResult { FileCount = 4, FrameCount = 4, EntityCount = 32,
                Conflicts = Enumerable.Range(1, 4).Select(i =>
                    new XmergeConflict(i + ".dwg", "60", "DS", "11/A (#B)  ·  12/B (#F)", placement, 2)).ToArray() };
            bool regenerated = false, reviewed = false;
            string message = "";
            var entry = Record(op => XmergeFeature.RunSelection(op, true, 4, () => result,
                () => regenerated = true, text => message = text, actual =>
                {
                    reviewed = regenerated && ReferenceEquals(result, actual);
                    if (fail) throw new InvalidOperationException("模拟核对窗异常");
                }));
            Assert.True(reviewed);
            Assert.Equal("SUCCESS", entry.Result);
            Assert.Equal(OperationTransactionResult.Committed, entry.TransactionResult);
            Assert.Contains("标注冲突 4 项", message);
            Assert.Contains("源框 #60", message);
            Assert.Contains("DS 下游轴位", message);
            Assert.Contains("12/B (#F)", message);
            Assert.Contains(fail ? "4.dwg" : "另有 1 项", message);
            if (fail) Assert.Contains("无需再次合并", message);
        }

        [Theory]
        [InlineData(false, 1, false)]
        [InlineData(true, 0, false)]
        [InlineData(true, 2, true)]
        public void Xmerge_CancelDoesNotFallThroughToCommandSuccess(bool confirmed,
            int count, bool declined)
        {
            bool invoked = false;
            var entry = Record(operation => XmergeFeature.RunSelection(operation, confirmed, count,
                () =>
                {
                    invoked = true;
                    throw new OperationCanceledException("已取消合并。打不开 broken.dwg");
                }, () => throw new InvalidOperationException("不应刷新"), _ => { }));
            Assert.Equal(declined, invoked);
            Assert.Equal("CANCELLED", entry.Result);
            if (declined) Assert.Contains("broken.dwg", entry.Detail);
        }

        [Fact]
        public void Xmerge_RegenFailureReportsCommittedMergeAndSkippedFiles()
        {
            string message = "";
            bool reviewed = false;
            var entry = Record(operation => XmergeFeature.RunSelection(operation, true, 2,
                () => new XmergeResult { FileCount = 1, FrameCount = 1, EntityCount = 4,
                    SkippedFiles = new[] { "broken.dwg" } },
                () => throw new InvalidOperationException("模拟刷新失败"), text => message = text,
                _ => reviewed = true));
            Assert.False(reviewed);
            Assert.Equal("SUCCESS", entry.Result);
            Assert.Equal(OperationTransactionResult.Committed, entry.TransactionResult);
            Assert.Contains("REGEN", message);
            Assert.Contains("broken.dwg", message);
            Assert.Contains("已合并 1 个 DWG", entry.Detail);
        }

        private static OperationLogEntry Record(Action<OperationLogScope> run)
        {
            string folder = Path.Combine(Path.GetTempPath(), "uncad-merge-history-" + Guid.NewGuid().ToString("N"));
            OperationLog.SetDirectoryForTests(folder);
            try
            {
                using (var operation = OperationLog.Begin("Xmerge"))
                {
                    run(operation);
                    operation.Complete(); // CommandBase 正常返回的默认行为
                }
                return Assert.Single(OperationLog.ReadRecent(10));
            }
            finally
            {
                OperationLog.ResetDirectoryForTests();
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Theory]
        [InlineData("frame")]
        [InlineData("frame_20260812")]
        [InlineData("xframe")]
        [InlineData("$12$xframe")]
        [InlineData("xframe$12$")]
        [InlineData("$12$xframe$3$")]
        public void Xmerge_AcceptsCurrentLegacyAndPreviouslyMangledFrames(string name)
            => Assert.True(UNCAD.Features.XLayout.XmergeService.IsSourceFrameName(name));

        [Theory]
        [InlineData("frameinfo_json")]
        [InlineData("$12$other")]
        public void Xmerge_RejectsUnrelatedBlockNames(string name)
            => Assert.False(UNCAD.Features.XLayout.XmergeService.IsSourceFrameName(name));

        [Fact]
        public void Xmerge_ExposesCommandGuiAndLayoutImportService()
        {
            string feature = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "XLayout", "XmergeFeature.cs"));
            string service = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "XLayout", "XmergeService.cs"));
            // 3.0 WPF 窗体（D-038）：扫描仍在窗体后台线程，拖放/确认走 Fluent 窗体。
            string window = File.ReadAllText(RepoFile("src", "UNCAD", "UI", "Wpf",
                "XmergeWindow.xaml.cs"));
            string featureXaml = File.ReadAllText(RepoFile("src", "UNCAD", "UI", "Wpf",
                "XmergeWindow.xaml"));
            Assert.Contains("CommandMethod(CommandIds.Merge)", feature);
            // 3.3.6.2：模态窗统一走 ModalWindowHost（带快关竞态防护）。
            Assert.Contains("ModalWindowHost.Show", feature);
            Assert.Contains("ctx.Ed.Regen()", feature);
            Assert.Contains("WblockCloneObjects", service);
            Assert.Contains("XLayoutLayout.Arrange", service);
            Assert.Contains("Task.Run", window);
            Assert.Contains("DwgPathDiscovery.Find", window);
            Assert.Contains("AllowDrop = true", window);
            Assert.DoesNotContain("XmergeForm", window);
            Assert.Contains("XmergeWindow", feature);
            Assert.Contains("FluentWindow", featureXaml);
            Assert.Contains("BlockTableRecord.ModelSpace", service);
            Assert.Contains("new Database(true, true)", service);
            Assert.Contains("FrameRegionCollector.CollectForLayout(", service);
            Assert.Contains("FrameIdentityReader.ReadForMerge(transaction, group", service);
            Assert.Contains("Conflicts = reviews", service);
            Assert.Contains("DuplicateRecordCloning.Ignore", service);
            Assert.Contains("DuplicateRecordCloning.Replace", service);
            Assert.Contains("DuplicateRecordCloning.MangleName", service);
            Assert.Contains(
                "policy != DuplicateRecordCloning.MangleName", service);
            // The service exposes a Database entry point so the Replace/Ignore branch can
            // be exercised without a running AutoCAD Document, and the CadContext overload
            // delegates to it instead of duplicating the merge logic.
            Assert.Contains("public static XmergeResult Merge(Database database,", service);
            Assert.Contains("return Merge(ctx.Db, filePaths)", service);
            Assert.Contains("ValidateClones", service);
            Assert.Contains("NormalizeInMemoryBlockNames", service);
            Assert.Contains("prepared.Database.WblockCloneObjects", service);
            Assert.Contains("AssignRemainingEntities", service);
            Assert.Contains("RecomputeClonedTables", service);
            Assert.Contains("已按源坐标导入", feature);
        }

        [Fact]
        public void Xmerge_UnreadableFiles_AreNamedAndToleratedPerFile()
        {
            // D-051（2026-11-10，用户报告 XMERGE eDwgNeedsRecovery 一个坏文件炸整批）：
            // 坏文件逐一点名（含恢复指引），确认后跳过继续合并其余文件；真机探针
            // 证明侧库 ReadDwgFile 无静默自动恢复路径，所以不做"悄悄重试"。
            string service = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "XLayout", "XmergeService.cs"));
            Assert.Contains("catch (Autodesk.AutoCAD.Runtime.Exception ex)", service);
            Assert.Contains("DescribeReadFailure(ex)", service);
            Assert.Contains("让其自动恢复并保存", service); // eDwgNeedsRecovery 指引
            Assert.Contains("SkippedFiles", service);
            Assert.Contains("continueWithoutFailed", service);
            Assert.Contains("所选文件全部无法读取，已取消", service);

            string feature = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "XLayout", "XmergeFeature.cs"));
            // 命令侧：坏文件弹确认（是=跳过继续/否=取消），结果点名被跳过文件。
            Assert.Contains("XmergeService.Merge(ctx, window.Files, unreadable =>", feature);
            Assert.Contains("是否跳过这些文件，继续合并其余文件", feature);
            Assert.Contains("已跳过 " + "\" + result.SkippedFiles.Length", feature);
        }

        private static string RepoFile(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(System.AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            return parts.Length == 0 ? root : Path.Combine(root, Path.Combine(parts));
        }
    }
}
