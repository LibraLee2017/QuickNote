using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace QuickNote
{
    /// <summary>
    /// Win32 API 声明。所有 P/Invoke 集中在此，便于审计与替换。
    /// </summary>
    internal static class NativeMethods
    {
        public const int WM_HOTKEY = 0x0312;
        public const uint WM_SHOWME_MAGIC = 0xFFFF;
        public const int HWND_BROADCAST = 0xFFFF;

        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_WIN = 0x0008;
        public const uint MOD_NOREPEAT = 0x4000;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;

        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const int WS_EX_LAYERED = 0x00080000;
        public const int CS_DROPSHADOW = 0x00020000;

        public const int SW_RESTORE = 9;
        public const int VK_LBUTTON = 0x01;

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DWM_BLURBEHIND
        {
            public uint dwFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fEnable;
            public IntPtr hRgnBlur;
            [MarshalAs(UnmanagedType.Bool)] public bool fTransitionOnMaximized;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("dwmapi.dll")]
        private static extern int DwmEnableBlurBehindWindow(IntPtr hWnd, ref DWM_BLURBEHIND pBlurBehind);

        [DllImport("dwmapi.dll")]
        private static extern int DwmIsCompositionEnabled(out bool pfEnabled);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        /// <summary>记录创建时的前台窗口标题（打断快照）。</summary>
        public static string GetForegroundWindowTitle()
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero)
            {
                return string.Empty;
            }
            StringBuilder sb = new StringBuilder(512);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        /// <summary>
        /// 跨进程归还焦点。直接 SetForegroundWindow 常被前台锁定策略拒绝，
        /// 故附加输入队列后再设置，必要时模拟一次按键制造输入事件。
        /// </summary>
        public static void RestoreForeground(IntPtr target)
        {
            if (target == IntPtr.Zero || !IsWindow(target))
            {
                return;
            }

            IntPtr fg = GetForegroundWindow();
            uint dummy;
            uint fgThread = GetWindowThreadProcessId(fg, out dummy);
            uint curThread = GetCurrentThreadId();
            bool attached = false;

            if (fgThread != curThread && fgThread != 0)
            {
                attached = AttachThreadInput(curThread, fgThread, true);
            }

            if (IsIconic(target))
            {
                ShowWindow(target, SW_RESTORE);
            }
            SetForegroundWindow(target);
            BringWindowToTop(target);

            if (attached)
            {
                AttachThreadInput(curThread, fgThread, false);
            }

            if (GetForegroundWindow() != target)
            {
                const uint KEYEVENTF_KEYUP = 0x0002;
                keybd_event(0x10, 0, 0, UIntPtr.Zero);   // Shift down
                keybd_event(0x10, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                SetForegroundWindow(target);
            }
        }

        /// <summary>
        /// 模拟滚轮向下滚动（滚动截图用）。
        /// 光标已在选区内时原地滚动、完全不移动鼠标；在选区外时临时移到滚动点，
        /// 注入后立刻恢复原位——用户仍能自由移动鼠标、点工具栏按钮。
        /// </summary>
        public static void ScrollDownAt(Point point, int notches, Rectangle region)
        {
            const uint MOUSEEVENTF_WHEEL = 0x0800;
            POINT current;
            GetCursorPos(out current);
            Point original = new Point(current.X, current.Y);
            bool moved = !region.Contains(original);
            if (moved) SetCursorPos(point.X, point.Y);
            try
            {
                mouse_event(MOUSEEVENTF_WHEEL, 0, 0, unchecked((uint)(-120 * notches)), UIntPtr.Zero);
            }
            finally
            {
                // 必须在注入后立即还原，否则每滚一次就把光标拽回固定点，
                // 用户会觉得"鼠标不受控制"、点不到工具栏按钮。
                if (moved) SetCursorPos(original.X, original.Y);
            }
        }

        public static bool IsEscapePressed()
        {
            return (GetAsyncKeyState(0x1B) & 0x8000) != 0;
        }

        [DllImport("user32.dll")]
        public static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

        /// <summary>重新断言 Topmost，防止被同为置顶的全屏窗口覆盖。</summary>
        public static void AssertTopMost(IntPtr hWnd)
        {
            if (hWnd != IntPtr.Zero && IsWindow(hWnd))
            {
                SetWindowPos(hWnd, HWND_TOPMOST, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
        }

        /// <summary>
        /// 尝试启用 DWM 毛玻璃。Win7 Aero 下生效；Win10/11 已移除该模糊效果，
        /// 调用仅作兼容尝试，UI 层始终使用半透明 + 圆角 Region 的降级方案。
        /// </summary>
        public static bool TryEnableBlurBehind(IntPtr hWnd)
        {
            bool composition = false;
            try
            {
                if (DwmIsCompositionEnabled(out composition) != 0 || !composition)
                {
                    return false;
                }
                DWM_BLURBEHIND bb = new DWM_BLURBEHIND();
                bb.dwFlags = 0x00000001; // DWM_BB_ENABLE
                bb.fEnable = true;
                bb.hRgnBlur = IntPtr.Zero;
                bb.fTransitionOnMaximized = false;
                return DwmEnableBlurBehindWindow(hWnd, ref bb) == 0;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }
    }
}
