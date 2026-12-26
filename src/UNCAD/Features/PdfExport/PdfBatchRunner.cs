using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UNCAD.Core.IO;
using UNCAD.Core.Submission;
using UNCAD.Infra;

namespace UNCAD.Features.PdfExport
{
    /// <summary>一份文件是一个交付单元。只有全部页面成功并发布后才能计入成功页数。</summary>
    internal sealed class PdfBatchRunner
    {
        private readonly Func<PdfExportTarget, string, PdfRenderResult> _render;
        private readonly Action<string> _log;
        private readonly Func<string, IReadOnlyList<string>, PdfRenderResult> _publish;

        internal PdfBatchRunner(Func<PdfExportTarget, string, PdfRenderResult> render,
            Action<string> log, Func<string, IReadOnlyList<string>, PdfRenderResult> publish = null)
        {
            _render = render ?? throw new ArgumentNullException(nameof(render));
            _log = log ?? (_ => { });
            _publish = publish ?? PdfBatchPublisher.Publish;
        }

        internal PdfExportRun Run(PdfOutputPlan plan, IReadOnlyList<PdfExportTarget> targets,
            Action<int, int, string> progress = null, Action<int, int> issues = null,
            Action<string> merging = null)
        {
            var run = new PdfExportRun { Total = targets.Count };
            foreach (var target in targets.Where(t => t.Skipped)) run.AddExcluded(target);
            int done = 0;
            int total = run.Total - run.Skipped - run.NotSelected - run.Failed;
            issues?.Invoke(run.Skipped, run.Failed);
            foreach (var file in plan.Files)
            {
                if (file.Pages.All(page => page.Skipped)) continue;
                PdfRenderResult result;
                try
                {
                    if (file.Pages.Any(page => page.Skipped))
                        result = PdfRenderResult.Fail("文件包含无法出图的页，已取消整份输出。");
                    else
                        result = RenderFile(file, (index, _, label) =>
                            progress?.Invoke(done + index, total, label), merging);
                }
                catch (Exception ex)
                {
                    result = PdfRenderResult.Fail(ex.Message);
                }

                done += file.Pages.Count;
                if (result.Ok)
                {
                    // 单页已写盘或整份合并、发布已成功，至此才承认最终文件路径。
                    foreach (var page in file.Pages) page.FilePath = file.FilePath;
                    run.Rendered += file.Pages.Count;
                    _log("已保存 " + file.FilePath + "（" + file.Pages.Count + " 页）");
                }
                else
                {
                    foreach (var page in file.Pages.Where(p => !p.Skipped))
                    {
                        if (string.IsNullOrEmpty(page.LastError))
                            page.LastError = "本份 PDF 未输出：" + result.Error;
                        run.AddFailure(page.Label, page.LastError, result.Details);
                    }
                    _log("未输出 " + file.FilePath + "：" + result.Error);
                }
                issues?.Invoke(run.Skipped, run.Failed);
            }
            return run;
        }

        private PdfRenderResult RenderFile(PdfOutputFile file, Action<int, int, string> progress,
            Action<string> merging)
        {
            // 一份 PDF 从第一页开始保护目标版本。出图期间他人新增/修改/移除的
            // 文件不能被最后的替换覆盖。每份单独提交，失败不撤销其它已完成文件。
            using (var batch = new FileBatchRollback(new[] { file.FilePath }))
            {
                try
                {
                    PdfRenderResult result = null;
                    bool published = batch.TryWriteStaged(file.FilePath, staged =>
                    {
                        result = RenderPages(file, staged, progress, merging);
                        return result.Ok;
                    });
                    batch.Complete();
                    return published ? PdfRenderResult.Success(file.FilePath) : result;
                }
                catch
                {
                    batch.Rollback();
                    throw;
                }
            }
        }

        private PdfRenderResult RenderPages(PdfOutputFile file, string staged,
            Action<int, int, string> progress, Action<string> merging)
        {
            bool multi = file.Pages.Count > 1;
            var temporary = new List<string>();
            try
            {
                var coordinator = new PdfExportCoordinator(page =>
                {
                    string path = staged;
                    if (multi)
                    {
                        path = Path.Combine(Path.GetTempPath(), "uncad-page-" + Guid.NewGuid().ToString("N") + ".pdf");
                        temporary.Add(path);
                    }
                    return _render(page, path);
                }, _log);
                var pages = coordinator.Run(file.Pages, progress);
                if (pages.Failed != 0)
                    return PdfRenderResult.Fail(pages.Failures[0], pages.FirstFailureDetails);
                if (!multi) return PdfRenderResult.Success(staged);
                merging?.Invoke(Path.GetFileName(file.FilePath));
                return _publish(staged, temporary);
            }
            finally
            {
                foreach (string path in temporary) FileCleanup.TryDelete(path);
            }
        }
    }
}
