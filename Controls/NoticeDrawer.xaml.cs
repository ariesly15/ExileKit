using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ExileKit.Core;

namespace ExileKit.Controls
{
    /// <summary>
    /// 底部通知抽屉（基础组件）：遮罩 + 从下往上滑出的面板，默认占窗口高度 75%。
    /// 内容固定绑 <see cref="NoticeCenter.Items"/>（success / warning / error 留档，info 只飘过）；
    /// 关闭（点遮罩 / × / Esc）即全部标为已读 —— 与 AntD Drawer 的「看过即读」一致。
    /// </summary>
    public partial class NoticeDrawer : UserControl
    {
        public NoticeDrawer()
        {
            InitializeComponent();

            List.ItemsSource = NoticeCenter.Items;
            Mask.MouseLeftButtonUp += (_, __) => IsOpen = false;
            // 订阅必须跟着 Loaded/Unloaded 走：抽屉被卸载再加载后，只在构造函数里订阅会永久失聪。
            Loaded += (_, __) =>
            {
                NoticeCenter.Changed += OnCenterChanged;
                ApplyRatio();
                UpdateHeader();
                UpdateEmpty();
            };
            Unloaded += (_, __) =>
            {
                NoticeCenter.Changed -= OnCenterChanged;
                HookEsc(false);
            };
            UpdateHeader();
            UpdateEmpty();
        }

        public static readonly DependencyProperty IsOpenProperty =
            DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(NoticeDrawer),
                new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                    (d, e) => ((NoticeDrawer)d).SetOpen((bool)e.NewValue)));

        /// <summary>打开状态。宿主直接赋值即可，关闭后会自动回写 false。</summary>
        public bool IsOpen
        {
            get => (bool)GetValue(IsOpenProperty);
            set => SetValue(IsOpenProperty, value);
        }

        public static readonly DependencyProperty OpenRatioProperty =
            DependencyProperty.Register(nameof(OpenRatio), typeof(double), typeof(NoticeDrawer),
                new PropertyMetadata(0.75, (d, e) => ((NoticeDrawer)d).ApplyRatio()));

        /// <summary>面板占窗口高度的比例，默认 0.75。</summary>
        public double OpenRatio
        {
            get => (double)GetValue(OpenRatioProperty);
            set => SetValue(OpenRatioProperty, value);
        }

        /// <summary>面板实际高度（离屏探针用来核对占比）。</summary>
        public double PanelHeight => Panel.ActualHeight;

        // ---------- 比例 ----------

        void ApplyRatio()
        {
            double r = Math.Clamp(OpenRatio, 0.2, 1.0);
            RowTop.Height = new GridLength(1 - r, GridUnitType.Star);
            RowPanel.Height = new GridLength(r, GridUnitType.Star);
        }

        // ---------- 开关 ----------

        void SetOpen(bool open)
        {
            if (open)
            {
                Visibility = Visibility.Visible;
                UpdateHeader();
                UpdateEmpty();
                UpdateLayout();

                double h = Math.Max(1, Panel.ActualHeight);
                Slide.BeginAnimation(TranslateTransform.YProperty, null);
                Slide.Y = h;
                Slide.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(h, 0, TimeSpan.FromMilliseconds(220))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

                Mask.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));

                HookEsc(true);
                BtnClose.Focus();
            }
            else
            {
                double h = Math.Max(1, Panel.ActualHeight);
                var anim = new DoubleAnimation(0, h, TimeSpan.FromMilliseconds(190))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
                anim.Completed += (_, __) =>
                {
                    if (IsOpen) return;
                    Visibility = Visibility.Collapsed;
                    Slide.BeginAnimation(TranslateTransform.YProperty, null);
                };
                Slide.BeginAnimation(TranslateTransform.YProperty, anim);

                Mask.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(190)));

                HookEsc(false);
                NoticeCenter.MarkAllRead();     // 关闭即全部已读
            }
        }

        // ---------- Esc ----------

        bool _escHooked;
        Window _win;

        void HookEsc(bool on)
        {
            var w = Window.GetWindow(this);
            if (on)
            {
                if (w == null || _escHooked) return;
                _win = w;
                _win.PreviewKeyDown += OnEsc;
                _escHooked = true;
            }
            else
            {
                if (!_escHooked) return;
                if (_win != null) _win.PreviewKeyDown -= OnEsc;
                _escHooked = false;
                _win = null;
            }
        }

        void OnEsc(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || !IsOpen) return;
            IsOpen = false;
            e.Handled = true;
        }

        // ---------- 状态同步 ----------

        void OnCenterChanged()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(OnCenterChanged));
                return;
            }
            UpdateHeader();
            UpdateEmpty();
        }

        void UpdateHeader()
        {
            int unread = NoticeCenter.UnreadCount;
            HeaderBadge.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
            HeaderBadgeText.Text = unread + " 未读";
            BtnReadAll.IsEnabled = unread > 0;
            BtnClear.IsEnabled = NoticeCenter.Items.Count > 0;
        }

        void UpdateEmpty()
            => Empty.Visibility = NoticeCenter.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // ---------- 交互 ----------

        void BtnClose_Click(object sender, RoutedEventArgs e) => IsOpen = false;

        void BtnReadAll_Click(object sender, RoutedEventArgs e)
        {
            NoticeCenter.MarkAllRead();
            UpdateHeader();
        }

        void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            NoticeCenter.Clear();
            UpdateHeader();
            UpdateEmpty();
        }
    }
}
