using System;
using System.IO;
using UNCAD.Core.IO;

namespace UNCAD.Infra
{
    /// <summary>供两个批打入口共用。绘图仪、校验及可选签章完成后才替换用户文件。</summary>
    internal static class BatchPlotOutput
    {
        // ZBP 兼容命令可在首次 U1BP 之前调用，由 BatchPlotHost 取此委托。
        public static void Publish(string target, Action<string> render)
        {
            if (render == null) throw new ArgumentNullException(nameof(render));
            using var batch = new FileBatchRollback(new[] { target });
            batch.WriteStaged(target, staged =>
            {
                try
                {
                    render(staged);
                    if (!File.Exists(staged) || new FileInfo(staged).Length == 0)
                        throw new InvalidDataException("未生成有效的打印文件，保留原文件。");
                }
                finally
                {
                    // LA 对临时 PDF 加盖签章时会留下未盖章的旁路副本。
                    FileCleanup.TryDelete(staged + ".bak");
                }
            });
            batch.Complete();
        }
    }
}
