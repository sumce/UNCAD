using System;
using System.Globalization;
using Microsoft.Win32;
using UNCAD.Infra;
using Wpf.Ui.Appearance;

namespace UNCAD.UI
{
    /// <summary>
    /// 插件窗体主题偏好的唯一解析入口（UX-001）：
    /// <list type="bullet">
    /// <item><c>light</c>（默认）/ <c>dark</c>：U1SET「界面与启动」里手动选择；</item>
    /// <item><c>system</c>：读取 Windows「应用模式」(<c>AppsUseLightTheme</c>)；</item>
    /// <item>未知/空值一律回落浅色，损坏的注册表值不会让窗体打不开。</item>
    /// </list>
    /// 只决定窗体级主题；WPF-UI 字典仍由 <see cref="UiShell.ApplyFluentTheme(Window, ApplicationTheme)"/>
    /// 按窗口合并，绝不触碰 AutoCAD 的 <c>Application.Current</c> 资源（D-038）。
    /// 「跟随 CAD 主题」不在本轮范围：AutoCAD 深/浅色来自其自身配置，与 Windows 应用模式不保证一致，
    /// 读取 CAD 注册表属于未验证的宿主耦合，需单独决策。
    /// </summary>
    internal static class UiThemePreference
    {
        internal const string Light = "light";
        internal const string Dark = "dark";
        internal const string System = "system";

        private const string PersonalizeKey =
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        private const string AppsUseLightThemeValue = "AppsUseLightTheme";

        /// <summary>把配置值归一化为 light/dark/system；其他值回落 light。</summary>
        internal static string Normalize(string value)
        {
            string normalized = (value ?? "").Trim().ToLowerInvariant();
            if (normalized == Dark) return Dark;
            if (normalized == System) return System;
            return Light;
        }

        /// <summary>纯解析：偏好 + 系统应用模式 → 实际窗口主题（便于无注册表依赖的测试）。</summary>
        internal static ApplicationTheme Resolve(string preference, bool systemPrefersDark)
        {
            switch (Normalize(preference))
            {
                case Dark:
                    return ApplicationTheme.Dark;
                case System:
                    return systemPrefersDark ? ApplicationTheme.Dark : ApplicationTheme.Light;
                default:
                    return ApplicationTheme.Light;
            }
        }

        /// <summary>读取 U1SET 保存的偏好与 Windows 应用模式，得到实际窗口主题。</summary>
        internal static ApplicationTheme ResolveConfigured()
        {
            string preference;
            try { preference = Settings.Get(ConfigKeys.UiTheme, Light); }
            catch { preference = Light; }
            return Resolve(preference, SystemPrefersDark());
        }

        /// <summary>Windows「应用模式」是否为深色：读不到/异常时回落浅色（与默认一致）。</summary>
        internal static bool SystemPrefersDark()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(PersonalizeKey))
                {
                    object raw = key?.GetValue(AppsUseLightThemeValue);
                    if (raw == null) return false;
                    return Convert.ToInt32(raw, CultureInfo.InvariantCulture) == 0;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
