// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EnjoypcMovies.Controls;
using EnjoypcMovies.Models;
using EnjoypcMovies.ViewModels;

namespace EnjoypcMovies.Views
{
    /// <summary>
    /// サーチ（探して見る）の画面。見た目とキー・メニューだけを持ち、状態と操作は <see cref="SearchViewModel"/> に任せる。
    /// </summary>
    public partial class SearchView : UserControl
    {
        /// <summary>再生してほしい（動画・開始秒・続きから再生の確認をするか）。</summary>
        public event Action<VideoCardViewModel, double, bool>? PlayRequested;

        public SearchView()
        {
            InitializeComponent();
            SizeChanged += (_, e) => DetailPanel.Width = NarrowWidth.Pick(e.NewSize.Width, 330, 300, 280);
            DataContextChanged += OnDataContextChanged;
        }

        private SearchViewModel? Vm => DataContext as SearchViewModel;
        private Window? Owner => Window.GetWindow(this);

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is SearchViewModel o) { o.RevealRequested -= OnRevealRequested; o.FocusTagBoxRequested -= FocusTagBox; }
            if (e.NewValue is SearchViewModel n) { n.RevealRequested += OnRevealRequested; n.FocusTagBoxRequested += FocusTagBox; }
        }

        private void OnRevealRequested(VideoCardViewModel card) => List.ScrollToCard(card);

        /// <summary>再生の窓で前後へ動いたとき、その動画が見えるところまでスクロールする。</summary>
        public void RevealCard(VideoCardViewModel card) => List.ScrollToCard(card);

        public void FocusSearchBox()
        {
            SearchBox.Focus();
            Keyboard.Focus(SearchBox);
            SearchBox.SelectAll();
        }

        /// <summary>Ctrl+T：「詳しく」を開いて、タグを付ける欄へ。</summary>
        public void FocusTagBox()
        {
            if (Vm is not { } vm) return;
            if (vm.Main.IsDetailPanelOpen == false) vm.Main.IsDetailPanelOpen = true;
            if (vm.DetailCard == null) { vm.Main.StatusBarText = "先に一覧で動画を選んでください。"; return; }
            Dispatcher.BeginInvoke(new Action(() => { NewTagBox.Focus(); Keyboard.Focus(NewTagBox); NewTagBox.SelectAll(); }),
                System.Windows.Threading.DispatcherPriority.Input);
        }

        // ===== 一覧の出来事 =====

        private void List_CardActivated(VideoCardViewModel card) => PlayRequested?.Invoke(card, 0, true);
        private void List_FrameActivated(VideoCardViewModel card, double sec) => PlayRequested?.Invoke(card, sec, false);

        private void List_LoadMoreRequested(int count)
        {
            if (Vm is { } vm && vm.Pager.HasMore && !vm.Pager.IsLoading) _ = vm.Pager.LoadMoreAsync(count);
        }

        private void List_ContextRequested(VideoCardViewModel card, double? sceneAt, FrameworkElement target)
        {
            if (Vm is not { } vm) return;
            var menu = BuildRowMenu(vm, card, sceneAt);
            menu.PlacementTarget = target;
            menu.IsOpen = true;
        }

        private void ClearSelection_Click(object sender, RoutedEventArgs e) => Vm?.ClearSelection();

        // ===== 右クリックのメニュー（絵文字は使わない） =====

        private static ContextMenu NewMenu() => new()
        {
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1B, 0x24)),
            Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x30, 0x3A, 0x49)),
        };

        private static MenuItem Item(string header, Action? onClick, bool isChecked = false)
        {
            var mi = new MenuItem { Header = header, IsCheckable = false, IsChecked = isChecked };
            if (onClick != null) mi.Click += (_, _) => onClick();
            return mi;
        }

        private ContextMenu BuildRowMenu(SearchViewModel vm, VideoCardViewModel card, double? sceneAt)
        {
            var menu = NewMenu();
            var targets = vm.Selection.Ids.Select(id => vm.Pager.Find(id)).Where(c => c != null).Cast<VideoCardViewModel>().ToList();
            if (targets.Count == 0) targets.Add(card);

            if (sceneAt.HasValue)
            {
                string t = TimeSpan.FromSeconds(sceneAt.Value).ToString(sceneAt.Value >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
                menu.Items.Add(Item($"この場面（{t}）から再生", () => PlayRequested?.Invoke(card, sceneAt.Value, false)));
            }
            menu.Items.Add(Item("再生（Enter）", () => PlayRequested?.Invoke(card, 0, true)));
            menu.Items.Add(Item("場所を開く（E）", () => vm.Main.RevealInExplorer(card)));
            menu.Items.Add(new Separator());

            menu.Items.Add(Item("お気に入り（F）", () => _ = vm.ToggleFavoriteAsync(), targets.All(t => t.IsFavorite)));
            menu.Items.Add(Item("あとで（L）", () => _ = vm.ToggleLaterAsync(), targets.All(t => t.Status == WatchStatus.PlanToWatch)));
            menu.Items.Add(vm.Library == SearchLibrary.Trash
                ? Item("いらないからもどす（Del）", () => _ = vm.TrashAsync())
                : Item("いらない（Del）", () => _ = vm.TrashAsync(), targets.All(t => t.Status == WatchStatus.Trash)));
            menu.Items.Add(new Separator());

            var tags = new MenuItem { Header = "タグ" };
            foreach (var g in vm.Groups.Select(x => (Id: (long?)x.Id, x.Name)).Append((Id: (long?)null, Name: "グループなし")))
            {
                var inGroup = vm.AllTags.Where(l => l.GroupId == g.Id).ToList();
                if (inGroup.Count == 0) continue;
                var sub = new MenuItem { Header = g.Name };
                foreach (var l in inGroup)
                {
                    var label = l;
                    bool all = targets.All(t => t.HasLabel(label.Id));
                    sub.Items.Add(Item(label.Name, () => _ = vm.ToggleLabelAsync(label), all));
                }
                tags.Items.Add(sub);
            }
            menu.Items.Add(tags);
            menu.Items.Add(Item("新しいタグを付ける…（Ctrl+T）", () => vm.RequestFocusTagBox()));

            menu.Items.Add(new Separator());
            menu.Items.Add(Item("選択を解除（Esc）", () => vm.ClearSelection()));
            return menu;
        }

        // ===== 左の欄 =====

        private void Library_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is { } vm && sender is Button { CommandParameter: string name } && Enum.TryParse<SearchLibrary>(name, out var lib))
                _ = lib == SearchLibrary.All ? vm.ShowAllAsync() : vm.ShowLibraryAsync(lib);
        }

        private void Smart_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is { } vm && (sender as FrameworkElement)?.DataContext is SmartFolderNode n) _ = vm.ShowSmartFolderAsync(n);
        }

        private void Smart_RightClick(object sender, MouseButtonEventArgs e)
        {
            if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not SmartFolderNode n) return;
            var menu = NewMenu();
            menu.Items.Add(Item("開く", () => _ = vm.ShowSmartFolderAsync(n)));
            menu.Items.Add(Item("名前を変える", () =>
            {
                if (Owner is not { } owner) return;
                string? name = PromptWindow.Ask(owner, "スマートフォルダーの新しい名前を入れてください。", n.Name);
                if (!string.IsNullOrWhiteSpace(name) && name.Trim() != n.Name) _ = vm.RenameSmartFolderAsync(n, name.Trim());
            }));
            menu.Items.Add(Item("上へ", () => _ = vm.MoveSmartFolderAsync(n, -1)));
            menu.Items.Add(Item("下へ", () => _ = vm.MoveSmartFolderAsync(n, 1)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("消す（動画は消えません）", () =>
            {
                if (Owner is not { } owner) return;
                var r = MessageBox.Show(owner, $"スマートフォルダー「{n.Name}」を消します。\n保存した検索の言葉がなくなるだけで、動画は消えません。", "スマートフォルダーを消す",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (r == MessageBoxResult.OK) _ = vm.DeleteSmartFolderAsync(n);
            }));
            menu.PlacementTarget = (UIElement)sender;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void GroupHeader_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is TagGroupNode g) g.IsExpanded = !g.IsExpanded;
        }

        private void Tag_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not TagNode t) return;
            vm.ApplyTagToSearch(t.Label, Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? TagSearchMode.And : TagSearchMode.Replace);
        }

        private void Tag_RightClick(object sender, MouseButtonEventArgs e)
        {
            if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not TagNode t) return;
            var label = t.Label;
            var menu = NewMenu();
            menu.Items.Add(Item("このタグだけで探す", () => vm.ApplyTagToSearch(label, TagSearchMode.Replace)));
            menu.Items.Add(Item("いまの検索に足す（AND）", () => vm.ApplyTagToSearch(label, TagSearchMode.And)));
            menu.Items.Add(Item("OR で足す", () => vm.ApplyTagToSearch(label, TagSearchMode.Or)));
            menu.Items.Add(Item("除く", () => vm.ApplyTagToSearch(label, TagSearchMode.Not)));
            menu.PlacementTarget = (UIElement)sender;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void Folder_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is { } vm && (sender as FrameworkElement)?.DataContext is FolderNode f) _ = vm.ToggleFolderAsync(f);
        }

        // ===== 検索欄・保存 =====

        private void SaveSmart_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is not { } vm || Owner is not { } owner) return;
            if (!vm.CanSaveSmartFolder) { vm.Main.StatusBarText = "先に、探す言葉を入れてください。"; return; }
            string suggest = vm.SearchText.Trim();
            if (suggest.Length > 30) suggest = suggest[..30];
            string? name = PromptWindow.Ask(owner, "スマートフォルダーの名前を入れてください。\n今の検索の言葉を、この名前でしまいます。", suggest);
            if (!string.IsNullOrWhiteSpace(name)) _ = vm.SaveSmartFolderAsync(name.Trim());
        }

        private void LeaveTextBox() => FocusHelper.LeaveTextBox(this);   // 続けて F・L・矢印などのキーが使えるように、入力欄から出る

        private void SearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { Vm?.ReloadListAsync(); LeaveTextBox(); e.Handled = true; }
            else if (e.Key == Key.Escape) { LeaveTextBox(); e.Handled = true; }
        }

        // ===== 右の「詳しく」 =====

        private void Play_Click(object sender, RoutedEventArgs e)
        {
            if (Vm?.DetailCard is { } c) PlayRequested?.Invoke(c, 0, true);
        }

        private void Reveal_Click(object sender, RoutedEventArgs e)
        {
            if (Vm?.DetailCard is { } c) Vm.Main.RevealInExplorer(c);
        }

        private void DetailStrip_FrameClicked(object? sender, FrameClickedEventArgs e)
        {
            if (sender is FrameworkElement el && el.DataContext is VideoCardViewModel card)
            {
                PlayRequested?.Invoke(card, e.TimestampSec, false);
                e.Handled = true;
            }
        }

        private void Favorite_Click(object sender, RoutedEventArgs e) { if (Vm is { } vm) _ = vm.ToggleFavoriteAsync(); }
        private void Later_Click(object sender, RoutedEventArgs e) { if (Vm is { } vm) _ = vm.ToggleLaterAsync(); }
        private void Trash_Click(object sender, RoutedEventArgs e) { if (Vm is { } vm) _ = vm.TrashAsync(); }

        private void DetailTag_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is { } vm && (sender as FrameworkElement)?.DataContext is DetailTag t) _ = vm.ToggleLabelAsync(t.Label);
        }

        private void NewTagBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (Vm is not { } vm) return;
            if (e.Key == Key.Enter) { _ = vm.CreateTagAsync(); LeaveTextBox(); e.Handled = true; }
            else if (e.Key == Key.Escape) { vm.NewTagText = ""; LeaveTextBox(); e.Handled = true; }
        }

        private async void MemoBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (Vm is { } vm && sender is TextBox box && box.DataContext is VideoCardViewModel card)
                await vm.SaveMemoAsync(card, box.Text);
        }

        // ===== キー（MainWindow から、サーチの画面が出ているときだけ呼ばれる） =====

        /// <summary>キーを受けて、使ったら true を返す。文字の入力中は、Ctrl+F・Ctrl+T のほかは何もしない。</summary>
        public bool HandleKey(KeyEventArgs e)
        {
            if (Vm is not { } vm) return false;
            var mods = Keyboard.Modifiers;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool typing = Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem;

            if (mods == ModifierKeys.Control)
            {
                switch (key)
                {
                    case Key.F: FocusSearchBox(); return true;
                    case Key.T: vm.RequestFocusTagBox(); return true;
                    case Key.I: vm.Main.IsDetailPanelOpen = !vm.Main.IsDetailPanelOpen; return true;
                }
            }
            if (typing) return false;

            // メニューキー（または Shift+F10）：基準の動画の右クリックメニューを開く。
            if (key == Key.Apps || (mods == ModifierKeys.Shift && key == Key.F10))
            {
                if (vm.PrimaryCard is { } c)
                {
                    List.ScrollToCard(c);
                    var menu = BuildRowMenu(vm, c, null);
                    menu.PreviewKeyUp += (_, ke) => { if (ke.Key == Key.Apps) ke.Handled = true; };
                    menu.PlacementTarget = List.PlacementFor(c);
                    menu.IsOpen = true;
                }
                return true;
            }

            if (mods == ModifierKeys.Control)
            {
                switch (key)
                {
                    case Key.A: _ = vm.SelectAllAsync(); return true;
                    case Key.Z: _ = vm.UndoAsync(); return true;
                }
                return false;
            }

            if (mods is ModifierKeys.None or ModifierKeys.Shift && IsNavigationKey(key))
                return List.HandleNavigationKey(key, mods);

            if (mods != ModifierKeys.None) return false;

            switch (key)
            {
                case Key.F: _ = vm.ToggleFavoriteAsync(); return true;
                case Key.L: _ = vm.ToggleLaterAsync(); return true;
                case Key.Delete: _ = vm.TrashAsync(); return true;
                case Key.G: vm.IsGridView = !vm.IsGridView; return true;
                case Key.E: if (vm.PrimaryCard is { } p) vm.Main.RevealInExplorer(p); return true;
                case Key.Enter: if (vm.PrimaryCard is { } q) PlayRequested?.Invoke(q, 0, true); return true;
                case Key.Escape: vm.ClearSelection(); return true;
                case Key.F5: _ = vm.ReloadMetaAndListAsync(); return true;
            }
            return false;
        }

        private static bool IsNavigationKey(Key k)
            => k is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown;
    }
}
