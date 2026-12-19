// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using EnjoypcMovies.Controls;
using EnjoypcMovies.Models;
using EnjoypcMovies.Services;

namespace EnjoypcMovies.ViewModels
{
    /// <summary>一覧の中の見出し（似た動画の「3 本・いちばん良いのは ○○」など）。この動画の上に 1 行出る。</summary>
    public sealed class ListHeader
    {
        public string Text { get; }
        public string ActionText { get; }
        public System.Windows.Input.ICommand ActionCommand { get; }
        public ListHeader(string text, string actionText, System.Windows.Input.ICommand actionCommand)
        { Text = text; ActionText = actionText; ActionCommand = actionCommand; }
    }

    /// <summary>一覧の1つ（動画1本）。行の形でも格子の形でも同じものを使う。</summary>
    public partial class VideoCardViewModel : ObservableObject
    {
        public VideoItem Model { get; }

        public VideoCardViewModel(VideoItem model)
        {
            Model = model;
            _status = model.Status;
            _isFavorite = model.IsFavorite;
            _frames = SceneFrameSource.From(model);
            Labels = new ObservableCollection<LabelItem>(model.Labels);
        }

        public long Id => Model.Id;
        public string FileName => Model.FileName;
        public string FilePath => Model.FilePath;
        public string ResolutionBadge => Model.Height >= 2160 ? "4K" : Model.Height >= 1080 ? "FHD" : Model.Height > 0 ? $"{Model.Height}p" : "";
        public string DurationText => TimeSpan.FromSeconds(Math.Max(0, Model.DurationSec)).ToString(Model.DurationSec >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
        public string FileSizeText => SizeText.Format(Model.FileSize);
        public string InfoText => string.IsNullOrEmpty(ResolutionBadge)
            ? $"{DurationText}  ·  {FileSizeText}"
            : $"{DurationText}  ·  {FileSizeText}  ·  {ResolutionBadge}";
        /// <summary>格子の下の小さな 1 行（長さ・解像度）。</summary>
        public string ShortInfoText => Model.Height > 0 ? $"{DurationText} · {Model.Height}p" : DurationText;
        public string PlayCountText => L.F("再生 {0}", L.Times(Model.PlayCount));
        public string LastPlayedText => Model.LastPlayedAt.HasValue
            ? L.F("最終再生: {0:yyyy/MM/dd HH:mm}", Model.LastPlayedAt.Value.ToLocalTime())
            : L.T("未再生");

        public ObservableCollection<LabelItem> Labels { get; }

        [ObservableProperty] private WatchStatus _status;
        [ObservableProperty] private bool _isFavorite;
        [ObservableProperty] private SceneFrameSource _frames;
        /// <summary>一覧で選ばれているか（選びの本体は <see cref="SelectionModel"/>。画面の色はこれを見る）。</summary>
        [ObservableProperty] private bool _isSelected;
        /// <summary>いまの場所の条件から外れた（未仕分けでタグを付けた、など）。うすく表示し、読み直すまで残す。</summary>
        [ObservableProperty] private bool _isDone;
        /// <summary>似た動画の中で「残す」もの（いちばん良いもの）。</summary>
        [ObservableProperty] private bool _isKeep;
        /// <summary>この動画の上に出す見出し（似た動画のまとまりの先頭だけ）。</summary>
        public ListHeader? Header { get; set; }

        public string StatusText => Status switch
        {
            WatchStatus.PlanToWatch => L.T("あとで"),
            WatchStatus.Trash => L.T("いらない"),
            _ => ""
        };

        public string StatusColor => Status switch
        {
            WatchStatus.PlanToWatch => "#F59E0B",
            WatchStatus.Trash => "#EF4444",
            _ => "#6B7280"
        };

        partial void OnStatusChanged(WatchStatus value)
        {
            Model.Status = value;
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StatusColor));
            OnPropertyChanged(nameof(HasStatusBadge));
            OnPropertyChanged(nameof(IsLater));
            OnPropertyChanged(nameof(IsTrash));
        }

        partial void OnIsFavoriteChanged(bool value) => Model.IsFavorite = value;

        /// <summary>「あとで」「いらない」のときだけ、一覧に状態の印を出す（ふつうは出さない）。</summary>
        public bool HasStatusBadge => Status is WatchStatus.PlanToWatch or WatchStatus.Trash;
        public bool IsLater => Status == WatchStatus.PlanToWatch;
        public bool IsTrash => Status == WatchStatus.Trash;

        /// <summary>見た日時（UTC）。null＝まだ見ていない。</summary>
        public DateTime? WatchedAt => Model.WatchedAt;

        public void RefreshPlaybackStatistics(int playCount, DateTime? lastPlayedAt)
        {
            Model.PlayCount = playCount;
            Model.LastPlayedAt = lastPlayedAt;
            OnPropertyChanged(nameof(PlayCountText));
            OnPropertyChanged(nameof(LastPlayedText));
        }

        /// <summary>裏で帯の画像ができたとき、旧形式の表示から切り替える。</summary>
        public void UpdateSceneStrip(SceneStripInfo strip)
        {
            Model.SceneStrip = strip;
            Model.Thumbnails.Clear();
            Frames = SceneFrameSource.From(Model);
        }

        /// <summary>タグを付ける（もう付いていれば何もしない）。付けたら true。</summary>
        public bool AddLabel(LabelItem label)
        {
            if (Labels.Any(l => l.Id == label.Id)) return false;
            Labels.Add(label);
            Model.Labels.Add(label);
            return true;
        }

        /// <summary>タグを外す。外したら true。</summary>
        public bool RemoveLabel(long labelId)
        {
            var existing = Labels.FirstOrDefault(l => l.Id == labelId);
            if (existing == null) return false;
            Labels.Remove(existing);
            Model.Labels.RemoveAll(l => l.Id == labelId);
            return true;
        }

        public bool HasLabel(long labelId) => Labels.Any(l => l.Id == labelId);
    }

    /// <summary>
    /// 変わったことを 1 回の知らせでまとめて伝えられる ObservableCollection。
    /// 数万本の一覧に 150 本ずつ足すとき、1 本ごとの知らせで画面が重くならないようにする。
    /// </summary>
    public sealed class BulkObservableCollection<T> : ObservableCollection<T>
    {
        public void AddRange(System.Collections.Generic.IReadOnlyList<T> items)
        {
            if (items.Count == 0) return;
            int start = Count;
            foreach (var item in items) Items.Add(item);
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Count"));
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add,
                items is System.Collections.IList list ? list : items.ToList(), start));
        }

        /// <summary>中身を全部入れかえる（通知は Reset の 1 回だけ）。</summary>
        public void ReplaceAll(System.Collections.Generic.IEnumerable<T> items)
        {
            Items.Clear();
            foreach (var item in items) Items.Add(item);
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Count"));
            OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
