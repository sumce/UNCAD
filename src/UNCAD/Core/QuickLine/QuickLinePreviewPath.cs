using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Core.QuickLine
{
    /// <summary>
    /// D-083. U1U-only display topology. Never put a visual link in the measured
    /// graph, feed it to the layer governor or infer millimetres from the sketch.
    /// </summary>
    internal sealed class QuickLinePreviewPath
    {
        internal QuickLineGraph Graph { get; }
        internal QuickLineIsometricScene Scene { get; }
        internal ISet<string> UnmeasuredIds { get; }

        internal QuickLinePreviewPath(QuickLineGraph graph, QuickLineIsometricScene scene,
            ISet<string> unmeasuredIds)
        {
            Graph = graph;
            Scene = scene;
            UnmeasuredIds = unmeasuredIds;
        }

        // BuildAll starts from the first CAD entity, often halfway down a run.
        // For the proven single path, list the actual adjacent legs from the
        // resolved upstream terminal without reversing any CAD entity.
        internal QuickLineIsometricScene FromUpstream(string terminal)
        {
            if (UnmeasuredIds.Count == 0 || string.IsNullOrEmpty(terminal)) return Scene;
            var incident = Scene.Segments.SelectMany(s => new[] { s.StartNodeId, s.EndNodeId },
                (s, node) => new { Segment = s, Node = node }).ToLookup(p => p.Node, p => p.Segment);
            if (incident[terminal].Count() != 1) return Scene;
            var ordered = new List<QuickLineIsometricSegment>(Scene.Segments.Count);
            QuickLineIsometricSegment previous = null;
            while (ordered.Count < Scene.Segments.Count)
            {
                var next = incident[terminal].FirstOrDefault(s => s != previous);
                if (next == null) return Scene;
                ordered.Add(next);
                terminal = next.StartNodeId == terminal ? next.EndNodeId : next.StartNodeId;
                previous = next;
            }
            return new QuickLineIsometricScene(Scene.RootNodeId, Scene.ProjectionMode,
                Scene.Nodes.ToList(), ordered, Scene.Diagnostics.ToList());
        }

        internal static List<QuickLineSegment> FindVerticalLinks(
            QuickLineGraph measured, IEnumerable<QuickLineSegment> unlabelled)
        {
            var candidates = unlabelled.ToList();
            var links = new List<QuickLineSegment>();
            if (candidates.Count == 0 || measured.Segments.Count < 2) return links;
            const double strict = QuickLineRouteConnector.StrictTolerance;
            var contacts = QuickLineGraph.Build(measured.Segments.Concat(candidates), strict);
            foreach (var line in candidates)
            {
                if (Math.Abs(line.Start.X - line.End.X) > strict
                    || Math.Abs(line.Start.Y - line.End.Y) <= strict
                    || !TouchesFreeEnd(line, QuickLineEndpoint.Start)
                    || !TouchesFreeEnd(line, QuickLineEndpoint.End)) continue;
                links.Add(line);
            }
            return links;

            bool TouchesFreeEnd(QuickLineSegment line, QuickLineEndpoint end)
            {
                var hits = contacts.GetConnections(line.Id, end);
                if (hits.Count != 1) return false;
                var hit = hits[0];
                return measured.TryGetSegment(hit.NeighborId, out _)
                    && measured.GetConnections(hit.NeighborId, hit.NeighborEndpoint).Count == 0;
            }
        }

        // Exactly two terminals, no tee, no closed loop, and no unrelated island.
        internal static bool IsSinglePath(QuickLineGraph graph)
        {
            int terminals = 0;
            string first = null;
            QuickLineEndpoint inward = QuickLineEndpoint.None;
            foreach (var line in graph.Segments)
            {
                int start = graph.GetConnections(line.Id, QuickLineEndpoint.Start).Count;
                int end = graph.GetConnections(line.Id, QuickLineEndpoint.End).Count;
                if (start > 1 || end > 1 || start + end == 0) return false;
                if (start + end == 2) continue;
                terminals++;
                first = line.Id;
                inward = start == 1 ? QuickLineEndpoint.Start : QuickLineEndpoint.End;
            }
            return terminals == 2
                && graph.CountReachableFrom(first, inward) == graph.Segments.Count - 1;
        }
    }

    /// <summary>Display-only endpoints. No distance, cable label or channel.</summary>
    public sealed class QuickLinePreviewLink
    {
        internal QuickLinePreviewLink(string id, QuickLineSpatialPoint start, QuickLineSpatialPoint end)
        {
            Id = id;
            Start = start;
            End = end;
        }

        public string Id { get; }
        public QuickLineSpatialPoint Start { get; }
        public QuickLineSpatialPoint End { get; }
    }
}
