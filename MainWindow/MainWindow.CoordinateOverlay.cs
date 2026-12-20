using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ExileKit.Core;
using ExileKit.Views.CoordinateDebugger;

namespace ExileKit
{
    public partial class MainWindow
    {
        // ---------- 坐标调试黄框覆盖层 ----------
        // 从 ThreadTool 移植：原主程序给 CoordinateDebugWindow 接了 5 个静态回调，
        // 其中 GetActiveBoxes/DebugStateChanged 负责在游戏画面上画「黄框 + 文字」。
        // ExileKit 只移植了调试窗口本身，故这里补齐宿主侧覆盖层。

        Window _debugOverlayWin;
        Canvas _debugOverlayCanvas;
        readonly List<CoordinateDebugWindow.DebugBox> _debugBoxes = new List<CoordinateDebugWindow.DebugBox>();
        readonly List<CoordinateDebugWindow.DebugZone> _debugZones = new List<CoordinateDebugWindow.DebugZone>();
        readonly Dictionary<string, bool> _debugZoneOn = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        DispatcherTimer _debugOverlayRepaint;
        string _debugOverlaySig = "";

        /// <summary>开关组 → 区域组名（与 ThreadTool 原主程序一致）。</summary>
        static string DebugZoneName(string group) => group == "extra" ? "下方两行"
                                                   : group == "bag" ? "背包"
                                                   : group == "stash" ? "仓库"
                                                   : null;

        /// <summary>调试窗口绘制开关 → 对应网格区域显示/隐藏（currency 无网格区，仅黄框）。</summary>
        void ApplyDebugToggleToOverlay(string group, bool on)
        {
            if (DebugZoneName(group) == null) return;
            _debugZoneOn[group] = on;
            RefreshDebugOverlay();
        }

        /// <summary>调试窗口开关/点位变化 → 取当前黄框与网格区域并刷新覆盖层。</summary>
        void SyncDebugBoxes()
        {
            RefreshDebugOverlay();
        }

        void RefreshDebugOverlay()
        {
            _debugBoxes.Clear();
            try
            {
                var list = CoordinateDebugWindow.GetActiveBoxes?.Invoke();
                if (list != null) _debugBoxes.AddRange(list);
            }
            catch { }

            _debugZones.Clear();
            try
            {
                var list = CoordinateDebugWindow.GetZones?.Invoke();
                if (list != null)
                    foreach (var z in list)
                    {
                        if (_debugZoneOn.TryGetValue(z.Group, out bool on) && on)
                            _debugZones.Add(z);
                    }
            }
            catch { }

            if (_debugBoxes.Count == 0 && _debugZones.Count == 0)
            {
                CloseDebugOverlay();
                return;
            }
            if (_debugOverlayWin == null) ShowDebugOverlay();
            else RedrawDebugBoxes();
        }

