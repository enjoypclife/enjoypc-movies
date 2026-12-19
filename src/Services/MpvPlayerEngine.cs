// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace EnjoypcMovies.Services
{
    public enum UpscaleMode
    {
        /// <summary>オフ：mpv の初めからの拡大のまま。</summary>
        Off,
        /// <summary>標準：mpv 内蔵の高画質な拡大（名前は設定ファイルとの互換のため Sharpness のまま）。</summary>
        Sharpness,
        /// <summary>実写をくっきり（FSR）。名前は互換のため RealLife4K のまま。</summary>
        RealLife4K,
        /// <summary>アニメをくっきり（Anime4K）。</summary>
        Anime4K
    }

    public sealed class MpvPlayerEngine : IDisposable
    {
        private const string DllName = "libmpv-2.dll";
        private static IntPtr _dllDirectoryCookie;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr AddDllDirectory(string newDirectory);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetDefaultDllDirectories(uint directoryFlags);

        static MpvPlayerEngine()
        {
            string libsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "libs");
            if (Directory.Exists(libsDir))
            {
                // libmpv本体だけでなく同じlibsフォルダに置かれた依存DLLも安全な検索パスで解決する。
                SetDefaultDllDirectories(0x00001000 | 0x00000400); // DEFAULT_DIRS | USER_DIRS
                _dllDirectoryCookie = AddDllDirectory(libsDir);
                NativeLibrary.SetDllImportResolver(typeof(MpvPlayerEngine).Assembly, (name, assembly, searchPath) =>
                {
                    if (!string.Equals(name, DllName, StringComparison.OrdinalIgnoreCase))
                        return IntPtr.Zero;
                    string fullPath = Path.Combine(libsDir, DllName);
                    return NativeLibrary.Load(fullPath);
                });
            }
        }
        private IntPtr _mpvHandle;
        private readonly string _shaderDir;
        private Thread? _eventThread;
        private volatile bool _stopEvents;

        // 起動したときの拡大まわりの値（「オフ」と、段を変えるときの戻し先）。
        private readonly Dictionary<string, string> _baseline = new();
        private static readonly string[] BaselineProps = { "scale", "cscale", "dscale", "deband" };

        private volatile bool _shaderActive;
        private int _shaderProblemReported;
        private volatile bool _voErrorSeen;
        private bool _voFixedByEnv;

        /// <summary>いま使っている mpv の描画（gpu-next か gpu）。</summary>
        public string VoName { get; private set; } = "";
        /// <summary>GPU があるか（Microsoft Basic Display など、GPU の無い画面アダプターだけなら false）。</summary>
        public bool HasRealGpu { get; }
        public string GpuNames { get; }

        /// <summary>シェーダーの読み込み・組み立ての失敗らしいログが出た（裏のスレッドから呼ばれる）。</summary>
        public event Action<string>? ShaderProblem;
        /// <summary>描画を gpu-next から gpu に切り替えた（裏のスレッドから呼ばれる）。</summary>
        public event Action<string>? VoFallback;

        /// <summary>ファイルを開けなかった／最後まで始められなかった。引数は（mpv の理由, 分かればコーデックの名前）。</summary>
        public event Action<string, string?>? FileFailed;

        /// <summary>映像だけ、または音声だけの部品が作れなかった。引数は（映像なら true, 分かればコーデックの名前）。</summary>
        public event Action<bool, string?>? StreamFailed;

        private string? _lastCodec;

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr mpv_create();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int mpv_set_option_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int mpv_initialize(IntPtr ctx);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void mpv_terminate_destroy(IntPtr ctx);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int mpv_command(IntPtr ctx, IntPtr[] args);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int mpv_set_property_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int mpv_get_property(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out double data);

        [DllImport(DllName, EntryPoint = "mpv_get_property", CallingConvention = CallingConvention.Cdecl)]
        private static extern int mpv_get_property_long(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out long data);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr mpv_get_property_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void mpv_free(IntPtr data);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr mpv_error_string(int error);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int mpv_request_log_messages(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string minLevel);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);

        [StructLayout(LayoutKind.Sequential)]
        private struct MpvEvent { public int EventId; public int Error; public ulong ReplyUserdata; public IntPtr Data; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MpvLogMessage { public IntPtr Prefix; public IntPtr Level; public IntPtr Text; public int LogLevel; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MpvEndFile { public int Reason; public int Error; }

        private const int MPV_FORMAT_INT64 = 4;
        private const int MPV_FORMAT_DOUBLE = 5;
        private const int EV_SHUTDOWN = 1, EV_LOG = 2, EV_END_FILE = 7, EV_FILE_LOADED = 8, EV_PLAYBACK_RESTART = 21;
        private volatile bool _timeFileLoaded, _timePlaybackRestart;   // 時間の記録用：LoadFile のあとの最初の1回だけ残す
        private const int END_FILE_ERROR = 4;

        public MpvPlayerEngine(IntPtr windowHandle, string baseDir)
        {
            _shaderDir = Path.Combine(baseDir, "shaders");
            Directory.CreateDirectory(_shaderDir);

            PerfLog.Play("engine ctor 入口");
            (HasRealGpu, GpuNames) = GpuInfo.Detect();
            PerfLog.Play("GPU 検出 終わり");
            if (Environment.GetEnvironmentVariable("ENJOYPC_FORCE_NO_GPU") == "1") HasRealGpu = false;
            AppLog.Write($"[mpv] GPU: {GpuNames}（実GPU={HasRealGpu}）");

            // 描画の選び：gpu-next → gpu。環境変数 ENJOYPC_MPV_VO で固定できる（確かめ用）。
            string? forced = Environment.GetEnvironmentVariable("ENJOYPC_MPV_VO");
            _voFixedByEnv = !string.IsNullOrWhiteSpace(forced);
            string[] candidates = _voFixedByEnv ? new[] { forced!.Trim() } : new[] { "gpu-next", "gpu" };
            Exception? last = null;
            foreach (string vo in candidates)
            {
                try
                {
                    _mpvHandle = CreateAndInit(windowHandle, vo);
                    VoName = vo;
                    AppLog.Write($"[mpv] 描画 vo={vo} で初期化できました");
                    last = null;
                    break;
                }
                catch (Exception ex)
                {
                    last = ex;
                    AppLog.Write($"[mpv] vo={vo} の初期化に失敗: {ex.Message}");
                }
            }
            if (last != null) throw last;

            PerfLog.Play("ベースライン読み取り 前");
            foreach (string p in BaselineProps)
            {
                string? v = GetString(p);
                if (v != null) _baseline[p] = v;
            }
            PerfLog.Play("ベースライン読み取り 後");

            mpv_request_log_messages(_mpvHandle, "warn");
            _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "mpv-events" };
            _eventThread.Start();
        }

        private IntPtr CreateAndInit(IntPtr windowHandle, string vo)
        {
            PerfLog.Play($"mpv_create 前（libmpv の読み込みは最初のここ）vo={vo}");
            IntPtr h = mpv_create();
            PerfLog.Play($"mpv_create 後 vo={vo}");
            if (h == IntPtr.Zero)
                throw new InvalidOperationException(L.T("libmpv-2.dll の初期化に失敗しました。libsフォルダーとDLLの依存ファイルを確認してください。"));
            try
            {
                // wid / vo / hwdec等は初期化前にオプションとして設定する。
                SetOptionOrThrow(h, "wid", windowHandle.ToInt64().ToString());
                SetOptionOrThrow(h, "vo", vo);
                string? api = Environment.GetEnvironmentVariable("ENJOYPC_MPV_API");
                if (!string.IsNullOrWhiteSpace(api)) SetOptionOrThrow(h, "gpu-api", api.Trim());
                SetOptionOrThrow(h, "hwdec", "auto-safe");
                SetOptionOrThrow(h, "keep-open", "yes");
                SetOptionOrThrow(h, "osc", "no");
                // 描画（GPU の準備）を、動画を閉じても捨てずに残す。次の動画の最初の絵が速くなる。
                // 何も開いていないあいだは黒い面のまま（再生の窓は隠しているか、黒い面が見えるだけ）。
                SetOptionOrThrow(h, "force-window", "yes");
                SetCacheOption(h, "gpu-shader-cache-dir");
                SetCacheOption(h, "icc-cache-dir");
                if (Environment.GetEnvironmentVariable("ENJOYPC_MPV_STATS") == "1")
                    SetOptionOrThrow(h, "loop-file", "inf");   // 確かめ用：短い動画をくり返して測る
                if (Environment.GetEnvironmentVariable("ENJOYPC_MPV_LOG") == "1")
                    SetOptionOrThrow(h, "log-file", Path.Combine(AppPaths.DataDir, "mpv.log"));

                PerfLog.Play("mpv_initialize 前");
                int err = mpv_initialize(h);
                PerfLog.Play($"mpv_initialize 後 vo={vo} err={err}");
                if (err < 0)
                    throw new InvalidOperationException(L.F("mpv_initialize エラーコード: {0}", err));
                return h;
            }
            catch
            {
                mpv_terminate_destroy(h);
                throw;
            }
        }

        /// <summary>組み立てたシェーダーなどを data\cache\mpv に残す（決めなければ毎回組み立て直す）。うまくいかなくても再生は続ける。</summary>
        private static void SetCacheOption(IntPtr h, string name)
        {
            try
            {
                string dir = AppPaths.MpvCacheDir;
                Directory.CreateDirectory(dir);
                int r = mpv_set_option_string(h, name, dir);
                if (r < 0) AppLog.Write($"[mpv] {name} を決められませんでした（{r}）");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                AppLog.Write($"[mpv] キャッシュの場所を作れませんでした: {ex.Message}");
            }
        }

        private static void SetOptionOrThrow(IntPtr h, string name, string value)
        {
            int result = mpv_set_option_string(h, name, value);
            if (result < 0)
                throw new InvalidOperationException(L.F("mpvオプション設定に失敗しました: {0} ({1})", name, result));
        }

        private string? GetString(string name)
        {
            if (_mpvHandle == IntPtr.Zero) return null;
            IntPtr p = mpv_get_property_string(_mpvHandle, name);
            if (p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUTF8(p); }
            finally { mpv_free(p); }
        }

        public long? GetInt(string name)
        {
            if (_mpvHandle == IntPtr.Zero) return null;
            return mpv_get_property_long(_mpvHandle, name, MPV_FORMAT_INT64, out long v) >= 0 ? v : null;
        }

        /// <summary>確かめ用：mpv の属性を文字で読む。</summary>
        public string? GetPropertyText(string name) => GetString(name);

        /// <summary>確かめ用：いま映している画（拡大とシェーダーを含む）を画像に保存する。</summary>
        public int SaveScreenshot(string path) => CommandRaw("screenshot-to-file", path, "window");

        /// <summary>確かめ用：位置を決めて一時停止／再開する。</summary>
        public void SetPause(bool pause) => mpv_set_property_string(_mpvHandle, "pause", pause ? "yes" : "no");

        public bool IsPaused => GetString("pause") == "yes";

        /// <summary>動画の大きさと、いま映している大きさ（動画を窓におさめた大きさ）。分からなければ null。</summary>
        public (int VideoW, int VideoH, int ShownW, int ShownH)? GetScaleInfo()
        {
            long? vw = GetInt("video-params/w"), vh = GetInt("video-params/h");
            long? ww = GetInt("osd-width"), wh = GetInt("osd-height");
            if (vw is not > 0 || vh is not > 0 || ww is not > 0 || wh is not > 0) return null;
            double s = Math.Min((double)ww.Value / vw.Value, (double)wh.Value / vh.Value);
            return ((int)vw.Value, (int)vh.Value, (int)Math.Round(vw.Value * s), (int)Math.Round(vh.Value * s));
        }

        private void EventLoop()
        {
            while (!_stopEvents)
            {
                IntPtr h = _mpvHandle;
                if (h == IntPtr.Zero) break;
                IntPtr evPtr = mpv_wait_event(h, 0.25);
                if (evPtr == IntPtr.Zero) continue;
                try
                {
                    var ev = Marshal.PtrToStructure<MpvEvent>(evPtr);
                    if (ev.EventId == EV_SHUTDOWN) break;
                    if (ev.EventId == EV_FILE_LOADED && !_timeFileLoaded) { _timeFileLoaded = true; PerfLog.Play("mpv FILE_LOADED（イベント 8）"); }
                    else if (ev.EventId == EV_PLAYBACK_RESTART && !_timePlaybackRestart) { _timePlaybackRestart = true; PerfLog.Play("mpv PLAYBACK_RESTART（イベント 21・最初の絵）"); }
                    if (ev.EventId == EV_LOG && ev.Data != IntPtr.Zero)
                    {
                        var m = Marshal.PtrToStructure<MpvLogMessage>(ev.Data);
                        HandleLog(Marshal.PtrToStringUTF8(m.Prefix) ?? "", Marshal.PtrToStringUTF8(m.Level) ?? "", (Marshal.PtrToStringUTF8(m.Text) ?? "").TrimEnd());
                    }
                    else if (ev.EventId == EV_END_FILE && ev.Data != IntPtr.Zero)
                    {
                        var e = Marshal.PtrToStructure<MpvEndFile>(ev.Data);
                        if (e.Reason == END_FILE_ERROR && !HandleFileError(e.Error))
                        {
                            string why = ErrorText(e.Error);
                            AppLog.Write($"[mpv] ファイルを開けませんでした: {why}（形式: {_lastCodec ?? "不明"}）");
                            FileFailed?.Invoke(why, _lastCodec);
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Write($"[mpv] イベントの処理で例外: {ex.Message}");
                }
            }
        }

        private int _logCount;

        private void HandleLog(string prefix, string level, string text)
        {
            if (level is "error" or "fatal" or "warn")
            {
                if (Interlocked.Increment(ref _logCount) <= 200)
                    AppLog.Write($"[mpv:{level}] [{prefix}] {text}");
            }
            if (level is "error" or "fatal" && text.Contains("Failed to initialize", StringComparison.OrdinalIgnoreCase) &&
                text.Contains("decoder", StringComparison.OrdinalIgnoreCase))
            {
                // 例："[vd] Failed to initialize a video decoder for codec 'hevc'." / "[ad] ... audio decoder ..."
                bool video = prefix.StartsWith("vd", StringComparison.OrdinalIgnoreCase) || text.Contains("video", StringComparison.OrdinalIgnoreCase);
                var cm = System.Text.RegularExpressions.Regex.Match(text, "codec '([^']+)'");
                string? codec = cm.Success ? cm.Groups[1].Value : null;
                if (codec != null) _lastCodec = codec;
                AppLog.Write($"[mpv] {(video ? "映像" : "音声")}の部品が作れませんでした（形式: {codec ?? "不明"}）");
                StreamFailed?.Invoke(video, codec);
            }
            if (level is "error" or "fatal" && (prefix.StartsWith("vo", StringComparison.OrdinalIgnoreCase) || text.Contains("video_out", StringComparison.OrdinalIgnoreCase)))
                _voErrorSeen = true;

            if (_shaderActive && (level is "error" or "fatal") && prefix.StartsWith("vo", StringComparison.OrdinalIgnoreCase))
            {
                // 描画側のエラーは、シェーダーが原因とみなす（gpu で FSR を読ませたときの "Unrecognized PARAM TYPE" など）。
                if (Interlocked.Exchange(ref _shaderProblemReported, 1) == 0)
                    ShaderProblem?.Invoke(text);
            }
            else if (_shaderActive && level is "error" or "fatal" or "warn" &&
                (text.Contains("shader", StringComparison.OrdinalIgnoreCase) || text.Contains("glsl", StringComparison.OrdinalIgnoreCase) || text.Contains("hook", StringComparison.OrdinalIgnoreCase)))
            {
                if (Interlocked.Exchange(ref _shaderProblemReported, 1) == 0)
                    ShaderProblem?.Invoke(text);
            }
        }

        /// <summary>描画を切り替えて続けたなら true（その場合は「再生できない」知らせを出さない）。</summary>
        private bool HandleFileError(int error)
        {
            // 描画が開けなくて動画が始まらなかったときだけ、gpu に切り替える（壊れた動画では切り替えない）。
            if (!_voErrorSeen || _voFixedByEnv || VoName != "gpu-next") return false;
            _voErrorSeen = false;
            if (mpv_set_property_string(_mpvHandle, "vo", "gpu") >= 0)
            {
                VoName = "gpu";
                AppLog.Write("[mpv] gpu-next で映せなかったので gpu に切り替えました");
                VoFallback?.Invoke("gpu");
            }
            return true;
        }

        public void LoadFile(string filePath, double startSec = 0)
        {
            if (_mpvHandle == IntPtr.Zero) return;
            _lastCodec = null;
            _timeFileLoaded = false;
            _timePlaybackRestart = false;

            if (startSec > 0)
                // mpv 0.38 以降は loadfile の3番目が index なので、オプションの前に -1 を入れる
                ExecuteCommand("loadfile", filePath, "replace", "-1", $"start={startSec.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}");
            else
                ExecuteCommand("loadfile", filePath, "replace");
        }

        /// <summary>
        /// 再生をやめて、何も開いていない状態にする（音も絵も残さない）。mpv と描画の準備は残すので、次の LoadFile が速い。
        /// 再生の窓を閉じて隠すときに使う。一時的な消音・一時停止も戻す（次に開いたとき残らないように）。
        /// </summary>
        public void Stop()
        {
            if (_mpvHandle == IntPtr.Zero) return;
            CommandRaw("stop");
            mpv_set_property_string(_mpvHandle, "pause", "no");
            _lastCodec = null;
            _voErrorSeen = false;
            Interlocked.Exchange(ref _logCount, 0);
            UpscaleGuard.End();   // シェーダーはもう動いていないので「試し中」の印を消す（閉じたときと同じ）
        }

        public void TogglePause() => ExecuteCommand("cycle", "pause");

        public void SeekAbsolute(double seconds)
        {
            // 動画を読み込み中などで失敗することがある。位置の移動は失敗しても止めない。
            CommandRaw("seek", seconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture), "absolute");
        }

        public void SeekRelative(double deltaSeconds)
        {
            CommandRaw("seek", deltaSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture), "relative");
        }

        public void SetVolume(int volume0To100)
        {
            mpv_set_property_string(_mpvHandle, "volume", Math.Clamp(volume0To100, 0, 150).ToString());
        }

        /// <summary>音を消す／戻す（音量の値は変えない）。</summary>
        public void SetMuted(bool muted) => mpv_set_property_string(_mpvHandle, "mute", muted ? "yes" : "no");

        public bool IsMuted => GetString("mute") == "yes";

        /// <summary>全画面のとき、マウスの矢印を動かさないと隠す（ミリ秒。0 以下なら隠さない）。</summary>
        public void SetCursorAutohide(int milliseconds)
            => mpv_set_property_string(_mpvHandle, "cursor-autohide", milliseconds > 0 ? milliseconds.ToString() : "no");

        public void SetSpeed(double speed)
        {
            mpv_set_property_string(_mpvHandle, "speed", speed.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
        }

        public double GetTimePos()
        {
            if (_mpvHandle == IntPtr.Zero) return 0;
            return mpv_get_property(_mpvHandle, "time-pos", MPV_FORMAT_DOUBLE, out double val) >= 0 ? val : 0;
        }

        public double GetDuration()
        {
            if (_mpvHandle == IntPtr.Zero) return 0;
            return mpv_get_property(_mpvHandle, "duration", MPV_FORMAT_DOUBLE, out double val) >= 0 ? val : 0;
        }

        // ---- 高画質化の段 ----

        private static readonly string[] Anime4KFiles =
        {
            "Anime4K_Clamp_Highlights.glsl", "Anime4K_Restore_CNN_M.glsl", "Anime4K_Upscale_CNN_x2_M.glsl",
            "Anime4K_AutoDownscalePre_x2.glsl", "Anime4K_AutoDownscalePre_x4.glsl", "Anime4K_Upscale_CNN_x2_S.glsl"
        };
        private static readonly string[] FsrFiles = { "FSR.glsl" };

        public static bool IsShaderMode(UpscaleMode m) => m is UpscaleMode.RealLife4K or UpscaleMode.Anime4K;

        /// <summary>この段が選べないときの理由（選べるなら null）。</summary>
        public string? UnavailableReason(UpscaleMode mode)
        {
            if (!IsShaderMode(mode)) return null;
            if (!HasRealGpu) return L.T("この PC には GPU が見つかりません");
            // FSR.glsl は新しい描画（gpu-next）向けの書き方。古い描画（gpu）では読めないことを確かめた。
            if (mode == UpscaleMode.RealLife4K && VoName != "gpu-next") return L.T("この PC の描画（gpu）では FSR が読めません");
            string[] files = mode == UpscaleMode.RealLife4K ? FsrFiles : Anime4KFiles;
            foreach (string f in files)
            {
                string path = Path.Combine(_shaderDir, f);
                if (!File.Exists(path)) return L.F("シェーダーのファイル（{0}）がありません", f);
                if (!ShaderHashOk(f, path)) return L.F("シェーダーのファイル（{0}）が、同梱のものと違います（壊れているかもしれません）", f);
            }
            return null;
        }

        // 同梱のシェーダーの SHA-256（docs/UPSCALE_PLAN.md 5-1）。切れた・壊れたファイルは、mpv が読めても「効いている」と見えてしまうため、起動後に 1 回だけ確かめる。
        private static readonly Dictionary<string, string> ShaderSha256 = new(StringComparer.OrdinalIgnoreCase)
        {
            ["FSR.glsl"] = "9f178e6959025b4bf6cede2fab7c3bffd6c6893d1f0f445c0e0fb28def997442",
            ["Anime4K_Clamp_Highlights.glsl"] = "8c5fb67c76bed3021f8a27b050c3b97a6ac1b284f9ce91c04189015c354c0217",
            ["Anime4K_Restore_CNN_M.glsl"] = "67ea3ed26539e8de3b7d307688535d2ff17e8d147e11dda0247da7770dbecf41",
            ["Anime4K_Upscale_CNN_x2_M.glsl"] = "716e02098a68f0d648761f2b96b4dd139e1cb09b174bb369fca3aa34328fff7e",
            ["Anime4K_AutoDownscalePre_x2.glsl"] = "9141668ced0b26512253e6396e805820716f35b57c92950d9da489f8b96a7ba4",
            ["Anime4K_AutoDownscalePre_x4.glsl"] = "dadb7b713cfa1d810c55b5deff616072f3390e546fed1e6a54f80ea555f7b95d",
            ["Anime4K_Upscale_CNN_x2_S.glsl"] = "4c53ec2e287908f7ee7bcb266b0170421626d663576468b7d7dafc62962649a4",
        };
        private readonly Dictionary<string, bool> _shaderHashCache = new(StringComparer.OrdinalIgnoreCase);

        private bool ShaderHashOk(string name, string path)
        {
            if (!ShaderSha256.TryGetValue(name, out string? expected)) return true;
            long size = new FileInfo(path).Length;
            string key = name + "|" + size + "|" + File.GetLastWriteTimeUtc(path).Ticks;
            if (_shaderHashCache.TryGetValue(key, out bool ok)) return ok;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                string actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));
                ok = string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                AppLog.Write($"[mpv] シェーダー {name} の確かめに失敗: {ex.Message}");
                ok = false;
            }
            if (!ok) AppLog.Write($"[mpv] シェーダー {name} の SHA-256 が、同梱のものと合いません");
            _shaderHashCache[key] = ok;
            return ok;
        }

        /// <summary>段を変える。うまくいかなければ「標準」にして、Success=false と理由を返す。</summary>
        public UpscaleResult ApplyUpscaleMode(UpscaleMode mode)
        {
            if (_mpvHandle == IntPtr.Zero) return new(mode, false, L.T("プレイヤーが始まっていません"));

            string? reason = UnavailableReason(mode);
            if (reason == null)
            {
                try
                {
                    Interlocked.Exchange(ref _shaderProblemReported, 0);
                    if (IsShaderMode(mode)) UpscaleGuard.Begin(mode); else UpscaleGuard.End();
                    ApplyCore(mode);
                    return new(mode, true, "");
                }
                catch (Exception ex)
                {
                    reason = ex.Message;
                    AppLog.Write($"[mpv] 段 {mode} を適用できませんでした: {ex.Message}");
                }
            }
            UpscaleGuard.End();
            try { ApplyCore(UpscaleMode.Sharpness); } catch (Exception ex) { AppLog.Write($"[mpv] 標準にも戻せませんでした: {ex.Message}"); }
            return new(UpscaleMode.Sharpness, false, reason);
        }

        private UpscaleMode _coreMode = UpscaleMode.Sharpness;

        /// <summary>拡大しない（動画が映す大きさ以上）ときはシェーダーを止める。Anime4K の整える段は、拡大しなくても動いて重いため。</summary>
        public bool ShadersSuspended { get; private set; }

        public void SetShadersSuspended(bool suspended)
        {
            if (_mpvHandle == IntPtr.Zero || suspended == ShadersSuspended || !IsShaderMode(_coreMode)) return;
            try
            {
                if (suspended)
                {
                    _shaderActive = false;
                    ResetUpscaleState();
                    SetProp("scale", "ewa_lanczossharp");
                    SetProp("cscale", "ewa_lanczossharp");
                    ShadersSuspended = true;
                }
                else
                {
                    ApplyCore(_coreMode);
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"[mpv] シェーダーの止め・再開に失敗: {ex.Message}");
            }
        }

        /// <summary>最後にシェーダーの組み合わせを変えた時刻。</summary>
        public DateTime ShaderChangedUtc { get; private set; } = DateTime.UtcNow;

        /// <summary>シェーダーが本当に動いているか（描画の段の一覧に、その名前があるか）。まだ分からなければ null。</summary>
        public bool? ShadersRunning(UpscaleMode mode)
        {
            string marker = mode == UpscaleMode.RealLife4K ? "FidelityFX" : mode == UpscaleMode.Anime4K ? "Anime4K" : "";
            if (marker.Length == 0) return null;
            string? json = GetString("vo-passes");
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("fresh", out var fresh) || fresh.GetArrayLength() == 0) return null;
                foreach (var pass in fresh.EnumerateArray())
                    if (pass.TryGetProperty("desc", out var d) && (d.GetString() ?? "").Contains(marker, StringComparison.OrdinalIgnoreCase))
                        return true;
                return false;
            }
            catch { return null; }
        }

        private void ApplyCore(UpscaleMode mode)
        {
            ShaderChangedUtc = DateTime.UtcNow;
            _coreMode = mode;
            ShadersSuspended = false;
            _shaderActive = false;
            ResetUpscaleState();
            switch (mode)
            {
                case UpscaleMode.Off:
                    break;
                case UpscaleMode.Sharpness:
                    SetProp("scale", "ewa_lanczossharp");
                    SetProp("cscale", "ewa_lanczossharp");
                    break;
                case UpscaleMode.RealLife4K:
                    SetProp("scale", "ewa_lanczossharp");
                    SetProp("cscale", "ewa_lanczossharp");
                    AppendShaders(FsrFiles);
                    ChangeList("glsl-shader-opts", "append", "FSR/UpscaleMode=1");
                    ChangeList("glsl-shader-opts", "append", "FSR/Sharpness=0.2");
                    _shaderActive = true;
                    break;
                case UpscaleMode.Anime4K:
                    SetProp("scale", "ewa_lanczossharp");
                    SetProp("cscale", "ewa_lanczossharp");
                    AppendShaders(Anime4KFiles);
                    _shaderActive = true;
                    break;
            }
        }

        /// <summary>触る項目を、すべて起動したときの値に戻す。</summary>
        private void ResetUpscaleState()
        {
            ChangeList("glsl-shaders", "clr", "");
            ChangeList("glsl-shader-opts", "clr", "");
            foreach (var kv in _baseline) SetProp(kv.Key, kv.Value);
        }

        private void AppendShaders(string[] files)
        {
            foreach (string f in files)
                ChangeList("glsl-shaders", "append", Path.Combine(_shaderDir, f));
        }

        private void ChangeList(string prop, string op, string value)
        {
            int r = op == "clr" ? CommandRaw("change-list", prop, "clr", "") : CommandRaw("change-list", prop, op, value);
            if (r < 0) throw new InvalidOperationException(L.F("{0} の {1} に失敗しました（{2}）", prop, op, ErrorText(r)));
        }

        private void SetProp(string name, string value)
        {
            int r = mpv_set_property_string(_mpvHandle, name, value);
            if (r < 0) throw new InvalidOperationException(L.F("{0} を {1} にできませんでした（{2}）", name, value, ErrorText(r)));
        }

        private static string ErrorText(int code)
        {
            IntPtr p = mpv_error_string(code);
            return p == IntPtr.Zero ? code.ToString() : Marshal.PtrToStringUTF8(p) ?? code.ToString();
        }

        private void ExecuteCommand(params string[] args)
        {
            int result = CommandRaw(args);
            if (result < 0)
                throw new InvalidOperationException(L.F("mpvコマンドに失敗しました: {0} ({1})", string.Join(" ", args), result));
        }

        private int CommandRaw(params string[] args)
        {
            if (_mpvHandle == IntPtr.Zero) return -1;

            var ptrs = new IntPtr[args.Length + 1];
            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(args[i] + "\0");
                    ptrs[i] = Marshal.AllocHGlobal(bytes.Length);
                    Marshal.Copy(bytes, 0, ptrs[i], bytes.Length);
                }
                ptrs[args.Length] = IntPtr.Zero;
                return mpv_command(_mpvHandle, ptrs);
            }
            finally
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (ptrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(ptrs[i]);
                }
            }
        }

        public void Dispose()
        {
            if (_mpvHandle != IntPtr.Zero)
            {
                _stopEvents = true;
                _eventThread?.Join(2000);
                UpscaleGuard.End();   // きちんと閉じたので「落ちた」印は消す
                mpv_terminate_destroy(_mpvHandle);
                _mpvHandle = IntPtr.Zero;
            }
        }
    }

    public sealed record UpscaleResult(UpscaleMode Applied, bool Success, string Reason);

    /// <summary>落ちたときの守り：シェーダーの段を試している間だけ印のファイルを置く。</summary>
    public static class UpscaleGuard
    {
        private static string FlagPath => Path.Combine(AppPaths.DataDir, "upscale-trying.flag");

        public static void Begin(UpscaleMode mode)
        {
            try { File.WriteAllText(FlagPath, mode.ToString()); } catch { }
        }

        public static void End()
        {
            try { if (File.Exists(FlagPath)) File.Delete(FlagPath); } catch { }
        }

        /// <summary>前回、シェーダーの段を試している途中で終わっていたか。見つけたら印を消す。</summary>
        public static bool PreviousRunCrashed()
        {
            try
            {
                if (!File.Exists(FlagPath)) return false;
                File.Delete(FlagPath);
                return true;
            }
            catch { return false; }
        }
    }

    /// <summary>画面アダプターの名前を読み、GPU があるかを判定する。</summary>
    public static class GpuInfo
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevices(string? device, int devNum, ref DISPLAY_DEVICE dd, int flags);

        private static readonly string[] NoGpuNames =
            { "Basic Display", "Basic Render", "Hyper-V Video", "Remote Display", "Remote Desktop", "Virtual Display" };

        public static (bool HasRealGpu, string Names) Detect()
        {
            var names = new List<string>();
            try
            {
                for (int i = 0; i < 16; i++)
                {
                    var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                    if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
                    if (!string.IsNullOrWhiteSpace(dd.DeviceString) && !names.Contains(dd.DeviceString)) names.Add(dd.DeviceString);
                }
            }
            catch { }
            bool real = names.Any(n => !NoGpuNames.Any(x => n.Contains(x, StringComparison.OrdinalIgnoreCase)));
            return (real, names.Count == 0 ? L.T("（不明）") : string.Join(" / ", names));
        }
    }
}
