using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using UNCAD.Core.QuickLine;
using UNCAD.Core.RouteAi;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using TextBlock = System.Windows.Controls.TextBlock;

namespace UNCAD.UI
{
    internal sealed partial class AiRouteWindow : FluentWindow
    {
        private readonly Func<CancellationToken, Task<string>> _recognize;
        private readonly Func<AiRoutePlan, string> _preview;
        private readonly Action _invalidate;
        private CancellationTokenSource _request;
        private AiRoutePlan _plan;
        private bool _closed;
        private readonly MatrixTransform _transform = new MatrixTransform();
        private Point _previous;
        internal AiRoutePlan Accepted { get; private set; }

        internal AiRouteWindow(byte[] png, string frameHandle, int skipped, string destination,
            Func<CancellationToken,Task<string>> recognize, Func<AiRoutePlan,string> preview, Action invalidate)
        {
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            _recognize = recognize;
            _preview = preview;
            _invalidate = invalidate;
            Heading.Text = "XAI   视觉重构   ·   图框 #" + frameHandle;
            Destination.Text = destination;
            Destination.ToolTip = destination;
            SendButton.IsEnabled = recognize != null;
            Editor.MaxLength = AiRouteContract.MaxJsonChars;
            var image = new BitmapImage();
            using (var stream = new MemoryStream(png, false))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
            }
            image.Freeze();
            Picture.Source = image;
            ZoomBox.RenderTransform = _transform;
            SizeChanged += (_, __) =>
            {
                bool compact = ActualHeight < 660;
                HeaderBand.Padding = compact ? new Thickness(12,3,12,4) : new Thickness(20,10,20,13);
                Heading.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                BodyGrid.Margin = compact ? new Thickness(10,6,10,4) : new Thickness(16,12,16,12);
                Summary.Margin = compact ? new Thickness(0,2,0,4) : new Thickness(0,7,0,10);
                Actions.Margin = compact ? new Thickness(0,4,0,4) : new Thickness(0,9,0,8);
                StatusScroll.MaxHeight = compact ? 42 : 82;
                FooterBand.Padding = compact ? new Thickness(12,5,12,5) : new Thickness(18,13,18,13);
            };
            CaptureNote.Text = $"{image.PixelWidth} × {image.PixelHeight}   ·   滚轮缩放，拖动平移，双击复位" +
                (skipped == 0 ? "" : $"   ·   {skipped} 个对象未渲染，请检查");
            Summary.Text = "从上游开始，逐段核对到设备端。";
            Status.Text = recognize == null
                ? "请到 U1SET → 界面与启动 → AI Engine 配置接口和密钥。离线导入 JSON 仍可用。"
                : "尚未发送。识别服务可能计费，请先确认图片和接口地址。";
            Closed += (_, __) =>
            {
                _closed = true;
                _request?.Cancel();
                _invalidate?.Invoke();
            };
        }

        private async void SendClick(object sender, RoutedEventArgs e)
        {
            if (_request != null) { _request.Cancel(); return; }
            if (_recognize == null) return;
            using var token = new CancellationTokenSource();
            _request = token;
            SendButton.Content = "取消识别";
            Pages.IsEnabled = ImportButton.IsEnabled = Actions.IsEnabled = false;
            Reviewed.IsChecked = Reviewed.IsEnabled = false;
            Status.Text = "已提交绘图区，等待识别结果。可取消等待。";
            try
            {
                string json = await _recognize(token.Token);
                if (_closed) return;
                token.Token.ThrowIfCancellationRequested();
                SetJson(json);
            }
            catch (OperationCanceledException) { Status.Text = "已取消等待，保留原有内容。"; }
            catch (FormatException ex) { Status.Text = ex.Message; }
            catch (InvalidOperationException ex) { Status.Text = ex.Message; }
            catch (Exception) { Status.Text = "识别失败，请检查接口和模型设置。"; }
            finally
            {
                _request = null;
                if (!_closed)
                {
                    SendButton.Content = "发送图片识别";
                    Pages.IsEnabled = ImportButton.IsEnabled = Actions.IsEnabled = true;
                    Reviewed.IsEnabled = _plan?.Model != null && !ApplyLength.IsEnabled;
                }
            }
        }

        private void JsonChanged(object sender, TextChangedEventArgs e)
        {
            if (Reviewed == null) return;
            _invalidate?.Invoke();
            _plan = null;
            Reviewed.IsChecked = false;
            Reviewed.IsEnabled = ReverseButton.IsEnabled = WebButton.IsEnabled = false;
            ConfirmButton.Visibility = Visibility.Collapsed;
            SaveButton.IsEnabled = !string.IsNullOrWhiteSpace(Editor.Text);
            Overlay.Children.Clear();
            ShowOverlay.IsEnabled = false;
            Rows.ItemsSource = null;
            EmptyHint.Visibility = Visibility.Visible;
            Status.Text = "内容已修改，请重新校验。";
            Summary.Text = "等待校验 JSON";
        }

