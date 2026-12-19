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
using EnjoypcMovies.Models;
using EnjoypcMovies.Services;

namespace EnjoypcMovies.ViewModels
{
    public enum SearchLibrary { All, Recent, Favorite, Later, Trash }

    /// <summary>左の欄のスマートフォルダ 1 つ（保存した検索の言葉）。</summary>
    public sealed partial class SmartFolderNode : ObservableObject
    {
        public SmartFolderItem Item { get; }
        public SmartFolderNode(SmartFolderItem item) { Item = item; }
        public string Name => Item.Name;
        public string Query => Item.Query;
        [ObservableProperty] private bool _isSelected;
    }

    /// <summary>右の「詳しく」のタグ 1 つ。State は選んだ動画に対して：0＝付いていない、1＝一部、2＝全部。</summary>
    public sealed partial class DetailTag : ObservableObject
    {
        public LabelItem Label { get; }
        public DetailTag(LabelItem label) { Label = label; }
        public string Name => Label.Name;
        public string ColorHex => Label.ColorHex;
        [ObservableProperty] private int _state;
    }

    /// <summary>右の「詳しく」のタググループ（グループごとに並べる）。</summary>
    public sealed class DetailTagGroup
    {
        public string Name { get; }
        public string ColorHex { get; }
        public ObservableCollection<DetailTag> Tags { get; } = new();
        public DetailTagGroup(string name, string colorHex) { Name = name; ColorHex = colorHex; }
    }

    /// <summary>
    /// サーチ（探して見る）の画面の状態と操作。左の欄（ライブラリ・スマートフォルダ・タグ・フォルダ）、検索欄、一覧（格子／行）、右の「詳しく」。
    /// 一覧・選び・取り消しは、仕分けの画面と同じ部品（<see cref="VideoPager"/>・<see cref="SelectionModel"/>・<see cref="UndoService"/>）を使う。
    /// 動画への印の操作は必ず <see cref="UndoService"/> を通す（Ctrl+Z で戻せるように）。
    /// </summary>
    public sealed partial class SearchViewModel : ObservableObject
    {
        private readonly SemaphoreSlim _opGate = new(1, 1);
        private CancellationTokenSource? _debounceCts;
        private CancellationTokenSource? _recountCts;
        private int _selectionGen;
        private List<TagGroupItem> _groups = new();
        private List<LabelItem> _labels = new();
        private Dictionary<long, int> _perLabel = new();
        private Dictionary<long, int> _selLabelCounts = new();
        private readonly Dictionary<long, TagNode> _tagNodes = new();
        private readonly Dictionary<long, PickTag> _pickTags = new();
        private Dictionary<long, int> _tagUses = new();
        private readonly HashSet<long> _collapsedGroups = new();
        private bool _noGroupCollapsed;
        private bool _includesTrash;
        private bool _dirty = true;
        private bool _suppressSearchReload;

        public MainViewModel Main { get; }
        public DatabaseService Db => Main.Db;
        public VideoPager Pager { get; }
        public SelectionModel Selection { get; } = new();

        public ObservableCollection<TagGroupNode> GroupNodes { get; } = new();
        public ObservableCollection<FolderNode> FolderNodes { get; } = new();
        public ObservableCollection<SmartFolderNode> SmartFolders { get; } = new();
        public ObservableCollection<DetailTagGroup> DetailGroups { get; } = new();
        /// <summary>検索欄の下の「よく使う」のタグ（サーチで選んだ回数の多い順）。</summary>
        public ObservableCollection<PickTag> FrequentTags { get; } = new();
        /// <summary>「すべてのタグ」の一覧（グループごと）。</summary>
        public ObservableCollection<PickTagGroup> PickerGroups { get; } = new();

        /// <summary>次へ進んだ・選びが動いたとき、その動画を見える所までスクロールしてほしい。</summary>
        public event Action<VideoCardViewModel>? RevealRequested;
        /// <summary>「詳しく」のタグを付ける欄にカーソルを移してほしい（Ctrl+T）。</summary>
        public event Action? FocusTagBoxRequested;

        public bool IsShown { get; private set; }

        // ===== 場所・検索（左の欄・検索欄） =====
        [ObservableProperty] private SearchLibrary _library = SearchLibrary.All;
        [ObservableProperty] private string _searchText = "";
        [ObservableProperty] private string? _selectedFolder;
        [ObservableProperty] private SmartFolderNode? _selectedSmartFolder;
        [ObservableProperty] private string _unreadableText = "";
        public bool HasUnreadable => UnreadableText.Length > 0;
        public bool IsLibraryAll => Library == SearchLibrary.All;
        public bool IsLibraryRecent => Library == SearchLibrary.Recent;
        public bool IsLibraryFavorite => Library == SearchLibrary.Favorite;
        public bool IsLibraryLater => Library == SearchLibrary.Later;
        public bool IsLibraryTrash => Library == SearchLibrary.Trash;

