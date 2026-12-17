// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EnjoypcMovies.Converters
{
    /// <summary>
    /// Loads thumbnail files at a bounded decode size. OnLoad releases the file handle
    /// immediately and Freeze makes the bitmap safe to share across WPF threads.
    /// </summary>
    public sealed class ThumbnailImageConverter : IValueConverter
    {
        public int DecodePixelWidth { get; set; } = 320;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not string path || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return DependencyPropertyUnset.Value;

            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.DecodePixelWidth = DecodePixelWidth;
                bitmap.UriSource = new Uri(Path.GetFullPath(path), UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch (IOException) { return DependencyPropertyUnset.Value; }
            catch (UnauthorizedAccessException) { return DependencyPropertyUnset.Value; }
            catch (NotSupportedException) { return DependencyPropertyUnset.Value; }
            catch (InvalidOperationException) { return DependencyPropertyUnset.Value; }
            catch (System.IO.FileFormatException) { return DependencyPropertyUnset.Value; }
            catch (UriFormatException) { return DependencyPropertyUnset.Value; }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();

        // Avoid a hard dependency on PresentationFramework internals in callers.
        private static class DependencyPropertyUnset
        {
            public static readonly object Value = System.Windows.DependencyProperty.UnsetValue;
        }
    }
}
