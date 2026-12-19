// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Windows;
using System.Windows.Controls;

namespace EnjoypcMovies.Controls
{
    /// <summary>
    /// 子を横 1 行に並べ、入りきらない子は出さない（途中で切れた形にしない）。
    /// サーチの検索欄の下の「よく使う」のタグに使う。窓がせまいときは、うしろのタグから見えなくなる（「すべてのタグ」から選べる）。
    /// </summary>
    public sealed class OneLinePanel : Panel
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            double width = 0, height = 0;
            bool full = false;
            var inf = new Size(double.PositiveInfinity, availableSize.Height);
            foreach (UIElement child in InternalChildren)
            {
                child.Measure(inf);   // Hidden の子も大きさは測れる（Collapsed にしないのは、測り直しで行ったり来たりしないため）
                var d = child.DesiredSize;
                if (full || width + d.Width > availableSize.Width + 0.5) { full = true; continue; }
                width += d.Width;
                height = Math.Max(height, d.Height);
            }
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double x = 0;
            bool full = false;
            foreach (UIElement child in InternalChildren)
            {
                var d = child.DesiredSize;
                if (full || x + d.Width > finalSize.Width + 0.5)
                {
                    // 入りきらない：見えない所に置き、キーボードでも行けないようにする。
                    full = true;
                    child.Arrange(new Rect(0, 0, 0, 0));
                    child.Visibility = Visibility.Hidden;
                    continue;
                }
                if (child.Visibility == Visibility.Hidden) child.Visibility = Visibility.Visible;
                child.Arrange(new Rect(x, 0, d.Width, finalSize.Height));
                x += d.Width;
            }
            return finalSize;
        }
    }
}