        // ===== 検索欄の下のタグ（よく使う・すべてのタグ） =====
        [ObservableProperty] private string _tagFilterText = "";
        [ObservableProperty] private int _selectedTagCount;
        [ObservableProperty] private bool _hasTagFilterMatches = true;
        public bool HasTags => _labels.Count > 0;
        public bool HasSelectedTags => SelectedTagCount > 0;
        public string SelectedTagText => SelectedTagCount > 0 ? L.F("{0} つ選んでいます", SelectedTagCount) : L.T("まだ選んでいません");

        // ===== 一覧の見せ方 =====
        [ObservableProperty] private bool _isGridView;
        [ObservableProperty] private int _tileSize;
        [ObservableProperty] private string _sortMode = "DEFAULT";
        [ObservableProperty] private string _selectionText = "";
        [ObservableProperty] private string _listSummary = "";
        [ObservableProperty] private bool _isEmptyList;
        [ObservableProperty] private bool _hasSelection;
        public bool IsRowView { get => !IsGridView; set { if (value) IsGridView = false; } }
        public bool IsTileSmall { get => TileSize == 0; set { if (value) TileSize = 0; } }
        public bool IsTileMedium { get => TileSize == 1; set { if (value) TileSize = 1; } }
        public bool IsTileLarge { get => TileSize == 2; set { if (value) TileSize = 2; } }

        // ===== 右の「詳しく」 =====
        [ObservableProperty] private VideoCardViewModel? _detailCard;
        [ObservableProperty] private string _newTagText = "";
        [ObservableProperty] private string _detailSummary = "";

        public SearchViewModel(MainViewModel main)
        {
            Main = main;
            Pager = new VideoPager(main.Db, AppPaths.ThumbnailRoot);
            var s = main.Settings.Current;
            _isGridView = s.SearchGridView;
            _tileSize = Math.Clamp(s.SearchTileSize, 0, 2);
            Pager.StateChanged += () => Application.Current.Dispatcher.InvokeAsync(UpdateListSummary);
            Pager.Error += msg => Application.Current.Dispatcher.InvokeAsync(() => Main.StatusBarText = msg);
            Selection.Changed += OnSelectionChanged;
        }

        partial void OnIsGridViewChanged(bool value)
        {
            OnPropertyChanged(nameof(IsRowView));
            if (Main.Settings.Current.SearchGridView == value) return;
            Main.Settings.Current.SearchGridView = value;
            Main.TrySaveSettings();
        }

        partial void OnTileSizeChanged(int value)
        {
            OnPropertyChanged(nameof(IsTileSmall)); OnPropertyChanged(nameof(IsTileMedium)); OnPropertyChanged(nameof(IsTileLarge));
            if (Main.Settings.Current.SearchTileSize == value) return;
            Main.Settings.Current.SearchTileSize = value;
            Main.TrySaveSettings();
        }

        partial void OnSortModeChanged(string value) { if (IsShown) _ = ReloadListAsync(); }

        partial void OnLibraryChanged(SearchLibrary value)
        {
            OnPropertyChanged(nameof(IsLibraryAll)); OnPropertyChanged(nameof(IsLibraryRecent)); OnPropertyChanged(nameof(IsLibraryFavorite));
            OnPropertyChanged(nameof(IsLibraryLater)); OnPropertyChanged(nameof(IsLibraryTrash));
        }

        partial void OnUnreadableTextChanged(string value) => OnPropertyChanged(nameof(HasUnreadable));

        /// <summary>検索欄の文字が変わった。入力のたびに探さず、最後の変更から 250ms 後に読む。</summary>
        partial void OnSearchTextChanged(string value)
        {
            UpdateUnreadable(value);
            SyncPickedTags();
            OnPropertyChanged(nameof(CanSaveSmartFolder));
            if (_suppressSearchReload) return;
            if (SelectedSmartFolder != null && !string.Equals(SelectedSmartFolder.Query, value.Trim(), StringComparison.Ordinal))
                SelectSmartFolderNode(null);
            if (!IsShown) return;
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            var cts = new CancellationTokenSource();
            _debounceCts = cts;
            _ = DebouncedReloadAsync(cts.Token);
        }

        private async Task DebouncedReloadAsync(CancellationToken ct)
        {
            try
            {
                await Task.Delay(250, ct);
                ct.ThrowIfCancellationRequested();
                await ReloadListAsync();
            }
            catch (OperationCanceledException) { /* 新しい入力があった */ }
        }

