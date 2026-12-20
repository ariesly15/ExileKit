using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using ExileKit.Core;
using ExileKit.ViewModels;
using static ExileKit.Utils.HotkeyUtil;
using static ExileKit.Utils.TextFormat;

namespace ExileKit
{
    public partial class MainWindow
    {
        // ---------- 释放魔物（模拟鼠标：悬停魔物 → 点 X → 点弹窗「确定」，循环） ----------
        bool _releaseRunning;

        IntPtr _releaseHwnd;

        CancellationTokenSource _releaseCts;

        // 三个标定点（相对游戏客户区的百分比）：① 魔物卡片 ② X 按钮 ③ 弹窗「确定」
        double _cfgReleaseHoverX = 8.9, _cfgReleaseHoverY = 28.5;

        double _cfgReleaseRemoveX = 4.7, _cfgReleaseRemoveY = 22.2;

        double _cfgReleaseOkX = 40.1, _cfgReleaseOkY = 53.5;

        int _cfgReleaseInterval = 800;  // 每轮之间的等待（毫秒，设置弹窗可改）

        int _cfgReleaseCount = 5;       // 执行次数（0 = 不限制，一直执行）

        string _cfgStartHotkey = "Ctrl+Insert";  // 开启快捷键（设置弹窗可改）

        string _cfgStopHotkey = "Ctrl+Delete";   // 停止快捷键（设置弹窗可改）

        int _startMod, _startVk, _stopMod, _stopVk; // 快捷键解析缓存（mod: 1=Ctrl 2=Alt 4=Shift）

        bool _startHotDown, _stopHotDown;           // 轮询边沿检测

        bool _settingsOpen;                         // 设置弹窗打开时暂停热键轮询

        // 释放设置弹窗的视图模型（表单 + 校验都在 Views/ReleaseSettingsView + ViewModels/ReleaseSettingsVm）
        ReleaseSettingsVm _releaseVm;

        // 坐标预览：透明覆盖层 + 可拖动/方向键微调的三个圆点
        sealed class PreviewMarker
        {
            public System.Windows.Shapes.Ellipse Dot;
            public TextBlock Tag;
            public double X, Y; // 圆心（Canvas 坐标，DIP）
        }

        Window _previewWin;

        Canvas _previewCanvas;

        GameInput.Rect _previewRect;                // 游戏客户区（屏幕物理像素）

        readonly List<PreviewMarker> _previewMarks = [];

        int _previewSel = -1;                       // 当前选中的圆点

        Point _dragFrom, _dragOrigin;               // 拖动起点 / 圆点原始位置

        DispatcherTimer _hotkeyPoll;    // 轮询快捷键（比 RegisterHotKey 更可靠）

        // 三步之间的等待（毫秒，设置弹窗可改）
        int _cfgHoverWait = 300;    // ① 悬停魔物后等 X 按钮出现

        int _cfgMoveWait = 120;     // 鼠标移到按钮后、点击前的缓冲

        int _cfgDialogWait = 500;   // ② 点 X 后等「确定」弹窗


        // ---------- 释放魔物（按百分比坐标循环执行，支持快捷键 / 次数 / 间隔设置） ----------

        /// <summary>启动全局按键轮询（RegisterHotKey 可能被其他实例占用，轮询更可靠）。</summary>
        void StartHotkeyPoll()
        {
            _hotkeyPoll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            _hotkeyPoll.Tick += (s, e) => PollHotkeys();
            _hotkeyPoll.Start();
        }

        void PollHotkeys()
        {
            // 坐标预览 / 坐标调试取点时暂停全局热键：取点本身用 Ctrl+Insert，
            // 若不停用会同时触发释放魔物（ThreadTool 原主程序已有同样的 previewing 判断）。
            bool previewing = _previewWin != null || ExileKit.Views.CoordinateDebugger.CoordinateDebugWindow.IsPicking;
            if (_settingsOpen || previewing) // 设置弹窗内按键用于录入快捷键，不触发释放
            {
                _startHotDown = _stopHotDown = false;
                return;
            }
            bool startNow = HotkeyDown(_startMod, _startVk);
            bool stopNow = HotkeyDown(_stopMod, _stopVk);
            if (startNow && !_startHotDown)
            {
                if (_releaseRunning) Log.Info("快捷键已按下，但当前正在释放，忽略");
                else if (HotkeyGameForeground()) StartRelease();
            }
            if (stopNow && !_stopHotDown && _releaseRunning) StopRelease("已停止释放");
            _startHotDown = startNow;
            _stopHotDown = stopNow;
        }

