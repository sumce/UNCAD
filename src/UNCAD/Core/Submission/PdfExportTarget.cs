namespace UNCAD.Core.Submission
{
    /// <summary>一个图框对应一页。多个图框可共享同一最终 PDF 路径。</summary>
    public sealed class PdfExportTarget
    {
        public string MachineId { get; set; } = "";
        public string CircuitName { get; set; } = "";
        /// <summary>
        /// D-057：回路的上游编号。机台内有同名回路（上游编号不同）时非空——文件名
        /// 带上它区分两条回路；名字唯一时为空，文件名不变。
        /// </summary>
        public string UpstreamId { get; set; } = "";
        /// <summary>预览显示实际台账上游，单回路文件名仍只对同名回路加上游。</summary>
        public string DisplayUpstream { get; set; } = "";
        /// <summary>图框块参照句柄：用于把出图任务映射回具体图框，也便于日志定位。</summary>
        public string FrameHandle { get; set; } = "";
        public double FrameWidth { get; set; }
        public double FrameHeight { get; set; }
        public int PageNumber { get; set; }
        /// <summary>本份 PDF 的最终输出路径（命令层按输出布局 + 唯一文件名预先分配）。</summary>
        public string FilePath { get; set; } = "";
        /// <summary>本份出图失败时的原因（结果窗展示用；成功为空）。</summary>
        public string LastError { get; set; } = "";
        /// <summary>预检跳过，不进入打印引擎；LastError 保留原因。</summary>
        public bool Skipped { get; set; }

        public void MarkSkipped(string reason)
        {
            Skipped = true;
            LastError = reason ?? "";
            FilePath = "";
            PageNumber = 0;
        }

        public string Label
            => (CircuitName ?? "").Length > 0 ? CircuitName : "(未识别回路)";
    }
}
