using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ExileKit.Views
{
    /// <summary>遮罩弹窗共有的视图行为：点遮罩空白处关闭、Esc 关闭、打开时收键盘焦点。
    /// 派生类只给出各自的命令与焦点目标；遮罩点击 / Esc / 显隐三件套不再逐个复制。</summary>
    public class OverlayDialog : UserControl
    {
        /// <summary>XAML 根元素与设计期实例化需要无参构造。</summary>
        public OverlayDialog() : this(false) { }

        /// <param name="escOnPreview">Esc 改在 PreviewKeyDown 阶段拦：
        /// 释放设置里输入框自己会消费按键，冒泡阶段已经收不到 Esc。</param>
        protected OverlayDialog(bool escOnPreview)
        {
            // 事件处理器不能写在基类的 XAML 里（AGENTS 第 8 条要求处理器与 XAML 同分部类），
            // 所以统一用 AddHandler 挂在控件自身，派生 XAML 不再声明这三个事件。
            AddHandler(escOnPreview ? PreviewKeyDownEvent : KeyDownEvent, new KeyEventHandler(HandleKeyDown));
            AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler(HandleMouseLeftButtonDown));
            IsVisibleChanged += HandleIsVisibleChanged;
        }

        /// <summary>遮罩根元素（XAML 里唯一的子元素）。</summary>
        protected FrameworkElement ScrimRoot => Content as FrameworkElement;

        /// <summary>按 Esc：返回 true 表示已消费，基类据此标记 e.Handled。</summary>
        protected virtual bool OnEscape() => false;

        /// <summary>Esc 以外的按键（结果弹窗的 Enter / Space）。</summary>
        protected virtual void OnOtherKey(KeyEventArgs e) { }

        /// <summary>点了遮罩空白处（点弹窗本体不触发）。</summary>
        protected virtual void OnScrimClicked() { }

        /// <summary>弹窗从隐藏变为可见。</summary>
        protected virtual void OnShown() { }

        void HandleKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (OnEscape()) e.Handled = true;
                return;
            }
            OnOtherKey(e);
        }

        void HandleMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, ScrimRoot)) OnScrimClicked();
        }

        void HandleIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible) OnShown();
        }
    }
}
