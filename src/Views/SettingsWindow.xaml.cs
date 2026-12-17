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
            Loaded += async (_, _) => await RefreshLibrarySummaryAsync();
        }

        // ===== 点検と整理 =====

        private async Task RefreshLibrarySummaryAsync()
        {
            try { LibrarySummaryText.Text = await _hooks.GetSummary(); }
            catch { LibrarySummaryText.Text = "ライブラリの数を読めませんでした。"; }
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

            SelectComboByTag(DefaultUpscaleCombo, s.DefaultUpscaleMode.ToString());
            DefaultVolumeSlider.Value = Math.Clamp(s.DefaultVolume, 0, 100);
            PreparePlayerCheck.IsChecked = s.PreparePlayerInAdvance;
            BossModeCheck.IsChecked = s.BossModeEnabled;
            BossKeyShift.IsChecked = s.BossModeKey == BossKey.Shift;
            BossKeyCtrl.IsChecked = s.BossModeKey == BossKey.Ctrl;
            BossKeyAlt.IsChecked = s.BossModeKey == BossKey.Alt;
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

                string oldest = summary.OldestUtc?.ToLocalTime().ToString("yyyy/MM/dd HH:mm") ?? "なし";
                string newest = summary.NewestUtc?.ToLocalTime().ToString("yyyy/MM/dd HH:mm") ?? "なし";
                BackupStatusText.Text = $"バックアップ {summary.Count}件 / 合計 {FormatBytes(summary.TotalBytes)} / 保護対象 {summary.ProtectedCount}件 / 最古 {oldest} / 最新 {newest}。\nこの確認は読み取り専用です。自動削除・世代整理は行っていません。";
                MessageBox.Show(BackupStatusText.Text, "バックアップ容量", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                BackupStatusText.Text = $"バックアップ容量の確認に失敗しました: {ex.Message}";
                MessageBox.Show(BackupStatusText.Text, "容量確認エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void CreateBackup_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                BackupStatusText.Text = "バックアップを作成しています...";
                string path = await _maintenance.CreateManualBackupAsync();
                RefreshBackupList();
                BackupStatusText.Text = $"バックアップを作成・検証しました: {path}";
            }
            catch (Exception ex)
            {
                BackupStatusText.Text = $"バックアップ作成失敗: {ex.Message}";
                MessageBox.Show(BackupStatusText.Text, "バックアップエラー", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void ValidateCurrentDatabase_Click(object sender, RoutedEventArgs e)
        {
            BackupStatusText.Text = "現在のライブラリデータベースを検査しています...";
            var result = await _maintenance.ValidateCurrentDatabaseAsync();
            BackupStatusText.Text = (result.IsValid ? "現在のデータベースは正常です: " : "現在のデータベースに問題があります: ") + result.Message;
            MessageBox.Show(BackupStatusText.Text, "現在のデータベース整合性検査", MessageBoxButton.OK,
                result.IsValid ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        private async void AuditThumbnails_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                BackupStatusText.Text = "場面の画像とデータベースの参照関係を読み取り専用で検査しています...";
                var result = await _maintenance.AuditThumbnailIntegrityAsync();
                BackupStatusText.Text = result.details;
                MessageBox.Show(result.details, "場面の画像の整合性検査", MessageBoxButton.OK,
                    result.missingFiles == 0 && result.unsafePaths == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                BackupStatusText.Text = $"場面の画像の検査に失敗しました: {ex.Message}";
                MessageBox.Show(BackupStatusText.Text, "検査エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void RegenerateMissingThumbnails_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy())
            {
                MessageBox.Show("動画スキャンまたはフォルダー監視の処理中は実行できません。処理完了後に再試行してください。",
                    "実行できません", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var confirm = MessageBox.Show(
                "データベースに登録されている場面の画像のうち、実ファイルが欠けているものだけを作り直します。今ある場面の画像、元動画、データベースの分類・視聴情報は変更しません。続行しますか？",
                "欠けた場面の画像の作り直し", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                BackupStatusText.Text = "欠けた場面の画像を作り直しています...";
                var progress = new Progress<string>(message => BackupStatusText.Text = message);
                var result = await _scanner.RegenerateMissingThumbnailsAsync(_settingsService.Current.ThumbnailCount, progress);
                await _reloadLibrary();
                BackupStatusText.Text = $"場面の画像の作り直し完了：対象 {result.candidates}件 / 再生成 {result.repaired}件 / スキップ {result.skipped}件 / 失敗 {result.failed}件。";
                MessageBox.Show(BackupStatusText.Text, "場面の画像の作り直し", MessageBoxButton.OK,
                    result.failed == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                BackupStatusText.Text = $"場面の画像の作り直しに失敗しました: {ex.Message}";
                MessageBox.Show(BackupStatusText.Text, "再生成エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async void ValidateBackup_Click(object sender, RoutedEventArgs e)
        {
            if (BackupFilesList.SelectedItem is not string selectedPath)
            {
                MessageBox.Show("検査するバックアップを選択してください。", "確認", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            BackupStatusText.Text = "整合性を検査しています...";
            var result = await _maintenance.ValidateBackupAsync(selectedPath);
            BackupStatusText.Text = (result.IsValid ? "検査成功: " : "検査失敗: ") + result.Message;
            MessageBox.Show(BackupStatusText.Text, "バックアップ整合性検査", MessageBoxButton.OK,
                result.IsValid ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
        {
            if (BackupFilesList.SelectedItem is not string selectedPath)
            {
                MessageBox.Show("復元するバックアップを選択してください。", "確認", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_isBusy())
            {
                MessageBox.Show("動画スキャンまたはフォルダー監視の処理中は復元できません。処理完了後に再試行してください。",
                    "復元できません", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var confirm = MessageBox.Show(
                $"選択したバックアップで現在の動画ライブラリデータベースを復元します。\n\n{selectedPath}\n\n復元前のデータベースは自動的に別ファイルへバックアップされます。復元後は現在の登録・分類・視聴状態がバックアップ時点に戻ります。元動画ファイルには触れません。\n\n続行しますか？",
                "データベース復元の最終確認", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            _stopWatching();
            try
            {
                await _prepareRestore();
                if (_isBusy())
                    throw new InvalidOperationException("フォルダー監視による登録処理がまだ終了していません。少し待ってから再試行してください。");

                BackupStatusText.Text = "復元前バックアップ・復元・整合性検査を実行しています...";
                string safetyBackup = await _maintenance.RestoreFromBackupAsync(selectedPath);
                await _reloadLibrary();
                BackupStatusText.Text = $"復元完了。復元前バックアップ: {safetyBackup}";
                MessageBox.Show(BackupStatusText.Text, "復元完了", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                BackupStatusText.Text = $"復元失敗: {ex.Message}";
                MessageBox.Show(BackupStatusText.Text, "復元エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _startWatching();
                RefreshBackupList();
            }
        }


        private void AddFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { Title = "自動監視する動画フォルダーを選択" };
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
                Title = "外部プレイヤーの実行ファイルを選択",
                Filter = "実行ファイル (*.exe)|*.exe|すべてのファイル (*.*)|*.*"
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
                "設定を初めの状態に戻しますか？（監視フォルダー一覧はクリアされます）",
                "確認",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                LoadFromSettings(new AppSettings());
            }
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            var s = _settingsService.Current;

            if (ThumbnailCountCombo.SelectedItem is ComboBoxItem tItem && int.TryParse(tItem.Tag?.ToString(), out int tCount))
                s.ThumbnailCount = tCount;

            if (ConcurrencyCombo.SelectedItem is ComboBoxItem cItem && int.TryParse(cItem.Tag?.ToString(), out int cCount))
                s.ScanConcurrency = cCount;

            s.AutoWatchOnStartup = AutoWatchCheck.IsChecked == true;
            s.WatchedFolders = _folders.ToList();

            s.UseInternalPlayer = UseInternalPlayerRadio.IsChecked == true;
            s.ExternalPlayerPath = ExternalPlayerPathBox.Text.Trim();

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