        /// <summary>快捷键触发释放前的「游戏前台」校验：游戏不在前台时提示（顶层卡片 + 托盘气泡）并取消，避免模拟点击落到别的窗口。</summary>
        bool HotkeyGameForeground()
        {
            var game = GameInput.FindGameWindow();
            if (game == IntPtr.Zero) return true; // 未找到游戏窗口：交给 StartRelease 统一提示
            var fg = GameInput.ForegroundWindow();
            if (fg == game) return true;           // 游戏已在前台：正常启动
            Log.Warn($"快捷键触发但游戏未在前台 · 前台 0x{fg.ToInt64():X}「{GameInput.WindowTitle(fg)}」");
            NotifyUser("游戏未在前台",
                "当前《流放之路》不在前台，已取消释放。\n请切回游戏窗口后再按开启快捷键。");
            return false;
        }

        /// <summary>按配置文本刷新快捷键缓存；非法值回退到默认 Ctrl+Insert / Ctrl+Delete，并回写规范文本。</summary>
        void RefreshHotkeys()
        {
            if (!TryParseHotkey(_cfgStartHotkey, out _startMod, out _startVk))
            {
                _startMod = 1;
                _startVk = KeyInterop.VirtualKeyFromKey(Key.Insert);
            }
            if (!TryParseHotkey(_cfgStopHotkey, out _stopMod, out _stopVk))
            {
                _stopMod = 1;
                _stopVk = KeyInterop.VirtualKeyFromKey(Key.Delete);
            }
            _cfgStartHotkey = HotkeyText(_startMod, _startVk);
            _cfgStopHotkey = HotkeyText(_stopMod, _stopVk);
        }

