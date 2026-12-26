using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.Windows;
using UNCAD.Infra;

namespace UNCAD.UI
{
    public static class RibbonBuilder
    {
        public const string TabId = "UNCAD.Ribbon.Tab";
        public const string TabTitle = "UNCAD";
        // 给四字标题留出边距，同时让前三组工具可在 1024 DIP 下展开。
        private const double LargeButtonMinWidth = 58;
        private static readonly ICommand CommandHandler = new CadRibbonCommandHandler();
        private static bool _eventsAttached;
        private static bool _idleAttached;
        private static bool _building;
        private static DateTime _retryAfterUtc;
        private static RibbonTab _ownedTab;

        public static void Build()
        {
            AttachEvents();
            TryBuildSafely();
        }

        public static void Terminate()
        {
            if (_eventsAttached)
            {
                ComponentManager.ItemInitialized -= OnRibbonItemInitialized;
                _eventsAttached = false;
            }
            if (_idleAttached)
            {
                Autodesk.AutoCAD.ApplicationServices.Application.Idle -= OnApplicationIdle;
                _idleAttached = false;
            }
            _ownedTab = null;
        }

        private static void AttachEvents()
        {
            if (!_eventsAttached)
            {
                ComponentManager.ItemInitialized += OnRibbonItemInitialized;
                _eventsAttached = true;
            }
            if (!_idleAttached)
            {
                Autodesk.AutoCAD.ApplicationServices.Application.Idle += OnApplicationIdle;
                _idleAttached = true;
            }
        }

        private static void OnRibbonItemInitialized(object sender, RibbonItemEventArgs args)
            => TryBuildSafely();

        private static void OnApplicationIdle(object sender, EventArgs args)
            => TryBuildSafely();

        private static void TryBuildSafely()
        {
            if (_building || DateTime.UtcNow < _retryAfterUtc) return;
            try
            {
                _building = true;
                if (!TryBuild()) return;
                if (_idleAttached)
                {
                    Autodesk.AutoCAD.ApplicationServices.Application.Idle -= OnApplicationIdle;
                    _idleAttached = false;
                }
            }
            catch (Exception ex)
            {
                _retryAfterUtc = DateTime.UtcNow.AddSeconds(2);
                Log.Error("Ribbon registration failed", ex);
                Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager
                    .MdiActiveDocument?.Editor.WriteMessage("\n[Ribbon] " + ex.Message);
            }
            finally { _building = false; }
        }

        private static bool TryBuild()
        {
            RibbonControl ribbon = ComponentManager.Ribbon;
            if (ribbon == null) return false;
            RibbonTab existing = ribbon.Tabs.Cast<RibbonTab>()
                .FirstOrDefault(t => string.Equals(t.Id, TabId,
                    StringComparison.Ordinal));
            if (existing != null && ReferenceEquals(existing, _ownedTab))
            {
                existing.IsVisible = true;
                return true;
            }

            RibbonTab tab = existing ?? new RibbonTab();
            SynchronizeTab(tab);
            _ownedTab = tab;
            if (existing == null) ribbon.Tabs.Add(tab);
            Log.Info((existing == null ? "Ribbon registered: " : "Ribbon upgraded: ")
                + TabTitle);
            return true;
        }

        internal static void SynchronizeTab(RibbonTab tab)
        {
            if (tab == null) throw new ArgumentNullException(nameof(tab));
            RibbonPanel[] panels = RibbonCatalog.Panels.Select(BuildPanel).ToArray();
            tab.Id = TabId;
            tab.Title = TabTitle;
            tab.IsVisible = true;
            tab.Panels.Clear();
            foreach (RibbonPanel panel in panels) tab.Panels.Add(panel);
        }

        private static RibbonPanel BuildPanel(RibbonPanelDefinition definition)
        {
            var source = new RibbonPanelSource { Title = definition.Title };
            // 读取宿主实际文字明暗，不修改 AutoCAD 主题或 WPF 全局资源。
            var theme = ComponentManager.CurrentTheme;
            bool lightBackground = theme != null && theme.CheckAccess()
                && theme.Ribbon?.ItemStyle?.TextForeground is SolidColorBrush ink
                && (299 * ink.Color.R + 587 * ink.Color.G + 114 * ink.Color.B) < 128000;
            foreach (var column in definition.Columns)
            {
                if (column.Count == 1)
                {
                    source.Items.Add(CreateButton(column[0], RibbonItemSize.Large, lightBackground));
                    continue;
                }

                var rows = new RibbonRowPanel { SubPanelResizeStyle = RibbonRowPanelResizeStyle.NeverHideText };
                foreach (var item in column)
                {
                    if (rows.Items.Count > 0) rows.Items.Add(new RibbonRowBreak());
                    rows.Items.Add(CreateButton(item, RibbonItemSize.Standard, lightBackground));
                }
                source.Items.Add(rows);
            }
            return new RibbonPanel { Source = source, ResizeStyle = RibbonResizeStyles.NeverHideText };
        }

        private static RibbonButton CreateButton(RibbonItemDefinition definition, RibbonItemSize size,
            bool lightBackground)
        {
            RibbonButton button;
            if (definition.IsMenu)
            {
                var menu = new RibbonSplitButton
                {
                    IsSplit = false,
                    IsSynchronizedWithCurrentItem = false,
                    ListStyle = RibbonSplitButtonListStyle.List,
                    ListImageSize = RibbonImageSize.Standard
                };
                foreach (var child in definition.Children)
                    menu.Items.Add(CreateButton(child, RibbonItemSize.Standard, lightBackground));
                button = menu;
            }
            else
            {
                button = new RibbonButton
                {
                    CommandParameter = definition.Command,
                    CommandHandler = CommandHandler
                };
            }

            button.Text = definition.Caption;
            button.ShowText = true;
            button.ShowImage = true;
            button.Size = size;
            button.Orientation = size == RibbonItemSize.Large ? Orientation.Vertical : Orientation.Horizontal;
            if (size == RibbonItemSize.Large) button.MinWidth = LargeButtonMinWidth;
            button.ToolTip = new RibbonToolTip
            {
                Title = definition.Text,
                Command = definition.Command,
                Content = definition.ToolTip,
                IsProgressive = false
            };
            button.Image = RibbonIconFactory.Create(definition.IconCommand, 16, lightBackground);
            button.LargeImage = RibbonIconFactory.Create(definition.IconCommand, 32, lightBackground);
            return button;
        }

        private sealed class CadRibbonCommandHandler : ICommand
        {
            event EventHandler ICommand.CanExecuteChanged { add { } remove { } }

            public bool CanExecute(object parameter)
                => Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager
                    .MdiActiveDocument != null && ResolveCommand(parameter).Length > 0;

            public void Execute(object parameter)
            {
                string command = ResolveCommand(parameter);
                if (command.Length == 0) return;
                Autodesk.AutoCAD.ApplicationServices.Document document =
                    Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
                document?.SendStringToExecute(command + " ", true, false, true);
            }

            private static string ResolveCommand(object parameter)
            {
                object value = parameter;
                if (parameter is RibbonButton button) value = button.CommandParameter;
                else if (parameter is RibbonMenuItem menuItem) value = menuItem.CommandParameter;
                return (Convert.ToString(value) ?? "").Trim();
            }
        }
    }
}
