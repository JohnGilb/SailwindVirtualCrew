using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Keeps the harness game window from taking focus. Modes:
    ///   minimized - minimized without activation (default; the game keeps rendering at full rate)
    ///   bottom    - normal window at the bottom of the z-order
    ///   offscreen - moved past the right edge of the virtual desktop
    ///   show      - brought to the top of the z-order without activation (for a human to look at)
    /// Screenshots render cameras into RenderTextures, so they do not need the window to be visible
    /// (except `ui:true` captures, which read the back buffer).
    /// </summary>
    internal static class WindowGuard
    {
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        private static readonly IntPtr HWND_TOP = IntPtr.Zero;
        private const int SW_SHOWMINNOACTIVE = 7;
        private const int SW_SHOWNOACTIVATE = 4;
        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_CXVIRTUALSCREEN = 78;

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

        private static IntPtr _hwnd;
        public static string Mode { get; private set; } = "bottom";
        public static int FocusRestores { get; private set; }

        public static IntPtr FindGameWindow()
        {
            if (_hwnd != IntPtr.Zero && IsWindow(_hwnd)) return _hwnd;
            uint myPid = (uint)Process.GetCurrentProcess().Id;
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid != myPid) return true;
                var sb = new StringBuilder(64);
                GetClassName(h, sb, sb.Capacity);
                if (sb.ToString() != "UnityWndClass") return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            _hwnd = found;
            return found;
        }

        public static bool IsForeground()
        {
            IntPtr h = FindGameWindow();
            return h != IntPtr.Zero && GetForegroundWindow() == h;
        }

        public static bool IsMinimized()
        {
            IntPtr h = FindGameWindow();
            return h != IntPtr.Zero && IsIconic(h);
        }

        /// <summary>If the game window is foreground, hand focus back to the window the launcher recorded.</summary>
        public static void GiveBackFocus(long restoreHwnd)
        {
            IntPtr h = FindGameWindow();
            if (h == IntPtr.Zero || restoreHwnd == 0) return;
            if (GetForegroundWindow() != h) return;
            var target = new IntPtr(restoreHwnd);
            if (!IsWindow(target)) return;
            if (SetForegroundWindow(target)) FocusRestores++;
        }

        public static void Apply(string mode)
        {
            IntPtr h = FindGameWindow();
            if (h == IntPtr.Zero) return;
            Mode = mode ?? "bottom";
            switch (Mode)
            {
                case "minimized":
                    if (!IsIconic(h)) ShowWindow(h, SW_SHOWMINNOACTIVE);
                    break;
                case "offscreen":
                    int x = GetSystemMetrics(SM_XVIRTUALSCREEN) + GetSystemMetrics(SM_CXVIRTUALSCREEN) + 200;
                    SetWindowPos(h, HWND_BOTTOM, x, 0, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
                    break;
                case "show":
                    if (IsIconic(h)) ShowWindow(h, SW_SHOWNOACTIVATE);
                    SetWindowPos(h, HWND_TOP, 80, 80, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
                    break;
                default:
                    Mode = "bottom";
                    if (IsIconic(h)) ShowWindow(h, SW_SHOWNOACTIVATE);
                    SetWindowPos(h, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    break;
            }
        }
    }
}
