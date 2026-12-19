// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.IO;
using System.Threading.Tasks;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using EnjoypcMovies.Services;

namespace EnjoypcMovies.Views
{
    /// <summary>「点検と整理」の各ボタンが呼ぶ、アプリ本体の処理。</summary>
    public sealed record MaintenanceHooks(
        Func<Task<string>> GetSummary,
        Func<Task> ShowStatistics,
        Func<Task> RepairLinks,
        Func<Task> PurgeTrash,
        Func<Task> ClearExcluded);

    public partial class SettingsWindow : Window
    {
        private readonly SettingsService _settingsService;
        private readonly MaintenanceAndExportService _maintenance;
        private readonly VideoScannerService _scanner;
        private readonly Func<bool> _isBusy;
        private readonly Action _stopWatching;
        private readonly Action _startWatching;
        private readonly Func<Task> _prepareRestore;
        private readonly Func<Task> _reloadLibrary;
        private readonly MaintenanceHooks _hooks;
        private readonly ObservableCollection<string> _folders = new();

        public SettingsWindow(SettingsService settingsService, MaintenanceAndExportService maintenance, VideoScannerService scanner,
            Func<bool> isBusy, Action stopWatching, Action startWatching, Func<Task> prepareRestore, Func<Task> reloadLibrary,
            MaintenanceHooks hooks)
        {
            InitializeComponent();
            DarkTitleBar.Attach(this);
            _settingsService = settingsService;
            _maintenance = maintenance;
            _scanner = scanner;
            _isBusy = isBusy;
            _stopWatching = stopWatching;
            _startWatching = startWatching;
            _prepareRestore = prepareRestore;
            _reloadLibrary = reloadLibrary;
            _hooks = hooks;
            WatchedFoldersList.ItemsSource = _folders;
            LoadFromSettings(_settingsService.Current);
            RefreshBackupList();
            InitPages();
            Loaded += async (_, _) => await RefreshLibrarySummaryAsync();
        }

        // ===== 点検と整理 =====

        private async Task RefreshLibrarySummaryAsync()
        {
            try { LibrarySummaryText.Text = await _hooks.GetSummary(); }
            catch { LibrarySummaryText.Text = L.T("ライブラリの数を読めませんでした。"); }
        }

        private async void LibraryStatistics_Click(object sender, RoutedEventArgs e) => await _hooks.ShowStatistics();

        private async void RepairLinks_Click(object sender, RoutedEventArgs e)
        {
            await _hooks.RepairLinks();
            await RefreshLibrarySummaryAsync();
        }

        private async void PurgeTrash_Click(object sender, RoutedEventArgs e)
        {
            await _hooks.PurgeTrash();
            await RefreshLibrarySummaryAsync();
        }

        private async void ClearExcluded_Click(object sender, RoutedEventArgs e) => await _hooks.ClearExcluded();

        private void LoadFromSettings(AppSettings s)
        {
            SelectComboByTag(ThumbnailCountCombo, s.ThumbnailCount.ToString());
            SelectComboByTag(ConcurrencyCombo, s.ScanConcurrency.ToString());

            AutoWatchCheck.IsChecked = s.AutoWatchOnStartup;
            _folders.Clear();
            foreach (var f in s.WatchedFolders)
            {
                _folders.Add(f);
            }

            UseInternalPlayerRadio.IsChecked = s.UseInternalPlayer;
            UseExternalPlayerRadio.IsChecked = !s.UseInternalPlayer;
            ExternalPlayerPathBox.Text = s.ExternalPlayerPath;

            SelectComboByTag(UpscaleStartCombo, s.UpscaleStart.ToString());
            SelectComboByTag(DefaultUpscaleCombo, s.DefaultUpscaleMode.ToString());
            DefaultVolumeSlider.Value = Math.Clamp(s.DefaultVolume, 0, 100);
            PreparePlayerCheck.IsChecked = s.PreparePlayerInAdvance;
            BossModeCheck.IsChecked = s.BossModeEnabled;
            BossKeyShift.IsChecked = s.BossModeKey == BossKey.Shift;
            BossKeyCtrl.IsChecked = s.BossModeKey == BossKey.Ctrl;
            BossKeyAlt.IsChecked = s.BossModeKey == BossKey.Alt;
            SelectComboByTag(LanguageCombo, s.Language is "ja" or "en" ? s.Language : "auto");
        }

        private static void SelectComboByTag(ComboBox combo, string tagValue)
        {
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), tagValue, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }


        private void RefreshBackupList()
        {
            BackupFilesList.ItemsSource = _maintenance.GetBackupFiles();
        }

        private void RefreshBackups_Click(object sender, RoutedEventArgs e) => RefreshBackupList();

        private void BackupStorageSummary_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var summary = _maintenance.GetBackupStorageSummary();
                static string FormatBytes(long bytes)
                {
                    string[] units = { "B", "KB", "MB", "GB", "TB" };
                    double value = bytes;
                    int unit = 0;
                    while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
                    return $"{value:0.##} {units[unit]}";
                }

