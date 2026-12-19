// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System.Collections.Generic;

namespace EnjoypcMovies
{
    // 英語の表 その2（初めの設定）
    public static partial class Strings
    {
        private static Dictionary<string, string> Part2() => new()
        {
            ["ENJOYPC MOVIES - 初めの設定"] = "ENJOYPC MOVIES - First-time setup",
            ["ようこそ"] = "Welcome",
            ["一覧では、動画1本ごとに場面の画像を横に並べます。1本につき何枚の場面を作るかを選んでください。"] = "The list shows scene thumbnails side by side for each video. Choose how many scenes to make per video.",
            ["6枚（標準）"] = "6 scenes (standard)",
            ["一覧では 1・3・6枚から選んで表示できます。"] = "In the list you can show 1, 3 or 6 scenes.",
            ["目安：1本あたり 約2〜6秒、画像 約80〜150KB（5万本で 約5.5GB）"] = "Estimate: about 2–6 sec and 80–150 KB of images per video (about 5.5 GB for 50,000 videos)",
            ["12枚（くわしく見たいとき）"] = "12 scenes (for a closer look)",
            ["一覧では 1・3・6・12枚から選んで表示できます。"] = "In the list you can show 1, 3, 6 or 12 scenes.",
            ["登録の時間と保存の容量が、6枚のおよそ2倍になります。"] = "Adding videos takes about twice as long and uses about twice the storage of 6 scenes.",
            ["目安：1本あたり 約5〜12秒、画像 約150〜310KB（5万本で 約11GB）"] = "Estimate: about 5–12 sec and 150–310 KB of images per video (about 11 GB for 50,000 videos)",
            ["ボスが来たモードを使う（初めはオフ）"] = "Use Boss mode (off at first)",
            ["選んだキーをすばやく 2 回押すと、アプリの窓をすべて隠し、動画を止めて音を消します。もう一度同じキーを 2 回押すと戻ります（動画は止めたまま）。隠しているあいだだけ、キーの見張りをつけます。押されたのが選んだキーかどうかだけを見て、ほかのキーは使いません。キーの記録・保存・外への送信はしません。"] = "Press the chosen key twice quickly to hide all app windows, pause the video and mute the sound. Press the same key twice again to bring them back (the video stays paused). The key watcher runs only while the windows are hidden. It only checks whether the chosen key was pressed and ignores every other key. Keys are never recorded, saved or sent anywhere.",
            ["使うキー（すばやく 2 回押します）"] = "Key to use (press twice quickly)",
            ["Shift × 2（初めの設定）"] = "Shift × 2 (default)",
            ["Ctrl × 2（クリップボードのソフトの初めのキーと同じことがあります）"] = "Ctrl × 2 (may be the same as the default key of clipboard tools)",
            ["Alt × 2（ほかのアプリのメニューが一瞬反応することがあります）"] = "Alt × 2 (menus in other apps may react briefly)",
            ["ほかのソフト（クリップボードのソフトなど）が同じキーを使っていると、そちらも反応します。そのときは別のキーを選んでください。キーは左右どちらでも使えます。"] = "If other software (such as a clipboard tool) uses the same key, it will react too. In that case, choose a different key. Either the left or the right key works.",
            ["時間と大きさは、テスト用の動画で測った目安です。実際の動画では変わります。あとから「設定」で変えられます（変えると、裏で少しずつ作り直します）。"] = "Times and sizes are estimates measured on test videos and will vary with real videos. You can change this later in Settings (changing it rebuilds the images gradually in the background).",
            ["これで始める"] = "Start",
        };
    }
}
