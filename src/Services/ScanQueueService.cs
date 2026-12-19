// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace EnjoypcMovies.Services;

public sealed record ScanQueueProgress(
    int Discovered,
    int Processed,
    int Registered,
    int SkippedOrFailed,
    int ActiveWorkers,
    int TargetWorkers,
    double SystemCpuPercent,
    double AppMemoryMb,
    string CurrentFile,
    string State);

/// <summary>
/// Bounded producer/consumer scanner. The file list is never materialized in memory.
/// Completed video records are committed by DatabaseService one video at a time.
/// </summary>
public sealed class ScanQueueService
{
    private readonly VideoScannerService _scanner;
    private readonly DatabaseService _database;
    private readonly string _backupDirectory;
    private readonly SemaphoreSlim _pauseGate = new(1, 1);
    private readonly SemaphoreSlim _backupGate = new(1, 1);
    private readonly object _pauseSync = new();
    private bool _isPaused;
    private CancellationTokenSource? _activeRun;

    public event Action<ScanQueueProgress>? ProgressChanged;
    public event Action<string>? Warning;

    public bool IsPaused { get { lock (_pauseSync) return _isPaused; } }
    public void Pause()
    {
        if (_activeRun == null) return;
        lock (_pauseSync)
        {
            if (_isPaused) return;
            _pauseGate.Wait();
            _isPaused = true;
        }
    }
    public void Resume()
    {
        lock (_pauseSync)
        {
            if (!_isPaused) return;
            _isPaused = false;
            _pauseGate.Release();
        }
    }
    public void Cancel() { try { _activeRun?.Cancel(); } catch (ObjectDisposedException) { } }

    public ScanQueueService(VideoScannerService scanner, DatabaseService database, string baseDirectory)
    {
        _scanner = scanner;
        _database = database;
        _backupDirectory = AppPaths.BackupDirectory;
    }

