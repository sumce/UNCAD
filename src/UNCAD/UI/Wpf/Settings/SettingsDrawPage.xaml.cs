using System.Linq;
using System.Windows.Controls;
using UNCAD.Core.QuickLine;

namespace UNCAD.UI
{
    /// <summary>U1SET 绘制标注页。试算只使用当前编辑值，命令执行时才使用保存的配置。</summary>
    public partial class SettingsDrawPage : UserControl
    {
        private bool _loadingAxes;

        public SettingsDrawPage()
        {
            InitializeComponent();
            foreach (TextBox box in new[] { AxisNumberPitch, AxisLetterPitch, AxisSkippedLetters,
                AxisZones, AxisFrom, AxisTo })
                box.TextChanged += (_, __) => RefreshExample();
            ResetAxes.Click += (_, __) => LoadAxes(AxisLayoutDraft.Defaults);
        }

        internal void LoadAxes(AxisLayoutDraft draft)
        {
            _loadingAxes = true;
            try
            {
                AxisNumberPitch.Text = draft.NumberPitch;
                AxisLetterPitch.Text = draft.LetterPitch;
                AxisSkippedLetters.Text = draft.Skipped;
                AxisZones.Text = draft.Zones;
            }
            finally { _loadingAxes = false; }
            RefreshExample();
        }

        internal AxisLayoutDraft ReadAxes() => new AxisLayoutDraft(AxisNumberPitch.Text,
            AxisLetterPitch.Text, AxisSkippedLetters.Text, AxisZones.Text);

        internal Control AxisField(AxisSettingField field)
        {
            switch (field)
            {
                case AxisSettingField.NumberPitch: return AxisNumberPitch;
                case AxisSettingField.LetterPitch: return AxisLetterPitch;
                case AxisSettingField.Skipped: return AxisSkippedLetters;
                default: return AxisZones;
            }
        }

        private void RefreshExample()
        {
            if (_loadingAxes) return;
            if (!ReadAxes().TryBuild(out var layout, out _, out string error))
            {
                ShowExample(error, true);
                AxisOrder.Text = "";
                return;
            }
            AxisOrder.Text = "有效轴号   " + string.Join(" ", layout.Alphabet.ToCharArray())
                + "   " + string.Join(" ", Enumerable.Range(1, 3)
                    .Select(i => layout.LetterAt(layout.Alphabet.Length + i))) + " …";
            if (!QuickLineAxisSpan.TryParse(AxisFrom.Text, out var from, layout)
                || !QuickLineAxisSpan.TryParse(AxisTo.Text, out var to, layout))
            {
                ShowExample(QuickLineAxisSpan.SkippedWarning(AxisFrom.Text, layout)
                    ?? QuickLineAxisSpan.SkippedWarning(AxisTo.Text, layout)
                    ?? "请输入两个轴位，例如 1/A 和 5/A。", true);
                return;
            }
            if (!(from.HasNumber && to.HasNumber || from.HasLetter && to.HasLetter))
            {
                ShowExample("起点和终点至少需要一个相同方向的轴号。", true);
                return;
            }
            ShowExample(QuickLineAxisSpan.Describe(from.ToString(), to.ToString(), layout: layout), false);
        }

        private void ShowExample(string text, bool warning)
        {
            AxisExample.Text = text;
            AxisExample.SetResourceReference(TextBlock.ForegroundProperty,
                warning ? "UncadWarningFgBrush" : "UncadTextPrimaryBrush");
        }
    }
}
