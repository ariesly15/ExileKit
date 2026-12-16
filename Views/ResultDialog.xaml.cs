using System.Windows.Input;
using ExileKit.ViewModels;

namespace ExileKit.Views
{
    /// <summary>结果 / 二次确认弹窗视图。
    /// 状态与确认回调在 <see cref="ResultVm"/>；按键与打开时的焦点由 <see cref="OverlayDialog"/> 接管，
    /// 这里只给出各自的命令。</summary>
    public partial class ResultDialog : OverlayDialog
    {
        public ResultDialog()
        {
            InitializeComponent();
        }

        ResultVm Vm => DataContext as ResultVm;

        /// <summary>弹窗内键盘：Enter / Space 等于点确认；Esc 等于取消（不执行）。</summary>
        protected override void OnOtherKey(KeyEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;
            if (e.Key == Key.Enter || e.Key == Key.Space)
            {
                vm.OkCommand.Execute(null);
                e.Handled = true;
            }
        }

        protected override bool OnEscape()
        {
            var vm = Vm;
            if (vm == null) return false;
            vm.CancelCommand.Execute(null);
            return true;
        }

        /// <summary>打开时把焦点放到「确认」，保持拆分前的行为。</summary>
        protected override void OnShown() => OkButton.Focus();
    }
}
