using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UNCAD.UI
{
    /// <summary>状态徽章：语义色文字 + 同色低透明底（深浅主题都可读）。</summary>
    internal sealed class StatusBadge
    {
        internal StatusBadge(string text, string kind)
        {
            Text = text ?? "";
            Kind = kind ?? "neutral";
        }

        public string Text { get; }
        /// <summary>success / caution / critical / neutral。</summary>
        public string Kind { get; }
    }

    /// <summary>
    /// 状态徽章行（D-042 UI 信息完整性，2026-11-03）：XLAYOUT / XSTS / 批量结果窗
    /// 共用的全局状态摘要——一眼看出“几台好、几台有问题”，明细仍在下方表格。
    /// </summary>
    internal static class StatusBadgeBar
    {
        internal static readonly IReadOnlyList<string> Kinds =
            new[] { "success", "caution", "critical", "neutral" };

        /// <summary>把徽章填进 WrapPanel（先清空）。文本格式：如“缺回路 3 台”。</summary>
        internal static void Build(WrapPanel bar, IEnumerable<StatusBadge> badges)
        {
            if (bar == null) throw new ArgumentNullException(nameof(bar));
            bar.Children.Clear();
            foreach (StatusBadge badge in badges ?? Array.Empty<StatusBadge>())
                bar.Children.Add(CreateBadge(badge));
        }

        /// <summary>徽章文本拼接（测试断言用）。</summary>
        internal static string Summary(WrapPanel bar)
        {
            if (bar == null) return "";
            var texts = new List<string>();
            for (int index = 0; index < bar.Children.Count; index++)
            {
                if (bar.Children[index] is Border frame)
                {
                    if (frame.Child is TextBlock label)
                        texts.Add(label.Text);
                    else if (frame.Child is StackPanel stack)
                    {
                        TextBlock inner = stack.Children.OfType<TextBlock>().FirstOrDefault();
                        if (inner != null) texts.Add(inner.Text);
                    }
                }
            }
            return string.Join("|", texts);
        }

        private static Border CreateBadge(StatusBadge badge)
        {
            string kind = Kinds.Contains(badge.Kind) ? badge.Kind : "neutral";
            string prefix = kind == "success" ? "UncadSuccess"
                : kind == "caution" ? "UncadWarning"
                : kind == "critical" ? "UncadDanger"
                : "UncadNeutral";

            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 6,
                Height = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, prefix + "FgBrush");

            var text = new TextBlock
            {
                Text = badge.Text,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, prefix + "FgBrush");

            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(dot);
            content.Children.Add(text);

            var pill = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 4, 12, 4),
                Margin = new Thickness(0, 0, 8, 6),
                BorderThickness = new Thickness(1),
                Child = content
            };
            pill.SetResourceReference(Border.BackgroundProperty, prefix + "BgBrush");
            pill.SetResourceReference(Border.BorderBrushProperty, prefix + "BorderBrush");
            return pill;
        }
    }
}
