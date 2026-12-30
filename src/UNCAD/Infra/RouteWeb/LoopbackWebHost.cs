using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using WebSocketState = System.Net.WebSockets.WebSocketState;
using EmbedIO;
using EmbedIO.WebSockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using UNCAD.Core.Excel;

namespace UNCAD.Infra.RouteWeb
{
    /// <summary>One read-only HTTP + WebSocket endpoint. No document paths or CAD handles are resolved here.</summary>
    internal sealed class LoopbackWebHost : IDisposable
    {
        private const string Protocol = "uncad.v1";
        private readonly WebServer _server;
        private readonly RouteWebFeed _feed;
        private readonly Func<Stream> _openReference;
        private readonly string _assets;
        private readonly string _key;
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private readonly SemaphoreSlim _requests = new SemaphoreSlim(16);
        private readonly LiveUpdates _updates;
        private int _disposed;

        private static readonly IReadOnlyDictionary<string, string> Assets =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["/index.html"] = "text/html; charset=utf-8",
                ["/styles.css"] = "text/css; charset=utf-8",
                ["/app.js"] = "text/javascript; charset=utf-8",
                ["/vendor/three/three.module.min.js"] = "text/javascript; charset=utf-8",
                ["/vendor/three/three.core.min.js"] = "text/javascript; charset=utf-8",
                ["/vendor/three/OrbitControls.js"] = "text/javascript; charset=utf-8"
            };

        internal string Origin { get; }
        internal int RequestedPort { get; }
        internal string LaunchUrl => Origin + "/#" + _key;
        internal bool Listening => _disposed == 0 && _server.State == WebServerState.Listening;

        internal static bool TryPort(string raw, out int port) =>
            int.TryParse(raw?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port)
            && (port == 0 || (port >= 1024 && port <= 65535));

        internal LoopbackWebHost(RouteWebFeed feed, int port, string assets = null,
            Func<Stream> openReference = null)
        {
            _openReference = openReference ?? FabReference.OpenCompressed;
            if (port != 0 && (port < 1024 || port > 65535)) throw new ArgumentOutOfRangeException(nameof(port));
            RequestedPort = port;
            _feed = feed ?? throw new ArgumentNullException(nameof(feed));
            _assets = assets ?? Path.Combine(Path.GetDirectoryName(typeof(LoopbackWebHost).Assembly.Location),
                "Web", "QuickLineOrbit");
            foreach (string name in Assets.Keys)
                if (!File.Exists(AssetPath(name))) throw new FileNotFoundException("Web 3D 资源缺失，请重新安装 UNCAD。");
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            _key = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
            Origin = "http://127.0.0.1:" + ReservePort(port).ToString(CultureInfo.InvariantCulture);
            _server = new WebServer(HttpListenerMode.EmbedIO, Origin + "/");
            _updates = new LiveUpdates(feed);
            _server.WithModule(new Gate(this)).WithModule(_updates);
            // EmbedIO's managed listener doesn't depend on HTTP.sys reservations or UAC.
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _server.StateChanged += (_, e) =>
            {
                if (e.NewState == WebServerState.Listening) started.TrySetResult(true);
                if (e.NewState == WebServerState.Stopped) started.TrySetResult(false);
            };
            _ = Task.Run(async () =>
            {
                try { await _server.RunAsync(_shutdown.Token).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    if (!_shutdown.IsCancellationRequested)
                        Log.Warn("Web 3D listener stopped: " + ex.GetType().Name);
                }
                finally { started.TrySetResult(false); }
            });
            if (!started.Task.Wait(2000) || !started.Task.Result)
            {
                Dispose();
                throw new IOException("本机 Web 服务无法启动。");
            }
        }

        private static int ReservePort(int port)
        {
            var probe = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            try
            {
                probe.Start();
                return ((IPEndPoint)probe.LocalEndpoint).Port;
            }
            finally { probe.Stop(); }
        }

