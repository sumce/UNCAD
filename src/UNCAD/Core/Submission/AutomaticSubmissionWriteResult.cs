namespace UNCAD.Core.Submission
{
    /// <summary>U1F、U1U 和 U1S 共享的 BOQ 写入结果。处理的记录数和替换的文件数分别统计。</summary>
    internal sealed class AutomaticSubmissionWriteResult
    {
        public string FilePath { get; set; }
        public int RecordCount { get; set; }
        public int AddedCount { get; set; }
        public int ReplacedCount { get; set; }
        public int MaterialCount { get; set; }
    }
}
