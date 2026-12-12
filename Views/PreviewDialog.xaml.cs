using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExileKit.ViewModels;

namespace ExileKit.Views
{
    /// <summary>应用预览弹窗视图。
    /// 清单与按钮状态在 <see cref="PreviewVm"/>；这里只管 Esc 与打开时的焦点（纯视图行为）。</summary>
    public partial class PreviewDialog : UserControl
    {
        public PreviewDialog()
        {
            InitializeComponent();
        }

        PreviewVm Vm => DataContext as PreviewVm;

        void Root_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            Vm?.CancelCommand.Execute(null);
            e.Handled = true;
        }

        /// <summary>打开时把键盘焦点收到遮罩上，让 Esc 能被这里接收。</summary>
        void Root_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!Root.IsVisible) return;
            Root.Focus();
            Keyboard.Focus(Root);
        }
    }
}
