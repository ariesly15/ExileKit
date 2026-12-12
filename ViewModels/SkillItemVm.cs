using System.ComponentModel;

namespace ExileKit.ViewModels
{
    /// <summary>技能配置弹窗里的可勾选条目。</summary>
    public class SkillItemVm : INotifyPropertyChanged
    {
        // 必须是属性：WPF 数据绑定（{Binding Cn}）不认公共字段，写成字段会静默绑定失败、显示为空。
        public string Id { get; set; } = "";
        public string Cn { get; set; } = "";
        public string En { get; set; } = "";
        public string PathPrefix { get; set; } = "";
        public bool Verified { get; set; }
        bool _checked;
        public bool Checked
        {
            get => _checked;
            set { if (_checked == value) return; _checked = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Checked))); }
        }
        public string PathHint => Verified ? "✓ " + PathPrefix : "? " + PathPrefix + "（路径待核对，写入时会跳过）";
        public event PropertyChangedEventHandler PropertyChanged;
    }
}