        private void UpdateUnreadable(string text)
        {
            var parsed = SearchQueryParser.Parse(text);
            UnreadableText = parsed.Unreadable.Count == 0
                ? ""
                : L.T("この部分は言葉として探しました：") + string.Join(L.En ? " " : "　", parsed.Unreadable.Distinct());
        }

        // ===== 出す・隠す =====

        public void MarkDirty() => _dirty = true;

        /// <summary>画面を開いた：左の欄を読み直す。仕分けなどでデータが変わっていた（または初めて）なら、一覧も読み直す。</summary>
        public async Task OnShownAsync()
        {
            IsShown = true;
            await ReloadMetaAsync();
            if (_dirty) await ReloadListAsync();
        }

        public void OnHidden() => IsShown = false;

        /// <summary>F5：左の欄と一覧を読み直す。</summary>
        public async Task ReloadMetaAndListAsync()
        {
            await ReloadMetaAsync();
            await ReloadListAsync();
        }

        private CancellationTokenSource? _notifyCts;
        private bool _notifyReloadList;

        /// <summary>スキャンの終わり・フォルダの変更など、外でライブラリが変わった。少し待ってまとめて読み直す。</summary>
        public void NotifyLibraryChanged(bool reloadList)
        {
            if (reloadList) _dirty = true;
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
            if (list) await ReloadListAsync();
        }

        // ===== 左の欄を読む =====

        public async Task ReloadMetaAsync()
        {
            try
            {
                var groups = await Db.GetTagGroupsAsync();
                var labels = await Db.GetLabelsAsync();
                var counts = await Db.GetSortCountsAsync();
                var smart = await Db.GetSmartFoldersAsync();
                var uses = await Db.GetTagSearchUsesAsync();
                _groups = groups; _labels = labels; _perLabel = counts.PerLabel; _tagUses = uses;
                BuildTagTree();
                BuildPickTags();
                BuildSmartFolders(smart);
                BuildDetailGroups();
                await BuildFoldersAsync();
            }
            catch (Exception ex)
            {
                Main.StatusBarText = L.F("サーチの画面を読めませんでした: {0}", ex.Message);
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
                    var t = new TagNode(l, _perLabel.GetValueOrDefault(l.Id));
                    node.Tags.Add(t);
                    _tagNodes[l.Id] = t;
                }
            }
            foreach (var g in _groups)
            {
                var node = new TagGroupNode(g.Id, g.Name, g.ColorHex) { IsExpanded = !_collapsedGroups.Contains(g.Id) };
                Fill(node, g.Id);
                if (node.Tags.Count > 0) GroupNodes.Add(node);
            }
            var none = new TagGroupNode(null, L.T("グループなし"), TagGroupItem.NoGroupColor) { IsExpanded = !_noGroupCollapsed };
            Fill(none, null);
            if (none.Tags.Count > 0) GroupNodes.Add(none);
        }

        private void BuildSmartFolders(List<SmartFolderItem> items)
        {
            long? keep = SelectedSmartFolder?.Item.Id;
            SmartFolders.Clear();
            foreach (var it in items) SmartFolders.Add(new SmartFolderNode(it) { IsSelected = it.Id == keep });
            SelectedSmartFolder = SmartFolders.FirstOrDefault(n => n.IsSelected);
        }

        private async Task BuildFoldersAsync()
        {
            var nodes = new List<FolderNode>();
            foreach (string folder in Main.RegisteredFolders.ToList())
            {
                long n = 0;
                try { n = await Db.CountVideosAsync(new DatabaseService.VideoQuery(FolderPath: folder)); } catch { /* 数えられなくても一覧は出す */ }
                nodes.Add(new FolderNode(folder, n) { IsWatched = Main.IsWatched(folder), IsSelected = string.Equals(SelectedFolder, folder, StringComparison.OrdinalIgnoreCase) });
            }
            FolderNodes.Clear();
            foreach (var n in nodes) FolderNodes.Add(n);
            if (SelectedFolder != null && !FolderNodes.Any(f => f.IsSelected)) SelectedFolder = null;
        }

        private void BuildDetailGroups()
        {
            DetailGroups.Clear();
            foreach (var g in _groups)
            {
                var dg = new DetailTagGroup(g.Name, g.ColorHex);
                foreach (var l in _labels.Where(x => x.GroupId == g.Id)) dg.Tags.Add(new DetailTag(l));
                if (dg.Tags.Count > 0) DetailGroups.Add(dg);
            }
            var none = new DetailTagGroup(L.T("グループなし"), TagGroupItem.NoGroupColor);
            foreach (var l in _labels.Where(x => x.GroupId == null)) none.Tags.Add(new DetailTag(l));
            if (none.Tags.Count > 0) DetailGroups.Add(none);
            UpdateDetailStates();
        }

