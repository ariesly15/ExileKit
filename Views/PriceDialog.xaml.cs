using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExileKit.ViewModels;

namespace ExileKit.Views
{
    /// <summary>国服价格查询弹窗视图。
    /// 统计与挂单在 <see cref="PriceVm"/>；这里只管遮罩点击、Esc 与打开时的焦点（纯视图行为）。</summary>
    public partial class PriceDialog : UserControl
    {
        public PriceDialog()
        {
            InitializeComponent();
        }

        PriceVm Vm => DataContext as PriceVm;

        /// <summary>点遮罩空白处（非卡片内容）关闭。</summary>
        void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource == Root) Vm?.CloseCommand.Execute(null);
        }

        void Root_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            Vm?.CloseCommand.Execute(null);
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
