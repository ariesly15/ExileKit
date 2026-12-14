using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ExileKit.Utils
{
    /// <summary>
    /// 让原生标题栏跟随主题深浅。WPF 的 Window 背景由我们控制，但标题栏归 DWM 管，
    /// 深色主题下若不同步会留一条白色标题栏，与主体割裂。
    /// 低版本 Windows 上调用失败只返回非 0，静默忽略即可，不影响功能。
    /// </summary>
    public static class WindowChrome
    {
        [DllImport("dwmapi.dll", PreserveSig = true)]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        // Win10 2004+ / Win11 用 20；Win10 1809~1909 用 19
        const int DwmwaUseImmersiveDarkMode = 20;
        const int DwmwaUseImmersiveDarkModeOld = 19;

        /// <summary>按主题深浅切换标题栏。窗口尚未创建句柄时直接跳过。</summary>
        public static void SetDarkTitleBar(Window window, bool dark)
        {
            if (window == null) return;
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int v = dark ? 1 : 0;
            if (TrySet(hwnd, DwmwaUseImmersiveDarkMode, v)) return;
            TrySet(hwnd, DwmwaUseImmersiveDarkModeOld, v);
        }

        static bool TrySet(IntPtr hwnd, int attr, int value)
        {
            try { return DwmSetWindowAttribute(hwnd, attr, ref value, sizeof(int)) == 0; }
            catch { return false; }
        }
    }
}
