// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System.Windows;
using EnjoypcMovies.Services;

namespace EnjoypcMovies.Views
{
    /// <summary>はじめて起動したときに、1本あたりに作る場面の枚数（6 か 12）を選んでもらう。</summary>
    public partial class FirstRunWindow : Window
    {
        /// <summary>選ばれた枚数。窓を×で閉じたときは、開いたときの値（標準は 6）のまま。</summary>
        public int SelectedFrameCount { get; private set; }

        /// <summary>ボスが来たモードを使うか（初めはオフ）。</summary>
        public bool BossModeEnabled { get; private set; }

        /// <summary>ボスが来たモードで使うキー（初めは Shift）。</summary>
        public BossKey BossModeKey { get; private set; } = BossKey.Shift;

        public FirstRunWindow(int currentFrameCount)
        {
            InitializeComponent();
            DarkTitleBar.Attach(this);
            SelectedFrameCount = VideoScannerService.NormalizeFrameCount(currentFrameCount);
            SixRadio.IsChecked = SelectedFrameCount == 6;
            TwelveRadio.IsChecked = SelectedFrameCount == 12;
        }

        private void Start_Click(object sender, RoutedEventArgs e)
        {
            SelectedFrameCount = TwelveRadio.IsChecked == true ? 12 : 6;
            BossModeEnabled = BossModeCheck.IsChecked == true;
            BossModeKey = BossKeyCtrl.IsChecked == true ? BossKey.Ctrl : BossKeyAlt.IsChecked == true ? BossKey.Alt : BossKey.Shift;
            DialogResult = true;
        }
    }
}
