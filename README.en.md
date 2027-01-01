# ENJOYPC MOVIES

[日本語](README.md) | **English**

A Windows app for browsing, managing, and playing the videos on your PC.
It lines up scene thumbnails for each video, so you can check what is inside at a glance. You can sort a large number of videos with tags.

- No network access. Video locations, names, play history, and so on stay only in the `data` folder on this PC.
- The original videos are never moved, deleted, or rewritten.
- License: **GPL-3.0-or-later** (Copyright (C) 2026 enjoypclife). Free, with no warranty.
- The only official sources are the GitHub Releases page (ZIP version: https://github.com/enjoypclife/enjoypc-movies/releases) and the Microsoft Store (Store version: https://apps.microsoft.com/detail/9PN5NCDWQQMR). Copies distributed anywhere else may have been tampered with, so please do not use them.
- The app is available in Japanese and English (see "Language" below).

## Overview

There are two screens, **Search** and **Sort**, at the top center (switch with Ctrl+1 and Ctrl+2). Videos play in a separate player window.

- **Sort** (organize): On the left, choose "Unsorted" (videos with no tags at all), "Later", "Similar videos", a video folder, or a tag. Pick videos in the list in the middle, then add tags with the "Tag palette" on the right.
  - Add a video folder with "+" under "Video folders" on the left. You can also drop a folder from File Explorer onto the ENJOYPC MOVIES window (on either Search or Sort). The app switches to Sort and shows the videos in the folder you dropped (if you drop several folders, it shows "Unsorted"). After adding, you are asked whether to also add it to the watched folders, just like with "+". Dropping only video files does not add anything (drop the folder).
  - The tool for sorting is the **tag**. Tags are arranged in **groups** (genre, series, and so on).
  - The palette has slots 1 to 9 for each group. Press the **number keys 1 to 9** to add or remove that tag (switch groups with Tab and Shift+Tab).
  - There are three marks: ♥ Favorite (F), Later (L), and Unwanted (Del. This only hides the video from the list; the original video is not deleted).
  - In Settings → "Check and clean up", you can delete the records and scene thumbnails of all Unwanted videos at once (the original videos are not deleted). Videos deleted this way do not come back when you reload (to bring them back, use "Clear the record of bulk-deleted videos" in the same place).
  - The **watched** mark is automatic. It is added when you play 90% of a video.
  - **Ctrl+Z** undoes marking operations on videos (the last 50, newest first; cleared when you close the app).
  - "Tag from folder name": adds a tag with the same name as its folder to every video in the list (it shows the count before it adds anything).
  - "Similar videos": groups videos with similar lengths and similar middle scenes. The one to keep is marked, and you can mark the rest as "Unwanted" all at once.
- **Search** (find and watch): Search with the search box.
  - Separate words with spaces to require both (`trip beach`). Use `OR` for either, `-beach` to exclude, and `"summer vacation"` to treat a phrase with a space as one word.
  - `#trip` is a tag, `♥` is Favorites, `status:later` (also `watched`, `unwatched`, `unsorted`, `unwanted`), `length:>30m` and `length:<5m` (`s` for seconds, `h` for hours), `res:4k` (also `1080`, `720`), and `place:text` (part of the folder or file path).
  - The Japanese words (`状態:あとで`, `長さ:>30分`, `解像度:4k`, `場所:文字`) work in either language. The English words are not case-sensitive. `state`, `duration`/`len`, `resolution`, and `path`/`folder` also work as the key words.
  - You can write a memo under "Details" in Search (Ctrl+I). The memo is searched too.
  - "Save" at the right of the search box gives the current search a name and keeps it as a **smart folder**.
- Switch the list between grid and list with the G key (in the grid, move the mouse sideways over a video to change the scene). You can see the available keys under "Shortcuts" in the app.
- **What you can do in Settings**: number of scene thumbnails, watched folders, player (built-in or external) and upscaling, preparing the player in advance, Boss mode, FFmpeg parallelism, language, and "Check and clean up" (library statistics, repair links, checks, bulk delete of Unwanted, checking and recreating scene thumbnails), and "Backup" (create and restore).
- After you add a folder, you are asked whether to also add it to the "Watched folders". If you do, videos that appear in that folder are added automatically (while the app is open and the next time you start it. At startup, the app looks in the background after the list appears and adds only the videos that appeared while it was closed). The "Video folders" list on the left shows the folders you added (including ones you don't watch). Folders with the eye mark are watched folders. Right-click a folder to "Reload", "Watch / Stop watching", or "Remove from list" (removing it does not remove the added videos).

### Language

The app is shown in Japanese or English. At first it follows Windows (Japanese if Windows is Japanese, English otherwise). Change it under "Language" in Settings. After you change and save it, the app asks for your OK and restarts. Tag names, file names, and memos you wrote are shown as they are.

### Playback

- Keys in the player window: Space pause, F full screen, M mute, ↑↓ volume, ←→ 5 seconds, PageUp and PageDown previous and next video, Home from the beginning, Esc close (exit full screen when in full screen).
- If you set the player to "External" in Settings, videos play in another app. Resuming, "Restart", reusing the player window, and Boss mode's "Hide" button work only with the built-in player.
- When you open a video you have partly watched from the list, it **resumes** (when the earlier position is 5 seconds or more and more than 30 seconds before the end). For the first 6 seconds, a "Restart" button appears at the left of the bar at the bottom of the player window. Press it or the Home key to watch from the beginning. If you open a video by clicking a scene, it starts from that scene.
- Even after you close the player window, the window and the player parts stay hidden for 10 minutes and are used for the next video (so the next video starts right away). After 10 minutes of no use, they close for real. Closing the main window closes them too.
- Setting "Prepare the player in advance" (on at first): after the app starts and the list appears, a hidden player window is created to make the first playback faster. It uses a little more memory.
- Rendering parts (shaders) that the player builds are kept in `data\cache\mpv` and used from the next start (if you delete them, they are simply rebuilt).

### Where the data is kept

The `data` folder holds the database (the record of your library), scene thumbnails, settings (`settings.json`), backups, `error.log`, and `cache\mpv`. `error.log` is a record for when something did not work. It may contain the locations of videos that could not be added, so check it and remove video locations before pasting it into Issues or elsewhere.

## System requirements

Windows 10 (22H2) or Windows 11, 64-bit.
Upscaling works on a PC with a GPU (graphics hardware). Without a GPU, upscaling is not available (videos still play normally).
No administrator rights are needed.
.NET is included in the ZIP, so you do not need to install it separately.

## Using it from another Windows user on the same PC

The library of the ZIP version (the `data` folder) is placed next to the exe. So if another Windows user on the same PC uses the exe in the same folder, they **share the same library**. To separate them, put the folder in a different place for each user. "Switching libraries" is planned for a future version.

## About the name and icon

You are free to use the program under the GPL. However, if you distribute a modified version,
please **do not use the name "ENJOYPC MOVIES" or this icon. Use a different name and a different icon.**
(The name and icon are there to tell which app is which.)

## Boss mode (off at first)

Turn it on in Settings (or in the first-run setup) to use it. Press the chosen key (one of Shift, Ctrl, or Alt, either left or right; Shift at first) twice quickly, and every window of the app is hidden from the screen and taskbar, the video is paused, and the sound is muted. Press the same key twice again to restore everything (the video stays paused; the volume goes back). You can also hide with the "Hide" button in the player window.

- The key watcher used to bring the windows back is on **only while hidden** and is removed as soon as they are back. It only checks whether the pressed key is the chosen one and does not use any other key. It does not record, save, or send out keys (this app does not use the network).
- While the mode is off, no key watching happens at all.
- If other software (such as clipboard tools) uses the same key, it will react too. In that case, choose a different key. Ctrl×2 can be the same as the default key of clipboard tools, and Alt×2 can make other apps' menus flash for a moment.

## Contact and bug reports

Use GitHub Issues. For anything related to security, use a private report as described in SECURITY.md.


## Installing (for people who just want to use it)

Get the ZIP (`ENJOYPC_MOVIES-1.1.1-win-x64.zip`) from GitHub Releases, extract it, and start `ENJOYPC_MOVIES.exe`.
For details, see `README.en.txt` (English) or `README.txt` (Japanese) inside the ZIP. The first time you start it, it can take tens of seconds to open while Windows checks it for safety. Please just wait.
If SmartScreen appears, choose "More info" → "Run anyway". There is no signature yet.
The SHA-256 of the ZIP is written on the Releases page.

## Store version (Microsoft Store)

You can also install the same app from the Microsoft Store (https://apps.microsoft.com/detail/9PN5NCDWQQMR).

- **How to install**: Search for "ENJOYPC MOVIES" in the Store and press "Get". You do not need to extract a ZIP, and there is no SmartScreen "Run anyway" step. The Store updates the app automatically. No administrator rights are needed.
- **System requirements**: Windows 10 (22H2) or Windows 11, 64-bit. Same as the ZIP version.
- **Where the data is**: `%LOCALAPPDATA%\ENJOYPC MOVIES\data` (paste this into the File Explorer address bar to open it). It holds your library records, tags, scene thumbnails, settings, backups, and `error.log`. The Store version cannot write to the app folder, so it always uses this place.
- **Your data stays after you uninstall.** Removing ENJOYPC MOVIES from the Store or from "Settings > Apps > Installed apps" does not delete the `data` folder above. If you install it again, you can continue where you left off.
- **To remove everything**: (1) Close ENJOYPC MOVIES. (2) Uninstall it in "Settings > Apps > Installed apps". (3) In File Explorer, open `%LOCALAPPDATA%\ENJOYPC MOVIES` and delete the whole folder. Your original videos are not deleted.
- **Data of the ZIP version**: A ZIP version extracted into an ordinary folder uses the `data` folder next to its exe, so its data is separate from the Store version's. If you put the ZIP version in a place it cannot write to (such as `Program Files`), it uses the same `%LOCALAPPDATA%\ENJOYPC MOVIES\data` as the Store version.
- **How to copy data from the ZIP version (in an ordinary folder) to the Store version by hand** (it is not copied automatically):
  1. Close both the ZIP version and the Store version of ENJOYPC MOVIES.
  2. If you have started the Store version at least once, the folder `%LOCALAPPDATA%\ENJOYPC MOVIES\data` already exists. **Videos and tags you added in the Store version will be lost, so do this only if you have not used it yet.** If the folder exists, move it somewhere else to keep a copy.
  3. Copy the `data` folder from the ZIP version's folder (where `ENJOYPC_MOVIES.exe` is) into `%LOCALAPPDATA%\ENJOYPC MOVIES\` (the result is `%LOCALAPPDATA%\ENJOYPC MOVIES\data`).
  4. Start the Store version. If your list appears as before, it worked. You can keep or delete the ZIP version's `data` folder.
  - Video locations are stored as paths. If you have not moved your videos, they play as before.
- The "Data from a previous version was found" question of the ZIP version does not appear in the Store version.

## How to update

This section is about the ZIP version (the Store updates the Store version automatically).

Extract the ZIP of a new version into a **different folder** from the previous one. Do not overwrite the previous version's folder (files that are no longer needed would be left behind, and if something is open, only some files would be updated).

1. Close the previous version of ENJOYPC MOVIES.
2. Extract the new ZIP next to the previous version's folder (in the same place).
3. Start `ENJOYPC_MOVIES.exe` of the new version. If it says "Data from a previous version of ENJOYPC MOVIES was found", press "Yes" (since "No" is selected at first, click "Yes" instead of pressing Enter). The previous version's `data` folder (library records, tags, scene thumbnails, settings) is moved into the new version's folder. If you open the previous version's exe after the move, it has no data and starts with an empty list.
4. When the list appears as before, you can delete the previous version's folder (a `DATA_MOVED.txt` is left inside). If you pinned the app to the taskbar or Start, pin the new version's exe again.

You are not asked if you extracted it onto a different drive or far away, if the two versions have the same version number, or if you pressed "No". In that case, close both versions, delete the new version's `data` folder (videos and tags you added in the new version go too), and move the previous version's `data` folder next to the new version's exe.
If the data is in `%LOCALAPPDATA%\ENJOYPC MOVIES\data`, every version uses the same place, so you can just continue.

## Building from source

The .NET 10 SDK is required. Put the following three in `src/libs/` (they are not in git).

- `ffmpeg.exe` and `ffprobe.exe` (for the FFmpeg 9.1 gpl-shared build, also the DLLs from the same bin)
- `libmpv-2.dll`

Put the upscaling shaders (`FSR.glsl` and Anime4K) in `src/shaders/` (the app also works without them).
Where to get them and which versions: see `SOURCE.txt`.

```powershell
cd src
dotnet build
```

Build the ZIP to distribute (self-contained) like this:

```powershell
dotnet publish src\ENJOYPC_MOVIES.csproj -c Release -r win-x64 --self-contained true
```

Release builds use ReadyToRun (`PublishReadyToRun`: precompiling to machine code to start a little faster). So always add `-r win-x64`.

## License

GPL-3.0-or-later (`LICENSE`). Licenses of other software: `THIRD-PARTY-NOTICES.txt` and `licenses/`.

## Other records

How the ZIP is made: `docs/DISTRIBUTION.md`. How the Store version (MSIX) is made: `packaging/作り方.md`. Changes: `CHANGELOG.md`. Security reports: `SECURITY.md`.
