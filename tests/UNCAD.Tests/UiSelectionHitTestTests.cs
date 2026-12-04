using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("WpfUiSerial")]
    public sealed class UiSelectionHitTestTests
    {
        [Fact]
        public void TrySelectDoubleClickedRow_SyncsClickedRowAndRejectsHeadersAndEmptyArea()
        {
            RunSta(() =>
            {
                var row0 = "Option0";
                var row1 = "Option1";
                var grid = new DataGrid
                {
                    Width = 400,
                    Height = 200,
                    AutoGenerateColumns = true,
                    ItemsSource = new[] { row0, row1 }
                };
                var header = new DataGridColumnHeader { Content = "Col" };
                grid.Columns.Add(new DataGridTextColumn { Header = header });

                bool? lastResult = null;
                grid.AddHandler(Mouse.MouseDownEvent,
                    new MouseButtonEventHandler((s, e) =>
                        lastResult = UiShell.TrySelectDoubleClickedRow(grid, e)),
                    handledEventsToo: true);

                var host = new Window { Width = 420, Height = 240, Content = grid };
                host.Show();
                Pump();
                grid.UpdateLayout();
                grid.SelectedIndex = 0;

                var row1Container = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(1);
                Assert.NotNull(row1Container);
                row1Container.ApplyTemplate();

                // Reset back to row0 after row1Container generation, then test row1 hit-test
                // while SelectedIndex is still 0.
                grid.SelectedIndex = 0;
                lastResult = null;
                row1Container.RaiseEvent(new MouseButtonEventArgs(
                    Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = Mouse.MouseDownEvent
                });
                Assert.True(lastResult);
                Assert.Equal(row1, grid.SelectedItem);

                // 2) Reset to row0, then double-click header -> must NOT confirm row0.
                grid.SelectedIndex = 0;
                lastResult = null;
                header.RaiseEvent(new MouseButtonEventArgs(
                    Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = Mouse.MouseDownEvent
                });
                Assert.False(lastResult);
                Assert.Equal(row0, grid.SelectedItem);

                // 3) Double-click empty DataGrid background -> must NOT confirm row0.
                lastResult = null;
                grid.RaiseEvent(new MouseButtonEventArgs(
                    Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = Mouse.MouseDownEvent
                });
                Assert.False(lastResult);

                // 4) Right-button click on a real row -> ignored.
                lastResult = null;
                row1Container.RaiseEvent(new MouseButtonEventArgs(
                    Mouse.PrimaryDevice, 0, MouseButton.Right)
                {
                    RoutedEvent = Mouse.MouseDownEvent
                });
                Assert.False(lastResult);

                // 5) FindVisualAncestor safely traverses ContentElement (Run) without throwing.
                var run = new Run("label");
                _ = new TextBlock(run);
                Assert.Null(UiShell.FindVisualAncestor<DataGridRow>(run));

                host.Close();
            });
        }

        [Fact]
        public void TrySelectClickedListBoxItem_SelectsClickedItemAndIgnoresNonItemArea()
        {
            RunSta(() =>
            {
                var listBox = new ListBox
                {
                    Width = 260,
                    Height = 160,
                    ItemsSource = new[] { "M01", "M02", "M03" }
                };
                bool? lastResult = null;
                listBox.AddHandler(Mouse.MouseUpEvent,
                    new MouseButtonEventHandler((s, e) =>
                        lastResult = UiShell.TrySelectClickedListBoxItem(listBox, e)),
                    handledEventsToo: true);

                var host = new Window { Width = 300, Height = 200, Content = listBox };
                host.Show();
                Pump();
                listBox.UpdateLayout();
                listBox.SelectedIndex = 0;

                var item2 = (ListBoxItem)listBox.ItemContainerGenerator.ContainerFromIndex(2);
                Assert.NotNull(item2);

                lastResult = null;
                listBox.RaiseEvent(new MouseButtonEventArgs(
                    Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = Mouse.MouseUpEvent
                });
                Assert.False(lastResult);
                Assert.Equal("M01", listBox.SelectedItem);

                lastResult = null;
                item2.RaiseEvent(new MouseButtonEventArgs(
                    Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = Mouse.MouseUpEvent
                });
                Assert.True(lastResult);
                Assert.Equal("M03", listBox.SelectedItem);

                host.Close();
            });
        }

        private static void RunSta(Action action)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }
}
