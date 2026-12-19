// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EnjoypcMovies.Controls;
using EnjoypcMovies.Models;
using EnjoypcMovies.Services;
using EnjoypcMovies.ViewModels;
using EnjoypcMovies.Views;

namespace EnjoypcMovies
{
    public partial class MainWindow : Window
    {
        private MainViewModel ViewModel => (MainViewModel)DataContext;

        /// <summary>再生の窓は1つだけ。閉じられたら null に戻し、次の再生で作り直す。</summary>
        private PlayerWindow? _player;

        // ボスが来たモード：隠しているあいだだけキーの見張りをつける。
        private BossModeService? _boss;
        private bool _bossHiding;
        private readonly System.Collections.Generic.List<Window> _bossHidden = new();

        public MainWindow()
        {
            InitializeComponent();
            DarkTitleBar.Attach(this);
            RestorePlacement();
            ContentRendered += (_, _) => PerfLog.Startup("メインの窓 ContentRendered（窓が出た）");
            BossModeService.Configure(ViewModel.Settings.Current.BossModeKey, ViewModel.Settings.Current.BossModeEnabled);
            BossModeService.KeyTwiceInApp += HideAllForBoss;   // アプリの窓を使っているときの「選んだキー×2」
            Loaded += async (_, _) =>
            {
                PerfLog.Startup("メインの窓 Loaded");
                if (!ViewModel.Settings.Current.FirstRunCompleted)
                {
                    var setup = new FirstRunWindow(ViewModel.Settings.Current.ThumbnailCount) { Owner = this };
                    setup.ShowDialog();
                    ViewModel.Settings.Current.ThumbnailCount = setup.SelectedFrameCount;
                    if (setup.BossModeEnabled) ViewModel.Settings.Current.BossModeEnabled = true;
                    ViewModel.Settings.Current.BossModeKey = setup.BossModeKey;
                    BossModeService.Configure(setup.BossModeKey, setup.BossModeEnabled);
                    ViewModel.Settings.Current.FirstRunCompleted = true;
                    ViewModel.ApplyFrameCountChange(setup.SelectedFrameCount, restartBuilder: false); // 作り始めは InitializeAsync の中
                }
                try
                {
                    await ViewModel.InitializeAsync();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, L.F("ライブラリを開けませんでした。\n{0}", ex.Message), "ENJOYPC MOVIES", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                // 再生の窓の先の準備が済んで、手が空いてから、監視フォルダーを見に行く（起動の速さを落とさない）
                try { await PreparePlayerWhenIdle(); }
                catch (Exception ex) { AppLog.Write($"再生の窓を先に作れませんでした: {ex}"); }
                await StartCatchUpWhenIdleAsync();
            };
        }

        // ===== フォルダーを落として登録 =====
        // エクスプローラーからのファイル・フォルダー（FileDrop）だけをここで受ける。
        // 仕分けのタグのパレットなど、アプリの中のドラッグ（FileDrop ではない）は、今までどおり下の部品に任せる。
        // 窓の手前（Preview）で受けるので、検索欄などの上に落としても登録になる。

        private static string[]? DroppedPaths(DragEventArgs e) =>
            e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            var paths = DroppedPaths(e);
            if (paths == null) return;
            // フォルダーが 1 つでもあれば「コピー」の形。ファイルだけのときも落とせるようにし、落としたら案内を出す。
            e.Effects = paths.Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private async void Window_PreviewDrop(object sender, DragEventArgs e)
        {
            var paths = DroppedPaths(e);
            if (paths == null) return;
            e.Handled = true;
            // 落とす操作をすぐ終わらせてから登録を始める（終わるまでエクスプローラーが待たされないように）。
            await System.Threading.Tasks.Task.Yield();
            Activate(); // エクスプローラーの後ろに隠れたままにしない（このあと監視フォルダーの質問が出るため）
            try { await ViewModel.ImportDroppedAsync(paths); }
            catch (Exception ex)
            {
                AppLog.Write($"落としたフォルダーを登録できませんでした: {ex}");
                ViewModel.StatusBarText = L.F("落としたフォルダーを登録できませんでした: {0}", ex.Message);
            }
        }

        // ===== 再生 =====

        /// <param name="allowResume">一覧から開いたとき true（続きがあれば続きから始め、数秒「最初から」を出す）。場面から開いたときは false。</param>
        private void OpenPlayer(VideoCardViewModel video, double startSec, bool allowResume)
        {
            var settings = ViewModel.Settings.Current;
            PerfLog.PlayStart("OpenPlayer 入口");
            var (start, resumed) = PlaybackRules.StartPosition(startSec, allowResume && settings.UseInternalPlayer,
                video.Model.ResumePositionSec, video.Model.DurationSec);
            PlayFile(video.FilePath, start, resumed);
        }

        /// <summary>ファイルを再生する（内蔵なら1つだけの再生の窓、外部プレーヤーの設定ならそちら）。</summary>
        private void PlayFile(string filePath, double startSec, bool resumed = false)
        {
            var settings = ViewModel.Settings.Current;
            // ファイルが無いときは、再生の窓を作らずに知らせる（空の窓を残さない）。
            if (!System.IO.File.Exists(filePath))
            {
                MessageBox.Show(this, L.F("動画のファイルが見つかりません。\n{0}\n\n設定の「点検と整理」のリンク修復を試してください。", filePath),
                    "ENJOYPC MOVIES", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!settings.UseInternalPlayer)
            {
                OnPlaybackStarted(filePath, startSec);
                ViewModel.Maintenance.OpenWithExternalPlayer(filePath, settings.ExternalPlayerPath);
                return;
            }

            _parkedTimer?.Stop();
            var player = _player;
            if (player == null)
            {
                PerfLog.Play("PlayerWindow 作る前");
                player = CreatePlayer();
                PerfLog.Play("PlayerWindow 作った");
            }
            else PerfLog.Play(player.IsParked ? "隠していた PlayerWindow を使う" : "PlayerWindow はもうある");
            player.ShowForPlayback();
            PerfLog.Play("player.Show() 終わり");
            player.Play(filePath, startSec);
            if (resumed) player.OfferRestartFromBeginning(startSec);
            PerfLog.Play("_player.Play 戻り");
        }

        // ===== 再生の窓の使い回し =====

        /// <summary>閉じた再生の窓を、長く使わなかったら本当に閉じる時計。</summary>
        private System.Windows.Threading.DispatcherTimer? _parkedTimer;
        private bool _closingMain;

        private PlayerWindow CreatePlayer()
        {
            var player = new PlayerWindow(ViewModel.Settings.Current);
            player.PlaybackStarted += OnPlaybackStarted;
            player.PlaybackPosition += OnPlaybackPosition;
            player.BossHideRequested += HideAllForBoss;
            player.NeighborRequested += async delta => await PlayNeighborAsync(player, delta);
            player.LayoutSaved += () =>
            {
                try { ViewModel.Settings.Save(); }
                catch (Exception ex) { ViewModel.StatusBarText = L.F("再生の窓の位置を保存できませんでした: {0}", ex.Message); }
            };
            player.Parked += () =>
            {
                if (!ReferenceEquals(_player, player)) return;
                if (_parkedTimer == null)
                {
                    _parkedTimer = new System.Windows.Threading.DispatcherTimer { Interval = PlaybackRules.ParkedPlayerLifetime };
                    _parkedTimer.Tick += (_, _) =>
                    {
                        _parkedTimer!.Stop();
                        if (_player is { IsParked: true } p)
                        {
                            AppLog.Write("[player] しばらく使わなかったので、隠していた再生の窓を閉じました");
                            p.CloseForReal();
                        }
                    };
                }
                _parkedTimer.Stop();
                _parkedTimer.Start();
            };
            player.Closed += (_, _) => { if (ReferenceEquals(_player, player)) _player = null; };
            _player = player;
            return player;
        }

        /// <summary>
        /// 起動して一覧が出たあと、手が空いたら、再生の窓を隠したまま作って mpv を準備しておく（設定でオフにできる）。
        /// 窓は出さず、フォーカスも取らない。mpv の準備は裏のスレッドでする。
        /// </summary>
        private async System.Threading.Tasks.Task PreparePlayerWhenIdle()
        {
            var s = ViewModel.Settings.Current;
            if (!s.PreparePlayerInAdvance || !s.UseInternalPlayer) return;
            // 一覧を出し終えて、手が空くまで待ち、さらに少し待つ（一覧の画像の読み込みを先にする）
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await System.Threading.Tasks.Task.Delay(1500);
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (_closingMain || _player != null || !s.PreparePlayerInAdvance || !s.UseInternalPlayer) return;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var player = CreatePlayer();
            AppLog.Write($"[player] 先に作る：窓を作った（画面のスレッドで {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F0}ms）");
            // 窓を作るのと、中の映像の窓を作るのを分けて、間でまた手が空くのを待つ（画面を続けて止めない）
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (_closingMain || !ReferenceEquals(_player, player) || player.IsVisible) return;   // その間に再生が始まった（ふつうの作り方で続く）
            if (!await player.PrepareAsync() && ReferenceEquals(_player, player) && !player.IsVisible)
            {
                // 先に作れなかった：捨てて、次の再生で前と同じように作る（そのときに理由を出す）
                player.CloseForReal();
                _player = null;
            }
        }

        /// <summary>
        /// 起動のときの見に行きを、手が空いてから始める。数えるのも足すのも裏のスレッドで、画面は止めない。
        /// 先に作る再生の窓がオフのときも、一覧の画像の読み込みを先にするため、少し待つ。
        /// </summary>
        private async System.Threading.Tasks.Task StartCatchUpWhenIdleAsync()
        {
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await System.Threading.Tasks.Task.Delay(1000);
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (_closingMain) return;
            ViewModel.StartWatchedFolderCatchUp();
        }

        /// <summary>再生の窓の「前の動画・次の動画」。サーチ画面で今出ている並びの順にたどり、一覧の選びも合わせる。</summary>
        private async System.Threading.Tasks.Task PlayNeighborAsync(PlayerWindow player, int delta)
        {
            string? current = player.CurrentFilePath;
            if (current == null) return;
            bool fromSort = ViewModel.IsSortScreen;
            var next = fromSort ? await ViewModel.Sort.GetNeighborAsync(current, delta) : await ViewModel.Search.GetNeighborAsync(current, delta);
            if (next == null)
            {
                player.ShowNotice(delta < 0 ? L.T("これより前の動画はありません") : L.T("これより後の動画はありません"));
                return;
            }
            if (fromSort)
            {
                ViewModel.Sort.Selection.SetSingle(next.Id);
                SortScreen.RevealCard(next);
            }
            else
            {
                ViewModel.Search.Selection.SetSingle(next.Id);
                SearchScreen.RevealCard(next);
            }
            PerfLog.PlayStart("次の動画 PlayNeighbor");
            PlayFile(next.FilePath, 0);
        }

        /// <summary>サーチと仕分けのどちらの一覧にも同じ動画があるかもしれないので、両方の分を返す。</summary>
        private System.Collections.Generic.IEnumerable<VideoCardViewModel> CardsForPath(string filePath)
        {
            var a = ViewModel.Search.FindCardByPath(filePath);
            if (a != null) yield return a;
            var b = ViewModel.Sort.FindCardByPath(filePath);
            if (b != null && !ReferenceEquals(a, b)) yield return b;
        }

        private void SearchScreen_PlayRequested(VideoCardViewModel card, double startSec, bool allowResume) => OpenPlayer(card, startSec, allowResume);
        private void SortScreen_PlayRequested(VideoCardViewModel card, double startSec, bool allowResume) => OpenPlayer(card, startSec, allowResume);

        // 再生の記録：画面の数字はここ（UI のスレッド）ですぐ直し、DB へは列に並べて順番に書く。
        private void OnPlaybackStarted(string filePath, double positionSec)
        {
            foreach (var card in CardsForPath(filePath))
            {
                card.Model.ResumePositionSec = Math.Max(0, positionSec);
                card.RefreshPlaybackStatistics(card.Model.PlayCount + 1, DateTime.UtcNow);
            }
            ViewModel.PlaybackHistory.ReportStarted(filePath, positionSec);
        }

        private void OnPlaybackPosition(string filePath, double positionSec, double durationSec)
        {
            double visible = positionSec;
            if (double.IsFinite(durationSec) && durationSec > 0 &&
                (positionSec >= durationSec - 30 || positionSec / durationSec >= 0.95))
                visible = 0;
            foreach (var card in CardsForPath(filePath)) card.Model.ResumePositionSec = Math.Max(0, visible);
            ViewModel.PlaybackHistory.ReportPosition(filePath, positionSec, durationSec);
        }

        // ===== 管理・設定 =====

        // 「ⓘ 情報」は、設定の画面の「このアプリについて」を開く（2026-12-18、別の窓から設定の中の項目に移した）。
        private void OpenAbout_Click(object sender, RoutedEventArgs e) => OpenSettingsWindow(SettingsWindow.Sections.About);

        private void OpenSettings_Click(object sender, RoutedEventArgs e) => OpenSettingsWindow(null);

        /// <summary>設定の画面を開く。section を決めると、その項目を開いた状態で出す。</summary>
        private void OpenSettingsWindow(string? section)
        {
            int oldFrameCount = ViewModel.Settings.Current.ThumbnailCount;
            var win = new SettingsWindow(
                ViewModel.Settings,
                ViewModel.Maintenance,
                ViewModel.Scanner,
                () => ViewModel.IsScanning || ViewModel.FolderWatcher.PendingCount > 0,
                ViewModel.FolderWatcher.StopWatching,
                ViewModel.FolderWatcher.StartWatching,
                ViewModel.PrepareForDatabaseRestoreAsync,
                ViewModel.ReloadLibraryAfterRestoreAsync,
                new MaintenanceHooks(
                    ViewModel.GetLibrarySummaryTextAsync,
                    ViewModel.ShowLibraryStatisticsAsync,
                    ViewModel.RepairBrokenLinksAsync,
                    ViewModel.PurgeTrashAsync,
                    ViewModel.ClearExcludedFilesAsync)) { Owner = this };
            if (section != null) win.OpenSection(section);
            if (win.ShowDialog() == true)
            {
                if (win.LanguageChanged) { App.RestartApp(); return; }   // 言語を変えたとき：保存ずみ。起動し直す
                ViewModel.RefreshRegisteredFolders();
                ViewModel.Search.NotifyLibraryChanged(reloadList: false);
                ViewModel.Sort.NotifyLibraryChanged(reloadList: false);
                ViewModel.FolderWatcher.StartWatching();
                ViewModel.StatusBarText = L.T("設定を保存し、監視設定を再適用しました");
                if (ViewModel.Settings.Current.ThumbnailCount != oldFrameCount)
                    ViewModel.ApplyFrameCountChange(ViewModel.Settings.Current.ThumbnailCount);
                ApplyPlayerPreparationSetting();
            }
        }

        /// <summary>設定を変えたあと：先に作っておいた（まだ出していない）再生の窓が要らなくなったら閉じる。オンにしたら準備する。</summary>
        private void ApplyPlayerPreparationSetting()
        {
            var s = ViewModel.Settings.Current;
            if (_player is { IsVisible: false } p && (!s.UseInternalPlayer || (!s.PreparePlayerInAdvance && !p.IsParked)))
            {
                _parkedTimer?.Stop();
                p.CloseForReal();
                _player = null;
            }
            else if (_player == null && s.PreparePlayerInAdvance && s.UseInternalPlayer)
            {
                _ = PreparePlayerWhenIdle();
            }
        }

        // ===== キー =====

        // メニューキーは、押したとき（KeyDown）に自分でメニューを開く。離したとき（KeyUp）に WPF の既定の処理が走ると、開いたメニューがすぐ閉じるため、ここで止める。
        private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Apps && (ViewModel.IsSearchScreen || ViewModel.IsSortScreen)) e.Handled = true;
        }

