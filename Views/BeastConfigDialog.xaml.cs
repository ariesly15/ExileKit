using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ExileKit.Core;
using ExileKit.ViewModels;

namespace ExileKit.Views
{
    /// <summary>魔物显示配置弹窗视图。
    /// 这里只承载「表格怎么呈现、浮层什么时候开合」这类纯视图行为；
    /// 数据筛选、待应用计数、行情请求、市集跳转、写回客户端都由宿主通过事件回调处理。</summary>
    public partial class BeastConfigDialog : UserControl
    {
        public BeastConfigDialog()
        {
            InitializeComponent();

            // 圆角裁剪：让表头/行内容不盖住卡片圆角
            GridCard.SizeChanged += (s, e) =>
                GridCard.Clip = new RectangleGeometry(
                    new Rect(0, 0, GridCard.ActualWidth, GridCard.ActualHeight), 10, 10);

            // 用途弹层：悬停名称 cell 300ms 后显示，移出 cell 延迟关闭
            _popCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _popCloseTimer.Tick += OnPopCloseTick;
            _popShowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _popShowTimer.Tick += OnPopShowTick;

            HookOverlayScroll();
            BeastGrid.ContextMenuOpening += BeastGrid_ContextMenuOpening;

            // 行勾选变化（勾/取消勾/双击/表头批量）后刷新底部位置提示
            BeastVm.ShownChanged += UpdateCountHint;
            // 卸载（关窗）后计时器仍会到点回调已失效的弹层：停表并退订 Tick。
            Unloaded += (s, e) =>
            {
                BeastVm.ShownChanged -= UpdateCountHint;
                _popShowTimer.Stop();
                _popCloseTimer.Stop();
                _popShowTimer.Tick -= OnPopShowTick;
                _popCloseTimer.Tick -= OnPopCloseTick;
            };
        }

        void OnPopCloseTick(object sender, EventArgs e)
        {
            _popCloseTimer.Stop();
            UsePopup.IsOpen = false;
        }

        void OnPopShowTick(object sender, EventArgs e)
        {
            _popShowTimer.Stop();
            if (BeastVm.ShowUse && _popCell?.DataContext is BeastVm vm && !string.IsNullOrEmpty(vm.UseText))
            {
                UsePopupText.Text = vm.UseText;
                UsePopup.IsOpen = true;
            }
        }

        // ---------- 宿主回调（宿主在构造函数里订阅） ----------
        /// <summary>名称过滤词变化（输入即生效）。</summary>
        public event Action<string> FilterChanged;

        /// <summary>「显示选项」三个开关任一变化。</summary>
        public event Action DisplayOptsChanged;

        /// <summary>点表头三态复选框。</summary>
        public event Action HeaderShowClicked;

        /// <summary>点价格列头的刷新图标。</summary>
        public event Action RefreshPricesRequested;

        /// <summary>点「复制已选中魔物名称」。</summary>
        public event Action CopyNamesRequested;

        /// <summary>点筛选栏右侧的齿轮（释放设置入口）。</summary>
        public event Action ReleaseSettingsRequested;

        /// <summary>点「完成」或按 Esc。</summary>
        public event Action CloseRequested;

        /// <summary>行右键「查询价格（国服）」。</summary>
        public event Action<BeastVm> QueryCnPriceRequested;

        /// <summary>行右键「跳转市集」；参数二为 true 表示国服。</summary>
        public event Action<BeastVm, bool> OpenMarketRequested;

        // ---------- 宿主调用的呈现接口 ----------
        /// <summary>替换表格数据源（null = 清空）。</summary>
        public void SetItems(IEnumerable<BeastVm> items)
        {
            BeastGrid.ItemsSource = items;
            UpdateCountHint();
        }

        /// <summary>底部位置提示：当前列表里勾选（= 显示）的数量 / 列表条数。</summary>
        void UpdateCountHint()
        {
            if (CountHint == null) return;
            if (BeastGrid?.ItemsSource is not IEnumerable<BeastVm> rows)
            {
                CountHint.Text = "";
                return;
            }
            int total = 0, shown = 0;
            foreach (var r in rows)
            {
                total++;
                if (r.Shown) shown++;
            }
            CountHint.Text = total == 0 ? "" : $"已选 {shown} / 共 {total}";
        }

        /// <summary>空态引导文案（null = 隐藏）。</summary>
        public void SetEmptyHint(string text)
        {
            _emptyHintText = text;
            if (text != null) EmptyHint.Text = text;
            ApplyEmptyHintVisibility();
        }

        /// <summary>加载态临时压住空态文案（结束后按记录恢复）。</summary>
        public void SetEmptyHintSuppressed(bool suppressed)
        {
            _emptyHintSuppressed = suppressed;
            ApplyEmptyHintVisibility();
        }

        /// <summary>表头三态复选框：全选 / 部分选中 / 全部没选中。</summary>
        public void SetHeaderState(bool? isChecked, string toolTip)
        {
            if (HdrShowChk == null) return;
            HdrShowChk.IsChecked = isChecked;
            HdrShowChk.ToolTip = toolTip;
        }

