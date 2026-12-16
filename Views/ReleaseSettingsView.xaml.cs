using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExileKit.ViewModels;
using static ExileKit.Utils.HotkeyUtil;

namespace ExileKit.Views
{
    /// <summary>释放设置弹窗视图。
    /// 表单状态与校验全部在 <see cref="ReleaseSettingsVm"/>，这里只处理视图层特有的一件事：
    /// 快捷键录入（依赖键盘事件与 KeyInterop，无法放进视图模型）；
    /// 遮罩点击与 Esc 由 <see cref="OverlayDialog"/> 接管。</summary>
    public partial class ReleaseSettingsView : OverlayDialog
    {
        // 快捷键输入框会自己消费按键，Esc 必须在 Preview 阶段先拦下来
        public ReleaseSettingsView() : base(escOnPreview: true)
        {
            InitializeComponent();
        }

        ReleaseSettingsVm Vm => DataContext as ReleaseSettingsVm;

        /// <summary>点遮罩空白处关闭；点弹窗本体不关。</summary>
        protected override void OnScrimClicked() => Vm?.CancelCommand.Execute(null);

        protected override bool OnEscape()
        {
            Vm?.CancelCommand.Execute(null);
            return true;
        }

        /// <summary>快捷键输入框：点进去直接按组合键录入（需含 Ctrl / Alt / Shift）。</summary>
        void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            if (sender is not TextBox box) return;
            var vm = Vm;
            if (vm == null) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape)
            {
                vm.CancelCommand.Execute(null);
                return;
            }
            // 只按修饰键：继续等待主键
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
                or Key.None or Key.ImeProcessed or Key.DeadCharProcessed)
                return;
            int mod = 0;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mod |= 1;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mod |= 2;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mod |= 4;
            if (mod == 0)
            {
                vm.Hint = "快捷键需包含 Ctrl / Alt / Shift";
                return;
            }
            var vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk != 0)
            {
                // Text 双向绑定 + PropertyChanged：写 Text 即同步到视图模型
                box.Text = HotkeyText(mod, vk);
                vm.Hint = "";
            }
        }
    }
}
