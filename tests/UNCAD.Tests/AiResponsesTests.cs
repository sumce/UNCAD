using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UNCAD.Core.RouteAi;
using UNCAD.Infra.RouteAi;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class AiResponsesTests
    {
        private static readonly byte[] Png = {137,80,78,71,13,10,26,10,1,2,3,4};
        private static AiSettings Local()
        {
            var uri = AiSettings.Address("http://127.0.0.1:18341");
            return AiSettings.Read(uri.AbsoluteUri, "sample", AiSettings.Protect(uri, "offline-fake"));
        }

        private sealed class Stub : HttpMessageHandler
        {
            internal int Calls;
            internal string Body;
            internal HttpStatusCode Status = HttpStatusCode.OK;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Calls++;
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("http://127.0.0.1:18341/v1/responses", request.RequestUri.AbsoluteUri);
                Assert.Equal("Bearer offline-fake", request.Headers.Authorization.ToString());
                Body = await request.Content.ReadAsStringAsync();
                var content = new JObject
                {
                    ["status"] = "completed",
                    ["output"] = new JArray(new JObject { ["type"] = "reasoning" },
                        new JObject { ["type"] = "message", ["role"] = "assistant",
                            ["content"] = new JArray(new JObject { ["type"] = "output_text",
                                ["text"] = AiRouteTests.Example }) })
                };
                return new HttpResponseMessage(Status) { Content = new StringContent(Status == HttpStatusCode.OK
                    ? content.ToString() : "private offline-fake error") };
            }
        }

        [Fact]
        public async Task OneImageOnlyWithSchemaAndNoAutomaticStorage()
        {
            var stub = new Stub();
            var json = await AiResponsesClient.RecognizeAsync(Local(),Png,CancellationToken.None,stub);
            Assert.Equal(1,stub.Calls);
            Assert.NotNull(AiRoutePlan.Parse(json).Model);
            var req = JObject.Parse(stub.Body);
            Assert.Equal(5,req.Count);
            Assert.False((bool)req["store"]);
            Assert.Equal("sample",(string)req["model"]);
            Assert.Equal(AiRouteContract.Instructions,(string)req["instructions"]);
            Assert.Single((JArray)req["input"]);
            var data = req["input"][0]["content"];
            Assert.Equal(2,((JArray)data).Count);
            Assert.Equal("input_image",(string)data[1]["type"]);
            Assert.Equal("data:image/png;base64," + Convert.ToBase64String(Png),(string)data[1]["image_url"]);
            Assert.Equal("json_schema",(string)req["text"]["format"]["type"]);
            Assert.True((bool)req["text"]["format"]["strict"]);
            Assert.True(JToken.DeepEquals(AiRouteContract.Schema(),req["text"]["format"]["schema"]));
            Assert.DoesNotContain("offline-fake",stub.Body);
        }

        [Theory]
        [InlineData(302)]
        [InlineData(401)]
        [InlineData(429)]
        [InlineData(503)]
        public async Task NoRetryOrServerErrorEcho(int status)
        {
            var stub = new Stub { Status = (HttpStatusCode)status };
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                AiResponsesClient.RecognizeAsync(Local(),Png,CancellationToken.None,stub));
            Assert.Contains(status.ToString(),error.Message);
            Assert.DoesNotContain("offline-fake",error.Message);
            Assert.Equal(1,stub.Calls);
        }

        [Fact]
        public async Task CancellationAndMissingKeySendNothing()
        {
            var stub = new Stub();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                AiResponsesClient.RecognizeAsync(Local(),Png,new CancellationToken(true),stub));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                AiResponsesClient.RecognizeAsync(AiSettings.Read(null,null,null),Png,CancellationToken.None,stub));
            Assert.Equal(0,stub.Calls);
        }

        [Theory]
        [InlineData("{\"status\":\"incomplete\",\"output\":[]}")]
        [InlineData("{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"role\":\"assistant\",\"content\":[{\"type\":\"refusal\"}]}]}")]
        [InlineData("{\"status\":\"completed\",\"output\":[],\"error\":{\"message\":\"secret\"}}")]
        public void NoPartialOutputOrRefusalIsTreatedAsDrawingData(string value)
        {
            var error = Assert.Throws<FormatException>(() => AiResponsesClient.Extract(value));
            Assert.DoesNotContain("secret",error.Message);
        }
    }
}
