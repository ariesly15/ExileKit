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
        // ---------- 魔物显示配置弹窗 ----------
        // 勾选实时生效（BeastVm.Shown → Source.Shown），与原先独立 Tab 的行为一致；
        // 表格、名称过滤、用途弹层与显示选项下拉都在 Views/BeastConfigDialog，
        // 这里只负责打开 / 收起遮罩与底部提示，写回统一走顶部「应用」。

        private void BtnBeastConfig_Click(object sender, RoutedEventArgs e) => OpenBeastConfig();

        void OpenBeastConfig()
        {
            // 未加载时也照常打开：弹窗里会显示空态引导（点菜单「加载游戏目录」）
            BeastConfigView.ClosePopups();
            ApplyView();
            BeastConfigOverlay.Visibility = Visibility.Visible;
            // 表格从 Collapsed 变可见：DataGrid 会按 0 宽度预算列宽并缓存，需强制重算
            BeastConfigView.RecomputeColumnWidths();
        }

        /// <summary>收起弹窗并清掉所有挂在表格上的浮层，避免下次打开时残留。</summary>
        void CloseBeastConfig()
        {
            BeastConfigView.ClosePopups();
            BeastConfigOverlay.Visibility = Visibility.Collapsed;
        }
    }
}
