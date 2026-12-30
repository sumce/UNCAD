using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Contracts;
using UNCAD.UI;
using UNCAD.Infra;
using UNCAD.Infra.RouteWeb;

namespace UNCAD.Features.ConfigCenter
{
    /// <summary>
    /// 配置中心 U1SET：所有功能的配置集中在一个窗口（3.0 WPF 版，D-038，P1 导航枢纽：
    /// 概览/绘制/统计/样式/启动/机台/清单/Downstream/颜色/输出与分享/日志与记录）。
    /// 旧的“功能命令打开指定页签”入口（Show(0/1/2)）已废弃，统一只通过 U1SET 打开。
    /// </summary>
    [Feature("settings", "配置中心",
        Commands = CommandIds.Settings,
        Description = "统一配置所有功能")]
    public sealed class SettingsFeature : CommandBase
    {
        [CommandMethod(CommandIds.Settings)]
        public void UncadSet() => Run();

        protected override void Execute(CadContext ctx)
        {
            if (!Show())
            {
                // 「保存来源并刷新」可在窗口内独立完成，关闭不代表撤回已执行的操作。
                ctx.Operation?.Cancel("已关闭配置中心，未提交整页设置。");
                return;
            }
            ctx.Write("\n[U1SET] 配置已保存。");
        }

        internal static bool Show()
        {
            var window = new SettingsWindow(0);
            window.StartupPage.WebStatus.Text = RouteWebService.Status;
            window.StartupPage.OpenWeb.IsEnabled = RouteWebService.Running;
            window.StartupPage.OpenWeb.Click += (_, __) =>
                window.StartupPage.WebStatus.Text = RouteWebService.OpenBrowser() ?? RouteWebService.Status;
            ModalWindowHost.Show(window);
            if (!window.Confirmed) return false;
            // 保存异常交由 CommandBase 记录失败，不能捕获后按成功收尾。
            window.Save();
            if (!RouteWebService.ApplySettings())
                System.Windows.MessageBox.Show(RouteWebService.Status, "UNCAD · Web 3D");
            return true;
        }
    }
}
