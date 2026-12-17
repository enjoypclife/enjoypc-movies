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
                    $"予期しないエラーが発生しました。\n詳細は data/error.log に記録されました。\n\n{args.Exception.Message}",
                    "ENJOYPC MOVIES エラー",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                args.Handled = true;
            };
        }
    }
}
