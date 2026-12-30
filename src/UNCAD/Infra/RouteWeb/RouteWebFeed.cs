using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using UNCAD.Core.QuickLine;

namespace UNCAD.Infra.RouteWeb
{
    /// <summary>Only plain, read-only inspection values cross the CAD thread boundary.</summary>
    internal sealed class RouteWebEntry
    {
        internal readonly string Machine, Circuit, Upstream, Handle;
        internal readonly QuickLineOrbitPreviewModel Model;
        internal readonly UpstreamLocation Location;
        internal readonly string[] Issues;

        internal RouteWebEntry(string machine, string circuit, string upstream, string handle,
            QuickLineOrbitPreviewModel model, UpstreamLocation location = null, IEnumerable<string> issues = null)
        {
            Machine = machine ?? "";
            Circuit = circuit ?? "";
            Upstream = upstream ?? "";
            Handle = handle ?? "";
            Model = model;
            Location = model?.Location ?? location;
            Issues = (issues ?? model?.RouteIssues ?? Array.Empty<string>()).ToArray();
        }

        internal object Summary(int index) => new
        {
            index, machine = Machine, circuit = Circuit, upstream = Upstream, handle = Handle,
            ready = Model?.Segments.Count > 0, issues = Issues.Length,
            key = Location?.Key, floor = Location?.Floor, axis = Location?.Axis
        };

        internal object Scene()
        {
            var point = Location;
            return new
            {
                geometry = QuickLineOrbitPreviewEnvelope.Build(Model),
                location = point == null ? null : new
                {
                    key = point.Key, axis = point.Axis, floor = point.Floor,
                    dx = point.NumberOffset, dy = point.LetterOffset, bl = point.BlMillimetres,
                    port = point.IsPort, anchored = point.CanAnchor,
                    caption = point.Caption, detail = point.Details, warning = point.Warning
                },
                runs = Model?.AnnotationRuns.Select(run => new
                {
                    kind = run.Kind.ToString(), label = run.Label, length = run.LengthMillimetres,
                    width = run.TrayWidthMillimetres, segments = run.HostSegmentIds, source = run.RecoveredBy
                }),
                ground = Model?.Floors?.GroundSceneZ, hose = Model?.Hose, issues = Issues
            };
        }
    }

    /// <summary>
    /// The websocket carries a small revision notification. Lists and scenes are fetched on demand,
    /// so changing the selected frame never serializes a whole batch on the CAD thread.
    /// </summary>
    internal sealed class RouteWebFeed
    {
        private readonly object _gate = new object();
        private RouteWebEntry[] _rows = Array.Empty<RouteWebEntry>();
        private string _session = "";
        private int _selected = -1;
        private bool _stale;
        private long _revision;
        internal event Action Changed;

        internal string Begin(IEnumerable<RouteWebEntry> rows, int selected)
        {
            var copy = rows.ToArray();
            string id = Guid.NewGuid().ToString("N");
            lock (_gate)
            {
                _rows = copy;
                _session = id;
                _selected = Index(selected);
                _stale = false;
                _revision++;
            }
            Changed?.Invoke();
            return id;
        }

        internal void Update(string session, int selected, bool stale)
        {
            lock (_gate)
            {
                if (session != _session || session.Length == 0) return;
                selected = Index(selected);
                if (_selected == selected && _stale == stale) return;
                _selected = selected;
                _stale = stale;
                _revision++;
            }
            Changed?.Invoke();
        }

        internal void End(string session)
        {
            lock (_gate)
            {
                if (session != _session || session.Length == 0) return;
                _session = "";
                _rows = Array.Empty<RouteWebEntry>();
                _selected = -1;
                _stale = false;
                _revision++;
            }
            Changed?.Invoke();
        }

        internal byte[] State()
        {
            lock (_gate) return Json(new
            {
                type = "review", session = _session, revision = _revision,
                selected = _selected, stale = _stale
            });
        }

        internal byte[] Read(string session, int? index)
        {
            RouteWebEntry[] rows;
            lock (_gate)
            {
                if (_stale || _session.Length == 0 || _session != session
                    || (index.HasValue && Index(index.Value) < 0)) return null;
                rows = _rows;
            }
            var result = index.HasValue ? Json(rows[index.Value].Scene())
                : Json(rows.Select((row, i) => row.Summary(i)).ToArray());
            lock (_gate) return _session == session && !_stale ? result : null;
        }

        private int Index(int value) => value >= 0 && value < _rows.Length ? value : -1;

        private static byte[] Json(object value)
            => Encoding.UTF8.GetBytes(new JavaScriptSerializer
            {
                MaxJsonLength = 16 * 1024 * 1024, RecursionLimit = 64
            }.Serialize(value));
    }
}