        public IReadOnlyList<TagGroupItem> Groups => _groups;
        public IReadOnlyList<LabelItem> AllTags => _labels;
        private LabelItem? LabelById(long id) => _labels.FirstOrDefault(l => l.Id == id);

        // ===== 検索欄の下のタグ（よく使う・すべてのタグ） =====

        /// <summary>「よく使う」と「すべてのタグ」を作り直す。「よく使う」の並びは、ここでだけ変わる（押している最中に動かないように）。</summary>
        private void BuildPickTags()
        {
            _pickTags.Clear();
            foreach (var l in _labels) _pickTags[l.Id] = new PickTag(l, _perLabel.GetValueOrDefault(l.Id));

            FrequentTags.Clear();
            foreach (var l in TagPickRules.PickFrequent(_labels, _tagUses, _perLabel)) FrequentTags.Add(_pickTags[l.Id]);

            PickerGroups.Clear();
            foreach (var g in _groups)
            {
                var pg = new PickTagGroup(g.Name, g.ColorHex);
                foreach (var l in _labels.Where(x => x.GroupId == g.Id)) pg.Tags.Add(_pickTags[l.Id]);
                if (pg.Tags.Count > 0) PickerGroups.Add(pg);
            }
            var none = new PickTagGroup(L.T("グループなし"), TagGroupItem.NoGroupColor);
            foreach (var l in _labels.Where(x => x.GroupId == null)) none.Tags.Add(_pickTags[l.Id]);
            if (none.Tags.Count > 0) PickerGroups.Add(none);

            OnPropertyChanged(nameof(HasTags));
            ApplyTagFilter();
            SyncPickedTags();
        }

        /// <summary>検索欄の文字から、どのタグを選んでいるかを決め直す。OR でつないだタグだけの形でないときは、印を全部外す。</summary>
        private void SyncPickedTags()
        {
            var names = TagPickRules.ReadOrTags(SearchText) ?? Array.Empty<string>();
            int n = 0;
            foreach (var t in _pickTags.Values)
            {
                t.IsSelected = names.Any(x => TagPickRules.SameName(x, t.Name));
                if (t.IsSelected) n++;
            }
            SelectedTagCount = n;
        }

        partial void OnSelectedTagCountChanged(int value)
        {
            OnPropertyChanged(nameof(HasSelectedTags));
            OnPropertyChanged(nameof(SelectedTagText));
        }

        partial void OnTagFilterTextChanged(string value) => ApplyTagFilter();

        private void ApplyTagFilter()
        {
            bool any = false;
            foreach (var g in PickerGroups)
            {
                bool groupAny = false;
                foreach (var t in g.Tags)
                {
                    t.IsVisible = TagPickRules.MatchesFilter(t.Name, TagFilterText);
                    groupAny |= t.IsVisible;
                }
                g.IsVisible = groupAny;
                any |= groupAny;
            }
            HasTagFilterMatches = any || PickerGroups.Count == 0;
        }

        /// <summary>
        /// 検索欄の下のタグを押した：選んでいなければ足し、選んでいれば外す。いくつも選ぶと「どれか 1 つでも付いた動画」（#a OR #b）。
        /// 検索欄がタグだけの形でないとき（言葉などが入っているとき）は、このタグだけの検索に置きかえる。
        /// </summary>
        public void TogglePickTag(PickTag tag)
        {
            bool wasEmpty = SelectedTagCount == 0;
            string text = TagPickRules.Toggle(SearchText, tag.Name, out bool added);
            if (added) RecordTagUse(tag.Label.Id);
            // 左のタグの一覧と同じく、タグで探し始めるときは「すべて」の中から探す。
            if (wasEmpty && text.Length > 0 && Library != SearchLibrary.All) Library = SearchLibrary.All;
            SearchText = text;
        }

        /// <summary>「選んだのを外す」：選んだタグを全部外す（検索欄を空にする）。</summary>
        public void ClearPickedTags()
        {
            if (SelectedTagCount == 0) return;
            SearchText = "";
        }

        /// <summary>サーチでタグを選んだ回数を 1 つ足す（「よく使う」の並びは、次に読み直したとき変わる）。</summary>
        private void RecordTagUse(long labelId)
        {
            _tagUses[labelId] = _tagUses.GetValueOrDefault(labelId) + 1;
            _ = RecordTagUseAsync(labelId);
        }

