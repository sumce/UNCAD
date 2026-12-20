using System;
using System.Collections.Generic;
using System.Text;
using UNCAD.Core.Submission;

namespace UNCAD.Features.PdfExport
{
    internal sealed class PdfRenderResult
    {
        public bool Ok { get; private set; }
        public string FilePath { get; private set; } = "";
        public string Error { get; private set; } = "";
        /// <summary>成功时的生效设置摘要（布局/设备/介质/窗口/大小），或失败时的逐步诊断。</summary>
        public IReadOnlyList<string> Details { get; private set; } = Array.Empty<string>();

        internal static PdfRenderResult Success(string filePath)
            => Success(filePath, "");

        internal static PdfRenderResult Success(string filePath, string note)
            => new PdfRenderResult
            {
                Ok = true,
                FilePath = filePath ?? "",
                Details = string.IsNullOrWhiteSpace(note)
                    ? Array.Empty<string>()
                    : new[] { note }
            };

        internal static PdfRenderResult Fail(string error)
            => Fail(error, null);

        internal static PdfRenderResult Fail(string error, IEnumerable<string> details)
            => new PdfRenderResult
            {
                Ok = false,
                Error = (error ?? "").Trim(),
                Details = ToList(details)
            };

        private static IReadOnlyList<string> ToList(IEnumerable<string> details)
        {
            var items = new List<string>();
            foreach (string item in details ?? Array.Empty<string>())
                if (!string.IsNullOrWhiteSpace(item)) items.Add(item);
            return items;
        }
    }

    /// <summary>一次 U1PDF 的执行结果与中文汇总。</summary>
    internal sealed class PdfExportRun
    {
        /// <summary>命令行里最多回显的诊断行数（防止刷屏）。</summary>
        internal const int MaximumReportedDetailLines = 4;

        public int Total { get; set; }
        public int Rendered { get; set; }
        public int Failed { get; set; }
        public int Skipped { get; set; }
        public int NotSelected { get; private set; }

        internal void AddExcluded(PdfExportTarget target)
        {
            if (target.Outcome == PdfPageOutcome.NotSelected) NotSelected++;
            else if (target.Outcome == PdfPageOutcome.Failed) AddFailure(target.Label, target.LastError);
            else Skipped++;
        }
        public List<string> Failures { get; } = new List<string>();

        /// <summary>首个失败图框的名称（用于回显诊断）。</summary>
        internal string FirstFailureLabel { get; private set; } = "";

        /// <summary>首个失败的诊断明细（已截断到 <see cref="MaximumReportedDetailLines"/> 行）。</summary>
        internal IReadOnlyList<string> FirstFailureDetails { get; private set; } = Array.Empty<string>();

        internal void AddFailure(string label, string reason)
            => AddFailure(label, reason, null);

        internal void AddFailure(string label, string reason, IEnumerable<string> details)
        {
            Failed++;
            string text = (label ?? "") + "：" + (reason ?? "");
            Failures.Add(text);
            if (FirstFailureLabel.Length > 0) return;
            FirstFailureLabel = label ?? "";
            var lines = new List<string>();
            foreach (string detail in details ?? Array.Empty<string>())
            {
                if (lines.Count >= MaximumReportedDetailLines) break;
                if (string.IsNullOrWhiteSpace(detail)) continue;
                lines.Add(detail.Trim());
            }
            FirstFailureDetails = lines;
        }

        /// <summary>汇总文案：成功 N / 失败 M + 失败原因（最多列 3 条，其余指向日志）。</summary>
        internal string BuildSummary()
        {
            var text = new StringBuilder();
            text.Append("出图完成：成功 ").Append(Rendered).Append(" 份 / 失败 ")
                .Append(Failed).Append(" 份");
            if (Skipped > 0) text.Append(" / 跳过 ").Append(Skipped).Append(" 份");
            if (NotSelected > 0) text.Append(" / 主动未选 ").Append(NotSelected).Append(" 份");
            text.Append("（共 ").Append(Total).Append(" 份）。");
            if (Rendered > 0 || Total == 0) text.Append("PDF 已保存到输出目录。");
            if (Failures.Count > 0)
            {
                text.Append(" 失败原因：")
                    .Append(string.Join("；", Failures.GetRange(0, Math.Min(3, Failures.Count))));
                if (Failures.Count > 3)
                    text.Append(" 等 ").Append(Failures.Count).Append(" 项，详见日志。");
            }
            return text.ToString();
        }
    }

