using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.Work;
using UNCAD.Core.Stat;
using UNCAD.Core.Trace;
using UNCAD.UI;
using Wpf.Ui.Appearance;

namespace UNCAD.UiPreview
{
    // Developer-only workbench preview. The right pane is the production window.
    // The left pane uses synthetic data and never loads a database, workbook or command.
    internal sealed class XWorkPreview : FrameworkElement
    {
        private readonly XWorkWindow _work;
        private XTraceWindow _trace;
        private readonly Dictionary<string, Rect> _targets = new Dictionary<string, Rect>();
        private string _zoom, _message;
        private string[] _initial = { "21AF", "3015" };
        private string[] _picked;
        private const string Hint = "先点「补选」，再双击右侧回路定位。点击左侧图框可以重选。";
        private static readonly Typeface Font = new Typeface("Microsoft YaHei UI");

        private XWorkPreview(XWorkWindow work)
        {
            _work = work;
            _work.Requested += OnRequest;
            _work.Closed += (_, e) => _trace?.Close();
            _work.FrameGrid.SelectionChanged += (_, e) =>
            {
                _picked = null;
                _message = Hint;
                InvalidateVisual();
            };
            _work.MachineBox.SelectionChanged += (_, e) => ResetView();
            _work.Present(Sample(_initial), "演示模式  ·  可自由勾选，更新和导出仅预览范围。");
            MouseMove += (_, e) => Cursor = Hit(e.GetPosition(this)) == null ? Cursors.Arrow : Cursors.Hand;
            MouseLeftButtonDown += (_, e) =>
            {
                string handle = Hit(e.GetPosition(this));
                if (handle == null) return;
                _initial[_work.MachineBox.SelectedIndex] = handle;
                _work.Present(Sample(_initial), "演示模式  ·  重新选中 " + handle + "。");
                ResetView();
            };
            ResetView();
        }

        private string Hit(Point point) => _targets.FirstOrDefault(p => p.Value.Contains(point)).Key;

        private void ResetView()
        {
            _zoom = null;
            _picked = null;
            _message = Hint;
            _work.SetAvailability("", true, false);
            InvalidateVisual();
        }

        private void OnRequest(WorkAction action, WorkMachine machine, string handle)
        {
            ResetView();
            if (action == WorkAction.Locate)
            {
                _zoom = handle;
                _message = "定位图框 " + handle + "。点击「原视图」返回整机。";
                _work.SetAvailability("", true, true);
            }
            else if (action == WorkAction.Pick)
                _message = "选择左侧任意图框作为新的初选。演示中会重置勾选。";
            else if (action == WorkAction.Refresh)
                _message = "演示数据未变化，已保留勾选。";
            else if (action != WorkAction.Back)
            {
                _picked = _work.Batch.Handles.ToArray();
                string target = action switch
                {
                    WorkAction.Select => "图上选中", WorkAction.Trace => "XTRACE",
                    WorkAction.Update => "U1U", WorkAction.Submit => "U1S",
                    WorkAction.Dwg => "U1DWG", WorkAction.Pdf => "U1PDF",
                    _ => throw new InvalidOperationException()
                };
                _message = "模拟 " + target + "   ·   " + _work.Batch.Label
                    + "   /   " + string.Join("、", _picked);
                if (action == WorkAction.Trace) PreviewQuantities();
            }
            _work.Report("演示模式  ·  " + _message);
            InvalidateVisual();
        }

