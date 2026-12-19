// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System.Collections.Generic;

namespace EnjoypcMovies
{
    // 英語の表 その6（仕分け）
    public static partial class Strings
    {
        private static Dictionary<string, string> Part6() => new()
        {
            ["未仕分け"] = "Unsorted",
            ["似た動画"] = "Similar videos",
            ["長さが近くて、真ん中の場面が似ている動画を、まとまりにして出します"] = "Groups videos with similar lengths and similar middle scenes",
            ["フォルダーを登録する（動画のフォルダーを窓に落としても登録できます）"] = "Add a folder (you can also drop a video folder onto the window)",
            ["フォルダーを登録する"] = "Add a folder",
            ["目の印は、監視しているフォルダー。右クリックで「読み込み直す」「監視する／やめる」「一覧から外す」"] = "The eye mark means a watched folder. Right-click for “Reload”, “Watch / Stop watching”, and “Remove from list”",
            ["まだフォルダーが登録されていません。右上の「＋」から、動画のフォルダーを登録してください。"] = "No folders added yet. Use “+” at the top right to add a video folder.",
            ["一時停止"] = "Pause",
            ["再開"] = "Resume",
            ["中断"] = "Cancel",
            ["作れなかった動画をやり直す"] = "Retry videos that failed",
            ["＋ グループ"] = "＋ Group",
            ["グループを作る"] = "Create a group",
            ["場面"] = "Scenes",
            ["フォルダー名から付ける"] = "Tag from folder name",
            ["今の一覧のすべてに、フォルダーの名前と同じ名前のタグを付けます（付ける前に数を見せます。Ctrl+Z で戻せます）"] = "Adds a tag named after its folder to every video in the current list (shows the count first; Ctrl+Z undoes it)",
            ["止める"] = "Stop",
            ["似た動画さがしを止める"] = "Stop the similar video search",
            ["似た動画さがしの進み具合"] = "Similar video search progress",
            ["Tab で切り替え"] = "Tab to switch",
            ["タグのパレット"] = "Tag palette",
            ["タグの枠"] = "Tag slots",
            ["＋ タグを置く"] = "＋ Place a tag",
            ["そのほかのタグ（クリックで付ける・枠へドラッグで置く）"] = "Other tags (click to add, drag to a slot to place)",
            ["候補"] = "Suggestions",
            ["タグの候補"] = "Tag suggestions",
            ["クリックで、選んでいる動画に付けます"] = "Click to add it to the selected videos",
            ["新しいタグの名前"] = "Name of the new tag",
            ["名前を入れて Enter：タグを作って、選んだ動画に付けます"] = "Type a name and press Enter to create the tag and add it to the selected videos",
            ["タグを作る（Ctrl+T）"] = "Create a tag (Ctrl+T)",
            ["直前の印の操作を取り消す（Ctrl+Z）"] = "Undo the last marking action (Ctrl+Z)",
            ["取り消し（Ctrl+Z）"] = "Undo (Ctrl+Z)",
        };
    }
}
