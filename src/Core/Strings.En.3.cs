// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System.Collections.Generic;

namespace EnjoypcMovies
{
    // 英語の表 その3（再生の窓）
    public static partial class Strings
    {
        private static Dictionary<string, string> Part3() => new()
        {
            ["ENJOYPC MOVIES 再生"] = "ENJOYPC MOVIES Player",
            ["高画質："] = "Upscaling: ",
            ["考えられる理由"] = "Possible reasons",
            ["・ファイルが壊れている\n・コピーの保護（DRM）がかかっている\n・このアプリが対応していない形式"] = "· The file is damaged\n· The file has copy protection (DRM)\n· The format is not supported by this app",
            ["このアプリは中に再生の部品を持っていて、Windows のコーデックは使いません。コーデックパックを入れても直りません。"] = "This app has its own built-in player and does not use Windows codecs. Installing a codec pack will not fix this.",
            ["ファイルの場所を開く"] = "Show file in folder",
            ["ほかのアプリで開く"] = "Open in another app",
            ["次の動画"] = "Next video",
            ["閉じる"] = "Close",
            ["最初から"] = "Restart",
            ["高画質化（拡大のしかた）"] = "Upscaling (how the picture is enlarged)",
            ["オフ"] = "Off",
            ["オフ（mpv の初めの拡大）"] = "Off (mpv default scaling)",
            ["なにも足さず、mpv の初めの拡大のままで映します。いちばん軽い。"] = "Adds nothing and uses mpv’s default scaling. The lightest option.",
            ["標準"] = "Standard",
            ["標準（内蔵の高画質化）"] = "Standard (built-in upscaling)",
            ["内蔵の高画質化。ふだんはこれで十分です。"] = "Built-in upscaling. Good enough for everyday use.",
            ["実写をくっきり"] = "Sharpen live action",
            ["実写をくっきり（FSR）"] = "Sharpen live action (FSR)",
            ["実写の映像向け。重いときは自動で 1 段下げます。"] = "For live-action video. Steps down one level automatically when it is too heavy.",
            ["アニメをくっきり"] = "Sharpen anime",
            ["アニメをくっきり（Anime4K）"] = "Sharpen anime (Anime4K)",
            ["アニメの線をくっきり。重いときは自動で 1 段下げます。"] = "Sharpens the lines in anime. Steps down one level automatically when it is too heavy.",
            ["再生の速さ"] = "Playback speed",
            ["前の動画（PageUp）"] = "Previous video (PageUp)",
            ["5秒もどる（←）"] = "Back 5 sec (←)",
            ["一時停止（Space）"] = "Pause (Space)",
            ["5秒進む（→）"] = "Forward 5 sec (→)",
            ["次の動画（PageDown）"] = "Next video (PageDown)",
            ["音を消す（M）"] = "Mute (M)",
            ["音量（↑↓）"] = "Volume (↑↓)",
            ["隠す"] = "Hide",
            ["窓をすべて隠す（選んだキーを 2 回すばやく押しても同じ）"] = "Hide all windows (pressing the chosen key twice quickly does the same)",
            ["全画面（F）"] = "Full screen (F)",
            ["高画質化: オフ"] = "Upscaling: Off",
        };
    }
}
