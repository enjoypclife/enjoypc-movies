// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using EnjoypcMovies.Services;

namespace EnjoypcMovies.Views
{
    /// <summary>設定の画面の、左のメニューと「開発を支援する」「このアプリについて」。</summary>
    public partial class SettingsWindow
    {
        /// <summary>左のメニューの項目のキー（右の中身の Tag と同じ）。</summary>
        public static class Sections
        {
            public const string Thumbnails = "thumbs";
            public const string Watch = "watch";
            public const string Player = "player";
            public const string Boss = "boss";
            public const string Maintenance = "maintenance";
            public const string Backup = "backup";
            public const string Language = "language";
            public const string Support = "support";
            public const string About = "about";
        }

        // 著作者の名前（2026-12-15、ユーザーが決めた）。
        private const string Author = "enjoypclife";

        private string _section = Sections.Thumbnails;

        private void InitPages()
        {
            string version = Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?";
            VersionText.Text = L.F("版 {0}", version);
            AuthorText.Text = $"© 2026 {Author}";
            ShowSection(_section);
        }

        /// <summary>決めた項目を開く（メインの窓の「ⓘ 情報」は、「このアプリについて」を開く）。</summary>
        public void OpenSection(string key) => ShowSection(key);

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton { Tag: string key } && key != _section)
                ShowSection(key);
        }

        /// <summary>右側に、選んだ項目の中身だけを出す。左のメニューの印も合わせる。</summary>
        private void ShowSection(string key)
        {
            bool known = PageSections.Children.OfType<FrameworkElement>().Any(p => p.Tag as string == key);
            if (!known) key = Sections.Thumbnails;
            _section = key;

            foreach (var part in PageSections.Children.OfType<FrameworkElement>())
                part.Visibility = part.Tag as string == key ? Visibility.Visible : Visibility.Collapsed;

            foreach (var item in NavList.Children.OfType<RadioButton>())
            {
                if (item.Tag as string == key && item.IsChecked != true) item.IsChecked = true;
            }

            // 保存の案内は、設定を変える項目のときだけ出す。
            SaveHint.Visibility = key is Sections.Support or Sections.About ? Visibility.Collapsed : Visibility.Visible;
            PageScroll.ScrollToTop();
        }

        // ===== 下の帯・開発を支援する =====

        /// <summary>下の帯の「開発を支援する」は、設定の「開発を支援する」の項目を開く（WIDGETS と同じ）。</summary>
        private void FooterSupport_Click(object sender, RoutedEventArgs e) => ShowSection(Sections.Support);

        private void OpenSupportPage_Click(object sender, RoutedEventArgs e) => OpenLink(AppLinks.SupportUrl);

        private void Help_Click(object sender, RoutedEventArgs e) => OpenLink(AppLinks.HelpUrl);

        private void Privacy_Click(object sender, RoutedEventArgs e) => OpenLink(AppLinks.PrivacyUrl);

        private void OpenLink(string url)
        {
            if (AppLinks.OpenInBrowser(url)) return;
            MessageBox.Show(this,
                L.F("ブラウザを開けませんでした。次の住所を、ブラウザに入れて開いてください。\n\n{0}", url),
                "ENJOYPC MOVIES", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // ===== このアプリについて =====

        private static string BaseDir => AppDomain.CurrentDomain.BaseDirectory;

        private void OpenNotices_Click(object sender, RoutedEventArgs e) =>
            OpenPath(Path.Combine(BaseDir, "THIRD-PARTY-NOTICES.txt"), isFolder: false, "THIRD-PARTY-NOTICES.txt");

        private void OpenLicenses_Click(object sender, RoutedEventArgs e) =>
            OpenPath(Path.Combine(BaseDir, "licenses"), isFolder: true, L.T("licenses フォルダー"));

        private void OpenPath(string path, bool isFolder, string label)
        {
            bool exists = isFolder ? Directory.Exists(path) : File.Exists(path);
            if (!exists)
            {
                NoticeStatus.Text = L.F("{0} が見つかりません。", label);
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
                NoticeStatus.Text = L.F("{0} を開けませんでした（{1}）", label, ex.Message);
                NoticeStatus.Visibility = Visibility.Visible;
            }
        }
    }
}
