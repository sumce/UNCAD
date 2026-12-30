using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace UNCAD.Core.Excel
{
    /// <summary>供 U1U 和浏览器共用的一份公司测绘快照。无需从用户机器复制台账或数据库。</summary>
    internal static class FabReference
    {
        internal const int Panels = 468, Buses = 267, Ports = 35151;
        private static readonly Lazy<Dictionary<string, UpstreamPositionRow>> Index =
            new Lazy<Dictionary<string, UpstreamPositionRow>>(Read);

        private const string Resource = "UNCAD.Resources.FabReference.tsv.gz";
        internal static bool Available { get; } =
            typeof(FabReference).Assembly.GetManifestResourceInfo(Resource) != null;

        internal static Stream OpenCompressed()
        {
            if (Available) return typeof(FabReference).Assembly.GetManifestResourceStream(Resource)
                ?? throw new InvalidDataException("不能读取 FAB 定位库。");
            // A source-only build still serves the usual format, with no equipment.
            var empty = new MemoryStream();
            using (var zip = new GZipStream(empty, CompressionMode.Compress, true))
            {
                var header = Encoding.UTF8.GetBytes("FAB\t1\n");
                zip.Write(header, 0, header.Length);
            }
            empty.Position = 0;
            return empty;
        }

        internal static UpstreamPositionRow Find(string key)
            => Available && key != null && Index.Value.TryGetValue(key, out var point) ? point : null;

        private static Dictionary<string, UpstreamPositionRow> Read()
        {
            using var stream = new GZipStream(OpenCompressed(), CompressionMode.Decompress);
            using var input = new StreamReader(stream, new UTF8Encoding(false, true));
            return Parse(input, Panels, Buses, Ports);
        }

        internal static Dictionary<string, UpstreamPositionRow> Parse(TextReader input,
            int expectedPanels, int expectedBuses, int expectedPorts)
        {
            if (input.ReadLine() != "FAB\t1") throw new InvalidDataException("不支持的 FAB 数据格式。");
            var result = new Dictionary<string, UpstreamPositionRow>(expectedPanels + expectedPorts, StringComparer.Ordinal);
            double? bl = null;
            string bus = "";
            int buses = 0, panels = 0;
            string line;
            while ((line = input.ReadLine()) != null)
            {
                string[] fields = line.Split('\t');
                if (fields[0] == "A") continue;
                double Value(int index) => double.Parse(fields[index], CultureInfo.InvariantCulture);
                if (fields[0] == "B" && fields.Length == 9)
                {
                    bus = fields[1] + "-";
                    bl = fields[8].Length == 0 ? (double?)null : Value(8);
                    buses++;
                    continue;
                }
                bool port = fields[0] == "S";
                if (port ? fields.Length != 13 || bus.Length == 0 || !fields[1].StartsWith(bus, StringComparison.Ordinal)
                         : fields[0] != "P" || fields.Length != 10)
                    throw new InvalidDataException("内置定位记录不完整。");
                if (!port) panels++;
                result.Add(fields[1], new UpstreamPositionRow
                {
                    Key = fields[1], Reference = fields[2], Floor = int.Parse(fields[3], CultureInfo.InvariantCulture),
                    Axis = fields[4], X = Value(5), Y = Value(6), IsPort = port, BlMetres = port ? bl : null,
                    Evidence = port ? fields[9] : "柜心",
                    Note = port ? "编号" + fields[12] + " · 盘线" + fields[11] : "内置 FAB 定位库"
                });
            }
            if (result.Count != expectedPorts + expectedPanels || panels != expectedPanels || buses != expectedBuses)
                throw new InvalidDataException("内置定位库数量异常。");
            return result;
        }
    }
}
