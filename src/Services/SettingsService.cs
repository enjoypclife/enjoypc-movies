// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EnjoypcMovies.Services
{
    public class AppSettings
    {
        /// <summary>1本あたりに作る場面の枚数（6＝標準 か 12）。変えると裏で帯の画像を作り直す。</summary>
        public int ThumbnailCount { get; set; } = 6;
        /// <summary>最初のセットアップ（作る枚数の選択）を済ませたか。</summary>
        public bool FirstRunCompleted { get; set; } = false;
        /// <summary>一覧に出す場面の枚数（1・3・6、12枚で作ったときは 12 も）。</summary>
        public int DisplaySceneCount { get; set; } = 6;
        /// <summary>サーチ画面の右の操作欄を出しているか（最初は隠す）。</summary>
        public bool ShowDetailPanel { get; set; } = false;
        /// <summary>仕分けの画面の一覧：true＝格子、false＝行。</summary>
        public bool SortGridView { get; set; } = true;
        /// <summary>仕分けの画面の格子の大きさ：0＝小、1＝中、2＝大。</summary>
        public int SortTileSize { get; set; } = 1;
        /// <summary>サーチの画面の一覧：true＝格子、false＝行。</summary>
        public bool SearchGridView { get; set; } = false;
        /// <summary>サーチの画面の格子の大きさ：0＝小、1＝中、2＝大。</summary>
        public int SearchTileSize { get; set; } = 1;

        // メインの窓の位置と大きさ（NaN＝まだ覚えていない）。画面の外に出る値は起動時に無視する。
        public double MainWindowLeft { get; set; } = double.NaN;
        public double MainWindowTop { get; set; } = double.NaN;
        // 再生の窓の位置（大きさは FloatingPlayerWidth / Height）。
        public double PlayerWindowLeft { get; set; } = double.NaN;
        public double PlayerWindowTop { get; set; } = double.NaN;
        public bool PlayerWindowMaximized { get; set; } = false;
        public int ScanConcurrency { get; set; } = 4;

        public List<string> WatchedFolders { get; set; } = new();
        public bool AutoWatchOnStartup { get; set; } = true;

        public bool UseInternalPlayer { get; set; } = true;
        public string ExternalPlayerPath { get; set; } = "";
        public UpscaleMode DefaultUpscaleMode { get; set; } = UpscaleMode.Sharpness;
        public int DefaultVolume { get; set; } = 80;
        /// <summary>起動して一覧が出たあと、手が空いたら再生の窓を隠したまま作り、mpv を準備しておく。初めはオン。</summary>
        public bool PreparePlayerInAdvance { get; set; } = true;
        /// <summary>ボスが来たモード（Shift を 2 回すばやく押すと窓を隠す）。初めはオフ。</summary>
        public bool BossModeEnabled { get; set; } = false;
        /// <summary>ボスが来たモードで 2 回すばやく押すキー（Shift・Ctrl・Alt。左右どちらでもよい）。初めは Shift。</summary>
        public BossKey BossModeKey { get; set; } = BossKey.Shift;

        public bool DeletePhysicalFileOnPurge { get; set; } = false;

        // メインの窓の大きさ（名前は古い設定ファイルとの互換のため「Workspace」のまま）。
        public double WorkspaceWindowWidth { get; set; } = 1540;
        public double WorkspaceWindowHeight { get; set; } = 900;
        public bool WorkspaceMaximized { get; set; } = false;

        // 再生の窓の通常表示サイズ
        public double FloatingPlayerWidth { get; set; } = 1280;
        public double FloatingPlayerHeight { get; set; } = 760;
    }

    public class SettingsService
    {
        private readonly string _settingsFilePath;
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            // 位置の「まだ覚えていない」を NaN で持つため、NaN を書けるようにする。
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            Converters = { new JsonStringEnumConverter() }
        };

        public AppSettings Current { get; private set; } = new();

        public SettingsService(string baseDir)
        {
            string dataDir = AppPaths.DataDir;
            Directory.CreateDirectory(dataDir);
            _settingsFilePath = Path.Combine(dataDir, "settings.json");
            Load();
        }

        public void Load()
        {
            if (!File.Exists(_settingsFilePath))
            {
                Current = new AppSettings();
                Save();
                return;
            }

            try
            {
                string json = File.ReadAllText(_settingsFilePath);
                Current = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
                // 旧設定や手編集された設定による意図しない元動画削除を防ぐ。
                Current.DeletePhysicalFileOnPurge = false;
                // 段階3b で消した古い項目（WorkspaceProfiles など）は、読むときに無視される（System.Text.Json は知らない項目を飛ばす）。
                // 次に保存するときに設定ファイルから消える。
                Current.ThumbnailCount = VideoScannerService.NormalizeFrameCount(Current.ThumbnailCount);
                Current.DisplaySceneCount = NormalizeDisplayCount(Current.DisplaySceneCount, Current.ThumbnailCount);
            }
            catch (Exception ex)
            {
                // 壊れた設定ファイルを黙って捨てず、理由を残す（次の保存で初期値に置き換わるため）。
                AppLog.Write($"設定ファイルを読めませんでした。初めの値で始めます: {ex.Message}");
                Current = new AppSettings();
            }
        }

        /// <summary>表示する枚数は、作った枚数を割り切れる 1・3・6・12 のどれか。</summary>
        public static int NormalizeDisplayCount(int display, int generated)
        {
            int[] allowed = generated >= 12 ? new[] { 1, 3, 6, 12 } : new[] { 1, 3, 6 };
            int best = allowed[0];
            foreach (int a in allowed) if (a <= display) best = a;
            return best;
        }

        public void Save()
        {
            string json = JsonSerializer.Serialize(Current, JsonOptions);
            // 途中で落ちても設定ファイルが壊れないよう、一時ファイルに書いてから置き換える。
            string temp = _settingsFilePath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _settingsFilePath, overwrite: true);
        }
    }
}
