using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using UNCAD.Infra;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    /// <summary>
    /// 长任务进度窗（2026-11-02 大批量响应性；UX-003/UX-004 统一进度与安全取消契约）：
    /// 千/万级图框的批处理必须让用户看到真实进展，否则 CAD 主线程被命令占满、
    /// 界面“未响应”，最后一次性蹦完。
    ///
    /// 用法（命令主线程）：new ProgressWindow(title) → Show() → 循环里
    /// Update(status, current, total)（必要时 SetStage / ReportIssues / SetLockWait /
    /// SetIndeterminate）→ CloseByOwner()。Update 内部在 Render 优先级泵一次调度器，
    /// 让本窗体在同步命令循环里也能即时重绘；窗体不产生命令重入。
    ///
    /// 契约：
    /// - 进度窗只陈述“正在发生什么”，绝不自行宣告业务成功；最终结果只由结果页/操作记录给出，
    ///   未提交不得因关闭进度窗而变成成功。
    /// - 用户点标题栏 X 不会关闭进度窗（关闭动作不得冒充取消）；命令收尾只能走 CloseByOwner()。
    /// - 取消控件仅在调用方显式调用 EnableSafeCancel 并给出安全边界后出现；一旦
    ///   EnterCommitBoundary 进入提交阶段，取消入口永久隐藏。
    /// </summary>
    public sealed partial class ProgressWindow : FluentWindow
    {
        /// <summary>ETA 至少采集到的完成项数；样本不足时宁可不显示，也不给误导性时间。</summary>
        internal const int MinimumEtaSamples = 3;

        /// <summary>ETA 至少经过的时间；短任务不值得估算。</summary>
        internal static readonly TimeSpan MinimumEtaElapsed = TimeSpan.FromSeconds(2);

        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private readonly DispatcherTimer _elapsedTimer;
        private bool _closeByOwner;
        private bool _commitBoundary;
        private bool _cancelNotified;
        private Action _cancelRequested;
        private int _warnings;
        private int _failures;
        private bool _lockWaitActive;
        private TimeSpan? _eta;

        public ProgressWindow()
        {
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            // UX-003：即使调用方长时间不 Update，耗时也每 0.5 秒刷新一次。
            _elapsedTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            _elapsedTimer.Tick += (sender, args) => RefreshElapsed();
            Loaded += (sender, args) =>
            {
                RefreshElapsed();
                _elapsedTimer.Start();
            };
            Closed += (sender, args) => _elapsedTimer.Stop();
            // 3.2.0.6（审计修复）：进度窗对用户不可关闭——此前保留标题栏 X，批量
            // 中途点掉后命令继续跑但用户失去进度可见（后续 Update 静默作用于已
            // 关窗口）。进度窗没有取消语义，关闭动作只会制造"卡死了？"的错觉。
            // 3.2.0.8（现场回归修复）：只拦**用户**关闭——3.2.0.7 的无条件
            // Cancel=true 把命令收尾的 Close() 也取消了，XLAYOUT 排版完成后
            // 进度窗永久滞留（用户现场报告"都排好了还在显示"）。命令收尾一律
            // 走 CloseByOwner()。
            Closing += (sender, args) =>
            {
                if (!_closeByOwner) args.Cancel = true;
            };
        }

        /// <summary>命令收尾专用关闭：绕过"用户不可关闭"守卫（唯一合法出口）。</summary>
        public void CloseByOwner()
        {
            _closeByOwner = true;
            try { Close(); }
            finally { _closeByOwner = false; }
        }

        public ProgressWindow(string title) : this()
        {
            TitleText.Text = title ?? "处理进度";
            Title = title ?? "处理进度";
        }

        /// <summary>当前是否仍可取消（调用方声明了安全取消点且未进入提交边界）。</summary>
        internal bool CanCancel => !_commitBoundary
            && CancelButton.Visibility == Visibility.Visible
            && CancelButton.IsEnabled;

        /// <summary>当前耗时（测试/状态断言用）。</summary>
        internal TimeSpan Elapsed => _elapsed.Elapsed;

        /// <summary>设置真实阶段名（如“读取图框身份”“预检”“写入图纸”“提交变更”）；传空隐藏。</summary>
        public void SetStage(string stage)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => SetStage(stage));
                return;
            }
            string text = (stage ?? "").Trim();
            StageText.Text = text;
            StageText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            RefreshElapsed();
        }

        /// <summary>更新进度并立即重绘（同线程安全；跨线程自动调度）。</summary>
        public void Update(string status, int current, int total)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => Update(status, current, total));
                return;
            }
            Bar.IsIndeterminate = false;
            StatusText.Text = status ?? "";
            double safeTotal = Math.Max(1, total);
            Bar.Maximum = safeTotal;
            Bar.Value = Math.Min(current, safeTotal);
            CountText.Text = current + " / " + total;
            ClearLockWaitIfNoIssues();
            TimeSpan elapsed = _elapsed.Elapsed;
            _eta = EstimateRemaining(elapsed, current, total);
            RefreshElapsed();
            // Render 高于 Input。仅在调用方明确开放的安全取消点处理输入，
            // 否则同步循环会重绘进度却一直不处理取消按钮。
            Dispatcher.Invoke(CanCancel ? DispatcherPriority.Background : DispatcherPriority.Render,
                new Action(() => { }));
        }

        /// <summary>不确定态（总量未知/由 AutoCAD 内部主导的阶段，如事务提交）。</summary>
        public void SetIndeterminate(string status)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => SetIndeterminate(status));
                return;
            }
            ApplyIndeterminate(status);
            ClearLockWaitIfNoIssues();
            RefreshElapsed();
            Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
        }

        private void ApplyIndeterminate(string status)
        {
            Bar.IsIndeterminate = true;
            StatusText.Text = status ?? "";
            CountText.Text = "";
            _eta = null;
        }

        /// <summary>
        /// 上报当前累计的警告/失败数量（例如 U1PDF 的跳过与失败）；都为 0 时隐藏，
        /// 超过阈值改用危险色。调用方可在每项处理后更新，便于用户中途发现异常。
        /// </summary>
        public void ReportIssues(int warnings, int failures)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => ReportIssues(warnings, failures));
                return;
            }
            _warnings = Math.Max(0, warnings);
            _failures = Math.Max(0, failures);
            _lockWaitActive = false;
            if (_warnings == 0 && _failures == 0)
            {
                IssueText.Visibility = Visibility.Collapsed;
                IssueText.Text = "";
                return;
            }
            string text = _failures > 0
                ? "警告 " + _warnings + " · 失败 " + _failures
                : "警告 " + _warnings;
            IssueText.Text = text;
            IssueText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
                _failures > 0 ? "UncadDangerFgBrush" : "UncadWarningFgBrush");
            IssueText.Visibility = Visibility.Visible;
        }

        /// <summary>锁等待状态：明确尚未开始写入，避免用户把等待当成“卡住”或误以为已提交。</summary>
        public void SetLockWait(string status)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => SetLockWait(status));
                return;
            }
            SetStage("等待写入锁");
            ApplyIndeterminate(string.IsNullOrWhiteSpace(status)
                ? "等待其他程序释放文件/输出锁（尚未开始写入）…" : status);
            _lockWaitActive = true;
            IssueText.Text = "等待资源释放（尚未开始写入，已提交内容不会被改动）";
            IssueText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
                "UncadWarningFgBrush");
            IssueText.Visibility = Visibility.Visible;
            RefreshElapsed();
            Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
        }

        /// <summary>
        /// 显式开放安全取消：调用方必须给出取消边界说明（例如“仅取消未处理项，已完成项保留”），
        /// 点击取消只调用回调；窗口不会因点击而关闭，业务层在安全点收尾后自行 CloseByOwner。
        /// 进入提交边界前可调用；提交后调用无效。
        /// </summary>
        public void EnableSafeCancel(string boundaryNote, Action cancelRequested)
        {
            if (cancelRequested == null) throw new ArgumentNullException(nameof(cancelRequested));
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => EnableSafeCancel(boundaryNote, cancelRequested));
                return;
            }
            if (_commitBoundary) return;
            _cancelRequested = cancelRequested;
            _cancelNotified = false;
            CancelHint.Text = string.IsNullOrWhiteSpace(boundaryNote)
                ? "取消仅在安全点生效，已完成内容保留。" : boundaryNote.Trim();
            CancelRow.Visibility = Visibility.Visible;
            CancelButton.Visibility = Visibility.Visible;
            CancelButton.IsEnabled = true;
        }

        /// <summary>
        /// 进入提交边界：取消永久关闭，阶段与说明明确“不可取消”，此后不得把它当作取消入口。
        /// 调用方应同时用 SetIndeterminate 展示提交中状态。
        /// </summary>
        public void EnterCommitBoundary(string note = null)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => EnterCommitBoundary(note));
                return;
            }
            _commitBoundary = true;
            _cancelNotified = true;
            _cancelRequested = null;
            CancelButton.IsEnabled = false;
            CancelButton.Visibility = Visibility.Collapsed;
            CancelHint.Visibility = Visibility.Collapsed;
            CancelRow.Visibility = Visibility.Collapsed;
            CommitNote.Text = string.IsNullOrWhiteSpace(note)
                ? "已进入提交阶段：此阶段不可取消" : note.Trim();
            CommitNote.Visibility = Visibility.Visible;
            SetStage("提交写入（不可取消）");
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            if (_commitBoundary || _cancelNotified || _cancelRequested == null) return;
            _cancelNotified = true;
            CancelButton.IsEnabled = false;
            CancelHint.Text = "正在取消：等待当前安全点结束，未提交的写入不会落盘…";
            SetStage("正在取消");
            try { _cancelRequested(); }
            catch (Exception ex)
            {
                CancelHint.Text = "取消失败：" + ex.Message;
                Log.Warn("进度窗取消回调失败: " + ex.Message);
            }
        }

        private void ClearLockWaitIfNoIssues()
        {
            if (!_lockWaitActive) return;
            _lockWaitActive = false;
            if (_warnings == 0 && _failures == 0)
            {
                IssueText.Visibility = Visibility.Collapsed;
                IssueText.Text = "";
            }
        }

        private void RefreshElapsed()
        {
            if (ElapsedText == null) return;
            ElapsedText.Text = "耗时 " + FormatElapsed(_elapsed.Elapsed);
            if (EtaText == null) return;
            if (_eta.HasValue)
            {
                EtaText.Text = "预计剩余 " + FormatElapsed(_eta.Value);
                EtaText.Visibility = Visibility.Visible;
            }
            else
            {
                EtaText.Text = "";
                EtaText.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>耗时显示：不足 1 小时用 mm:ss，超过 1 小时用 h:mm:ss。</summary>
        internal static string FormatElapsed(TimeSpan value)
        {
            if (value < TimeSpan.Zero) value = TimeSpan.Zero;
            int totalHours = (int)value.TotalHours;
            return totalHours > 0
                ? totalHours.ToString("0") + ":" + value.Minutes.ToString("00")
                    + ":" + value.Seconds.ToString("00")
                : value.Minutes.ToString("00") + ":" + value.Seconds.ToString("00");
        }

        /// <summary>
        /// ETA 估算：只有已完成至少 <see cref="MinimumEtaSamples"/> 项且已耗时至少
        /// <see cref="MinimumEtaElapsed"/> 才给出估计；总量未知/已完成/样本不足返回 null（界面隐藏）。
        /// </summary>
        internal static TimeSpan? EstimateRemaining(TimeSpan elapsed, int current, int total)
        {
            if (current <= 0 || total <= 0 || current >= total) return null;
            if (current < MinimumEtaSamples || elapsed < MinimumEtaElapsed) return null;
            double perItemMs = elapsed.TotalMilliseconds / current;
            return TimeSpan.FromMilliseconds(perItemMs * (total - current));
        }
    }
}
