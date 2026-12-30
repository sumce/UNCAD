using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UNCAD.Core.RouteAi;

namespace UNCAD.Infra.RouteAi
{
    /// <summary>Single explicit image request. Never follow redirects or include a file path in a request.</summary>
    internal static class AiResponsesClient
    {
        private const int MaxResponse = 2 * 1024 * 1024;

        internal static JObject RequestBody(string model, byte[] png)
        {
            if (png == null || png.Length < 8 || png.Length > 16 * 1024 * 1024 ||
                !png.Take(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                throw new FormatException("绘图区图片不是有效的 PNG 或超过 16 MB。");
            return new JObject
            {
                ["model"] = model, ["store"] = false,
                ["instructions"] = AiRouteContract.Instructions,
                ["input"] = new JArray(new JObject
                {
                    ["role"] = "user",
                    ["content"] = new JArray(
                        new JObject { ["type"] = "input_text", ["text"] = "读取这张绘图区的路线，按约定输出重构 JSON。" },
                        new JObject { ["type"] = "input_image", ["detail"] = "high",
                            ["image_url"] = "data:image/png;base64," + Convert.ToBase64String(png) })
                }),
                ["text"] = new JObject
                {
                    ["format"] = new JObject { ["type"] = "json_schema", ["name"] = "uncad_route",
                        ["strict"] = true, ["schema"] = AiRouteContract.Schema() }
                }
            };
        }

        internal static async Task<string> RecognizeAsync(AiSettings settings, byte[] png,
            CancellationToken cancellation, HttpMessageHandler handler = null)
        {
            if (settings?.Configured != true) throw new InvalidOperationException("请先在 U1SET 配置 API Key。");
            cancellation.ThrowIfCancellationRequested();
            using var client = new HttpClient(handler ?? new HttpClientHandler
            {
                AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
            }) { Timeout = TimeSpan.FromMinutes(3), MaxResponseContentBufferSize = MaxResponse };
            using var request = new HttpRequestMessage(HttpMethod.Post, settings.Endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
            request.Content = new StringContent(RequestBody(settings.Model, png).ToString(Formatting.None),
                Encoding.UTF8, "application/json");
            try
            {
                using var result = await client.SendAsync(request, cancellation).ConfigureAwait(false);
                if (!result.IsSuccessStatusCode)
                {
                    int status = (int)result.StatusCode;
                    string reason = status == 401 || status == 403 ? "检查 API Key 和模型访问权限。"
                        : status == 429 ? "已达限额，请检查配额或稍后重试。"
                        : status >= 300 && status <= 399 ? "已拒绝跳转，请直接填写最终接口地址。"
                        : status == 413 ? "服务端拒绝了图片大小。"
                        : "检查地址、模型及其图片和结构化输出支持。";
                    throw new InvalidOperationException($"AI 接口返回 HTTP {status}。{reason}");
                }
                string text = await result.Content.ReadAsStringAsync().ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                return Extract(text);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw new InvalidOperationException("识别超时，请检查网络和模型后重试。");
            }
            catch (HttpRequestException)
            {
                // The original exception may contain portions of a configured URL or response.
                throw new InvalidOperationException("无法读取 AI 接口，请检查网络、服务地址和证书。");
            }
        }

        internal static string Extract(string response)
        {
            var result = AiRouteContract.ReadObject(response, MaxResponse);
            if (result["error"]?.Type != null && result["error"].Type != JTokenType.Null ||
                (string)result["status"] != "completed" || !(result["output"] is JArray output))
                throw new FormatException("模型未完成识别，本次不生成路线。请检查服务是否支持 Responses API。");
            var content = output.OfType<JObject>().Where(m => (string)m["type"] == "message" &&
                (string)m["role"] == "assistant").SelectMany(m => (m["content"] as JArray ?? new JArray())
                    .OfType<JObject>()).ToArray();
            if (content.Any(c => (string)c["type"] == "refusal"))
                throw new FormatException("模型未能处理这张图，请核对绘图区。");
            string[] texts = content.Where(c => (string)c["type"] == "output_text" && c["text"]?.Type == JTokenType.String)
                .Select(c => (string)c["text"]).ToArray();
            if (texts.Length != 1) throw new FormatException("接口未返回唯一的路线 JSON。");
            var obj = AiRouteContract.ReadObject(texts[0]);
            AiRouteContract.Validate(obj);
            string pretty = obj.ToString(Formatting.Indented);
            return pretty.Length <= AiRouteContract.MaxJsonChars ? pretty : obj.ToString(Formatting.None);
        }
    }
}
