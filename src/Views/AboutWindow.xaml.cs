// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using EnjoypcMovies.Services;
using System.Windows;

namespace EnjoypcMovies.Views
{
    /// <summary>「情報」の画面。版・ライセンス・使っているソフトの名前を出す。通信はしないので、外の URL は開かない。</summary>
    public partial class AboutWindow : Window
    {
        // 著作者の名前（2026-12-15、ユーザーが決めた）。
        private const string Author = "enjoypclife";

        public AboutWindow()
        {
            InitializeComponent();
            DarkTitleBar.Attach(this);
            string version = Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?";
            VersionText.Text = $"版 {version}";
            AuthorText.Text = $"© 2026 {Author}";
        }

        private static string BaseDir => AppDomain.CurrentDomain.BaseDirectory;

        private void OpenNotices_Click(object sender, RoutedEventArgs e) =>
            OpenPath(Path.Combine(BaseDir, "THIRD-PARTY-NOTICES.txt"), isFolder: false, "THIRD-PARTY-NOTICES.txt");

        private void OpenLicenses_Click(object sender, RoutedEventArgs e) =>
            OpenPath(Path.Combine(BaseDir, "licenses"), isFolder: true, "licenses フォルダー");

        private void OpenPath(string path, bool isFolder, string label)
        {
            bool exists = isFolder ? Directory.Exists(path) : File.Exists(path);
            if (!exists)
            {
                NoticeStatus.Text = $"{label} が見つかりません。";
                NoticeStatus.Visibility = Visibility.Visible;
                return;
            }
            NoticeStatus.Visibility = Visibility.Collapsed;
            try
            {
                Process.Start(new ProcessStartInfo(isFolder ? "explorer.exe" : path, isFolder ? $"\"{path}\"" : "") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                NoticeStatus.Text = $"{label} を開けませんでした（{ex.Message}）";
                NoticeStatus.Visibility = Visibility.Visible;
            }
        }
    }
}
