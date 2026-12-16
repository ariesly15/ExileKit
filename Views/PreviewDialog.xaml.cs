using System.Windows.Input;
using ExileKit.ViewModels;

namespace ExileKit.Views
{
    /// <summary>应用预览弹窗视图。
    /// 清单与按钮状态在 <see cref="PreviewVm"/>；Esc 与打开时的焦点由 <see cref="OverlayDialog"/> 接管，
    /// 这里只给出各自的命令（纯视图行为）。</summary>
    public partial class PreviewDialog : OverlayDialog
    {
        public PreviewDialog()
        {
            InitializeComponent();
        }

        PreviewVm Vm => DataContext as PreviewVm;

        protected override bool OnEscape()
        {
            Vm?.CancelCommand.Execute(null);
            return true;
        }

        /// <summary>打开时把键盘焦点收到遮罩上，让 Esc 能被这里接收。</summary>
        protected override void OnShown()
        {
            Root.Focus();
            Keyboard.Focus(Root);
        }
    }
}
