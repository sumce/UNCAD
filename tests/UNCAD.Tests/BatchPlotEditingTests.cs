using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;
using Xunit;
using ZwcadBatchPlot;

namespace UNCAD.Tests
{
    public sealed class BatchPlotEditingTests
    {
        [Theory]
        [InlineData(true, false)]
        [InlineData(false, false)]
        [InlineData(true, true)]
        [InlineData(false, true)]
        public void OnlyCommittedChangesCanReachCad(bool number, bool commit)
        {
            RunSta(() =>
            {
                // 与面板一样使用 BindingList、普通 PlotJob 和即时更新源的双向文本绑定。
                var job = new PlotJob { DrawingNumber = "01", Title = "本地", CadDrawingNumber = "00", CadTitle = "原图" };
                var original = number ? job.DrawingNumber : job.Title;
                var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false };
                var column = new DataGridTextColumn
                {
                    Binding = new Binding(number ? nameof(job.DrawingNumber) : nameof(job.Title))
                    {
                        UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
                    }
                };
                grid.Columns.Add(column);
                grid.ItemsSource = new BindingList<PlotJob> { job };
                using var host = new HwndSource(new HwndSourceParameters("BatchPlotEditing", 400, 300)
                {
                    WindowStyle = 0
                });
                host.RootVisual = grid;
                grid.Measure(new Size(400, 300));
                grid.Arrange(new Rect(0, 0, 400, 300));
                grid.UpdateLayout();
                grid.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                grid.CurrentCell = new DataGridCellInfo(job, column);
                bool? shouldWrite = null;
                grid.CellEditEnding += (_, args) =>
                    shouldWrite = BatchPlotForm.FinishIdentityEdit(job, number, original, args.EditAction);

                Assert.True(grid.BeginEdit());
                grid.UpdateLayout();
                Assert.IsType<TextBox>(column.GetCellContent(job)).Text = "新值";
                Assert.Equal("新值", number ? job.DrawingNumber : job.Title);
                Assert.True(commit ? grid.CommitEdit() : grid.CancelEdit());
                Assert.Equal(commit, shouldWrite);
                Assert.Equal(commit ? "新值" : original, number ? job.DrawingNumber : job.Title);
                Assert.Equal("00", job.CadDrawingNumber);
                Assert.Equal("原图", job.CadTitle);
            });
        }

        [Fact]
        public void MovingTwoIdenticalNamesIntoOneDirectoryReplansBoth()
        {
            var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            var jobs = new[]
            {
                new PlotJob { DrawingNumber = "A", CadDrawingNumber = "A", SourceFile = Path.Combine(root, "1", "a.dwg") },
                new PlotJob { DrawingNumber = "A", CadDrawingNumber = "A", SourceFile = Path.Combine(root, "2", "b.dwg") }
            };
            var settings = new AppSettings { PdfFileNamePattern = "A" };
            var separate = RectangleBatchPlotForm.PlanOutputPaths(jobs, settings, ".pdf", jobs[0].SourceFile,
                job => Path.GetDirectoryName(job.SourceFile));
            Assert.Equal(Path.Combine(root, "1", "A.pdf"), separate[0]);
            Assert.Equal(Path.Combine(root, "2", "A.pdf"), separate[1]);

            var together = RectangleBatchPlotForm.PlanOutputPaths(jobs, settings, ".pdf", jobs[0].SourceFile,
                job => job == jobs[0] ? root : Path.Combine(root, "1", ".."));
            Assert.Equal(Path.Combine(root, "A_1.pdf"), together[0]);
            Assert.Equal(Path.Combine(root, "A_2.pdf"), together[1]);
            Assert.False(Directory.Exists(root));
        }

        [Fact]
        public void UnlabelledRectangleHonoursSequenceWhenFileAppearsBeforePrinting()
        {
            var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var existing = Path.Combine(root, "图纸01.pdf");
            try
            {
                var job = new PlotJob { SourceFile = Path.Combine(root, "图纸.dwg") };
                var settings = new AppSettings { FileNameSequenceDigits = 2, AddSequenceWhenPdfExists = true };
                string Plan() => RectangleBatchPlotForm.PlanOutputPaths(
                    new[] { job }, settings, ".pdf", job.SourceFile, _ => root)[0];
                Assert.Equal(existing, Plan());
                File.WriteAllText(existing, "已有文件");
                Assert.Equal(Path.Combine(root, "图纸01_1.pdf"), Plan());
                settings.AddSequenceWhenPdfExists = false;
                Assert.Equal(existing, Plan());
                Assert.Equal("已有文件", File.ReadAllText(existing));
            }
            finally
            {
                File.Delete(existing);
                Directory.Delete(root);
            }
        }

        private static void RunSta(Action action)
        {
            ExceptionDispatchInfo failure = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(30000));
            failure?.Throw();
        }
    }
}
