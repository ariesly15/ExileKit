using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace ExileKit.Controls
{
    /// <summary>
    /// 输入框基础组件的附加属性。
    ///
    /// 占位文字由 TextBox 的 ControlTemplate 内部渲染：它和 PART_ContentHost 共用
    /// 同一个 <c>TemplateBinding Padding</c> 作为 Margin，所以起始位置由模板唯一决定，
    /// 永远与光标同一条基线。
    ///
    /// 以前各处在 XAML 里叠一个 TextBlock 冒充 placeholder，位置靠手写 Margin 猜，
    /// 每次调整模板内边距（4 → 9、加光晕层等）都会重新错位，属于结构性缺陷。
    /// </summary>
    public static class Input
    {
        public static readonly DependencyProperty PlaceholderProperty =
            DependencyProperty.RegisterAttached(
                "Placeholder",
                typeof(string),
                typeof(Input),
                new FrameworkPropertyMetadata(string.Empty));

        public static string GetPlaceholder(DependencyObject d) => (string)d.GetValue(PlaceholderProperty);

        public static void SetPlaceholder(DependencyObject d, string value) => d.SetValue(PlaceholderProperty, value);

        /// <summary>
        /// 有输入时在右侧渲染清除按钮。附加属性由统一 TextBox 模板读取：
        /// True 时模板内 clear 按钮随 Text 非空出现，点击清空文本并把焦点交回输入框。
        /// 默认 False，不影响项目里其它 TextBox。
        /// </summary>
        public static readonly DependencyProperty ShowClearButtonProperty =
            DependencyProperty.RegisterAttached(
                "ShowClearButton",
                typeof(bool),
                typeof(Input),
                new FrameworkPropertyMetadata(false));

        public static bool GetShowClearButton(DependencyObject d) => (bool)d.GetValue(ShowClearButtonProperty);

        public static void SetShowClearButton(DependencyObject d, bool value) => d.SetValue(ShowClearButtonProperty, value);

        /// <summary>供模板内清除按钮绑定：清空所在 TextBox 的文本并聚焦。</summary>
        public static ICommand ClearTextCommand { get; } = new ClearTextCommandImpl();

        private sealed class ClearTextCommandImpl : ICommand
        {
            // 清除始终可执行，无需通知 CanExecute 变更；空实现避免 CS0067 警告
            public event EventHandler CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object parameter) => true;
            public void Execute(object parameter)
            {
                if (parameter is TextBox box)
                {
                    box.Clear();
                    box.Focus();
                }
            }
        }
    }

    /// <summary>统一模板里清除按钮的显隐：ShowClearButton=true 且 Text 非空才显示。</summary>
    public sealed class ClearButtonVisibility : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
            => values.Length >= 2 && values[0] is bool show && show
               && values[1] is string s && s.Length > 0
               ? Visibility.Visible : Visibility.Collapsed;

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
