ENJOYPC MOVIES 1.1.1  (English)
=====================================================================
日本語の説明は README.txt です。 / The Japanese version is README.txt.

A Windows app for browsing, managing, and playing the videos on your PC.
It lines up scene thumbnails for each video, so you can check what is inside at a glance. You can sort a large number of videos with tags.

- No network access. Video locations, names, play history, and so on stay only in the data folder on this PC.
- The original videos are never moved, deleted, or rewritten.
- License: GPL-3.0-or-later (Copyright (C) 2026 enjoypclife). Free, with no warranty.
- The only official sources are the GitHub Releases page (ZIP version: https://github.com/enjoypclife/enjoypc-movies/releases) and the Microsoft Store (Store version: https://apps.microsoft.com/detail/9PN5NCDWQQMR). Copies distributed anywhere else may have been tampered with, so please do not use them.
- The app is available in Japanese and English (see "Language" below).

System requirements
-------------------
Windows 10 (22H2) or Windows 11, 64-bit.
Upscaling works on a PC with a GPU (graphics hardware). Without a GPU, upscaling is not available (videos still play normally).
No administrator rights are needed.
.NET is included in this ZIP, so you do not need to install it separately.

A Microsoft Store version is also available (https://apps.microsoft.com/detail/9PN5NCDWQQMR . Same app as the ZIP version). For how to install it, where its data is, and how to remove it, see the "Store version" section of README.en.md on GitHub, or the usage page on the website.

How to install
--------------
1. Right-click the ZIP and choose "Extract All" to extract it to any place you can write to (for example, inside Documents).
2. Double-click ENJOYPC_MOVIES.exe in the extracted folder.
   - The first time you start it, it can take tens of seconds to open while Windows checks it for safety. Please just wait.
   - The first time you start it, a blue screen "Windows protected your PC" may appear.
     This ZIP does not have a digital signature yet. Choose "More info" -> "Run anyway" and it starts.
   - First, a screen asks how many scene thumbnails to make (6 or 12). On the same screen you can also choose Boss mode (off at first; see below).
   - Then open "Sort" and choose a video folder with "+" (Add a folder) under "Video folders" on the left (the original videos are not moved).
   - You can also drop a video folder from File Explorer onto the ENJOYPC MOVIES window (on either Search or Sort).
     The app switches to Sort and shows the videos in the folder you dropped (if you drop several folders, it shows "Unsorted").
     Dropping only video files does not add anything. Drop the folder.
   - After adding, you are asked whether to also add it to the "Watched folders". If you do, videos that appear in that folder are added automatically (while the app is open and the next time you start it. At startup, the app looks in the background after the list appears and adds only the videos that appeared while it was closed).
   - The "Video folders" list on the left shows the folders you added (including ones you don't watch). Folders with the eye mark are watched folders. Right-click a folder to "Reload", "Watch / Stop watching", or "Remove from list" (removing it does not remove the added videos).

Overview
--------

There are two screens, "Search" and "Sort", at the top center (switch with Ctrl+1 and Ctrl+2). Videos play in a separate player window.

- Sort (organize): On the left, choose "Unsorted" (videos with no tags at all), "Later", "Similar videos", a video folder, or a tag. Pick videos in the list in the middle, then add tags with the "Tag palette" on the right.
  - The tool for sorting is the tag. Tags are arranged in groups (genre, series, and so on).
  - The palette has slots 1 to 9 for each group. Press the number keys 1 to 9 to add or remove that tag (switch groups with Tab and Shift+Tab).
  - There are three marks: Favorite (F), Later (L), and Unwanted (Del. This only hides the video from the list; the original video is not deleted).
  - In Settings -> "Check and clean up", you can delete the records and scene thumbnails of all Unwanted videos at once (the original videos are not deleted). Videos deleted this way do not come back when you reload (to bring them back, use "Clear the record of bulk-deleted videos" in the same place).
  - The watched mark is automatic. It is added when you play 90% of a video.
  - Ctrl+Z undoes marking operations on videos (the last 50, newest first; cleared when you close the app).
  - "Tag from folder name": adds a tag with the same name as its folder to every video in the list (it shows the count before it adds anything).
  - "Similar videos": groups videos with similar lengths and similar middle scenes. The one to keep is marked, and you can mark the rest as "Unwanted" all at once.
- Search (find and watch): Search with the search box.
  - Separate words with spaces to require both (trip beach). Use OR for either, -beach to exclude, and "summer vacation" to treat a phrase with a space as one word.
  - #trip is a tag, a heart (♥) is Favorites, status:later (also watched, unwatched, unsorted, unwanted), length:>30m and length:<5m (s for seconds, h for hours), res:4k (also 1080, 720), and place:text (part of the folder or file path).
  - The Japanese words (状態:あとで, 長さ:>30分, 解像度:4k, 場所:文字) work in either language. The English words are not case-sensitive. state, duration/len, resolution, and path/folder also work as the key words.
  - You can write a memo under "Details" in Search (Ctrl+I). The memo is searched too.
  - "Save" at the right of the search box gives the current search a name and keeps it as a smart folder.
- Switch the list between grid and list with the G key (in the grid, move the mouse sideways over a video to change the scene). You can see the available keys under "Shortcuts" in the app.

What you can do in Settings: number of scene thumbnails, watched folders, player (built-in or external) and upscaling, preparing the player in advance, Boss mode,
FFmpeg parallelism, language, and "Check and clean up" (library statistics, repair links, checks, bulk delete of Unwanted, checking and recreating scene thumbnails), and "Backup" (create and restore).

Language
--------
The app is shown in Japanese or English. At first it follows Windows (Japanese if Windows is Japanese, English otherwise).
Change it under "Language" in Settings. After you change and save it, the app asks for your OK and restarts.
Tag names, file names, and memos you wrote are shown as they are.

Playback
--------
- Keys in the player window: Space pause, F full screen, M mute, Up/Down volume, Left/Right 5 seconds, PageUp and PageDown previous and next video, Home from the beginning, Esc close (exit full screen when in full screen).
- If you set the player to "External" in Settings, videos play in another app. Resuming, "Restart", reusing the player window, and Boss mode's "Hide" button work only with the built-in player.
- When you open a video you have partly watched from the list, it resumes (when the earlier position is 5 seconds or more and more than 30 seconds before the end).
  For the first 6 seconds, a "Restart" button appears at the left of the bar at the bottom of the player window. Press it or the Home key to watch from the beginning.
  If you open a video by clicking a scene, it starts from that scene.
- Even after you close the player window, the window and the player parts stay hidden for 10 minutes and are used for the next video (so the next video starts right away).
  After 10 minutes of no use, they close for real. Closing the main window closes them too.
- Setting "Prepare the player in advance" (on at first): after the app starts and the list appears, a hidden player window is created
  to make the first playback faster. It uses a little more memory.

Where the data is kept
----------------------
The data folder in the extracted folder holds the database (the record of your library), scene thumbnails, settings (settings.json), backups, and error.log.
error.log is a record for when something did not work. It may contain the locations of videos that could not be added, so check it and remove video locations before pasting it into Issues or elsewhere.
Rendering parts (shaders) that the player builds are kept in data\cache\mpv and used from the next start (if you delete them, they are simply rebuilt).
If the folder cannot be written to (for example, inside Program Files),
the data goes to %LOCALAPPDATA%\ENJOYPC MOVIES\data automatically.

Using it from another Windows user on the same PC
-------------------------------------------------

The library of the ZIP version (the data folder) is placed next to the exe. So if another Windows user on the same PC uses the exe in the same folder, they share the same library. To separate them, put the folder in a different place for each user. "Switching libraries" is planned for a future version.

How to update
-------------
This section is about the ZIP version (the Store updates the Store version automatically).
Extract the ZIP of a new version into a different folder from the previous one. Do not overwrite the previous version's folder.
(If you overwrite, files that are no longer needed would be left behind, and if something is open, only some files would be updated.)

1. Close the previous version of ENJOYPC MOVIES.
2. Extract the new ZIP next to the previous version's folder (in the same place).
   Example: ENJOYPC_MOVIES-1.1.1-win-x64 is created next to Documents\ENJOYPC_MOVIES-1.1.0-win-x64.
3. Start ENJOYPC_MOVIES.exe of the new version.
   If it says "Data from a previous version of ENJOYPC MOVIES was found", press "Yes"
   (since "No" is selected at first, click "Yes" instead of pressing Enter).
   The previous version's data folder (library records, tags, scene thumbnails, settings) is moved into the new version's folder.
   (If you open the previous version's exe after the move, it has no data and starts with an empty list.)
4. When the list appears as before, you can delete the previous version's folder (a DATA_MOVED.txt is left inside).
   If you pinned the app to the taskbar or Start, pin the new version's ENJOYPC_MOVIES.exe again.

You are not asked in these cases. Move the data by hand as described below.
- You extracted the two versions onto different drives, or far from each other
- The two versions have the same version number
- You pressed "No" when asked (the new version starts with an empty list)

Moving it by hand:
1. Close both the previous and the new version of ENJOYPC MOVIES.
2. If the new version's folder has a data folder, delete it.
   (Videos and tags you added in the new version go too. Do this only if you have not used the new version yet.)
3. Move the previous version's data folder next to the new version's ENJOYPC_MOVIES.exe.

If the data is in %LOCALAPPDATA%\ENJOYPC MOVIES\data (see "Where the data is kept" above),
every version uses the same place, so you can just continue.

How to uninstall
----------------
Delete the extracted folder. If there is a %LOCALAPPDATA%\ENJOYPC MOVIES folder, delete that too.
Your original videos are not deleted.

Boss mode (off at first)
------------------------
Turn it on in Settings (or in the first-run setup) to use it. Press the chosen key (one of Shift, Ctrl, or Alt; Shift at first) twice quickly,
and every window of the app is hidden from the screen and taskbar, the video is paused, and the sound is muted.
Press the same key twice again to restore everything (the video stays paused; the volume goes back).
You can also hide with the "Hide" button in the player window.
- The key watcher used to bring the windows back is on only while hidden and is removed as soon as they are back.
  It only checks whether the pressed key is the chosen one and does not use any other key. It does not record, save, or send out keys (this app does not use the network).
- While the mode is off, no key watching happens at all.
- If other software (such as clipboard tools) uses the same key, it will react too. In that case, choose a different key. Ctrl x2 can be the same as the default key of clipboard tools, and Alt x2 can make other apps' menus flash for a moment.

About the name and icon
-----------------------
You are free to use the program under the GPL. However, if you distribute a modified version,
please do not use the name "ENJOYPC MOVIES" or this icon. Use a different name and a different icon.

Other software included
-----------------------
FFmpeg, mpv, and others are included. Licenses and where to get them are in
THIRD-PARTY-NOTICES.txt and the licenses folder; where to get the source is in SOURCE.txt.
You can also open them from the "About this app" page in Settings.

Contact and bug reports
-----------------------
GitHub Issues: https://github.com/enjoypclife/enjoypc-movies/issues
For anything related to security, use Security -> Report a vulnerability (private) in the same place.
Please do not write video file names, locations, or images (when you paste error.log, remove the video locations in it).
