using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using UNCAD.Core.ConfigShare;
using UNCAD.Core.Contracts;

namespace UNCAD.Infra
{
    /// <summary>单个配置键在导入前后的差异；UI 用它展示“将变更”列表。</summary>
    public sealed class ConfigShareChange
    {
        public ConfigShareChange(string key, string currentValue, string sharedValue)
        {
            Key = key ?? "";
            CurrentValue = currentValue ?? "";
            SharedValue = sharedValue ?? "";
        }

        /// <summary>注册表键名，例如 UNL_HEIGHT。</summary>
        public string Key { get; }
        /// <summary>本机当前值；未设置时为空字符串。</summary>
        public string CurrentValue { get; }
        /// <summary>分享码中的值。</summary>
        public string SharedValue { get; }
        /// <summary>本机尚未设置该键（导入后等于新增）。</summary>
        public bool IsNew => CurrentValue.Length == 0;
    }

    /// <summary>分享码预览：来源信息、可应用的配置项、将发生的变更和被跳过的键。</summary>
    public sealed class ConfigSharePreview
    {
        internal ConfigSharePreview(string product, string version, int formatVersion,
            DateTimeOffset createdUtc, IReadOnlyDictionary<string, string> items,
            IReadOnlyList<ConfigShareChange> changes, IReadOnlyList<string> skippedKeys)
        {
            Product = product ?? "";
            Version = version ?? "";
            FormatVersion = formatVersion;
            CreatedUtc = createdUtc;
            Items = items;
            Changes = changes;
            SkippedKeys = skippedKeys;
        }

        /// <summary>导出方产品名，旧分享码保留原名称。</summary>
        public string Product { get; }
        /// <summary>导出方插件版本标签，例如 2.10.0。</summary>
        public string Version { get; }
        /// <summary>分享码格式版本（当前 1）。</summary>
        public int FormatVersion { get; }
        /// <summary>分享码创建时间（导出方本地时间带偏移）。</summary>
        public DateTimeOffset CreatedUtc { get; }
        /// <summary>分享码中可应用的配置项（已按白名单过滤）。</summary>
        public IReadOnlyDictionary<string, string> Items { get; }
        /// <summary>与本机当前值不同的配置项，按 Key 排序；相同值不会出现在这里。</summary>
        public IReadOnlyList<ConfigShareChange> Changes { get; }
        /// <summary>被跳过的键，包括不支持的配置项和值。</summary>
        public IReadOnlyList<string> SkippedKeys { get; }
    }

    /// <summary>导入结果：成功写入的键与被跳过的键（未知/敏感/不支持的键）。</summary>
    public sealed class ConfigShareImportResult
    {
        internal ConfigShareImportResult(IReadOnlyList<string> applied,
            IReadOnlyList<string> skipped)
        {
            Applied = applied;
            Skipped = skipped;
        }

        /// <summary>已写入的配置键（按名称排序）。</summary>
        public IReadOnlyList<string> Applied { get; }
        /// <summary>被跳过的键（未知或禁止分享）。</summary>
        public IReadOnlyList<string> Skipped { get; }
        public int AppliedCount => Applied.Count;
        public int SkippedCount => Skipped.Count;
    }

    /// <summary>
    /// 配置分享服务：把本机 U1SET 配置导出为 Base64 分享码，或从分享码预览/导入配置。
    /// 只接受明确列出的绘图、文字和排版参数。路径、授权、自由文本及新增字段默认不参与分享。
    /// 导入通过 Settings.SetMany 一次原子写入（注册表实现自带快照回滚）。
    /// </summary>
    public sealed class ConfigShareService
    {
        // 只放行固定选项及 U1SET 数值控件的范围。旧码也在解码并核对原校验和后走同一规则。
        private static readonly Dictionary<string, Func<string, bool>> Shareable =
            new Dictionary<string, Func<string, bool>>(StringComparer.Ordinal)
            {
                [ConfigKeys.UnlHeight] = Number(1, 100000),
                [ConfigKeys.UnlPos] = value => Flag(value) || value == "2",
                [ConfigKeys.UnlOffset] = Number(0, 100000),
                [ConfigKeys.QuickLineFollow] = Flag,
                [ConfigKeys.QuickLineHighlight] = Flag,
                [ConfigKeys.QuickLineRestore] = Flag,
                [ConfigKeys.UnqHeight] = Number(1, 100000),
                [ConfigKeys.UnqLineOff] = Number(0, 100000),
                [ConfigKeys.UnqTextOff] = Number(0, 100000),
                [ConfigKeys.UnqSide] = Flag,
                [ConfigKeys.ConduitLineOff] = Number(0, 100000),
                [ConfigKeys.ConduitTextOff] = Number(0, 100000),
                [ConfigKeys.ConduitSide] = Flag,
                [ConfigKeys.UnaddHeight] = Number(1, 100000),
                [ConfigKeys.FillTextHeight] = Number(1, 100000),
                [ConfigKeys.StyleWidth] = Number(0.01m, 100),
                [ConfigKeys.XLayoutSpacing] = Number(1, 10000000),
                [ConfigKeys.XLayoutLabelTextHeight] = Number(1, 1000000),
                [ConfigKeys.XLayoutLabelDistance] = Number(0, 100000000),
                [ConfigKeys.XLayoutLabelGap] = Number(0, 10000000),
                [ConfigKeys.XLayoutWarningMarker] = Flag
            };

