// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using EnjoypcMovies.Services;

namespace EnjoypcMovies.Views
{
    /// <summary>
    /// 独立した再生の窓。アプリの中で1つだけ作り、別の動画を選ぶと中身が入れ替わる。
    /// 位置と大きさは閉じるときに覚え、次に開くときに戻す（画面の外になる値は使わない）。
    /// 再生の記録は自分では書かず、イベントで知らせる（書くのは PlaybackHistoryWriter）。
    /// </summary>
    public partial class PlayerWindow : Window
    {
        private static readonly double[] Speeds = { 0.75, 1.0, 1.25, 1.5, 2.0 };

        private readonly AppSettings _settings;
        private readonly DispatcherTimer _uiTimer;
        private MpvPlayerEngine? _engine;
        private string? _currentFilePath;
        private (string Path, double StartSec, bool CountAsNew)? _pending;
        private bool _isDraggingSeek;
        private DateTime _seekHoldUntil = DateTime.MinValue;
        private DateTime _lastProgressReportUtc = DateTime.MinValue;

        // 高画質化の状態
        private UpscaleMode _mode = UpscaleMode.Sharpness;
        private string _modeNotice = "";
        private bool _suppressUpscaleEvent;
        private int _statusTick;
        // 確かめ用（環境変数 ENJOYPC_MPV_STATS=1 のときだけ）：数字をログに書き、画像の保存の依頼を読む。
        private readonly bool _testHooks = Environment.GetEnvironmentVariable("ENJOYPC_MPV_STATS") == "1";
        private int _testTicks;
        private bool _shotBusy;
        // コマ落ちの見張り
        private const int DropWatchSeconds = 20, DropGraceSeconds = 8, DropWindowSeconds = 5, DropThreshold = 10;
        private DateTime _watchStartUtc = DateTime.MinValue;
        private DateTime _lastSampleUtc = DateTime.MinValue;
        private readonly System.Collections.Generic.Queue<(DateTime At, long Drops)> _dropSamples = new();

        /// <summary>新しく再生を始めた（再生回数を1つ増やす）。(ファイル, 始めた位置)</summary>
        public event Action<string, double>? PlaybackStarted;
        /// <summary>今の位置（5秒ごと・切り替え時・閉じるとき）。(ファイル, 位置, 長さ)</summary>
        public event Action<string, double, double>? PlaybackPosition;
        /// <summary>閉じるときに位置と大きさを設定に書いた。</summary>
        public event Action? LayoutSaved;

        // 全画面と、操作の帯の自動隠し
        private const double BarIdleSeconds = 2.5;
        private bool _isFullscreen;
        private bool _wasMaximized;
        private Rect _normalBounds;
        private bool _barVisible = true;
        private System.Drawing.Point _lastMousePos;
        private DateTime _lastMouseMoveUtc = DateTime.UtcNow;
        // 音を消している（ユーザーの操作）。ボスが来たモードの一時的な消音とは別に持つ。
        private bool _muted;
        private bool? _lastPausedShown;

        /// <summary>ボスが来たモードの「隠す」（ボタン、または窓を使っているときの Shift×2）。隠す本体はメインの窓がする。</summary>
        public event Action? BossHideRequested;

        /// <summary>「前の動画（-1）／次の動画（+1）」が押された。つなぐ先（サーチ画面の並び）はメインの窓が知っている。</summary>
        public event Action<int>? NeighborRequested;

        /// <summary>前後の動画がなかったことを、窓の題名でそっと知らせる。</summary>
        public void ShowNotice(string message)
        {
            Title = L.F("ENJOYPC MOVIES 再生 - {0}（{1}）", Path.GetFileName(_currentFilePath), message);
        }

        public string? CurrentFilePath => _currentFilePath;

