using System.Windows;
using System.Windows.Controls;

namespace ExileKit.Views
{
    /// <summary>启动风险确认弹窗：宿主订阅 Confirmed，勾选并点「确定并进入」后收起遮罩。</summary>
    public partial class RiskConfirmDialog : UserControl
    {
        public event System.Action Confirmed;

        public RiskConfirmDialog()
        {
            InitializeComponent();
        }

        void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            if (ChkAck.IsChecked != true) return;
            Confirmed?.Invoke();
        }
    }
}