        private static bool Flag(string value) => value == "0" || value == "1";

        private static Func<string, bool> Number(decimal min, decimal max)
            => value => value != null && value.Length <= 32
                && value.All(c => c == '.' || (c >= '0' && c <= '9'))
                && decimal.TryParse(value, NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var number)
                && number >= min && number <= max;

        /// <summary>生产默认实例：读写注册表当前配置档。</summary>
        public static ConfigShareService Default { get; } =
            new ConfigShareService(RegistrySettingsStore.Instance);

        private readonly ISettingsStore _store;

        internal ConfigShareService(ISettingsStore store)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
        }

        /// <summary>导出当前本机配置为 Base64 分享码（只导出显式设置过的白名单键）。</summary>
        public static string Export() => Default.ExportCode();

        /// <summary>解析并预览分享码，不写配置；格式/校验错误抛出中文异常。</summary>
        public static ConfigSharePreview Preview(string code) => Default.PreviewCode(code);

        /// <summary>解析校验后原子导入分享码；未知/敏感键跳过，全部不可用时抛出中文异常。</summary>
        public static ConfigShareImportResult Import(string code) => Default.ImportCode(code);

        internal string ExportCode()
        {
            var items = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var rule in Shareable)
            {
                string value = _store.Get(rule.Key, null);
                if (rule.Value(value)) items[rule.Key] = value;
            }
            var payload = new ConfigSharePayload
            {
                Version = ConfigSharePayload.CurrentVersion,
                Product = ConfigSharePayload.ProductName,
                AppVersion = ProductMetadata.DetailedVersionText,
                CreatedUtc = DateTimeOffset.Now,
                Items = items
            };
            return ConfigShareCodec.Encode(payload);
        }

        internal ConfigSharePreview PreviewCode(string code)
        {
            ConfigSharePayload payload = ConfigShareCodec.Decode(code);
            var items = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var changes = new List<ConfigShareChange>();
            var skipped = new List<string>();
            foreach (KeyValuePair<string, string> item in payload.Items)
            {
                if (!Shareable.TryGetValue(item.Key, out var accepts) || !accepts(item.Value))
                {
                    skipped.Add(item.Key);
                    continue;
                }
                items[item.Key] = item.Value ?? "";
                string current = _store.Get(item.Key, null) ?? "";
                if (!string.Equals(current, item.Value ?? "", StringComparison.Ordinal))
                    changes.Add(new ConfigShareChange(item.Key, current, item.Value));
            }
            return new ConfigSharePreview(payload.Product, payload.AppVersion,
                payload.Version, payload.CreatedUtc, items, changes,
                skipped.OrderBy(value => value, StringComparer.Ordinal).ToArray());
        }

        internal ConfigShareImportResult ImportCode(string code)
        {
            ConfigSharePreview preview = PreviewCode(code);
            if (preview.Items.Count == 0)
                throw new InvalidOperationException(
                    "分享码中没有可应用的 UNCAD 配置项（不支持的键或值已全部跳过）。");

            var values = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> item in preview.Items)
                values[item.Key] = item.Value ?? "";
            try
            {
                // 一次 SetMany：注册表实现会先整体校验，失败时按快照回滚，不会留下半套配置。
                _store.SetMany(values);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "配置导入失败，原配置已尽力恢复：" + ex.Message, ex);
            }
            return new ConfigShareImportResult(values.Keys.ToArray(),
                preview.SkippedKeys);
        }
    }
}
