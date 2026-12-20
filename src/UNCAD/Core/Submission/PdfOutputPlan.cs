using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Text;

namespace UNCAD.Core.Submission
{
    public enum PdfOutputMode { PerMachine, Combined, PerFrame }

    public sealed class PdfPageOptions
    {
        public string Paper { get; set; } = "Auto";
        // 0 表示适配可打印区域，其余值表示 1:N，图纸单位为毫米。
        public double ScaleDenominator { get; set; }
    }

    public sealed class PdfOutputFile
    {
        public string FilePath { get; }
        public IReadOnlyList<PdfExportTarget> Pages { get; }

        internal PdfOutputFile(string filePath, IReadOnlyList<PdfExportTarget> pages)
        {
            FilePath = filePath;
            Pages = pages;
        }
    }

    /// <summary>预览与执行共享同一文件和页序。只在命令确认后才创建目录或写入页状态。</summary>
    public sealed class PdfOutputPlan
    {
        public PdfOutputMode Mode { get; }
        public IReadOnlyList<PdfOutputFile> Files { get; }
        public string Error { get; }

        /// <summary>每份文件的本次候选页数，独立于勾选、筛选和排序。这里不读取磁盘上的旧文件。</summary>
        internal IReadOnlyDictionary<PdfOutputFile, int> CandidatePageCounts(IEnumerable<PdfExportTarget> targets)
        {
            var eligible = targets.Where(p => !p.Skipped).ToList();
            var counts = eligible.GroupBy(p => p.MachineId, IdentityTextNormalizer.Comparer)
                .ToDictionary(g => g.Key, g => g.Count(), IdentityTextNormalizer.Comparer);
            return Files.ToDictionary(file => file, file =>
                Mode == PdfOutputMode.Combined ? eligible.Count
                : Mode == PdfOutputMode.PerMachine ? counts[file.Pages[0].MachineId] : 1);
        }

        internal PdfOutputPlan(PdfOutputMode mode, IReadOnlyList<PdfOutputFile> files, string error = "")
        {
            Mode = mode;
            Files = files;
            Error = error;
        }

        // 图框收集器已按图面阅读顺序排序。GroupBy 保留每组内的原始次序。
        internal static IEnumerable<IReadOnlyList<PdfExportTarget>> Group(
            PdfOutputMode mode, IReadOnlyList<PdfExportTarget> selection)
        {
            var pages = selection.Where(p => !p.Skipped).ToArray();
            if (pages.Length == 0) throw new ArgumentException("请至少勾选一个有效图框。");
            switch (mode)
            {
                case PdfOutputMode.PerMachine:
                    foreach (var group in pages.GroupBy(p => p.MachineId, IdentityTextNormalizer.Comparer))
                        yield return group.ToArray();
                    break;
                case PdfOutputMode.Combined:
                    yield return pages;
                    break;
                case PdfOutputMode.PerFrame:
                    foreach (var page in pages) yield return new[] { page };
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(mode));
            }
        }
    }
}
