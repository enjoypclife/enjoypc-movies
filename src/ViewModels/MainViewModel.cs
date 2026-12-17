// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using EnjoypcMovies.Controls;
using EnjoypcMovies.Models;
using EnjoypcMovies.Services;

namespace EnjoypcMovies.ViewModels
{
    public partial class MainViewModel : ObservableObject, IDisposable
    {
        /// <summary>一覧を DB から一度に読む数。スクロールが下に近づくと次を読む。</summary>
        public const int ChunkSize = 150;

        private readonly string _baseDir;
        private readonly string _thumbRootDir;
        private volatile bool _scanActive;

        public DatabaseService Db { get; }
        public SettingsService Settings { get; }
        public VideoScannerService Scanner { get; }
        public ScanQueueService ScanQueue { get; }
        public FolderWatcherService FolderWatcher { get; }
        /// <summary>起動のときに監視フォルダーを見に行き、増えた動画だけを足す係。</summary>
        public WatchedFolderCatchUpService CatchUp { get; }
        public SimilarVideoService SimilarFinder { get; }
        public MaintenanceAndExportService Maintenance { get; }
        public PlaybackHistoryWriter PlaybackHistory { get; }
        public SceneStripBuilderService StripBuilder { get; }
        /// <summary>印の操作の取り消し（メモリーだけ。新しいほうから 50 回分）。</summary>
        public UndoService Undo { get; }

        public ObservableCollection<string> RegisteredFolders { get; } = new();
        public ObservableCollection<int> DisplayCountOptions { get; } = new();

        // ===== 画面の切り替え（サーチ／仕分け） =====
        [ObservableProperty] private bool _isSearchScreen = true;
        [ObservableProperty] private bool _isSortScreen;

        /// <summary>サーチの画面（左の欄・検索欄・一覧・詳しく）。</summary>
        public SearchViewModel Search { get; }

        /// <summary>仕分けの画面（左の欄・一覧・タグのパレット）。</summary>
        public SortViewModel Sort { get; }

        partial void OnIsSearchScreenChanged(bool value)
        {
            if (IsSortScreen == value) IsSortScreen = !value;
            if (value) _ = Search.OnShownAsync();
            else Search.OnHidden();
        }

        partial void OnIsSortScreenChanged(bool value)
        {
            if (IsSearchScreen == value) IsSearchScreen = !value;
            if (value) { _ = Sort.OnShownAsync(); _ = RefreshFailedStripTextAsync(); }
            else Sort.OnHidden();
        }

        // ===== 一覧 =====
        [ObservableProperty] private int _displaySceneCount = 6;
        [ObservableProperty] private bool _isDetailPanelOpen;

        [ObservableProperty] private string _failedStripText = "";

        // ===== 状態の表示 =====
        [ObservableProperty] private string _statusBarText = "準備完了";
        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private bool _isScanning;
        [ObservableProperty] private bool _isScanPaused;
        [ObservableProperty] private double _scanProgressValue;
        [ObservableProperty] private string _scanProgressText = "スキャン待機中";
        [ObservableProperty] private string _scanResourceText = "CPU --%  /  メモリ -- MB";
        [ObservableProperty] private string _scanBadgeText = "";
        [ObservableProperty] private string _stripProgressText = "";

