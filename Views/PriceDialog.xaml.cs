using System.Windows.Input;
using ExileKit.ViewModels;

namespace ExileKit.Views
{
    /// <summary>国服价格查询弹窗视图。
    /// 统计与挂单在 <see cref="PriceVm"/>；遮罩点击、Esc 与打开时的焦点由 <see cref="OverlayDialog"/> 接管，
    /// 这里只给出各自的命令（纯视图行为）。</summary>
    public partial class PriceDialog : OverlayDialog
    {
        public PriceDialog()
        {
            InitializeComponent();
        }

        PriceVm Vm => DataContext as PriceVm;

        /// <summary>点遮罩空白处（非卡片内容）关闭。</summary>
        protected override void OnScrimClicked() => Vm?.CloseCommand.Execute(null);

        protected override bool OnEscape()
        {
            Vm?.CloseCommand.Execute(null);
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
