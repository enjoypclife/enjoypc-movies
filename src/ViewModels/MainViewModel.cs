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
        [ObservableProperty] private string _statusBarText = L.T("準備完了");
        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private bool _isScanning;
        [ObservableProperty] private bool _isScanPaused;
        [ObservableProperty] private double _scanProgressValue;
        [ObservableProperty] private string _scanProgressText = L.T("登録を待っています");
        [ObservableProperty] private string _scanResourceText = L.T("CPU --%  /  メモリ -- MB");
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
                ScanProgressText = L.F("{0}  ·  {1:N0} / {2:N0} 本  ·  登録 {3:N0} 本  ·  登録しなかった・失敗 {4:N0} 本", L.T(p.State), p.Processed, p.Discovered, p.Registered, p.SkippedOrFailed);
                ScanProgressValue = p.Discovered > 0 ? Math.Min(100, p.Processed * 100.0 / p.Discovered) : 0;
                ScanResourceText = L.F("CPU全体 {0:F0}%  /  アプリのメモリ {1:F0} MB  /  同時に処理 {2}/{3}", p.SystemCpuPercent, p.AppMemoryMb, p.ActiveWorkers, p.TargetWorkers);
                ScanBadgeText = IsScanning ? L.F("登録中 {0:N0}/{1:N0}", p.Processed, p.Discovered) : "";
                StatusBarText = string.IsNullOrWhiteSpace(p.CurrentFile) ? L.T(p.State) : L.F("処理中: {0}", p.CurrentFile);
            });
            FolderWatcher = new FolderWatcherService(Scanner, Settings);
            CatchUp = new WatchedFolderCatchUpService(Db, Scanner, () => _scanActive);
            CatchUp.Started += n => Application.Current.Dispatcher.InvokeAsync(() =>
                StatusBarText = L.F("監視フォルダーに増えた動画 {0}を足しています…", L.Videos(n)));
            CatchUp.Registered += _ => Application.Current.Dispatcher.InvokeAsync(ReflectCatchUpThrottled);
            CatchUp.Finished += (added, _) => Application.Current.Dispatcher.InvokeAsync(() =>
            {
                StatusBarText = added > 0
                    ? L.F("監視フォルダーから {0}を足しました", L.Videos(added))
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
                    : L.F("場面の画像を作っています（{0}枚）：{1:N0} / {2:N0} 本", frames, done, total);
                if (total > 0 && done >= total) StatusBarText = L.T("場面の画像を作り終えました");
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
                    StatusBarText = L.F("自動登録完了: {0}", Path.GetFileName(filePath));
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
            await MigrateAddedFoldersAsync();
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

        private string WatchingStatusText() => L.F("{0}（監視中: {1}）", L.Videos(Search.Pager.Total), L.Folders(Settings.Current.WatchedFolders.Count));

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
            StatusBarText = L.F("場面の画像を {0} 枚で作り直します（裏で少しずつ進みます。終わるまでは今の画像を使います）", newCount);
        }

        public void TrySaveSettings()
        {
            try { Settings.Save(); }
            catch (Exception ex) { StatusBarText = L.F("設定を保存できませんでした: {0}", ex.Message); }
        }

        // ===== 統計 =====

        public async Task ShowLibraryStatisticsAsync()
        {
            try
            {
                var stats = await Db.GetLibraryStatisticsAsync();
                string message = L.F("登録動画数（いらないを除く）: {0:N0} 件\nまだ見ていない: {1:N0} 件\n見た: {2:N0} 件\nあとで: {3:N0} 件\nお気に入り: {4:N0} 件\n再生履歴あり: {5:N0} 件\n総再生回数: {6:N0} 回", stats.Total, stats.Unwatched, stats.Watched, stats.Planned, stats.Favorites, stats.Played, stats.PlayCount);
                MessageBox.Show(message, L.T("ENJOYPC MOVIES - ライブラリ統計"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(L.F("統計情報を取得できませんでした。\n{0}", ex.Message), L.T("ライブラリ統計"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>設定の「メンテナンス」に出す、ライブラリの 1 行のまとめ。</summary>
        public async Task<string> GetLibrarySummaryTextAsync()
        {
            try
            {
                var stats = await Db.GetLibraryStatisticsAsync();
                return L.F("動画 {0:N0} 件  |  再生 {1:N0} 回  |  履歴あり {2:N0} 件", stats.Total, stats.PlayCount, stats.Played);
            }
            catch
            {
                return L.T("ライブラリ統計を取得できません");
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
            StatusBarText = L.T("バックアップからライブラリを復元しました");
        }

        /// <summary>左の「動画のフォルダー」に出すもの＝登録したフォルダーと監視フォルダーを合わせたもの（今あるフォルダーだけ）。</summary>
        public void RefreshRegisteredFolders()
        {
            RegisteredFolders.Clear();
            foreach (string folder in FolderList.Merge(Settings.Current.AddedFolders, Settings.Current.WatchedFolders).Where(Directory.Exists))
                RegisteredFolders.Add(folder);
        }

        /// <summary>監視フォルダーか（左の欄の目の印）。</summary>
        public bool IsWatched(string folder) => Settings.Current.WatchedFolders.Any(w => FolderList.Same(w, folder));

        /// <summary>
        /// 1.1.0 より前の設定には「登録したフォルダー」が無いので、監視フォルダーと、一覧の動画の場所から作る（1 回だけ）。
        /// 監視していないフォルダーも、左の欄に出るようにするため。
        /// </summary>
        private async Task MigrateAddedFoldersAsync()
        {
            if (Settings.Current.AddedFolders != null) return;
            List<string> paths;
            try { paths = await Db.GetAllVideoPathsAsync(); }
            catch (Exception ex)
            {
                AppLog.Write($"[folders] 登録したフォルダーを作れませんでした（次の起動でもう一度）: {ex.Message}");
                return;
            }
            Settings.Current.AddedFolders = FolderList.TopFolders(Settings.Current.WatchedFolders, paths);
            Settings.Save();
        }

        /// <summary>登録したフォルダーとして覚える（左の欄に出す）。</summary>
        private void RememberAddedFolder(string folder)
        {
            string? clean = FolderList.Clean(folder);
            if (clean == null) return;
            var added = Settings.Current.AddedFolders ??= new List<string>();
            if (added.Any(f => FolderList.Same(f, clean))) return;
            added.Add(clean);
            Settings.Save();
            RefreshRegisteredFolders();
        }

        private void AfterFolderListChanged(string status)
        {
            Settings.Save();
            RefreshRegisteredFolders();
            FolderWatcher.StartWatching();
            Search.NotifyLibraryChanged(reloadList: false);
            Sort.NotifyLibraryChanged(reloadList: false);
            StatusBarText = status;
        }

        /// <summary>監視をやめる。左の欄には、登録したフォルダーとして残る。</summary>
        public void StopWatchingFolder(string folderPath)
        {
            Settings.Current.WatchedFolders.RemoveAll(x => FolderList.Same(x, folderPath));
            RememberAddedFolder(folderPath);
            AfterFolderListChanged(L.T("監視をやめました。登録した動画と元の動画は、そのまま残ります。"));
        }

        /// <summary>監視を始める（増えた動画を自動で足す）。</summary>
        public void StartWatchingFolder(string folderPath)
        {
            string? clean = FolderList.Clean(folderPath);
            if (clean == null || IsWatched(clean)) return;
            Settings.Current.WatchedFolders.Add(clean);
            AfterFolderListChanged(L.T("監視を始めました。このフォルダーに増えた動画は、自動で足します。"));
        }

        /// <summary>左の欄から外す（監視もやめる）。登録した動画は消さないので、「すべて」から見られる。</summary>
        public void RemoveFolderFromList(string folderPath)
        {
            Settings.Current.WatchedFolders.RemoveAll(x => FolderList.Same(x, folderPath));
            Settings.Current.AddedFolders?.RemoveAll(x => FolderList.Same(x, folderPath));
            AfterFolderListChanged(L.T("一覧から外しました。登録した動画と元の動画は、そのまま残ります（「すべて」から見られます）。"));
        }

        // ===== スキャン =====

        [RelayCommand]
        private async Task ImportFolderAsync()
        {
            var dialog = new OpenFolderDialog { Title = L.T("動画フォルダーを選択してください") };
            if (dialog.ShowDialog() != true) return;
            if (!ConfirmBroadFolder(dialog.FolderName)) return;
            await ScanFolderAsync(dialog.FolderName, offerWatch: true);
        }

        /// <summary>
        /// ドライブのいちばん上・Windows・Program Files・ユーザーのフォルダーそのものは、中まで全部を調べて時間がかかるので、本当に登録するか聞く。
        /// 初めの選択は「いいえ」。そうでないフォルダーは聞かずに true。
        /// </summary>
        private static bool ConfirmBroadFolder(string folder)
        {
            if (!BroadFolderGuard.IsBroad(folder)) return true;
            return MessageBox.Show(
                L.F("「{0}」は、とても大きな場所です。\n\n登録すると、中のフォルダーまで全部を調べるので、時間がかかります。元の動画は変えません。\n\n本当に登録しますか？", folder),
                L.T("大きな場所の登録"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        // 窓に落としたフォルダーの登録が動いているあいだ true（続けて落としても二重に動かさない）。
        // ScanFolderAsync の IsBusy は 1 つのフォルダーごとに入り切りするので、いくつものフォルダーを順に登録するあいだは、これで守る。
        private bool _dropImporting;

        /// <summary>登録してあるフォルダを、もう一度スキャンする（新しい動画だけが登録される）。</summary>
        public async Task RescanFolderAsync(string folder)
        {
            if (IsBusy) { StatusBarText = L.T("いま別の処理をしています。終わってからもう一度試してください。"); return; }
            if (!Directory.Exists(folder))
            {
                StatusBarText = L.T("そのフォルダーは今は見つかりません（ドライブが外れていないか確かめてください）。");
                return;
            }
            await ScanFolderAsync(folder, offerWatch: false);
        }

        /// <summary>
        /// エクスプローラーから窓（サーチ・仕分けのどこでも）に落としたフォルダーを、「＋」と同じ流れで登録する。
        /// すぐに仕分けの画面へ切り替え、落としたフォルダー（いくつもなら「未仕分け」）を見せる。
        /// いくつものフォルダーは 1 つずつ順に登録する。動画のファイルだけのときは、フォルダーを落とすよう案内する。
        /// </summary>
        public async Task ImportDroppedAsync(IReadOnlyList<string> paths)
        {
            var folders = paths
                .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
                .Select(p => Path.GetFullPath(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (folders.Count == 0)
            {
                StatusBarText = L.T("動画を登録するときは、動画のファイルではなく、動画の入ったフォルダーを窓に落としてください。");
                return;
            }
            if (IsBusy || _dropImporting)
            {
                StatusBarText = L.T("いま別の処理をしています。終わってから、もう一度フォルダーを落としてください。");
                return;
            }

            _dropImporting = true;   // 見たすぐあとに立てる（下の確認や画面の切り替えで待つあいだに、続けて落とされても入らない）
            try
            {
                // 大きな場所は聞く。「いいえ」のものは外す。
                folders = folders.Where(ConfirmBroadFolder).ToList();
                if (folders.Count == 0) return;

                // 先に場所を決めてから画面を切り替える（切り替えのときの読み込みで、落としたフォルダーを出すため）。
                await Sort.ShowDroppedAsync(folders.Count == 1 ? folders[0] : null);
                IsSortScreen = true;

                foreach (string folder in folders)
                {
                    if (!await ScanFolderAsync(folder, offerWatch: true)) break; // 中断されたら、残りのフォルダーも止める
                }
            }
            finally { _dropImporting = false; }
        }

        /// <returns>最後までスキャンできたら true（中断・エラーのときは false）。</returns>
        private async Task<bool> ScanFolderAsync(string folder, bool offerWatch)
        {
            IsBusy = true;
            IsScanning = true;
            _scanActive = true;
            bool scanCompleted = false;
            bool scanCancelled = false;
            ScanProgressValue = 0;
            ScanProgressText = L.T("動画のファイルを探しています…");
            ScanBadgeText = L.T("登録中");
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
                scanCancelled = true;
                StatusBarText = L.T("動画の登録を中断しました。ここまでに登録した動画は残っています。同じフォルダーをもう一度登録すると、残りを登録します。");
            }
            catch (Exception ex)
            {
                MessageBox.Show(L.F("動画の登録中にエラーが起きました。\n{0}", ex.Message), L.T("動画の登録のエラー"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                IsBusy = false;
                IsScanning = false;
                IsScanPaused = false;
                _scanActive = false;
                ScanBadgeText = "";
            }

            // 登録したフォルダーとして覚える（監視しなくても、左の「動画のフォルダー」に出す）。
            // 中断したときも、そこまでの動画は登録されているので覚える。エラーのときは覚えない。
            if (scanCompleted || scanCancelled) RememberAddedFolder(folder);

            // 先に一覧を読み直す（監視フォルダーの質問のあいだも、登録した動画が真ん中に見えるように）
            Search.NotifyLibraryChanged(reloadList: true);
            Sort.NotifyLibraryChanged(reloadList: true);

            if (offerWatch && scanCompleted && !IsWatched(folder))
            {
                var res = MessageBox.Show(
                    L.F("「{0}」を監視しますか？\n\n監視すると、このフォルダーに増えた動画を自動で足します（アプリを開いているあいだと、次に起動したとき）。\nあとから、左の「動画のフォルダー」を右クリックして変えることもできます。", folder),
                    L.T("監視フォルダー"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (res == MessageBoxResult.Yes) StartWatchingFolder(folder);
            }

            await RefreshFailedStripTextAsync();
            return scanCompleted;
        }

        [RelayCommand]
        private void PauseScan()
        {
            ScanQueue.Pause();
            IsScanPaused = true;
            ScanProgressText = L.T("一時停止中（処理中の動画が完了すると停止します）");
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
            ScanProgressText = L.T("中断しています…");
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
                StatusBarText = L.T("メモを保存しました。");
            }
            catch (Exception ex) { StatusBarText = L.F("メモを保存できませんでした: {0}", ex.Message); }
        }

        /// <summary>エクスプローラーで動画の場所を開く（見るだけ。ファイルは動かさない）。</summary>
        public void RevealInExplorer(VideoCardViewModel card)
        {
            try
            {
                if (File.Exists(card.FilePath))
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{card.FilePath}\"") { UseShellExecute = true });
                else StatusBarText = L.T("動画のファイルが見つかりません（設定の「点検と整理」のリンク修復を試してください）。");
            }
            catch (Exception ex) { StatusBarText = L.F("場所を開けませんでした: {0}", ex.Message); }
        }

        // ===== 点検・整理（設定の「メンテナンス」から使う） =====

        public async Task RepairBrokenLinksAsync()
        {
            var folders = Settings.Current.WatchedFolders.ToList();
            if (folders.Count == 0)
            {
                var dialog = new OpenFolderDialog { Title = L.T("リンク切れ再検索の対象フォルダーを選択") };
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
                StatusBarText = L.F("リンク切れを直せませんでした: {0}", ex.Message);
                MessageBox.Show(L.F("リンク切れの修復に失敗しました。\n{0}", ex.Message), L.T("リンク切れ自動修復"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            finally
            {
                IsBusy = false;
            }

            StatusBarText = L.F("リンク切れチェック完了（見つかった {0} 件、つなぎ直せた {1} 件）", broken, repaired);   // 途中の「再検索中…」を残さない
            MessageBox.Show(
                L.F("リンク修復が終わりました。\n\n見つからなかった動画：{0} 本\n自動でつなぎ直した動画：{1} 本", broken, repaired),
                L.T("リンク切れ自動修復"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            Search.NotifyLibraryChanged(reloadList: true);
            Sort.NotifyLibraryChanged(reloadList: true);
        }

        public async Task PurgeTrashAsync()
        {
            string warnMsg = L.T("「いらない」の動画について、ライブラリ登録情報とアプリ管理下の場面の画像を削除します。\n元動画ファイルはPC上に残り、物理削除されません。\n\n続行しますか？");

            if (MessageBox.Show(warnMsg, L.T("いらないの一括削除の確認"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            IsBusy = true;
            try
            {
                var deleted = await Maintenance.PurgeTrashVideosAsync(_thumbRootDir, deletePhysicalFile: false);
                // 消した動画の取り消しの記録は、戻しても何も戻らないので外す。
                Undo.RemoveEntriesForVideos(deleted);
                StatusBarText = L.F("「いらない」から {0} 件を削除しました（元動画は保持されています）", deleted.Count);
                Search.NotifyLibraryChanged(reloadList: true);
                Sort.NotifyLibraryChanged(reloadList: true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(L.F("いらないの整理に失敗しました。\n{0}", ex.Message), L.T("整理エラー"), MessageBoxButton.OK, MessageBoxImage.Warning);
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
                MessageBox.Show(L.F("一括削除した動画の記録を読めませんでした。\n{0}", ex.Message), L.T("一括削除した動画の記録"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (count == 0)
            {
                MessageBox.Show(L.T("一括削除した動画の記録はありません。"), L.T("一括削除した動画の記録"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string msg =
                L.F("一括削除した動画 {0}の記録を消します。\n消すと、次に読み込み直したときや、次の起動のときに、これらの動画がまた登録されます。\n元の動画ファイルには触れません。\n\n続けますか？", L.Videos(count));
            if (MessageBox.Show(msg, L.T("一括削除した動画の記録を消す"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            try
            {
                int cleared = await Db.ClearExcludedFilesAsync();
                StatusBarText = L.F("一括削除した動画 {0}の記録を消しました（次の読み込みで、また登録されます）", L.Videos(cleared));
            }
            catch (Exception ex)
            {
                MessageBox.Show(L.F("記録を消せませんでした。\n{0}", ex.Message), L.T("一括削除した動画の記録"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ===== 場面の画像を作れなかった動画のやり直し =====

        private async Task RefreshFailedStripTextAsync()
        {
            try
            {
                long n = await Db.CountSceneStripFailuresAsync();
                FailedStripText = n == 0
                    ? L.T("場面の画像を作れなかった動画はありません。")
                    : L.F("場面の画像を作れなかった動画：{0}（{1} 日たつと自動でもう一度試します）", L.Videos(n), DatabaseService.SceneStripRetryDays);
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
                    ? L.T("やり直す動画はありませんでした。")
                    : L.F("{0}の場面の画像を、裏でもう一度作ります。", L.Videos(cleared));
            }
            catch (Exception ex) { StatusBarText = L.F("やり直しを始められませんでした: {0}", ex.Message); }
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