    /// <summary>
    /// U1PDF 的出图编排（不依赖 AutoCAD，可单测）：
    /// 逐份出图到预先分配好的输出文件（一个图框一个回路一份 PDF），**不做任何上传**。
    ///
    /// 关键语义：
    /// - **某一份失败只跳过该份并继续处理其余份**，最后给出"成功 N / 失败 M + 原因"；
    /// - 出图失败的份**绝不交付**（半成品没有 %PDF- 头/%%EOF 尾，打开只能看到空白）；
    /// - 每份的最终路径由命令层预先分配（<see cref="PdfExportTarget.FilePath"/>），
    ///   失败不会留下覆盖别人文件名的半成品。
    /// </summary>
    internal sealed class PdfExportCoordinator
    {
        private readonly Func<PdfExportTarget, PdfRenderResult> _render;
        private readonly Action<string> _report;

        internal PdfExportCoordinator(Func<PdfExportTarget, PdfRenderResult> render,
            Action<string> report)
        {
            _render = render ?? throw new ArgumentNullException(nameof(render));
            _report = report ?? (_ => { });
        }

        /// <param name="progress">(已完成份数, 总份数, 当前回路标签)——结果窗/进度窗展示用；null 表示不回调。</param>
        /// <param name="issueProgress">(已处理份数, 失败份数, 跳过份数)——每份处理完后回报累计异常数，
        /// 供 UX-003 进度窗的警告/失败计数使用；null 表示不回调。</param>
        internal PdfExportRun Run(IReadOnlyList<PdfExportTarget> targets,
            Action<int, int, string> progress = null,
            Action<int, int, int> issueProgress = null)
        {
            var run = new PdfExportRun { Total = targets?.Count ?? 0 };
            if (targets == null || targets.Count == 0) return run;
            bool reportedSettings = false;

            for (int index = 0; index < targets.Count; index++)
            {
                PdfExportTarget target = targets[index];
                progress?.Invoke(index + 1, targets.Count, target.Label);
                if (target.Skipped)
                {
                    run.AddExcluded(target);
                    if (target.Outcome != PdfPageOutcome.NotSelected)
                        _report("未出图 " + target.FrameHandle + "：" + target.LastError);
                    issueProgress?.Invoke(index + 1, run.Failed, run.Skipped);
                    continue;
                }
                if (string.IsNullOrWhiteSpace(target.MachineId)
                    || string.IsNullOrWhiteSpace(target.CircuitName))
                {
                    target.LastError = "缺少机台ID或回路名，未出图";
                    run.AddFailure(target.Label, target.LastError);
                    issueProgress?.Invoke(index + 1, run.Failed, run.Skipped);
                    continue;
                }

                PdfRenderResult rendered;
                try
                {
                    rendered = _render(target) ?? PdfRenderResult.Fail("出图没有返回结果。");
                }
                catch (System.Exception ex)
                {
                    rendered = PdfRenderResult.Fail(ex.Message);
                }
                if (!rendered.Ok)
                {
                    target.LastError = "出图失败：" + rendered.Error;
                    run.AddFailure(target.Label, target.LastError, rendered.Details);
                    issueProgress?.Invoke(index + 1, run.Failed, run.Skipped);
                    continue;
                }
                run.Rendered++;
                if (!reportedSettings && rendered.Details.Count > 0)
                {
                    reportedSettings = true;
                    _report("出图设置：" + rendered.Details[0]);
                }
                issueProgress?.Invoke(index + 1, run.Failed, run.Skipped);
            }
            return run;
        }
    }
}
