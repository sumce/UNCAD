using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UNCAD.Core.RouteAi;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("WpfUiSerial")]
    public sealed class AiWindowTests
    {
        private static byte[] Image()
        {
            string path = Environment.GetEnvironmentVariable("UNCAD_TEST_AI_IMAGE");
            if (!string.IsNullOrWhiteSpace(path)) return File.ReadAllBytes(path);
            using var stream = new MemoryStream();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1,1,96,96,PixelFormats.Bgr24,null,
                new byte[] { 46,34,24 },3)));
            encoder.Save(stream);
            return stream.ToArray();
        }

        [Fact]
        public void ExplicitSendAndAcceptanceRequiredEveryTimeTheDataChanges()
        {
            ReviewUiTest.Run(() =>
            {
                int sends = 0, previews = 0, closed = 0;
                var window = new AiRouteWindow(Image(),"DEMO",0,"gpt-4.1  ·  https://api.openai.com/v1/responses",
                    token => { sends++; return Task.FromResult(AiRouteTests.Example); },
                    plan => { previews++; return null; }, () => closed++);
                try
                {
                    ReviewUiTest.Show(window);
                    ReviewUiTest.Capture(window, "xai", "UNCAD_AI_SHOTS");
                    Assert.Equal(0,sends);
                    Assert.False(window.DrawButton.IsEnabled);
                    ReviewUiTest.Click(window.SendButton);
                    ReviewUiTest.Settle(window);
                    Assert.Equal(1,sends);
                    Assert.Equal(5,window.Rows.Items.Count);
                    Assert.Equal(0,previews);
                    Assert.True(window.WebButton.IsEnabled);
                    ReviewUiTest.Click(window.WebButton);
                    Assert.Equal(1,previews);
                    window.Reviewed.IsChecked = true;
                    Assert.True(window.DrawButton.IsEnabled);
                    window.Rows.SelectedIndex = 3;
                    ReviewUiTest.Capture(window, "xai-checked", "UNCAD_AI_SHOTS");
                    int previous = closed;
                    window.Editor.AppendText(" ");
                    Assert.True(closed > previous);
                    Assert.False(window.DrawButton.IsEnabled);
                    Assert.False(window.WebButton.IsEnabled);
                    Assert.Empty(window.Overlay.Children);
                    Assert.Null(window.Accepted);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void UnclearStartAndUnappliedEditsRequireExplicitReview()
        {
            ReviewUiTest.Run(() =>
            {
                var window = new AiRouteWindow(Image(),"DEMO",0,"本地",null,null,null);
                try
                {
                    ReviewUiTest.Show(window,1.25);
                    window.SetJson(AiRouteTests.Example.Replace("true","false"));
                    Assert.Equal(Visibility.Visible,window.ConfirmButton.Visibility);
                    Assert.False(window.WebButton.IsEnabled);
                    ReviewUiTest.Click(window.ReverseButton);
                    Assert.False(window.Reviewed.IsEnabled);
                    ReviewUiTest.Click(window.ConfirmButton);
                    Assert.True(window.WebButton.IsEnabled);
                    Assert.True(AiRoutePlan.Parse(window.Editor.Text).UpstreamCertain);
                    window.Reviewed.IsChecked = true;
                    window.Rows.SelectedIndex = 0;
                    Assert.True(window.DrawButton.IsEnabled);
                    window.LengthBox.Text = "2800";
                    Assert.False(window.DrawButton.IsEnabled);
                    Assert.False(window.WebButton.IsEnabled);
                    Assert.False(window.SaveButton.IsEnabled);
                    ReviewUiTest.Click(window.ApplyLength);
                    Assert.Equal(2800,AiRoutePlan.Parse(window.Editor.Text).Cables[0].Length);
                    Assert.True(window.WebButton.IsEnabled);
                    Assert.False(window.DrawButton.IsEnabled);
                    Assert.True(window.Reviewed.IsEnabled);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void OfflineImportAndFixingALengthDoNotSendAnImage()
        {
            ReviewUiTest.Run(() =>
            {
                var window = new AiRouteWindow(Image(),"DEMO",0,"本地",null,null,null);
                try
                {
                    ReviewUiTest.Show(window,1.25);
                    Assert.False(window.SendButton.IsEnabled);
                    window.SetJson(AiRouteTests.Example.Replace("3000","null"));
                    Assert.False(window.Reviewed.IsEnabled);
                    Assert.Contains("C1",window.Status.Text);
                    window.SetJson(AiRoutePlan.SetLength(window.Editor.Text,0,"3800"));
                    Assert.True(window.Reviewed.IsEnabled);
                    Assert.Equal(3800,AiRoutePlan.Parse(window.Editor.Text).Cables[0].Length);
                    ReviewUiTest.Click(window.ReverseButton);
                    Assert.Equal(3800,AiRoutePlan.Parse(window.Editor.Text).Cables[2].Length);
                    window.Rows.SelectedIndex = 1;
                    ReviewUiTest.Capture(window, "xai-compact", "UNCAD_AI_SHOTS");
                    Assert.True(window.ImageFrame.ActualWidth > 300);
                }
                finally { window.Close(); }
            });
        }
    }
}
