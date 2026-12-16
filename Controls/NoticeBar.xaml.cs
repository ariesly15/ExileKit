using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ExileKit.Core;

namespace ExileKit.Controls
{
    /// <summary>
    /// 单行通知条（基础组件）。
    /// 规则：未读的 warning / error 优先常驻（右侧显示「N 条未读」，可点 × 标为已读）；
    /// 没有未读常驻项时才轮播 info / success，每条显示 4 秒后自动收起；鼠标悬停暂停。
    /// info 只飘过；success / warning / error 都会进抽屉留档。
    /// 点文案（且抽屉里有留档）会抛 <see cref="OpenRequested"/>，由宿主打开 NoticeDrawer。
    /// </summary>
    public partial class NoticeBar : UserControl
    {
        readonly DispatcherTimer _timer = new DispatcherTimer();
        readonly List<NoticeItem> _queue = new List<NoticeItem>();   // 待播报的瞬时消息，最新在前
        NoticeItem _current;
        bool _hover;

        /// <summary>用户点了文案，想查看通知历史。</summary>
        public event EventHandler OpenRequested;

        public NoticeBar()
        {
            InitializeComponent();

            _timer.Interval = TimeSpan.FromSeconds(4);
            _timer.Tick += OnTick;

            // 订阅必须跟着 Loaded/Unloaded 走：控件切标签页被卸载再加载后，
            // 只在构造函数里订阅会让通知条从此再也收不到通知。
            Loaded += (_, __) =>
            {
                NoticeCenter.Posted += OnPosted;
                NoticeCenter.Changed += OnCenterChanged;
                Refresh();
            };
            Unloaded += (_, __) =>
            {
                _timer.Stop();
                NoticeCenter.Posted -= OnPosted;
                NoticeCenter.Changed -= OnCenterChanged;
            };

            MouseEnter += (_, __) => _hover = true;
            MouseLeave += (_, __) => _hover = false;

            Msg.MouseLeftButtonUp += OnTextClick;
            Dot.MouseLeftButtonUp += OnTextClick;
            CloseBtn.Click += OnCloseClick;
            ActionLink.Click += (_, __) => _timer.Stop();
        }

        // ---------- 宿主可配置项 ----------

        /// <summary>右侧附加内容（如客户端目录 chip）。</summary>
        public static readonly DependencyProperty TrailingContentProperty =
            DependencyProperty.Register(nameof(TrailingContent), typeof(object), typeof(NoticeBar),
                new PropertyMetadata(null, (d, e) =>
                {
                    var bar = (NoticeBar)d;
                    bar.TrailingHost.Content = e.NewValue;
                    bar.UpdateVisibility();
                }));

        public object TrailingContent
        {
            get => GetValue(TrailingContentProperty);
            set => SetValue(TrailingContentProperty, value);
        }

        /// <summary>整条临时静默（加载遮罩期间用，避免消息被遮罩挡住后还在跑计时）。</summary>
        public static readonly DependencyProperty IsSuppressedProperty =
            DependencyProperty.Register(nameof(IsSuppressed), typeof(bool), typeof(NoticeBar),
                new PropertyMetadata(false, (d, e) => ((NoticeBar)d).UpdateVisibility()));

        public bool IsSuppressed
        {
            get => (bool)GetValue(IsSuppressedProperty);
            set => SetValue(IsSuppressedProperty, value);
        }

        // ---------- 对外方法 ----------

        /// <summary>清空当前展示（不影响抽屉里的留档）。</summary>
        public void Clear()
        {
            _queue.Clear();
            _timer.Stop();
            Show(null, 0, false);
        }

        /// <summary>主题切换后重取色点颜色。</summary>
        public void RefreshTheme()
        {
            if (_current != null) Dot.Fill = _current.DotBrush;
        }

        // ---------- 消息流 ----------