        public MainViewModel()
        {
            _baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string dbPath = AppPaths.DatabasePath;
            _thumbRootDir = AppPaths.ThumbnailRoot;

            Settings = new SettingsService(_baseDir);
            Db = new DatabaseService(dbPath);
            Scanner = new VideoScannerService(Db, _baseDir);
            ScanQueue = new ScanQueueService(Scanner, Db, _baseDir);
            PlaybackHistory = new PlaybackHistoryWriter(Db);
            Undo = new UndoService(Db);
            Search = new SearchViewModel(this);
            Sort = new SortViewModel(this);
            Sort.DataChanged += Search.MarkDirty;
            ScanQueue.Warning += message => Application.Current.Dispatcher.InvokeAsync(() => StatusBarText = message);
            ScanQueue.ProgressChanged += p => Application.Current.Dispatcher.InvokeAsync(() =>
            {
                IsScanning = p.State != "完了";
                IsScanPaused = ScanQueue.IsPaused;
                ScanProgressText = $"{p.State}  ·  {p.Processed:N0} / {p.Discovered:N0} 件  ·  登録 {p.Registered:N0} 件  ·  スキップ/失敗 {p.SkippedOrFailed:N0} 件";
                ScanProgressValue = p.Discovered > 0 ? Math.Min(100, p.Processed * 100.0 / p.Discovered) : 0;
                ScanResourceText = $"CPU全体 {p.SystemCpuPercent:F0}%  /  アプリメモリ {p.AppMemoryMb:F0} MB  /  ワーカー {p.ActiveWorkers}/{p.TargetWorkers}";
                ScanBadgeText = IsScanning ? $"スキャン中 {p.Processed:N0}/{p.Discovered:N0}" : "";
                StatusBarText = string.IsNullOrWhiteSpace(p.CurrentFile) ? p.State : $"処理中: {p.CurrentFile}";
            });
            FolderWatcher = new FolderWatcherService(Scanner, Settings);
            CatchUp = new WatchedFolderCatchUpService(Db, Scanner, () => _scanActive);
            CatchUp.Started += n => Application.Current.Dispatcher.InvokeAsync(() =>
                StatusBarText = $"監視フォルダーに増えた動画 {n:N0} 本を足しています…");
            CatchUp.Registered += _ => Application.Current.Dispatcher.InvokeAsync(ReflectCatchUpThrottled);
            CatchUp.Finished += (added, _) => Application.Current.Dispatcher.InvokeAsync(() =>
            {
                StatusBarText = added > 0
                    ? $"監視フォルダーから {added:N0} 本を足しました"
                    : WatchingStatusText();
                if (added > 0) ReflectCatchUpNow();
            });
            SimilarFinder = new SimilarVideoService(dbPath, _thumbRootDir);
            Maintenance = new MaintenanceAndExportService(dbPath, _baseDir);
            StripBuilder = new SceneStripBuilderService(Db, Scanner, () => _scanActive || FolderWatcher.PendingCount > 0 || CatchUp.IsAdding);
            StripBuilder.ProgressChanged += (done, total, frames) => Application.Current.Dispatcher.InvokeAsync(() =>
            {
                StripProgressText = total == 0 || done >= total
                    ? ""
                    : $"場面の画像を作っています（{frames}枚）：{done:N0} / {total:N0} 本";
                if (total > 0 && done >= total) StatusBarText = "場面の画像を作り終えました";
            });
            StripBuilder.StripUpdated += (videoId, strip) => Application.Current.Dispatcher.InvokeAsync(() =>
            {
                SceneImageCache.Invalidate(strip.ImagePath);
                Search.Pager.Find(videoId)?.UpdateSceneStrip(strip);
                Sort.Pager.Find(videoId)?.UpdateSceneStrip(strip);
            });

            FolderWatcher.OnNewVideoRegistered += filePath =>
            {
                Application.Current.Dispatcher.InvokeAsync(async () =>
                {
                    StatusBarText = $"自動登録完了: {Path.GetFileName(filePath)}";
                    Search.NotifyLibraryChanged(reloadList: true);
                    Sort.NotifyLibraryChanged(reloadList: false);   // 仕分けの途中で選びが消えないよう、左の数だけ直す
                });
            };

            _isDetailPanelOpen = Settings.Current.ShowDetailPanel;
            RefreshDisplayCountOptions();
        }

        public string BackupDirectory => AppPaths.BackupDirectory;

        public async Task InitializeAsync()
        {
            PerfLog.Startup("InitializeAsync 開始");
            await Db.InitializeAsync(BackupDirectory);
            PerfLog.Startup("DB 準備 終わり");
            RefreshRegisteredFolders();
            await Search.OnShownAsync();   // 最初に出る画面はサーチ
            PerfLog.Startup("最初の一覧 出た（Search.OnShownAsync 終わり）");
            await RefreshFailedStripTextAsync();

            FolderWatcher.StartWatching();
            if (Settings.Current.AutoWatchOnStartup && Settings.Current.WatchedFolders.Count > 0)
                StatusBarText = WatchingStatusText();
            StripBuilder.Restart(Settings.Current.ThumbnailCount, Math.Max(1, Settings.Current.ScanConcurrency / 2));
        }

        private bool _catchUpReflectPending;

