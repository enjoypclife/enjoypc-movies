// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EnjoypcMovies.Models;
using EnjoypcMovies.Services;

namespace EnjoypcMovies.ViewModels
{
    public enum SortSourceKind { Unsorted, Later, Folder, Tag, Similar }

    /// <summary>左の欄のタグ 1 つ（名前・本数）。</summary>
    public sealed partial class TagNode : ObservableObject
    {
        public LabelItem Label { get; }
        public TagNode(LabelItem label, int count) { Label = label; _count = count; }
        public string Name => Label.Name;
        public string ColorHex => Label.ColorHex;
        [ObservableProperty] private int _count;
        [ObservableProperty] private bool _isSelected;
    }

    /// <summary>左の欄のタググループ（折りたたみ）。Id が null なら「グループなし」。</summary>
    public sealed partial class TagGroupNode : ObservableObject
    {
        public long? Id { get; }
        public string Name { get; }
        public bool IsNoGroup => Id == null;
        public ObservableCollection<TagNode> Tags { get; } = new();
        [ObservableProperty] private string _colorHex;
        [ObservableProperty] private bool _isExpanded = true;
        public TagGroupNode(long? id, string name, string colorHex) { Id = id; Name = name; _colorHex = colorHex; }
    }

    /// <summary>左の欄の動画のフォルダ（登録元）。</summary>
    public sealed partial class FolderNode : ObservableObject
    {
        public string Path { get; }
        public FolderNode(string path, long count) { Path = path; _count = count; }
        /// <summary>監視フォルダーか（左の欄に目の印を出す）。</summary>
        public bool IsWatched { get; init; }
        [ObservableProperty] private long _count;
        [ObservableProperty] private bool _isSelected;
    }

    /// <summary>パレットの上のグループのタブ。GroupId が null なら「グループなし」。</summary>
    public sealed partial class PaletteTab : ObservableObject
    {
        public long? GroupId { get; }
        public string Name { get; }
        public string ColorHex { get; }
        [ObservableProperty] private bool _isSelected;
        public PaletteTab(long? groupId, string name, string colorHex) { GroupId = groupId; Name = name; ColorHex = colorHex; }
    }

