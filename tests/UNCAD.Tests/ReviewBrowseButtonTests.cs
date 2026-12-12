using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls.Primitives;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("WpfUiSerial")]
    public sealed class ReviewBrowseButtonTests
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Browse_ReturnsToSameReviewOrCancelsWithoutConfirming(bool safe)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                BatchFillConfirmationWindow window = null;
                bool closed = false;
                try
                {
                    window = new BatchFillConfirmationWindow(new List<BatchFillConfirmationRow>
                    {
                        new BatchFillConfirmationRow("3A5F", "M-01", "设备", "有", 2)
                    });
                    window.Closed += (sender, args) => closed = true;
                    Assert.Equal(Visibility.Collapsed, window.BrowseDrawingButton.Visibility);
                    int calls = 0;
                    ReviewBrowseButton.Bind(window, window.BrowseDrawingButton, () =>
                    {
                        calls++;
                        return safe;
                    });
                    Assert.Equal(Visibility.Visible, window.BrowseDrawingButton.Visibility);
                    window.Show();
                    window.BatchGrid.SelectedIndex = 0;
                    object selected = window.BatchGrid.SelectedItem;
                    Assert.NotNull(selected);
                    window.BrowseDrawingButton.RaiseEvent(
                        new RoutedEventArgs(ButtonBase.ClickEvent, window.BrowseDrawingButton));
                    Assert.Equal(1, calls);
                    Assert.False(window.Confirmed);
                    Assert.Equal(!safe, closed);
                    if (safe)
                    {
                        Assert.Same(selected, window.BatchGrid.SelectedItem);
                        Assert.True(window.IsVisible);
                        window.BrowseDrawingButton.RaiseEvent(
                            new RoutedEventArgs(ButtonBase.ClickEvent, window.BrowseDrawingButton));
                        Assert.Equal(2, calls);
                        Assert.False(window.Confirmed);
                        Assert.False(closed);
                    }
                }
                catch (Exception ex) { failure = ex; }
                finally { if (window != null && !closed) window.Close(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }
    }
}
