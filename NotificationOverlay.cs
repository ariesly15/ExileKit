using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace RedBeastTool.Wpf
{
    /// <summary>
    /// 面向“工具在后台 / 游戏不在前台”场景的两类提示实现：
    /// ① 顶层提示卡片（WPF 无边框 Topmost 小窗，带「知道了」，不受免打扰抑制，一定能看到）；
    /// ② 托盘气泡 / 系统 Toast（纯 Win32 Shell_NotifyIcon，不依赖 WinForms，作为不打断的补充）。
    /// 与 MainWindow 主体分离在此部分类，避免给主文件引入 WinForms/Draw 命名空间造成类型二义。
    /// </summary>
    public partial class MainWindow
    {
        // ============ 统一入口：顶层卡片 + 托盘气泡 ============

        /// <summary>提示用户：同时弹顶层卡片与系统托盘气泡。任一失败都只记日志、不抛出。</summary>
        void NotifyUser(string title, string message)
        {
            Log.Info($"弹出通知 · {title} · {message?.Replace("\n", " / ")}");
            try { ShowTopNotice(title, message); }
            catch (Exception ex) { Log.Error("顶层提示卡片显示失败", ex); }
            try { ShowBalloon(title, message); }
            catch (Exception ex) { Log.Error("托盘气泡通知失败", ex); }
        }

        // ============ ① 顶层提示卡片 ============

        Window _noticeWin;

        void ShowTopNotice(string title, string message)
        {
            CloseTopNotice();

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37)),
            });
            stack.Children.Add(new TextBlock
            {
                Text = message,
                FontSize = 14,
                Foreground = new SolidColorBrush(Color.FromRgb(0x4B, 0x55, 0x63)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0),
                MaxWidth = 380,
            });
            // 与主软件结果弹窗一致的按钮：AppBlueSolidButton（蓝色实心 32x100），底部靠右
            var btn = new Button
            {
                Content = "知道了",
                Height = 32,
                Width = 100,
                Margin = new Thickness(0, 22, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            // UiKit.xaml 已在 App.xaml 全局合并，独立 Window 也能直接拿到组件样式，
            // 不必再从主窗口借资源（缺资源时退回默认样式，不影响功能）。
            try
            {
                if (Application.Current?.TryFindResource("AppBlueSolidButton") is Style s) btn.Style = s;
                else Log.Warn("顶层提示卡片：未找到 AppBlueSolidButton 样式，使用默认按钮样式");
            }
            catch { Log.Warn("顶层提示卡片：读取 AppBlueSolidButton 样式失败，使用默认按钮样式"); }
            btn.Click += (s, e) => CloseTopNotice();
            stack.Children.Add(btn);

            var card = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                MinWidth = 320, // 与主软件结果弹窗同宽，靠右对齐才有稳定参照
                Padding = new Thickness(24, 20, 24, 20),
                Child = stack,
                Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 0, Opacity = 0.35, Color = Colors.Black },
            };

            var win = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Focusable = true,
                Content = new Border { Child = card, Margin = new Thickness(32) }, // 留出阴影空间
            };
            win.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { CloseTopNotice(); e.Handled = true; }
            };
            win.Closed += (s, e) => { if (ReferenceEquals(_noticeWin, win)) _noticeWin = null; };

            _noticeWin = win;
            win.Show();
            win.Activate();
            btn.Focus();
        }

        void CloseTopNotice()
        {
            var w = _noticeWin;
            _noticeWin = null;
            if (w != null) { try { w.Close(); } catch { } }
        }

        // ============ ② 托盘气泡（纯 Win32 Shell_NotifyIcon） ============

        const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10;
        // NIIF_USER：气泡图标改用 hBalloonIcon 自定义；NIIF_LARGE_ICON：用大图标（>= SM_CXICON）
        const uint NIIF_NONE = 0x0, NIIF_INFO = 0x1, NIIF_WARNING = 0x2, NIIF_ERROR = 0x3;
        const uint NIIF_USER = 0x4, NIIF_LARGE_ICON = 0x20;
        const uint BalloonFlags = NIIF_USER | NIIF_LARGE_ICON;
        const uint NIM_ADD = 0x0, NIM_MODIFY = 0x1, NIM_DELETE = 0x2;
        const int WM_TRAYICON = 0x0400 + 1; // WM_APP + 1
        const int WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203;
        const uint TRAY_UID = 0x1001;
        static readonly IntPtr IDI_APPLICATION = new IntPtr(32512);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct NOTIFYICONDATA
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public uint uTimeout;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;       // Vista+ 结构必须补齐，否则 cbSize 偏小、hBalloonIcon 不生效
            public IntPtr hBalloonIcon; // NIIF_USER 时使用的自定义气泡图标
        }

        const uint IMAGE_ICON = 1;
        const uint LR_LOADFROMFILE = 0x10;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadImage(IntPtr hInst, string lpszName, uint uType,
                                       int cxDesired, int cyDesired, uint fuLoad);
        [DllImport("user32.dll")]
        static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr hIcon);

        NOTIFYICONDATA _nid;
        HwndSource _traySrc;
        IntPtr _trayIconHandle;
        bool _ownsTrayIcon;   // LoadImage 加载的自定义图标需要销毁；系统共享 stock 图标不能销毁

        /// <summary>
        /// 加载随程序发布的自定义通知图标 notify.ico（圆角三角警示徽章）。
        /// 刻意不使用 exe 内嵌的软件 logo，也不再使用系统的黄色警告三角。
        /// 取 48×48 以同时满足托盘缩放与 NIIF_LARGE_ICON 对大图标的要求。
        /// </summary>
        static IntPtr LoadNotifyIcon(out bool owned)
        {
            owned = false;
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "notify.ico");
                if (File.Exists(path))
                {
                    IntPtr h = LoadImage(IntPtr.Zero, path, IMAGE_ICON, 48, 48, LR_LOADFROMFILE);
                    if (h != IntPtr.Zero) { owned = true; return h; }
                    Log.Warn($"自定义通知图标加载失败 · {path}");
                }
                else Log.Warn($"缺少自定义通知图标 · {path}");
            }
            catch (Exception ex) { Log.Warn($"自定义通知图标加载异常 · {ex.Message}"); }

            // 文件缺失等极端情况才回退系统默认图标（共享图标，不需要 DestroyIcon）
            return LoadIcon(IntPtr.Zero, IDI_APPLICATION);
        }

        /// <summary>惰性创建托盘图标（消息窗口接收回调）。已创建则直接返回。</summary>
        void EnsureTray()
        {
            if (_traySrc != null) return;

            // HwndSourceParameters 没有 UseMessageWindow 属性；用 HWND_MESSAGE((HWND)-3) 作为
            // 父窗口即可创建「消息窗口」：不出现在任务栏/窗口枚举中，只负责接收托盘回调消息。
            var parameters = new HwndSourceParameters("ExileKitTray")
            {
                ParentWindow = new IntPtr(-3), // HWND_MESSAGE
            };
            var src = new HwndSource(parameters);
            _traySrc = src;
            src.AddHook(TrayWndProc);

            // 不设显式 AppUserModelID：该 API 必须在进程创建任何窗口之前调用才有意义，这里早已晚于主窗口。
            // 通知顶部的应用名由 exe 文件名（默认 AUMID）决定，因此 csproj 的 AssemblyName 已改为 ExileKit。

            // 自定义警示徽章，不用软件 logo，也不用系统黄色三角。
            // owned=true 表示 LoadImage 新建的图标（需销毁）；回退的系统共享图标严禁销毁。
            _trayIconHandle = LoadNotifyIcon(out _ownsTrayIcon);

            _nid = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = src.Handle,
                uID = TRAY_UID,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                uCallbackMessage = WM_TRAYICON,
                hIcon = _trayIconHandle,
                szTip = "ExileKit",
            };
            Shell_NotifyIcon(NIM_ADD, ref _nid);
        }

        /// <summary>弹一条托盘气泡 / Toast。失败不抛（可能受系统免打扰抑制）。</summary>
        void ShowBalloon(string title, string text)
        {
            EnsureTray();
            if (_traySrc == null) return;

            _nid.uFlags = NIF_INFO;
            _nid.szInfo = text ?? "";
            _nid.szInfoTitle = title ?? "";
            _nid.uTimeout = 5000; // 老式气球时长；Win10/11 转成 toast 后由系统控制
            // 自定义气泡图标（Assets/notify.ico）：既不是系统黄色三角，也不是软件 logo
            _nid.dwInfoFlags = BalloonFlags;
            _nid.hBalloonIcon = _trayIconHandle;
            if (!Shell_NotifyIcon(NIM_MODIFY, ref _nid))
            {
                // 老系统/策略不支持自定义气泡图标：退回无图标，绝不回退成警告三角
                _nid.dwInfoFlags = NIIF_NONE;
                _nid.hBalloonIcon = IntPtr.Zero;
                if (!Shell_NotifyIcon(NIM_MODIFY, ref _nid))
                    Log.Warn("托盘气泡显示失败（可能被系统免打扰抑制）");
            }
        }

        void RemoveTray()
        {
            if (_traySrc == null) return;
            try { Shell_NotifyIcon(NIM_DELETE, ref _nid); } catch { }
            if (_trayIconHandle != IntPtr.Zero)
            {
                if (_ownsTrayIcon) { try { DestroyIcon(_trayIconHandle); } catch { } }
                _trayIconHandle = IntPtr.Zero;
                _ownsTrayIcon = false;
            }
            try { _traySrc.RemoveHook(TrayWndProc); _traySrc.Dispose(); } catch { }
            _traySrc = null;
        }

        /// <summary>托盘回调：左键单击 / 双击 → 把主窗口从最小化唤回并置前。</summary>
        IntPtr TrayWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_TRAYICON)
            {
                int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
                if (mouseMsg == WM_LBUTTONUP || mouseMsg == WM_LBUTTONDBLCLK)
                {
                    TrayShowMainWindow();
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        void TrayShowMainWindow()
        {
            try
            {
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                Topmost = false;
            }
            catch { }
        }
    }
}