        public PlayerWindow(AppSettings settings)
        {
            InitializeComponent();
            // IsMoveToPointEnabled の Slider は、トラックのクリックを自分で「処理済み」にする。
            // 処理済みでも受け取る形で付けないと、押した／離したが届かないことがある。
            SeekSlider.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(SeekSlider_MouseDown), true);
            SeekSlider.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(SeekSlider_MouseUp), true);
            DarkTitleBar.Attach(this);
            _settings = settings;
            RestorePlacement();

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _uiTimer.Tick += UiTimer_Tick;
            Loaded += PlayerWindow_Loaded;
            Activated += (_, _) => { RefreshBossButton(); ApplyOverlay(); };
            Deactivated += (_, _) => ApplyOverlay();
            IsVisibleChanged += (_, _) => ApplyOverlay();
            StateChanged += (_, _) => ApplyOverlay();
            RootGrid.SizeChanged += (_, _) => { if (_isFullscreen) UpdateOverlayLayout(); };
        }

        // ===== 使い回し：閉じたら捨てずに隠す。先に作っておく =====

        private bool _allowRealClose;   // true のときだけ本当に閉じる（メインの窓を閉じた・長く使わなかった）
        private bool _parkRequested;
        private bool _everShown;
        private bool _showReset;        // 今回出したときの「新しい窓と同じ状態」にもう戻したか
        private bool _starting;
        private bool _crashFallbackPending;
        private bool _maximizeOnShow;
        private System.Threading.Tasks.Task<bool>? _prepareTask;
        private IntPtr _engineWindow;

        /// <summary>閉じられて、隠して待っている（mpv は止めてある）。</summary>
        public bool IsParked { get; private set; }

        /// <summary>閉じられて隠した。メインの窓は、長く使わなければ本当に閉じる。</summary>
        public event Action? Parked;

        /// <summary>
        /// 隠したまま、窓と mpv を先に作っておく（窓は出さない・フォーカスも取らない）。
        /// mpv の準備は裏のスレッドでするので、メインの窓の操作は止めない。うまくいかなければ false。
        /// </summary>
        public System.Threading.Tasks.Task<bool> PrepareAsync()
        {
            if (_engine != null) return System.Threading.Tasks.Task.FromResult(true);
            return _prepareTask ??= PrepareCoreAsync();
        }

        private async System.Threading.Tasks.Task<bool> PrepareCoreAsync()
        {
            try
            {
                long t0 = Stopwatch.GetTimestamp();
                new WindowInteropHelper(this).EnsureHandle();   // 窓は出さずに、中の映像の窓まで作る（大きさは、出したときに合わせる）
                IntPtr panel = MpvRenderPanel.Handle;
                AppLog.Write($"[player] 先に作る：映像の窓 {MpvRenderPanel.Width}×{MpvRenderPanel.Height}（画面のスレッドで {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F0}ms）");
                t0 = Stopwatch.GetTimestamp();
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                var engine = await System.Threading.Tasks.Task.Run(() => new MpvPlayerEngine(panel, baseDir));
                if (_allowRealClose || _engine != null) { engine.Dispose(); return _engine != null; }   // 作っている間に閉じられた
                _engine = engine;
                _engineWindow = panel;
                AttachEngine();
                AppLog.Write($"[player] 再生の準備を先にしておきました（mpv の準備 {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F0}ms・裏のスレッド）");
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Write($"[player] 再生の準備を先にできませんでした: {ex.Message}");
                return false;
            }
            finally { _prepareTask = null; }
        }

        /// <summary>再生のために窓を出す（隠していたなら、新しく開いた窓と同じ状態に戻してから出す）。</summary>
        public void ShowForPlayback()
        {
            if (IsVisible)
            {
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                return;
            }
            IsParked = false;
            _parkRequested = false;
            _showReset = false;
            if (_engine != null) ResetForShow();
            Show();
            _everShown = true;
            if (_maximizeOnShow) { _maximizeOnShow = false; WindowState = WindowState.Maximized; }
            else if (WindowState == WindowState.Minimized) WindowState = _settings.PlayerWindowMaximized ? WindowState.Maximized : WindowState.Normal;
            // 先に作った窓は、隠したまま Loaded が済んでいることがある。そのときはここで始める。
            if (_engine == null && IsLoaded) _ = StartWhenReadyAsync();
        }

        /// <summary>本当に閉じる（mpv も捨てる）。メインの窓を閉じたときと、長く使わなかったときに呼ぶ。</summary>
        public void CloseForReal()
        {
            _allowRealClose = true;
            Close();
        }

        private async void PlayerWindow_Loaded(object sender, RoutedEventArgs e)
        {
            PerfLog.Play("PlayerWindow Loaded");
            await StartWhenReadyAsync();
        }

        /// <summary>mpv ができるのを待って（なければ作って）、出したときの状態にし、待っていた動画を始める。</summary>
        private async System.Threading.Tasks.Task StartWhenReadyAsync()
        {
            if (_starting) return;
            _starting = true;
            try
            {
                if (_engine == null && _prepareTask != null)
                {
                    try { await _prepareTask; } catch { /* 下で作り直す */ }
                }
                if (_engine == null && !CreateEngine()) return;
                if (!IsVisible) return;   // 隠したまま Loaded が来た（先に作ったとき）。出したときに続きをする
                if (!_showReset) ResetForShow();
                if (_pending is { } p)
                {
                    _pending = null;
                    Play(p.Path, p.StartSec, p.CountAsNew);
                }
            }
            finally { _starting = false; }
        }

        private bool CreateEngine()
        {
            try
            {
                _engineWindow = MpvRenderPanel.Handle;
                _engine = new MpvPlayerEngine(_engineWindow, AppDomain.CurrentDomain.BaseDirectory);
                PerfLog.Play("new MpvPlayerEngine 戻り");
                AttachEngine();
                return true;
            }
            catch (Exception ex)
            {
                _engine = null;
                MessageBox.Show(this, L.F("再生の準備ができませんでした。\n{0}\n\nlibs フォルダーに libmpv-2.dll があるか確かめてください。", ex.Message),
                    "ENJOYPC MOVIES", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        /// <summary>mpv ができたら 1 回だけ：知らせを受け取り、使えない段を灰色にする。前回シェーダーの途中で止まったかもここで見る。</summary>
        private void AttachEngine()
        {
            if (_engine == null) return;
            _engine.ShaderProblem += text => Dispatcher.BeginInvoke(() => OnShaderProblem(text));
            _engine.VoFallback += _ => Dispatcher.BeginInvoke(OnVoFallback);
            _engine.FileFailed += (why, codec) => Dispatcher.BeginInvoke(() => ShowFailure(why, codec));
            _engine.StreamFailed += (video, codec) => Dispatcher.BeginInvoke(() => ShowPartialFailure(video, codec));
            UpdateUpscaleAvailability();
            _crashFallbackPending = UpscaleGuard.PreviousRunCrashed();
        }

        /// <summary>出すたびに、新しく開いた窓と同じ状態にする：音量は設定の値・音は出す・速さ 1.0・高画質化は設定の段。</summary>
        private void ResetForShow()
        {
            if (_engine == null) return;
            _showReset = true;
            // 先に作ったあとで映像の窓が作り直されていたら、mpv も作り直す（映らなくなるのを防ぐ）。
            if (MpvRenderPanel.Handle != _engineWindow)
            {
                AppLog.Write("[player] 映像の窓が変わっていたので、mpv を作り直します");
                _engine.Dispose();
                _engine = null;
                if (!CreateEngine()) return;
            }
            var engine = _engine!;
            HideFailure();
            HideRestartOffer();
            int volume = Math.Clamp(_settings.DefaultVolume, 0, 100);
            VolumeSlider.Value = volume;
            engine.SetVolume(volume);
            SetMuted(false);
            engine.SetPause(false);   // ボスが来たモードで止めたままにしない
            SpeedCombo.SelectedIndex = 1;
            engine.SetSpeed(1.0);

            var mode = _settings.StartUpscaleMode;
            string startNotice = "";
            if (_crashFallbackPending)
            {
                _crashFallbackPending = false;   // 前と同じく、この起動で最初に開いた窓だけ「標準」で始める
                if (MpvPlayerEngine.IsShaderMode(mode))
                {
                    mode = UpscaleMode.Sharpness;
                    startNotice = L.T("前回は高画質化の途中で止まったので「標準」で始めました。");
                    AppLog.Write("[upscale] 前回は途中で終わっていたので「標準」で始めました");
                }
            }
            PerfLog.Play("SetUpscaleMode 前");
            SetUpscaleMode(mode, startNotice);
            PerfLog.Play("SetUpscaleMode 戻り");

            _lastPausedShown = null;
            _barVisible = true;
            RefreshBossButton();
            _uiTimer.Start();
        }

        /// <summary>閉じる代わりに：位置を知らせたあと mpv を止め、窓の位置と大きさを覚え、全画面などを戻して隠す。</summary>
        private void Park()
        {
            if (_allowRealClose || IsParked) return;
            _parkRequested = false;
            _uiTimer.Stop();
            SaveLayout();
            Hide();
            SetCursorHidden(false);
            BarPopup.IsOpen = false;
            TitlePopup.IsOpen = false;
            if (_isFullscreen) SetFullscreen(false);   // 隠したまま戻す（次に開いたとき全画面を残さない）
            HideRestartOffer();
            HideFailure();
            _currentFilePath = null;
            _pending = null;
            _watchStartUtc = DateTime.MinValue;
            _dropSamples.Clear();
            Title = L.T("ENJOYPC MOVIES 再生");
            FullscreenTitleText.Text = "";
            CurrentTimeText.Text = "0:00";
            TotalTimeText.Text = "0:00";
            SeekSlider.Value = 0;
            IsParked = true;
            Parked?.Invoke();
        }

        // ===== 続きから再生したときの「最初から」 =====

        private const double RestartOfferSeconds = 6;
        private DispatcherTimer? _restartTimer;

        /// <summary>続きから始めたことを知らせ、数秒だけ「最初から」のボタンを出す。</summary>
        public void OfferRestartFromBeginning(double resumedAtSec)
        {
            RestartButton.ToolTip = L.F("前回の続き（{0}）から再生しています。押すと最初から再生します（Home）", FormatTime(resumedAtSec, resumedAtSec));
            RestartButton.Visibility = Visibility.Visible;
            if (_isFullscreen) ShowBar();
            _restartTimer ??= CreateRestartTimer();
            _restartTimer.Stop();
            _restartTimer.Start();
        }

        private DispatcherTimer CreateRestartTimer()
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(RestartOfferSeconds) };
            t.Tick += (_, _) => HideRestartOffer();
            return t;
        }

        private void HideRestartOffer()
        {
            _restartTimer?.Stop();
            if (RestartButton.Visibility != Visibility.Collapsed) RestartButton.Visibility = Visibility.Collapsed;
        }

        private void Restart_Click(object sender, RoutedEventArgs e)
        {
            _engine?.SeekAbsolute(0);
            HideRestartOffer();
            // 押したボタンが消えると、キーの行き先がなくなり、Space などが効かなくなる。窓に戻す（枠は出ない）。
            Dispatcher.BeginInvoke(() => Focus(), DispatcherPriority.Input);
        }

        /// <summary>動画を再生する。窓がまだ表示前なら、表示されたときに再生する。</summary>
        public void Play(string filePath, double startSec, bool countAsNewPlayback = true)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            if (_engine == null || !_showReset)
            {
                _pending = (filePath, startSec, countAsNewPlayback);
                return;
            }

            if (!File.Exists(filePath))
            {
                MessageBox.Show(this, L.F("動画のファイルが見つかりません。\n{0}\n\n設定の「点検と整理」のリンク修復を試してください。", filePath),
                    "ENJOYPC MOVIES", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 前の動画の位置を先に知らせてから入れ替える。
            ReportCurrentPosition();
            HideFailure();
            HideRestartOffer();
            _currentFilePath = filePath;
            Title = L.F("ENJOYPC MOVIES 再生 - {0}", Path.GetFileName(filePath));
            FullscreenTitleText.Text = Path.GetFileName(filePath);
            PerfLog.Play("LoadFile 前");
            _engine.LoadFile(filePath, Math.Max(0, startSec));
            PerfLog.Play("LoadFile 戻り");
            StartDropWatch();
            _lastProgressReportUtc = DateTime.UtcNow;
            if (countAsNewPlayback)
                PlaybackStarted?.Invoke(filePath, Math.Max(0, startSec));
        }

        private void UiTimer_Tick(object? sender, EventArgs e)
        {
            if (_engine == null) return;
            UpdatePlayIcon();
            if (_isFullscreen) WatchMouseIdle();
            if (++_statusTick % 4 == 0)
            {
                RefreshUpscaleStatus();
                SampleDrops();
                if (_testHooks) TestHookTick();
            }
            if (_isDraggingSeek || DateTime.UtcNow < _seekHoldUntil) return;

            double duration = _engine.GetDuration();
            double pos = _engine.GetTimePos();
            if (duration <= 0) return;

            SeekSlider.Maximum = duration;
            SeekSlider.Value = Math.Clamp(pos, 0, duration);
            CurrentTimeText.Text = FormatTime(pos, duration);
            TotalTimeText.Text = FormatTime(duration, duration);
            if (_currentFilePath != null && DateTime.UtcNow - _lastProgressReportUtc >= TimeSpan.FromSeconds(5))
            {
                _lastProgressReportUtc = DateTime.UtcNow;
                PlaybackPosition?.Invoke(_currentFilePath, pos, duration);
            }
        }

        private void ReportCurrentPosition()
        {
            if (_engine == null || _currentFilePath == null) return;
            // 長さがまだ分からない（読み込み中）ときは、位置も正しくない（0 で返る）。
            // すばやく「次の動画」を続けて押したとき、まだ読み込み中の動画に 0 を書いて、
            // その動画の続きの位置を消してしまうので、知らせない。
            double duration = _engine.GetDuration();
            if (duration <= 0) return;
            PlaybackPosition?.Invoke(_currentFilePath, _engine.GetTimePos(), duration);
        }

        private static string FormatTime(double seconds, double duration)
        {
            if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
            return TimeSpan.FromSeconds(seconds).ToString(duration >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
        }

        private void PlayPause_Click(object sender, RoutedEventArgs e) => _engine?.TogglePause();
        private void PreviousVideo_Click(object sender, RoutedEventArgs e) => NeighborRequested?.Invoke(-1);
        private void NextVideo_Click(object sender, RoutedEventArgs e) => NeighborRequested?.Invoke(1);
        private void SkipBack_Click(object sender, RoutedEventArgs e) => _engine?.SeekRelative(-5);
        private void SkipForward_Click(object sender, RoutedEventArgs e) => _engine?.SeekRelative(5);

        private static readonly UpscaleMode[] ModeByIndex =
            { UpscaleMode.Off, UpscaleMode.Sharpness, UpscaleMode.RealLife4K, UpscaleMode.Anime4K };

        private void UpscaleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_engine == null || _suppressUpscaleEvent) return;
            int i = UpscaleCombo.SelectedIndex;
            var chosen = i >= 0 && i < ModeByIndex.Length ? ModeByIndex[i] : UpscaleMode.Off;
            _settings.LastUpscaleMode = chosen;   // ユーザーが自分で選んだものだけ覚える
            SetUpscaleMode(chosen, "");
        }

        /// <summary>段を選び、うまくいかなければ「標準」にして理由を出す。</summary>
        private void SetUpscaleMode(UpscaleMode mode, string notice)
        {
            if (_engine == null) return;
            var r = _engine.ApplyUpscaleMode(mode);
            _mode = r.Applied;
            _modeNotice = notice;
            if (!r.Success)
                _modeNotice = L.F("「{0}」は使えませんでした（{1}）。「標準」にしました。", ModeName(mode), r.Reason);
            SelectComboSilently(_mode);
            StartDropWatch();
            RefreshUpscaleStatus();
        }

        private void SelectComboSilently(UpscaleMode mode)
        {
            _suppressUpscaleEvent = true;
            try { UpscaleCombo.SelectedIndex = Array.IndexOf(ModeByIndex, mode); }
            finally { _suppressUpscaleEvent = false; }
        }

        private static string ModeName(UpscaleMode m) => m switch
        {
            UpscaleMode.Off => L.T("オフ"),
            UpscaleMode.Sharpness => L.T("標準"),
            UpscaleMode.RealLife4K => L.T("実写をくっきり"),
            UpscaleMode.Anime4K => L.T("アニメをくっきり"),
            _ => ""
        };

        /// <summary>使えない段は灰色にして、理由を出す。</summary>
        private void UpdateUpscaleAvailability()
        {
            if (_engine == null) return;
            for (int i = 0; i < ModeByIndex.Length; i++)
            {
                if (UpscaleCombo.Items[i] is not ComboBoxItem item) continue;
                string? reason = _engine.UnavailableReason(ModeByIndex[i]);
                item.IsEnabled = reason == null;
                item.ToolTip = reason;
            }
        }

        /// <summary>状態の文字：段の名前、実際に拡大しているか、注意。</summary>
        private void RefreshUpscaleStatus()
        {
            if (_engine == null) return;
            string text = L.F("高画質化: {0}", ModeName(_mode));
            if (_mode != UpscaleMode.Off)
            {
                var info = _engine.GetScaleInfo();
                if (info is { } si)
                {
                    bool up = si.ShownW > si.VideoW * 1.01 || si.ShownH > si.VideoH * 1.01;
                    bool shaderMode = MpvPlayerEngine.IsShaderMode(_mode);
                    // 拡大しないときは、シェーダーの段を止める（重いだけで効かないため）。拡大するようになったら戻す。
                    if (shaderMode) _engine.SetShadersSuspended(!up);
                    if (!up)
                    {
                        text += shaderMode
                            ? L.T("（いまは効いていません：映す大きさが動画より大きくないため、シェーダーは止めています）")
                            : L.T("（いまは効いていません：映す大きさが動画より大きくないため）");
                    }
                    else if (!shaderMode)
                    {
                        text += L.F("（効いています：{0}×{1} → {2}×{3}）", si.VideoW, si.VideoH, si.ShownW, si.ShownH);
                    }
                    else
                    {
                        // 描画の段の一覧にシェーダーの名前があるかで、本当に動いているかを確かめる。
                        bool? running = _engine.ShadersRunning(_mode);
                        if (running == true)
                            text += L.F("（効いています：{0}×{1} → {2}×{3}）", si.VideoW, si.VideoH, si.ShownW, si.ShownH);
                        else if (running == false && (DateTime.UtcNow - _engine.ShaderChangedUtc).TotalSeconds > 8 && !_engine.IsPaused)
                        {
                            OnShaderProblem("シェーダーが描画の段に出ていません");
                            return;
                        }
                        else
                            text += L.T("（準備しています）");
                    }
                }
            }
            if (_modeNotice.Length > 0) text += "　" + _modeNotice;
            UpscaleStatusLabel.Text = text;
        }

        private async void TestHookTick()
        {
            if (_engine == null) return;
            if (++_testTicks % 5 == 0 && !_engine.IsPaused)
            {
                var i = _engine.GetScaleInfo();
                var sb = new System.Text.StringBuilder();
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(_engine.GetPropertyText("vo-passes") ?? "{}");
                    if (doc.RootElement.TryGetProperty("fresh", out var fresh))
                    {
                        double total = 0;
                        foreach (var pass in fresh.EnumerateArray())
                        {
                            double avg = pass.GetProperty("avg").GetDouble() / 1000.0;   // ナノ秒 → マイクロ秒
                            total += avg;
                            sb.Append($"{pass.GetProperty("desc").GetString()}={avg:F0}us ");
                        }
                        sb.Insert(0, $"total_avg={total / 1000.0:F2}ms ");
                    }
                }
                catch { }
                AppLog.Write($"[stats] file={Path.GetFileName(_currentFilePath)} mode={_mode} vo={_engine.VoName} video={i?.VideoW}x{i?.VideoH} shown={i?.ShownW}x{i?.ShownH} " +
                    $"drop={_engine.GetInt("frame-drop-count")} delayed={_engine.GetInt("vo-delayed-frame-count")} hwdec={_engine.GetPropertyText("hwdec-current")} passes: {sb}");
            }
            string req = Path.Combine(AppPaths.DataDir, "cmd.request");
            if (!_shotBusy && File.Exists(req))
            {
                _shotBusy = true;
                try
                {
                    string[] lines;
                    try { lines = File.ReadAllLines(req); File.Delete(req); }
                    catch (IOException) { return; }   // 書いている途中。次の回に読む。
                    foreach (string line in lines)
                    {
                        int sp = line.IndexOf(' ');
                        string cmd = sp < 0 ? line.Trim() : line[..sp];
                        string arg = sp < 0 ? "" : line[(sp + 1)..].Trim();
                        if (cmd == "mode" && Enum.TryParse<UpscaleMode>(arg, out var m)) SetUpscaleMode(m, "");
                        else if (cmd == "play") Play(arg, 0, false);
                        else if (cmd == "shot")
                        {
                            _engine.SeekAbsolute(5.0);
                            _engine.SetPause(true);
                            await System.Threading.Tasks.Task.Delay(2500);
                            int r = _engine.SaveScreenshot(arg);
                            AppLog.Write($"[stats] screenshot mode={_mode} result={r} -> {Path.GetFileName(arg)}");
                            _engine.SetPause(false);
                        }
                        else if (cmd == "status") AppLog.Write($"[stats] status label: {UpscaleStatusLabel.Text} | scale={_engine.GetPropertyText("scale")} cscale={_engine.GetPropertyText("cscale")} deband={_engine.GetPropertyText("deband")} glsl-shaders={_engine.GetPropertyText("glsl-shaders")} opts={_engine.GetPropertyText("glsl-shader-opts")} vo={_engine.VoName}");
                    }
                }
                finally { _shotBusy = false; }
            }
        }

        private void OnShaderProblem(string text)
        {
            if (_engine == null || !MpvPlayerEngine.IsShaderMode(_mode)) return;
            var failed = _mode;
            AppLog.Write($"[upscale] シェーダーの失敗らしいログで {failed} をやめます: {text}");
            SetUpscaleMode(UpscaleMode.Sharpness, L.F("「{0}」はこの PC では使えませんでした。「標準」にしました。", ModeName(failed)));
        }

        // ===== 再生できなかったときの知らせ =====

        private bool _failShown;

        /// <summary>ファイルを開けなかった。映像の窓を隠して、知らせの面を出す。</summary>
        private void ShowFailure(string why, string? codec)
        {
            if (_currentFilePath == null) return;
            _failShown = true;
            _partialNoticeTimer?.Stop();
            PartialNotice.Visibility = Visibility.Collapsed;
            FailTitle.Text = L.T("この動画は再生できませんでした");
            FailFile.Text = Path.GetFileName(_currentFilePath);
            FailDetail.Inlines.Clear();
            FailDetail.Inlines.Add(new System.Windows.Documents.Run((codec != null ? L.F("形式：{0}　", codec) : "") + L.F("理由：{0}", JapaneseReason(why))));
            FailDetail.Inlines.Add(new System.Windows.Documents.Run(L.F("　（{0}）", why)) { FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)) });
            CurrentTimeText.Text = "0:00";
            TotalTimeText.Text = "--:--";
            SeekSlider.Value = 0;
            VideoHost.Visibility = Visibility.Collapsed;
            FailPanel.Visibility = Visibility.Visible;
            _barVisible = true;
            SetCursorHidden(false);
            ApplyOverlay();
        }

        /// <summary>mpv の英語の理由を、やさしい日本語にする（よくあるものだけ。知らないものは一般的な言い方）。</summary>
        private static string JapaneseReason(string why)
        {
            string w = why.Trim().ToLowerInvariant();
            if (w.Contains("unrecognized file format")) return L.T("ファイルの形式を読み取れませんでした");
            if (w.Contains("loading failed")) return L.T("ファイルの読み込みに失敗しました");
            if (w.Contains("no audio or video data played")) return L.T("映像も音声も再生できませんでした");
            if (w.Contains("nothing to play")) return L.T("再生できるものが見つかりませんでした");
            if (w.Contains("unsupported format") || w.Contains("not supported")) return L.T("対応していない形式です");
            if (w.Contains("permission") || w.Contains("access")) return L.T("ファイルを開く許可がありません");
            if (w.Contains("no such file") || w.Contains("not found")) return L.T("ファイルが見つかりません");
            return L.T("再生を始められませんでした");
        }

        /// <summary>映像だけ、または音声だけが出ない。続きは再生しているので、帯の中に一言出す。</summary>
        private void ShowPartialFailure(bool video, string? codec)
        {
            if (_failShown) return;
            string what = video ? L.T("映像") : L.T("音声");
            PartialNoticeText.Text = L.F("この動画の{0}は再生できません", what) + (codec != null ? L.F("（形式：{0}）", codec) : "") + L.T("。ファイルが壊れている・コピーの保護（DRM）・対応していない形式のどれかかもしれません。");
            PartialNotice.Visibility = Visibility.Visible;
            _barVisible = true;
            if (_isFullscreen) UpdateOverlayLayout();
            // 再生は続いているので、読める時間だけ出して消す（ずっと帯が太いままにしない）
            _partialNoticeTimer ??= CreatePartialNoticeTimer();
            _partialNoticeTimer.Stop();
            _partialNoticeTimer.Start();
        }

        private const double PartialNoticeSeconds = 10;
        private DispatcherTimer? _partialNoticeTimer;

        private DispatcherTimer CreatePartialNoticeTimer()
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(PartialNoticeSeconds) };
            t.Tick += (_, _) => HidePartialNotice();
            return t;
        }

        private void HidePartialNotice()
        {
            _partialNoticeTimer?.Stop();
            if (PartialNotice.Visibility == Visibility.Collapsed) return;
            PartialNotice.Visibility = Visibility.Collapsed;
            if (_isFullscreen) UpdateOverlayLayout();
        }

        private void HideFailure()
        {
            _failShown = false;
            _partialNoticeTimer?.Stop();
            PartialNotice.Visibility = Visibility.Collapsed;
            FailPanel.Visibility = Visibility.Collapsed;
            VideoHost.Visibility = Visibility.Visible;
        }

        private void FailReveal_Click(object sender, RoutedEventArgs e)
        {
            if (_currentFilePath == null) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_currentFilePath}\"") { UseShellExecute = true }); }
            catch (Exception ex) { AppLog.Write($"[player] 場所を開けませんでした: {ex.Message}"); }
        }

        private void FailOpenOther_Click(object sender, RoutedEventArgs e)
        {
            if (_currentFilePath == null) return;
            try { Process.Start(new ProcessStartInfo(_currentFilePath) { UseShellExecute = true }); }
            catch (Exception ex) { AppLog.Write($"[player] ほかのアプリで開けませんでした: {ex.Message}"); }
        }

        private void FailClose_Click(object sender, RoutedEventArgs e) => Close();

        private void OnVoFallback()
        {
            if (_engine == null || _currentFilePath == null) return;
            _modeNotice = L.T("描画のしかたを切り替えました。");
            double pos = _engine.GetTimePos();
            _engine.LoadFile(_currentFilePath, pos);
            SetUpscaleMode(_mode, _modeNotice);
        }

        // ---- コマ落ちの見張り：段を変えたあと・動画を開いたあとの 20 秒、重ければ 1 段下げる（段を変えた直後は、シェーダーを組み立てる間コマが落ちるので 8 秒は見ない） ----

        private void StartDropWatch()
        {
            _dropSamples.Clear();
            _lastSampleUtc = DateTime.MinValue;
            _watchStartUtc = _mode == UpscaleMode.Off ? DateTime.MinValue : DateTime.UtcNow;
        }

        private void SampleDrops()
        {
            if (_engine == null || _watchStartUtc == DateTime.MinValue) return;
            var now = DateTime.UtcNow;
            double elapsed = (now - _watchStartUtc).TotalSeconds;
            if (elapsed >= DropWatchSeconds)
            {
                _watchStartUtc = DateTime.MinValue;
                UpscaleGuard.End();   // なめらかに回ったので「試し中」の印を消す
                return;
            }
            if (elapsed < DropGraceSeconds || _engine.IsPaused) return;
            if ((now - _lastSampleUtc).TotalSeconds < 0.9) return;
            _lastSampleUtc = now;

            long drops = (_engine.GetInt("frame-drop-count") ?? 0) + (_engine.GetInt("vo-delayed-frame-count") ?? 0);
            _dropSamples.Enqueue((now, drops));
            while (_dropSamples.Count > 0 && (now - _dropSamples.Peek().At).TotalSeconds > DropWindowSeconds)
                _dropSamples.Dequeue();
            if (_dropSamples.Count < 2) return;
            long inWindow = drops - _dropSamples.Peek().Drops;
            if (inWindow < DropThreshold) return;

            var heavy = _mode;
            var lower = heavy == UpscaleMode.Sharpness ? UpscaleMode.Off : UpscaleMode.Sharpness;
            AppLog.Write($"[upscale] 重いので {heavy} → {lower}（{DropWindowSeconds} 秒でコマ落ち {inWindow}）");
            SetUpscaleMode(lower, L.F("重いので「{0}」に戻しました。", ModeName(lower)));
        }

        private void SpeedCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_engine == null) return;
            if (SpeedCombo.SelectedIndex >= 0 && SpeedCombo.SelectedIndex < Speeds.Length)
                _engine.SetSpeed(Speeds[SpeedCombo.SelectedIndex]);
        }

        private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _engine?.SetVolume((int)e.NewValue);
            if (VolumeText != null) VolumeText.Text = $"{(int)Math.Round(e.NewValue)}%";
            if (_muted) SetMuted(false);   // 音量を動かしたら、音を戻す
        }

        /// <summary>帯のボタンを押したあと、フォーカスの枠を残さない（キーで選んだときだけ枠が出る）。</summary>
        // 押したボタンにキーが残ると Space で押し直してしまうので、窓に戻す。
        // （Keyboard.ClearFocus() だと、キーの行き先がなくなり、矢印・Esc・Space が効かなくなる。枠は出ない。）
        private void BarButton_AnyClick(object sender, RoutedEventArgs e)
            => Dispatcher.BeginInvoke(() => Focus(), DispatcherPriority.Input);

        private void Mute_Click(object sender, RoutedEventArgs e) => SetMuted(!_muted);

        /// <summary>音を消す／戻す。スピーカーの記号と吹き出しも変える。</summary>
        private void SetMuted(bool muted)
        {
            _muted = muted;
            _engine?.SetMuted(muted);
            MutePath.Data = (Geometry)FindResource(muted ? "IconMuted" : "IconSpeaker");
            MuteButton.ToolTip = muted ? L.T("音を戻す（M）") : L.T("音を消す（M）");
        }

        private void ChangeVolume(int delta)
        {
            VolumeSlider.Value = Math.Clamp(Math.Round(VolumeSlider.Value) + delta, 0, 100);
        }

        /// <summary>止まっているときは「再生」、再生中は「一時停止」の記号にする。</summary>
        private void UpdatePlayIcon()
        {
            if (_engine == null) return;
            bool paused = _failShown || _engine.IsPaused;   // 再生できなかったときも「止まっている」印にする
            if (_lastPausedShown == paused) return;
            _lastPausedShown = paused;
            PlayPausePath.Data = (Geometry)FindResource(paused ? "IconPlay" : "IconPause");
            // 再生の三角は重さの中心が底辺から幅の 1/3 にあるため、幅の約 1/6（15 の幅で 2.5）だけ右へずらして丸のまん中に見せる
            PlayShift.X = paused ? 2.5 : 0;
            PlayPauseButton.ToolTip = paused ? L.T("再生（Space）") : L.T("一時停止（Space）");
        }

        private void Combo_DropDownClosed(object? sender, EventArgs e) => Keyboard.ClearFocus();

        private void SeekSlider_MouseDown(object sender, MouseButtonEventArgs e) => _isDraggingSeek = true;

        private void SeekSlider_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDraggingSeek) return;
            _isDraggingSeek = false;
            _seekHoldUntil = DateTime.UtcNow.AddMilliseconds(700);   // mpv が移動し終えるまで、位置の表示を戻さない
            _engine?.SeekAbsolute(SeekSlider.Value);
        }

        private void MpvRenderPanel_DoubleClick(object? sender, EventArgs e) => SetFullscreen(!_isFullscreen);

        private void Fullscreen_Click(object sender, RoutedEventArgs e) => SetFullscreen(!_isFullscreen);

        private void Boss_Click(object sender, RoutedEventArgs e) => BossHideRequested?.Invoke();

        private void RefreshBossButton()
            => BossButton.Visibility = _settings.BossModeEnabled ? Visibility.Visible : Visibility.Collapsed;

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // 選ぶ欄をひらいているあいだは、キーは選ぶ欄に任せる。
            if (UpscaleCombo.IsDropDownOpen || SpeedCombo.IsDropDownOpen) return;

            // ボスが来たモードの「選んだキー×2」は、Win32 のメッセージの段で見ている（BossModeService）。
            if (_isFullscreen) ShowBar();   // キーを押したら帯を出す

            switch (e.Key)
            {
                case Key.Space:
                    _engine?.TogglePause();
                    e.Handled = true;
                    break;
                case Key.F:
                    SetFullscreen(!_isFullscreen);
                    e.Handled = true;
                    break;
                case Key.M:
                    SetMuted(!_muted);
                    e.Handled = true;
                    break;
                case Key.Up:
                    ChangeVolume(5);
                    e.Handled = true;
                    break;
                case Key.Down:
                    ChangeVolume(-5);
                    e.Handled = true;
                    break;
                case Key.Left:
                    _engine?.SeekRelative(-5);
                    e.Handled = true;
                    break;
                case Key.Right:
                    _engine?.SeekRelative(5);
                    e.Handled = true;
                    break;
                case Key.Home:
                    _engine?.SeekAbsolute(0);
                    HideRestartOffer();
                    e.Handled = true;
                    break;
                case Key.PageUp:
                    NeighborRequested?.Invoke(-1);
                    e.Handled = true;
                    break;
                case Key.PageDown:
                    NeighborRequested?.Invoke(1);
                    e.Handled = true;
                    break;
                case Key.Escape:
                    // 全画面のときは「全画面をやめる」。そうでなければ窓を閉じる。
                    if (_isFullscreen) { SetFullscreen(false); e.Handled = true; }
                    else Close();
                    break;
            }
        }

        // ===== 全画面 =====

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_FRAMECHANGED = 0x0020, SWP_SHOWWINDOW = 0x0040;

        /// <summary>タイトルバーもタスクバーも隠れる本当の全画面にする／戻す。位置と大きさの記憶は、戻したときの値のまま。</summary>
        private void SetFullscreen(bool on)
        {
            if (on == _isFullscreen) return;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            if (on)
            {
                _wasMaximized = WindowState == WindowState.Maximized;
                _normalBounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
                var area = System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;   // 画面ぜんぶ（タスクバーも含む。画素）
                _isFullscreen = true;
                WindowState = WindowState.Normal;
                ResizeMode = ResizeMode.NoResize;
                WindowStyle = WindowStyle.None;
                Topmost = true;
                SetWindowPos(hwnd, HWND_TOPMOST, area.Left, area.Top, area.Width, area.Height, SWP_FRAMECHANGED | SWP_SHOWWINDOW);

                BarRow.Height = new GridLength(0);
                BarSlot.Child = null;
                // 全画面の帯は、下のまん中に浮かぶ板（角丸 12・#121720 を少し透かす・細い線 #374151）
                BarBorder.Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x12, 0x17, 0x20));
                BarBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0x37, 0x41, 0x51));
                BarBorder.BorderThickness = new Thickness(1);
                BarBorder.CornerRadius = new CornerRadius(12);
                BarBorder.Padding = new Thickness(18, 6, 18, 6);
                BarPopup.Child = BarBorder;

                _barVisible = true;
                _lastMouseMoveUtc = DateTime.UtcNow;
                _lastMousePos = System.Windows.Forms.Control.MousePosition;
                FullscreenPath.Data = (Geometry)FindResource("IconExitFullscreen");
                FullscreenButton.ToolTip = L.T("全画面をやめる（F / Esc）");
                _engine?.SetCursorAutohide((int)(BarIdleSeconds * 1000));
                UpdateOverlayLayout();
                ApplyOverlay();
            }
            else
            {
                _isFullscreen = false;
                SetCursorHidden(false);
                BarPopup.IsOpen = false;
                TitlePopup.IsOpen = false;
                BarPopup.Child = null;
                BarBorder.Width = double.NaN;
                _plateW = -1; _plateX = double.NaN; _plateY = double.NaN;   // 次に全画面に入ったとき、板の位置をもう一度決める
                BarBorder.Background = new SolidColorBrush(Color.FromRgb(0x13, 0x16, 0x1C));
                BarBorder.BorderThickness = new Thickness(0);
                BarBorder.CornerRadius = new CornerRadius(0);
                BarBorder.Padding = new Thickness(14, 2, 14, 2);
                BarSlot.Child = BarBorder;
                BarRow.Height = GridLength.Auto;

                Topmost = false;
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.CanResize;
                Left = _normalBounds.Left;
                Top = _normalBounds.Top;
                Width = _normalBounds.Width;
                Height = _normalBounds.Height;
                // 隠したまま戻すとき（閉じて隠す）は、最大化は出すときにする（隠した窓の状態を変えて、出してしまわないように）
                if (_wasMaximized) { if (IsVisible) WindowState = WindowState.Maximized; else _maximizeOnShow = true; }

                FullscreenPath.Data = (Geometry)FindResource("IconFullscreen");
                FullscreenButton.ToolTip = L.T("全画面（F）");
                _engine?.SetCursorAutohide(0);
            }
        }

        /// <summary>帯と動画の名前を出す／隠す。映像の窓の上に重ねるため、全画面のあいだは Popup に出している。</summary>
        private void ApplyOverlay()
        {
            bool alive = _isFullscreen && IsVisible && IsActive && WindowState != WindowState.Minimized;
            bool show = alive && _barVisible;
            if (show) UpdateOverlayLayout();
            if (BarPopup.IsOpen != show) BarPopup.IsOpen = show;
            if (TitlePopup.IsOpen != show) TitlePopup.IsOpen = show;
            // 全画面で帯が隠れているあいだだけ、マウスの矢印も隠す（それ以外は必ず出す）。
            SetCursorHidden(alive && !_barVisible && !_failShown);
        }

        private bool _cursorHidden;

        /// <summary>マウスの矢印を隠す／出す（数えながら呼ばれるので、隠したときと出したときを必ず 1 回ずつにそろえる）。</summary>
        private void SetCursorHidden(bool hide)
        {
            if (hide == _cursorHidden) return;
            _cursorHidden = hide;
            if (hide) System.Windows.Forms.Cursor.Hide(); else System.Windows.Forms.Cursor.Show();
        }

        private double _plateW = -1, _plateX = double.NaN, _plateY = double.NaN;

        /// <summary>全画面の板の大きさと位置。置き直すのは、前と 0.5 より大きく違うときだけ（マウスを動かすたびに板が動かないように）。
        /// ボタンの並びのはばは、文字が変わっても動かない（高画質・速度・音量の数字は決まったはばを持つ）。</summary>
        private void UpdateOverlayLayout()
        {
            double w = RootGrid.ActualWidth, h = RootGrid.ActualHeight;
            if (w <= 0 || h <= 0) return;
            // 板のはばは、ボタンの並びに合わせる（両はしに余白。画面より広いときは画面に合わせる）
            BtnRowPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double plateW = Math.Round(Math.Min(BtnRowPanel.DesiredSize.Width + 36 + 2, Math.Max(200, w - 32)));
            if (Math.Abs(plateW - _plateW) > 0.5)
            {
                _plateW = plateW;
                BarBorder.Width = plateW;
            }
            BarBorder.Measure(new Size(plateW, double.PositiveInfinity));
            double x = Math.Round((w - plateW) / 2);
            double y = Math.Round(h - BarBorder.DesiredSize.Height - 28);
            if (double.IsNaN(_plateX) || Math.Abs(x - _plateX) > 0.5) { _plateX = x; BarPopup.HorizontalOffset = x; }
            if (double.IsNaN(_plateY) || Math.Abs(y - _plateY) > 0.5) { _plateY = y; BarPopup.VerticalOffset = y; }
        }

        private void ShowBar()
        {
            _lastMouseMoveUtc = DateTime.UtcNow;
            if (_barVisible) return;
            _barVisible = true;
            ApplyOverlay();
        }

        /// <summary>全画面のとき、マウスを 2.5 秒動かさなければ帯を隠す。動かすと出す。帯の上にあるあいだは隠さない。</summary>
        private void WatchMouseIdle()
        {
            var pos = System.Windows.Forms.Control.MousePosition;
            if (pos != _lastMousePos)
            {
                _lastMousePos = pos;
                ShowBar();
                return;
            }
            if (!_barVisible || _failShown) return;
            if (BarBorder.IsMouseOver || UpscaleCombo.IsDropDownOpen || SpeedCombo.IsDropDownOpen || _isDraggingSeek)
            {
                _lastMouseMoveUtc = DateTime.UtcNow;
                return;
            }
            if ((DateTime.UtcNow - _lastMouseMoveUtc).TotalSeconds >= BarIdleSeconds)
            {
                _barVisible = false;
                ApplyOverlay();
            }
        }

        // ===== ボスが来たモード（隠す本体はメインの窓。ここは、止める・音を消す・戻すだけ） =====

        /// <summary>隠す前：動画を止め、音を消し、重ねの窓を閉じる。</summary>
        public void PrepareForBoss()
        {
            _engine?.SetPause(true);
            _engine?.SetMuted(true);
            SetCursorHidden(false);
            BarPopup.IsOpen = false;
            TitlePopup.IsOpen = false;
        }

        /// <summary>戻したあと：音量を元に戻す。動画は止めたまま（自分で Space を押して続きを見る）。</summary>
        public void EndBoss()
        {
            _engine?.SetMuted(_muted);
            _lastMouseMoveUtc = DateTime.UtcNow;
            ApplyOverlay();
        }

        private void RestorePlacement()
        {
            if (WindowPlacement.IsValidSize(_settings.FloatingPlayerWidth, 640) &&
                WindowPlacement.IsValidSize(_settings.FloatingPlayerHeight, 400))
            {
                Width = _settings.FloatingPlayerWidth;
                Height = _settings.FloatingPlayerHeight;
            }
            if (WindowPlacement.IsOnScreen(_settings.PlayerWindowLeft, _settings.PlayerWindowTop, Width, Height))
            {
                Left = _settings.PlayerWindowLeft;
                Top = _settings.PlayerWindowTop;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            if (_settings.PlayerWindowMaximized) WindowState = WindowState.Maximized;
        }

        // 位置は、窓がまだ壊れていない「閉じる前」に知らせる。閉じたあと（Closed）では、
        // mpv の映像の窓がもうなく、位置が 0 で返って、続きの位置が 0 に上書きされていた。
        // 閉じる（×・Esc・Alt+F4・「閉じる」）は、本当には閉じずに隠す。mpv は止めて、次の再生で使い回す。
        private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (IsParked) { if (!_allowRealClose) e.Cancel = true; return; }   // 隠したあと：位置はもう知らせた
            if (!_parkRequested) ReportCurrentPosition();
            if (_allowRealClose || _engine == null) return;   // 本当に閉じる（mpv が無いときも、前と同じく閉じる）
            e.Cancel = true;
            if (_parkRequested) return;
            _parkRequested = true;
            _engine.Stop();   // 音と絵をすぐ止める
            // 閉じている途中（Closing の中）では隠せないので、すぐあとで隠す。
            Dispatcher.BeginInvoke(Park);
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
            _uiTimer.Stop();
            _restartTimer?.Stop();
            SetCursorHidden(false);
            BarPopup.IsOpen = false;
            TitlePopup.IsOpen = false;
            _engine?.Dispose();
            _engine = null;
            if (_everShown && !IsParked) SaveLayout();   // 隠していたときは、隠すときに覚えてある
        }

        private void SaveLayout()
        {
            // 最大化していたときは、元に戻したときの位置と大きさを覚える。
            // 全画面のまま閉じたときは、全画面に入る前の位置と大きさ・最大化の状態を覚える（全画面の大きさで上書きしない）。
            var bounds = _isFullscreen ? _normalBounds : WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            _settings.PlayerWindowMaximized = _isFullscreen ? _wasMaximized : WindowState == WindowState.Maximized;
            if (WindowPlacement.IsValidSize(bounds.Width, 640) && WindowPlacement.IsValidSize(bounds.Height, 400))
            {
                _settings.FloatingPlayerWidth = bounds.Width;
                _settings.FloatingPlayerHeight = bounds.Height;
            }
            if (WindowPlacement.IsOnScreen(bounds.Left, bounds.Top, bounds.Width, bounds.Height))
            {
                _settings.PlayerWindowLeft = bounds.Left;
                _settings.PlayerWindowTop = bounds.Top;
            }
            LayoutSaved?.Invoke();
        }
    }

    /// <summary>窓の位置・大きさが使える値か（画面の外に出ないか）を確かめる。</summary>
    public static class WindowPlacement
    {
        public static bool IsValidSize(double value, double minimum)
            => double.IsFinite(value) && value >= minimum && value <= 16384;

        /// <summary>窓の上の帯の一部（左上から 100×40）が、どれかの画面の中に入っていれば使える。</summary>
        public static bool IsOnScreen(double left, double top, double width, double height)
        {
            if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(width) || !double.IsFinite(height)) return false;
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var titleBar = new Rect(left, top, Math.Min(100, Math.Max(1, width)), 40);
            return screen.Contains(titleBar.TopLeft) && screen.Contains(titleBar.BottomRight);
        }
    }
}