        private string AssetPath(string url) => Path.Combine(_assets, url.Substring(1).Replace('/', Path.DirectorySeparatorChar));

        // Only an authenticated upgrade may fall through to the WebSocket module.
        private sealed class Gate : WebModuleBase
        {
            private readonly LoopbackWebHost _host;
            internal Gate(LoopbackWebHost host) : base("/") => _host = host;
            public override bool IsFinalHandler => false;
            protected override Task OnRequestAsync(IHttpContext context) => _host.DispatchAsync(context);
        }

        private async Task DispatchAsync(IHttpContext context)
        {
            var response = context.Response;
            var request = context.Request;
            bool upgrade = false;
            if (!_requests.Wait(0))
            {
                response.StatusCode = 503;
                context.SetHandled();
                return;
            }
            try
            {
                response.Headers["Cache-Control"] = "no-store";
                response.Headers["X-Content-Type-Options"] = "nosniff";
                response.Headers["Referrer-Policy"] = "no-referrer";
                response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; "
                    + "img-src 'self' data:; connect-src 'self' " + Origin.Replace("http://", "ws://")
                    + "; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
                if (!IPAddress.Loopback.Equals(request.RemoteEndPoint?.Address)
                    || !IPAddress.Loopback.Equals(request.LocalEndPoint?.Address)
                    || "http://" + request.Headers["Host"] != Origin
                    || (request.Headers["Origin"] != null && request.Headers["Origin"] != Origin))
                {
                    response.StatusCode = 403;
                    return;
                }
                if (request.HttpMethod != "GET" || request.HasEntityBody) { response.StatusCode = 405; return; }
                string path = request.RawUrl;
                if (path == "/live" && request.IsWebSocketRequest)
                {
                    string[] tokens = (request.Headers["Sec-WebSocket-Protocol"] ?? "").Split(',');
                    if (request.Headers["Origin"] != Origin || tokens.Length != 2
                        || tokens[0].Trim() != Protocol || tokens[1].Trim() != "key." + _key)
                    {
                        response.StatusCode = 403;
                        return;
                    }
                    // EmbedIO negotiates one protocol per header value. Strip the credential
                    // before negotiation so only the public protocol can ever be echoed.
                    request.Headers["Sec-WebSocket-Protocol"] = Protocol;
                    if (_updates.Full) { response.StatusCode = 503; return; }
                    upgrade = true;
                    return;
                }
                if (path == "/") path = "/index.html";
                if (Assets.TryGetValue(path, out string type))
                {
                    response.ContentType = type;
                    using var file = File.OpenRead(AssetPath(path));
                    response.ContentLength64 = file.Length;
                    await file.CopyToAsync(response.OutputStream, 65536, _shutdown.Token).ConfigureAwait(false);
                    return;
                }
                if (request.Headers["Authorization"] != "Bearer " + _key)
                {
                    response.StatusCode = 403;
                    return;
                }
                if (path == "/reference")
                {
                    using var source = _openReference();
                    response.ContentType = "text/plain; charset=utf-8";
                    response.Headers["Content-Encoding"] = "gzip";
                    response.ContentLength64 = source.Length;
                    await source.CopyToAsync(response.OutputStream, 65536, _shutdown.Token).ConfigureAwait(false);
                    return;
                }
                var parts = path.Split('/');
                byte[] payload = null;
                if (parts.Length == 3 && parts[1] == "review")
                    payload = _feed.Read(parts[2], null);
                else if (parts.Length == 4 && parts[1] == "scene"
                    && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out int index))
                    payload = _feed.Read(parts[2], index);
                if (payload == null) { response.StatusCode = 404; return; }
                response.ContentType = "application/json; charset=utf-8";
                response.ContentLength64 = payload.Length;
                await response.OutputStream.WriteAsync(payload, 0, payload.Length, _shutdown.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (!(ex is OperationCanceledException || ex is WebSocketException || ex is IOException
                    || ex is HttpListenerException || ex is ObjectDisposedException))
                    Log.Warn("Web 3D request failed: " + ex.GetType().Name);
                try { response.StatusCode = 500; } catch (Exception) { /* disconnected */ }
            }
            finally
            {
                if (!upgrade) context.SetHandled();
                _requests.Release();
            }
        }

