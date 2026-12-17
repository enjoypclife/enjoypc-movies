// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EnjoypcMovies.ViewModels;

namespace EnjoypcMovies.Controls
{
    /// <summary>
    /// 一覧の 1 行ぶん。行の形では 1 本、格子の形では「1 行に N 本」。
    /// 続きを足すとき、最後の半端な行には、行を入れかえずにカードを足す（入れかえると、仮想化の部品が
    /// 見えている行の高さを計算し直すときに、負の高さの例外を出すことがあるため）。
    /// </summary>
    public sealed class CardRow
    {
        private readonly ObservableCollection<VideoCardViewModel> _cards;
        public ReadOnlyObservableCollection<VideoCardViewModel> Cards { get; }
        public CardRow(IEnumerable<VideoCardViewModel> cards)
        {
            _cards = new ObservableCollection<VideoCardViewModel>(cards);
            Cards = new ReadOnlyObservableCollection<VideoCardViewModel>(_cards);
        }
        public int Count => _cards.Count;
        internal void Append(VideoCardViewModel card) => _cards.Add(card);
        /// <summary>この行の上に出す見出し（行の形のときだけ使う）。</summary>
        public ListHeader? Header => _cards.Count > 0 ? _cards[0].Header : null;
    }

    /// <summary>
    /// 動画の一覧の部品（行の形と格子の形）。仕分けの画面が使い、サーチの画面も同じものを使う（段階 ③）。
    /// 一覧は「1 行に N 本」の行の一覧にして、WPF の仮想化（Recycling）を効かせる。
    /// 選びは <see cref="SelectionModel"/> が持ち、ここでは Ctrl・Shift・矢印の動きと、選んだ動画の色だけを扱う。
    /// </summary>
    public partial class VideoListView : UserControl
    {
        public static readonly DependencyProperty CardsProperty = DependencyProperty.Register(
            nameof(Cards), typeof(BulkObservableCollection<VideoCardViewModel>), typeof(VideoListView),
            new PropertyMetadata(null, (d, e) => ((VideoListView)d).OnCardsChanged(
                (BulkObservableCollection<VideoCardViewModel>?)e.OldValue, (BulkObservableCollection<VideoCardViewModel>?)e.NewValue)));

        public static readonly DependencyProperty SelectionProperty = DependencyProperty.Register(
            nameof(Selection), typeof(SelectionModel), typeof(VideoListView),
            new PropertyMetadata(null, (d, e) => ((VideoListView)d).OnSelectionModelChanged((SelectionModel?)e.OldValue, (SelectionModel?)e.NewValue)));

        public static readonly DependencyProperty IsGridProperty = DependencyProperty.Register(
            nameof(IsGrid), typeof(bool), typeof(VideoListView), new PropertyMetadata(true, (d, _) => ((VideoListView)d).OnLayoutChanged(true)));

        /// <summary>格子の大きさ：0＝小、1＝中、2＝大。</summary>
        public static readonly DependencyProperty TileSizeProperty = DependencyProperty.Register(
            nameof(TileSize), typeof(int), typeof(VideoListView), new PropertyMetadata(1, (d, _) => ((VideoListView)d).OnLayoutChanged(false)));

        /// <summary>行の形で、1 本に並べる場面の枚数。</summary>
        public static readonly DependencyProperty SceneCountProperty = DependencyProperty.Register(
            nameof(SceneCount), typeof(int), typeof(VideoListView), new PropertyMetadata(6));

        /// <summary>
        /// 行の幅（見えている幅にぴったり）。窓を細くしたあと、仮想化の部品が前の広い幅を覚えたまま
        /// 行を広く並べて右が切れるのを防ぐため、行の幅は見えている幅で決める。
        /// </summary>
        public static readonly DependencyProperty RowWidthProperty = DependencyProperty.Register(
            nameof(RowWidth), typeof(double), typeof(VideoListView), new PropertyMetadata(double.NaN));

        public static readonly DependencyProperty ColumnCountProperty = DependencyProperty.Register(
            nameof(ColumnCount), typeof(int), typeof(VideoListView), new PropertyMetadata(1));

