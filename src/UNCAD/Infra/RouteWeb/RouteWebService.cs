using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;

namespace UNCAD.Infra.RouteWeb
{
    /// <summary>Lifecycle is owned by Bootstrap/U1SET on the CAD UI thread. Launch is always explicit.</summary>
    internal static class RouteWebService
    {
        internal static readonly RouteWebFeed Feed = new RouteWebFeed();
        private static LoopbackWebHost _host;
        internal static string Status { get; private set; } = Disabled;
        internal static bool Running => _host?.Listening == true;
        private const string Disabled = "未开启。请在 U1SET 的「界面与启动」中开启 Web 3D 并保存。";

        internal static bool ApplySettings()
        {
            try
            {
                if (!Settings.GetBool(ConfigKeys.RouteWebEnabled, false))
                {
                    Stop();
                    return true;
                }
                if (!LoopbackWebHost.TryPort(Settings.Get(ConfigKeys.RouteWebPort, "0"), out int port))
                {
                    Stop();
                    Status = "Web 3D 端口无效。请在 U1SET 中使用 0 或 1024 至 65535。";
                    return false;
                }
                if (Running && _host.RequestedPort == port) return true;
                Stop();
                _host = new LoopbackWebHost(Feed, port);
                Status = "运行中 · " + _host.Origin + " · 仅本机可用";
                return true;
            }
            catch (Exception ex)
            {
                Status = ex is FileNotFoundException ? "Web 3D 资源不完整，请重新安装 UNCAD。"
                    : ex is SocketException error && error.SocketErrorCode == SocketError.AccessDenied
                        ? "Web 3D 无法监听本机端口，请检查系统的端口使用权限。"
                        : "Web 3D 启动失败。请检查端口占用，或在 U1SET 中将端口改为 0。";
                Log.Warn(Status + " (" + ex.GetType().Name + ")");
                return false;
            }
        }

        internal static string OpenBrowser()
        {
            if (!Running && (!ApplySettings() || !Running)) return Status;
            try
            {
                using var process = Process.Start(new ProcessStartInfo(_host.LaunchUrl) { UseShellExecute = true });
                return null;
            }
            catch (Exception)
            {
                // Shell errors may contain the full URL, including the session credential.
                return "无法打开 Web 3D，请检查系统默认浏览器。";
            }
        }

        internal static void Stop()
        {
            var old = _host;
            _host = null;
            Status = Disabled;
            try { old?.Dispose(); }
            catch (Exception ex) { Log.Warn("Web 3D shutdown: " + ex.GetType().Name); }
        }
    }
}
