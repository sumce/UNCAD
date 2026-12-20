using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Core.Submission
{
    /// <summary>D-068 的交付汇总。按发布后的页面状态计算，文件路径只计实际成功的份数。</summary>
    public sealed class PdfDeliverySummary
    {
        public PdfDeliverySummary(IReadOnlyList<PdfExportTarget> targets)
        {
            Targets = targets ?? Array.Empty<PdfExportTarget>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in Targets)
            {
                switch (target.Outcome)
                {
                    case PdfPageOutcome.Saved:
                        Saved++;
                        paths.Add(target.FilePath);
                        break;
                    case PdfPageOutcome.NotSelected: NotSelected++; break;
                    case PdfPageOutcome.Ineligible: Ineligible++; break;
                    case PdfPageOutcome.BatchAborted: Aborted++; break;
                    case PdfPageOutcome.Failed: Failed++; break;
                }
            }
            FileCount = paths.Count;
        }

        public IReadOnlyList<PdfExportTarget> Targets { get; }
        public int Saved { get; }
        public int FileCount { get; }
        public int NotSelected { get; }
        public int Ineligible { get; }
        public int Aborted { get; }
        public int Failed { get; }
        public int Issues => Ineligible + Aborted + Failed;
        public string Totals => $"成功 {Saved} 页"
            + (NotSelected == 0 ? "" : $" · 主动未选 {NotSelected} 页")
            + (Ineligible == 0 ? "" : $" · 资格不足 {Ineligible} 框")
            + (Aborted == 0 ? "" : $" · 整批中止 {Aborted} 页")
            + $" · 失败 {Failed} 页";

        public string Detail
        {
            get
            {
                string text = $"已保存 {FileCount} 个 PDF · {Totals}";
                if (Issues == 0) return text;
                if (FileCount > 0) text += "。部分输出，已成功的文件保留";
                // 同份文件因同一错误而整份失败时，只列一次原因，保留所有受影响的句柄。
                var reasons = Targets.Where(t => t.Outcome != PdfPageOutcome.Saved
                        && t.Outcome != PdfPageOutcome.NotSelected)
                    .GroupBy(t => t.LastError)
                    .Select(g => "图框 " + string.Join("、", g.Select(t => t.FrameHandle))
                        + " · " + g.Key);
                return text + "。" + string.Join("。", reasons);
            }
        }
    }
}
