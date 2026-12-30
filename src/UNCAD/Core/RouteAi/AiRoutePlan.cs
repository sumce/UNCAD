using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UNCAD.Core.QuickLine;

namespace UNCAD.Core.RouteAi
{
    internal sealed class AiRoutePlan
    {
        internal sealed class Cable
        {
            internal string Id;
            internal QuickLinePoint Start, End;
            internal int Length;
            internal QuickLineSpatialAxis Axis;
            internal int Sign;
            internal bool Horizontal;
        }

        internal sealed class Run
        {
            internal bool Tray;
            internal int Size, Height, Length, First, Last;
            // Match U1Q/U1C text for geometric re-reading. Keep the confirmed run
            // length here, since U1C's new-annotation formatter always writes 2000 mm.
            internal string Label => Tray ? $"桥架{Size}*{Height}" : $"⌀{Size}线管";
            internal string Annotation => Label + " " + Length.ToString(CultureInfo.InvariantCulture) + "mm";
        }

        private readonly List<Cable> _cables = new List<Cable>();
        private readonly List<Run> _runs = new List<Run>();
        internal IReadOnlyList<Cable> Cables => _cables;
        internal IReadOnlyList<Run> Runs => _runs;
        internal string[] Notes { get; private set; }
        internal string[] Blockers { get; private set; }
        internal bool UpstreamCertain { get; private set; }
        internal QuickLineOrbitPreviewModel Model { get; private set; }
        internal string Summary => $"电缆 {Cables.Count} 段 · {Cables.Sum(c => (long)c.Length) / 1000.0:0.###} m   " +
            $"桥架 {Runs.Count(r => r.Tray)} 趟 · {Runs.Where(r => r.Tray).Sum(r => (long)r.Length) / 1000.0:0.###} m   " +
            $"线管 {Runs.Count(r => !r.Tray)} 趟 · {Runs.Where(r => !r.Tray).Sum(r => (long)r.Length) / 1000.0:0.###} m";

        private AiRoutePlan() { }

        internal static AiRoutePlan Parse(string json)
        {
            var obj = AiRouteContract.ReadObject(json);
            AiRouteContract.Validate(obj);
            var plan = new AiRoutePlan();
            var errors = new List<string>();
            plan.UpstreamCertain = (bool)obj["upstreamCertain"];
            if (!plan.UpstreamCertain)
                errors.Add("请核实蓝点是否为上游。方向相反时先点「反转上下游」，再点「确认 C1 起点」。");
            plan.Notes = obj["review"].Select(item => ((string)item).Trim())
                .Where(note => note.Length > 0).Distinct().ToArray();
            int Size(JToken token, string description, int limit = 1000000)
            {
                if (token.Type == JTokenType.Null)
                {
                    errors.Add(description + "未读清，请补充毫米数。");
                    return 0;
                }
                return Range(token, 1, limit, description);
            }

            QuickLinePoint from = Point(obj["start"]);
            foreach (var item in obj["cables"])
            {
                string id = CableId(plan._cables.Count);
                if ((string)item["id"] != id) throw new FormatException("电缆请从上游开始连续编号，下一段应为 " + id + "。");
                var end = Point(item["end"]);
                var line = new QuickLineSegment(id, from, end);
                if (line.Length < 1) throw new FormatException(id + " 起点与终点相同。");
                bool horizontal = false;
                if (!QuickLineIsometricSceneBuilder.TryClassify(line, 14, out var axis, out int sign, out _))
                {
                    horizontal = QuickLineIsometricSceneBuilder.TryClassifyOrthographic(line, 14, out axis, out sign, out _);
                    if (!horizontal) errors.Add(id + " 方向不清，请核对拐点坐标。");
                }
                plan._cables.Add(new Cable { Id = id, Start = from, End = end, Axis = axis, Sign = sign,
                    Horizontal = horizontal, Length = Size(item["lengthMm"], id + " 长度") });
                from = end;
            }
            if (plan.Cables.Count == 0) errors.Add("没有识别出电缆，请核对图片或导入修正后的 JSON。");
            var used = new HashSet<string>(StringComparer.Ordinal);
            void ReadRuns(string name, bool tray)
            {
                int ordinal = 0;
                foreach (var item in obj[name])
                {
                    string title = (tray ? "桥架 " : "线管 ") + (++ordinal) + " ";
                    int first = -1, last = -1;
                    foreach (string id in item["cableIds"].Values<string>())
                    {
                        int index = plan._cables.FindIndex(c => c.Id == id);
                        if (index < 0 || (last >= 0 && index != last + 1))
                            throw new FormatException(title + "须按上游到设备方向引用连续、已存在的电缆段。");
                        if (!used.Add(id))
                            throw new FormatException(id + " 被多趟桥架或线管重复占用，请核实分段。");
                        if (first == -1) first = index;
                        last = index;
                    }
                    if (first == -1) throw new FormatException(title + "未指定电缆段。");
                    plan._runs.Add(new Run
                    {
                        First = first, Last = last, Tray = tray, Length = Size(item["lengthMm"], title + "长度"),
                        Size = tray ? Size(item["widthMm"], title + "宽度", 10000)
                            : Size(item["diameterMm"], title + "管径", 10000),
                        Height = tray ? Size(item["heightMm"], title + "高度", 10000) : 0
                    });
                }
            }
            ReadRuns("trays", true);
            ReadRuns("conduits", false);
            plan.Blockers = errors.ToArray();
            if (errors.Count == 0) plan.Model = plan.BuildModel();
            return plan;
        }