    /// <summary>パレットの枠 1 つ（1〜9）。State は選んだ動画に対して：0＝付いていない、1＝一部、2＝全部。</summary>
    public sealed partial class PaletteSlot : ObservableObject
    {
        public int Number { get; }
        public PaletteSlot(int number) { Number = number; }
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(Name), nameof(IsEmpty), nameof(ColorHex))] private LabelItem? _label;
        [ObservableProperty] private int _count;
        [ObservableProperty] private int _state;
        public string Name => Label?.Name ?? "";
        public string ColorHex => Label?.ColorHex ?? TagGroupItem.NoGroupColor;
        public bool IsEmpty => Label == null;
    }

    /// <summary>
    /// 仕分けの画面の状態と操作。左の欄（未仕分け・あとで・フォルダ・タグ）、一覧（格子／行）、右のパレット、取り消し。
    /// 動画への印の操作は必ず <see cref="UndoService"/> を通す（Ctrl+Z で戻せるように）。
    /// </summary>
    public sealed partial class SortViewModel : ObservableObject
    {
        public static readonly (string Name, string Hex)[] GroupColors =
        {
            (L.T("青"), "#4A90E2"), (L.T("緑"), "#4AE28A"), (L.T("黄"), "#E2B84A"), (L.T("紫"), "#A04AE2"),
            (L.T("水色"), "#4AD9E2"), (L.T("ピンク"), "#E24AA6"), (L.T("黄緑"), "#8AE24A"), (L.T("灰色"), TagGroupItem.NoGroupColor)
        };

        private readonly SemaphoreSlim _opGate = new(1, 1);
        private CancellationTokenSource? _recountCts;
        private int _selectionGen;
        private List<TagGroupItem> _groups = new();
        private List<LabelItem> _labels = new();
        private Dictionary<long, int> _perLabel = new();
        private Dictionary<long, int> _selLabelCounts = new();
        private readonly Dictionary<long, TagNode> _tagNodes = new();
        private readonly HashSet<long> _collapsedGroups = new();
        private bool _noGroupCollapsed;
        private int? _pendingSlot;
        private bool _metaLoaded;

        public MainViewModel Main { get; }
        public DatabaseService Db => Main.Db;
        public VideoPager Pager { get; }
        public SelectionModel Selection { get; } = new();

        public ObservableCollection<TagGroupNode> GroupNodes { get; } = new();
        public ObservableCollection<FolderNode> FolderNodes { get; } = new();
        public ObservableCollection<PaletteTab> Tabs { get; } = new();
        public ObservableCollection<PaletteSlot> Slots { get; } = new();
        public ObservableCollection<LabelItem> OtherTags { get; } = new();

        /// <summary>印を付けたり外したりして、データが変わった（サーチの一覧を読み直す目印）。</summary>
        public event Action? DataChanged;
        /// <summary>次へ進んだ・選びが動いたとき、その動画を見える所までスクロールしてほしい。</summary>
        public event Action<VideoCardViewModel>? RevealRequested;
        /// <summary>タグを作る欄にカーソルを移してほしい（Ctrl+T・「新しいタグ」）。</summary>
        public event Action? FocusTagBoxRequested;

        public bool IsShown { get; private set; }

        // ===== 似た動画・候補 =====
        /// <summary>似た動画の一覧（まとまりごとに並べた、動画のカード。先頭のカードに見出しが付く）。</summary>
        public BulkObservableCollection<VideoCardViewModel> SimilarCards { get; } = new();
        private readonly Dictionary<long, VideoCardViewModel> _similarById = new();
        private CancellationTokenSource? _similarCts;
        private Task _similarFindTask = Task.CompletedTask;
        public ObservableCollection<TagSuggestion> Suggestions { get; } = new();
        public bool HasSuggestions => Suggestions.Count > 0;
        [ObservableProperty] private string _suggestionHint = "";
        [ObservableProperty] private bool _isSimilarBusy;
        [ObservableProperty] private string _similarStatus = "";
        [ObservableProperty] private double _similarProgress;
        /// <summary>一覧の部品に渡すカード：ふつうは読み込んだ動画、似た動画のときはまとまりの一覧。</summary>
        public BulkObservableCollection<VideoCardViewModel> ListCards => IsSimilarSource ? SimilarCards : Pager.Cards;
        public bool IsSimilarSource => SourceKind == SortSourceKind.Similar;
        /// <summary>似た動画は、いつも行の形（見出しを出すため）。</summary>
        public bool ListIsGrid => IsGridView && !IsSimilarSource;
        public bool ListIsRow => !ListIsGrid;

        /// <summary>
        /// 画面に出ている動画（ふつうの一覧、または似た動画の一覧）から id で探す。
        /// 似た動画でないときは、似た動画のカードを見ない（古いカードに当たると、左の数の計算がずれる）。
        /// </summary>
        public VideoCardViewModel? FindCard(long id)
        {
            if (!IsSimilarSource) return Pager.Find(id);
            return _similarById.TryGetValue(id, out var sim) ? sim : Pager.Find(id);
        }

        // ===== 場所（左の欄の選び） =====
        [ObservableProperty] private SortSourceKind _sourceKind = SortSourceKind.Unsorted;
        [ObservableProperty] private string? _sourceFolder;
        [ObservableProperty] private long? _sourceLabelId;
        [ObservableProperty] private string _sourceTitle = L.T("未仕分け");
        [ObservableProperty] private long _unsortedCount;
        [ObservableProperty] private long _laterCount;
        public bool IsUnsortedSource => SourceKind == SortSourceKind.Unsorted;
        public bool IsLaterSource => SourceKind == SortSourceKind.Later;

        // ===== 一覧の見せ方 =====
        [ObservableProperty] private bool _isGridView;
        [ObservableProperty] private int _tileSize;
        [ObservableProperty] private string _sortMode = "DEFAULT";
        [ObservableProperty] private string _selectionText = "";
        [ObservableProperty] private string _listSummary = "";
        [ObservableProperty] private bool _isEmptyList;
        public bool IsRowView { get => !IsGridView; set { if (value) IsGridView = false; } }
        public bool IsTileSmall { get => TileSize == 0; set { if (value) TileSize = 0; } }
        public bool IsTileMedium { get => TileSize == 1; set { if (value) TileSize = 1; } }
        public bool IsTileLarge { get => TileSize == 2; set { if (value) TileSize = 2; } }
        [ObservableProperty] private bool _hasSelection;

        // ===== パレット・取り消し =====
        [ObservableProperty] private PaletteTab? _selectedTab;
        [ObservableProperty] private string _newTagText = "";
        [ObservableProperty] private string _undoText = L.T("取り消すものはありません");
        [ObservableProperty] private bool _canUndo;
        public bool HasOtherTags => OtherTags.Count > 0;

        public SortViewModel(MainViewModel main)
        {
            Main = main;
            Pager = new VideoPager(main.Db, AppPaths.ThumbnailRoot);
            for (int i = 1; i <= TagGroupItem.PaletteSize; i++) Slots.Add(new PaletteSlot(i));
            var s = main.Settings.Current;
            _isGridView = s.SortGridView;
            _tileSize = Math.Clamp(s.SortTileSize, 0, 2);
            Pager.StateChanged += () => Application.Current.Dispatcher.InvokeAsync(UpdateListSummary);
            Pager.Error += msg => Application.Current.Dispatcher.InvokeAsync(() => Main.StatusBarText = msg);
            Selection.Changed += OnSelectionChanged;
            Suggestions.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasSuggestions));
            Main.Undo.Changed += () => Application.Current.Dispatcher.InvokeAsync(RefreshUndoText);
            OtherTags.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasOtherTags));
        }

        partial void OnIsGridViewChanged(bool value)
        {
            OnPropertyChanged(nameof(IsRowView));
            OnPropertyChanged(nameof(ListIsGrid));
            OnPropertyChanged(nameof(ListIsRow));
            if (Main.Settings.Current.SortGridView == value) return;
            Main.Settings.Current.SortGridView = value;
            Main.TrySaveSettings();
        }

        partial void OnTileSizeChanged(int value)
        {
            OnPropertyChanged(nameof(IsTileSmall)); OnPropertyChanged(nameof(IsTileMedium)); OnPropertyChanged(nameof(IsTileLarge));
            if (Main.Settings.Current.SortTileSize == value) return;
            Main.Settings.Current.SortTileSize = value;
            Main.TrySaveSettings();
        }

        partial void OnSortModeChanged(string value) { if (IsShown && !IsSimilarSource) _ = ReloadListAsync(); }
        partial void OnSourceKindChanged(SortSourceKind value)
        {
            OnPropertyChanged(nameof(IsUnsortedSource));
            OnPropertyChanged(nameof(IsLaterSource));
            OnPropertyChanged(nameof(IsSimilarSource));
            OnPropertyChanged(nameof(ListCards));
            OnPropertyChanged(nameof(ListIsGrid));
            OnPropertyChanged(nameof(ListIsRow));
            OnPropertyChanged(nameof(EmptyMessage));
        }

        partial void OnSelectedTabChanged(PaletteTab? value)
        {
            foreach (var t in Tabs) t.IsSelected = ReferenceEquals(t, value);
            RebuildPalette();
        }

        // ===== 出す・隠す =====

        /// <summary>画面を開いた：左の欄と一覧を読み直す（別の場所を開いたことになるので、外れた動画は消える）。</summary>
        public async Task OnShownAsync()
        {
            IsShown = true;
            await ReloadMetaAsync();
            await ReloadListAsync();
            RefreshUndoText();
        }

        public void OnHidden() => IsShown = false;

        /// <summary>F5：左の欄と一覧を読み直す（うすくなっていた動画はここで外れる）。</summary>
        public async Task ReloadMetaAndListAsync()
        {
            await ReloadMetaAsync();
            await ReloadListAsync();
        }

        private CancellationTokenSource? _notifyCts;
        private bool _notifyReloadList;

        /// <summary>
        /// スキャンの終わり・フォルダの変更など、外でライブラリが変わった。少し待ってまとめて読み直す。
        /// reloadList が false のときは左の数だけ直す（仕分けの途中で、選びが消えないように）。
        /// </summary>
        public void NotifyLibraryChanged(bool reloadList)
        {
            if (!IsShown) return;
            _notifyReloadList |= reloadList;
            _notifyCts?.Cancel();
            var cts = new CancellationTokenSource();
            _notifyCts = cts;
            _ = NotifyAfterDelayAsync(cts.Token);
        }

        private async Task NotifyAfterDelayAsync(CancellationToken ct)
        {
            try { await Task.Delay(1200, ct); }
            catch (OperationCanceledException) { return; }
            bool list = _notifyReloadList;
            _notifyReloadList = false;
            await ReloadMetaAsync();
            if (list && !IsSimilarSource) await ReloadListAsync();   // 似た動画は、数えるのに時間がかかるので、勝手に読み直さない
        }

        // ===== 左の欄・パレットの中身を読む =====

        public async Task ReloadMetaAsync()
        {
            try
            {
                var groups = await Db.GetTagGroupsAsync();
                var labels = await Db.GetLabelsAsync();
                var counts = await Db.GetSortCountsAsync();
                _groups = groups; _labels = labels; _perLabel = counts.PerLabel;
                UnsortedCount = counts.Unsorted;
                LaterCount = counts.Later;
                BuildTagTree();
                BuildTabs();
                await BuildFoldersAsync();
                _metaLoaded = true;
                RefreshSuggestions();
            }
            catch (Exception ex)
            {
                Main.StatusBarText = L.F("仕分けの画面を読めませんでした: {0}", ex.Message);
            }
        }

        private void BuildTagTree()
        {
            foreach (var g in GroupNodes)
            {
                if (g.IsNoGroup) _noGroupCollapsed = !g.IsExpanded;
                else if (!g.IsExpanded) _collapsedGroups.Add(g.Id!.Value); else _collapsedGroups.Remove(g.Id!.Value);
            }
            GroupNodes.Clear();
            _tagNodes.Clear();
            void Fill(TagGroupNode node, long? groupId)
            {
                foreach (var l in _labels.Where(x => x.GroupId == groupId))
                {
                    var t = new TagNode(l, _perLabel.GetValueOrDefault(l.Id)) { IsSelected = SourceKind == SortSourceKind.Tag && SourceLabelId == l.Id };
                    node.Tags.Add(t);
                    _tagNodes[l.Id] = t;
                }
            }
            foreach (var g in _groups)
            {
                var node = new TagGroupNode(g.Id, g.Name, g.ColorHex) { IsExpanded = !_collapsedGroups.Contains(g.Id) };
                Fill(node, g.Id);
                GroupNodes.Add(node);
            }
            var none = new TagGroupNode(null, L.T("グループなし"), TagGroupItem.NoGroupColor) { IsExpanded = !_noGroupCollapsed };
            Fill(none, null);
            GroupNodes.Add(none);
        }

        private void BuildTabs()
        {
            long? keep = SelectedTab?.GroupId;
            bool hadTab = SelectedTab != null;
            Tabs.Clear();
            foreach (var g in _groups) Tabs.Add(new PaletteTab(g.Id, g.Name, g.ColorHex));
            Tabs.Add(new PaletteTab(null, L.T("なし"), TagGroupItem.NoGroupColor));
            // タブは作り直した新しい物なので、同じグループのタブを選び直す。
            SelectedTab = (hadTab ? Tabs.FirstOrDefault(t => t.GroupId == keep) : null) ?? Tabs[0];
        }

        private async Task BuildFoldersAsync()
        {
            var nodes = new List<FolderNode>();
            foreach (string folder in Main.RegisteredFolders.ToList())
            {
                long n = 0;
                try { n = await Db.CountVideosAsync(new DatabaseService.VideoQuery(FolderPath: folder)); } catch { /* 数えられなくても一覧は出す */ }
                nodes.Add(new FolderNode(folder, n) { IsWatched = Main.IsWatched(folder), IsSelected = SourceKind == SortSourceKind.Folder && string.Equals(SourceFolder, folder, StringComparison.OrdinalIgnoreCase) });
            }
            FolderNodes.Clear();
            foreach (var n in nodes) FolderNodes.Add(n);
        }

        private LabelItem? LabelById(long id) => _labels.FirstOrDefault(l => l.Id == id);

        public IReadOnlyList<TagGroupItem> Groups => _groups;
        public IReadOnlyList<LabelItem> AllTags => _labels;

        // ===== パレット =====

        private void RebuildPalette()
        {
            long? gid = SelectedTab?.GroupId;
            var inGroup = _labels.Where(l => l.GroupId == gid).ToList();
            foreach (var slot in Slots)
            {
                var l = inGroup.FirstOrDefault(x => x.PaletteSlot == slot.Number);
                slot.Label = l;
                slot.Count = l == null ? 0 : _perLabel.GetValueOrDefault(l.Id);
                slot.State = l == null ? 0 : StateOf(l.Id);
            }
            OtherTags.Clear();
            foreach (var l in inGroup.Where(x => x.PaletteSlot == null)) OtherTags.Add(l);
        }

        private int StateOf(long labelId)
        {
            int n = Selection.Count;
            if (n == 0) return 0;
            int c = _selLabelCounts.GetValueOrDefault(labelId);
            return c <= 0 ? 0 : c >= n ? 2 : 1;
        }

        private void UpdateSlotStates()
        {
            foreach (var s in Slots) s.State = s.Label == null ? 0 : StateOf(s.Label.Id);
        }

        /// <summary>Tab（1）／Shift+Tab（-1）：パレットのグループを切り替える。</summary>
        public void CycleTab(int direction)
        {
            if (Tabs.Count == 0) return;
            int i = SelectedTab == null ? 0 : Tabs.IndexOf(SelectedTab);
            SelectedTab = Tabs[((i + direction) % Tabs.Count + Tabs.Count) % Tabs.Count];
        }

        public void RequestFocusTagBox() => FocusTagBoxRequested?.Invoke();

        // ===== 選びが変わった =====

        private async void OnSelectionChanged()
        {
            int n = Selection.Count;
            SelectionText = n == 0 ? "" : L.F("{0}を選んでいます", L.Videos(n));
            HasSelection = n > 0;
            RefreshSuggestions();
            await RefreshSelectionStateAsync();
        }

        /// <summary>選んだ動画に、パレットのタグが付いているか（✓／－／空）を計算し直す。</summary>
        public async Task RefreshSelectionStateAsync()
        {
            int gen = ++_selectionGen;
            int n = Selection.Count;
            if (n == 0) { _selLabelCounts = new(); UpdateSlotStates(); return; }
            var cards = new List<VideoCardViewModel>(Math.Min(n, 4096));
            bool allLoaded = true;
            foreach (long id in Selection.Ids)
            {
                var c = FindCard(id);
                if (c == null) { allLoaded = false; break; }
                cards.Add(c);
            }
            if (allLoaded)
            {
                var d = new Dictionary<long, int>();
                foreach (var c in cards) foreach (var l in c.Labels) d[l.Id] = d.GetValueOrDefault(l.Id) + 1;
                _selLabelCounts = d;
                UpdateSlotStates();
                return;
            }
            // まだ読んでいない動画を選んでいる（Ctrl+A のあと、Ctrl+クリックで外したときなど）：DB で数える。
            try
            {
                Dictionary<long, int> d;
                if (Selection.IsAllMatching && Pager.Query is { } q)
                    d = await Task.Run(() => Db.GetLabelCountsForQueryAsync(q));
                else
                {
                    var ids = Selection.Ids.ToList();
                    d = await Task.Run(() => Db.GetLabelCountsForIdsAsync(ids));
                }
                if (gen != _selectionGen) return;
                _selLabelCounts = d;
            }
            catch (Exception ex) { Main.StatusBarText = L.F("タグの付き具合を読めませんでした: {0}", ex.Message); }
            UpdateSlotStates();
        }

        // ===== 場所を選ぶ =====

        public Task ShowUnsortedAsync() => SelectSourceAsync(SortSourceKind.Unsorted, null, null, L.T("未仕分け"));
        public Task ShowLaterAsync() => SelectSourceAsync(SortSourceKind.Later, null, null, L.T("あとで"));
        public Task ShowFolderAsync(FolderNode f) => SelectSourceAsync(SortSourceKind.Folder, f.Path, null, f.Path);
        public Task ShowTagAsync(TagNode t) => SelectSourceAsync(SortSourceKind.Tag, null, t.Label.Id, L.F("タグ「{0}」", t.Name));

        public Task ShowSimilarAsync() => SelectSourceAsync(SortSourceKind.Similar, null, null, L.T("似た動画"));

        /// <summary>
        /// 窓に落として登録するフォルダーを見せる（folder が null なら「未仕分け」。いくつものフォルダーを落としたとき）。
        /// 左の「動画のフォルダー」に無い（監視に入れていない）フォルダーでも、そのフォルダーの中の動画を出す。
        /// 仕分けの画面がまだ見えていないときは、場所だけ決めておき、見せたとき（OnShownAsync）に読む。
        /// </summary>
        public Task ShowDroppedAsync(string? folder)
        {
            var kind = folder != null ? SortSourceKind.Folder : SortSourceKind.Unsorted;
            string title = folder ?? L.T("未仕分け");
            if (IsShown) return SelectSourceAsync(kind, folder, null, title);
            ApplySource(kind, folder, null, title);
            return Task.CompletedTask;
        }

        private async Task SelectSourceAsync(SortSourceKind kind, string? folder, long? labelId, string title)
        {
            ApplySource(kind, folder, labelId, title);
            await ReloadListAsync();
        }

        private void ApplySource(SortSourceKind kind, string? folder, long? labelId, string title)
        {
            SourceKind = kind; SourceFolder = folder; SourceLabelId = labelId; SourceTitle = title;
            if (kind != SortSourceKind.Similar) LeaveSimilar();
            foreach (var f in FolderNodes) f.IsSelected = kind == SortSourceKind.Folder && string.Equals(f.Path, folder, StringComparison.OrdinalIgnoreCase);
            foreach (var t in _tagNodes.Values) t.IsSelected = kind == SortSourceKind.Tag && t.Label.Id == labelId;
        }

        private DatabaseService.VideoQuery BuildQuery() => new(
            Status: SourceKind == SortSourceKind.Later ? WatchStatus.PlanToWatch : null,
            LabelId: SourceKind == SortSourceKind.Tag ? SourceLabelId : null,
            FolderPath: SourceKind == SortSourceKind.Folder ? SourceFolder : null,
            SortMode: SortMode,
            UnsortedOnly: SourceKind == SortSourceKind.Unsorted);

        /// <summary>一覧を読み直す（F5・別の場所・並べ順を変えたとき）。付いて「うすく」なっていた動画はここで外れる。</summary>
        public async Task ReloadListAsync()
        {
            Selection.Clear();
            if (IsSimilarSource) { await RunSimilarAsync(); return; }
            await Pager.ReloadAsync(BuildQuery());
            UpdateListSummary();
            if (_metaLoaded) ScheduleRecount();
        }

        private void UpdateListSummary()
        {
            if (IsSimilarSource) return;
            int faded = Pager.Cards.Count(c => c.IsDone);
            ListSummary = faded > 0 ? L.F("表示中 {0}（うすい {1}は、次に読み直すと消えます）", L.Videos(Pager.Total), L.Videos(faded)) : L.F("表示中 {0}", L.Videos(Pager.Total));
            IsEmptyList = Pager.Total == 0 && !Pager.IsLoading;
        }

        public string EmptyMessage => SourceKind switch
        {
            SortSourceKind.Unsorted => L.T("未仕分けの動画はありません。おつかれさまです。"),
            SortSourceKind.Later => L.T("「あとで」にした動画はありません。"),
            SortSourceKind.Similar => IsSimilarBusy ? "" : (SimilarStatus.Length > 0 ? SimilarStatus : L.T("似た動画は見つかりませんでした。")),
            _ => L.T("ここには動画がありません。")
        };

        /// <summary>この場所の条件に、まだ合っているか。合わなくなった動画は「うすく」して、読み直すまで残す。</summary>
        private bool Matches(VideoCardViewModel c) => SourceKind switch
        {
            SortSourceKind.Unsorted => c.Labels.Count == 0 && c.Status != WatchStatus.Trash,
            SortSourceKind.Later => c.Status == WatchStatus.PlanToWatch,
            SortSourceKind.Tag => c.HasLabel(SourceLabelId ?? -1) && c.Status != WatchStatus.Trash,
            _ => c.Status != WatchStatus.Trash
        };

        // ===== 選ぶ =====

        public async Task SelectAllAsync()
        {
            if (IsSimilarSource)
            {
                Selection.SetAll(SimilarCards.Select(c => c.Id));
                Selection.AnchorId = SimilarCards.FirstOrDefault()?.Id;
                Selection.LeadId = Selection.AnchorId;
                return;
            }
            try
            {
                var ids = await Db.GetAllVideoIdsAsync(Pager.Query ?? BuildQuery());
                Selection.SetAll(ids);
                Selection.AnchorId = Pager.Cards.FirstOrDefault()?.Id;
                Selection.LeadId = Selection.AnchorId;
            }
            catch (Exception ex) { Main.StatusBarText = L.F("すべてを選べませんでした: {0}", ex.Message); }
        }

        public void ClearSelection() => Selection.Clear();

        /// <summary>Enter・メニューキーの基準になる動画（いま動いている動画）。</summary>
        public VideoCardViewModel? PrimaryCard
        {
            get
            {
                if (Selection.LeadId is long id && FindCard(id) is { } c) return c;
                foreach (long sid in Selection.Ids) if (FindCard(sid) is { } f) return f;
                return null;
            }
        }

        private bool NeedSelection(List<long> ids)
        {
            if (ids.Count > 0) return true;
            Main.StatusBarText = L.T("先に一覧で動画を選んでください。");
            return false;
        }

        // ===== 印の操作（すべて UndoService を通す） =====

        private async Task RunOpAsync(Func<Task> op)
        {
            await _opGate.WaitAsync();
            try { await op(); }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppLog.Write($"仕分けの操作に失敗しました: {ex}");
                Main.StatusBarText = L.F("操作できませんでした: {0}", ex.Message);
            }
            finally { _opGate.Release(); }
        }

        private static (bool Unsorted, bool Later) Contribution(VideoCardViewModel c)
            => (c.Labels.Count == 0 && c.Status != WatchStatus.Trash, c.Status == WatchStatus.PlanToWatch);

        /// <summary>画面に出ている動画だけ直し、左の数（未仕分け・あとで）をメモリーで足し引きする。直した本数を返す。</summary>
        private int Mutate(IEnumerable<long> ids, Func<VideoCardViewModel, bool> change)
        {
            int changed = 0; long du = 0, dl = 0;
            foreach (long id in ids)
            {
                var card = FindCard(id);
                if (card == null) continue;
                var before = Contribution(card);
                if (change(card)) changed++;
                var after = Contribution(card);
                du += (after.Unsorted ? 1 : 0) - (before.Unsorted ? 1 : 0);
                dl += (after.Later ? 1 : 0) - (before.Later ? 1 : 0);
                card.IsDone = !Matches(card);
            }
            if (du != 0) UnsortedCount = Math.Max(0, UnsortedCount + du);
            if (dl != 0) LaterCount = Math.Max(0, LaterCount + dl);
            return changed;
        }

        private void AdjustLabelCount(long labelId, int delta)
        {
            int v = Math.Max(0, _perLabel.GetValueOrDefault(labelId) + delta);
            _perLabel[labelId] = v;
            if (_tagNodes.TryGetValue(labelId, out var node)) node.Count = v;
            foreach (var s in Slots) if (s.Label?.Id == labelId) s.Count = v;
        }

        /// <summary>1〜9・パレットのクリック：選んだ動画の全部に付いていれば外し、それ以外は全部に付ける。</summary>
        public Task ToggleSlotAsync(int number)
        {
            var label = Slots.FirstOrDefault(s => s.Number == number)?.Label;
            if (label == null)
            {
                Main.StatusBarText = L.F("枠 {0} は空です。「＋ タグを置く」から置けます。", number);
                return Task.CompletedTask;
            }
            return ToggleLabelAsync(label);
        }

        public async Task ToggleLabelAsync(LabelItem label)
        {
            var ids = Selection.Ids.ToList();
            if (!NeedSelection(ids)) return;
            await RunOpAsync(async () =>
            {
                var (added, n) = await Main.Undo.ToggleLabelAsync(ids, label.Id, label.Name);
                int loaded = Mutate(ids, c => added ? c.AddLabel(label) : c.RemoveLabel(label.Id));
                // 読み込んでいない動画（Ctrl+A で選んだ分）：未仕分けの中でタグを付けたなら、その分も未仕分けから減る。
                if (added && SourceKind == SortSourceKind.Unsorted && Selection.IsAllMatching)
                    UnsortedCount = Math.Max(0, UnsortedCount - Math.Max(0, n - loaded));
                AdjustLabelCount(label.Id, added ? n : -n);
                _selLabelCounts[label.Id] = added ? ids.Count : 0;
                UpdateSlotStates();
                Main.StatusBarText = added
                    ? L.F("タグ「{0}」を {1}に付けました。", label.Name, L.Videos(n))
                    : L.F("タグ「{0}」を {1}から外しました。", label.Name, L.Videos(n));
                AfterChange();
            });
        }

        /// <summary>右クリックのメニュー用：全部に付ける（すでに付いていれば何もしない）。</summary>
        public async Task AddLabelAsync(LabelItem label)
        {
            var ids = Selection.Ids.ToList();
            if (!NeedSelection(ids)) return;
            await RunOpAsync(async () =>
            {
                int n = await Main.Undo.AddLabelAsync(ids, label.Id, label.Name);
                int loaded = Mutate(ids, c => c.AddLabel(label));
                if (SourceKind == SortSourceKind.Unsorted && Selection.IsAllMatching)
                    UnsortedCount = Math.Max(0, UnsortedCount - Math.Max(0, n - loaded));
                AdjustLabelCount(label.Id, n);
                _selLabelCounts[label.Id] = ids.Count;
                UpdateSlotStates();
                Main.StatusBarText = L.F("タグ「{0}」を {1}に付けました。", label.Name, L.Videos(n));
                AfterChange();
            });
        }

        /// <summary>F：選んだ動画がすべて♥なら外し、そうでなければすべてに付ける。</summary>
        public async Task ToggleFavoriteAsync()
        {
            var ids = Selection.Ids.ToList();
            if (!NeedSelection(ids)) return;
            await RunOpAsync(async () =>
            {
                bool all = await AllAsync(ids, m => m.Favorite, c => c.IsFavorite);
                bool target = !all;
                int n = await Main.Undo.SetFavoriteAsync(ids, target);
                Mutate(ids, c => { if (c.IsFavorite == target) return false; c.IsFavorite = target; return true; });
                Main.StatusBarText = target ? L.F("{0}をお気に入りにしました。", L.Videos(n)) : L.F("{0}をお気に入りから外しました。", L.Videos(n));
                AfterChange();
            });
        }

        /// <summary>L：選んだ動画がすべて「あとで」なら外し、そうでなければすべてを「あとで」にする。1 本だけ選んでいるときは次へ進む。</summary>
        public async Task ToggleLaterAsync()
        {
            var ids = Selection.Ids.ToList();
            if (!NeedSelection(ids)) return;
            await RunOpAsync(async () =>
            {
                bool all = await AllAsync(ids, m => m.Status == WatchStatus.PlanToWatch, c => c.Status == WatchStatus.PlanToWatch);
                var target = all ? WatchStatus.Unwatched : WatchStatus.PlanToWatch;
                int n = await Main.Undo.SetStatusAsync(ids, target);
                Mutate(ids, c => { if (c.Status == target) return false; c.Status = target; return true; });
                Main.StatusBarText = target == WatchStatus.PlanToWatch ? L.F("{0}を「あとで」にしました。", L.Videos(n)) : L.F("{0}を「あとで」から外しました。", L.Videos(n));
                AdvanceIfSingle(ids);
                AfterChange();
            });
        }

        /// <summary>Del：選んだ動画を「いらない」にする（元の動画は消さない）。1 本だけ選んでいるときは次へ進む。</summary>
        public async Task TrashAsync()
        {
            var ids = Selection.Ids.ToList();
            if (!NeedSelection(ids)) return;
            await RunOpAsync(async () =>
            {
                int n = await Main.Undo.SetStatusAsync(ids, WatchStatus.Trash);
                Mutate(ids, c => { if (c.Status == WatchStatus.Trash) return false; c.Status = WatchStatus.Trash; return true; });
                Main.StatusBarText = L.F("{0}を「いらない」にしました（元の動画は消えません。Ctrl+Z で戻せます）。", L.Videos(n));
                AdvanceIfSingle(ids);
                AfterChange();
            });
        }

        /// <summary>画面に出ている動画はそのまま見て、出ていない動画（Ctrl+A の分）があれば DB で調べる。</summary>
        private async Task<bool> AllAsync(List<long> ids, Func<(bool Favorite, WatchStatus Status), bool> markTest, Func<VideoCardViewModel, bool> cardTest)
        {
            if (ids.All(id => FindCard(id) != null)) return ids.All(id => cardTest(FindCard(id)!));
            var marks = await Db.GetMarksAsync(ids);
            return marks.Count > 0 && marks.Values.All(m => markTest(m));
        }

        /// <summary>1 本だけ選んでいるとき（L・Del のあと）は、次の動画へ進む。1〜9・F では進まない。</summary>
        private void AdvanceIfSingle(List<long> ids)
        {
            if (ids.Count != 1 || Selection.IsAllMatching) return;
            var cards = ListCards;
            for (int i = 0; i < cards.Count; i++)
            {
                if (cards[i].Id != ids[0]) continue;
                if (i + 1 < cards.Count)
                {
                    Selection.SetSingle(cards[i + 1].Id);
                    RevealRequested?.Invoke(cards[i + 1]);
                }
                else if (!IsSimilarSource && Pager.HasMore) _ = Pager.LoadMoreAsync();
                return;
            }
        }

        private void AfterChange(int recountDelayMs = 600)
        {
            RefreshSuggestions();
            UpdateListSummary();   // うすくした本数をすぐ出す
            ScheduleRecount(recountDelayMs);
            DataChanged?.Invoke();
        }

        /// <summary>
        /// 左の数は、操作のあとすぐメモリーで直してある。そのあと少し待って、数え直しを 1 回だけ行い、
        /// 読み込んでいない動画ぶんなどの小さなずれをそろえる（1 回の集計。一覧は読み直さない）。
        /// </summary>
        private void ScheduleRecount(int delayMs = 600)
        {
            _recountCts?.Cancel();
            var cts = new CancellationTokenSource();
            _recountCts = cts;
            _ = RecountAsync(cts.Token, delayMs);
        }

        private async Task RecountAsync(CancellationToken ct, int delayMs)
        {
            try
            {
                if (delayMs > 0) await Task.Delay(delayMs, ct);
                var counts = await Db.GetSortCountsAsync(ct);
                if (ct.IsCancellationRequested) return;
                _perLabel = counts.PerLabel;
                UnsortedCount = counts.Unsorted;
                LaterCount = counts.Later;
                foreach (var (id, node) in _tagNodes) node.Count = _perLabel.GetValueOrDefault(id);
                foreach (var s in Slots) s.Count = s.Label == null ? 0 : _perLabel.GetValueOrDefault(s.Label.Id);
            }
            catch (OperationCanceledException) { }
            catch { /* 数え直せなくても、メモリーの数のまま */ }
        }

        // ===== 取り消し =====

        private void RefreshUndoText()
        {
            string? d = Main.Undo.LastDescription;
            CanUndo = d != null;
            UndoText = d ?? L.T("取り消すものはありません");
        }

        public async Task UndoAsync()
        {
            await RunOpAsync(async () =>
            {
                UndoService.UndoResult? r;
                try { r = await Main.Undo.UndoWithChangeAsync(); }
                catch (Exception ex)
                {
                    AppLog.Write($"取り消せませんでした: {ex}");
                    Main.StatusBarText = L.F("取り消せませんでした（{0}）。もう一度試せます。", ex.Message);
                    return;
                }
                if (r == null) { Main.StatusBarText = L.T("取り消すものはありません。"); return; }
                ApplyChangeToCards(r.Applied);
                await RefreshSelectionStateAsync();
                Main.StatusBarText = L.F("取り消しました：{0}", r.Description);
                AfterChange(recountDelayMs: 0);   // 読み込んでいない動画ぶんの数のずれを、すぐそろえる
            });
        }

        /// <summary>取り消しで DB に書いた変更を、画面に出ている動画へも反映する。</summary>
        private void ApplyChangeToCards(DatabaseService.MarkChange c)
        {
            foreach (var g in c.AddLabels.GroupBy(x => x.LabelId))
            {
                var label = LabelById(g.Key);
                AdjustLabelCount(g.Key, g.Count());
                if (label != null) Mutate(g.Select(x => x.VideoId), card => card.AddLabel(label));
            }
            foreach (var g in c.RemoveLabels.GroupBy(x => x.LabelId))
            {
                AdjustLabelCount(g.Key, -g.Count());
                Mutate(g.Select(x => x.VideoId), card => card.RemoveLabel(g.Key));
            }
            foreach (var kv in c.Favorite)
                Mutate(new[] { kv.Key }, card => { if (card.IsFavorite == kv.Value) return false; card.IsFavorite = kv.Value; return true; });
            foreach (var kv in c.Status)
                Mutate(new[] { kv.Key }, card => { if (card.Status == kv.Value) return false; card.Status = kv.Value; return true; });
        }

        // ===== タグを作る・枠を動かす =====

        public async Task CreateTagAsync()
        {
            string name = NewTagText.Trim();
            if (name.Length == 0) return;
            var ids = Selection.Ids.ToList();
            long? groupId = SelectedTab?.GroupId;
            int? slot = _pendingSlot;
            _pendingSlot = null;
            await RunOpAsync(async () =>
            {
                var label = await Db.CreateOrGetLabelAsync(name, groupId: groupId);
                if (slot.HasValue && label.GroupId == groupId && label.PaletteSlot != slot)
                    await Db.SetLabelPaletteSlotAsync(label.Id, slot.Value);
                await ReloadMetaAsync();
                await Main.RefreshLabelsAsync();
                NewTagText = "";
                label = LabelById(label.Id) ?? label;
                if (ids.Count > 0)
                {
                    int n = await Main.Undo.AddLabelAsync(ids, label.Id, label.Name);
                    int loaded = Mutate(ids, c => c.AddLabel(label));
                    if (SourceKind == SortSourceKind.Unsorted && Selection.IsAllMatching)
                        UnsortedCount = Math.Max(0, UnsortedCount - Math.Max(0, n - loaded));
                    AdjustLabelCount(label.Id, n);
                    _selLabelCounts[label.Id] = ids.Count;
                    UpdateSlotStates();
                    Main.StatusBarText = L.F("タグ「{0}」を作って、{1}に付けました。", label.Name, L.Videos(n));
                    AfterChange();
                }
                else Main.StatusBarText = L.F("タグ「{0}」を作りました。", label.Name);
            });
        }

        /// <summary>空の枠から「新しいタグ」：作ったタグを、その枠に置く。</summary>
        public void BeginNewTagInSlot(int number)
        {
            _pendingSlot = number;
            RequestFocusTagBox();
        }

        /// <summary>ドラッグでの入れかえ・枠への置きなおし（number が null なら枠からはずす）。</summary>
        public async Task PlaceLabelAsync(long labelId, int? number)
        {
            await RunOpAsync(async () =>
            {
                await Db.SetLabelPaletteSlotAsync(labelId, number);
                await ReloadMetaAsync();
                await Main.RefreshLabelsAsync();
            });
        }

        // ===== 左の欄の整理（タグ・グループ） =====

        private async Task AfterTagStructureChangeAsync(bool reloadList)
        {
            await ReloadMetaAsync();
            await Main.RefreshLabelsAsync();
            // 似た動画を見ているときは、名前・色・タグを変えるたびに探し直さない（まとまりはそのまま）。
            if (reloadList && !IsSimilarSource) await ReloadListAsync();
            DataChanged?.Invoke();
        }

        public async Task CreateGroupAsync(string name)
        {
            try { var g = await Db.CreateTagGroupAsync(name); await AfterTagStructureChangeAsync(false); SelectedTab = Tabs.FirstOrDefault(t => t.GroupId == g.Id) ?? SelectedTab; }
            catch (Exception ex) { Main.StatusBarText = ex.Message; }
        }

        public async Task RenameGroupAsync(long groupId, string name)
        {
            try { await Db.RenameTagGroupAsync(groupId, name); await AfterTagStructureChangeAsync(false); }
            catch (Exception ex) { Main.StatusBarText = ex.Message; }
        }

        public async Task SetGroupColorAsync(long groupId, string hex)
        {
            try { await Db.SetTagGroupColorAsync(groupId, hex); await AfterTagStructureChangeAsync(true); }
            catch (Exception ex) { Main.StatusBarText = ex.Message; }
        }

        public async Task MoveGroupAsync(long groupId, int direction)
        {
            try { await Db.MoveTagGroupOrderAsync(groupId, direction); await AfterTagStructureChangeAsync(false); }
            catch (Exception ex) { Main.StatusBarText = ex.Message; }
        }

        public async Task DeleteGroupAsync(long groupId)
        {
            try { await Db.DeleteTagGroupAsync(groupId); await AfterTagStructureChangeAsync(true); Main.StatusBarText = L.T("グループを消しました（中のタグは「グループなし」へ移りました）。"); }
            catch (Exception ex) { Main.StatusBarText = ex.Message; }
        }

        public async Task RenameTagAsync(long labelId, string name)
        {
            try
            {
                await Db.RenameLabelAsync(labelId, name);
                // 見ているタグなら、見出しの名前も新しくする。
                if (SourceKind == SortSourceKind.Tag && SourceLabelId == labelId) SourceTitle = L.F("タグ「{0}」", name);
                await AfterTagStructureChangeAsync(true);
                Main.StatusBarText = L.T("タグの名前を変えました。");
            }
            catch (Exception ex) { Main.StatusBarText = ex.Message; }
        }

        public async Task MergeTagAsync(LabelItem source, LabelItem target)
        {
            try
            {
                await Db.MergeLabelsAsync(source.Id, target.Id);
                Main.Undo.RemoveEntriesForLabel(source.Id);   // なくなったタグを戻そうとしないように
                bool wasSource = SourceKind == SortSourceKind.Tag && SourceLabelId == source.Id;
                if (wasSource) await ShowUnsortedAsync();
                await AfterTagStructureChangeAsync(!wasSource);   // 見ていたタグなら、上で読み直し済み（2 回読まない）
                Main.StatusBarText = L.F("「{0}」を「{1}」にまとめました。", source.Name, target.Name);
            }
            catch (Exception ex) { Main.StatusBarText = L.F("まとめられませんでした: {0}", ex.Message); }
        }

        public async Task DeleteTagAsync(LabelItem label)
        {
            try
            {
                await Db.DeleteLabelAsync(label.Id);
                Main.Undo.RemoveEntriesForLabel(label.Id);
                bool wasSource = SourceKind == SortSourceKind.Tag && SourceLabelId == label.Id;
                if (wasSource) await ShowUnsortedAsync();
                await AfterTagStructureChangeAsync(!wasSource);   // 見ていたタグなら、上で読み直し済み（2 回読まない）
                Main.StatusBarText = L.T("タグを消しました（動画は消えません）。");
            }
            catch (Exception ex) { Main.StatusBarText = L.F("タグを消せませんでした: {0}", ex.Message); }
        }

        public async Task MoveTagToGroupAsync(long labelId, long? groupId)
        {
            try { await Db.SetLabelGroupAsync(labelId, groupId); await AfterTagStructureChangeAsync(true); }
            catch (Exception ex) { Main.StatusBarText = ex.Message; }
        }

        // ===== 再生の窓・再生の記録とのやりとり =====

        public VideoCardViewModel? FindCardByPath(string path)
            => (IsSimilarSource ? SimilarCards.FirstOrDefault(c => string.Equals(c.FilePath, path, StringComparison.OrdinalIgnoreCase)) : null)
               ?? Pager.FindByPath(path);

        public Task<VideoCardViewModel?> GetNeighborAsync(string path, int delta)
        {
            if (!IsSimilarSource) return Pager.GetNeighborAsync(path, delta);
            int i = -1;
            for (int k = 0; k < SimilarCards.Count; k++)
                if (string.Equals(SimilarCards[k].FilePath, path, StringComparison.OrdinalIgnoreCase)) { i = k; break; }
            int t = i + delta;
            return Task.FromResult(i >= 0 && t >= 0 && t < SimilarCards.Count ? SimilarCards[t] : null);
        }

        /// <summary>右クリックのメニュー用：選んだ動画に、そのタグがどれだけ付いているか。0＝付いていない、1＝一部、2＝全部。</summary>
        public int LabelStateForMenu(long labelId) => StateOf(labelId);

        // ===== タグの候補（4-7） =====

        /// <summary>
        /// 選んでいる動画に合う候補を作り直す。何本も選んでいるときは、全部に共通するものだけ。
        /// 画面に読み込んでいない動画を含む選び（たくさん選んだとき）は、全部を確かめられないので出さない。
        /// </summary>
        private void RefreshSuggestions()
        {
            Suggestions.Clear();
            int n = Selection.Count;
            if (n == 0) { SuggestionHint = L.T("動画を選ぶと、候補が出ます。"); return; }
            if (n > 2000) { SuggestionHint = L.T("たくさん選んでいるときは、候補を出しません。"); return; }
            var vids = new List<SuggestVideo>(n);
            foreach (long id in Selection.Ids)
            {
                var c = FindCard(id);
                if (c == null) { SuggestionHint = L.T("読み込んでいない動画を選んでいるときは、候補を出しません。"); return; }
                vids.Add(new SuggestVideo(c.FilePath, c.Model.Height, c.Model.DurationSec, c.Labels.Select(l => l.Id).ToHashSet()));
            }
            foreach (var s in TagSuggester.Suggest(vids, Main.RegisteredFolders, _labels)) Suggestions.Add(s);
            SuggestionHint = Suggestions.Count == 0 ? (n == 1 ? L.T("この動画に合う候補はありません。") : L.T("選んだ動画に共通する候補はありません。")) : "";
        }

        /// <summary>候補をクリック：今あるタグなら選んだ動画に付ける。「新しいタグ」なら、作って付ける。</summary>
        public async Task AcceptSuggestionAsync(TagSuggestion s)
        {
            if (s.LabelId is long id)
            {
                var label = LabelById(id);
                if (label != null) await AddLabelAsync(label);
                return;
            }
            NewTagText = s.Name;
            await CreateTagAsync();
        }

        // ===== フォルダ名から付ける（4-3・4-7） =====

        /// <summary>
        /// 今の一覧のすべて（読み込んだ分だけでなく、条件に合うすべて）について、付けるタグの計画を作る（まだ付けない）。
        /// 登録元から動画までのフォルダの名前のうち、今あるタグと同じ名前のものだけ。タグは作らない。
        /// </summary>
        public async Task<FolderTagPlan?> PlanFolderTagsAsync()
        {
            if (IsSimilarSource) return null;
            try
            {
                var videos = await Db.GetPathsWithLabelsForQueryAsync(Pager.Query ?? BuildQuery());
                return TagSuggester.PlanFolderTags(videos, Main.RegisteredFolders, _labels);
            }
            catch (Exception ex)
            {
                Main.StatusBarText = L.F("フォルダー名の候補を調べられませんでした: {0}", ex.Message);
                return null;
            }
        }

        /// <summary>計画のとおりに、1 つのトランザクション・1 つの取り消しで付ける。</summary>
        public async Task ApplyFolderTagsAsync(FolderTagPlan plan)
        {
            if (plan.IsEmpty) return;
            await RunOpAsync(async () =>
            {
                int n = await Main.Undo.AddLabelsAsync(plan.Pairs,
                    L.F("フォルダー名のタグを {0}に付けた（{1:N0} 種類）", L.Videos(plan.VideoCount), plan.TagCount));
                var change = new DatabaseService.MarkChange();
                change.AddLabels.AddRange(plan.Pairs);
                ApplyChangeToCards(change);
                await RefreshSelectionStateAsync();
                Main.StatusBarText = L.F("フォルダー名から、{0}に {1:N0} 種類のタグを付けました（Ctrl+Z で戻せます）。", L.Videos(plan.VideoCount), plan.TagCount);
                AfterChange(recountDelayMs: 0);
            });
        }

        // ===== 似た動画（4-8） =====

        /// <summary>「止める」：探すのを止める（似た動画の画面のまま、止めたことを知らせる）。</summary>
        public void CancelSimilar() => _similarCts?.Cancel();

        /// <summary>
        /// 似た動画から別の場所へ移った：探すのを止め、似た動画の一覧を空にする。
        /// _similarCts を外すので、遅れて終わった探しは、一覧や「動画はありません」の文に触らない。
        /// 一覧を空にしておくので、次に開いたとき、古い一覧を作り直す手間がかからない。
        /// </summary>
        private void LeaveSimilar()
        {
            var cts = _similarCts;
            _similarCts = null;
            cts?.Cancel();
            IsSimilarBusy = false;
            if (SimilarCards.Count > 0) SimilarCards.Clear();
            _similarById.Clear();
        }

        /// <summary>止めたあと、似た動画を探す作業（ハッシュの保存まで）が終わるまで待つ（DB の復元の前に使う）。</summary>
        public async Task WaitSimilarIdleAsync()
        {
            _similarCts?.Cancel();
            try { await _similarFindTask; } catch { /* 失敗は探した側で知らせている */ }
        }

        private async Task RunSimilarAsync()
        {
            _similarCts?.Cancel();
            var cts = new CancellationTokenSource();
            _similarCts = cts;
            SimilarCards.Clear();
            _similarById.Clear();
            IsSimilarBusy = true;
            SimilarProgress = 0;
            SimilarStatus = L.T("準備しています…");
            ListSummary = "";
            IsEmptyList = false;
            OnPropertyChanged(nameof(EmptyMessage));
            try
            {
                var progress = new Progress<SimilarVideoService.Progress>(p =>
                {
                    if (!ReferenceEquals(_similarCts, cts)) return;
                    SimilarStatus = p.Text;
                    SimilarProgress = p.Fraction;
                });
                var findTask = Main.SimilarFinder.FindAsync(progress, cts.Token);
                _similarFindTask = findTask;
                var groups = await findTask;
                cts.Token.ThrowIfCancellationRequested();
                SimilarStatus = L.T("一覧を作っています…");
                var ids = groups.SelectMany(g => g.Members.Select(m => m.Id)).ToList();
                var items = await Task.Run(() => Db.GetVideosByIdsAsync(ids, AppPaths.ThumbnailRoot, cts.Token), cts.Token);
                if (!ReferenceEquals(_similarCts, cts)) return;
                cts.Token.ThrowIfCancellationRequested();

                var cards = new List<VideoCardViewModel>();
                int groupCount = 0;
                foreach (var g in groups)
                {
                    var members = g.Members.Where(m => items.ContainsKey(m.Id)).Select(m => new VideoCardViewModel(items[m.Id])).ToList();
                    var best = members.FirstOrDefault(c => c.Id == g.Best.Id);
                    if (members.Count < 2 || best == null) continue;
                    best.IsKeep = true;
                    members.Remove(best);
                    members.Insert(0, best);
                    var group = members;
                    members[0].Header = new ListHeader(L.F("{0}・いちばん良いのは {1}", L.Videos(members.Count), best.FileName),
                        L.T("残すもの以外をいらないに"), new AsyncRelayCommand(() => TrashOthersAsync(group)));
                    cards.AddRange(members);
                    groupCount++;
                }
                foreach (var c in cards) _similarById[c.Id] = c;
                SimilarCards.AddRange(cards);
                ListSummary = groupCount == 0 ? "" : L.F("{0}・{1}", L.N(groupCount, "まとまり", "group", "groups"), L.Videos(cards.Count));
                SimilarStatus = groupCount == 0 ? L.T("似た動画は見つかりませんでした。") : L.F("{0}が見つかりました。", L.N(groupCount, "まとまり", "group", "groups"));
            }
            catch (OperationCanceledException)
            {
                if (ReferenceEquals(_similarCts, cts)) SimilarStatus = L.T("途中で止めました。もう一度開くと、調べた分は覚えているので、続きから速く進みます。");
            }
            catch (Exception ex)
            {
                AppLog.Write($"似た動画を探せませんでした: {ex}");
                SimilarStatus = L.F("探せませんでした: {0}", ex.Message);
            }
            finally
            {
                if (ReferenceEquals(_similarCts, cts) && IsSimilarSource)
                {
                    IsSimilarBusy = false;
                    IsEmptyList = SimilarCards.Count == 0;
                    OnPropertyChanged(nameof(EmptyMessage));
                }
            }
        }

        /// <summary>見出しの「残すもの以外をいらないに」：そのまとまりの、残す 1 本以外をいらないにする（Ctrl+Z で戻せる）。</summary>
        public async Task TrashOthersAsync(IReadOnlyList<VideoCardViewModel> group)
        {
            var ids = group.Where(c => !c.IsKeep && c.Status != WatchStatus.Trash).Select(c => c.Id).ToList();
            if (ids.Count == 0) { Main.StatusBarText = L.T("いらないにするものはありません。"); return; }
            await RunOpAsync(async () =>
            {
                int n = await Main.Undo.SetStatusAsync(ids, WatchStatus.Trash);
                Mutate(ids, c => { if (c.Status == WatchStatus.Trash) return false; c.Status = WatchStatus.Trash; return true; });
                Main.StatusBarText = L.F("残す 1 本以外の {0}を「いらない」にしました（元の動画は消えません。Ctrl+Z で戻せます）。", L.Videos(n));
                AfterChange();
            });
        }
    }
}
