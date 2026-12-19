// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EnjoypcMovies.ViewModels;

namespace EnjoypcMovies.Controls
{
    /// <summary>
    /// 格子の 1 本分（16:9 の絵・名前・タグの色の点・長さと解像度）を、1 つの軽い要素で描く
    /// （数万本の仮想化で部品を増やさないため）。マウスを横になぞると、場面の帯の何枚目かに切り替わる。
    /// 絵は、すでにある場面の帯の画像を切り出すだけ（新しい画像は作らない）。
    /// </summary>
    public sealed class VideoTileView : FrameworkElement
    {
        private const double Pad = 5;
        private const double FooterHeight = 46;
        private const double Radius = 6;

        private static readonly FontFamily UiFont = new("Segoe UI, Yu Gothic UI, Meiryo UI");
        private static readonly Typeface Face = new(UiFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Typeface IconFace = new(new FontFamily("Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        private static readonly Brush ImageBack = Freeze(new SolidColorBrush(Color.FromRgb(0x05, 0x07, 0x0A)));
        private static readonly Brush SelectedBack = Freeze(new SolidColorBrush(Color.FromRgb(0x17, 0x27, 0x3E)));
        private static readonly Pen SelectedPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), 2));
        private static readonly Pen HoverPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA)), 2));
        private static readonly Brush DoneOverlay = Freeze(new SolidColorBrush(Color.FromArgb(0x9E, 0x0F, 0x11, 0x15)));
        private static readonly Brush BadgeBack = Freeze(new SolidColorBrush(Color.FromArgb(0xAA, 0, 0, 0)));
        private static readonly Brush HeartBack = Freeze(new SolidColorBrush(Color.FromArgb(0x96, 0, 0, 0)));
        private static readonly Brush CheckBack = Freeze(new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A)));
        private static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB)));
        private static readonly Brush SubBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)));
        private static readonly Brush HeartBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF4, 0x72, 0xB6)));
        private static readonly Brush TrashBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)));
        private static readonly Brush LaterBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)));
        private static readonly Brush TickOn = Freeze(new SolidColorBrush(Color.FromArgb(0xE6, 255, 255, 255)));
        private static readonly Brush TickOff = Freeze(new SolidColorBrush(Color.FromArgb(0x50, 255, 255, 255)));
        private static readonly Brush TimeBack = Freeze(new SolidColorBrush(Color.FromArgb(0xB3, 0, 0, 0)));

        private VideoCardViewModel? _card;
        private int _hover = -1;

        public VideoTileView()
        {
            SnapsToDevicePixels = true;
            DataContextChanged += (_, _) => Attach(DataContext as VideoCardViewModel);
            Loaded += (_, _) => { SceneImageCache.ImageLoaded += OnImageLoaded; Attach(DataContext as VideoCardViewModel); };
            Unloaded += (_, _) => { SceneImageCache.ImageLoaded -= OnImageLoaded; Attach(null); };
        }

        private void Attach(VideoCardViewModel? card)
        {
            if (ReferenceEquals(card, _card)) { InvalidateVisual(); return; }
            if (_card != null)
            {
                _card.PropertyChanged -= OnCardChanged;
                _card.Labels.CollectionChanged -= OnLabelsChanged;
            }
            _card = card;
            _hover = -1;
            if (_card != null)
            {
                _card.PropertyChanged += OnCardChanged;
                _card.Labels.CollectionChanged += OnLabelsChanged;
                ToolTip = _card.FileName;
            }
            InvalidateVisual();
        }

        private void OnCardChanged(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();
        private void OnLabelsChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

        private void OnImageLoaded(string path)
        {
            var frames = _card?.Frames;
            if (frames == null) return;
            if (string.Equals(frames.StripPath, path, StringComparison.OrdinalIgnoreCase) ||
                frames.LegacyPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double w = double.IsInfinity(availableSize.Width) ? 220 : availableSize.Width;
            double imgH = Math.Round((w - 2 * Pad) * 9 / 16);
            return new Size(w, Pad + imgH + FooterHeight + Pad);
        }

        private Rect ImageRect()
        {
            double imgW = ActualWidth - 2 * Pad;
            return new Rect(Pad, Pad, imgW, Math.Round(imgW * 9 / 16));
        }

        private static FormattedText Text(string s, double size, Brush brush, double dpi, Typeface? face = null)
            => new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face ?? Face, size, brush, dpi);

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // マウスを受けるため
            var card = _card;
            if (card == null || w < 40) return;
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var img = ImageRect();

            if (card.IsSelected)
                dc.DrawRoundedRectangle(SelectedBack, SelectedPen, new Rect(1, 1, w - 2, h - 2), 8, 8);

            // ---- 絵 ----
            dc.DrawRoundedRectangle(ImageBack, null, img, Radius, Radius);
            var frames = card.Frames;
            int count = frames?.Count ?? 0;
            int index = -1;
            if (frames != null && count > 0)
            {
                index = _hover >= 0 ? Math.Min(_hover, count - 1) : count / 2;   // 外れたら、まん中の場面
                if (frames.StripPath != null)
                {
                    var strip = SceneImageCache.TryGet(frames.StripPath);
                    if (strip != null)
                    {
                        var brush = new ImageBrush(strip)
                        {
                            Viewbox = new Rect((double)index / frames.StripFrameCount, 0, 1.0 / frames.StripFrameCount, 1),
                            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                            Stretch = Stretch.Fill
                        };
                        brush.Freeze();
                        dc.DrawRoundedRectangle(brush, null, img, Radius, Radius);
                    }
                }
                else if (index < frames.LegacyPaths.Count && SceneImageCache.TryGet(frames.LegacyPaths[index]) is { } legacy)
                {
                    var brush = new ImageBrush(legacy) { Stretch = Stretch.UniformToFill };
                    brush.Freeze();
                    dc.DrawRoundedRectangle(brush, null, img, Radius, Radius);
                }
            }
            if (card.IsDone) dc.DrawRoundedRectangle(DoneOverlay, null, img, Radius, Radius);

            // ---- なぞっているとき：枠・何枚目かの細い印・時間の札 ----
            if (_hover >= 0 && count > 0)
            {
                dc.DrawRoundedRectangle(null, HoverPen, new Rect(img.X + 1, img.Y + 1, img.Width - 2, img.Height - 2), Radius, Radius);
                double seg = (img.Width - 20) / count;
                for (int i = 0; i < count; i++)
                    dc.DrawRectangle(i == index ? TickOn : TickOff, null,
                        new Rect(img.X + 10 + i * seg + 1, img.Bottom - 10, Math.Max(2, seg - 3), 3));
                string label = $"{FormatTime(frames!.TimeOf(index))} / {FormatTime(card.Model.DurationSec)}";
                var t = Text(label, 11, Brushes.White, dpi);
                var box = new Rect(img.Right - 6 - (t.Width + 10), img.Bottom - 34, t.Width + 10, t.Height + 3);
                dc.DrawRoundedRectangle(TimeBack, null, box, 3.5, 3.5);
                dc.DrawText(t, new Point(box.X + 5, box.Y + 1.5));
            }

            // ---- 左上の印（✓・あとで・いらない） ----
            double bx = img.X + 6;
            if (card.IsDone && !card.IsTrash)
            {
                dc.DrawEllipse(CheckBack, null, new Point(bx + 13, img.Y + 19), 13, 13);
                var ck = Text("", 13, Brushes.White, dpi, IconFace);
                dc.DrawText(ck, new Point(bx + 13 - ck.Width / 2, img.Y + 19 - ck.Height / 2));
                bx += 32;
            }
            if (card.IsLater || card.IsTrash)
            {
                var t = Text(card.IsTrash ? L.T("いらない") : L.T("あとで"), 11, card.IsTrash ? TrashBrush : LaterBrush, dpi);
                var box = new Rect(bx, img.Y + 6, t.Width + 14, 22);
                dc.DrawRoundedRectangle(BadgeBack, null, box, 4, 4);
                dc.DrawText(t, new Point(box.X + 7, box.Y + (22 - t.Height) / 2));
            }

            // ---- 右上の ♥ ----
            if (card.IsFavorite)
            {
                dc.DrawEllipse(HeartBack, null, new Point(img.Right - 19, img.Y + 19), 13, 13);
                var hs = Text("", 13, HeartBrush, dpi, IconFace);
                dc.DrawText(hs, new Point(img.Right - 19 - hs.Width / 2, img.Y + 19 - hs.Height / 2));
            }

            // ---- 下の名前・色の点・長さと解像度 ----
            double y = img.Bottom + 4;
            var name = Text(card.FileName, 13, card.IsDone ? SubBrush : TextBrush, dpi);
            name.MaxTextWidth = Math.Max(10, img.Width - 4);
            name.MaxLineCount = 1;
            name.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(name, new Point(img.X + 2, y));

            double y2 = y + 24;
            double dx = img.X + 4;
            foreach (string hex in card.Labels.Select(l => l.ColorHex).Distinct().Take(8))
            {
                dc.DrawEllipse(ParseBrush(hex), null, new Point(dx + 4.5, y2 + 8), 4.5, 4.5);
                dx += 14;
            }
            var info = Text(card.ShortInfoText, 11, SubBrush, dpi);
            dc.DrawText(info, new Point(img.Right - info.Width - 2, y2 + 1));
        }

        private static string FormatTime(double seconds)
        {
            if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
            var t = TimeSpan.FromSeconds(seconds);
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }

        private static readonly System.Collections.Generic.Dictionary<string, Brush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

        private static Brush ParseBrush(string hex)
        {
            if (BrushCache.TryGetValue(hex, out var b)) return b;
            try { b = Freeze(new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex))); }
            catch { b = Brushes.Gray; }
            BrushCache[hex] = b;
            return b;
        }

        // ===== マウス：横になぞると場面が切り替わる =====

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var frames = _card?.Frames;
            int count = frames?.Count ?? 0;
            int hover = -1;
            if (count > 0)
            {
                var img = ImageRect();
                var p = e.GetPosition(this);
                if (img.Contains(p))
                    hover = Math.Clamp((int)Math.Floor((p.X - img.X) / img.Width * count), 0, count - 1);
            }
            if (hover != _hover) { _hover = hover; InvalidateVisual(); }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != -1) { _hover = -1; InvalidateVisual(); }
        }

        /// <summary>なぞっている場面の時間（秒）。なぞっていなければ null。「この場面から再生」用。</summary>
        public double? HoveredTimestampSec
        {
            get
            {
                var frames = _card?.Frames;
                return frames != null && _hover >= 0 && _hover < frames.Count ? frames.TimeOf(_hover) : null;
            }
        }

        private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
    }
}
