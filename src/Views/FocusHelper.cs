// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System.Windows;
using System.Windows.Input;

namespace EnjoypcMovies.Views
{
    public static class FocusHelper
    {
        /// <summary>
        /// 文字の入力欄から出て、キーが窓に届く状態に戻す。
        /// 窓にフォーカスを移すだけだと、WPF が「窓の中で最後にフォーカスのあった欄」へ戻してしまうので、
        /// 先に窓の中の「最後のフォーカス」を窓そのものにしてから移す。
        /// </summary>
        public static void LeaveTextBox(DependencyObject from)
        {
            if (Window.GetWindow(from) is not { } win) return;
            var scope = FocusManager.GetFocusScope(from);
            if (scope != null) FocusManager.SetFocusedElement(scope, win);
            Keyboard.Focus(win);
            win.Focus();
        }
    }
}