        /// <summary>表格从 Collapsed 变可见：DataGrid 会按 0 宽度预算列宽并缓存，需强制重算。</summary>
        public void RecomputeColumnWidths()
        {
            if (BeastGrid == null || BeastGrid.Columns.Count == 0) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                foreach (var col in BeastGrid.Columns)
                {
                    var w = col.Width;
                    col.Width = DataGridLength.Auto;   // 先摘掉，触发宽度失效
                    col.Width = w;                      // 再还原，按当前实际宽度重算
                }
            }));
        }

        /// <summary>读回「显示选项」三个开关的当前勾选。</summary>
        public void ReadDisplayOpts(out bool firstBorn, out bool nameEn, out bool use)
        {
            firstBorn = OptFirstBorn.IsChecked == true;
            nameEn = OptNameEn.IsChecked == true;
            use = OptUse.IsChecked == true;
        }

        /// <summary>把静态显示开关回显到三个 Toggle（配置回显时用，避免触发保存）。</summary>
        public void SyncDisplayOpts()
        {
            _loadingDisplayOpts = true;
            OptFirstBorn.IsChecked = BeastVm.ShowFirstBorn;
            OptNameEn.IsChecked = BeastVm.ShowNameEn;
            OptUse.IsChecked = BeastVm.ShowUse;
            _loadingDisplayOpts = false;
        }

        /// <summary>统一收起显示选项下拉（切 Tab / 滚动 / 移动窗口 / 按钮再点）。
        /// 这类关闭不应触发「点外部」的 300ms 点击抑制。</summary>
        public void CloseNameFilter()
        {
            if (NameFilterPopup == null || !NameFilterPopup.IsOpen) return;
            _filterPopupProgrammaticClose = true;
            NameFilterPopup.IsOpen = false;
        }

        /// <summary>收起用途弹层并停掉两个计时器。</summary>
        public void CloseUsePopup()
        {
            _popShowTimer.Stop();
            _popCloseTimer.Stop();
            _popCell = null;
            UsePopup.IsOpen = false;
        }

        /// <summary>收起所有挂在表格上的浮层（打开/关闭弹窗、打开释放设置前调用）。</summary>
        public void ClosePopups()
        {
            CloseNameFilter();
            CloseUsePopup();
        }

        // ---------- 内部状态 ----------
        // 表格自带的滚动条（模板内）彻底隐藏；右侧悬浮滚动条由这里双向接线
        ScrollViewer _scrollSv;

        DispatcherTimer _popCloseTimer;

        DispatcherTimer _popShowTimer;

        FrameworkElement _popCell; // 当前悬停的名称 cell

        string _emptyHintText;

        bool _emptyHintSuppressed;

        bool _loadingDisplayOpts;   // 配置回显中（避免 Checked 事件误触发保存）

        bool _filterPopupProgrammaticClose;   // 区分程序性关闭与「点外部」关闭，避免误吞下次点击

        bool _syncingBar;   // 滚动条 ↔ ScrollViewer 互相同步时防回环

        DateTime _filterPopupClosedAt = DateTime.MinValue; // 抑制「点列头图标关闭时又被 Click 重开」

        void ApplyEmptyHintVisibility()
            => EmptyHint.Visibility = (_emptyHintSuppressed || _emptyHintText == null)
                ? Visibility.Collapsed : Visibility.Visible;

        // ---------- 悬浮滚动条：与表格滚动区双向接线（滚动时收起浮层） ----------
        void HookOverlayScroll()
        {
            BeastGrid.Loaded += (s, e) =>
            {
                _scrollSv = FindDescendant<ScrollViewer>(BeastGrid);
                if (_scrollSv == null) return;
                _scrollSv.ScrollChanged += (a, b) =>
                {
                    if (b.VerticalChange != 0 || b.HorizontalChange != 0)
                    {
                        _popCell = null;
                        _popShowTimer.Stop();
                        UsePopup.IsOpen = false; // 滚动时收起用途弹层
                        CloseNameFilter();       // 滚动时收起显示选项下拉
                    }
                    SyncOverlayBar();
                };
                GridScrollBar.ValueChanged += GridScrollBar_ValueChanged;
                SyncOverlayBar();
            };
        }

        /// <summary>把滚动区的可滚范围 / 视口 / 当前偏移同步给悬浮滚动条。</summary>
        void SyncOverlayBar()
        {
            if (_scrollSv == null || GridScrollBar == null) return;
            double scrollable = _scrollSv.ScrollableHeight;
            GridScrollBar.Visibility = scrollable > 0.5 ? Visibility.Visible : Visibility.Collapsed;
            GridScrollBar.Maximum = scrollable;
            GridScrollBar.ViewportSize = _scrollSv.ViewportHeight;
            GridScrollBar.LargeChange = _scrollSv.ViewportHeight;
            _syncingBar = true;
            GridScrollBar.Value = _scrollSv.VerticalOffset;
            _syncingBar = false;
        }

        void GridScrollBar_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_syncingBar || _scrollSv == null) return;
            _scrollSv.ScrollToVerticalOffset(e.NewValue);
        }

        static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            foreach (var d in FindDescendants<T>(root)) return d;
            return null;
        }

        static T FindAncestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null)
            {
                if (node is T t) return t;
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) yield break;
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is T t) yield return t;
                foreach (var d in FindDescendants<T>(c)) yield return d;
            }
        }

        // ---------- 视图事件 ----------
        void Root_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            CloseRequested?.Invoke();
            e.Handled = true;
        }

        void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
            => FilterChanged?.Invoke(FilterBox.Text?.Trim() ?? "");

        void DisplayOpt_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingDisplayOpts) return;
            DisplayOptsChanged?.Invoke();
        }

        void HdrShow_Click(object sender, RoutedEventArgs e) => HeaderShowClicked?.Invoke();

        void BtnPrice_Click(object sender, RoutedEventArgs e) => RefreshPricesRequested?.Invoke();

        void BtnCopyNames_Click(object sender, RoutedEventArgs e) => CopyNamesRequested?.Invoke();

        void BtnReleaseSettings_Click(object sender, RoutedEventArgs e) => ReleaseSettingsRequested?.Invoke();

        void BeastConfigClose_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

        /// <summary>右键菜单打开时：选中该行并收起用途弹层。</summary>
        void BeastGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            CloseUsePopup();
            if (e.OriginalSource is DependencyObject src)
            {
                var row = FindAncestor<DataGridRow>(src);
                if (row != null) row.IsSelected = true;
            }
        }

        void QueryCnPrice_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is BeastVm vm) QueryCnPriceRequested?.Invoke(vm);
        }

        void MarketCn_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is BeastVm vm) OpenMarketRequested?.Invoke(vm, true);
        }

        void MarketGlobal_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is BeastVm vm) OpenMarketRequested?.Invoke(vm, false);
        }

        /// <summary>双击行：切换该野兽的显示/隐藏。</summary>
        void BeastGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is FrameworkElement fe && fe.DataContext is BeastVm vm)
            {
                vm.Shown = !vm.Shown;
                Log.Info($"双击切换 · 行 {vm.RowIndex} · {vm.Name} → {(vm.Shown ? "显示" : "隐藏")}");
            }
        }

        // ---------- 用途弹层（弹窗内唯一，MouseMove 统一控制） ----------
        /// <summary>悬停名称 cell 300ms → 弹层跟随显示；移出 cell → 延迟关闭。</summary>
        void BeastGrid_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            var el = e.OriginalSource as DependencyObject;
            FrameworkElement cell = null;
            while (el != null)
            {
                if (el is FrameworkElement fe && fe.Tag as string == "usecell") { cell = fe; break; }
                el = VisualTreeHelper.GetParent(el);
            }

            bool onUseCell = BeastVm.ShowUse && cell?.DataContext is BeastVm vm && !string.IsNullOrEmpty(vm.UseText);

            if (onUseCell)
            {
                // 换了 cell：立即收起旧弹层，重新计 300ms
                if (!ReferenceEquals(cell, _popCell))
                {
                    _popCell = cell;
                    UsePopup.IsOpen = false;
                    _popShowTimer.Stop();
                    _popShowTimer.Start();
                }
                if (UsePopup.IsOpen)
                    _popCloseTimer.Stop(); // 在 cell 上且已弹出：保持打开
            }
            else if (UsePopup.IsOpen || _popShowTimer.IsEnabled)
            {
                // 移出 cell：取消计时，宽限 220ms 后关闭
                _popCell = null;
                _popShowTimer.Stop();
                _popCloseTimer.Stop();
                _popCloseTimer.Start();
            }
        }

        void BeastGrid_MouseLeave(object sender, MouseEventArgs e) => CloseUsePopup();

        // ---------- 名称列头「显示选项」下拉 ----------
        void BtnNameFilter_Click(object sender, RoutedEventArgs e)
        {
            if (NameFilterPopup == null) return;
            if (NameFilterPopup.IsOpen) { CloseNameFilter(); return; }
            // StaysOpen=False：点列头图标会先自动关闭 Popup，紧随其后的 Click 不要立刻重开。
            // 只有「点外部」导致的关闭才需要抑制；切 Tab / 滚动 / 移动窗口的程序性关闭不该吞点击。
            if ((DateTime.UtcNow - _filterPopupClosedAt).TotalMilliseconds < 300) return;
            NameFilterPopup.PlacementTarget = sender as FrameworkElement;
            NameFilterPopup.IsOpen = true;
        }

        void NameFilterPopup_Closed(object sender, EventArgs e)
        {
            if (_filterPopupProgrammaticClose) { _filterPopupProgrammaticClose = false; return; }
            _filterPopupClosedAt = DateTime.UtcNow;
        }
    }
}
