// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace EnjoypcMovies.Services
{
    /// <summary>
    /// 窓のタイトルバーを暗くする（Windows の DwmSetWindowAttribute）。
    /// 効かない Windows（古い・仕組みがない）でも、落ちずにそのまま白いタイトルバーで動く。
    /// 各窓のコンストラクターで <see cref="Attach"/> を 1 回呼ぶ。
    /// </summary>
    public static class DarkTitleBar
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;   // 古い Windows 10（1809〜1903）
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void Attach(Window window)
        {
            if (window == null) return;
            window.SourceInitialized += (_, _) => Apply(window);
            // すでに窓ができているとき（まれ）は、すぐ当てる。
            if (new WindowInteropHelper(window).Handle != IntPtr.Zero) Apply(window);
        }

        private static void Apply(Window window)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                int on = 1;
                if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int)) != 0)
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref on, sizeof(int));
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ArgumentException)
            {
                // 効かない Windows。白いタイトルバーのまま使う。
            }
        }
    }
}
