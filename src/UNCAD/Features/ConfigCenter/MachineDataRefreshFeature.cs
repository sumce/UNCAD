using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Contracts;
using UNCAD.Core.Excel;
using UNCAD.Infra;

namespace UNCAD.Features.ConfigCenter
{
    /// <summary>Starts a non-blocking refresh of the configured machine workbook.</summary>
    [Feature("machine-data-refresh", "刷新机台数据",
        Commands = CommandIds.DataRefreshFeatureCommands,
        Description = "后台刷新机台数据并保留上一次成功快照")]
    public sealed class MachineDataRefreshFeature : CommandBase
    {
        [CommandMethod(CommandIds.DataRefresh)]
        public void RefreshMachineData() => Run();

        protected override void Execute(CadContext ctx)
        {
            string source = Settings.Get(ConfigKeys.FillExcelPath, "").Trim();
            // D-041：本地/UNC 文件与 HTTP/HTTPS 网络地址都支持显式刷新；
            // 网络地址只在这里或 U1SET 的“保存来源并刷新”按钮处下载。
            MachineDataRefreshStartStatus status = MachineDataRefreshCoordinator.Default
                .TryStartManualRefresh(source, out _, ctx.Operation);
            if (status == MachineDataRefreshStartStatus.NoSource)
            {
                const string reason = "尚未配置机台数据源，请先在 U1SET 中选择工作簿。";
                ctx.Operation?.Fail(reason);
                ctx.Write("\n[U1DATA] " + reason);
                return;
            }
            ctx.OperationDeferred = true;
            ctx.Write("\n[U1DATA] " + MachineRefreshOutcome.SourceLabel(source)
                + (status == MachineDataRefreshStartStatus.AlreadyRunning
                    ? " 正在刷新，已复用同一任务" : " 已开始后台刷新")
                + (MachineWorkbookSource.IsRemote(source) ? "（网络数据源，正在下载）" : "")
                + "。完成前继续使用已有快照，可在 U1SET 查看状态与操作记录。");
        }
    }
}
