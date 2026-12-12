using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ExileKit.ViewModels
{
    /// <summary>应用预览弹窗的视图模型：改动清单 + 副标题 + 「确认写回」可用性 + 强制备份勾选。
    /// 计划本身的构建与写回都由宿主负责。</summary>
    public partial class PreviewVm : ObservableObject
    {
        readonly Action _onClose;

        readonly Action<bool> _onConfirm;

        public PreviewVm(Action onClose, Action<bool> onConfirm)
        {
            _onClose = onClose;
            _onConfirm = onConfirm;
        }

        [ObservableProperty] string subtitle = "";

        [ObservableProperty] IReadOnlyList<ApplyItemVm> items;

        /// <summary>没有可写回的文件时禁用「确认写回」，避免误写客户端。</summary>
        [ObservableProperty] bool confirmEnabled;

        /// <summary>一次性动作：每次打开预览都重置，避免上次的勾选残留导致下次误清备份。</summary>
        [ObservableProperty] bool forceBackup;

        /// <summary>打开预览：清单、副标题、可用性一次写好。</summary>
        public void Load(IReadOnlyList<ApplyItemVm> items, string subtitle, bool canWrite)
        {
            Items = items;
            Subtitle = subtitle;
            ConfirmEnabled = canWrite;
            ForceBackup = false;
        }

        [RelayCommand]
        void Cancel() => _onClose();

        [RelayCommand]
        void Confirm()
        {
            bool forceBackup = ForceBackup;
            _onClose();
            _onConfirm(forceBackup);
        }
    }
}