    public async Task RunDirectoryAsync(
        string folder,
        int thumbnailCount = 6,
        int maxConcurrency = 4,
        int checkpointInterval = 100,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException(L.T("登録するフォルダーが指定されていません。"), nameof(folder));
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(L.F("フォルダーが見つかりません: {0}", folder));

        if (_activeRun != null) throw new InvalidOperationException(L.T("動画の登録は、もう動いています。"));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _activeRun = linkedCts;
        cancellationToken = linkedCts.Token;

        maxConcurrency = Math.Clamp(maxConcurrency, 1, 8);
        checkpointInterval = Math.Clamp(checkpointInterval, 25, 1000);
        thumbnailCount = Math.Clamp(thumbnailCount, 1, 32);

        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
            SingleReader = false
        });
        var limiter = new AdaptiveWorkerLimiter(maxConcurrency);
        int discovered = 0, processed = 0, registered = 0, skipped = 0, active = 0;
        string currentFile = string.Empty;
        using var process = Process.GetCurrentProcess();
        var monitor = new ResourceMonitor(process);
        var progressTimer = new PeriodicTimer(TimeSpan.FromSeconds(2));

        var producer = Task.Run(async () =>
        {
            Exception? producerError = null;
            try
            {
                var enumerationOptions = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    ReturnSpecialDirectories = false,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                foreach (var file in Directory.EnumerateFiles(folder, "*", enumerationOptions))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await _pauseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    _pauseGate.Release();
                    if (!VideoScannerService.IsSupportedVideo(file)) continue;
                    await channel.Writer.WriteAsync(file, cancellationToken).ConfigureAwait(false);
                    Interlocked.Increment(ref discovered);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { producerError = ex; }
            finally { channel.Writer.TryComplete(producerError); }
        });

        var workers = Enumerable.Range(0, maxConcurrency).Select(_ => Task.Run(async () =>
        {
            await foreach (var file in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await _pauseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                _pauseGate.Release();
                await limiter.EnterAsync(cancellationToken).ConfigureAwait(false);
                Interlocked.Increment(ref active);
                Interlocked.Exchange(ref currentFile, Path.GetFileName(file));
                try
                {
                    bool added = await _scanner.ScanFileAsync(file, thumbnailCount, cancellationToken).ConfigureAwait(false);
                    if (added) Interlocked.Increment(ref registered);
                    else Interlocked.Increment(ref skipped);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Scan failed: {file}: {ex}");
                    // 画面には件数しか出ないので、どの動画がなぜ登録できなかったかを残す。
                    AppLog.Write($"動画を登録できませんでした: {file}{Environment.NewLine}  理由: {ex.GetType().Name}: {ex.Message}");
                    Interlocked.Increment(ref skipped);
                }
                finally
                {
                    Interlocked.Increment(ref processed);
                    Interlocked.Decrement(ref active);
                    limiter.Exit();

                    int done = Volatile.Read(ref processed);
                    if (done > 0 && done % checkpointInterval == 0)
                    {
                        await TryBackupAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        })).ToArray();

        var monitorTask = Task.Run(async () =>
        {
            while (await progressTimer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                var usage = monitor.Sample();
                int target = limiter.Update(usage.CpuPercent, usage.MemoryPercent);
                ProgressChanged?.Invoke(new ScanQueueProgress(
                    Volatile.Read(ref discovered), Volatile.Read(ref processed), Volatile.Read(ref registered),
                    Volatile.Read(ref skipped), Volatile.Read(ref active), target,
                    usage.CpuPercent, usage.AppMemoryMb, Volatile.Read(ref currentFile), "処理中"));
            }
        });

        bool completed = false;
        try
        {
            await producer.ConfigureAwait(false);
            await Task.WhenAll(workers).ConfigureAwait(false);
            await TryBackupAsync(cancellationToken).ConfigureAwait(false);
            completed = true;
        }
        finally
        {
            progressTimer.Dispose();
            try { await monitorTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Debug.WriteLine($"Resource monitor stopped: {ex}"); }
            Resume();
            _activeRun = null;
        }

        if (completed)
        {
            ProgressChanged?.Invoke(new ScanQueueProgress(discovered, processed, registered, skipped, 0, limiter.Target,
                monitor.LastCpuPercent, monitor.LastMemoryMb, string.Empty, "完了"));
        }
    }

    private async Task TryBackupAsync(CancellationToken ct)
    {
        await _backupGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(_backupDirectory);
            string backupPath = Path.Combine(_backupDirectory, $"library-{DateTime.Now:yyyyMMdd-HHmmss-fff}.db");
            try
            {
                await _database.CreateBackupAsync(backupPath, ct).ConfigureAwait(false);
                PruneBackups(5);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                try { if (File.Exists(backupPath)) File.Delete(backupPath); } catch { }
                Debug.WriteLine($"Database backup failed: {ex}");
                Warning?.Invoke(L.F("データベースバックアップに失敗しました: {0}", ex.Message));
            }
        }
        finally { _backupGate.Release(); }
    }

    private void PruneBackups(int keep)
    {
        try
        {
            var files = new DirectoryInfo(_backupDirectory).GetFiles("library-*.db").OrderByDescending(f => f.CreationTimeUtc).ToList();
            foreach (var old in files.Skip(keep)) old.Delete();
        }
        catch (Exception ex) { Debug.WriteLine($"Backup rotation warning: {ex.Message}"); }
    }

    private sealed class AdaptiveWorkerLimiter
    {
        private readonly object _sync = new();
        private readonly int _maximum;
        private int _active;
        private int _target;
        private TaskCompletionSource<bool> _changed = NewSignal();
        public int Target { get { lock (_sync) return _target; } }

        public AdaptiveWorkerLimiter(int maximum) { _maximum = maximum; _target = maximum; }

        public async Task EnterAsync(CancellationToken ct)
        {
            while (true)
            {
                Task wait;
                lock (_sync)
                {
                    if (_active < _target) { _active++; return; }
                    wait = _changed.Task;
                }
                await wait.WaitAsync(ct).ConfigureAwait(false);
            }
        }

        public void Exit()
        {
            lock (_sync) { _active = Math.Max(0, _active - 1); Pulse(); }
        }

        public int Update(double cpu, double memory)
        {
            int next = cpu >= 90 || memory >= 90 ? 1 : cpu >= 80 || memory >= 82 ? 1 : cpu >= 65 || memory >= 72 ? Math.Max(1, (_maximum + 1) / 2) : _maximum;
            lock (_sync) { if (next != _target) { _target = next; Pulse(); } return _target; }
        }

        private void Pulse() { var old = _changed; _changed = NewSignal(); old.TrySetResult(true); }
        private static TaskCompletionSource<bool> NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ResourceMonitor
    {
        private readonly Process _process;
        private ulong _lastIdle;
        private ulong _lastTotal;
        public double LastCpuPercent { get; private set; }
        public double LastMemoryMb { get; private set; }

        public ResourceMonitor(Process process)
        {
            _process = process;
            ReadCpuTimes(out _lastIdle, out _lastTotal);
        }

        public (double CpuPercent, double AppMemoryMb, double MemoryPercent) Sample()
        {
            _process.Refresh();
            LastMemoryMb = _process.WorkingSet64 / 1024.0 / 1024.0;

            if (ReadCpuTimes(out ulong idle, out ulong total))
            {
                ulong idleDelta = idle >= _lastIdle ? idle - _lastIdle : 0;
                ulong totalDelta = total >= _lastTotal ? total - _lastTotal : 0;
                LastCpuPercent = totalDelta > 0
                    ? Math.Clamp((totalDelta - Math.Min(totalDelta, idleDelta)) * 100.0 / totalDelta, 0, 100)
                    : 0;
                _lastIdle = idle;
                _lastTotal = total;
            }

            var memory = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            double memoryPercent = 0;
            if (GlobalMemoryStatusEx(ref memory) && memory.TotalPhysical > 0)
                memoryPercent = Math.Clamp((memory.TotalPhysical - memory.AvailablePhysical) * 100.0 / memory.TotalPhysical, 0, 100);

            return (LastCpuPercent, LastMemoryMb, memoryPercent);
        }

        private static bool ReadCpuTimes(out ulong idle, out ulong total)
        {
            idle = total = 0;
            if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime)) return false;
            idle = ToUInt64(idleTime);
            total = ToUInt64(kernelTime) + ToUInt64(userTime);
            return true;
        }

        private static ulong ToUInt64(FileTime value) => ((ulong)value.HighDateTime << 32) | value.LowDateTime;

        [StructLayout(LayoutKind.Sequential)]
        private struct FileTime
        {
            public uint LowDateTime;
            public uint HighDateTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhysical;
            public ulong AvailablePhysical;
            public ulong TotalPageFile;
            public ulong AvailablePageFile;
            public ulong TotalVirtual;
            public ulong AvailableVirtual;
            public ulong AvailableExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
    }

}