        internal void SetJson(string json)
        {
            if (json.Length > AiRouteContract.MaxJsonChars)
            {
                Status.Text = "JSON 超过大小限制，未替换已有内容。";
                return;
            }
            Editor.Text = json;
            ValidateRoute();
        }

        private void ValidateClick(object sender, RoutedEventArgs e) => ValidateRoute();

        private void ValidateRoute()
        {
            Reviewed.IsChecked = false;
            try
            {
                _plan = AiRoutePlan.Parse(Editor.Text);
                var items = new List<ReviewItem>();
                int i = 0;
                foreach (var cable in _plan.Cables)
                {
                    i++;
                    string caption = (i == 1 ? "上游起点  ·  " : "") + cable.Axis +
                        (cable.Sign > 0 ? "+" : cable.Sign < 0 ? "−" : "?") + (i == _plan.Cables.Count ? "  ·  设备端" : "");
                    items.Add(new ReviewItem(cable.Id, caption, cable.Length, i-1, i-1));
                }
                foreach (var run in _plan.Runs)
                {
                    string ids = "C" + (run.First + 1) + (run.First == run.Last ? "" : " → C" + (run.Last + 1));
                    items.Add(new ReviewItem(run.Tray ? "桥架" : "线管", run.Label + "  ·  " + ids,
                        run.Length, run.First, run.Last));
                }
                Rows.ItemsSource = items;
                Pages.SelectedIndex = 0;
                EmptyHint.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                Summary.Text = _plan.Summary;
                ReverseButton.IsEnabled = ShowOverlay.IsEnabled = items.Count > 0;
                ConfirmButton.Visibility = !_plan.UpstreamCertain && items.Count > 0
                    ? Visibility.Visible : Visibility.Collapsed;
                SaveButton.IsEnabled = true;
                Reviewed.IsEnabled = WebButton.IsEnabled = _plan.Model != null;
                var messages = _plan.Blockers.Concat(_plan.Notes).ToArray();
                Status.Text = messages.Length == 0 ? "校验通过。选中一行可在左侧定位，橙色为电缆，蓝点是上游起点。"
                    : (_plan.Model == null ? "待修正，暂不可绘制。" : "请核对。") + "\n" + string.Join("\n", messages);
                DrawOverlay();
            }
            catch (FormatException ex)
            {
                Pages.SelectedIndex = 1;
                Status.Text = ex.Message;
            }
        }

        private sealed class ReviewItem
        {
            public string Id { get; }
            public string Caption { get; }
            public string Display => Length == 0 ? "缺长度" : Length + " mm";
            internal readonly int Length, First, Last;
            internal ReviewItem(string id, string caption, int length, int first, int last)
            {
                Id = id;
                Caption = caption;
                Length = length;
                First = first;
                Last = last;
            }
        }

        private void PickRow(object sender, SelectionChangedEventArgs e)
        {
            if (EditBar == null) return;
            var item = Rows.SelectedItem as ReviewItem;
            EditBar.Visibility = item == null ? Visibility.Collapsed : Visibility.Visible;
            if (item != null)
            {
                LengthLabel.Text = item.Id + " 长度";
                LengthBox.Text = item.Length == 0 ? "" : item.Length.ToString();
            }
            UpdateLengthState();
            DrawOverlay();
        }

        private void LengthEdited(object sender, TextChangedEventArgs e) => UpdateLengthState();

        private void UpdateLengthState()
        {
            if (ApplyLength == null || Reviewed == null) return;
            var item = Rows.SelectedItem as ReviewItem;
            bool pending = item != null && LengthBox.Text.Trim() !=
                (item.Length == 0 ? "" : item.Length.ToString());
            ApplyLength.IsEnabled = pending;
            if (pending)
            {
                Reviewed.IsChecked = false;
                _invalidate?.Invoke();
            }
            Reviewed.IsEnabled = WebButton.IsEnabled = _plan?.Model != null && !pending;
            ConfirmButton.IsEnabled = !pending;
            ReverseButton.IsEnabled = _plan?.Cables.Count > 0 && !pending;
            SaveButton.IsEnabled = !pending && !string.IsNullOrWhiteSpace(Editor.Text);
        }

        private void ConfirmClick(object sender, RoutedEventArgs e)
        {
            try { SetJson(AiRoutePlan.ConfirmStart(Editor.Text)); }
            catch (FormatException ex) { Status.Text = ex.Message; }
        }

        private void ChangeLength(object sender, RoutedEventArgs e)
        {
            int row = Rows.SelectedIndex;
            try
            {
                SetJson(AiRoutePlan.SetLength(Editor.Text, row, LengthBox.Text.Trim()));
                Rows.SelectedIndex = row;
                if (Rows.SelectedItem != null) Rows.ScrollIntoView(Rows.SelectedItem);
            }
            catch (FormatException ex) { Status.Text = ex.Message; }
        }

        private void ReverseClick(object sender, RoutedEventArgs e)
        {
            try { SetJson(AiRoutePlan.Reverse(Editor.Text)); }
            catch (FormatException ex) { Status.Text = ex.Message; }
        }

