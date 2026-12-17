// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace EnjoypcMovies.Services
{
    /// <summary>ボスが来たモードで使うキー（左右どちらでもよい）。</summary>
    public enum BossKey { Shift, Ctrl, Alt }

    /// <summary>
    /// 「選んだキー（初めは Shift）をすばやく 2 回」の判定（時間と順番だけ。キーの中身は持たない）。
    /// 2 回の押し下げが 0.4 秒以内で、あいだにそのキー以外のキーがなければ成立する。
    /// </summary>
    public sealed class DoubleKeyDetector
    {
        public const int WindowMs = 400;
        private long _lastKeyMs = long.MinValue;

        /// <summary>選んだキーが押された（押しっぱなしのくり返しは呼ばない）。2 回目で true。</summary>
        public bool KeyDown(long nowMs)
        {
            if (_lastKeyMs != long.MinValue && nowMs - _lastKeyMs <= WindowMs)
            {
                _lastKeyMs = long.MinValue;
                return true;
            }
            _lastKeyMs = nowMs;
            return false;
        }

        /// <summary>選んだキー以外のキーが押された。「あいだにほかのキーをはさんだ」ことだけを使い、何のキーかは使わない。</summary>
        public void OtherKey() => _lastKeyMs = long.MinValue;

        public void Reset() => _lastKeyMs = long.MinValue;
    }

    /// <summary>
    /// ボスが来たモードで「隠しているあいだだけ」つけるキーの見張り（WH_KEYBOARD_LL）。
    /// 見るのは選んだキー（Shift・Ctrl・Alt のどれか。左右どちらでも）だけ：その連続 2 回を見つけたら知らせる。キーは記録しない・保存しない・外へ送らない。
    /// （Windows の仕組み上、すべてのキーがこの見張りを通るが、選んだキーかどうかを調べて、
    ///   ほかのキーは「選んだキーではない」ことだけを使う。）
    /// 戻したらすぐ <see cref="Stop"/> で外す。アプリを閉じるときも外す（<see cref="Dispose"/>）。
    /// </summary>
    public sealed class BossModeService : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
        private const uint VK_SHIFT = 0x10, VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1;
        private const uint VK_CONTROL = 0x11, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3;
        private const uint VK_MENU = 0x12, VK_LMENU = 0xA4, VK_RMENU = 0xA5;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);

        /// <summary>アプリの窓を使っているとき（WPF のキーの知らせ）に使う共通の判定。</summary>
        public static readonly DoubleKeyDetector Detector = new();

        /// <summary>いま選んでいるキー。設定を読んだとき・変えたときに <see cref="Configure"/> で入れる。</summary>
        public static BossKey SelectedKey { get; private set; } = BossKey.Shift;

        public static void Configure(BossKey key)
        {
            if (key == SelectedKey) return;
            SelectedKey = key;
            Detector.Reset();
        }

        private static bool IsSelectedVk(uint vk) => SelectedKey switch
        {
            BossKey.Ctrl => vk is VK_CONTROL or VK_LCONTROL or VK_RCONTROL,
            BossKey.Alt => vk is VK_MENU or VK_LMENU or VK_RMENU,
            _ => vk is VK_SHIFT or VK_LSHIFT or VK_RSHIFT,
        };

        /// <summary>アプリの窓を使っているときに、選んだキー×2 が見つかった（UI のスレッドで呼ばれる）。</summary>
        public static event Action? KeyTwiceInApp;

        /// <summary>オンのときだけ、アプリの窓に届くキーのメッセージを見る（見張り＝フックは使わない）。</summary>
        public static bool Enabled { get; private set; }

        private static bool _filterAttached;
        private static bool _hooking;   // 隠しているあいだは、見張りの側で数える

        public static void Configure(BossKey key, bool enabled)
        {
            Configure(key);
            Enabled = enabled;
            Detector.Reset();
            if (!_filterAttached)
            {
                _filterAttached = true;
                System.Windows.Interop.ComponentDispatcher.ThreadFilterMessage += OnThreadMessage;
            }
        }

        // WPF のキーのイベントより手前（Win32 のメッセージ）で見る。Alt のように、WPF が 2 回目を届けないキーがあるため。
        // 見るのはキーの種類（選んだキーか）と、押しっぱなしのくり返しかどうかだけ。何も止めない。
        private static void OnThreadMessage(ref System.Windows.Interop.MSG msg, ref bool handled)
        {
            if (!Enabled || _hooking) return;
            // Alt を選んでいるとき：Alt を 1 回押して離すと Windows が窓のメニューの状態に入り、2 回目の Alt が届かなくなる。
            // アプリの中ではその「離したとき」の処理だけ止める（このアプリにはメニューバーがない）。
            if (msg.message == WM_SYSKEYUP && SelectedKey == BossKey.Alt && (uint)msg.wParam.ToInt64() == VK_MENU)
            {
                handled = true;
                return;
            }
            if (msg.message != WM_KEYDOWN && msg.message != WM_SYSKEYDOWN) return;
            uint vk = (uint)msg.wParam.ToInt64();
            if (IsSelectedVk(vk))
            {
                bool repeat = ((msg.lParam.ToInt64() >> 30) & 1) != 0;
                if (!repeat && Detector.KeyDown(Environment.TickCount64)) {
                    var handler = KeyTwiceInApp;
                    if (handler != null) System.Windows.Application.Current?.Dispatcher.BeginInvoke(handler);   // メッセージの処理の外で動かす
                }
            }
            else
            {
                Detector.OtherKey();
            }
        }

        private readonly Action _keyTwice;
        private LowLevelKeyboardProc? _proc;   // 外すまで持つ（片づけられないように）
        private IntPtr _hook = IntPtr.Zero;
        private bool _keyIsDown;

        /// <param name="keyTwice">選んだキー×2 が見つかった（UI のスレッドで呼ばれる）。</param>
        public BossModeService(Action keyTwice) => _keyTwice = keyTwice;

        public bool IsHooked => _hook != IntPtr.Zero;

        /// <summary>見張りをつける。つけられなければ false（そのときは窓を隠してはいけない）。</summary>
        public bool Start()
        {
            if (_hook != IntPtr.Zero) return true;
            Detector.Reset();
            _keyIsDown = false;
            _proc = HookProc;
            _hooking = true;
            try
            {
                using var process = Process.GetCurrentProcess();
                IntPtr module = GetModuleHandle(process.MainModule?.ModuleName);
                _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, module, 0);
            }
            catch (Exception ex)
            {
                AppLog.Write($"[boss] キーの見張りをつけられませんでした: {ex.Message}");
                _hook = IntPtr.Zero;
            }
            if (_hook == IntPtr.Zero) { _proc = null; _hooking = false; }
            return _hook != IntPtr.Zero;
        }

        /// <summary>見張りを外す。つけていなければ何もしない。</summary>
        public void Stop()
        {
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
            _proc = null;
            _hooking = false;
            _keyIsDown = false;
            Detector.Reset();
        }

        public void Dispose() => Stop();

        private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                // KBDLLHOOKSTRUCT の最初の項目（仮想キーのコード）だけを読む。
                uint vk = (uint)Marshal.ReadInt32(lParam);
                int msg = wParam.ToInt32();
                bool isSelected = IsSelectedVk(vk);
                if (isSelected)
                {
                    if (msg is WM_KEYDOWN or WM_SYSKEYDOWN)
                    {
                        // 押しっぱなしのくり返しは数えない（先に離されるまで 1 回）。
                        if (!_keyIsDown)
                        {
                            _keyIsDown = true;
                            if (Detector.KeyDown(Environment.TickCount64))
                                System.Windows.Application.Current?.Dispatcher.BeginInvoke(_keyTwice);
                        }
                    }
                    else if (msg is WM_KEYUP or WM_SYSKEYUP)
                    {
                        _keyIsDown = false;
                    }
                }
                else if (msg is WM_KEYDOWN or WM_SYSKEYDOWN)
                {
                    Detector.OtherKey();
                }
            }
            // 何も止めない・変えない：いつも次へ渡す。
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }
    }
}
