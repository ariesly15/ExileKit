using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExileKit.ViewModels;

namespace ExileKit.Views
{
    /// <summary>结果 / 二次确认弹窗视图。
    /// 状态与确认回调在 <see cref="ResultVm"/>；这里只管键盘快捷键与打开时的焦点。</summary>
    public partial class ResultDialog : UserControl
    {
        public ResultDialog()
        {
            InitializeComponent();
        }

        ResultVm Vm => DataContext as ResultVm;

        /// <summary>弹窗内键盘：Enter / Space 等于点确认；Esc 等于取消（不执行）。</summary>
        void Root_KeyDown(object sender, KeyEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;
            if (e.Key == Key.Enter || e.Key == Key.Space)
            {
                vm.OkCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                vm.CancelCommand.Execute(null);
                e.Handled = true;
            }
        }

        /// <summary>打开时把焦点放到「确认」，保持拆分前的行为。</summary>
        void Root_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (Root.IsVisible) OkButton.Focus();
        }
    }
}
