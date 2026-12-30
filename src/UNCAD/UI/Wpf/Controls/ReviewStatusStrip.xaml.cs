using System;
using System.Windows;
using System.Windows.Controls;
using UNCAD.Core.Fill;

namespace UNCAD.UI.Controls
{
    /// <summary>主评审共享提示。仅操作界面和输入摘要，图纸有效性由命令会话提供。</summary>
    internal sealed partial class ReviewStatusStrip : UserControl
    {
        private Func<string> _summary;
        private UIElement _confirm;
        internal Func<FillReviewBlock> Check { get; set; }
        internal Action<string> CopyText { get; set; }
        internal bool RequiresRebuild { get; private set; }
        internal event Action Invalidated;

        public ReviewStatusStrip() => InitializeComponent();

        internal void Bind(UIElement confirm, Func<string> summary)
        {
            _confirm = confirm;
            _summary = summary;
        }

        internal bool CanSubmit()
        {
            if (RequiresRebuild) return false;
            var block = Check?.Invoke() ?? FillReviewBlock.None;
            Display(block);
            return block == FillReviewBlock.None;
        }

        internal void Display(FillReviewBlock block)
        {
            if (RequiresRebuild) return;
            RequiresRebuild = FillReviewSessionState.RequiresNewPlan(block);
            if (RequiresRebuild)
            {
                _confirm.IsEnabled = false;
                Invalidated?.Invoke();
            }
            StatusText.Text = Describe(block);
            Visibility = block == FillReviewBlock.None ? Visibility.Collapsed : Visibility.Visible;
        }

        internal static string Describe(FillReviewBlock block)
        {
            switch (block)
            {
                case FillReviewBlock.DrawingChanged: return "图纸内容已变化，本次计划已失效。可复制输入，关闭后重新核对。";
                case FillReviewBlock.SettingsChanged: return "配置已变化，本次计划已失效。可复制输入，关闭后重新核对。";
                case FillReviewBlock.WorkbookChanged: return "机台数据已更新或不可用，本次计划已失效。请重新核对台账。";
                case FillReviewBlock.OtherDrawing: return "请先切回原图纸，再确认。本次输入已保留。";
                case FillReviewBlock.OtherSpace: return "请先切回原来的模型空间或布局，再确认。本次输入已保留。";
                case FillReviewBlock.CommandBusy: return "请先结束当前 CAD 命令，再确认。本次输入已保留。";
                case FillReviewBlock.VerificationFailed: return "暂时无法核实图纸或台账，请稍后重试。可先复制本次输入。";
                default: return "";
            }
        }

        private void OnCopy(object sender, RoutedEventArgs e)
        {
            try
            {
                string text = _summary?.Invoke() ?? "";
                if (CopyText != null) CopyText(text);
                else if (!TableInteraction.TryCopyToClipboard(text, out string error))
                {
                    CopyButton.Content = "复制失败，重试";
                    CopyButton.ToolTip = error;
                    return;
                }
                CopyButton.Content = "已复制 · 再次复制";
                CopyButton.ToolTip = null;
            }
            catch (Exception ex)
            {
                CopyButton.Content = "复制失败，重试";
                CopyButton.ToolTip = ex.Message;
            }
        }
    }
}
