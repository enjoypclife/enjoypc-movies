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
    /// 仕分けの画面。見た目とキー・メニューだけを持ち、状態と操作は <see cref="SortViewModel"/> に任せる。
    /// </summary>
    public partial class SortView : UserControl
    {
        private const string LabelDragFormat = "enjoypc/label-id";

        /// <summary>再生してほしい（動画・開始秒・続きから再生の確認をするか）。</summary>
        public event Action<VideoCardViewModel, double, bool>? PlayRequested;

        private Point _dragStart;
        private PaletteSlot? _pressedSlot;

        public SortView()
        {
            InitializeComponent();
            SizeChanged += (_, e) => PaletteColumn.Width = new GridLength(NarrowWidth.Pick(e.NewSize.Width, 350, 310, 290));
            DataContextChanged += OnDataContextChanged;
        }

        private SortViewModel? Vm => DataContext as SortViewModel;
        private Window? Owner => Window.GetWindow(this);

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is SortViewModel o)
            {
                o.RevealRequested -= OnRevealRequested;
                o.FocusTagBoxRequested -= FocusTagBox;
            }
            if (e.NewValue is SortViewModel n)
            {
                n.RevealRequested += OnRevealRequested;
                n.FocusTagBoxRequested += FocusTagBox;
            }
        }

        private void OnRevealRequested(VideoCardViewModel card) => List.ScrollToCard(card);

        /// <summary>再生の窓で前後へ動いたとき、その動画が見えるところまでスクロールする。</summary>
        public void RevealCard(VideoCardViewModel card) => List.ScrollToCard(card);

        public void FocusTagBox()
        {
            Dispatcher.BeginInvoke(new Action(() => { NewTagBox.Focus(); Keyboard.Focus(NewTagBox); NewTagBox.SelectAll(); }),
                System.Windows.Threading.DispatcherPriority.Input);
        }

        // ===== 一覧の出来事 =====

        private void List_CardActivated(VideoCardViewModel card) => PlayRequested?.Invoke(card, 0, true);
        private void List_FrameActivated(VideoCardViewModel card, double sec) => PlayRequested?.Invoke(card, sec, false);

        private void List_LoadMoreRequested(int count)
        {
            if (Vm is { } vm && !vm.IsSimilarSource && vm.Pager.HasMore && !vm.Pager.IsLoading) _ = vm.Pager.LoadMoreAsync(count);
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

        private ContextMenu BuildRowMenu(SortViewModel vm, VideoCardViewModel card, double? sceneAt)
        {
            var menu = NewMenu();
            var targets = vm.Selection.Ids.Select(id => vm.FindCard(id)).Where(c => c != null).Cast<VideoCardViewModel>().ToList();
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
            menu.Items.Add(Item(L.T("いらない（Del）"), () => _ = vm.TrashAsync(), targets.All(t => t.Status == WatchStatus.Trash)));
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

        private void Unsorted_Click(object sender, RoutedEventArgs e) { if (Vm is { } vm) _ = vm.ShowUnsortedAsync(); }
        private void Later_Click(object sender, RoutedEventArgs e) { if (Vm is { } vm) _ = vm.ShowLaterAsync(); }
        private void Similar_Click(object sender, RoutedEventArgs e) { if (Vm is { } vm) _ = vm.ShowSimilarAsync(); }
        private void CancelSimilar_Click(object sender, RoutedEventArgs e) => Vm?.CancelSimilar();

        private void Suggestion_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is { } vm && (sender as FrameworkElement)?.DataContext is Services.TagSuggestion s) _ = vm.AcceptSuggestionAsync(s);
            // クリックした候補は、付けたあとの作り直しで消える。キーが窓に届くよう、フォーカスを窓に戻す。
            FocusHelper.LeaveTextBox(this);
        }

        /// <summary>「フォルダ名から付ける」：付ける前に、本数とタグの数を見せて、OK をもらう。</summary>
        private async void FolderTags_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is not { } vm || Owner is not { } owner) return;
            if (vm.IsSimilarSource) { vm.Main.StatusBarText = L.T("似た動画の画面では、フォルダー名から付けられません。未仕分けなどの一覧で使ってください。"); return; }
            var plan = await vm.PlanFolderTagsAsync();
            if (plan == null) return;
            if (plan.IsEmpty)
            {
                MessageBox.Show(owner, L.T("付けられるタグがありません。\n\n動画のあるフォルダーの名前が、今あるタグと同じ名前のときだけ付けられます（タグは勝手に作りません）。"),
                    L.T("フォルダー名から付ける"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string names = string.Join(L.Comma, plan.TagNames.Take(12)) + (plan.TagNames.Count > 12 ? L.F(" ほか {0} 件", plan.TagNames.Count - 12) : "");
            var r = MessageBox.Show(owner,
                L.F("{0}に、{1}を付けます。\n\nタグ：{2}\n\n今の一覧のすべてが対象です。Ctrl+Z で、1 回で全部戻せます。", L.Videos(plan.VideoCount), L.N(plan.TagCount, "つのタグ", "tag", "tags"), names),
                L.T("フォルダー名から付ける"), MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.OK) await vm.ApplyFolderTagsAsync(plan);
            FocusHelper.LeaveTextBox(this);   // このあとの Ctrl+Z などが、すぐ使えるように
        }

        private void Folder_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is { } vm && (sender as FrameworkElement)?.DataContext is FolderNode f) _ = vm.ShowFolderAsync(f);
        }

        private void Folder_RightClick(object sender, MouseButtonEventArgs e)
        {
            if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not FolderNode f) return;
            var menu = NewMenu();
            menu.Items.Add(Item(L.T("読み込み直す（増えた動画を足す）"), () => _ = vm.Main.RescanFolderAsync(f.Path)));
            if (f.IsWatched)
                menu.Items.Add(Item(L.T("監視をやめる（動画の登録は残ります）"), () => vm.Main.StopWatchingFolder(f.Path)));
            else
                menu.Items.Add(Item(L.T("監視する（増えた動画を自動で足す）"), () => vm.Main.StartWatchingFolder(f.Path)));
            menu.Items.Add(Item(L.T("一覧から外す（動画の登録は残ります）"), () => vm.Main.RemoveFolderFromList(f.Path)));
            menu.PlacementTarget = (UIElement)sender;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void GroupHeader_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is TagGroupNode g) g.IsExpanded = !g.IsExpanded;
        }

        private async void NewGroup_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is not { } vm || Owner is not { } owner) return;
            string? name = PromptWindow.Ask(owner, L.T("新しいグループの名前を入れてください。"));
            if (!string.IsNullOrWhiteSpace(name)) await vm.CreateGroupAsync(name.Trim());
        }

        private void GroupHeader_RightClick(object sender, MouseButtonEventArgs e)
        {
            if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not TagGroupNode g || g.Id is not long gid) return;
            var menu = NewMenu();
            menu.Items.Add(Item(L.T("名前を変える"), async () =>
            {
                if (Owner is not { } owner) return;
                string? n = PromptWindow.Ask(owner, L.T("グループの新しい名前を入れてください。"), g.Name);
                if (!string.IsNullOrWhiteSpace(n)) await vm.RenameGroupAsync(gid, n.Trim());
            }));
            var color = new MenuItem { Header = L.T("色") };
            foreach (var (name, hex) in SortViewModel.GroupColors)
            {
                var h = hex;
                color.Items.Add(Item(name, () => _ = vm.SetGroupColorAsync(gid, h), string.Equals(g.ColorHex, hex, StringComparison.OrdinalIgnoreCase)));
            }
            menu.Items.Add(color);
            menu.Items.Add(Item(L.T("上へ"), () => _ = vm.MoveGroupAsync(gid, -1)));
            menu.Items.Add(Item(L.T("下へ"), () => _ = vm.MoveGroupAsync(gid, 1)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(L.T("グループを消す（中のタグは「グループなし」へ）"), () =>
            {
                if (Owner is not { } owner) return;
                var r = MessageBox.Show(owner, L.F("グループ「{0}」を消します。\n中のタグと動画は消えません（タグは「グループなし」へ移ります）。", g.Name), L.T("グループを消す"),
                    MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (r == MessageBoxResult.OK) _ = vm.DeleteGroupAsync(gid);
            }));
            menu.PlacementTarget = (UIElement)sender;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void Tag_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is { } vm && (sender as FrameworkElement)?.DataContext is TagNode t) _ = vm.ShowTagAsync(t);
        }

        private void Tag_RightClick(object sender, MouseButtonEventArgs e)
        {
            if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not TagNode t) return;
            var label = t.Label;
            var menu = NewMenu();
            menu.Items.Add(Item(L.T("名前を変える"), async () =>
            {
                if (Owner is not { } owner) return;
                string? n = PromptWindow.Ask(owner, L.T("タグの新しい名前を入れてください。"), label.Name);
                if (!string.IsNullOrWhiteSpace(n) && n.Trim() != label.Name) await vm.RenameTagAsync(label.Id, n.Trim());
            }));

            var merge = new MenuItem { Header = L.T("ほかのタグにまとめる") };
            MenuItem MergeItem(LabelItem target) => Item(target.Name, () =>
            {
                if (Owner is not { } owner) return;
                var r = MessageBox.Show(owner, L.F("「{0}」を「{1}」にまとめます。\n「{0}」が付いていた動画には「{1}」が付き、「{0}」はなくなります。", label.Name, target.Name),
                    L.T("タグをまとめる"), MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (r == MessageBoxResult.OK) _ = vm.MergeTagAsync(label, target);
            });
            var others = vm.AllTags.Where(x => x.Id != label.Id).ToList();
            if (others.Count <= 15)
            {
                foreach (var o in others) merge.Items.Add(MergeItem(o));
            }
            else
            {
                // 多いときは、グループごとの下の段にして、画面いっぱいの長い一覧にしない。
                foreach (var g in vm.Groups)
                {
                    var inGroup = others.Where(x => x.GroupId == g.Id).ToList();
                    if (inGroup.Count == 0) continue;
                    var sub = new MenuItem { Header = L.F("{0}（{1}）", g.Name, inGroup.Count) };
                    foreach (var o in inGroup) sub.Items.Add(MergeItem(o));
                    merge.Items.Add(sub);
                }
                var none = others.Where(x => x.GroupId == null).ToList();
                if (none.Count > 0)
                {
                    var sub = new MenuItem { Header = L.F("グループなし（{0}）", none.Count) };
                    foreach (var o in none) sub.Items.Add(MergeItem(o));
                    merge.Items.Add(sub);
                }
            }
            merge.IsEnabled = merge.Items.Count > 0;
            menu.Items.Add(merge);

            var move = new MenuItem { Header = L.T("グループを移す") };
            foreach (var g in vm.Groups)
            {
                var gid = g.Id;
                move.Items.Add(Item(g.Name, () => _ = vm.MoveTagToGroupAsync(label.Id, gid), label.GroupId == gid));
            }
            move.Items.Add(Item(L.T("グループなし"), () => _ = vm.MoveTagToGroupAsync(label.Id, null), label.GroupId == null));
            menu.Items.Add(move);

            menu.Items.Add(new Separator());
            menu.Items.Add(Item(L.T("タグを消す（動画は消えません）"), () =>
            {
                if (Owner is not { } owner) return;
                var r = MessageBox.Show(owner, L.F("タグ「{0}」を消します。\n付いていた動画は消えません（このタグが外れるだけです）。", label.Name), L.T("タグを消す"),
                    MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (r == MessageBoxResult.OK) _ = vm.DeleteTagAsync(label);
            }));
            menu.PlacementTarget = (UIElement)sender;
            menu.IsOpen = true;
            e.Handled = true;
        }

        // ===== 右のパレット =====

        private void Tab_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is { } vm && (sender as FrameworkElement)?.DataContext is PaletteTab t) vm.SelectedTab = t;
        }

        private void Slot_MouseDown(object sender, MouseButtonEventArgs e)
        {
            _dragStart = e.GetPosition(this);
            _pressedSlot = (sender as FrameworkElement)?.DataContext as PaletteSlot;
        }

        private void Slot_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _pressedSlot?.Label == null) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var slot = _pressedSlot;
            _pressedSlot = null;   // ドラッグを始めたので、離したときのクリックは起こさない
            DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(LabelDragFormat, slot.Label!.Id), DragDropEffects.Move);
        }

        private void Slot_MouseUp(object sender, MouseButtonEventArgs e)
        {
            var slot = _pressedSlot;
            _pressedSlot = null;
            if (slot == null || Vm is not { } vm) return;
            if (slot.Label != null) { _ = vm.ToggleSlotAsync(slot.Number); return; }
            ShowEmptySlotMenu(vm, slot, (FrameworkElement)sender);
        }

        private void ShowEmptySlotMenu(SortViewModel vm, PaletteSlot slot, FrameworkElement target)
        {
            var menu = NewMenu();
            menu.Items.Add(Item(L.T("新しいタグを作って置く…"), () => vm.BeginNewTagInSlot(slot.Number)));
            if (vm.OtherTags.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (var l in vm.OtherTags.ToList())
                {
                    var label = l;
                    menu.Items.Add(Item(L.F("「{0}」を置く", label.Name), () => _ = vm.PlaceLabelAsync(label.Id, slot.Number)));
                }
            }
            menu.PlacementTarget = target;
            menu.IsOpen = true;
        }

        private void Slot_RightClick(object sender, MouseButtonEventArgs e)
        {
            if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not PaletteSlot slot) return;
            if (slot.Label == null) { ShowEmptySlotMenu(vm, slot, (FrameworkElement)sender); e.Handled = true; return; }
            var label = slot.Label;
            var menu = NewMenu();
            menu.Items.Add(Item(L.T("この枠から外す（タグは残ります）"), () => _ = vm.PlaceLabelAsync(label.Id, null)));
            menu.Items.Add(Item(L.T("このタグの動画を見る"), () =>
            {
                var node = vm.GroupNodes.SelectMany(g => g.Tags).FirstOrDefault(t => t.Label.Id == label.Id);
                if (node != null) _ = vm.ShowTagAsync(node);
            }));
            menu.PlacementTarget = (UIElement)sender;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void Slot_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(LabelDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        }

        private void Slot_Drop(object sender, DragEventArgs e)
        {
            if (Vm is not { } vm || (sender as FrameworkElement)?.DataContext is not PaletteSlot slot) return;
            if (e.Data.GetData(LabelDragFormat) is long id) _ = vm.PlaceLabelAsync(id, slot.Number);
            e.Handled = true;
        }

        private void Other_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is { } vm && (sender as FrameworkElement)?.DataContext is LabelItem l) _ = vm.ToggleLabelAsync(l);
        }

        private void Other_MouseDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(this);

        private void Other_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || (sender as FrameworkElement)?.DataContext is not LabelItem l) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(LabelDragFormat, l.Id), DragDropEffects.Move);
        }

        private void NewTagBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (Vm is not { } vm) return;
            if (e.Key == Key.Enter)
            {
                _ = vm.CreateTagAsync();
                // 続けて 1〜9・L・Tab などのキーが使えるように、入力欄から出る（フォーカスを空にするとキーが届かないので、窓に戻す）。
                FocusHelper.LeaveTextBox(this);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                vm.NewTagText = "";
                FocusHelper.LeaveTextBox(this);
                e.Handled = true;
            }
        }

        private void Favorite_Click(object sender, RoutedEventArgs e) { if (Vm is { } vm) _ = vm.ToggleFavoriteAsync(); }
        private void Later_Toggle_Click(object sender, RoutedEventArgs e) { if (Vm is { } vm) _ = vm.ToggleLaterAsync(); }
        private void Trash_Click(object sender, RoutedEventArgs e) { if (Vm is { } vm) _ = vm.TrashAsync(); }
        private void Undo_Click(object sender, RoutedEventArgs e) { if (Vm is { } vm) _ = vm.UndoAsync(); }

        // ===== キー（MainWindow から、仕分けの画面が出ているときだけ呼ばれる） =====

        /// <summary>キーを受けて、使ったら true を返す。文字の入力中は、Ctrl+T など一部のほかは何もしない。</summary>
        public bool HandleKey(KeyEventArgs e)
        {
            if (Vm is not { } vm) return false;
            var mods = Keyboard.Modifiers;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool typing = Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem;

            if (mods == ModifierKeys.Control && key == Key.T) { vm.RequestFocusTagBox(); return true; }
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

            if (mods == ModifierKeys.Shift && key == Key.Tab) { vm.CycleTab(-1); return true; }
            if (mods == ModifierKeys.None && key == Key.Tab) { vm.CycleTab(1); return true; }

            if (mods is ModifierKeys.None or ModifierKeys.Shift && IsNavigationKey(key))
                return List.HandleNavigationKey(key, mods);

            if (mods != ModifierKeys.None) return false;

            int number = NumberOf(key);
            if (number > 0) { _ = vm.ToggleSlotAsync(number); return true; }

            switch (key)
            {
                case Key.F: _ = vm.ToggleFavoriteAsync(); return true;
                case Key.L: _ = vm.ToggleLaterAsync(); return true;
                case Key.Delete: _ = vm.TrashAsync(); return true;
                case Key.G: if (!vm.IsSimilarSource) vm.IsGridView = !vm.IsGridView; return true;   // 似た動画は、いつも行の形

                case Key.E: if (vm.PrimaryCard is { } p) vm.Main.RevealInExplorer(p); return true;
                case Key.Enter: if (vm.PrimaryCard is { } q) PlayRequested?.Invoke(q, 0, true); return true;
                case Key.Escape: vm.ClearSelection(); return true;
                case Key.F5: _ = vm.ReloadMetaAndListAsync(); return true;
            }
            return false;
        }

        private static bool IsNavigationKey(Key k)
            => k is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown;

        private static int NumberOf(Key k)
        {
            if (k >= Key.D1 && k <= Key.D9) return k - Key.D0;
            if (k >= Key.NumPad1 && k <= Key.NumPad9) return k - Key.NumPad0;
            return 0;
        }
    }
}
