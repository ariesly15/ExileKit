#nullable enable
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ExileKit.Core
{
    /// <summary>游戏窗口定位 + 鼠标点击模拟（Win32）。</summary>
    public static class GameInput
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Point
        {
            public int X, Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect
        {
            public int Left, Top, Right, Bottom;
            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        public const int VkControl = 0x11;
        public const int VkShift = 0x10;
        public const int VkAlt = 0x12;
        public const int VkDelete = 0x2E;
        public const int VkInsert = 0x2D;

        delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")]
        static extern bool GetClientRect(IntPtr hwnd, out Rect r);
        [DllImport("user32.dll")]
        static extern bool ClientToScreen(IntPtr hwnd, ref Point p);
        [DllImport("user32.dll")]
        static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")]
        static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")]
        static extern void mouse_event(uint flags, uint dx, uint dy, uint data, IntPtr extra);
        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
        [DllImport("kernel32.dll")]
        static extern IntPtr OpenProcess(int access, bool inherit, uint pid);
        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetTokenInformation(IntPtr token, int cls, out uint info, uint len, out uint ret);

        const uint MouseLeftDown = 0x0002;
        const uint MouseLeftUp = 0x0004;

        /// <summary>查找游戏主窗口（PathOfExile.exe / PathOfExile_x64.exe）的可视顶层窗口。</summary>
        public static IntPtr FindGameWindow()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0) return true;
                try
                {
                    // using 释放 Process 持有的原生句柄：热键轮询会高频调用本方法
                    using var proc = Process.GetProcessById((int)pid);
                    var name = proc.ProcessName;
                    if (name.Equals("PathOfExile_x64", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("PathOfExile", StringComparison.OrdinalIgnoreCase))
                    {
                        found = hwnd;
                        return false;
                    }
                }
                catch
                {
                    // 进程已退出等情况直接跳过
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static bool IsValidWindow(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindow(hwnd);

        /// <summary>窗口标题（调试日志用）。</summary>
        public static string WindowTitle(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        /// <summary>取窗口客户区在屏幕上的矩形（客户区原点换算成屏幕坐标）。</summary>
        public static Rect GetClientScreenRect(IntPtr hwnd)
        {
            Rect r = default;
            GetClientRect(hwnd, out r);
            var p = new Point { X = 0, Y = 0 };
            ClientToScreen(hwnd, ref p);
            return new Rect
            {
                Left = p.X, Top = p.Y,
                Right = p.X + r.Right, Bottom = p.Y + r.Bottom,
            };
        }

        public static Point CursorPosition()
        {
            Point p = default;
            GetCursorPos(out p);
            return p;
        }

        /// <summary>按键当前是否按下（用于轮询 Ctrl+Delete / Ctrl+Insert）。</summary>
        public static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        public static void Activate(IntPtr hwnd) => SetForegroundWindow(hwnd);

        /// <summary>当前前台窗口。</summary>
        public static IntPtr ForegroundWindow() => GetForegroundWindow();

        /// <summary>窗口所属进程是否以管理员权限运行（TokenElevation）。</summary>
        public static bool IsWindowElevated(IntPtr hwnd)
        {
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0) return false;
            var h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return false;
            try { return TokenElevated(h); }
            finally { CloseHandle(h); }
        }

        /// <summary>当前进程是否以管理员权限运行。</summary>
        public static bool IsSelfElevated() => TokenElevated(GetCurrentProcess());

        static bool TokenElevated(IntPtr process)
        {
            IntPtr token;
            if (!OpenProcessToken(process, 0x0008, out token)) return false; // TOKEN_QUERY
            try
            {
                uint info;
                if (!GetTokenInformation(token, 20, out info, sizeof(uint), out _)) return false; // TokenElevation
                return info != 0;
            }
            finally { CloseHandle(token); }
        }

        /// <summary>把光标移到屏幕坐标（不点击）。</summary>
        public static bool MoveTo(int x, int y) => SetCursorPos(x, y);

        /// <summary>在当前光标位置模拟一次左键单击（不移动光标）。按住 30ms，避免点击过快被游戏忽略。</summary>
        /// <remarks>这里的 Thread.Sleep 是有意的同步阻塞：调用方都在后台线程（热键/自动点击任务），
        /// 改成异步会改变调用方契约。</remarks>
        public static void LeftClickHere()
        {
            mouse_event(MouseLeftDown, 0, 0, 0, IntPtr.Zero);
            Thread.Sleep(30);
            mouse_event(MouseLeftUp, 0, 0, 0, IntPtr.Zero);
            Thread.Sleep(20);
        }

        /// <summary>移动到屏幕坐标并模拟一次左键单击。</summary>
        public static void LeftClick(int x, int y)
        {
            SetCursorPos(x, y);
            LeftClickHere();
        }
    }
}