        private void PreviewQuantities()
        {
            var rows = _work.MachineBox.Items.Cast<WorkMachine>()
                .SelectMany(m => m.Rows).Where(r => _picked.Contains(r.Handle)).ToArray();
            var options = new TraceOptions();
            var fill = FillRuntimeOptions.Create("", 1, 11, 100, 250, null,
                cableOwnerReserveMillimeters: 1500);
            TraceFrame Trace(WorkRow row, int index)
            {
                var raw = TraceNumbers.Meters(row.Frame.Record?.MeasuredCableM).GetValueOrDefault();
                var lines = new[] { "3000mm", "8000mm",
                    ((int)(raw * 1000) - 11000 + index % 3 * 1200) + "mm",
                    "桥架200*100 12格", "⌀20线管 2000mm" };
                var parts = new List<TraceEvidence>();
                var result = SummationModule.Execute(new SummationRequest(lines, new StatCalculationOptions()),
                    hit => parts.Add(TraceEvidence.From(hit, "A" + index + hit.Index, lines[hit.Index],
                        hit.Kind == StatKind.Cable ? "B" + index + hit.Index : "")));
                result.Statistics.ApplySourceCoverage(true);
                if (index == 2)
                    parts.Add(new TraceEvidence(TraceKind.Issue, "线段缺少毫米标", "请确认此线是否为电缆。", line: "D8"));
                return TraceFrame.Create(row, options, parts, result.Statistics,
                    TraceReservePlan.Read(row, "", null, true), fill);
            }
            var frames = rows.Select(Trace).ToArray();
            if (frames.Length == 0) return;
            _trace?.Close();
            var trace = _trace = XTraceWindow.Create();
            UiShell.ApplyFluentTheme(trace, ApplicationTheme.Light);
            trace.Owner = _work;
            trace.WindowStartupLocation = WindowStartupLocation.Manual;
            trace.Left = _work.Left + Math.Max(0, _work.Width - trace.Width);
            trace.Top = _work.Top;
            trace.Height = Math.Min(_work.Height, trace.Height);
            trace.ShowActivated = _work.ShowActivated;
            trace.Present(frames, options, "XTRACE", TraceMode.All, "模拟数据，仅供体验。", "");
            trace.Closed += (_, e) => _trace = null;
            trace.Requested += a =>
            {
                if (a == TraceAction.Back)
                    ResetView();
                else if (a == TraceAction.Locate || a == TraceAction.Frame)
                {
                    _work.MachineBox.SelectedItem = _work.MachineBox.Items.Cast<WorkMachine>()
                        .Single(m => m.MachineId == trace.Current.Machine);
                    _zoom = trace.Current.Handle;
                    _message = "模拟定位  " + trace.Current.Title +
                        (a == TraceAction.Locate ? "  ·  " + trace.CurrentPart.Title : "");
                    trace.SetAvailability("", true, true);
                }
                else if (a == TraceAction.Refresh)
                    trace.Present(frames, options, "XTRACE", trace.Mode, "模拟数据，仅供体验。", "", true);
                else if (a == TraceAction.Select)
                {
                    _picked = trace.VisibleFrames.Select(f => f.Handle).ToArray();
                    _message = "模拟选中 " + _picked.Length + " 张图框";
                }
                else if (a == TraceAction.Export)
                    trace.Report($"可导出 {trace.VisibleFrames.Count} 张图框。演示不写文件。");
                else trace.Report("演示模式请回到工作台改变勾选，再点查工程量。");
                InvalidateVisual();
            };
            trace.Show();
        }

        private static IReadOnlyList<WorkMachine> Sample(string[] initial)
        {
            var frames = new List<WorkFrame>();
            var ledger = new List<MachineRow>();
            void Add(string machine, string handle, string circuit, string panel, string expected = null)
            {
                if (handle.Length > 0)
                {
                    string key = panel.Length == 0 ? "" : CircuitIdentityKey.Of(machine, circuit, panel);
                    var item = new XLayoutFrameItem(machine, circuit, new FrameRectangle(handle, 0, 0, 840, 594),
                        handle, panel, key);
                    frames.Add(new WorkFrame(item, record: new FrameInfoJsonRecord
                    {
                        MeasuredCableM = (21 + frames.Count * 3.5).ToString("0.0", CultureInfo.InvariantCulture),
                        TotalCableM = (25 + frames.Count * 3.5).ToString("0.0", CultureInfo.InvariantCulture),
                        DeviceReserveMm = "1500", PanelReserveMm = "1000", Next = "插座盘",
                        DeviceFloor = "2F",
                        Changes = new List<FrameInfoJsonChange> {
                            new FrameInfoJsonChange { TimestampUtc = "2026-12-22T03:05:11Z", Command = "U1U",
                                Field = "DeviceReserveMm", Before = "1200", After = "1500" }
                        }
                    }));
                }
                if (expected != "")
                    ledger.Add(new MachineRow { MachineId = machine, CircuitName = circuit, Fr = expected ?? panel,
                        Next = "插座盘", DeviceFloor = handle == "21D1" ? "3F" : "2F", SourceRow = 81 + ledger.Count });
            }
            Add("M603", "21AF", "主电源", "PP-01");
            Add("M603", "21D1", "SP8", "PP-08");
            Add("M603", "21E3", "SP8", "PP-09");
            Add("M603", "222B", "冷却泵", "PP-03");
            Add("M603", "225F", "冷却泵", "PP-03", "");
            Add("M603", "227D", "控制箱", "PP-06", "PP-07");
            Add("M603", "2290", "排风", "", "PP-04");
            Add("M603", "", "排风", "", "PP-05");
            Add("M603", "22B0", "检修", "PP-10", "");
            Add("M603", "", "照明", "", "PP-12");
            Add("M604", "3015", "主电源", "PP-11");
            Add("M604", "3023", "排风", "PP-12");
            Add("M604", "3070", "控制箱", "PP-18");
            Add("M604", "30A9", "照明", "PP-19");
            return WorkMachine.Create(frames, initial, ledger);
        }

