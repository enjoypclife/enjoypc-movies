// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EnjoypcMovies.Models;
using EnjoypcMovies.Services;

namespace EnjoypcMovies.Controls
{
    /// <summary>
    /// 1本の動画の場面の並び（表示のための読み取り専用の情報）。
    /// 新形式（帯の画像1枚）か、旧形式（1場面＝1ファイル）のどちらか。
    /// </summary>
    public sealed class SceneFrameSource
    {
        public string? StripPath { get; }
        public int StripFrameCount { get; }
        public IReadOnlyList<string> LegacyPaths { get; }
        private readonly double[] _times;

        public int Count => StripPath != null ? StripFrameCount : LegacyPaths.Count;

        private SceneFrameSource(string? stripPath, int stripFrameCount, IReadOnlyList<string> legacyPaths, double[] times)
        {
            StripPath = stripPath;
            StripFrameCount = stripFrameCount;
            LegacyPaths = legacyPaths;
            _times = times;
        }

        public static SceneFrameSource From(VideoItem video)
        {
            if (video.SceneStrip is { FrameCount: > 0 } s && !string.IsNullOrEmpty(s.ImagePath))
            {
                var times = Enumerable.Range(0, s.FrameCount)
                    .Select(i => i < s.Timestamps.Length ? s.Timestamps[i] : SceneStripInfo.PositionOf(video.DurationSec, i, s.FrameCount))
                    .ToArray();
                return new SceneFrameSource(s.ImagePath, s.FrameCount, Array.Empty<string>(), times);
            }
            var legacy = video.Thumbnails.OrderBy(t => t.SeqIndex).ToList();
            return new SceneFrameSource(null, 0, legacy.Select(t => t.ImagePath).ToArray(), legacy.Select(t => t.TimestampSec).ToArray());
        }

        /// <summary>表示する枚数（作った枚数より多くは出さない。まだ何もなければ見本の黒い枠を出す）。</summary>
        public int VisibleCount(int display) => Count == 0 ? Math.Max(1, display) : Math.Clamp(display, 1, Count);

        /// <summary>
        /// 表示の k 番目に使う場面の番号。12枚の中の6・3・1枚は位置がそのまま含まれるように、
        /// 割り切れるときは等間隔（0, 2, 4…）で間引く。
        /// </summary>
        public int IndexFor(int k, int visible)
        {
            if (Count == 0) return -1;
            if (Count % visible == 0) return k * (Count / visible);
            return Math.Min(Count - 1, (int)Math.Floor((double)k * Count / visible));
        }

        public double TimeOf(int index) => index >= 0 && index < _times.Length ? _times[index] : 0;
    }

    public sealed class FrameClickedEventArgs : RoutedEventArgs
    {
        public double TimestampSec { get; }
        public FrameClickedEventArgs(RoutedEvent routedEvent, object source, double timestampSec) : base(routedEvent, source)
            => TimestampSec = timestampSec;
    }

    /// <summary>
    /// 一覧の1行の「場面を横に並べた部分」を、1つの軽い要素で描く（数万行の仮想化で部品を増やさないため）。
    /// カーソルを乗せた場面に枠を付け、クリックでその場面の時間を知らせる。
    /// </summary>
    public sealed class SceneStripView : FrameworkElement
    {
        public const double MaxFrameWidth = 320;
        /// <summary>場面 1 枚のいちばん小さい幅。これより細くなるなら、枚数を減らす（16:9 はつぶさない）。</summary>
        public const double MinFrameWidth = 100;
        private const double Gap = 5;
        private const double FrameRadius = 6;

