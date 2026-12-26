using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using Autodesk.Windows;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    public class RibbonBuilderSmokeTests
    {
        [Fact]
        public void EveryCatalogPanel_BuildsWithAutoCadSupportedItemTypes()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    MethodInfo buildPanel = typeof(RibbonBuilder).GetMethod("BuildPanel",
                        BindingFlags.Static | BindingFlags.NonPublic);
                    Assert.NotNull(buildPanel);

                    foreach (RibbonPanelDefinition definition in RibbonCatalog.Panels)
                    {
                        var panel = (RibbonPanel)buildPanel.Invoke(null, new object[] { definition });
                        Assert.Equal(definition.Title, panel.Source.Title);
                        var buttons = new System.Collections.Generic.List<RibbonButton>();
                        Assert.Contains(panel.Source.Items, item => item is RibbonRowPanel);
                        Assert.Contains(panel.Source.Items, item => item is RibbonButton);
                        foreach (RibbonItem column in panel.Source.Items)
                        {
                            if (column is RibbonRowPanel stack)
                            {
                                Assert.Equal(5, stack.Items.Count);
                                for (int i = 0; i < stack.Items.Count; ++i)
                                {
                                    if (i % 2 != 0) Assert.IsType<RibbonRowBreak>(stack.Items[i]);
                                    else buttons.Add(CheckButton(stack.Items[i], false));
                                }
                            }
                            else buttons.Add(CheckButton(column, true));
                        }

                        Assert.Equal(definition.Items.Count, buttons.Count);
                        for (int i = 0; i < buttons.Count; ++i)
                        {
                            var item = definition.Items[i];
                            var button = buttons[i];
                            Assert.Equal(item.Caption, button.Text);
                            var tip = Assert.IsType<RibbonToolTip>(button.ToolTip);
                            Assert.Equal(item.ToolTip, tip.Content);
                            Assert.False(string.IsNullOrWhiteSpace(tip.Title));
                            if (item.IsMenu)
                            {
                                var menu = Assert.IsType<RibbonSplitButton>(button);
                                Assert.False(menu.IsSplit);
                                Assert.False(menu.IsSynchronizedWithCurrentItem);
                                Assert.Equal(item.Children.Select(c => c.Command),
                                    menu.Items.Cast<RibbonButton>().Select(c => c.CommandParameter as string));
                                Assert.All(menu.Items, child => Assert.NotNull(Assert.IsType<RibbonButton>(child).CommandHandler));
                            }
                            else
                            {
                                Assert.IsType<RibbonButton>(button);
                                Assert.Equal(item.Command, button.CommandParameter);
                                Assert.NotNull(button.CommandHandler);
                                Assert.Equal(item.Command, tip.Command);
                                Assert.DoesNotContain(item.Command + " ", button.Text);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    failure = ex is TargetInvocationException invocation && invocation.InnerException != null
                        ? invocation.InnerException : ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Ribbon construction timed out.");
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        private static RibbonButton CheckButton(RibbonItem item, bool large)
        {
            var button = Assert.IsAssignableFrom<RibbonButton>(item);
            Assert.True(button.ShowText && button.ShowImage);
            Assert.NotNull(button.Image);
            Assert.NotNull(button.LargeImage);
            Assert.InRange(button.Text.Length, 1, 8);
            if (large) Assert.True(button.MinWidth >= 54);
            Assert.Equal(large ? RibbonItemSize.Large : RibbonItemSize.Standard, button.Size);
            Assert.Equal(large ? System.Windows.Controls.Orientation.Vertical
                : System.Windows.Controls.Orientation.Horizontal, button.Orientation);
            return button;
        }

        [Fact]
        public void SynchronizeTab_ReplacesStalePanelsWithCurrentCatalog()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var tab = new RibbonTab { Id = RibbonBuilder.TabId, Title = "UNCAD" };
                    tab.Panels.Add(new RibbonPanel
                    {
                        Source = new RibbonPanelSource { Title = "旧版 U1X" }
                    });

                    RibbonBuilder.SynchronizeTab(tab);

                    Assert.Equal(RibbonCatalog.Panels.Count, tab.Panels.Count);
                    Assert.DoesNotContain(tab.Panels,
                        panel => panel.Source.Title == "旧版 U1X");
                    Assert.Equal(RibbonCatalog.Panels.Select(panel => panel.Title),
                        tab.Panels.Select(panel => panel.Source.Title));
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Ribbon synchronization timed out.");
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        [Fact]
        public void Registration_UsesStableIdAndBuildsPanelsBeforeClearingOldOnes()
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            string source = File.ReadAllText(Path.Combine(root, "src", "UNCAD", "UI",
                "RibbonBuilder.cs"));

            Assert.DoesNotContain("t.Title == TabTitle", source);
            int build = source.IndexOf(
                "RibbonCatalog.Panels.Select(BuildPanel).ToArray()",
                StringComparison.Ordinal);
            int clear = source.IndexOf("tab.Panels.Clear()", StringComparison.Ordinal);
            Assert.True(build >= 0 && build < clear);
        }
    }
}
