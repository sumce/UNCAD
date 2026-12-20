using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UNCAD.Core.Submission;

namespace UNCAD.Features.PdfExport
{
    /// <summary>预览只计算路径与页序。实际输出沿用用户确认的计划，不再分配文件名。</summary>
    internal static class PdfOutputPlanner
    {
        internal static void CheckIdentities(IEnumerable<PdfExportTarget> targets)
        {
            foreach (var target in targets.Where(t => !t.Skipped))
            {
                try
                {
                    OutputLayout.ValidateMachineId(target.MachineId);
                    if (string.IsNullOrWhiteSpace(target.CircuitName))
                        target.MarkSkipped("图框缺少回路名。");
                }
                catch (Exception ex) when (ex is ArgumentException || ex is InvalidDataException)
                {
                    target.MarkSkipped(ex.Message);
                }
            }
        }

        internal static PdfOutputPlan Create(PdfOutputMode mode, string outputRoot,
            string combinedName, IReadOnlyList<PdfExportTarget> targets)
        {
            try
            {
                string root = (outputRoot ?? "").Trim();
                if (!Path.IsPathRooted(root) || Path.GetPathRoot(root).Length < 3)
                    throw new ArgumentException("请填写完整的输出目录。");
                root = OutputLayout.NormalizeRoot(root);
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var files = new List<PdfOutputFile>();
                foreach (var pages in PdfOutputPlan.Group(mode, targets))
                {
                    var first = pages[0];
                    string path;
                    if (mode == PdfOutputMode.Combined)
                    {
                        path = OutputLayout.ComposeCombinedPdfPath(root, combinedName);
                    }
                    else
                    {
                        string name = mode == PdfOutputMode.PerMachine
                            ? first.MachineId.Trim() + ".pdf"
                            : PdfExportNaming.AllocateFileName(first.MachineId, first.CircuitName,
                                usedNames, first.UpstreamId);
                        path = OutputLayout.ComposePdfPath(root, first.MachineId, name);
                    }
                    files.Add(new PdfOutputFile(path, pages));
                }
                return new PdfOutputPlan(mode, files.AsReadOnly());
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is InvalidDataException
                || ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                return new PdfOutputPlan(mode, Array.Empty<PdfOutputFile>(), ex.Message);
            }
        }

        // 在任何磁盘操作之前分清主动未选和资格不足，整批中止也保留两者的原始状态。
        private static void ApplySelection(PdfOutputPlan plan, IReadOnlyList<PdfExportTarget> targets)
        {
            var selected = new HashSet<PdfExportTarget>(plan.Files.SelectMany(file => file.Pages));
            foreach (var target in targets)
                if (!target.Skipped && !selected.Contains(target))
                    target.Exclude(PdfPageOutcome.NotSelected, "");
            foreach (var file in plan.Files)
                foreach (var page in file.Pages)
                {
                    page.FilePath = "";
                    page.PlannedPath = file.FilePath;
                }
        }

        internal static void Abort(PdfOutputPlan plan, IReadOnlyList<PdfExportTarget> targets, string reason)
        {
            ApplySelection(plan, targets);
            foreach (var page in plan.Files.SelectMany(file => file.Pages))
                page.Exclude(PdfPageOutcome.BatchAborted, reason);
        }

        /// <summary>在确认后应用页号。已损坏的单个机台目录不妨碍其他机台。</summary>
        internal static void PrepareTargetPaths(PdfOutputPlan plan, IReadOnlyList<PdfExportTarget> targets)
        {
            ApplySelection(plan, targets);
            foreach (var file in plan.Files)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file.FilePath));
                    for (int i = 0; i < file.Pages.Count; ++i)
                        file.Pages[i].PageNumber = i + 1;
                }
                catch (Exception ex)
                {
                    foreach (var page in file.Pages)
                        page.Exclude(PdfPageOutcome.Failed, "无法准备输出路径：" + ex.Message);
                }
            }
        }
    }
}
