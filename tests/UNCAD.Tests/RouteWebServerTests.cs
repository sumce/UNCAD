using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.QuickLine;
using UNCAD.Features.Fill;
using UNCAD.Infra;
using UNCAD.Infra.RouteWeb;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("WpfUiSerial")]
    public sealed class RouteWebServerTests
    {
        [Theory]
        [InlineData("0", true)]
        [InlineData("1024", true)]
        [InlineData("65535", true)]
        [InlineData("65536", false)]
        [InlineData("80", false)]
        [InlineData("-1", false)]
        [InlineData("1.2", false)]
        [InlineData("*", false)]
        [InlineData("", false)]
        public void PortIsAutoOrUnprivilegedInteger(string raw, bool valid)
            => Assert.Equal(valid, LoopbackWebHost.TryPort(raw, out _));

        [Fact]
        public void SettingsValidateAndRoundTripWithoutSharingTheLocalListener()
        {
            Assert.False(ConfigShareService.IsShareable(ConfigKeys.RouteWebEnabled));
            Assert.False(ConfigShareService.IsShareable(ConfigKeys.RouteWebPort));
            ReviewUiTest.Run(() =>
            {
                var first = new SettingsWindow(4);
                var next = new SettingsWindow(4);
                try
                {
                    first.SetWebOptions(true,"65536",true);
                    first.DrawPage.ConduitDiameter.Text = "20";
                    first.MachinePage.FillExcelPath.Text = "";
                    ReviewUiTest.Show(first);
                    first.TryConfirm();
                    Assert.False(first.Confirmed);
                    Assert.Equal(4, first.SelectedPageIndex);
                    Assert.Contains("65535",first.Validation.Message);
                    first.StartupPage.WebPort.Text = "49300";
                    var save = first.CollectSettings();
                    next.SetWebOptions(save[ConfigKeys.RouteWebEnabled]=="1",
                        save[ConfigKeys.RouteWebPort],save[ConfigKeys.BundledFab]=="1");
                    Assert.True(next.StartupPage.WebEnabled.IsChecked);
                    Assert.Equal("49300",next.StartupPage.WebPort.Text);
                    Assert.Equal(FabReference.Available, first.MachinePage.BundledFab.IsEnabled);
                    Assert.Contains(FabReference.Available ? "内置 FAB" : "沿用机台轴位",
                        first.MachinePage.PositionStatus.Text);
                    first.TryConfirm();
                    Assert.True(first.Confirmed);
                }
                finally { first.Close(); next.Close(); }
            });
        }

        [Fact]
        public void ServiceRejectsOccupiedPortAndMissingBundle()
        {
            var feed = new RouteWebFeed();
            var busy = new TcpListener(IPAddress.Loopback,0) { ExclusiveAddressUse = true };
            busy.Start();
            try
            {
                int port = ((IPEndPoint)busy.LocalEndpoint).Port;
                Assert.Throws<SocketException>(() => new LoopbackWebHost(feed,port));
            }
            finally { busy.Stop(); }
            Assert.Throws<FileNotFoundException>(() => new LoopbackWebHost(feed,0,Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
        }

        private static string Get(string url, int expected, string token = null, string origin = null,
            string method = "GET")
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            request.Proxy = null;
            request.KeepAlive = false;
            request.Timeout = 6000;
            request.AutomaticDecompression = DecompressionMethods.GZip;
            if (token != null) request.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
            if (origin != null) request.Headers["Origin"] = origin;
            HttpWebResponse result;
            try { result = (HttpWebResponse)request.GetResponse(); }
            catch (WebException e) when (e.Response != null) { result = (HttpWebResponse)e.Response; }
            using (result)
            {
                Assert.Equal(expected, (int)result.StatusCode);
                Assert.Null(result.Headers["Access-Control-Allow-Origin"]);
                Assert.Contains("no-store", result.Headers["Cache-Control"]);
                Assert.Contains("frame-ancestors 'none'", result.Headers["Content-Security-Policy"]);
                using var reader = new StreamReader(result.GetResponseStream());
                return reader.ReadToEnd();
            }
        }

        [Fact]
        public void LoopbackIsReadOnly_SurveyAndFramesNeedThePerStartTicket()
        {
            var feed = new RouteWebFeed();
            var rows = new[] { new RouteWebEntry("M1","测试","UP1","A",ReviewPaneLayoutTests.Route()) };
            var session = feed.Begin(rows,0);
            int port;
            string token;
            using (var web = new LoopbackWebHost(feed,0))
            {
                Assert.True(web.Listening);
                Assert.StartsWith("http://127.0.0.1:", web.LaunchUrl);
                port = new Uri(web.Origin).Port;
                token = new Uri(web.LaunchUrl).Fragment.Substring(1);
                Assert.Equal(64,token.Length);
                string html = Get(web.Origin + "/",200);
                Assert.Contains("app.js",html);
                Assert.DoesNotContain(token,html);
                Get(web.Origin + "/reference",403);
                Get(web.Origin + "/reference",403,token,"https://example.invalid");
                Get(web.Origin + "/reference",405,token,method:"POST");
                Get(web.Origin + "/UNCAD.dll",404,token);
                Get(web.Origin + "/review/" + session,403,"wrong");
                Assert.StartsWith("FAB\t1", Get(web.Origin + "/reference",200,token));
                Assert.Contains("测试", Get(web.Origin + "/review/" + session,200,token));
                Assert.Contains("Segments", Get(web.Origin + "/scene/" + session + "/0",200,token));
                Get(web.Origin + "/scene/" + session + "/1",404,token);
                feed.End(session);
                Get(web.Origin + "/scene/" + session + "/0",404,token);
            }
            using var restart = new LoopbackWebHost(feed,port);
            Assert.True(restart.Listening);
            Get(restart.Origin + "/reference",403,token);
        }

        [Fact]
        public void CoalescedSelectionsKeepDifferentSameNameFramesAndRetireStaleData()
        {
            var feed = new RouteWebFeed();
            var entries = new[] {
                new RouteWebEntry("M1","同名","UP1","A",ReviewPaneLayoutTests.Route()),
                new RouteWebEntry("M1","同名","UP2","B",null)
            };
            int events = 0;
            feed.Changed += () => events++;
            string session = feed.Begin(entries,0);
            feed.Update(session,0,false);
            Assert.Equal(1,events);
            Assert.Contains("\"selected\":0", Encoding.UTF8.GetString(feed.State()));
            string catalog = Encoding.UTF8.GetString(feed.Read(session,null));
            Assert.Contains("UP1",catalog);
            Assert.Contains("UP2",catalog);
            Assert.DoesNotContain("Segments",catalog);
            var route = Encoding.UTF8.GetString(feed.Read(session,0));
            Assert.Contains("Segments",route);
            Assert.Contains("\"bl\":4900",route);
            feed.Update(session,1,false);
            Assert.Contains("\"selected\":1", Encoding.UTF8.GetString(feed.State()));
            Assert.Contains("\"geometry\":null",Encoding.UTF8.GetString(feed.Read(session,1)));
            feed.Update(session,1,true);
            Assert.Null(feed.Read(session,0));
            Assert.Null(feed.Read(session,null));
            feed.Update(session,0,false);
            Assert.NotNull(feed.Read(session,0));
            var current = feed.Begin(entries,1);
            feed.End(session);
            Assert.NotNull(feed.Read(current,1));
            Assert.Null(feed.Read(session,0));
            feed.End(current);
            Assert.Null(feed.Read(current,0));
            Assert.Contains("\"session\":\"\"",Encoding.UTF8.GetString(feed.State()));
        }

        [Fact]
        public void BundledSurveyIsSelfContainedAndExact()
        {
            using var zip = new GZipStream(FabReference.OpenCompressed(), CompressionMode.Decompress);
            using var reader = new StreamReader(zip);
            string[] lines = reader.ReadToEnd().TrimEnd().Split('\n');
            Assert.Equal("FAB\t1",lines[0]);
            Assert.All(lines.Skip(1),line => Assert.Contains(line.Split('\t')[0],new[] {"A","B","P","S"}));
            var store = new UpstreamPositionStore(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")));
            Assert.Null(store.Open("test",false));
            using var session = store.Open("test",true);
            if (!FabReference.Available)
            {
                Assert.Single(lines);
                Assert.Null(session);
                Assert.Null(FabReference.Find("DEMO-BUSA-83"));
                return;
            }
            Assert.Equal(468, lines.Count(line => line.StartsWith("P\t")));
            Assert.Equal(267, lines.Count(line => line.StartsWith("B\t")));
            Assert.Equal(35151, lines.Count(line => line.StartsWith("S\t")));
            Assert.Equal(468,session.Info.Panels);
            var panel = lines.First(l => l.StartsWith("P\t")).Split('\t');
            var resolved = session.Find(panel[1]);
            Assert.Equal(panel[4], resolved.Axis);
            Assert.Equal(double.Parse(panel[5], System.Globalization.CultureInfo.InvariantCulture), resolved.X, 3);
            Assert.Equal(double.Parse(panel[6], System.Globalization.CultureInfo.InvariantCulture), resolved.Y, 3);
            var weak = lines.First(l => l.StartsWith("S\t") && l.Contains("\t仅文字\t")).Split('\t');
            Assert.False(UpstreamLocation.Resolve(new MachineRow { Fr = weak[1], Next = "母线插接口" },
                PlantAxisLayout.Default,session.Find).CanAnchor);
        }

        [Fact]
        public void SyntheticSurveyPreservesSurveyPrecisionAndPortEvidence()
        {
            var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "synthetic-survey.tsv"));
            Assert.Throws<InvalidDataException>(() => FabReference.Parse(new StringReader(text), 3, 2, 10));
            var rows = FabReference.Parse(new StringReader(text), 3, 2, 9);
            UpstreamPositionRow Find(string key) => rows.TryGetValue(key, out var row) ? row : null;
            var cabinet = Find("DEMO-DECK-PP-02");
            Assert.Equal("2/P",cabinet.Axis);
            Assert.Equal(-750,cabinet.X);
            var surveyed = Find("DEMO-BAY-PP-03");
            Assert.Equal(-321.25,surveyed.X,3);
            Assert.Equal(550.125,surveyed.Y,3);
            Assert.Null(Find("DEMO-BUSA"));
            var port = UpstreamLocation.Resolve(new MachineRow {
                Fr = "DEMO-BUSA-1600A-83(12/C)", Next = "母线插接口", PanelFloor = "1F"
            },PlantAxisLayout.Default,Find);
            Assert.True(port.CanAnchor);
            Assert.Equal(2,port.Floor);
            Assert.Equal("8/F",port.Axis);
            Assert.Equal(900,port.NumberOffset);
            Assert.Equal(1200,port.LetterOffset);
            Assert.Equal(4900,port.BlMillimetres);
            Assert.Contains("内置 FAB",port.Details);
            Assert.DoesNotContain("第 0 行",port.Details);
            Assert.False(UpstreamLocation.Resolve(new MachineRow { Fr = "DEMO-BUSA-86", Next = "母线插接口" },
                PlantAxisLayout.Default,Find).CanAnchor);
        }

        [Fact]
        public void ClosingOrInvalidatingAReviewClearsTheFeedWithoutOpeningABrowser()
        {
            ReviewUiTest.Run(() =>
            {
                var rows = new[] { new BatchFillConfirmationRow("A","M","R","",1) };
                var window = new BatchFillConfirmationWindow(rows);
                var feed = RouteWebService.Feed;
                string State() => Encoding.UTF8.GetString(feed.State());
                var entries = new[] { new RouteWebEntry("M","R","UP","A",null) };
                FillRouteWeb.Bind(window,window.OpenRouteWeb,window.ReviewStatus,entries,() => 0,() => false);
                try
                {
                    ReviewUiTest.Show(window);
                    Assert.Contains("\"selected\":0",State());
                    window.ReviewStatus.Display(FillReviewBlock.DrawingChanged);
                    Assert.Contains("\"stale\":true",State());
                    Assert.False(window.ConfirmButton.IsEnabled);
                }
                finally { window.Close(); }
                Assert.Contains("\"session\":\"\"",State());
            });
        }
    }
}
