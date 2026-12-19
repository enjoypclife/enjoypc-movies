// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Windows.Markup;

namespace EnjoypcMovies
{
    /// <summary>XAML で使う：Text="{l:Tr '設定'}"（Core/Lang.cs の L.T と同じ）。</summary>
    [MarkupExtensionReturnType(typeof(string))]
    public sealed class Tr : MarkupExtension
    {
        public Tr(string key) { Key = key; }
        public string Key { get; set; }
        public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Key);
    }
}