        /// <summary>
        /// 見に行きで足した動画を一覧に反映する（監視で足したときと同じ反映のしかた）。
        /// 一覧の読み直しは画面を少し止めるので、たくさん足すときは 10 秒に 1 回にまとめる（終わったときにも 1 回）。
        /// </summary>
        private async void ReflectCatchUpThrottled()
        {
            if (_catchUpReflectPending) return;
            _catchUpReflectPending = true;
            ReflectCatchUpNow();
            await Task.Delay(TimeSpan.FromSeconds(10));
            _catchUpReflectPending = false;
        }

        private void ReflectCatchUpNow()
        {
            Search.NotifyLibraryChanged(reloadList: true);
            Sort.NotifyLibraryChanged(reloadList: false);   // 仕分けの途中で選びが消えないよう、左の数だけ直す
        }

        private string WatchingStatusText() => $"{Search.Pager.Total:N0} 本（監視中: {Settings.Current.WatchedFolders.Count} フォルダー）";

        /// <summary>
        /// 起動のときの見に行きを始める（監視がオンで、監視フォルダーがあるとき）。
        /// 一覧が出て、再生の窓の先の準備が済んで、手が空いてから呼ぶ（MainWindow）。裏で動き、画面は止めない。
        /// </summary>
        public void StartWatchedFolderCatchUp()
        {
            if (!Settings.Current.AutoWatchOnStartup || Settings.Current.WatchedFolders.Count == 0) return;
            CatchUp.Start(Settings.Current.WatchedFolders.ToList(), Settings.Current.ThumbnailCount,
                Math.Max(1, Settings.Current.ScanConcurrency / 2));
        }

        // ===== 場面の枚数 =====

        private void RefreshDisplayCountOptions()
        {
            int generated = Settings.Current.ThumbnailCount;
            DisplayCountOptions.Clear();
            foreach (int n in generated >= 12 ? new[] { 1, 3, 6, 12 } : new[] { 1, 3, 6 }) DisplayCountOptions.Add(n);
            DisplaySceneCount = SettingsService.NormalizeDisplayCount(Settings.Current.DisplaySceneCount, generated);
            // 選択肢を入れ替えると、コンボの選びが空になる。値が前と同じだと変わった知らせが出ず、
            // 空のまま（赤い枠）になるので、同じ値でも知らせて選び直させる。
            OnPropertyChanged(nameof(DisplaySceneCount));
        }

        partial void OnDisplaySceneCountChanged(int value)
        {
            if (value <= 0 || Settings.Current.DisplaySceneCount == value) return;
            Settings.Current.DisplaySceneCount = value;
            TrySaveSettings();
        }

        partial void OnIsDetailPanelOpenChanged(bool value)
        {
            if (Settings.Current.ShowDetailPanel == value) return;
            Settings.Current.ShowDetailPanel = value;
            TrySaveSettings();
        }

        /// <summary>作る枚数（6⇔12）を変えた。表示の選択肢を直し、裏で作り直しを始める。</summary>
        public void ApplyFrameCountChange(int newCount, bool restartBuilder = true)
        {
            newCount = VideoScannerService.NormalizeFrameCount(newCount);
            Settings.Current.ThumbnailCount = newCount;
            TrySaveSettings();
            RefreshDisplayCountOptions();
            if (!restartBuilder) return;
            StripBuilder.Restart(newCount, Math.Max(1, Settings.Current.ScanConcurrency / 2));
            StatusBarText = $"場面の画像を {newCount} 枚で作り直します（裏で少しずつ進みます。終わるまでは今の画像を使います）";
        }

        public void TrySaveSettings()
        {
            try { Settings.Save(); }
            catch (Exception ex) { StatusBarText = $"設定を保存できませんでした: {ex.Message}"; }
        }

        // ===== 統計 =====