        /// <summary>开始释放：找游戏窗口 → 最小化工具 → 循环三步点击（次数由设置决定，0 = 一直执行）。</summary>
        async void StartRelease()
        {
            if (_releaseRunning) return;
            CloseCoordinatePreview(); // 预览覆盖层会挡住点击，开始前先关掉
            var hwnd = GameInput.FindGameWindow();
            if (hwnd == IntPtr.Zero)
            {
                // 后台/最小化时主窗口内的 ResultOverlay 看不见 → 走顶层卡片 + 托盘气泡
                NotifyUser("未找到游戏窗口", "没有找到《流放之路》的游戏窗口，已取消释放。\n请先启动游戏，再按开启快捷键。");
                return;
            }
            _releaseHwnd = hwnd;
            // 游戏由 WeGame 以管理员权限启动时，普通权限进程的模拟点击会被 UIPI 丢弃，
            // 且 GetAsyncKeyState 在前台为高权限窗口时返回 0（快捷键也会失效）。
            if (GameInput.IsWindowElevated(hwnd) && !GameInput.IsSelfElevated())
            {
                Log.Warn("权限不足：游戏以管理员运行，本工具是普通权限");
                NotifyUser("权限不足", "游戏以管理员权限运行，本工具需要同等权限才能模拟点击和识别快捷键。\n请关闭本工具后右键「以管理员身份运行」，或重新以管理员身份启动。");
                return;
            }
            _releaseRunning = true;
            GameInput.Activate(hwnd); // 先让游戏到前台，否则点击可能落在其他窗口上
            var cr = GameInput.GetClientScreenRect(hwnd);
            Log.Info($"开始释放 · 窗口 0x{hwnd.ToInt64():X}「{GameInput.WindowTitle(hwnd)}」 · " +
                     $"客户区 {cr.Left},{cr.Top} {cr.Width}x{cr.Height} · " +
                     $"卡片 {_cfgReleaseHoverX:0.#}% , {_cfgReleaseHoverY:0.#}% · " +
                     $"X {_cfgReleaseRemoveX:0.#}% , {_cfgReleaseRemoveY:0.#}% · " +
                     $"确定 {_cfgReleaseOkX:0.#}% , {_cfgReleaseOkY:0.#}% · " +
                     $"步骤等待 悬停{_cfgHoverWait}/缓冲{_cfgMoveWait}/弹窗{_cfgDialogWait}ms · " +
                     $"间隔 {_cfgReleaseInterval}ms · " +
                     $"次数 {(_cfgReleaseCount == 0 ? "不限" : _cfgReleaseCount.ToString())}");
            // 工具窗口默认居中，可能正好盖住游戏内的点击位置，最小化后再操作
            WindowState = WindowState.Minimized;
            var cts = new CancellationTokenSource();
            _releaseCts = cts;
            try
            {
                await Task.Delay(250, cts.Token); // 等最小化动画结束，再确保游戏在前台
                if (!_releaseRunning) return;
                GameInput.Activate(_releaseHwnd);
                await RunReleaseLoop(cts.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Error("释放循环异常", ex);
                StopRelease("释放出错：" + ex.Message, NoticeLevel.Error);
            }
            finally
            {
                // 循环已退出（含被取消），此刻释放 CTS 才安全
                if (ReferenceEquals(_releaseCts, cts)) _releaseCts = null;
                cts.Dispose();
            }
        }

        /// <summary>循环：① 悬停第一只魔物等 X 出现 ② 点 X ③ 点弹窗「确定」④ 等间隔；次数用尽自动停止。</summary>
        async Task RunReleaseLoop(CancellationToken token)
        {
            int loops = 0;
            while (_releaseRunning)
            {
                if (!GameInput.IsValidWindow(_releaseHwnd))
                {
                    _releaseHwnd = GameInput.FindGameWindow();
                    if (_releaseHwnd == IntPtr.Zero)
                    {
                        StopRelease("游戏窗口已关闭，停止释放", NoticeLevel.Warning);
                        return;
                    }
                }
                var r = GameInput.GetClientScreenRect(_releaseHwnd);
                if (r.Width <= 0 || r.Height <= 0)
                {
                    if (!await ReleaseDelay(300, token)) return;
                    continue;
                }
                loops++;

                // 确保游戏在前台：工具最小化后若焦点被别的窗口抢走，模拟点击会落空
                if (GameInput.ForegroundWindow() != _releaseHwnd)
                {
                    GameInput.Activate(_releaseHwnd);
                    if (loops == 1 && GameInput.ForegroundWindow() != _releaseHwnd)
                        Log.Warn($"激活游戏窗口失败 · 前台 0x{GameInput.ForegroundWindow().ToInt64():X}「{GameInput.WindowTitle(GameInput.ForegroundWindow())}」");
                }

                // 第一步：鼠标移动到第一只魔物上，X 按钮才会出现
                int ax = RelX(r, _cfgReleaseHoverX), ay = RelY(r, _cfgReleaseHoverY);
                GameInput.MoveTo(ax, ay);
                if (loops == 1)
                {
                    var cur = GameInput.CursorPosition();
                    Log.Info($"首轮坐标 · 客户区 {r.Left},{r.Top} {r.Width}x{r.Height} · 卡片目标 {ax},{ay} · 实际光标 {cur.X},{cur.Y}");
                }
                if (!await ReleaseDelay(_cfgHoverWait, token)) return;

                // 第二步：移动到 X 上并左键点击
                int bx = RelX(r, _cfgReleaseRemoveX), by = RelY(r, _cfgReleaseRemoveY);
                GameInput.MoveTo(bx, by);
                if (!await ReleaseDelay(_cfgMoveWait, token)) return;
                GameInput.LeftClickHere();
                if (!await ReleaseDelay(_cfgDialogWait, token)) return;

                // 第三步：移动到弹窗「确定」并点击
                int cx = RelX(r, _cfgReleaseOkX), cy = RelY(r, _cfgReleaseOkY);
                GameInput.MoveTo(cx, cy);
                if (!await ReleaseDelay(_cfgMoveWait, token)) return;
                GameInput.LeftClickHere();
                if (!await ReleaseDelay(_cfgReleaseInterval, token)) return; // 等释放动画和列表刷新

                if (_cfgReleaseCount > 0 && loops >= _cfgReleaseCount)
                {
                    StopRelease($"已完成 {_cfgReleaseCount} 次释放，自动停止", NoticeLevel.Success);
                    return;
                }
            }
        }

        /// <summary>释放循环内的可取消等待；返回 false 表示已停止。</summary>
        async Task<bool> ReleaseDelay(int ms, CancellationToken token)
        {
            try { await Task.Delay(Math.Max(1, ms), token); }
            catch (OperationCanceledException) { return false; }
            return _releaseRunning;
        }

        void StopRelease(string message, NoticeLevel level = NoticeLevel.Info)
        {
            if (!_releaseRunning) return;
            _releaseRunning = false;
            _releaseCts?.Cancel();
            _releaseCts = null;
            _releaseHwnd = IntPtr.Zero;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            if (!string.IsNullOrEmpty(message))
            {
                SetStatus(level, message);
                Log.Info(message);
            }
        }


        // ---------- 释放设置弹窗（魔物配置弹窗里的齿轮按钮打开） ----------
        // 弹窗本身是 Views/ReleaseSettingsView：12 个输入框的文本与校验都在 ReleaseSettingsVm，
        // 这里只提供它需要的三件宿主能力——写回配置、关闭弹窗、坐标预览（后者要 Win32 + 全屏窗口）。

        void OpenReleaseSettings()
        {
            if (_releaseRunning) StopRelease("已停止释放");
            // 入口在魔物配置弹窗里：表格上的名称筛选下拉 / 用途浮层是独立 Popup，会盖在释放设置之上
            BeastConfigView.ClosePopups();
            _releaseVm.Load(CurrentReleaseSettings());
            _startHotDown = _stopHotDown = false;
            _settingsOpen = true;
            ReleaseOverlay.Visibility = Visibility.Visible;
            ReleaseOverlay.Focus();
        }

        /// <summary>当前生效的释放配置 → 视图模型回填用的快照。</summary>
        ReleaseSettingsValues CurrentReleaseSettings() => new()
        {
            StartMod = _startMod,
            StartVk = _startVk,
            StopMod = _stopMod,
            StopVk = _stopVk,
            StartHotkey = _cfgStartHotkey,
            StopHotkey = _cfgStopHotkey,
            Count = _cfgReleaseCount,
            Interval = _cfgReleaseInterval,
            HoverWait = _cfgHoverWait,
            MoveWait = _cfgMoveWait,
            DialogWait = _cfgDialogWait,
            HoverX = _cfgReleaseHoverX,
            HoverY = _cfgReleaseHoverY,
            RemoveX = _cfgReleaseRemoveX,
            RemoveY = _cfgReleaseRemoveY,
            OkX = _cfgReleaseOkX,
            OkY = _cfgReleaseOkY,
        };

        void CloseReleaseSettings()
        {
            CloseCoordinatePreview(); // 关闭预览（不回填）
            ReleaseOverlay.Visibility = Visibility.Collapsed;
            _settingsOpen = false;
            _startHotDown = _stopHotDown = false;
        }

        /// <summary>视图模型校验通过后回调：写回配置 → 落盘 → 关闭弹窗。</summary>
        void ApplyReleaseSettings(ReleaseSettingsValues v)
        {
            _startMod = v.StartMod; _startVk = v.StartVk;
            _stopMod = v.StopMod; _stopVk = v.StopVk;
            _cfgStartHotkey = v.StartHotkey;
            _cfgStopHotkey = v.StopHotkey;
            _cfgReleaseCount = v.Count;
            _cfgReleaseInterval = v.Interval;
            _cfgHoverWait = v.HoverWait;
            _cfgMoveWait = v.MoveWait;
            _cfgDialogWait = v.DialogWait;
            _cfgReleaseHoverX = v.HoverX; _cfgReleaseHoverY = v.HoverY;
            _cfgReleaseRemoveX = v.RemoveX; _cfgReleaseRemoveY = v.RemoveY;
            _cfgReleaseOkX = v.OkX; _cfgReleaseOkY = v.OkY;
            SaveConfig();
            CloseReleaseSettings();
            SetStatus(NoticeLevel.Success, $"释放设置已保存 · 开启 {_cfgStartHotkey} · 停止 {_cfgStopHotkey} · " +
                      $"次数 {(_cfgReleaseCount == 0 ? "不限" : _cfgReleaseCount.ToString())} · 间隔 {_cfgReleaseInterval}ms");
            Log.Info($"释放设置已保存 · 开启 {_cfgStartHotkey} · 停止 {_cfgStopHotkey} · " +
                     $"次数 {_cfgReleaseCount} · 间隔 {_cfgReleaseInterval}ms · " +
                     $"步骤等待 悬停{_cfgHoverWait}/缓冲{_cfgMoveWait}/弹窗{_cfgDialogWait}ms · " +
                     $"卡片 {_cfgReleaseHoverX:0.#},{_cfgReleaseHoverY:0.#} · " +
                     $"X {_cfgReleaseRemoveX:0.#},{_cfgReleaseRemoveY:0.#} · " +
                     $"确定 {_cfgReleaseOkX:0.#},{_cfgReleaseOkY:0.#}");
        }


        // ---------- 坐标预览（可拖动 / 方向键微调，点「确定」回填） ----------

        const int WM_NCHITTEST = 0x0084;

        /// <summary>「预览」/「确定」：开启或结束坐标预览模式（视图模型 PreviewCommand 回调）。</summary>
        void ToggleCoordinatePreview()
        {
            if (_previewWin != null)
            {
                EndCoordinatePreview(true);
                return;
            }
            if (!_releaseVm.TryReadPoints(out var p)) return; // 坐标非法：提示已由视图模型写好
            var hwnd = GameInput.FindGameWindow();
            if (hwnd == IntPtr.Zero)
            {
                _releaseVm.Hint = "未找到游戏窗口，请先启动流放之路。";
                return;
            }
            var r = GameInput.GetClientScreenRect(hwnd);
            if (r.Width <= 0 || r.Height <= 0)
            {
                _releaseVm.Hint = "游戏窗口当前不可见，无法预览";
                return;
            }
            _releaseVm.Hint = "";
            StartCoordinatePreview(r, new[]
            {
                (p[0], p[1], "① 魔物卡片"),
                (p[2], p[3], "② X 按钮"),
                (p[4], p[5], "③ 确定按钮"),
            });
        }

        /// <summary>开启预览：全屏透明层只画三个圆点，其余区域鼠标穿透（对话框仍可点）。</summary>
        void StartCoordinatePreview(GameInput.Rect gameRect, (double X, double Y, string Label)[] points)
        {
            CloseCoordinatePreview();
            _previewRect = gameRect;
            var canvas = new Canvas { Background = Brushes.Transparent, Focusable = true };
            _previewCanvas = canvas;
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
            };
            win.Content = canvas;
            win.SourceInitialized += (s, e) =>
            {
                var src = HwndSource.FromHwnd(new WindowInteropHelper(win).Handle);
                src?.AddHook(PreviewHitTest);
            };
            win.Loaded += (s, e) =>
            {
                canvas.Focus();
                foreach (var p in points)
                {
                    int sx = gameRect.Left + (int)Math.Round(gameRect.Width * p.X / 100.0);
                    int sy = gameRect.Top + (int)Math.Round(gameRect.Height * p.Y / 100.0);
                    var at = canvas.PointFromScreen(new Point(sx, sy));

                    var dot = new System.Windows.Shapes.Ellipse
                    {
                        Width = 26,
                        Height = 26,
                        Stroke = new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28)),
                        StrokeThickness = 2,
                        Fill = new SolidColorBrush(Color.FromArgb(0x55, 0xC6, 0x28, 0x28)),
                        Cursor = Cursors.SizeAll,
                    };
                    Canvas.SetLeft(dot, at.X - 13);
                    Canvas.SetTop(dot, at.Y - 13);
                    canvas.Children.Add(dot);

                    var tag = new TextBlock
                    {
                        Text = p.Label,
                        FontSize = 12,
                        Foreground = Brushes.White,
                        Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x1F, 0x29, 0x37)),
                        Padding = new Thickness(6, 2, 6, 2),
                        IsHitTestVisible = false,
                    };
                    Canvas.SetLeft(tag, at.X + 16);
                    Canvas.SetTop(tag, at.Y - 12);
                    canvas.Children.Add(tag);