                string oldest = summary.OldestUtc?.ToLocalTime().ToString("yyyy/MM/dd HH:mm") ?? L.T("なし");
                string newest = summary.NewestUtc?.ToLocalTime().ToString("yyyy/MM/dd HH:mm") ?? L.T("なし");
                BackupStatusText.Text = L.F("バックアップ {0}件 / 合計 {1} / 保護対象 {2}件 / 最古 {3} / 最新 {4}。\nこの確認は読み取り専用です。自動削除・世代整理は行っていません。", summary.Count, FormatBytes(summary.TotalBytes), summary.ProtectedCount, oldest, newest);
                MessageBox.Show(BackupStatusText.Text, L.T("バックアップ容量"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                BackupStatusText.Text = L.F("バックアップ容量の確認に失敗しました: {0}", ex.Message);
                MessageBox.Show(BackupStatusText.Text, L.T("容量確認エラー"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void CreateBackup_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                BackupStatusText.Text = L.T("バックアップを作成しています...");
                string path = await _maintenance.CreateManualBackupAsync();
                RefreshBackupList();
                BackupStatusText.Text = L.F("バックアップを作成・検証しました: {0}", path);
            }
            catch (Exception ex)
            {
                BackupStatusText.Text = L.F("バックアップ作成失敗: {0}", ex.Message);
                MessageBox.Show(BackupStatusText.Text, L.T("バックアップエラー"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void ValidateCurrentDatabase_Click(object sender, RoutedEventArgs e)
        {
            MaintenanceStatusText.Text = L.T("現在のライブラリデータベースを検査しています...");
            var result = await _maintenance.ValidateCurrentDatabaseAsync();
            MaintenanceStatusText.Text = (result.IsValid ? L.T("現在のデータベースは正常です: ") : L.T("現在のデータベースに問題があります: ")) + result.Message;
            MessageBox.Show(MaintenanceStatusText.Text, L.T("現在のデータベース整合性検査"), MessageBoxButton.OK,
                result.IsValid ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        private async void AuditThumbnails_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                MaintenanceStatusText.Text = L.T("場面の画像とデータベースの参照関係を読み取り専用で検査しています...");
                var result = await _maintenance.AuditThumbnailIntegrityAsync();
                MaintenanceStatusText.Text = result.details;
                MessageBox.Show(result.details, L.T("場面の画像の整合性検査"), MessageBoxButton.OK,
                    result.missingFiles == 0 && result.unsafePaths == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                MaintenanceStatusText.Text = L.F("場面の画像の検査に失敗しました: {0}", ex.Message);
                MessageBox.Show(MaintenanceStatusText.Text, L.T("検査エラー"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void RegenerateMissingThumbnails_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy())
            {
                MessageBox.Show(L.T("動画の登録中や、監視フォルダーの動画を足している間は実行できません。終わってから、もう一度試してください。"),
                    L.T("実行できません"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var confirm = MessageBox.Show(
                L.T("データベースに登録されている場面の画像のうち、実ファイルが欠けているものだけを作り直します。今ある場面の画像、元動画、データベースの分類・視聴情報は変更しません。続行しますか？"),
                L.T("欠けた場面の画像の作り直し"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                MaintenanceStatusText.Text = L.T("欠けた場面の画像を作り直しています...");
                var progress = new Progress<string>(message => MaintenanceStatusText.Text = message);
                var result = await _scanner.RegenerateMissingThumbnailsAsync(_settingsService.Current.ThumbnailCount, progress);
                await _reloadLibrary();
                MaintenanceStatusText.Text = L.F("場面の画像の作り直しが終わりました：対象 {0}本 / 作り直し {1}本 / 作らなかった {2}本 / 失敗 {3}本。", result.candidates, result.repaired, result.skipped, result.failed);
                MessageBox.Show(MaintenanceStatusText.Text, L.T("場面の画像の作り直し"), MessageBoxButton.OK,
                    result.failed == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                MaintenanceStatusText.Text = L.F("場面の画像の作り直しに失敗しました: {0}", ex.Message);
                MessageBox.Show(MaintenanceStatusText.Text, L.T("再生成エラー"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void ValidateBackup_Click(object sender, RoutedEventArgs e)
        {
            if (BackupFilesList.SelectedItem is not string selectedPath)
            {
                MessageBox.Show(L.T("検査するバックアップを選択してください。"), L.T("確認"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            BackupStatusText.Text = L.T("整合性を検査しています...");
            var result = await _maintenance.ValidateBackupAsync(selectedPath);
            BackupStatusText.Text = (result.IsValid ? L.T("検査成功: ") : L.T("検査失敗: ")) + result.Message;
            MessageBox.Show(BackupStatusText.Text, L.T("バックアップ整合性検査"), MessageBoxButton.OK,
                result.IsValid ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
        {
            if (BackupFilesList.SelectedItem is not string selectedPath)
            {
                MessageBox.Show(L.T("復元するバックアップを選択してください。"), L.T("確認"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_isBusy())
            {
                MessageBox.Show(L.T("動画の登録中や、監視フォルダーの動画を足している間は復元できません。終わってから、もう一度試してください。"),
                    L.T("復元できません"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var confirm = MessageBox.Show(
                L.F("選択したバックアップで現在の動画ライブラリデータベースを復元します。\n\n{0}\n\n復元前のデータベースは自動的に別ファイルへバックアップされます。復元後は現在の登録・分類・視聴状態がバックアップ時点に戻ります。元動画ファイルには触れません。\n\n続行しますか？", selectedPath),
                L.T("データベース復元の最終確認"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            _stopWatching();
            try
            {
                await _prepareRestore();
                if (_isBusy())
                    throw new InvalidOperationException(L.T("監視フォルダーの動画を足している途中です。少し待ってから、もう一度試してください。"));

                BackupStatusText.Text = L.T("復元前バックアップ・復元・整合性検査を実行しています...");
                string safetyBackup = await _maintenance.RestoreFromBackupAsync(selectedPath);
                await _reloadLibrary();
                BackupStatusText.Text = L.F("復元完了。復元前バックアップ: {0}", safetyBackup);
                MessageBox.Show(BackupStatusText.Text, L.T("復元完了"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                BackupStatusText.Text = L.F("復元失敗: {0}", ex.Message);
                MessageBox.Show(BackupStatusText.Text, L.T("復元エラー"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _startWatching();
                RefreshBackupList();
            }
        }


        private void AddFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { Title = L.T("自動監視する動画フォルダーを選択") };
            if (dialog.ShowDialog() == true && !_folders.Contains(dialog.FolderName, StringComparer.OrdinalIgnoreCase))
            {
                _folders.Add(dialog.FolderName);
            }
        }

        private void RemoveFolder_Click(object sender, RoutedEventArgs e)
        {
            if (WatchedFoldersList.SelectedItem is string selected)
            {
                _folders.Remove(selected);
            }
        }

        private void BrowseExternalPlayer_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = L.T("外部プレイヤーの実行ファイルを選択"),
                Filter = L.T("実行ファイル (*.exe)|*.exe|すべてのファイル (*.*)|*.*")
            };
            if (dialog.ShowDialog() == true)
            {
                ExternalPlayerPathBox.Text = dialog.FileName;
                UseExternalPlayerRadio.IsChecked = true;
            }
        }

        private void ResetDefaults_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show(
                L.T("設定を初めの状態に戻しますか？（監視フォルダー一覧はクリアされます）"),
                L.T("確認"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                LoadFromSettings(new AppSettings());
            }
        }

        /// <summary>言語を変えて保存したとき true。呼んだ側（メインの窓）が、アプリを起動し直す。</summary>
        public bool LanguageChanged { get; private set; }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            var s = _settingsService.Current;

            // 言語は、起動のときに決まる。変えたときは、起動し直してよいか先に確かめる（「いいえ」なら何も保存しない）。
            string newLang = (LanguageCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
            string oldLang = s.Language is "ja" or "en" ? s.Language : "auto";
            bool languageChanged = newLang != oldLang;
            if (languageChanged && MessageBox.Show(this,
                    L.T("言語を変えました。アプリを起動し直します。よろしいですか？"), "言語（Language）",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            s.Language = newLang;

            if (ThumbnailCountCombo.SelectedItem is ComboBoxItem tItem && int.TryParse(tItem.Tag?.ToString(), out int tCount))
                s.ThumbnailCount = tCount;

            if (ConcurrencyCombo.SelectedItem is ComboBoxItem cItem && int.TryParse(cItem.Tag?.ToString(), out int cCount))
                s.ScanConcurrency = cCount;

            s.AutoWatchOnStartup = AutoWatchCheck.IsChecked == true;
            s.WatchedFolders = _folders.ToList();

            s.UseInternalPlayer = UseInternalPlayerRadio.IsChecked == true;
            s.ExternalPlayerPath = ExternalPlayerPathBox.Text.Trim();

            if (UpscaleStartCombo.SelectedItem is ComboBoxItem usItem &&
                Enum.TryParse<UpscaleStartKind>(usItem.Tag?.ToString(), out var startKind))
            {
                s.UpscaleStart = startKind;
            }

            if (DefaultUpscaleCombo.SelectedItem is ComboBoxItem uItem &&
                Enum.TryParse<UpscaleMode>(uItem.Tag?.ToString(), out var mode))
            {
                s.DefaultUpscaleMode = mode;
            }

            s.DefaultVolume = (int)Math.Round(DefaultVolumeSlider.Value);
            s.PreparePlayerInAdvance = PreparePlayerCheck.IsChecked == true;
            s.BossModeEnabled = BossModeCheck.IsChecked == true;
            s.BossModeKey = BossKeyCtrl.IsChecked == true ? BossKey.Ctrl : BossKeyAlt.IsChecked == true ? BossKey.Alt : BossKey.Shift;
            BossModeService.Configure(s.BossModeKey, s.BossModeEnabled);
            // 元動画の物理削除は初期リリースでは無効化する。旧settings.jsonにtrueが残っていても無効。
            s.DeletePhysicalFileOnPurge = false;

            _settingsService.Save();
            LanguageChanged = languageChanged;
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