        void OnPosted(NoticeItem item)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<NoticeItem>(OnPosted), item);
                return;
            }

            if (item.IsPersistent)
            {
                Refresh();          // 常驻消息直接抢占总位
                return;
            }

            _queue.Insert(0, item);
            if (_queue.Count > 8) _queue.RemoveAt(_queue.Count - 1);

            // 正在播报瞬时消息时不打断；否则立刻显示这条
            if (_current == null || !_timer.IsEnabled) Refresh();
        }

        void OnCenterChanged()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(OnCenterChanged));
                return;
            }
            Refresh();
        }

        void Refresh()
        {
            var pinned = FirstPinned();
            if (pinned != null)
            {
                _timer.Stop();
                Show(pinned, NoticeCenter.UnreadCount, true);
                return;
            }

            if (_current != null && !_current.IsPersistent && _timer.IsEnabled) return;  // 正在播，别打断

            Next();
        }

        void Next()
        {
            if (_queue.Count == 0)
            {
                _timer.Stop();
                Show(null, 0, false);
                return;
            }

            var item = _queue[0];
            _queue.RemoveAt(0);
            Show(item, 0, false);

            _timer.Stop();
            _timer.Start();     // 一条 4 秒，到点换下一条 / 收起
        }

        void OnTick(object sender, EventArgs e)
        {
            if (_hover) return;                        // 悬停暂停，松开后继续计时
            if (FirstPinned() != null) { _timer.Stop(); Refresh(); return; }
            if (_queue.Count > 0) { Next(); return; }

            _timer.Stop();
            Show(null, 0, false);
        }

        static NoticeItem FirstPinned()
        {
            foreach (var i in NoticeCenter.Items)
                if (!i.IsRead && i.IsPersistent) return i;   // 只有 warning / error 常驻；success 已进抽屉但随轮播收起
            return null;
        }

        // ---------- 呈现 ----------

        void Show(NoticeItem item, int unread, bool persistent)
        {
            _current = item;

            if (item == null)
            {
                // 没有消息时整条只剩右侧 chip（如客户端目录）：色点必须一起收起，
                // 否则会剩一个「孤零零的圆点 + 空白」的怪样子。
                Dot.Visibility = Visibility.Collapsed;
                Msg.Text = "";
                Msg.ToolTip = null;
                ActionLink.Visibility = Visibility.Collapsed;
                ActionLink.Command = null;
                Badge.Visibility = Visibility.Collapsed;
                CloseBtn.Visibility = Visibility.Collapsed;
                Dot.Fill = (System.Windows.Media.Brush)FindResource("MutedText");
            }
            else
            {
                Dot.Visibility = Visibility.Visible;
                Msg.Text = item.Title;
                Msg.ToolTip = string.IsNullOrEmpty(item.Detail) ? item.Title : item.Title + "\n" + item.Detail;
                Dot.Fill = item.DotBrush;

                ActionLink.Content = item.ActionText;
                ActionLink.Command = item.Action;
                ActionLink.Visibility = item.ActionVisibility;

                Badge.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
                BadgeText.Text = unread > 0 ? unread + " 条未读" : "";
                CloseBtn.Visibility = persistent ? Visibility.Visible : Visibility.Collapsed;
            }

            UpdateVisibility();
        }

        void UpdateVisibility()
        {
            bool hasTrailing = TrailingHost.Content != null;
            Visibility = !IsSuppressed && (_current != null || hasTrailing)
                ? Visibility.Visible : Visibility.Collapsed;
            Root.Cursor = _current != null ? Cursors.Hand : Cursors.Arrow;
        }

        void OnTextClick(object sender, MouseButtonEventArgs e)
        {
            if (_current == null) return;
            if (NoticeCenter.Items.Count == 0) return;   // 抽屉里没留档，点了也没东西看
            e.Handled = true;
            OpenRequested?.Invoke(this, EventArgs.Empty);
        }

        void OnCloseClick(object sender, RoutedEventArgs e)
        {
            if (_current == null || !_current.IsPersistent) return;
            _current.IsRead = true;      // 只标这一条，抽屉里仍然保留
            Refresh();
        }
    }
}