        private sealed class LiveUpdates : WebSocketModule
        {
            private readonly RouteWebFeed _feed;
            // An upgraded HTTP context does not own the socket lifetime. Count only
            // connected tabs and remove them on the WebSocket disconnect callback.
            private const int MaxTabs = 8;
            private readonly Dictionary<string, Subscription> _tabs = new Dictionary<string, Subscription>();
            private bool _disposed;
            internal bool Full { get { lock (_tabs) return _disposed || _tabs.Count >= MaxTabs; } }

            internal LiveUpdates(RouteWebFeed feed) : base("/live", false)
            {
                _feed = feed;
                AddProtocol(Protocol);
            }

            protected override Task OnClientConnectedAsync(IWebSocketContext context)
            {
                // Several upgrades may have passed the HTTP gate simultaneously.
                lock (_tabs)
                {
                    if (!_disposed && _tabs.Count < MaxTabs && !_tabs.ContainsKey(context.Id))
                    {
                        var subscription = new Subscription(_feed, context);
                        _tabs.Add(context.Id, subscription);
                        subscription.Start();
                        return Task.CompletedTask;
                    }
                }
                return context.WebSocket.CloseAsync(CloseStatusCode.PolicyViolation, "Too many tabs", CancellationToken.None);
            }

            protected override Task OnClientDisconnectedAsync(IWebSocketContext context)
            {
                lock (_tabs)
                {
                    if (_tabs.TryGetValue(context.Id, out var subscription))
                    {
                        _tabs.Remove(context.Id);
                        subscription.Stop();
                    }
                }
                return Task.CompletedTask;
            }

            protected override Task OnMessageReceivedAsync(IWebSocketContext context, byte[] buffer, IWebSocketReceiveResult result)
                => context.WebSocket.CloseAsync(CloseStatusCode.PolicyViolation, "Read only", CancellationToken.None);

            protected override void Dispose(bool disposing)
            {
                lock (_tabs)
                {
                    _disposed = true;
                    foreach (var tab in _tabs.Values) tab.Stop();
                    _tabs.Clear();
                }
                base.Dispose(disposing);
            }
        }

        private sealed class Subscription
        {
            private readonly RouteWebFeed _feed;
            private readonly IWebSocketContext _tab;
            private readonly object _gate = new object();
            private bool _stopped, _sending, _dirty;

            internal Subscription(RouteWebFeed feed, IWebSocketContext tab)
            {
                _feed = feed;
                _tab = tab;
            }

            internal void Start()
            {
                lock (_gate)
                {
                    if (_stopped) return;
                    _feed.Changed += Notify;
                    Notify();
                }
            }

            internal void Stop()
            {
                lock (_gate) _stopped = true;
                _feed.Changed -= Notify;
            }

            private void Notify()
            {
                lock (_gate)
                {
                    if (_stopped) return;
                    _dirty = true;
                    if (_sending) return;
                    _sending = true;
                    _ = Task.Run(SendLatestAsync);
                }
            }

            // One writer per tab. While a send is pending, coalesce selections to the latest one.
            private async Task SendLatestAsync()
            {
                try
                {
                    while (true)
                    {
                        lock (_gate)
                        {
                            if (_stopped || !_dirty) { _sending = false; return; }
                            _dirty = false;
                        }
                        if (_tab.WebSocket.State != WebSocketState.Open) { Stop(); return; }
                        await _tab.WebSocket.SendAsync(_feed.State(), true, _tab.CancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception) { Stop(); }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _shutdown.Cancel();
            _server.Dispose();
        }
    }
}