                    _previewMarks.Add(new PreviewMarker { Dot = dot, Tag = tag, X = at.X, Y = at.Y });
                }
            };
            // 拖动
            canvas.MouseLeftButtonDown += (s, e) =>
            {
                int idx = HitPreviewMarker(e.GetPosition(canvas));
                if (idx < 0) return;
                _previewSel = idx;
                _dragFrom = e.GetPosition(canvas);
                _dragOrigin = new Point(_previewMarks[idx].X, _previewMarks[idx].Y);
                canvas.CaptureMouse();
                canvas.Focus();
                RefreshPreviewStyles();
            };
            canvas.MouseMove += (s, e) =>
            {
                if (_previewSel < 0 || !canvas.IsMouseCaptured) return;
                var p = e.GetPosition(canvas);
                MovePreviewMarker(_previewSel,
                    _dragOrigin.X + (p.X - _dragFrom.X),
                    _dragOrigin.Y + (p.Y - _dragFrom.Y));
            };
            canvas.MouseLeftButtonUp += (s, e) =>
            {
                if (canvas.IsMouseCaptured) canvas.ReleaseMouseCapture();
            };
            // 方向键微调（Shift = 10 px）
            win.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    EndCoordinatePreview(false);
                    return;
                }
                if (_previewSel < 0) return;
                double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
                double dx = 0, dy = 0;
                switch (e.Key)
                {
                    case Key.Left: dx = -step; break;
                    case Key.Right: dx = step; break;
                    case Key.Up: dy = -step; break;
                    case Key.Down: dy = step; break;
                    default: return;
                }
                e.Handled = true;
                var m = _previewMarks[_previewSel];
                MovePreviewMarker(_previewSel, m.X + dx, m.Y + dy);
            };
            _previewWin = win;
            win.Show();
            win.Activate();
            _releaseVm.Previewing = true;
        }

        /// <summary>覆盖层命中测试：只有圆点附近接受鼠标，其他区域穿透给下层对话框 / 游戏。</summary>
        IntPtr PreviewHitTest(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_NCHITTEST) return IntPtr.Zero;
            handled = true;
            var v = lParam.ToInt64();
            int sx = unchecked((short)(v & 0xFFFF));
            int sy = unchecked((short)((v >> 16) & 0xFFFF));
            if (_previewWin == null || _previewCanvas == null) return (IntPtr)(-1); // HTTRANSPARENT
            double scale = VisualTreeHelper.GetDpi(_previewWin).DpiScaleX;
            double radius = 24 * scale;
            foreach (var m in _previewMarks)
            {
                var p = _previewCanvas.PointToScreen(new Point(m.X, m.Y));
                if (Math.Abs(p.X - sx) <= radius && Math.Abs(p.Y - sy) <= radius)
                    return (IntPtr)1; // HTCLIENT
            }
            return (IntPtr)(-1);
        }

        int HitPreviewMarker(Point p)
        {
            int best = -1;
            double bestD = 28;
            for (int i = 0; i < _previewMarks.Count; i++)
            {
                var m = _previewMarks[i];
                double d = Math.Max(Math.Abs(p.X - m.X), Math.Abs(p.Y - m.Y));
                if (d <= bestD) { bestD = d; best = i; }
            }
            return best;
        }

        void MovePreviewMarker(int index, double x, double y)
        {
            var m = _previewMarks[index];
            m.X = x;
            m.Y = y;
            Canvas.SetLeft(m.Dot, x - 13);
            Canvas.SetTop(m.Dot, y - 13);
            Canvas.SetLeft(m.Tag, x + 16);
            Canvas.SetTop(m.Tag, y - 12);
        }

        void RefreshPreviewStyles()
        {
            for (int i = 0; i < _previewMarks.Count; i++)
            {
                var m = _previewMarks[i];
                bool sel = i == _previewSel;
                m.Dot.StrokeThickness = sel ? 3 : 2;
                m.Dot.Fill = new SolidColorBrush(sel
                    ? Color.FromArgb(0x99, 0xC6, 0x28, 0x28)
                    : Color.FromArgb(0x55, 0xC6, 0x28, 0x28));
            }
        }

        /// <summary>结束预览；apply = true 时把三个圆点的当前位置换算成百分比回填到输入框。</summary>
        void EndCoordinatePreview(bool apply)
        {
            if (_previewWin == null) return;
            if (apply && _previewCanvas != null && _previewRect.Width > 0 && _previewRect.Height > 0)
            {
                var vals = new double[6];
                for (int i = 0; i < _previewMarks.Count && i < 3; i++)
                {
                    var sp = _previewCanvas.PointToScreen(new Point(_previewMarks[i].X, _previewMarks[i].Y));
                    vals[i * 2] = Math.Max(0, Math.Min(100, Math.Round((sp.X - _previewRect.Left) * 100.0 / _previewRect.Width, 1)));
                    vals[i * 2 + 1] = Math.Max(0, Math.Min(100, Math.Round((sp.Y - _previewRect.Top) * 100.0 / _previewRect.Height, 1)));
                }
                _releaseVm.WritePoints(vals); // 回填到视图模型，绑定自动刷新输入框
            }
            CloseCoordinatePreview();
            Activate();
        }

        void CloseCoordinatePreview()
        {
            var win = _previewWin;
            _previewWin = null;
            _previewCanvas = null;
            _previewMarks.Clear();
            _previewSel = -1;
            if (_releaseVm != null) _releaseVm.Previewing = false;
            if (win != null)
            {
                try { win.Close(); } catch { }
            }
        }
    }
}