        public BulkObservableCollection<VideoCardViewModel>? Cards
        {
            get => (BulkObservableCollection<VideoCardViewModel>?)GetValue(CardsProperty);
            set => SetValue(CardsProperty, value);
        }
        public SelectionModel? Selection
        {
            get => (SelectionModel?)GetValue(SelectionProperty);
            set => SetValue(SelectionProperty, value);
        }
        public bool IsGrid { get => (bool)GetValue(IsGridProperty); set => SetValue(IsGridProperty, value); }
        public int TileSize { get => (int)GetValue(TileSizeProperty); set => SetValue(TileSizeProperty, value); }
        public int SceneCount { get => (int)GetValue(SceneCountProperty); set => SetValue(SceneCountProperty, value); }
        public double RowWidth { get => (double)GetValue(RowWidthProperty); private set => SetValue(RowWidthProperty, value); }
        public int ColumnCount { get => (int)GetValue(ColumnCountProperty); private set => SetValue(ColumnCountProperty, value); }

        /// <summary>ダブルクリック：その動画を再生する（続きから再生の確認つき）。</summary>
        public event Action<VideoCardViewModel>? CardActivated;
        /// <summary>場面をクリック：その時間から再生する。</summary>
        public event Action<VideoCardViewModel, double>? FrameActivated;
        /// <summary>右クリック（またはメニューキー）：メニューを出してほしい。double? は、なぞっていた場面の時間。</summary>
        public event Action<VideoCardViewModel, double?, FrameworkElement>? ContextRequested;
        /// <summary>下の端が近づいた：続きを読んでほしい。int は読んでほしい本数（列の数の倍数）。</summary>
        public event Action<int>? LoadMoreRequested;
        /// <summary>選びを手で変えた（クリック・矢印）。</summary>
        public event Action? SelectionGestureDone;

        private readonly BulkObservableCollection<CardRow> _rows = new();
        private ScrollViewer? _scroll;
        private int _lastCardCount;

        private static readonly double[] TileTargetWidths = { 125, 165, 210 };   // 小・中・大（中は 1920 幅の窓で 5 列）

        public VideoListView()
        {
            InitializeComponent();
            Rows.ItemsSource = _rows;
            Rows.ItemTemplate = (DataTemplate)Resources["GridTemplate"];
            Rows.Loaded += (_, _) => HookScroll();
            SizeChanged += (_, _) => RecomputeColumns();
        }

        private ScrollViewer? Scroll
        {
            get
            {
                if (_scroll == null)
                {
                    Rows.ApplyTemplate();
                    _scroll = Rows.Template.FindName("PART_Scroll", Rows) as ScrollViewer;
                }
                return _scroll;
            }
        }

        private void HookScroll()
        {
            if (Scroll != null)
            {
                Scroll.ScrollChanged -= OnScrollChanged;
                Scroll.ScrollChanged += OnScrollChanged;
            }
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            // 下の端まで「画面 3 つ分」より近づいたら、続きを読む。
            if (e.ViewportWidthChange != 0 && e.ViewportWidth > 0) RowWidth = e.ViewportWidth;
            if (e.ExtentHeight <= 0) return;
            if (e.VerticalOffset + e.ViewportHeight * 3 >= e.ExtentHeight) LoadMoreRequested?.Invoke(SuggestedLoadCount());
        }

        /// <summary>
        /// 続きを 1 回で読む本数：画面 3 つ分（150 本より少なければ 150 本）を、列の数の倍数に切り上げる。
        /// 列の多い格子（4K で 23 列など）でも、1 回で何行も足せるので、読みに行く回数が減る。
        /// </summary>
        private int SuggestedLoadCount()
        {
            int per = PerRow;
            double viewport = Scroll?.ViewportHeight ?? 0;
            int screenRows = viewport > 0 ? (int)Math.Ceiling(viewport / Math.Max(60, EstimateRowHeight())) : 0;
            int want = Math.Max(VideoPager.ChunkSize, screenRows * 3 * per);
            want = (want + per - 1) / per * per;
            int max = Math.Max(per, VideoPager.MaxChunk / per * per);
            return Math.Min(want, max);
        }

        // ===== 行のつくり =====

        private void OnLayoutChanged(bool modeChanged)
        {
            if (modeChanged)
                Rows.ItemTemplate = (DataTemplate)Resources[IsGrid ? "GridTemplate" : "RowTemplate"];
            // 列の数が変われば RecomputeColumns が作り直すので、二度は作らない。
            if (!RecomputeColumns() && modeChanged) RebuildAllRows();
        }

