// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.IO;
using System.Windows;

namespace EnjoypcMovies
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // 前のデータの確認の窓も同じ言語で出せるよう、先にいまの data の設定から言語を決める
            // （データを移したあとは、下で、もう一度決め直す）。環境変数 ENJOYPC_LANG は確かめ用で、設定より優先する。
            L.Override = Environment.GetEnvironmentVariable("ENJOYPC_LANG") is "ja" or "en" ? Environment.GetEnvironmentVariable("ENJOYPC_LANG") : null;
            L.Init(L.ReadSetting(Path.Combine(EnjoypcMovies.Services.AppPaths.DataDir, "settings.json")));

            // data を使う前（下の起動の記録も data に書く）に、前の版のデータを移すかを決める。
            if (!OfferPreviousData())
            {
                // 移せなかった。まだ窓も DB も開いていないので、ここで終える
                // （StartupUri は null にできず、Shutdown だけではメインの窓が作られてしまうため）。
                Environment.Exit(1);
                return;
            }

            // 最初の窓を作る前に、画面の言語を決める（設定ファイルから Language だけ先に読む）。
            // 環境変数 ENJOYPC_LANG（ja・en）は、確かめ用に設定より優先する。
            L.Override = Environment.GetEnvironmentVariable("ENJOYPC_LANG") is "ja" or "en" ? Environment.GetEnvironmentVariable("ENJOYPC_LANG") : null;
            L.Init(L.ReadSetting(Path.Combine(EnjoypcMovies.Services.AppPaths.DataDir, "settings.json")));

            EnjoypcMovies.Services.PerfLog.Startup("App.OnStartup");

            // 画面が描けない環境（GPU なしの VM など）や、画面を画像に写して確かめるとき用：
            // 環境変数 ENJOYPC_SOFTWARE_RENDER=1 のときだけ、画面の描画をソフトウェアにする。
            if (Environment.GetEnvironmentVariable("ENJOYPC_SOFTWARE_RENDER") == "1")
                System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

            DispatcherUnhandledException += (_, args) =>
            {
                // 裏の処理も同じファイルに書くので、1か所（AppLog）から書く。
                EnjoypcMovies.Services.AppLog.Write($"{args.Exception}{Environment.NewLine}");

                MessageBox.Show(
                    L.F("予期しないエラーが発生しました。\n詳細は data/error.log に記録されました。\n\n{0}", args.Exception.Message),
                    L.T("ENJOYPC MOVIES エラー"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                args.Handled = true;
            };
        }

        private static bool _restartRequested;

        /// <summary>アプリを終えて、同じ exe をもう一度起動する（言語を変えたとき）。</summary>
        public static void RestartApp()
        {
            _restartRequested = true;
            Current.Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            base.OnExit(e);
            if (!_restartRequested) return;
            try
            {
                var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
                System.Diagnostics.Process.Start(start)?.Dispose();
            }
            catch (Exception ex) { EnjoypcMovies.Services.AppLog.Write($"[language] 起動し直せませんでした: {ex.Message}"); }
        }

        /// <summary>
        /// 新しい版を別のフォルダーに広げて初めて起動したとき、近くの前の版の data を見つけたら、移すか聞く。
        /// 続けて起動してよいときは true。移せなかったときは、案内を出して false（アプリを閉じる。何も変えない）。
        /// </summary>
        private static bool OfferPreviousData()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            try
            {
                // 書けない場所（Program Files など）では、データは %LOCALAPPDATA% に入り、版をまたいで同じものを使うので、聞かない。
                if (EnjoypcMovies.Services.PreviousDataMover.HasStarted(Path.Combine(baseDir, "data"))) return true;
                if (!EnjoypcMovies.Services.AppPaths.CanWrite(Path.Combine(baseDir, "data"))) return true;

                var own = typeof(App).Assembly.GetName().Version;
                if (own == null) return true;
                var found = EnjoypcMovies.Services.PreviousDataMover.FindPrevious(
                    baseDir, EnjoypcMovies.Services.PreviousDataMover.Normalize(own));
                if (found == null) return true;

                var answer = MessageBox.Show(
                    L.F("前の版の ENJOYPC MOVIES のデータが見つかりました。\n\n前の版（{0}）のデータ：\n{1}\n\nこのデータ（一覧の記録・タグ・場面の画像・設定）を、この版のフォルダーへ移して、続きから使いますか？\n\n・「はい」：移します。前の版のフォルダーは、あとで消してかまいません。\n　移したあとに前の版の exe を開くと、データが無いので、空の一覧で始まります。\n　（タスクバーなどにピン留めしているときは、この版の exe でピン留めし直してください）\n・「いいえ」：空の一覧で始めます。前の版のデータは、そのまま残ります。\n\n前の版を開いているときは、先に閉じてから「はい」を押してください。", found.Version.ToString(3), found.DataDir),
                    L.T("ENJOYPC MOVIES － 前の版のデータ"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes) return true;

                if (EnjoypcMovies.Services.PreviousDataMover.Move(found, baseDir, out string? error)
                    == EnjoypcMovies.Services.PreviousDataMover.MoveResult.Moved)
                    return true;

                MessageBox.Show(
                    L.F("データを移せませんでした。何も変えていません。\n\n前の版の ENJOYPC MOVIES を開いているときは閉じてから、もう一度この版を起動してください。\nそれでも移せないときは、README.txt の「更新のしかた」のとおり、手で data フォルダーを動かしてください。\n\nくわしく：{0}", error),
                    L.T("ENJOYPC MOVIES － 前の版のデータ"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return false;
            }
            catch (Exception ex)
            {
                // 探すところで思わぬことが起きても、ふつうに起動する（データは前の版のフォルダーに残っている）。
                System.Diagnostics.Debug.WriteLine($"OfferPreviousData: {ex.Message}");
                return true;
            }
        }
    }
}
