using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Excel;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("WpfUiSerial")]
    public sealed class UpstreamPositionStoreTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "uncad_positions_" + Guid.NewGuid().ToString("N"));
        private readonly UpstreamPositionStore _store;
        private readonly UpstreamPositionFiles _files;
        private readonly string _source;

        public UpstreamPositionStoreTests()
        {
            Directory.CreateDirectory(_root);
            _store = new UpstreamPositionStore(_root);
            _files = new UpstreamPositionFiles(Path.Combine(_root, "项目_I-Line盘位索引.xlsx"));
            _source = Path.Combine(_root, "machine.xlsx");
        }

        [Fact]
        public void SettingsImportsInBackgroundAndTrialDoesNotLeakBetweenSources()
        {
            WritePanels();
            WritePorts();
            ReviewUiTest.Run(() =>
            {
                var page = new SettingsMachinePage(_store);
                var window = new Window { Content = page, Width = 880, Height = 820 };
                try
                {
                    ReviewUiTest.Show(window);
                    Assert.False(page.ImportPositions.IsEnabled);
                    page.FillExcelPath.Text = _source;
                    Assert.True(page.ImportPositions.IsEnabled);
                    var import = page.Import(_files.PanelPath);
                    var stop = DateTime.UtcNow.AddSeconds(15);
                    while (!import.IsCompleted && DateTime.UtcNow < stop)
                        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                    Assert.True(import.IsCompleted);
                    import.GetAwaiter().GetResult();
                    Assert.False(page.PositionError.IsOpen);
                    Assert.Contains("1 个盘", page.PositionStatus.Text);
                    Assert.Contains("1 个带号口位", page.PositionStatus.Text);
                    page.TrialId.Text = "2N-21G1A-17(8/F)";
                    ReviewUiTest.Click(page.FindPosition);
                    Assert.Contains("4.28", page.TrialResult.Text);
                    Assert.Contains("未确认", page.TrialResult.Text);
                    ReviewUiTest.Capture(window, "positions", "UNCAD_POSITION_SHOTS");
                    page.TrialId.Text = "1N-11A2A-PP-01";
                    Assert.Equal(Visibility.Collapsed, page.TrialResult.Visibility);
                    ReviewUiTest.Click(page.FindPosition);
                    Assert.Contains("17/AB", page.TrialResult.Text);
                    ReviewUiTest.Click(page.TogglePositions);
                    Assert.False(_store.Status(_source).Enabled);
                    Assert.Equal(Visibility.Collapsed, page.TrialPanel.Visibility);
                    ReviewUiTest.Click(page.TogglePositions);
                    Assert.True(_store.Status(_source).Enabled);
                    page.FillExcelPath.Text = _source + ".other";
                    Assert.False(page.RefreshPositions.IsEnabled);
                    Assert.Equal(Visibility.Collapsed, page.TrialResult.Visibility);
                    Assert.Contains("未导入", page.PositionStatus.Text);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void SourceScopedSession_PinsBothTablesAcrossRefresh_AndRespectsDisable()
        {
            WritePanels();
            WritePorts();
            Assert.Null(_store.Open(_source));
            _store.Import(_source, new UpstreamPositionFiles(_files.PortPath), 2, 1);
            Assert.Null(_store.Open(_source + ".other"));
            using var first = _store.Open(_source);
            Assert.Equal(1, first.Info.Panels);
            Assert.Equal(1, first.Info.Ports);
            var panel = first.Find("1N-11A2A-PP-01");
            Assert.Equal("17/AB", panel.Axis);
            Assert.Equal(-124.345, panel.X);
            Assert.Equal(1, panel.Floor);
            Assert.Equal(7, panel.Row);
            Assert.False(panel.IsPort);
            Assert.Contains("柱位 1Ab/19", panel.Note);
            Assert.Contains("同图重名", panel.Note);
            Assert.Null(panel.BlMetres);
            Assert.Null(first.Find("1N-11A2A-PP-02"));

            WritePorts(bl: "");
            _store.Import(_source, _files, 3, 2);
            // 刷新前从未查过该口，仍读到旧视图；不能只依赖逐条缓存。
            var old = first.Find("2N-21G1A-17");
            Assert.Equal(2, old.Floor);
            Assert.Equal(4.28, old.BlMetres);
            Assert.Equal("本线轮廓", old.Evidence);
            Assert.Equal(1976, old.X);
            Assert.Equal(-1500, old.Y);
            Assert.Contains("盘线未确认", old.Note);
            using var next = _store.Open(_source);
            var updated = next.Find("2N-21G1A-17");
            Assert.Null(updated.BlMetres);
            Assert.Equal(3, updated.Floor);
            _store.SetEnabled(_source, false);
            using var off = _store.Open(_source, allowBundled: true);
            Assert.Null(off.Find("DEMO-BUSA-83"));
            Assert.Null(off.Find("2N-21G1A-17"));
            Assert.False(off.Info.Enabled);
            _store.SetEnabled(_source, true);
            Assert.True(_store.Status(_source).Enabled);
        }

        [Theory]
        [InlineData("duplicate")]
        [InlineData("missing")]
        [InlineData("bad-id")]
        [InlineData("bad-column")]
        [InlineData("wrong-axis")]
        [InlineData("bad-height")]
        [InlineData("infinite-offset")]
        [InlineData("empty")]
        public void DefectivePairKeepsPreviousSnapshot(string failure)
        {
            WritePanels();
            WritePorts();
            _store.Import(_source, _files, 2, 1);
            if (failure == "missing") File.Delete(_files.PortPath);
            else WritePorts(failure);
            var error = Record.Exception(() => _store.Import(_source, _files, 3, 2));
            Assert.True(error is InvalidDataException || error is FileNotFoundException, error?.ToString());
            using var read = _store.Open(_source);
            Assert.Equal(1, read.Find("1N-11A2A-PP-01").Floor);
            Assert.Equal(4.28, read.Find("2N-21G1A-17").BlMetres);
        }

        private void WritePanels()
            => Write(_files.PanelPath, "盘位明细",
                new[] { "盘号","定位号","图区","原图柱位","ΔX (mm)","ΔY (mm)","柱位与配对复核","原图标注核对","最近排","最近列" },
                new[] { "1N-11A2A-PP-01","L111","下图","1Ab/19","-124.345","777","同图重名","—","Ab","17" }, 1);

        private void WritePorts(string failure = "", string bl = "4.28")
            => Write(_files.PortPath, "口位明细",
                new[] { "完整定位号","母线编号","口号","BL+ (m)","最近轴交点","ΔX (mm)",
                    failure == "bad-column" ? "ΔX (mm)" : "ΔY (mm)", "盘线状态","组号","编号来源","位置依据" },
                new[] { "2N-21G1A-17(8/F)","2N-21G1A",failure == "bad-id" ? "" : "17",
                    failure == "bad-height" ? "-5" : bl, failure == "wrong-axis" ? "8/E" : "8/F",
                    failure == "infinite-offset" ? "NaN" : "1976","-1500","未确认","UP001","共用","本线轮廓" },
                failure == "duplicate" ? 2 : failure == "empty" ? 0 : 1);

        private static void Write(string path, string sheetName, string[] header, string[] data, int count)
        {
            var book = new XSSFWorkbook();
            try
            {
                var sheet = book.CreateSheet(sheetName);
                void Row(int number, string[] values)
                {
                    var row = sheet.CreateRow(number);
                    for (int i = 0; i < values.Length; i++) row.CreateCell(i + 1).SetCellValue(values[i]);
                }
                Row(5, header);
                for (int i = 0; i < count; i++) Row(i + 6, data);
                using var file = File.Create(path);
                book.Write(file);
            }
            finally { book.Close(); }
        }

        public void Dispose() => Directory.Delete(_root, true);
    }
}