        private int PerRow => IsGrid ? Math.Max(1, ColumnCount) : 1;

        /// <summary>窓のはばから列の数を決める。変わって行を作り直したら true。</summary>
        private bool RecomputeColumns()
        {
            double width = Math.Max(0, ActualWidth - SystemParameters.VerticalScrollBarWidth - 4);
            int cols = IsGrid ? Math.Max(1, (int)Math.Floor(width / TileTargetWidths[Math.Clamp(TileSize, 0, 2)])) : 1;
            if (cols == ColumnCount) return false;
            ColumnCount = cols;
            RebuildAllRows();
            return true;
        }

        private void OnCardsChanged(BulkObservableCollection<VideoCardViewModel>? oldValue, BulkObservableCollection<VideoCardViewModel>? newValue)
        {
            if (oldValue != null) oldValue.CollectionChanged -= OnCardsCollectionChanged;
            if (newValue != null) newValue.CollectionChanged += OnCardsCollectionChanged;
            RebuildAllRows();
            ApplySelectionToCards();
        }

        private void OnCardsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            var cards = Cards;
            if (cards == null) return;
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewStartingIndex == _lastCardCount)
            {
                // 続きを足しただけ：最後の半端な行を埋めて、新しい行を後ろに足す。
                AppendRows(_lastCardCount);
                if (e.NewItems != null) ApplySelectionToCards(e.NewItems.Cast<VideoCardViewModel>());
            }
            else
            {
                // 空にした・途中を変えた：まとめて作り直す（通知は 1 回）。
                if (e.Action == NotifyCollectionChangedAction.Reset) Scroll?.ScrollToTop();
                RebuildAllRows();
            }
        }

        /// <summary>
        /// 行を全部作り直す。行の一覧は 1 回の通知（Reset）で入れかえる。1 行ずつ足すと、行の数だけ通知が
        /// 一覧の部品に流れ、数万本では何秒も止まるため。
        /// </summary>
        private void RebuildAllRows()
        {
            var cards = Cards;
            int per = PerRow;
            var rows = new List<CardRow>(cards == null ? 0 : (cards.Count + per - 1) / per);
            if (cards != null)
                for (int from = 0; from < cards.Count; from += per)
                    rows.Add(new CardRow(Slice(cards, from, per)));
            _rows.ReplaceAll(rows);
            _lastCardCount = cards?.Count ?? 0;
        }

        /// <summary>カードが後ろに足された（fromCardIndex から）：最後の半端な行を埋め、新しい行を後ろに足す。</summary>
        private void AppendRows(int fromCardIndex)
        {
            var cards = Cards;
            if (cards == null) return;
            int per = PerRow;
            int i = fromCardIndex;
            if (_rows.Count > 0 && _rows[^1] is { } last)
                while (last.Count < per && i < cards.Count) last.Append(cards[i++]);
            var rows = new List<CardRow>();
            for (; i < cards.Count; i += per) rows.Add(new CardRow(Slice(cards, i, per)));
            // まだ行がないときは、まとめて入れる（似た動画など、一度にたくさん来るとき）。
            if (_rows.Count == 0 && rows.Count > 0) _rows.ReplaceAll(rows);
            else foreach (var row in rows) _rows.Add(row);
            _lastCardCount = cards.Count;
        }

        private static IEnumerable<VideoCardViewModel> Slice(IList<VideoCardViewModel> cards, int from, int count)
        {
            int end = Math.Min(cards.Count, from + count);
            for (int k = from; k < end; k++) yield return cards[k];
        }

        // ===== 選び =====

        private void OnSelectionModelChanged(SelectionModel? oldValue, SelectionModel? newValue)
        {
            if (oldValue != null) oldValue.Changed -= OnSelectionChanged;
            if (newValue != null) newValue.Changed += OnSelectionChanged;
            ApplySelectionToCards();
        }

        private void OnSelectionChanged() => ApplySelectionToCards();

        private void ApplySelectionToCards(IEnumerable<VideoCardViewModel>? only = null)
        {
            var sel = Selection;
            var cards = only ?? (IEnumerable<VideoCardViewModel>?)Cards;
            if (cards == null) return;
            foreach (var c in cards)
            {
                bool on = sel != null && sel.Contains(c.Id);
                if (c.IsSelected != on) c.IsSelected = on;
            }
        }

        private static VideoCardViewModel? CardFrom(DependencyObject? start)
        {
            while (start != null)
            {
                if (start is FrameworkElement fe && fe.DataContext is VideoCardViewModel card) return card;
                start = start is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(start)
                    : LogicalTreeHelper.GetParent(start);
            }
            return null;
        }

        private static T? Ancestor<T>(DependencyObject? start) where T : DependencyObject
        {
            while (start != null)
            {
                if (start is T t) return t;
                start = start is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(start)
                    : LogicalTreeHelper.GetParent(start);
            }
            return null;
        }

        private void Rows_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var card = CardFrom(e.OriginalSource as DependencyObject);
            if (card == null) return;
            Keyboard.Focus(this);
            if (e.ClickCount >= 2)
            {
                // 場面の上のダブルクリックは、場面の再生に任せる（二重に開かない）。
                if (Ancestor<SceneStripView>(e.OriginalSource as DependencyObject) == null) CardActivated?.Invoke(card);
                e.Handled = true;
                return;
            }
            var mods = Keyboard.Modifiers;
            Click(card, ctrl: (mods & ModifierKeys.Control) != 0, shift: (mods & ModifierKeys.Shift) != 0);
        }

        private void Click(VideoCardViewModel card, bool ctrl, bool shift)
        {
            var sel = Selection; var cards = Cards;
            if (sel == null || cards == null) return;
            int index = cards.IndexOf(card);
            if (shift && sel.AnchorId is long anchorId)
            {
                int a = IndexOfId(anchorId);
                if (a >= 0) { SelectRange(a, index, additive: ctrl); SelectionGestureDone?.Invoke(); return; }
            }
            if (ctrl) sel.Toggle(card.Id);
            else sel.SetSingle(card.Id);
            SelectionGestureDone?.Invoke();
        }

        private int IndexOfId(long id)
        {
            var cards = Cards;
            if (cards == null) return -1;
            for (int i = 0; i < cards.Count; i++) if (cards[i].Id == id) return i;
            return -1;
        }

        private void SelectRange(int from, int to, bool additive)
        {
            var cards = Cards; var sel = Selection;
            if (cards == null || sel == null) return;
            int lo = Math.Min(from, to), hi = Math.Max(from, to);
            sel.SetRange(Enumerable.Range(lo, hi - lo + 1).Select(i => cards[i].Id), cards[to].Id, additive);
        }

        private void Rows_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 選んでいない動画を右クリックしたら、その動画だけを選ぶ（選んでいる動画の上なら、選びを保つ）。
            var card = CardFrom(e.OriginalSource as DependencyObject);
            if (card == null) return;
            Keyboard.Focus(this);
            if (Selection != null && !Selection.Contains(card.Id)) { Selection.SetSingle(card.Id); SelectionGestureDone?.Invoke(); }
        }

        private void Rows_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            var src = e.OriginalSource as DependencyObject;
            var card = CardFrom(src);
            if (card == null) return;
            double? at = null;
            FrameworkElement target = Ancestor<FrameworkElement>(src) ?? this;
            var strip = Ancestor<SceneStripView>(src);
            if (strip != null) at = strip.TimestampAt(e.GetPosition(strip));
            else if (Ancestor<VideoTileView>(src) is { } tile) { at = tile.HoveredTimestampSec; target = tile; }
            ContextRequested?.Invoke(card, at, target);
            e.Handled = true;
        }

        private void SceneStrip_FrameClicked(object? sender, FrameClickedEventArgs e)
        {
            if (sender is FrameworkElement el && el.DataContext is VideoCardViewModel card)
            {
                FrameActivated?.Invoke(card, e.TimestampSec);
                e.Handled = true;
            }
        }

        /// <summary>メニューキーで開くときの置き場所（その動画の見えている部品）。見えていなければ一覧そのもの。</summary>
        public FrameworkElement PlacementFor(VideoCardViewModel card)
        {
            int index = Cards?.IndexOf(card) ?? -1;
            if (index >= 0 && Rows.ItemContainerGenerator.ContainerFromIndex(index / PerRow) is FrameworkElement fe) return fe;
            return this;
        }

        // ===== キーボード：矢印・Home・End で選ぶものを動かす =====

        /// <summary>矢印などの動き。扱ったら true。</summary>
        public bool HandleNavigationKey(Key key, ModifierKeys mods)
        {
            var cards = Cards; var sel = Selection;
            if (cards == null || sel == null || cards.Count == 0) return false;
            int per = PerRow;
            int cur = sel.LeadId is long lead ? IndexOfId(lead) : -1;
            int target;
            switch (key)
            {
                case Key.Down: target = cur < 0 ? 0 : cur + per; break;
                case Key.Up: target = cur < 0 ? 0 : cur - per; break;
                case Key.Right when IsGrid: target = cur < 0 ? 0 : cur + 1; break;
                case Key.Left when IsGrid: target = cur < 0 ? 0 : cur - 1; break;
                case Key.Home: target = 0; break;
                case Key.End: target = cards.Count - 1; break;
                case Key.PageDown: target = cur < 0 ? 0 : cur + per * Math.Max(1, (int)((Scroll?.ViewportHeight ?? 400) / Math.Max(60, EstimateRowHeight())) - 1); break;
                case Key.PageUp: target = cur < 0 ? 0 : cur - per * Math.Max(1, (int)((Scroll?.ViewportHeight ?? 400) / Math.Max(60, EstimateRowHeight())) - 1); break;
                default: return false;
            }
            // 下に動くとき、読み込んだ分の終わりを越えたら、続きを読んでもらう。
            if (target >= cards.Count) { LoadMoreRequested?.Invoke(SuggestedLoadCount()); target = cards.Count - 1; }
            target = Math.Clamp(target, 0, cards.Count - 1);
            if (target == cur && cur >= 0) return true;

            if ((mods & ModifierKeys.Shift) != 0 && sel.AnchorId is long anchorId && IndexOfId(anchorId) is int a and >= 0)
                SelectRange(a, target, additive: false);
            else
                sel.SetSingle(cards[target].Id);
            ScrollToIndex(target);
            SelectionGestureDone?.Invoke();
            return true;
        }

        private double EstimateRowHeight()
        {
            // 見えている（作ってある）行だけを見る。行の一覧を頭から探すと、下のほうでは数万回まわってしまう。
            if (RowsPanel() is { } panel)
                foreach (UIElement child in panel.Children)
                    if (child is FrameworkElement fe && fe.ActualHeight > 0) return fe.ActualHeight;
            double width = Math.Max(200, ActualWidth - SystemParameters.VerticalScrollBarWidth - 4);
            return IsGrid ? Math.Round((width / PerRow - 10) * 9 / 16) + 56 : 120;
        }

        private Panel? _rowsPanel;

        /// <summary>行を並べている部品（VirtualizingStackPanel）。</summary>
        private Panel? RowsPanel()
        {
            if (_rowsPanel != null) return _rowsPanel;
            static Panel? Find(DependencyObject parent)
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                {
                    var child = VisualTreeHelper.GetChild(parent, i);
                    if (child is VirtualizingStackPanel p) return p;
                    if (Find(child) is { } found) return found;
                }
                return null;
            }
            return _rowsPanel = Find(Rows);
        }

        public void ScrollToCard(VideoCardViewModel card)
        {
            int index = Cards?.IndexOf(card) ?? -1;
            if (index >= 0) ScrollToIndex(index);
        }

        public void ScrollToIndex(int index)
        {
            var sv = Scroll;
            if (sv == null) return;
            int row = index / PerRow;
            if (Rows.ItemContainerGenerator.ContainerFromIndex(row) is FrameworkElement fe)
            {
                fe.BringIntoView();
                return;
            }
            double h = EstimateRowHeight();
            double top = row * h, bottom = top + h;
            if (top < sv.VerticalOffset) sv.ScrollToVerticalOffset(top);
            else if (bottom > sv.VerticalOffset + sv.ViewportHeight) sv.ScrollToVerticalOffset(bottom - sv.ViewportHeight);
            // 見える所まで動いたあとで、位置をきっちり合わせる。
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (Rows.ItemContainerGenerator.ContainerFromIndex(row) is FrameworkElement c) c.BringIntoView();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

    }
}
