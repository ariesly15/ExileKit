using System.Windows;
using System.Windows.Controls;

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
    }
}