        private void Text(DrawingContext dc, string value, double x, double y, double size,
            Brush color, double width, bool bold = false)
        {
            if (width < 1) return;
            var t = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Font,
                size, color, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
            };
            if (bold) t.SetFontWeight(FontWeights.SemiBold);
            dc.DrawText(t, new Point(x, y));
        }

        private static Brush ColorOf(byte r, byte g, byte b) => new SolidColorBrush(Color.FromRgb(r, g, b));

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double w = ActualWidth, h = ActualHeight;
            _targets.Clear();
            if (w < 80 || h < 170 || _work.Current == null) return;
            var accent = ColorOf(88, 226, 201);
            var caption = ColorOf(162, 186, 205);
            var line = new Pen(ColorOf(35, 53, 69), 0.8);
            dc.DrawRectangle(ColorOf(16, 29, 42), null, new Rect(0, 0, w, h));
            for (int x = 0; x < w; x += 24) dc.DrawLine(line, new Point(x, 90), new Point(x, h - 60));
            for (int y = 90; y < h - 60; y += 24) dc.DrawLine(line, new Point(0, y), new Point(w, y));
            var machine = _work.Current;
            Text(dc, "UNCAD    /    XWORK    ·    模拟图纸", 24, 15, 12, accent, w - 40, true);
            Text(dc, machine.MachineId + "    " + machine.SelectedCount + " / " + machine.FrameCount + " 张已勾选",
                24, 42, 22, Brushes.White, w - 40, true);
            var rows = machine.Rows.Where(r => r.HasFrame && (_zoom == null || _zoom == r.Handle)).ToArray();
            int columns = _zoom == null ? 2 : 1;
            int lines = (rows.Length + columns - 1) / columns;
            double step = (w - 40) / columns, band = (h - 166) / Math.Max(1, lines);
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                var rect = new Rect(26 + (i % columns) * step, 94 + (i / columns) * band,
                    step - 12, Math.Max(1, band - 12));
                _targets.Add(row.Handle, rect);
                bool on = _picked == null ? row.Included : _picked.Contains(row.Handle);
                bool focus = _work.FrameGrid.SelectedItem == row && _picked == null;
                Brush edge = on ? accent : focus ? Brushes.SkyBlue : ColorOf(70, 95, 118);
                dc.DrawRoundedRectangle(on ? ColorOf(20, 57, 65) : ColorOf(22, 40, 56),
                    new Pen(edge, on || focus ? 2 : 1), rect, 4, 4);
                double x = rect.X + 12, y = rect.Y + 9, span = rect.Width - 24;
                Text(dc, row.Circuit + "   " + (row.Upstream.Length > 0 ? row.Upstream : "—"),
                    x, y, 14, Brushes.White, span - 37, true);
                Text(dc, row.Handle, rect.Right - 49, y + 1, 11, caption, 46);
                if (rect.Height > 84) DrawRoute(dc, new Rect(x + 8, y + 29, span - 16, rect.Height - 79),
                    on ? accent : ColorOf(107, 151, 188), row.Handle);
                if (rect.Height > 53)
                {
                    var tone = row.State == WorkState.Duplicate ? Brushes.Gold :
                        row.State == WorkState.Pending ? Brushes.Orange : row.State == WorkState.Conflict ?
                        Brushes.Salmon : row.State == WorkState.Candidate ? Brushes.SkyBlue : on ? accent : caption;
                    Text(dc, row.Status, x, rect.Bottom - 27, 12, tone, span);
                    if (on && (_picked != null || row.State != WorkState.Selected))
                        Text(dc, _picked == null ? "已勾选" : "已选中", rect.Right - 53, rect.Bottom - 27, 12, accent, 50);
                }
            }
            Text(dc, _message, 24, h - 55, 13, Brushes.White, w - 45, true);
            Text(dc, "仅供体验   ·   不连接 CAD，不读写图纸或输出文件", 24, h - 31, 12, caption, w - 45);
        }

        private static void DrawRoute(DrawingContext dc, Rect r, Brush color, string handle)
        {
            var pen = new Pen(color, 1.5);
            Point PointAt(double u, double v) => new Point(r.X + u * r.Width, r.Y + v * r.Height);
            double y0 = (handle[2] % 2 == 0) ? .8 : .2, joint = .25 + handle[3] % 5 * .11;
            var start = PointAt(.04, y0);
            var end = PointAt(.96, 1 - y0);
            var bend = PointAt(joint, y0);
            var next = PointAt(joint, 1 - y0);
            dc.DrawLine(pen, start, bend);
            dc.DrawLine(pen, bend, next);
            dc.DrawLine(pen, next, end);
            dc.DrawRectangle(null, pen, new Rect(start.X - 4, start.Y - 4, 8, 8));
            dc.DrawEllipse(null, pen, end, 4, 4);
        }

        internal static void Run(string captureDirectory)
        {
            var window = XWorkWindow.Create();
            UiShell.ApplyFluentTheme(window, ApplicationTheme.Light);
            var controls = (FrameworkElement)window.Content;
            window.Content = null;
            var split = new Grid();
            split.ColumnDefinitions.Add(new ColumnDefinition());
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.95, GridUnitType.Star),
                MinWidth = 450, MaxWidth = 565 });
            var canvas = new XWorkPreview(window);
            split.Children.Add(canvas);
            Grid.SetColumn(controls, 1);
            split.Children.Add(controls);
            window.Content = split;
            window.Title = "XWORK 交互演示 · 模拟数据";
            window.ShowInTaskbar = true;
            window.MinWidth = Math.Min(820, SystemParameters.WorkArea.Width - 12);
            window.Width = Math.Min(1180, SystemParameters.WorkArea.Width - 18);
            window.Height = Math.Min(748, SystemParameters.WorkArea.Height - 20);
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (captureDirectory == null) window.ShowDialog();
            else Smoke(window, canvas, captureDirectory);
        }

        private static void Smoke(XWorkWindow window, XWorkPreview canvas, string directory)
        {
            Directory.CreateDirectory(directory);
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = window.Top = -5000;
            window.Width = 1180;
            window.Height = 748;
            window.Show();
            void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            void Capture(string name, int count)
            {
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                window.UpdateLayout();
                if (canvas._targets.Count != count) throw new InvalidOperationException("Preview " + name);
                var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight,
                    96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(Path.Combine(directory, name + ".png"))) encoder.Save(stream);
            }
            Capture("start", 8);
            Click(window.AddButton);
            if (window.Current.SelectedCount != 3) throw new InvalidOperationException("Preview selection");
            Click(window.LocateButton);
            Capture("locate", 1);
            Click(window.BackButton);
            Click(window.NextButton);
            if (canvas._zoom != "225F") throw new InvalidOperationException("Next duplicate");
            Click(window.BackButton);
            Click(window.SelectButton);
            Capture("selected", 8);
            window.MachineBox.SelectedIndex = 1;
            Click(window.AddButton);
            Click(window.DwgButton);
            Click(window.ConfirmButton);
            Capture("dwg", 4);
            if (canvas._picked?.Length != 4) throw new InvalidOperationException("Preview export");
            window.RangeBox.SelectedIndex = (int)WorkRange.AllChecked;
            Click(window.DwgButton);
            Capture("batch", 4);
            Click(window.ConfirmButton);
            if (canvas._picked?.Length != 7) throw new InvalidOperationException("Preview batch scope");
            Click(window.TraceButton);
            var trace = canvas._trace;
            if (trace?.VisibleFrames.Count != 7) throw new InvalidOperationException("Preview trace scope");
            trace.Changes.IsChecked = true;
            Click(trace.Next);
            Capture("trace-navigation", 1);
            trace.Issues.IsChecked = true;
            if (trace.VisibleFrames.Count < 2) throw new InvalidOperationException("Preview issues");
            Click(trace.Export);
            trace.Close();
            window.Close();
        }
    }
}