        private async Task RecordTagUseAsync(long labelId)
        {
            try { await Db.RecordTagSearchUseAsync(labelId); }
            catch (Exception ex) { AppLog.Write($"タグを選んだ回数を記録できませんでした: {ex.Message}"); }
        }

        // ===== 場所を選ぶ =====

        public Task ShowLibraryAsync(SearchLibrary lib)
        {
            Library = lib;
            return ReloadListAsync();
        }

        /// <summary>「すべて」：検索欄を空にして、フォルダ・スマートフォルダの絞りも外し、全部を出す。</summary>
        public Task ShowAllAsync()
        {
            Library = SearchLibrary.All;
            if (SelectedFolder != null) { SelectedFolder = null; foreach (var n in FolderNodes) n.IsSelected = false; }
            _debounceCts?.Cancel();
            _suppressSearchReload = true;
            try { SearchText = ""; } finally { _suppressSearchReload = false; }
            SelectSmartFolderNode(null);
            return ReloadListAsync();
        }

        public Task ToggleFolderAsync(FolderNode f)
        {
            bool already = string.Equals(SelectedFolder, f.Path, StringComparison.OrdinalIgnoreCase);
            SelectedFolder = already ? null : f.Path;
            foreach (var n in FolderNodes) n.IsSelected = !already && ReferenceEquals(n, f);
            return ReloadListAsync();
        }

        public Task ClearFolderAsync()
        {
            if (SelectedFolder == null) return Task.CompletedTask;
            SelectedFolder = null;
            foreach (var n in FolderNodes) n.IsSelected = false;
            return ReloadListAsync();
        }

        private void SelectSmartFolderNode(SmartFolderNode? node)
        {
            foreach (var n in SmartFolders) n.IsSelected = ReferenceEquals(n, node);
            SelectedSmartFolder = node;
        }

        /// <summary>スマートフォルダを開く：保存した検索の言葉を検索欄に入れて、すぐ探す。</summary>
        public async Task ShowSmartFolderAsync(SmartFolderNode node)
        {
            Library = SearchLibrary.All;
            if (SelectedFolder != null) { SelectedFolder = null; foreach (var n in FolderNodes) n.IsSelected = false; }
            _debounceCts?.Cancel();
            _suppressSearchReload = true;
            try { SearchText = node.Query; } finally { _suppressSearchReload = false; }
            SelectSmartFolderNode(node);
            await ReloadListAsync();
        }

        /// <summary>左のタグを押した：検索欄に「#タグ」を入れる。mode＝置きかえ／AND で足す／OR で足す／除く。</summary>
        public void ApplyTagToSearch(LabelItem label, TagSearchMode mode)
        {
            if (mode == TagSearchMode.Replace && Library != SearchLibrary.All) Library = SearchLibrary.All;
            if (mode != TagSearchMode.Not) RecordTagUse(label.Id);
            SearchText = ComposeTagSearch(SearchText, label.Name, mode);
        }

        /// <summary>いまの検索欄の文字に、タグを足した（または置きかえた）新しい文字を作る。</summary>
        public static string ComposeTagSearch(string current, string tagName, TagSearchMode mode)
        {
            string token = TagToken(tagName);
            current = current.Trim();
            return mode switch
            {
                TagSearchMode.Replace => token,
                TagSearchMode.And => current.Length == 0 ? token : $"{current} {token}",
                TagSearchMode.Or => current.Length == 0 ? token : $"{current} OR {token}",
                _ => current.Length == 0 ? $"-{token}" : $"{current} -{token}",
            };
        }

