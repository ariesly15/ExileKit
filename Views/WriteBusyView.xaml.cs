using System.ComponentModel;
using System.Windows.Controls;
using ExileKit.ViewModels;

namespace ExileKit.Views
{
    /// <summary>写入反馈遮罩视图。
    /// 进度 / 日志在 <see cref="WriteBusyVm"/>；这里只负责日志追加后滚到底（纯视图行为）。</summary>
    public partial class WriteBusyView : UserControl
    {
        public WriteBusyView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        WriteBusyVm _vm;

        void OnDataContextChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
        {
            if (_vm != null) _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = DataContext as WriteBusyVm;
            if (_vm != null) _vm.PropertyChanged += OnVmPropertyChanged;
        }

        void OnVmPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(WriteBusyVm.Log)) LogScroll.ScrollToEnd();
        }
    }
}
