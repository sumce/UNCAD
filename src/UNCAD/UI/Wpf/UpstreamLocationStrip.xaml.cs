using System.Windows;
using System.Windows.Controls;
using UNCAD.Core.QuickLine;

namespace UNCAD.UI
{
    /// <summary>单框和批量共用的上游定位摘要，切换图框时同时替换定位和来源提示。</summary>
    public partial class UpstreamLocationStrip : UserControl
    {
        public UpstreamLocationStrip() => InitializeComponent();

        internal void Show(UpstreamLocation value, bool directionResolved)
        {
            Visibility = value == null ? Visibility.Collapsed : Visibility.Visible;
            PositionText.Text = value?.Caption ?? "";
            SourceText.Text = value?.CanAnchor == true ? "定位表 · " + value.Details : value?.Details ?? "";
            WarningText.Text = value?.Warning == value?.Details ? "" : value?.Warning ?? "";
            if (value?.CanAnchor == true && !directionResolved)
                WarningText.Text = "路线方向未确认，当前仅显示定位资料。 " + WarningText.Text;
            WarningText.Visibility = WarningText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ToolTip = value == null ? null : value.Caption + "\n" + value.Details;
        }
    }
}
