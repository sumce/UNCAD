using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using UNCAD.Core.Excel;
using UNCAD.Core.QuickLine;
using UNCAD.Infra.RouteWeb;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

// Compiled only into the UI test scratch directory. Uses the actual listener with a synthetic, offline survey.
internal class BrowserFixture
{
    static Dictionary<string, UpstreamPositionRow> points;

    static QuickLineOrbitPreviewSegment Segment(string id, QuickLineSpatialPoint a, QuickLineSpatialPoint b,
        QuickLineSpatialAxis axis, int length, QuickLineOrbitPreviewChannel channel)
    {
        return new QuickLineOrbitPreviewSegment(id, a, b, axis, length, true, length + "mm", channel);
    }

    static RouteWebEntry Fixture(int i, int lane = -1)
    {
        if (i == 8 || i == 10 || i == 12)
        {
            var up = new QuickLineSpatialPoint(0,0,0);
            int length = i == 10 ? 13199 : 13200;
            var down = new QuickLineSpatialPoint(0,length,0);
            string target = i == 12 ? "" : "44/V";
            string issue = QuickLineColumnGridPlanner.DescribeAxisMismatch(up,down,"48/V",target);
            var model = new QuickLineOrbitPreviewModel(new[] {
                Segment("A/1",up,down,QuickLineSpatialAxis.Y,length,null)
            }, "", new string[0], "48/V", target, up, down,
               directionResolved: true, routeIssues:issue == null ? new string[0] : new[] {issue});
            return new RouteWebEntry("LAB" + (i / 2 + 1).ToString("D3"), "轴位测试 " + i,
                "TEST", (0xB72AC + i).ToString("X"), model);
        }
        var panel = i % 2 == 1;
        string upstream = panel ? "DEMO-DECK-PP-02" : "DEMO-BUSA-83";
        var point = UpstreamLocation.Resolve(new MachineRow { Next = panel ? "I-Line盘" : "母线插接口", Fr = upstream },
            PlantAxisLayout.Default, key => points.ContainsKey(key) ? points[key] : null);
        if (point == null || !point.CanAnchor) throw new Exception("Missing anchor for " + upstream);
        int h = panel ? 0 : 4900;
        var start = new QuickLineSpatialPoint(0, 0, h);
        int height = lane < 0 ? 6300 : 5600 + lane*180;
        int first = lane < 0 ? 9600 : 3500 + lane*1230;
        int across = lane < 0 ? 14400 : 7300 + (lane%4)*3100;
        int last = lane < 0 ? 4800 : 2400;
        var b = new QuickLineSpatialPoint(0, 0, height);
        var c = new QuickLineSpatialPoint(first,0,height);
        var d = new QuickLineSpatialPoint(first,-across,height);
        var e = new QuickLineSpatialPoint(first+last,-across,height);
        var end = new QuickLineSpatialPoint(first+last,-across,1300);
        var tray = new QuickLineOrbitPreviewChannel(400.0, false, false);
        var pipe = new QuickLineOrbitPreviewChannel(null, false, true);
        var geometry = new QuickLineOrbitPreviewModel(new[] {
            Segment("1A",start,b,QuickLineSpatialAxis.Z,height-h,null),
            Segment("1B",b,c,QuickLineSpatialAxis.X,first,tray),
            Segment("1C",c,d,QuickLineSpatialAxis.Y,across,tray),
            Segment("1D",d,e,QuickLineSpatialAxis.X,last,null),
            Segment("1E",e,end,QuickLineSpatialAxis.Z,height-1300,pipe)
        }, "", new string[0], point.Axis, panel ? "3/S" : "11/J", start, end,
           directionResolved: true, hose:new QuickLineOrbitPreviewHose(900,50,"软管",false),
           recognitionSummary:"识别 5 段电缆 · 桥架 1 趟 · 线管 1 趟",
           floors: PreviewFloorPlan.Plan("2F","2F","2F地面",PreviewReferenceLevels.Parse(PreviewReferenceLevels.DefaultList),point),
           cabinetKind:panel ? PreviewCabinetKind.ILinePanel : PreviewCabinetKind.BusPlugBox,
           annotationRuns: new [] {
              new QuickLineOrbitPreviewAnnotationRun(RouteAnnotationTextKind.Tray,"梯形桥架 400W×100H",first+across,400,new []{"1B","1C"},"线段标注"),
              new QuickLineOrbitPreviewAnnotationRun(RouteAnnotationTextKind.Conduit,"穿线管 38 mm",height-1300,null,new []{"1E"},"线段标注")
           }, location:point);
        return new RouteWebEntry(lane < 0 ? "LAB" + (i / 2 + 1).ToString("D3") : "DEMO", "DIW Heater " + (i / 2 + 1), upstream,
            (0xB72AC + i).ToString("X"), i == 2 ? null : geometry, point);
    }

    public static void Main(string[] args)
    {
        try { Run(args); }
        catch (Exception ex)
        {
            while (ex != null)
            {
                Console.Error.WriteLine(ex.GetType().Name + " " + ex.Message);
                Console.Error.WriteLine(ex.StackTrace);
                ex = ex.InnerException;
            }
            Environment.ExitCode = 1;
        }
    }

    private static void Run(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var feed = new RouteWebFeed();
        using (var reader = File.OpenText(args[1]))
            points = FabReference.Parse(reader, 3, 2, 9);
        var input = File.ReadAllBytes(args[1]);
        byte[] data;
        using (var output = new MemoryStream())
        {
            using (var zip = new GZipStream(output, CompressionMode.Compress, true))
                zip.Write(input, 0, input.Length);
            data = output.ToArray();
        }
        using (var host = new LoopbackWebHost(feed, 0, args[0], () => new MemoryStream(data, false)))
        {
            var rows = new RouteWebEntry[464];
            for (int i=0; i<rows.Length; i++) rows[i] = Fixture(i);
            Console.WriteLine(host.LaunchUrl);
            string command, session = "";
            int current = 0;
            while ((command = Console.ReadLine()) != null)
            {
                if (command == "stop") return;
                if (command == "nine")
                {
                    var example = new RouteWebEntry[9];
                    for (int j=0; j<9; j++) example[j] = Fixture(20+j*2,j);
                    session = feed.Begin(example, current = 3);
                }
                if (command == "batch") session = feed.Begin(rows, current = 0);
                if (command == "single") session = feed.Begin(new[] {rows[0]}, current = 0);
                if (command == "end") feed.End(session);
                if (command == "stale") feed.Update(session, current, true);
                int index;
                if (int.TryParse(command, out index)) feed.Update(session, current = index, false);
            }
        }
    }
}
