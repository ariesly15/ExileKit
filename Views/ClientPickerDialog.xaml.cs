using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ExileKit.Core;

namespace ExileKit.Views
{
    /// <summary>启动后的客户端目录选择弹窗。宿主订阅事件负责写配置与加载。</summary>
    public partial class ClientPickerDialog : OverlayDialog
    {
        public event Action<ClientPathCandidate> Confirmed;
        public event Action ManualRequested;
        public event Action Cancelled;

        List<ClientPathCandidate> _items = [];
        bool _allowCancel;

        public ClientPickerDialog()
        {
            InitializeComponent();
            LstPaths.SelectionChanged += (_, _) => BtnUse.IsEnabled = LstPaths.SelectedItem != null;
        }

        public void SetCandidates(IEnumerable<ClientPathCandidate> candidates, string currentPath)
        {
            _items = candidates?.ToList() ?? [];
            LstPaths.ItemsSource = _items;

            int current = _items.FindIndex(x => x.IsCurrent);
            if (current < 0 && !string.IsNullOrWhiteSpace(currentPath))
                current = _items.FindIndex(x =>
                    string.Equals(x.Path, currentPath, StringComparison.OrdinalIgnoreCase));
            LstPaths.SelectedIndex = current >= 0 ? current : (_items.Count > 0 ? 0 : -1);

            bool hasAny = _items.Count > 0;
            LstPaths.Visibility = hasAny ? Visibility.Visible : Visibility.Collapsed;
            EmptyHint.Visibility = hasAny ? Visibility.Collapsed : Visibility.Visible;
            BtnUse.IsEnabled = LstPaths.SelectedItem != null;
        }

        void BtnUse_Click(object sender, RoutedEventArgs e)
        {
            if (LstPaths.SelectedItem is ClientPathCandidate c) Confirmed?.Invoke(c);
        }

        void BtnManual_Click(object sender, RoutedEventArgs e) => ManualRequested?.Invoke();

        void BtnCancel_Click(object sender, RoutedEventArgs e) => Cancelled?.Invoke();

        /// <summary>启动时不允许取消（必须选定目录才能进入）；设置页主动打开时可以取消。</summary>
        public void SetAllowCancel(bool allow)
        {
            _allowCancel = allow;
            BtnCancel.Visibility = allow ? Visibility.Visible : Visibility.Collapsed;
        }

        protected override bool OnEscape()
        {
            if (_allowCancel) Cancelled?.Invoke();
            return true;
        }

        protected override void OnShown()
        {
            if (LstPaths.SelectedIndex >= 0)
            {
                LstPaths.UpdateLayout();
                if (LstPaths.ItemContainerGenerator.ContainerFromIndex(LstPaths.SelectedIndex) is ListBoxItem item)
                    item.Focus();
            }
            else LstPaths.Focus();
        }
    }
}