        public async Task ShowLibraryStatisticsAsync()
        {
            try
            {
                var stats = await Db.GetLibraryStatisticsAsync();
                string message = $"登録動画数（いらないを除く）: {stats.Total:N0} 件\n" +
                    $"まだ見ていない: {stats.Unwatched:N0} 件\n見た: {stats.Watched:N0} 件\nあとで: {stats.Planned:N0} 件\n" +
                    $"お気に入り: {stats.Favorites:N0} 件\n再生履歴あり: {stats.Played:N0} 件\n総再生回数: {stats.PlayCount:N0} 回";
                MessageBox.Show(message, "ENJOYPC MOVIES - ライブラリ統計", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"統計情報を取得できませんでした。\n{ex.Message}", "ライブラリ統計", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>設定の「メンテナンス」に出す、ライブラリの 1 行のまとめ。</summary>
        public async Task<string> GetLibrarySummaryTextAsync()
        {
            try
            {
                var stats = await Db.GetLibraryStatisticsAsync();
                return $"動画 {stats.Total:N0} 件  |  再生 {stats.PlayCount:N0} 回  |  履歴あり {stats.Played:N0} 件";
            }
            catch
            {
                return "ライブラリ統計を取得できません";
            }
        }

        /// <summary>仕分けの画面が使う：タグが変わったので、サーチの画面は次に開くとき読み直す。</summary>
        public Task RefreshLabelsAsync() { Search.MarkDirty(); return Task.CompletedTask; }

        // ===== 復元 =====

        public async Task PrepareForDatabaseRestoreAsync()
        {
            StripBuilder.Stop();
            await CatchUp.StopAndWaitAsync();   // 見に行きが DB に書いている途中で入れ替えない
            Search.Pager.Cancel();
            Sort.Pager.Cancel();
            // 動いている読み込み（続き読みも）と、似た動画を探す作業（ハッシュの保存まで）が、接続を返すまで待つ。
            await Sort.WaitSimilarIdleAsync();
            await Search.Pager.WaitIdleAsync();
            await Sort.Pager.WaitIdleAsync();
        }

        public async Task ReloadLibraryAfterRestoreAsync()
        {
            await Db.InitializeAsync(BackupDirectory); // 復元した旧DBにも最新の移行を当てる。
            Undo.Clear();   // 復元前の動画の ID で取り消さないように
            Search.MarkDirty();
            if (IsSearchScreen) await Search.ReloadMetaAndListAsync();
            Sort.NotifyLibraryChanged(reloadList: true);
            StripBuilder.Restart(Settings.Current.ThumbnailCount, Math.Max(1, Settings.Current.ScanConcurrency / 2));
            StatusBarText = "バックアップからライブラリを復元しました";
        }

        public void RefreshRegisteredFolders()
        {
            RegisteredFolders.Clear();
            foreach (string folder in Settings.Current.WatchedFolders
                         .Where(Directory.Exists)
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                RegisteredFolders.Add(folder);
            }
        }

        public void RemoveRegisteredFolder(string folderPath)
        {
            Settings.Current.WatchedFolders.RemoveAll(x => string.Equals(x, folderPath, StringComparison.OrdinalIgnoreCase));
            Settings.Save();
            RefreshRegisteredFolders();
            FolderWatcher.StartWatching();
            Search.NotifyLibraryChanged(reloadList: false);
            Sort.NotifyLibraryChanged(reloadList: false);
            StatusBarText = "監視対象からフォルダーを解除しました。動画ライブラリ内の登録情報・元動画は削除されません。";
        }

        // ===== スキャン =====

        [RelayCommand]
        private async Task ImportFolderAsync()
        {
            var dialog = new OpenFolderDialog { Title = "動画フォルダーを選択してください" };
            if (dialog.ShowDialog() != true) return;
            await ScanFolderAsync(dialog.FolderName, offerWatch: true);
        }

        /// <summary>登録してあるフォルダを、もう一度スキャンする（新しい動画だけが登録される）。</summary>
        public async Task RescanFolderAsync(string folder)
        {
            if (IsBusy) { StatusBarText = "いま別の処理をしています。終わってからもう一度試してください。"; return; }
            if (!Directory.Exists(folder))
            {
                StatusBarText = "そのフォルダーは今は見つかりません（ドライブが外れていないか確かめてください）。";
                return;
            }
            await ScanFolderAsync(folder, offerWatch: false);
        }

        private async Task ScanFolderAsync(string folder, bool offerWatch)
        {
            IsBusy = true;
            IsScanning = true;
            _scanActive = true;
            bool scanCompleted = false;
            ScanProgressValue = 0;
            ScanProgressText = "動画ファイルを検出しています…";
            ScanBadgeText = "スキャン中";
            try
            {
                await ScanQueue.RunDirectoryAsync(
                    folder,
                    thumbnailCount: Settings.Current.ThumbnailCount,
                    maxConcurrency: Settings.Current.ScanConcurrency);
                scanCompleted = true;
            }
            catch (OperationCanceledException)
            {
                StatusBarText = "動画登録を中断しました。登録済みデータは保持されています。再度同じフォルダーを登録すると未登録分を処理します。";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"動画登録中にエラーが発生しました。\n{ex.Message}", "動画登録エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                IsBusy = false;
                IsScanning = false;
                IsScanPaused = false;
                _scanActive = false;
                ScanBadgeText = "";
            }

            if (offerWatch && scanCompleted && !Settings.Current.WatchedFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
            {
                var res = MessageBox.Show(
                    $"「{folder}」を自動監視フォルダーリストにも登録しますか？\n（次回以降、追加された動画を自動検出します）",
                    "監視フォルダー登録",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (res == MessageBoxResult.Yes)
                {
                    Settings.Current.WatchedFolders.Add(folder);
                    Settings.Save();
                    RefreshRegisteredFolders();
                    FolderWatcher.StartWatching();
                }
            }

            await RefreshFailedStripTextAsync();
            Search.NotifyLibraryChanged(reloadList: true);
            Sort.NotifyLibraryChanged(reloadList: true);
        }

        [RelayCommand]
        private void PauseScan()
        {
            ScanQueue.Pause();
            IsScanPaused = true;
            ScanProgressText = "一時停止中（処理中の動画が完了すると停止します）";
        }

        [RelayCommand]
        private void ResumeScan()
        {
            ScanQueue.Resume();
            IsScanPaused = false;
        }

        [RelayCommand]
        private void CancelScan()
        {
            ScanQueue.Cancel();
            ScanProgressText = "中断しています…";
        }

        // ===== 動画への操作は SearchViewModel・SortViewModel にある（どちらも UndoService を通す） =====

        /// <summary>メモを保存する（操作欄のメモ欄から出たとき）。</summary>
        public async Task SaveMemoAsync(VideoCardViewModel card, string memo)
        {
            memo = memo.Trim();
            if (memo == card.Model.Memo) return;
            try
            {
                await Db.SetMemoAsync(card.Id, memo);
                card.Model.Memo = memo;
                StatusBarText = "メモを保存しました。";
            }
            catch (Exception ex) { StatusBarText = $"メモを保存できませんでした: {ex.Message}"; }
        }

        /// <summary>エクスプローラーで動画の場所を開く（見るだけ。ファイルは動かさない）。</summary>
        public void RevealInExplorer(VideoCardViewModel card)
        {
            try
            {
                if (File.Exists(card.FilePath))
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{card.FilePath}\"") { UseShellExecute = true });
                else StatusBarText = "動画のファイルが見つかりません（設定の「メンテナンス」のリンク修復を試してください）。";
            }
            catch (Exception ex) { StatusBarText = $"場所を開けませんでした: {ex.Message}"; }
        }

        // ===== 点検・整理（設定の「メンテナンス」から使う） =====

        public async Task RepairBrokenLinksAsync()
        {
            var folders = Settings.Current.WatchedFolders.ToList();
            if (folders.Count == 0)
            {
                var dialog = new OpenFolderDialog { Title = "リンク切れ再検索の対象フォルダーを選択" };
                if (dialog.ShowDialog() != true) return;
                folders.Add(dialog.FolderName);
            }

            IsBusy = true;
            int broken, repaired;
            try
            {
                var progress = new Progress<string>(msg => StatusBarText = msg);
                (broken, repaired) = await Maintenance.RepairBrokenLinksAsync(folders, progress);
            }
            catch (Exception ex)
            {
                AppLog.Write($"リンク切れの修復に失敗しました: {ex}");
                StatusBarText = $"リンク切れを直せませんでした: {ex.Message}";
                MessageBox.Show($"リンク切れの修復に失敗しました。\n{ex.Message}", "リンク切れ自動修復", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            finally
            {
                IsBusy = false;
            }

            StatusBarText = $"リンク切れチェック完了（見つかった {broken} 件、つなぎ直せた {repaired} 件）";   // 途中の「再検索中…」を残さない
            MessageBox.Show(
                $"リンク切れチェック完了\n\n検出されたリンク切れ: {broken} 件\n自動再紐付け成功: {repaired} 件",
                "リンク切れ自動修復",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            Search.NotifyLibraryChanged(reloadList: true);
            Sort.NotifyLibraryChanged(reloadList: true);
        }

        public async Task PurgeTrashAsync()
        {
            const string warnMsg =
                "「いらない」の動画について、ライブラリ登録情報とアプリ管理下の場面の画像を削除します。\n" +
                "元動画ファイルはPC上に残り、物理削除されません。\n\n続行しますか？";

            if (MessageBox.Show(warnMsg, "いらないの一括削除の確認", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            IsBusy = true;
            try
            {
                var deleted = await Maintenance.PurgeTrashVideosAsync(_thumbRootDir, deletePhysicalFile: false);
                // 消した動画の取り消しの記録は、戻しても何も戻らないので外す。
                Undo.RemoveEntriesForVideos(deleted);
                StatusBarText = $"「いらない」から {deleted.Count} 件を削除しました（元動画は保持されています）";
                Search.NotifyLibraryChanged(reloadList: true);
                Sort.NotifyLibraryChanged(reloadList: true);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"いらないの整理に失敗しました。\n{ex.Message}", "整理エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>一括削除した動画の記録を消す（確かめてから）。次の読み込み・起動のときの見に行きで、また登録される。</summary>
        public async Task ClearExcludedFilesAsync()
        {
            long count;
            try { count = await Db.CountExcludedFilesAsync(); }
            catch (Exception ex)
            {
                MessageBox.Show($"一括削除した動画の記録を読めませんでした。\n{ex.Message}", "一括削除した動画の記録", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (count == 0)
            {
                MessageBox.Show("一括削除した動画の記録はありません。", "一括削除した動画の記録", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string msg =
                $"一括削除した動画 {count:N0} 本の記録を消します。\n" +
                "消すと、次に読み込み直したときや、次の起動のときに、これらの動画がまた登録されます。\n" +
                "元の動画ファイルには触れません。\n\n続けますか？";
            if (MessageBox.Show(msg, "一括削除した動画の記録を消す", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            try
            {
                int cleared = await Db.ClearExcludedFilesAsync();
                StatusBarText = $"一括削除した動画 {cleared:N0} 本の記録を消しました（次の読み込みで、また登録されます）";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"記録を消せませんでした。\n{ex.Message}", "一括削除した動画の記録", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ===== 場面の画像を作れなかった動画のやり直し =====

        private async Task RefreshFailedStripTextAsync()
        {
            try
            {
                long n = await Db.CountSceneStripFailuresAsync();
                FailedStripText = n == 0
                    ? "場面の画像を作れなかった動画はありません。"
                    : $"場面の画像を作れなかった動画：{n:N0} 本（{DatabaseService.SceneStripRetryDays} 日たつと自動でもう一度試します）";
            }
            catch { FailedStripText = ""; }
        }

        [RelayCommand]
        private async Task RetryFailedStripsAsync()
        {
            try
            {
                int cleared = await Db.ClearSceneStripFailuresAsync();
                StripBuilder.Restart(Settings.Current.ThumbnailCount, Math.Max(1, Settings.Current.ScanConcurrency / 2));
                await RefreshFailedStripTextAsync();
                StatusBarText = cleared == 0
                    ? "やり直す動画はありませんでした。"
                    : $"{cleared:N0} 本の場面の画像を、裏でもう一度作ります。";
            }
            catch (Exception ex) { StatusBarText = $"やり直しを始められませんでした: {ex.Message}"; }
        }

        public void Dispose()
        {
            StripBuilder.Dispose();
            // 見に行きは止める。ffmpeg の子のプロセスを止めるまで、少しだけ待つ（閉じるのを待たせない）。
            CatchUp.StopAndWait(TimeSpan.FromMilliseconds(800));
            ScanQueue.Cancel();
            ScanQueue.Resume();
            FolderWatcher.Dispose();
            // 再生の記録の残りを書き終えるまで少し待つ（最大3秒）。
            PlaybackHistory.Complete(TimeSpan.FromSeconds(3));
        }
    }
}
