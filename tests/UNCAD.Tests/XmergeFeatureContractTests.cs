using System;
using System.IO;
using UNCAD.Features.XLayout;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("OperationLogDirectory")]
    public sealed class XmergeFeatureContractTests
    {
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
            var entry = Record(operation => XmergeFeature.RunSelection(operation, true, 2,
                () => new XmergeResult { FileCount = 1, FrameCount = 1, EntityCount = 4,
                    SkippedFiles = new[] { "broken.dwg" } },
                () => throw new InvalidOperationException("模拟刷新失败"), text => message = text));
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
            Assert.Contains("FrameIdentityReader.Read(transaction, group", service);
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
