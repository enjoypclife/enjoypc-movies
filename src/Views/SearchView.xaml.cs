// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
            // 「すべてのタグ」の一覧は、ボタンの右の端にそろえて下に出す。
            TagPopup.CustomPopupPlacementCallback = (popupSize, targetSize, _) => new[]
            {
                new CustomPopupPlacement(new Point(targetSize.Width - popupSize.Width, targetSize.Height + 4), PopupPrimaryAxis.Horizontal),
            };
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
            if (vm.DetailCard == null) { vm.Main.StatusBarText = L.T("先に一覧で動画を選んでください。"); return; }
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
                menu.Items.Add(Item(L.F("この場面（{0}）から再生", t), () => PlayRequested?.Invoke(card, sceneAt.Value, false)));
            }
            menu.Items.Add(Item(L.T("再生（Enter）"), () => PlayRequested?.Invoke(card, 0, true)));
            menu.Items.Add(Item(L.T("場所を開く（E）"), () => vm.Main.RevealInExplorer(card)));
            menu.Items.Add(new Separator());

            menu.Items.Add(Item(L.T("お気に入り（F）"), () => _ = vm.ToggleFavoriteAsync(), targets.All(t => t.IsFavorite)));
            menu.Items.Add(Item(L.T("あとで（L）"), () => _ = vm.ToggleLaterAsync(), targets.All(t => t.Status == WatchStatus.PlanToWatch)));
            menu.Items.Add(vm.Library == SearchLibrary.Trash
                ? Item(L.T("いらないからもどす（Del）"), () => _ = vm.TrashAsync())
                : Item(L.T("いらない（Del）"), () => _ = vm.TrashAsync(), targets.All(t => t.Status == WatchStatus.Trash)));
            menu.Items.Add(new Separator());

            var tags = new MenuItem { Header = L.T("タグ") };
            foreach (var g in vm.Groups.Select(x => (Id: (long?)x.Id, x.Name)).Append((Id: (long?)null, Name: L.T("グループなし"))))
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
            menu.Items.Add(Item(L.T("新しいタグを付ける…（Ctrl+T）"), () => vm.RequestFocusTagBox()));

            menu.Items.Add(new Separator());
            menu.Items.Add(Item(L.T("選択を解除（Esc）"), () => vm.ClearSelection()));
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
            menu.Items.Add(Item(L.T("開く"), () => _ = vm.ShowSmartFolderAsync(n)));
            menu.Items.Add(Item(L.T("名前を変える"), () =>
            {
                if (Owner is not { } owner) return;
                string? name = PromptWindow.Ask(owner, L.T("スマートフォルダーの新しい名前を入れてください。"), n.Name);
                if (!string.IsNullOrWhiteSpace(name) && name.Trim() != n.Name) _ = vm.RenameSmartFolderAsync(n, name.Trim());
            }));
            menu.Items.Add(Item(L.T("上へ"), () => _ = vm.MoveSmartFolderAsync(n, -1)));
            menu.Items.Add(Item(L.T("下へ"), () => _ = vm.MoveSmartFolderAsync(n, 1)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(L.T("消す（動画は消えません）"), () =>
            {
                if (Owner is not { } owner) return;
                var r = MessageBox.Show(owner, L.F("スマートフォルダー「{0}」を消します。\n保存した検索の言葉がなくなるだけで、動画は消えません。", n.Name), L.T("スマートフォルダーを消す"),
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
            menu.Items.Add(Item(L.T("このタグだけで探す"), () => vm.ApplyTagToSearch(label, TagSearchMode.Replace)));
            menu.Items.Add(Item(L.T("いまの検索に足す（AND）"), () => vm.ApplyTagToSearch(label, TagSearchMode.And)));
            menu.Items.Add(Item(L.T("OR で足す"), () => vm.ApplyTagToSearch(label, TagSearchMode.Or)));
            menu.Items.Add(Item(L.T("除く"), () => vm.ApplyTagToSearch(label, TagSearchMode.Not)));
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
            if (!vm.CanSaveSmartFolder) { vm.Main.StatusBarText = L.T("先に、探す言葉を入れてください。"); return; }
            string suggest = vm.SearchText.Trim();
            if (suggest.Length > 30) suggest = suggest[..30];
            string? name = PromptWindow.Ask(owner, L.T("スマートフォルダーの名前を入れてください。\n今の検索の言葉を、この名前でしまいます。"), suggest);
            if (!string.IsNullOrWhiteSpace(name)) _ = vm.SaveSmartFolderAsync(name.Trim());
        }

        private void LeaveTextBox() => FocusHelper.LeaveTextBox(this);   // 続けて F・L・矢印などのキーが使えるように、入力欄から出る

        private void SearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { Vm?.ReloadListAsync(); LeaveTextBox(); e.Handled = true; }
            else if (e.Key == Key.Escape) { LeaveTextBox(); e.Handled = true; }
        }

        // ===== 検索欄の下のタグ（よく使う・すべてのタグ） =====

        private bool _returnFocusToTagButton;

        /// <summary>
        /// タグのボタン・チェックボックスの印が変わった。押した（マウス・Space・読み上げソフトの切り替え）ときだけ検索欄を変える。
        /// 検索欄から印を合わせただけ（印と IsSelected が同じ）のときは何もしない。
        /// </summary>
        private void PickTag_Changed(object sender, RoutedEventArgs e)
        {
            if (Vm is not { } vm || sender is not ToggleButton { DataContext: PickTag t } b) return;
            if ((b.IsChecked == true) == t.IsSelected) return;
            vm.TogglePickTag(t);
        }

        private void ClearPickedTags_Click(object sender, RoutedEventArgs e) => Vm?.ClearPickedTags();

        private void TagPopup_Opened(object? sender, EventArgs e)
        {
            // 開いているあいだはボタンを押せなくする（外を押して閉じたとき、同じ押しでまた開かないように）。
            AllTagsButton.IsHitTestVisible = false;
            _returnFocusToTagButton = false;
            if (Vm is { } vm) vm.TagFilterText = "";
            Dispatcher.BeginInvoke(new Action(() => { TagFilterBox.Focus(); Keyboard.Focus(TagFilterBox); }),
                System.Windows.Threading.DispatcherPriority.Input);
        }

        private void TagPopup_Closed(object? sender, EventArgs e)
        {
            AllTagsButton.IsHitTestVisible = true;
            if (_returnFocusToTagButton) { AllTagsButton.Focus(); Keyboard.Focus(AllTagsButton); }
        }

        private void CloseTagPopup(bool returnFocus)
        {
            _returnFocusToTagButton = returnFocus;
            AllTagsButton.IsChecked = false;
        }

        /// <summary>一覧の中のキー：Esc で閉じて、「すべてのタグ」のボタンへもどる。</summary>
        private void TagPopup_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { CloseTagPopup(returnFocus: true); e.Handled = true; return; }
            // Space・Enter：ここで押したことにする。WPF のボタンは Space でマウスをつかんで離すため、そのままだと一覧が閉じてしまう。
            if (e.Key is Key.Space or Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (Keyboard.FocusedElement is CheckBox check) { check.IsChecked = check.IsChecked != true; e.Handled = true; return; }
                if (Keyboard.FocusedElement is Button btn && btn.IsEnabled) { btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, btn)); e.Handled = true; return; }
            }
            // ↑↓：一覧の中で前・次のタグへ（そのままだと一覧の外へ出て、一覧が閉じてしまうため）。
            if (e.Key is Key.Up or Key.Down && Keyboard.FocusedElement is CheckBox box)
            {
                box.MoveFocus(new TraversalRequest(e.Key == Key.Down ? FocusNavigationDirection.Next : FocusNavigationDirection.Previous));
                e.Handled = true;
            }
        }

        /// <summary>絞り込みの欄：↓ で一覧の最初のタグへ。Enter で最初に合うタグを選ぶ・外す。</summary>
        private void TagFilterBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Down)
            {
                TagFilterBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && Vm is { } vm && !string.IsNullOrWhiteSpace(vm.TagFilterText))
            {
                var first = vm.PickerGroups.SelectMany(g => g.Tags).FirstOrDefault(t => t.IsVisible);
                if (first != null) vm.TogglePickTag(first);
                e.Handled = true;
            }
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
            if (TagPopup.IsOpen) return false;   // 「すべてのタグ」の一覧を開いているあいだは、一覧の中のキー（Space・Tab・矢印・Esc）を使う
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
