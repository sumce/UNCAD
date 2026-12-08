using System;
using System.IO;
using System.Linq;
using System.Reflection;
#if AUTOCAD
using Autodesk.AutoCAD.ApplicationServices;
#endif

namespace ZwcadBatchPlot;

/// <summary>
/// UNCAD 宿主接缝（D-062，UNCAD 集成补丁，非上游代码）。
/// LA 批量打印以源码形式内嵌进 UNCAD 后：
/// - 授权由 UNCAD 的在线授权统一把关（<see cref="EnsureAllowed"/>）；
/// - 自动加载、菜单、PGP 快捷键等“安装类”行为由 UNCAD 安装包/Ribbon 接管，
///   不再执行上游的自安装逻辑（<see cref="SkipInstall"/>）。
/// 独立运行（未内嵌）时一切行为与上游 v1.15.14 相同。
/// </summary>
public static class BatchPlotHost
{
    private static readonly object Sync = new object();
    private static bool? _hosted;
    private static Action<string>? _commandGate;

    /// <summary>UNCAD.dll 与本插件同目录（UNCAD Bundle）或已加载时视为 UNCAD 宿主。</summary>
    public static bool HostedByUncad => _hosted ??= DetectUncad();

    /// <summary>由 UNCAD 命令入口注入授权门禁（抛异常即拒绝执行）。</summary>
    public static void Configure(Action<string> commandGate)
    {
        lock (Sync)
        {
            _commandGate = commandGate;
            _hosted = true;
        }
    }

    /// <summary>
    /// 每个 [CommandMethod] 入口调用。未内嵌时不拦截；内嵌时优先走 UNCAD 注入的
    /// 门禁，尚未注入则反射调用 UNCAD.Infra.ProductMetadata.EnsureCommandAllowed，
    /// 保证兼容命令 ZBP_* 也不能绕过在线授权。
    /// </summary>
    public static void EnsureAllowed(string command)
    {
        if (!HostedByUncad) return;
        Action<string>? gate = _commandGate;
        if (gate != null)
        {
            gate(command);
            return;
        }

        try
        {
            Type? metadata = Type.GetType("UNCAD.Infra.ProductMetadata, UNCAD",
                throwOnError: false);
            MethodInfo? ensure = metadata?.GetMethod("EnsureCommandAllowed",
                BindingFlags.Public | BindingFlags.Static);
            if (ensure != null)
            {
                ensure.Invoke(null, new object[] { command });
                return;
            }
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            // 把 UNCAD 的授权异常原样抛给 CAD 命令行，保留“运行 UNC_LOGIN”提示。
            throw ex.InnerException;
        }

        throw new InvalidOperationException(
            "UNCAD 授权校验不可用，已拒绝执行批量打印命令（" + command + "）。");
    }

    /// <summary>
    /// 上游的“安装自动加载 / 安装 Ribbon”等命令在 UNCAD 里没有意义：安装包与
    /// Ribbon 已由 UNCAD 统一管理。返回 true 表示已跳过，调用方直接 return。
    /// </summary>
    public static bool SkipInstall(string command, string feature)
    {
        if (!HostedByUncad) return false;
#if AUTOCAD
        try
        {
            Document? doc = Application.DocumentManager.MdiActiveDocument;
            doc?.Editor.WriteMessage("\n[U1BP] 已随 UNCAD 安装包与 Ribbon 统一加载，"
                + feature + "不需要单独执行（" + command + " 已跳过）。");
        }
        catch
        {
            // 没有文档上下文时静默跳过即可。
        }
#endif
        return true;
    }

    private static bool DetectUncad()
    {
        try
        {
            string? directory = Path.GetDirectoryName(typeof(BatchPlotHost).Assembly.Location);
            if (!string.IsNullOrWhiteSpace(directory)
                && File.Exists(Path.Combine(directory, "UNCAD.dll")))
            {
                return true;
            }

            return AppDomain.CurrentDomain.GetAssemblies().Any(assembly =>
                string.Equals(assembly.GetName().Name, "UNCAD",
                    StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }
}