        /// <summary>创建全屏透明覆盖层：只画黄框，鼠标全部穿透给游戏，Esc 关闭。</summary>
        void ShowDebugOverlay()
        {
            var hwnd = GameInput.FindGameWindow();
            if (hwnd == IntPtr.Zero) return; // 游戏未开：等下次点位变化再试
            var canvas = new Canvas { Background = Brushes.Transparent, Focusable = true };
            _debugOverlayCanvas = canvas;
            var win = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = SystemParameters.VirtualScreenLeft,
                Top = SystemParameters.VirtualScreenTop,
                Width = SystemParameters.VirtualScreenWidth,
                Height = SystemParameters.VirtualScreenHeight,
                Content = canvas,
            };
            win.SourceInitialized += (s, e) =>
            {
                HideDebugOverlayFromAltTab(win);
                HwndSource.FromHwnd(new WindowInteropHelper(win).Handle)?.AddHook(DebugOverlayHitTest);
            };
            win.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; CloseDebugOverlay(); Activate(); }
            };
            _debugOverlayWin = win;
            // 必须在 Loaded 之后重画：未连 PresentationSource 时 PointFromScreen 会抛异常，
            // 若在 Show() 之前调用会中断窗口创建（黄框数据有了但 Canvas 子元素为 0）。
            win.Loaded += (s, e) => { RedrawDebugBoxes(); canvas.Focus(); };
            win.Show();
            win.Activate();
            canvas.Focus();

            // 游戏窗口移动/缩放后按新客户区重画，保持黄框与格子对齐
            _debugOverlayRepaint = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _debugOverlayRepaint.Tick += (s, e) =>
            {
                if (_debugOverlayWin == null) { _debugOverlayRepaint.Stop(); return; }
                var h = GameInput.FindGameWindow();
                if (h == IntPtr.Zero) return;
                var r = GameInput.GetClientScreenRect(h);
                string sig = $"{r.Left},{r.Top},{r.Width},{r.Height}";
                if (sig == _debugOverlaySig) return;
                RedrawDebugBoxes();
            };
            _debugOverlayRepaint.Start();
        }

        /// <summary>1080 基准 → 屏幕物理像素（x/y 同用客户区高度比例，保证正方形格）。
        /// anchorRight=true 时按 1920 基准从客户区右边反推 x（背包贴右侧 UI，宽高比变化仍对齐）。</summary>
        static void DebugFrom1080(GameInput.Rect client, int x1080, int y1080, out int sx, out int sy,
            bool anchorRight = false)
        {
            double scale = client.Height > 0 ? client.Height / 1080.0 : 1.0;
            sx = anchorRight
                ? (int)Math.Round(client.Right - (1920 - x1080) * scale)
                : (int)Math.Round(client.Left + x1080 * scale);
            sy = (int)Math.Round(client.Top + y1080 * scale);
        }

        void RedrawDebugBoxes()
        {
            if (_debugOverlayCanvas == null) return;
            _debugOverlayCanvas.Children.Clear();
            var hwnd = GameInput.FindGameWindow();
            if (hwnd == IntPtr.Zero) return;
            var rect = GameInput.GetClientScreenRect(hwnd);
            _debugOverlaySig = $"{rect.Left},{rect.Top},{rect.Width},{rect.Height}";

            // 先画网格区域（下方两行/背包/仓库），再画黄框，避免网格盖住黄框
            foreach (var z in _debugZones)
            {
                DebugFrom1080(rect, z.AX, z.AY, out int x1, out int y1, z.AnchorRight);
                DebugFrom1080(rect, z.BX, z.BY, out int x2, out int y2, z.AnchorRight);
                var tl = _debugOverlayCanvas.PointFromScreen(new Point(x1, y1));
                var br = _debugOverlayCanvas.PointFromScreen(new Point(x2, y2));
                double w = br.X - tl.X, h = br.Y - tl.Y;
                if (w <= 0 || h <= 0) continue;

                Color col;
                try { col = (Color)ColorConverter.ConvertFromString(z.ColorHex); }
                catch { col = Color.FromRgb(0x2E, 0x7D, 0x32); }
                var line = new SolidColorBrush(col);
                var fill = new SolidColorBrush(Color.FromArgb(46, col.R, col.G, col.B));

                if (!z.ShowGrid)
                {
                    // 仓库：只画整块背景 + 外框，不画格线
                    var block = new Rectangle
                    {
                        Width = w, Height = h, Stroke = line, StrokeThickness = 2, Fill = fill,
                        IsHitTestVisible = false,
                    };
                    Canvas.SetLeft(block, tl.X);
                    Canvas.SetTop(block, tl.Y);
                    Panel.SetZIndex(block, 0);
                    _debugOverlayCanvas.Children.Add(block);
                    continue;
                }

                double cw = w / Math.Max(1, z.Cols), ch = h / Math.Max(1, z.Rows);
                for (int r = 0; r < z.Rows; r++)
                    for (int c = 0; c < z.Cols; c++)
                    {
                        var cell = new Rectangle
                        {
                            Width = cw, Height = ch, Stroke = line, StrokeThickness = 2, Fill = fill,
                            IsHitTestVisible = false,
                        };
                        Canvas.SetLeft(cell, tl.X + c * cw);
                        Canvas.SetTop(cell, tl.Y + r * ch);
                        Panel.SetZIndex(cell, 0);
                        _debugOverlayCanvas.Children.Add(cell);
                    }
            }

            foreach (var b in _debugBoxes)
            {
                // currency 是散点组，锚点为格子中心；区域角点按 1080 半格 26 还原一格
                const double cw1080 = 52, ch1080 = 52;
                double ax = b.X1080 - cw1080 / 2, ay = b.Y1080 - ch1080 / 2;
                double bx2 = b.X1080 + cw1080 / 2, by2 = b.Y1080 + ch1080 / 2;
                if (b.Anchor == "topleft")
                {
                    ax = b.X1080; ay = b.Y1080;
                    bx2 = b.X1080 + cw1080; by2 = b.Y1080 + ch1080;
                }
                else if (b.Anchor == "bottomright")
                {
                    ax = b.X1080 - cw1080; ay = b.Y1080 - ch1080;
                    bx2 = b.X1080; by2 = b.Y1080;
                }

                DebugFrom1080(rect, (int)Math.Round(ax), (int)Math.Round(ay), out int sx1, out int sy1);
                DebugFrom1080(rect, (int)Math.Round(bx2), (int)Math.Round(by2), out int sx2, out int sy2);
                var p1 = _debugOverlayCanvas.PointFromScreen(new Point(sx1, sy1));
                var p2 = _debugOverlayCanvas.PointFromScreen(new Point(sx2, sy2));
                double bw = p2.X - p1.X, bh = p2.Y - p1.Y;
                if (bw <= 0 || bh <= 0) continue;

                var stroke = new SolidColorBrush(b.Selected
                    ? Color.FromRgb(0xF0, 0xB4, 0x29)
                    : Color.FromRgb(0xFF, 0xD5, 0x4F));
                var box = new Rectangle
                {
                    Width = bw, Height = bh,
                    Stroke = stroke,
                    StrokeThickness = b.Selected ? 2.5 : 2,
                    Fill = b.Selected
                        ? new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xF3, 0xB0))
                        : Brushes.Transparent,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(box, p1.X);
                Canvas.SetTop(box, p1.Y);
                Panel.SetZIndex(box, 1);
                _debugOverlayCanvas.Children.Add(box);

                var label = new TextBlock
                {
                    Text = b.Label,
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37)),
                    Background = new SolidColorBrush(Color.FromArgb(0xF5, 0xFF, 0xD5, 0x4F)),
                    Padding = new Thickness(3, 1, 3, 1),
                    IsHitTestVisible = false,
                };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(label, p1.X + 2);
                Canvas.SetTop(label, p1.Y - label.DesiredSize.Height - 2);
                // 标签必须盖在所有黄框矩形之上：后画的框会追加到 Children 末尾，
                // 若不给 ZIndex，前面的标签会被后续框遮住（截图里「富豪」被上边框挡住）。
                Panel.SetZIndex(label, 100);
                _debugOverlayCanvas.Children.Add(label);
            }
        }

        void CloseDebugOverlay()
        {
            _debugOverlayRepaint?.Stop();
            _debugOverlayRepaint = null;
            var win = _debugOverlayWin;
            _debugOverlayWin = null;
            _debugOverlayCanvas = null;
            _debugOverlaySig = "";
            if (win != null) { try { win.Close(); } catch { } }
        }

        IntPtr DebugOverlayHitTest(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_NCHITTEST) return IntPtr.Zero;
            handled = true;
            return (IntPtr)(-1); // 纯查看：全部穿透给游戏；Esc 关闭由 PreviewKeyDown 处理
        }

        // ---- 覆盖层设为工具窗口，不出现在 alt-tab ----
        const int GWL_EXSTYLE = -20;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_NOACTIVATE = 0x08000000;
        const int WS_EX_APPWINDOW = 0x00040000;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetWindowLong32(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        static void HideDebugOverlayFromAltTab(Window win)
        {
            try
            {
                IntPtr h = new WindowInteropHelper(win).Handle;
                if (h == IntPtr.Zero) return;
                long style = IntPtr.Size == 8
                    ? GetWindowLongPtr64(h, GWL_EXSTYLE).ToInt64()
                    : GetWindowLong32(h, GWL_EXSTYLE);
                style |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                style &= ~WS_EX_APPWINDOW;
                if (IntPtr.Size == 8) SetWindowLongPtr64(h, GWL_EXSTYLE, new IntPtr(style));
                else SetWindowLong32(h, GWL_EXSTYLE, (int)style);
            }
            catch { }
        }
    }
}
