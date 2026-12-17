// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace EnjoypcMovies.Services
{
    public sealed class FolderWatcherService : IDisposable
    {
        private readonly VideoScannerService _scanner;
        private readonly SettingsService _settings;
        private readonly List<FileSystemWatcher> _watchers = new();
        private readonly ConcurrentDictionary<string, byte> _pendingFiles = new(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".avi", ".wmv", ".mov", ".webm", ".flv", ".m4v", ".ts", ".m2ts", ".mpg", ".mpeg"
        };

        public event Action<string>? OnNewVideoRegistered;
        public int PendingCount => _pendingFiles.Count;

        public FolderWatcherService(VideoScannerService scanner, SettingsService settings)
        {
            _scanner = scanner;
            _settings = settings;
        }

        public void StartWatching()
        {
            StopWatching();

            if (!_settings.Current.AutoWatchOnStartup) return;

            foreach (var folder in _settings.Current.WatchedFolders)
            {
                if (!Directory.Exists(folder)) continue;

                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                    EnableRaisingEvents = true
                };

                watcher.Created += (_, e) => EnqueueFile(e.FullPath);
                watcher.Renamed += (_, e) => EnqueueFile(e.FullPath);

                _watchers.Add(watcher);
            }
        }

        private void EnqueueFile(string filePath)
        {
            if (!SupportedExtensions.Contains(Path.GetExtension(filePath))) return;
            if (!_pendingFiles.TryAdd(filePath, 0)) return;

            _ = Task.Run(async () =>
            {
                try
                {
                    if (!await WaitForFileReadyAsync(filePath, TimeSpan.FromMinutes(5))) return;

                    bool registered = await _scanner.ScanFileAsync(
                        filePath,
                        thumbnailCount: _settings.Current.ThumbnailCount);

                    if (registered)
                        OnNewVideoRegistered?.Invoke(filePath);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Folder watcher failed for {filePath}: {ex}");
                }
                finally
                {
                    _pendingFiles.TryRemove(filePath, out _);
                }
            });
        }

        private static async Task<bool> WaitForFileReadyAsync(string filePath, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (!File.Exists(filePath)) return false;

                try
                {
                    using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.None);
                    if (fs.Length > 0) return true;
                }
                catch (IOException)
                {
                }
                await Task.Delay(2000);
            }
            return false;
        }

        public void StopWatching()
        {
            foreach (var w in _watchers)
            {
                w.EnableRaisingEvents = false;
                w.Dispose();
            }
            _watchers.Clear();
        }

        public void Dispose() => StopWatching();
    }
}
