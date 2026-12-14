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
        // 弹窗视图模型：视图（Views/*）只负责呈现，宿主在构造函数里创建并塞进 DataContext
        ResultVm _resultVm;         // 结果 / 二次确认弹窗

        WriteBusyVm _writeBusyVm;   // 写入进度遮罩

        // 底部通知条（Controls/NoticeBar）的写入统一走 MainWindow.Notices.cs 的 SetStatus 重载，
        // 可见性由组件自己按「有消息 / 有 chip」判断，这里不再直接碰控件。

        // ---------- 操作结果弹窗（成功 / 失败 / 二次确认） ----------
        // 卡片本体、图标画刷与「确认 / 取消」命令都在 Views/ResultDialog + ViewModels/ResultVm 里；
        // 宿主只管遮罩的显示与收起，以及把业务回调交给 ResultVm。

        /// <summary>显示结果弹窗（成功 / 失败）。不再写底部状态栏。</summary>
        void ShowResult(bool ok, string message)
        {
            _resultVm.ShowResult(ok, message);
            ResultOverlay.Visibility = Visibility.Visible;
        }

        /// <summary>显示二次确认弹窗：点「确认」执行 onConfirm，取消 / Esc 不执行。</summary>
        void ShowConfirm(string message, Action onConfirm)
        {
            _resultVm.ShowConfirm(message, onConfirm);
            ResultOverlay.Visibility = Visibility.Visible;
        }

        /// <summary>显示选择弹窗：主按钮执行 onPrimary（推荐项），次按钮执行 onSecondary，取消 / Esc 都不执行。</summary>
        void ShowChoice(string title, string message,
                        string primaryText, Action onPrimary,
                        string secondaryText, Action onSecondary)
        {
            _resultVm.ShowChoice(title, message, primaryText, onPrimary, secondaryText, onSecondary);
            ResultOverlay.Visibility = Visibility.Visible;
        }

        /// <summary>收起结果弹窗（ResultVm 的确认 / 取消最终都回到这里）。</summary>
        void CloseResult() => ResultOverlay.Visibility = Visibility.Collapsed;

        // 加载态统一呈现：进度条 + 「加载中...」。busy 时禁用顶部价格输入与应用按钮。
        void SetBusy(bool busy, string msg = null)
        {
            BusyBar.IsIndeterminate = busy;
            BusyPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            // 加载态显示在数据区中央（与空态同一位置），此时隐藏空态文案，结束后按记录恢复
            BeastConfigView.SetEmptyHintSuppressed(busy);
            NoticeBar.IsSuppressed = busy;   // 加载遮罩期间整条收起，避免计时器在遮罩后面空转
            // 未加载 / 加载中：应用按钮、行情刷新按钮均禁用
            ToolbarEnabled = !busy && _session != null;
            RefreshPendingUi();
            if (busy) BusyText.Text = string.IsNullOrEmpty(msg) ? "加载中..." : msg;
            MiLoad.IsEnabled = !busy;
            MiRestore.IsEnabled = !busy;
        }

        // ---------- 写入反馈遮罩（方案 B：全窗遮罩 + 进度 + 日志）----------
        // 进度 / 文案 / 日志由 ViewModels/WriteBusyVm 持有，Views/WriteBusyView 只负责呈现；
        // 后台线程只经 Dispatcher 触碰视图模型，保证进度实时刷新且不跨线程。
        void ShowWriteBusy(string msg = "准备中…")
        {
            _writeBusyVm.Reset(msg);
            WriteBusyOverlay.Visibility = Visibility.Visible;
        }

        void HideWriteBusy() => WriteBusyOverlay.Visibility = Visibility.Collapsed;

        /// <summary>补丁构建回调（可能在后台线程）：百分比 0-100 + 当前文件说明。</summary>
        void PerfProgress(int pct, string msg)
        {
            void Apply() => _writeBusyVm.Report(pct, msg);
            if (Dispatcher.CheckAccess()) Apply();
            else Dispatcher.BeginInvoke(new Action(Apply));
        }
    }
}