        private void WebClick(object sender, RoutedEventArgs e)
        {
            if (_plan?.Model == null || ApplyLength.IsEnabled) return;
            string error = _preview?.Invoke(_plan);
            if (error != null) Status.Text = error;
        }

        private void ReviewChange(object sender, RoutedEventArgs e)
        {
            if (DrawButton != null) DrawButton.IsEnabled = Reviewed.IsChecked == true && _plan?.Model != null;
        }

        private void DrawClick(object sender, RoutedEventArgs e)
        {
            if (Reviewed.IsChecked != true || _plan?.Model == null || _request != null || ApplyLength.IsEnabled) return;
            Accepted = _plan;
            Close();
        }

        private void CloseClick(object sender, RoutedEventArgs e) => Close();

        private void ImportClick(object sender, RoutedEventArgs e)
        {
            var picker = new OpenFileDialog { Filter = "路线 JSON|*.json", Multiselect = false };
            if (picker.ShowDialog(this) != true) return;
            try
            {
                using var reader = File.OpenText(picker.FileName);
                var text = new char[AiRouteContract.MaxJsonChars + 1];
                SetJson(new string(text, 0, reader.ReadBlock(text, 0, text.Length)));
            }
            catch (Exception) { Status.Text = "无法读取文件，请检查访问权限和文件内容。"; }
        }

        private void SaveClick(object sender, RoutedEventArgs e)
        {
            var picker = new SaveFileDialog { Filter = "路线 JSON|*.json", FileName = "uncad-route.json" };
            if (picker.ShowDialog(this) != true) return;
            try
            {
                File.WriteAllText(picker.FileName, Editor.Text, new UTF8Encoding(false));
                Status.Text = "已将当前 JSON 保存到本机。";
            }
            catch (Exception) { Status.Text = "保存失败，请检查文件权限。"; }
        }

        private void OverlayChange(object sender, RoutedEventArgs e) => DrawOverlay();
        private void DrawOverlay()
        {
            if (Overlay == null) return;
            Overlay.Children.Clear();
            if (ShowOverlay.IsChecked != true || _plan == null || !_plan.Cables.Any()) return;
            var selected = Rows.SelectedItem as ReviewItem;
            for (int i = 0; i < _plan.Cables.Count; i++)
            {
                var cable = _plan.Cables[i];
                var start = cable.Start;
                var end = cable.End;
                bool active = selected != null && i >= selected.First && i <= selected.Last;
                Overlay.Children.Add(new Line
                {
                    X1 = start.X, Y1 = 1000-start.Y, X2 = end.X, Y2 = 1000-end.Y,
                    Stroke = active ? Brushes.Cyan : Brushes.Orange, StrokeThickness = active ? 5 : 3,
                    Opacity = active || selected == null ? .86 : .38
                });
                if (active || _plan.Cables.Count <= 30)
                {
                    var tag = new Border { Background = active ? Brushes.DarkCyan : Brushes.DarkSlateGray,
                        CornerRadius = new CornerRadius(4), Padding = new Thickness(4,1,4,1),
                        Child = new TextBlock { Foreground = Brushes.White, FontSize = 16, Text = cable.Id } };
                    Canvas.SetLeft(tag, (start.X + end.X) / 2);
                    Canvas.SetTop(tag, 1000 - (start.Y + end.Y) / 2);
                    Overlay.Children.Add(tag);
                }
            }
            void Endpoint(QuickLinePoint p, Brush color)
            {
                var dot = new Ellipse { Fill = color, Width = 19, Height = 19, Stroke = Brushes.White, StrokeThickness = 3 };
                Canvas.SetLeft(dot, p.X - 9.5);
                Canvas.SetTop(dot, 1000 - p.Y - 9.5);
                Overlay.Children.Add(dot);
            }
            Endpoint(_plan.Cables[0].Start, Brushes.DodgerBlue);
            Endpoint(_plan.Cables.Last().End, Brushes.MediumSeaGreen);
        }

        private void Zoom(object sender, MouseWheelEventArgs e)
        {
            var m = _transform.Matrix;
            double factor = Math.Max(1, Math.Min(10, m.M11 * (e.Delta > 0 ? 1.25 : .8))) / m.M11;
            Point mouse = e.GetPosition(ImageFrame);
            m.ScaleAt(factor, factor, mouse.X - ImageFrame.ActualWidth / 2, mouse.Y - ImageFrame.ActualHeight / 2);
            _transform.Matrix = m.M11 <= 1 ? Matrix.Identity : m;
            e.Handled = true;
        }
        private void PanStart(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { _transform.Matrix = Matrix.Identity; return; }
            _previous = e.GetPosition(ImageFrame);
            ImageFrame.CaptureMouse();
        }
        private void PanEnd(object sender, MouseButtonEventArgs e) => ImageFrame.ReleaseMouseCapture();
        private void PanMove(object sender, MouseEventArgs e)
        {
            if (!ImageFrame.IsMouseCaptured) return;
            var position = e.GetPosition(ImageFrame);
            var delta = position - _previous;
            var m = _transform.Matrix;
            m.Translate(delta.X, delta.Y);
            _transform.Matrix = m;
            _previous = position;
        }
    }
}
