// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Globalization;
using System.Windows.Data;

namespace EnjoypcMovies.Converters
{
    /// <summary>数を「6 本」（日本語）・「1 video」「6 videos」（英語）にする。XAML の StringFormat では、英語の単数・複数が書けないため。</summary>
    public sealed class VideoCountConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is IConvertible c ? L.Videos(c.ToInt64(CultureInfo.InvariantCulture)) : "";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