        public static readonly DependencyProperty FramesProperty = DependencyProperty.Register(
            nameof(Frames), typeof(SceneFrameSource), typeof(SceneStripView),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty DisplayCountProperty = DependencyProperty.Register(
            nameof(DisplayCount), typeof(int), typeof(SceneStripView),
            new FrameworkPropertyMetadata(6, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly RoutedEvent FrameClickedEvent = EventManager.RegisterRoutedEvent(
            nameof(FrameClicked), RoutingStrategy.Bubble, typeof(EventHandler<FrameClickedEventArgs>), typeof(SceneStripView));

        private static readonly Brush FrameBackground = Freeze(new SolidColorBrush(Color.FromRgb(0x05, 0x07, 0x0A)));
        private static readonly Brush LabelBackground = Freeze(new SolidColorBrush(Color.FromArgb(0xB3, 0, 0, 0)));
        // 乗せた場面：再生の窓のボタンと同じ「明るい青 #60A5FA の細い線＋ごく薄い白（約 11%）」。まん中に黒い丸と白い三角。
        private static readonly Pen HoverPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA)), 1.5));
        private static readonly Brush HoverFill = Freeze(new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush PlayDisc = Freeze(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)));
        private static readonly Geometry PlayTriangle = Freeze(Geometry.Parse("M -5.6,-8.8 L -5.6,8.8 L 9.6,0 Z"));
        private static readonly Typeface LabelFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        private int _hoverIndex = -1;

        public SceneStripView()
        {
            Cursor = Cursors.Hand;
            ToolTip = L.T("クリックで、この場面から再生");
            System.Windows.Controls.ToolTipService.SetPlacement(this, System.Windows.Controls.Primitives.PlacementMode.Top);   // 下にいる時間の札に重ならないように、上に出す
            // Loaded は最初の描画のあとに来る。その前に画像の読み込みが終わると知らせを聞き逃すので、
            // 聞き始めたとき、もう置き場にあるかもしれない画像のために描き直す。
            Loaded += (_, _) => { SceneImageCache.ImageLoaded += OnImageLoaded; InvalidateVisual(); };
            Unloaded += (_, _) => SceneImageCache.ImageLoaded -= OnImageLoaded;
        }

        public SceneFrameSource? Frames
        {
            get => (SceneFrameSource?)GetValue(FramesProperty);
            set => SetValue(FramesProperty, value);
        }

        public int DisplayCount
        {
            get => (int)GetValue(DisplayCountProperty);
            set => SetValue(DisplayCountProperty, value);
        }

        public event EventHandler<FrameClickedEventArgs> FrameClicked
        {
            add => AddHandler(FrameClickedEvent, value);
            remove => RemoveHandler(FrameClickedEvent, value);
        }

        /// <summary>幅に入る枚数（「場面」の欄の数は上限）。</summary>
        public static int FitCount(double width, int display)
        {
            int fit = (int)Math.Floor((width + Gap) / (MinFrameWidth + Gap));
            return Math.Clamp(fit, 1, Math.Max(1, display));
        }

        private int Visible
        {
            get
            {
                int display = Math.Max(1, DisplayCount);
                double w = ActualWidth > 0 ? ActualWidth : _measuredWidth;
                int n = w > 0 ? FitCount(w, display) : display;
                return Frames?.VisibleCount(n) ?? n;
            }
        }

        private double _measuredWidth;

        /// <summary>帯が幅より狭いとき（4K の広い行など）、左に寄らないように、まん中へ置くずれ。</summary>
        private double StartX(double totalWidth)
        {
            int n = Visible;
            double used = n * FrameWidthFor(totalWidth) + Gap * (n - 1);
            return Math.Max(0, (totalWidth - used) / 2);
        }

        private double FrameWidthFor(double totalWidth)
        {
            int n = Visible;
            return Math.Max(16, Math.Min(MaxFrameWidth, (totalWidth - Gap * (n - 1)) / n));
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            // 高さは「枚数」と幅だけで決める（同じ幅・同じ枚数の行はすべて同じ高さ＝スクロールが安定する）。
            int display = Math.Max(1, DisplayCount);
            double width = double.IsInfinity(availableSize.Width) ? display * 160 : availableSize.Width;
            _measuredWidth = width;
            display = FitCount(width, display);
            double frameWidth = Math.Max(16, Math.Min(MaxFrameWidth, (width - Gap * (display - 1)) / display));
            return new Size(width, Math.Round(frameWidth * 9 / 16));
        }

        protected override void OnRender(DrawingContext dc)
        {
            double width = ActualWidth, height = ActualHeight;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height)); // クリックを受けるため
            var frames = Frames;
            int visible = Visible;
            double fw = FrameWidthFor(width);
            double fh = Math.Min(height, fw * 9 / 16);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double x0 = StartX(width);

            BitmapSource? strip = frames?.StripPath != null ? SceneImageCache.TryGet(frames.StripPath) : null;
            for (int k = 0; k < visible; k++)
            {
                var rect = new Rect(x0 + k * (fw + Gap), 0, fw, fh);
                dc.DrawRoundedRectangle(FrameBackground, null, rect, FrameRadius, FrameRadius);
                if (frames == null || frames.Count == 0) continue;

                int index = frames.IndexFor(k, visible);
                if (strip != null)
                {
                    var brush = new ImageBrush(strip)
                    {
                        Viewbox = new Rect((double)index / frames.StripFrameCount, 0, 1.0 / frames.StripFrameCount, 1),
                        ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                        Stretch = Stretch.Fill
                    };
                    brush.Freeze();
                    dc.DrawRoundedRectangle(brush, null, rect, FrameRadius, FrameRadius);
                }
                else if (frames.StripPath == null && index >= 0 && index < frames.LegacyPaths.Count &&
                         SceneImageCache.TryGet(frames.LegacyPaths[index]) is { } legacy)
                {
                    var legacyBrush = new ImageBrush(legacy) { Stretch = Stretch.UniformToFill };
                    legacyBrush.Freeze();
                    dc.DrawRoundedRectangle(legacyBrush, null, rect, FrameRadius, FrameRadius);
                }

                // 時間の札：文字 10・角丸 3.5・黒を約 70% 透かす・場面のはしから 5
                var label = new FormattedText(FormatTime(frames.TimeOf(index)), CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, LabelFace, 10, Brushes.White, dpi);
                var labelRect = new Rect(rect.Right - 5 - (label.Width + 8), rect.Bottom - 5 - (label.Height + 2), label.Width + 8, label.Height + 2);
                if (labelRect.Left > rect.Left)
                {
                    dc.DrawRoundedRectangle(LabelBackground, null, labelRect, 3.5, 3.5);
                    dc.DrawText(label, new Point(labelRect.Left + 4, labelRect.Top + 1));
                }

                if (k == _hoverIndex)
                {
                    var inner = new Rect(rect.X + 0.75, rect.Y + 0.75, rect.Width - 1.5, rect.Height - 1.5);
                    dc.DrawRoundedRectangle(HoverFill, HoverPen, inner, FrameRadius, FrameRadius);
                    var c = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
                    dc.DrawEllipse(PlayDisc, null, c, 17.5, 17.5);
                    dc.PushTransform(new TranslateTransform(c.X, c.Y));
                    dc.DrawGeometry(Brushes.White, null, PlayTriangle);
                    dc.Pop();
                }
            }
        }

        private static string FormatTime(double seconds)
        {
            if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
            var t = TimeSpan.FromSeconds(seconds);
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }

        private int HitIndex(Point p)
        {
            double fw = FrameWidthFor(ActualWidth);
            double px = p.X - StartX(ActualWidth);
            int k = (int)Math.Floor(px / (fw + Gap));
            if (px < 0 || k < 0 || k >= Visible || px - k * (fw + Gap) > fw || p.Y > fw * 9 / 16) return -1;
            return k;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int k = HitIndex(e.GetPosition(this));
            if (k != _hoverIndex) { _hoverIndex = k; InvalidateVisual(); }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIndex != -1) { _hoverIndex = -1; InvalidateVisual(); }
        }

        /// <summary>画面上の点（この部品から見た位置）にある場面の時間。なければ null。</summary>
        public double? TimestampAt(Point p)
        {
            var frames = Frames;
            int k = HitIndex(p);
            if (frames == null || frames.Count == 0 || k < 0) return null;
            return frames.TimeOf(frames.IndexFor(k, Visible));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            var frames = Frames;
            int k = HitIndex(e.GetPosition(this));
            if (frames == null || frames.Count == 0 || k < 0) return;
            double at = frames.TimeOf(frames.IndexFor(k, Visible));
            RaiseEvent(new FrameClickedEventArgs(FrameClickedEvent, this, at));
            e.Handled = true;
        }

        private void OnImageLoaded(string path)
        {
            var frames = Frames;
            if (frames == null) return;
            if (string.Equals(frames.StripPath, path, StringComparison.OrdinalIgnoreCase) ||
                frames.LegacyPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                InvalidateVisual();
        }

        private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
    }

    /// <summary>
    /// 場面の画像の読み込みと置き場（使った順に残し、合計の大きさが上限を超えたら古いものから捨てる）。
    /// 読み込みは裏で行い、終わったら ImageLoaded で知らせる。中身は UI のスレッドだけで触る。
    /// </summary>
    public static class SceneImageCache
    {
        private const long BudgetBytes = 256L * 1024 * 1024;
        private sealed record Entry(string Path, BitmapSource Image, long Bytes);

        private static readonly Dictionary<string, LinkedListNode<Entry>> Map = new(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<Entry> Lru = new();
        private static readonly HashSet<string> Loading = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Failed = new(StringComparer.OrdinalIgnoreCase);
        // 読み込みの途中で作り直された画像。読み終わった古い絵は置き場に入れない。
        private static readonly HashSet<string> Stale = new(StringComparer.OrdinalIgnoreCase);
        private static readonly SemaphoreSlim DecodeGate = new(3, 3);
        private static long _bytes;

        public static event Action<string>? ImageLoaded;

        public static BitmapSource? TryGet(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (Map.TryGetValue(path, out var node))
            {
                Lru.Remove(node);
                Lru.AddFirst(node);
                return node.Value.Image;
            }
            if (!Failed.Contains(path) && Loading.Add(path)) _ = LoadAsync(path);
            return null;
        }

        /// <summary>同じ場所の画像が作り直されたとき、古い読み込み結果を捨てる。</summary>
        public static void Invalidate(string path)
        {
            Failed.Remove(path);
            if (Loading.Contains(path)) Stale.Add(path);
            if (Map.Remove(path, out var node))
            {
                Lru.Remove(node);
                _bytes -= node.Value.Bytes;
            }
        }

        private static async Task LoadAsync(string path)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            BitmapSource? image = null;
            await DecodeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                image = await Task.Run(() =>
                {
                    if (!File.Exists(path)) return null;
                    var (pw, ph) = SimilarVideoService.PeekPixelSize(path);
                    if (pw <= 0 || ph <= 0) return null;
                    int reduced = SimilarVideoService.ReducedHeightFor(pw, ph);
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    // 同じ場所に作り直した画像を、WPF の画像の置き場（Uri ごと）から古い絵で返されないようにする。
                    bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.IgnoreImageCache;
                    // とても大きい画像は縮めて読む（帯の形は変わらないので、場面の切り出しはそのまま合う）。
                    if (reduced > 0) bitmap.DecodePixelHeight = reduced;
                    bitmap.UriSource = new Uri(path, UriKind.Absolute);
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return (BitmapSource)bitmap;
                }).ConfigureAwait(false);
            }
            catch (Exception ex) when (SimilarVideoService.IsImageFailure(ex))
            {
                // 壊れた画像（FileFormatException・COMException なども）：読めなかった印を付け、二度は読まない。
                image = null;
            }
            finally { DecodeGate.Release(); }

            await dispatcher.InvokeAsync(() =>
            {
                Loading.Remove(path);
                if (Stale.Remove(path))
                {
                    // 古い絵は捨て、表示している部品に描き直してもらう（描き直しで新しい画像を読み始める）。
                    ImageLoaded?.Invoke(path);
                    return;
                }
                if (image == null) { Failed.Add(path); return; }
                long bytes = (long)image.PixelWidth * image.PixelHeight * 4;
                Map[path] = Lru.AddFirst(new Entry(path, image, bytes));
                _bytes += bytes;
                while (_bytes > BudgetBytes && Lru.Last is { } last && last != Lru.First)
                {
                    Lru.RemoveLast();
                    Map.Remove(last.Value.Path);
                    _bytes -= last.Value.Bytes;
                }
                ImageLoaded?.Invoke(path);
            });
        }
    }
}
