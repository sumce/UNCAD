using System;
using System.IO;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Excel;

namespace UNCAD.CadIntegration
{
    /// <summary>只为线路预览自检创建合成定位表，不接触用户工作簿、缓存或配置。</summary>
    internal sealed class PositionFixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "uncad_fixture_" + Guid.NewGuid().ToString("N"));

        internal UpstreamPositionSession Open()
        {
            Directory.CreateDirectory(_root);
            string source = Path.Combine(_root, "test.xlsx");
            var files = new UpstreamPositionFiles(Path.Combine(_root, "I-Line盘位索引.xlsx"));
            Write(files.PanelPath, "盘位明细",
                "盘号|定位号|图区|原图柱位|最近排|最近列|ΔX (mm)|ΔY (mm)|柱位与配对复核|原图标注核对",
                "1N-01C1A-PP-01|U001|上图|1H/61|H|61|1000|-450|—|—");
            Write(files.PortPath, "口位明细",
                "完整定位号|母线编号|口号|BL+ (m)|最近轴交点|ΔX (mm)|ΔY (mm)|盘线状态|组号|编号来源|位置依据",
                "1N-01C1A-83(61/H)|1N-01C1A|83|4.28|61/H|-750|-800|未确认|UP001|同块|本线轮廓");
            var store = new UpstreamPositionStore(_root);
            store.Import(source, files, 2, 1);
            return store.Open(source);
        }

        private static void Write(string file, string name, string columns, string data)
        {
            var workbook = new XSSFWorkbook();
            try
            {
                var sheet = workbook.CreateSheet(name);
                int line = 5;
                foreach (string text in new[] { columns, data })
                {
                    var row = sheet.CreateRow(line++);
                    int i = 1;
                    foreach (string item in text.Split('|')) row.CreateCell(i++).SetCellValue(item);
                }
                using var stream = File.Create(file);
                workbook.Write(stream);
            }
            finally { workbook.Close(); }
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
    }
}
