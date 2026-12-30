using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Infra.RouteAi
{
    internal sealed class AiSettings
    {
        internal const string DefaultAddress = "https://api.openai.com/v1/responses";
        internal const string DefaultModel = "gpt-4.1";
        internal Uri Endpoint { get; }
        internal string Model { get; }
        internal string ApiKey { get; }
        internal bool Configured => !string.IsNullOrEmpty(ApiKey);

        private AiSettings(Uri endpoint, string model, string key)
        {
            Endpoint = endpoint;
            Model = model;
            ApiKey = key;
        }

        internal static Uri Address(string input)
        {
            string raw = (input ?? "").Trim();
            raw = raw.Length == 0 ? DefaultAddress : raw.TrimEnd('/');
            if (raw.Length > 512 || raw.Any(char.IsWhiteSpace) || raw.IndexOfAny(new[] { '?', '#', '\\' }) >= 0 ||
                !Uri.TryCreate(raw, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo) ||
                string.IsNullOrEmpty(uri.Host) || (uri.Scheme != Uri.UriSchemeHttps &&
                    !(uri.Scheme == Uri.UriSchemeHttp && (uri.Host == "127.0.0.1" || uri.Host == "[::1]" ||
                        uri.Host == "localhost"))))
                throw new FormatException("请填写 HTTPS 服务地址，不含账户、参数或片段。本机调试可用 http://127.0.0.1。");
            string path = uri.AbsolutePath.TrimEnd('/');
            if (path.EndsWith("/responses", StringComparison.Ordinal)) return uri;
            return new Uri(raw + (path.EndsWith("/v1", StringComparison.Ordinal) ? "/responses" : "/v1/responses"));
        }

        internal static string ModelName(string input)
        {
            string model = (input ?? "").Trim();
            if (model.Length == 0) return DefaultModel;
            if (model.Length > 128 || model.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
                throw new FormatException("模型名称不能有空格或控制字符，最长 128 个字符。");
            return model;
        }

        internal static string Protect(Uri endpoint, string input)
        {
            string key = (input ?? "").Trim();
            if (key.Length < 1 || key.Length > 2048 || key.Any(c => c < 33 || c > 126))
                throw new FormatException("API Key 应为一行有效字符，不含空格。");
            return TokenCipher.Encrypt(endpoint.AbsoluteUri + "\n" + key);
        }

        internal static AiSettings Read(string address, string model, string encrypted)
        {
            var endpoint = Address(address);
            string plain = TokenCipher.TryDecrypt(encrypted);
            string prefix = endpoint.AbsoluteUri + "\n";
            string key = plain != null && plain.StartsWith(prefix, StringComparison.Ordinal)
                ? plain.Substring(prefix.Length) : null;
            return new AiSettings(endpoint, ModelName(model), key);
        }

        internal static AiSettings Load() => Read(Settings.Get(ConfigKeys.AiEndpoint, DefaultAddress),
            Settings.Get(ConfigKeys.AiModel, DefaultModel), Settings.Get(ConfigKeys.AiCredential, ""));

        internal static void PrepareSave(IDictionary<string,string> values, string key, bool clear)
        {
            var uri = Address(values[ConfigKeys.AiEndpoint]);
            values[ConfigKeys.AiEndpoint] = uri.AbsoluteUri;
            values[ConfigKeys.AiModel] = ModelName(values[ConfigKeys.AiModel]);
            if (!clear && !string.IsNullOrEmpty(key))
                values[ConfigKeys.AiCredential] = Protect(uri, key);
            else if (clear || !Read(uri.AbsoluteUri, values[ConfigKeys.AiModel],
                Settings.Get(ConfigKeys.AiCredential, "")).Configured)
                values[ConfigKeys.AiCredential] = "";
        }
    }
}