        private static int Range(JToken token, int min, int max, string field)
        {
            if (!int.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                || value < min || value > max)
                throw new FormatException($"{field}应为 {min} 到 {max} 之间的整数。");
            return value;
        }

        // JSON has screen Y down. All other planning uses CAD Y up.
        private static QuickLinePoint Point(JToken token) => new QuickLinePoint(
            Range(token["x"], 0, 1000, "横坐标"), 1000 - Range(token["y"], 0, 1000, "纵坐标"));
        private static string CableId(int index) => "C" + (index + 1).ToString(CultureInfo.InvariantCulture);

        internal static string SetLength(string json, int row, string value)
        {
            var plan = Parse(json);
            if (row < 0 || row >= plan.Cables.Count + plan.Runs.Count)
                throw new FormatException("请选择需要修改的电缆段或整趟标注。");
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int mm) ||
                mm < 1 || mm > 1000000) throw new FormatException("长度请输入 1 到 1000000 之间的整数毫米。");
            var obj = AiRouteContract.ReadObject(json);
            var item = obj["cables"].Concat(obj["trays"]).Concat(obj["conduits"]).ElementAt(row);
            item["lengthMm"] = mm;
            return obj.ToString(Formatting.Indented);
        }

        internal static string ConfirmStart(string json)
        {
            var obj = AiRouteContract.ReadObject(json);
            AiRouteContract.Validate(obj);
            if (!obj["cables"].Any()) throw new FormatException("没有可以确认的起点。");
            obj["upstreamCertain"] = true;
            return obj.ToString(Formatting.Indented);
        }

        internal static string Reverse(string json)
        {
            var plan = Parse(json);
            var obj = AiRouteContract.ReadObject(json);
            int count = plan.Cables.Count;
            if (count == 0) throw new FormatException("没有可反向的电缆段。");
            var vertices = new[] { obj["start"] }.Concat(obj["cables"].Select(c => c["end"])).ToArray();
            obj["start"] = vertices[count].DeepClone();
            var cables = new JArray();
            for (int i = 0; i < count; i++)
            {
                int source = count - i - 1;
                var item = (JObject)obj["cables"][source].DeepClone();
                item["id"] = CableId(i);
                item["end"] = vertices[source].DeepClone();
                cables.Add(item);
            }
            obj["cables"] = cables;
            foreach (var run in obj["trays"].Concat(obj["conduits"]))
                run["cableIds"] = new JArray(run["cableIds"].Values<string>().Reverse()
                    .Select(id => CableId(count - int.Parse(id.Substring(1), CultureInfo.InvariantCulture))));
            return obj.ToString(Formatting.Indented);
        }

        private QuickLineOrbitPreviewModel BuildModel()
        {
            var segments = new List<QuickLineOrbitPreviewSegment>();
            var channels = new QuickLineOrbitPreviewChannel[Cables.Count];
            var annotations = new List<QuickLineOrbitPreviewAnnotationRun>();
            foreach (var run in Runs)
            {
                double? width = run.Tray ? run.Size : (double?)null;
                var ids = new List<string>();
                for (int i = run.First; i <= run.Last; i++)
                {
                    ids.Add(Cables[i].Id);
                    channels[i] = new QuickLineOrbitPreviewChannel(width, false, !run.Tray);
                }
                annotations.Add(new QuickLineOrbitPreviewAnnotationRun(
                    run.Tray ? RouteAnnotationTextKind.Tray : RouteAnnotationTextKind.Conduit,
                    run.Label, run.Length, width, ids, "视觉重构"));
            }
            var p = new QuickLineSpatialPoint(0, 0, 0);
            for (int i = 0; i < Cables.Count; i++)
            {
                var cable = Cables[i];
                int d = cable.Length * cable.Sign;
                var end = new QuickLineSpatialPoint(
                    p.X + (cable.Axis == QuickLineSpatialAxis.X ? d : 0),
                    p.Y + (cable.Axis == QuickLineSpatialAxis.Y ? d : 0),
                    p.Z + (cable.Axis == QuickLineSpatialAxis.Z ? d : 0));
                segments.Add(new QuickLineOrbitPreviewSegment(cable.Id, p, end, cable.Axis,
                    cable.Length, true, cable.Length + "mm", channels[i]));
                p = end;
            }
            return new QuickLineOrbitPreviewModel(segments, "视觉重构 · 局部坐标", Array.Empty<string>(),
                upstreamEndpoint: segments[0].Start, downstreamEndpoint: p, directionResolved: true,
                recognitionSummary: Summary, routeIssues: Notes, annotationRuns: annotations);
        }
    }
}
