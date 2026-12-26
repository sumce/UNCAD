using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Contracts;
using UNCAD.Infra;

namespace UNCAD.Features.BatchPlot
{
    /// <summary>
    /// U1BP 批量打印（D-062）：内嵌 LA 批量打印（MIT 许可，`vendor/la-batchplot`）。
    /// 图框库识别、矩形框扫描、单张打印，输出 PDF/PNG/JPG/DWF/拆 DWG。
    /// 上游的兼容命令 ZBP_* 仍可用，但统一走 UNCAD 在线授权；自动加载与
    /// 自带菜单的安装命令在 UNCAD 宿主下自动跳过（UNCAD Bundle/Ribbon 接管）。
    /// </summary>
    [Feature("batchplot", "批量打印", Commands = CommandIds.BatchPlotFeatureCommands,
        Description = "图框库/矩形框/单张批量打印：PDF、PNG、JPG、DWF、DWG")]
    public sealed class BatchPlotFeature : CommandBase
    {
        [CommandMethod(CommandIds.BatchPlot, CommandFlags.Session)]
        public void OpenBatchPlot() => Run();

        protected override void Execute(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.BatchPlot);
            // 注入 UNCAD 授权门禁，并让 LA 上游的菜单/自动加载安装器保持关闭。
            // 兼容命令 ZBP_* 在门禁注入前也会通过反射走同一授权检查。
            ZwcadBatchPlot.BatchPlotHost.Configure(command =>
                ProductMetadata.EnsureCommandAllowed(command), BatchPlotOutput.Publish);
            var commands = new ZwcadBatchPlot.BatchPlotCommands();
            commands.ShowBatchPlotWindow();
        }
    }
}
