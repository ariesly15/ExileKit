using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExileKit.ViewModels;

namespace ExileKit.Views
{
    /// <summary>技能 / 灵体配置弹窗视图。
    /// 条目、搜索与计数在 <see cref="SkillConfigVm"/>；这里只管 Esc 与整行点击切换勾选（纯视图行为）。</summary>
    public partial class SkillConfigDialog : UserControl
    {
        public SkillConfigDialog()
        {
            InitializeComponent();
        }

        SkillConfigVm Vm => DataContext as SkillConfigVm;

        /// <summary>右侧内边距自适应：空搜索时不留空白，有内容时才为内嵌清除按钮让位，避免固定大内边距产生大片空白。</summary>
        void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            // 按钮宽 22 + 右间距 4 = 26；图标靠右，右侧不再留大片空白
            SearchBox.Padding = string.IsNullOrEmpty(SearchBox.Text)
                ? new Thickness(9, 0, 9, 0)
                : new Thickness(9, 0, 26, 0);
        }

        void Root_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            Vm?.CancelCommand.Execute(null);
            e.Handled = true;
        }

        /// <summary>点击整行切换勾选（CheckBox 本身 IsHitTestVisible=false，避免与行点击重复触发）。</summary>
        void Row_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if ((sender as System.Windows.FrameworkElement)?.DataContext is SkillItemVm item)
                Vm?.Toggle(item);
            e.Handled = true;
        }
    }
}
