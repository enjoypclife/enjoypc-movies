// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System.Collections.Generic;

namespace EnjoypcMovies
{
    // 英語の表 その1（MainWindow・共通・動画の一覧）
    public static partial class Strings
    {
        private static Dictionary<string, string> Part1() => new()
        {
            ["お気に入り"] = "Favorites",
            ["いちばん良いもの（解像度→大きさの順）"] = "Best copy (by resolution, then size)",
            ["残す"] = "Keep",
            ["この場所の条件から外れました（読み直すと一覧から消えます）"] = "No longer matches this view (it disappears when you reload)",
            ["動画の一覧"] = "Video list",
            ["動画をさがして見る画面（Ctrl+1）"] = "Find and browse videos (Ctrl+1)",
            ["サーチ"] = "Search",
            ["動画にタグを付けて仕分ける画面（Ctrl+2）"] = "Tag and sort videos (Ctrl+2)",
            ["仕分け"] = "Sort",
            ["使えるキーの一覧を開く"] = "Show the list of keyboard shortcuts",
            ["キー操作"] = "Shortcuts",
            ["⚙ 設定"] = "⚙ Settings",
            ["ⓘ 情報"] = "ⓘ About",
            ["設定の「このアプリについて」を開きます（版・ライセンス・使っているソフト）"] = "Opens “About this app” in Settings (version, license, software used)",
            ["画面の切り替え"] = "Switch screens",
            ["再生"] = "Play",
            ["お気に入りを付ける／外す"] = "Add / remove Favorite",
            ["あとでを付ける／外す"] = "Add / remove Later",
            ["いらないにする（いらないの一覧ではもどす）"] = "Mark as Unwanted (in the Unwanted list, restores it)",
            ["取り消し"] = "Undo",
            ["格子／行の切り替え"] = "Switch Grid / List",
            ["場所を開く"] = "Show in folder",
            ["検索欄へ（仕分けではサーチに移る）"] = "Go to the search box (in Sort, switches to Search)",
            ["すべて選ぶ／選ぶのをやめる"] = "Select all / Deselect",
            ["選ぶものを動かす"] = "Move the selection",
            ["1〜9（仕分けだけ）"] = "1–9 (Sort only)",
            ["パレットのタグを付ける／外す"] = "Add / remove a palette tag",
            ["Tab / Shift+Tab（仕分けだけ）"] = "Tab / Shift+Tab (Sort only)",
            ["パレットのグループを切り替え"] = "Switch palette group",
            ["一覧を読み直す"] = "Reload the list",
            ["タグを付ける欄へ"] = "Go to the tag box",
            ["Ctrl+I（サーチだけ）"] = "Ctrl+I (Search only)",
            ["「詳しく」を開く／閉じる（メモを書けます）"] = "Open / close “Details” (you can write a note)",
            ["再生の窓：Space 一時停止／F 全画面／M 消音／↑↓ 音量／←→ 5 秒／Home 最初から／PageUp・PageDown 前後の動画／Esc 閉じる（全画面のときは全画面をやめる）"] = "Player window: Space pause / F full screen / M mute / ↑↓ volume / ←→ 5 sec / Home restart / PageUp·PageDown previous·next video / Esc close (exits full screen first)",
            ["キャンセル"] = "Cancel",
            ["入力欄"] = "Input box",
        };
    }
}
