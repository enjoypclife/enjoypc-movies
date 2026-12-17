// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System.Windows;
using EnjoypcMovies.Services;

namespace EnjoypcMovies.Views
{
    /// <summary>名前を 1 つ入れてもらう小さな窓（タグ・グループの名前の変更、グループを作る）。</summary>
    public partial class PromptWindow : Window
    {
        public string Value => InputBox.Text.Trim();

        public PromptWindow(string message, string initial = "")
        {
            InitializeComponent();
            DarkTitleBar.Attach(this);
            MessageText.Text = message;
            InputBox.Text = initial;
            Loaded += (_, _) => { InputBox.Focus(); InputBox.SelectAll(); };
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (Value.Length == 0) return;
            DialogResult = true;
        }

        /// <summary>名前を聞く。キャンセル・空なら null。</summary>
        public static string? Ask(Window owner, string message, string initial = "")
        {
            var w = new PromptWindow(message, initial) { Owner = owner };
            return w.ShowDialog() == true ? w.Value : null;
        }
    }
}