        private DateTime _keyHelpClosedAt = DateTime.MinValue;

        /// <summary>「キー操作」：使えるキーの一覧を小さく開く（もう一度押すか、Esc・外のクリックで閉じる）。</summary>
        private void KeyHelp_Click(object sender, RoutedEventArgs e)
        {
            // 開いているときの押し直し：外のクリックで閉じた直後に開き直さない。
            if ((DateTime.UtcNow - _keyHelpClosedAt).TotalMilliseconds < 250) return;
            KeyHelpPopup.IsOpen = true;
        }

        private void KeyHelpPopup_Closed(object? sender, EventArgs e) => _keyHelpClosedAt = DateTime.UtcNow;

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Ctrl+1／Ctrl+2：サーチ／仕分けの切り替え（文字の入力中でも使える）。
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (e.Key is Key.D1 or Key.NumPad1) { ViewModel.IsSearchScreen = true; e.Handled = true; return; }
                if (e.Key is Key.D2 or Key.NumPad2) { ViewModel.IsSortScreen = true; e.Handled = true; return; }
                // 仕分けで Ctrl+F：サーチの画面に移って、検索欄に入る。
                if (e.Key == Key.F && ViewModel.IsSortScreen)
                {
                    ViewModel.IsSearchScreen = true;
                    Dispatcher.BeginInvoke(new Action(SearchScreen.FocusSearchBox), System.Windows.Threading.DispatcherPriority.Input);
                    e.Handled = true; return;
                }
            }
            if (KeyHelpPopup.IsOpen && e.Key == Key.Escape) { KeyHelpPopup.IsOpen = false; e.Handled = true; return; }
            if (ViewModel.IsSortScreen)
            {
                if (SortScreen.HandleKey(e)) e.Handled = true;
                return;
            }
            if (ViewModel.IsSearchScreen && SearchScreen.HandleKey(e)) e.Handled = true;
        }

        // ===== ボスが来たモード =====

        /// <summary>動画を止めて音を消し、アプリの窓をすべて画面とタスクバーから消す。戻すキーの見張りは、ここでつける。</summary>
        private void HideAllForBoss()
        {
            if (_bossHiding || !ViewModel.Settings.Current.BossModeEnabled) return;
            _boss ??= new BossModeService(RestoreFromBoss);
            if (!_boss.Start())
            {
                // 戻すキーの見張りをつけられないときは、隠さない（戻せなくなるため）。
                ViewModel.StatusBarText = L.T("ボスが来たモード：キーの見張りをつけられなかったので、隠しませんでした");
                return;
            }
            _bossHiding = true;
            _player?.PrepareForBoss();
            _bossHidden.Clear();
            foreach (Window w in Application.Current.Windows.Cast<Window>().ToList())
            {
                if (!w.IsVisible) continue;
                _bossHidden.Add(w);
                w.Hide();
            }
        }

        /// <summary>見張りをすぐ外し、窓を元のとおりに出す。動画は止めたまま、音量だけ戻す。</summary>
        private void RestoreFromBoss()
        {
            if (!_bossHiding) return;
            _boss?.Stop();
            _bossHiding = false;
            foreach (Window w in _bossHidden)
            {
                try { w.Show(); }
                catch (InvalidOperationException) { /* 隠しているあいだに閉じられた窓 */ }
            }
            _bossHidden.Clear();
            _player?.EndBoss();
            var front = _player is { IsVisible: true } ? _player : (Window)this;
            if (front.WindowState == WindowState.Minimized) front.WindowState = WindowState.Normal;
            front.Activate();
        }

        // ===== 窓の位置と大きさ =====

        private void RestorePlacement()
        {
            var s = ViewModel.Settings.Current;
            if (WindowPlacement.IsValidSize(s.WorkspaceWindowWidth, MinWidth) && WindowPlacement.IsValidSize(s.WorkspaceWindowHeight, MinHeight))
            {
                Width = s.WorkspaceWindowWidth;
                Height = s.WorkspaceWindowHeight;
            }
            if (WindowPlacement.IsOnScreen(s.MainWindowLeft, s.MainWindowTop, Width, Height))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = s.MainWindowLeft;
                Top = s.MainWindowTop;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            if (s.WorkspaceMaximized) WindowState = WindowState.Maximized;
        }

        private void SavePlacement()
        {
            var s = ViewModel.Settings.Current;
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            s.WorkspaceMaximized = WindowState == WindowState.Maximized;
            if (WindowPlacement.IsValidSize(bounds.Width, MinWidth) && WindowPlacement.IsValidSize(bounds.Height, MinHeight))
            {
                s.WorkspaceWindowWidth = bounds.Width;
                s.WorkspaceWindowHeight = bounds.Height;
            }
            if (WindowPlacement.IsOnScreen(bounds.Left, bounds.Top, bounds.Width, bounds.Height))
            {
                s.MainWindowLeft = bounds.Left;
                s.MainWindowTop = bounds.Top;
            }
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
            BossModeService.KeyTwiceInApp -= HideAllForBoss;
            _boss?.Dispose();   // キーの見張りを必ず外す
            _boss = null;
            SavePlacement();
            // 再生の窓を先に閉じる（最後の位置が記録の列に入る）。隠して待たせている窓も、ここで本当に閉じる（プロセスを残さない）。
            _closingMain = true;
            _parkedTimer?.Stop();
            _player?.CloseForReal();
            _player = null;
            try { ViewModel.Settings.Save(); }
            catch (Exception ex)
            {
                MessageBox.Show(L.F("設定を保存できませんでした。\n{0}", ex.Message), L.T("設定保存エラー"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            ViewModel.Dispose();
        }
    }
}