        /// <summary>タグの名前を、検索欄に書く形（#名前。空白などがあるときは " で囲む）にする。</summary>
        public static string TagToken(string name)
            => name.Any(c => char.IsWhiteSpace(c) || c == '|' || c == '"' || c == '　') ? $"#\"{name.Replace("\"", "\\\"")}\"" : $"#{name}";

        public DatabaseService.VideoQuery BuildQuery() => new(
            Keyword: SearchText,
            Status: Library switch { SearchLibrary.Later => WatchStatus.PlanToWatch, SearchLibrary.Trash => WatchStatus.Trash, _ => null },
            FavoriteOnly: Library == SearchLibrary.Favorite,
            FolderPath: SelectedFolder,
            RecentlyPlayedOnly: Library == SearchLibrary.Recent,
            SortMode: SortMode);

        /// <summary>一覧を読み直す（別の場所・検索・F5・並べ順を変えたとき）。「うすく」なっていた動画はここで外れる。</summary>
        public async Task ReloadListAsync()
        {
            _dirty = false;
            _includesTrash = SearchQueryParser.Parse(SearchText).IncludesTrash;
            Selection.Clear();
            await Pager.ReloadAsync(BuildQuery());
            UpdateListSummary();
        }

        private void UpdateListSummary()
        {
            int faded = Pager.Cards.Count(c => c.IsDone);
            ListSummary = faded > 0 ? L.F("表示中 {0}（うすい {1}は、次に読み直すと消えます）", L.Videos(Pager.Total), L.Videos(faded)) : L.F("表示中 {0}", L.Videos(Pager.Total));
            IsEmptyList = Pager.Total == 0 && !Pager.IsLoading;
            OnPropertyChanged(nameof(EmptyMessage));
        }

        public string EmptyMessage => Library switch
        {
            SearchLibrary.Later => L.T("「あとで」にした動画はありません。"),
            SearchLibrary.Favorite => L.T("お気に入りの動画はありません。"),
            SearchLibrary.Trash => L.T("「いらない」にした動画はありません。"),
            _ => string.IsNullOrWhiteSpace(SearchText) ? L.T("動画がありません。仕分けの画面で、動画のフォルダーを登録してください。") : L.T("条件に合う動画はありません。")
        };

        /// <summary>この場所の条件に、まだ合っているか。合わなくなった動画は「うすく」して、読み直すまで残す。</summary>
        private bool Matches(VideoCardViewModel c)
        {
            if (Library == SearchLibrary.Trash) return c.Status == WatchStatus.Trash;
            if (c.Status == WatchStatus.Trash && !_includesTrash) return false;
            return Library switch
            {
                SearchLibrary.Later => c.Status == WatchStatus.PlanToWatch,
                SearchLibrary.Favorite => c.IsFavorite,
                _ => true
            };
        }

        // ===== 選ぶ =====

        public async Task SelectAllAsync()
        {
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

        /// <summary>Enter・メニューキー・「詳しく」の基準になる動画（いま動いている動画）。</summary>
        public VideoCardViewModel? PrimaryCard
        {
            get
            {
                if (Selection.LeadId is long id && Selection.Contains(id) && Pager.Find(id) is { } c) return c;
                foreach (long sid in Selection.Ids) if (Pager.Find(sid) is { } f) return f;
                return null;
            }
        }

        private async void OnSelectionChanged()
        {
            int n = Selection.Count;
            SelectionText = n == 0 ? "" : L.F("{0}を選んでいます", L.Videos(n));
            HasSelection = n > 0;
            DetailCard = PrimaryCard;
            DetailSummary = n > 1 ? L.F("{0}を選んでいます（操作はまとめて効きます）", L.Videos(n)) : "";
            await RefreshSelectionStateAsync();
        }

        /// <summary>選んだ動画に、各タグが付いているか（全部／一部／なし）を計算し直す。</summary>
        public async Task RefreshSelectionStateAsync()
        {
            int gen = ++_selectionGen;
            int n = Selection.Count;
            if (n == 0) { _selLabelCounts = new(); UpdateDetailStates(); return; }
            var cards = new List<VideoCardViewModel>(Math.Min(n, 4096));
            bool allLoaded = true;
            foreach (long id in Selection.Ids)
            {
                var c = Pager.Find(id);
                if (c == null) { allLoaded = false; break; }
                cards.Add(c);
            }
            if (allLoaded)
            {
                var d = new Dictionary<long, int>();
                foreach (var c in cards) foreach (var l in c.Labels) d[l.Id] = d.GetValueOrDefault(l.Id) + 1;
                _selLabelCounts = d;
                UpdateDetailStates();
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
            UpdateDetailStates();
        }

        private int StateOf(long labelId)
        {
            int n = Selection.Count;
            if (n == 0) return 0;
            int c = _selLabelCounts.GetValueOrDefault(labelId);
            return c <= 0 ? 0 : c >= n ? 2 : 1;
        }

        private void UpdateDetailStates()
        {
            foreach (var g in DetailGroups) foreach (var t in g.Tags) t.State = StateOf(t.Label.Id);
        }

        /// <summary>右クリックのメニュー用：選んだ動画に、そのタグがどれだけ付いているか。0＝付いていない、1＝一部、2＝全部。</summary>
        public int LabelStateForMenu(long labelId) => StateOf(labelId);

        public void RequestFocusTagBox() => FocusTagBoxRequested?.Invoke();

        // ===== 印の操作（すべて UndoService を通す） =====

        private bool NeedSelection(List<long> ids)
        {
            if (ids.Count > 0) return true;
            Main.StatusBarText = L.T("先に一覧で動画を選んでください。");
            return false;
        }

        private async Task RunOpAsync(Func<Task> op)
        {
            await _opGate.WaitAsync();
            try { await op(); }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppLog.Write($"サーチの操作に失敗しました: {ex}");
                Main.StatusBarText = L.F("操作できませんでした: {0}", ex.Message);
            }
            finally { _opGate.Release(); }
        }

        /// <summary>画面に出ている動画だけ直し、条件から外れたものは「うすく」する。直した本数を返す。</summary>
        private int Mutate(IEnumerable<long> ids, Func<VideoCardViewModel, bool> change)
        {
            int changed = 0;
            foreach (long id in ids)
            {
                var card = Pager.Find(id);
                if (card == null) continue;
                if (change(card)) changed++;
                card.IsDone = !Matches(card);
            }
            return changed;
        }

        private void AdjustLabelCount(long labelId, int delta)
        {
            int v = Math.Max(0, _perLabel.GetValueOrDefault(labelId) + delta);
            _perLabel[labelId] = v;
            if (_tagNodes.TryGetValue(labelId, out var node)) node.Count = v;
            if (_pickTags.TryGetValue(labelId, out var pick)) pick.Count = v;
        }

        /// <summary>タグ：選んだ動画の全部に付いていれば外し、それ以外は全部に付ける。</summary>
        public async Task ToggleLabelAsync(LabelItem label)
        {
            var ids = Selection.Ids.ToList();
            if (!NeedSelection(ids)) return;
            await RunOpAsync(async () =>
            {
                var (added, n) = await Main.Undo.ToggleLabelAsync(ids, label.Id, label.Name);
                Mutate(ids, c => added ? c.AddLabel(label) : c.RemoveLabel(label.Id));
                AdjustLabelCount(label.Id, added ? n : -n);
                _selLabelCounts[label.Id] = added ? ids.Count : 0;
                UpdateDetailStates();
                Main.StatusBarText = added ? L.F("タグ「{0}」を {1}に付けました。", label.Name, L.Videos(n)) : L.F("タグ「{0}」を {1}から外しました。", label.Name, L.Videos(n));
                AfterChange();
            });
        }

        /// <summary>右クリックのメニュー用：全部に付ける。</summary>
        public async Task AddLabelAsync(LabelItem label)
        {
            var ids = Selection.Ids.ToList();
            if (!NeedSelection(ids)) return;
            await RunOpAsync(async () =>
            {
                int n = await Main.Undo.AddLabelAsync(ids, label.Id, label.Name);
                Mutate(ids, c => c.AddLabel(label));
                AdjustLabelCount(label.Id, n);
                _selLabelCounts[label.Id] = ids.Count;
                UpdateDetailStates();
                Main.StatusBarText = L.F("タグ「{0}」を {1}に付けました。", label.Name, L.Videos(n));
                AfterChange();
            });
        }

        /// <summary>「詳しく」の入力欄：名前のタグを（なければ作って）選んだ動画に付ける。</summary>
        public async Task CreateTagAsync()
        {
            string name = NewTagText.Trim();
            if (name.Length == 0) return;
            var ids = Selection.Ids.ToList();
            if (!NeedSelection(ids)) return;
            await RunOpAsync(async () =>
            {
                var label = await Db.CreateOrGetLabelAsync(name);
                NewTagText = "";
                await ReloadMetaAsync();
                label = LabelById(label.Id) ?? label;
                int n = await Main.Undo.AddLabelAsync(ids, label.Id, label.Name);
                Mutate(ids, c => c.AddLabel(label));
                AdjustLabelCount(label.Id, n);
                _selLabelCounts[label.Id] = ids.Count;
                UpdateDetailStates();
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

        /// <summary>Del：「いらない」にする（元の動画は消さない）。いらないの一覧では、もどす。1 本だけ選んでいるときは次へ進む。</summary>
        public async Task TrashAsync()
        {
            var ids = Selection.Ids.ToList();
            if (!NeedSelection(ids)) return;
            await RunOpAsync(async () =>
            {
                bool restore = Library == SearchLibrary.Trash;
                var target = restore ? WatchStatus.Unwatched : WatchStatus.Trash;
                int n = await Main.Undo.SetStatusAsync(ids, target);
                Mutate(ids, c => { if (c.Status == target) return false; c.Status = target; return true; });
                Main.StatusBarText = restore
                    ? L.F("{0}を「いらない」からもどしました。", L.Videos(n))
                    : L.F("{0}を「いらない」にしました（元の動画は消えません。Ctrl+Z で戻せます）。", L.Videos(n));
                AdvanceIfSingle(ids);
                AfterChange();
            });
        }

        private async Task<bool> AllAsync(List<long> ids, Func<(bool Favorite, WatchStatus Status), bool> markTest, Func<VideoCardViewModel, bool> cardTest)
        {
            if (ids.All(id => Pager.Find(id) != null)) return ids.All(id => cardTest(Pager.Find(id)!));
            var marks = await Db.GetMarksAsync(ids);
            return marks.Count > 0 && marks.Values.All(m => markTest(m));
        }

        /// <summary>1 本だけ選んでいるとき（L・Del のあと）は、次の動画へ進む。</summary>
        private void AdvanceIfSingle(List<long> ids)
        {
            if (ids.Count != 1 || Selection.IsAllMatching) return;
            var cards = Pager.Cards;
            for (int i = 0; i < cards.Count; i++)
            {
                if (cards[i].Id != ids[0]) continue;
                if (i + 1 < cards.Count)
                {
                    Selection.SetSingle(cards[i + 1].Id);
                    RevealRequested?.Invoke(cards[i + 1]);
                }
                else if (Pager.HasMore) _ = Pager.LoadMoreAsync();
                return;
            }
        }

        /// <summary>操作のあと：左のタグの数を 1 回だけ数え直す（仕分けの画面は、開くとき読み直す）。</summary>
        private void AfterChange()
        {
            UpdateListSummary();   // うすくした本数をすぐ出す
            _recountCts?.Cancel();
            var cts = new CancellationTokenSource();
            _recountCts = cts;
            _ = RecountAsync(cts.Token);
        }

        private async Task RecountAsync(CancellationToken ct)
        {
            try
            {
                await Task.Delay(600, ct);
                var counts = await Db.GetSortCountsAsync(ct);
                if (ct.IsCancellationRequested) return;
                _perLabel = counts.PerLabel;
                foreach (var (id, node) in _tagNodes) node.Count = _perLabel.GetValueOrDefault(id);
                foreach (var (id, pick) in _pickTags) pick.Count = _perLabel.GetValueOrDefault(id);
            }
            catch (OperationCanceledException) { }
            catch { /* 数え直せなくても、メモリーの数のまま */ }
        }

        // ===== 取り消し =====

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
                AfterChange();
            });
        }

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

        // ===== スマートフォルダ =====

        public bool CanSaveSmartFolder => !string.IsNullOrWhiteSpace(SearchText);

        /// <summary>今の検索の文字に名前を付けて保存する。</summary>
        public async Task SaveSmartFolderAsync(string name)
        {
            try
            {
                var item = await Db.CreateSmartFolderAsync(name, SearchText);
                await ReloadMetaAsync();
                SelectSmartFolderNode(SmartFolders.FirstOrDefault(n => n.Item.Id == item.Id));
                Main.StatusBarText = L.F("スマートフォルダー「{0}」を保存しました。", item.Name);
            }
            catch (Exception ex) { Main.StatusBarText = L.F("保存できませんでした: {0}", ex.Message); }
        }

        public async Task RenameSmartFolderAsync(SmartFolderNode node, string name)
        {
            try { await Db.RenameSmartFolderAsync(node.Item.Id, name); await ReloadMetaAsync(); }
            catch (Exception ex) { Main.StatusBarText = ex.Message; }
        }

        public async Task MoveSmartFolderAsync(SmartFolderNode node, int direction)
        {
            try { await Db.MoveSmartFolderOrderAsync(node.Item.Id, direction); await ReloadMetaAsync(); }
            catch (Exception ex) { Main.StatusBarText = ex.Message; }
        }

        public async Task DeleteSmartFolderAsync(SmartFolderNode node)
        {
            try
            {
                await Db.DeleteSmartFolderAsync(node.Item.Id);
                if (ReferenceEquals(SelectedSmartFolder, node)) SelectSmartFolderNode(null);
                await ReloadMetaAsync();
                Main.StatusBarText = L.T("スマートフォルダーを消しました（動画は消えません）。");
            }
            catch (Exception ex) { Main.StatusBarText = ex.Message; }
        }

        // ===== メモ・再生の窓とのやりとり =====

        public Task SaveMemoAsync(VideoCardViewModel card, string memo) => Main.SaveMemoAsync(card, memo);

        public VideoCardViewModel? FindCardByPath(string path) => Pager.FindByPath(path);
        public Task<VideoCardViewModel?> GetNeighborAsync(string path, int delta) => Pager.GetNeighborAsync(path, delta);
    }

    /// <summary>左のタグを押したときの、検索欄への入れ方。</summary>
    public enum TagSearchMode { Replace, And, Or, Not }
}
