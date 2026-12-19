// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using EnjoypcMovies.Services;
using Xunit;

namespace EnjoypcMovies.Tests;

public class FolderListTests
{
    [Fact]
    public void Merge_合わせて同じものを1つにし名前の順に並べる()
    {
        var list = FolderList.Merge(new[] { @"D:\B", @"D:\a\" }, new[] { @"d:\b", @"D:\C" });
        Assert.Equal(new[] { @"D:\a", @"D:\B", @"D:\C" }, list);
    }

    [Fact]
    public void Merge_nullでも動く()
    {
        Assert.Equal(new[] { @"D:\W" }, FolderList.Merge(null, new[] { @"D:\W" }));
        Assert.Empty(FolderList.Merge(null, null));
    }

    [Fact]
    public void TopFolders_中に入っているフォルダーは外す()
    {
        var list = FolderList.TopFolders(
            new[] { @"D:\V\A" },
            new[] { @"D:\V\A\x.mp4", @"D:\V\A\B\y.mp4", @"E:\Other\z.mkv" });
        Assert.Equal(new[] { @"D:\V\A", @"E:\Other" }, list);
    }

    [Fact]
    public void TopFolders_名前の頭が同じだけの別のフォルダーは残す()
    {
        var list = FolderList.TopFolders(null, new[] { @"D:\V\A\x.mp4", @"D:\V\AB\y.mp4" });
        Assert.Equal(new[] { @"D:\V\A", @"D:\V\AB" }, list);
    }

    [Fact]
    public void TopFolders_動画が無ければ監視フォルダーだけ()
    {
        Assert.Equal(new[] { @"D:\W" }, FolderList.TopFolders(new[] { @"D:\W\" }, new string[0]));
        Assert.Empty(FolderList.TopFolders(null, new string[0]));
    }

    [Fact]
    public void Clean_ドライブのいちばん上はそのまま()
    {
        Assert.Equal(@"C:\", FolderList.Clean(@"C:\"));
        Assert.Equal(@"C:\X", FolderList.Clean(@"C:\X\"));
        Assert.Null(FolderList.Clean("  "));
    }

    [Fact]
    public void Same_大文字小文字と終わりの区切りは見ない()
    {
        Assert.True(FolderList.Same(@"D:\Videos\", @"d:\videos"));
        Assert.False(FolderList.Same(@"D:\Videos", @"D:\Videos2"));
    }
}
