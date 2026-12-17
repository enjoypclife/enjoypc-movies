// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
namespace EnjoypcMovies.Controls
{
    /// <summary>窓の幅に合わせて、右の欄の幅を決める（広いときは今のまま、狭いときは細くする）。</summary>
    public static class NarrowWidth
    {
        public static double Pick(double windowWidth, double wide, double medium, double narrow)
            => windowWidth >= 1700 ? wide : windowWidth >= 1400 ? medium : narrow;
    }
}
