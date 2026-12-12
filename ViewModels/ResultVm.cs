using System;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ExileKit.ViewModels
{
    /// <summary>结果 / 二次确认弹窗的视图模型。
    /// 同一张卡片三种形态：成功、失败、确认（多一个「取消」按钮 + 确认回调）。</summary>
    public partial class ResultVm : ObservableObject
    {
        // 画刷 / 几何放在视图模型里：与 BeastVm.TintBrush、ApplyItemVm.TagBrush 的既有做法一致，
        // 换来 XAML 里不需要 12 条 DataTrigger。
        static readonly Brush OkBrush = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));

        static readonly Brush FailBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#C62828"));

        static readonly Brush WarnBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x7A, 0x1F));

        static readonly Brush WarnBg = new SolidColorBrush(Color.FromRgb(0xFD, 0xF1, 0xE2));

        static readonly Brush OkBg = new SolidColorBrush(Color.FromRgb(0xE7, 0xF6, 0xEC));

        static readonly Brush FailBg = new SolidColorBrush(Color.FromRgb(0xF9, 0xE6, 0xE6));

        static readonly Brush NeutralBrush = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37));

        static readonly Geometry TickGeo = Geometry.Parse("M 1.6 6.4 L 4.6 9.4 L 10.2 2.6");

        static readonly Geometry CrossGeo = Geometry.Parse("M 2.2 2.2 L 9.8 9.8 M 9.8 2.2 L 2.2 9.8");

        static readonly Geometry BangGeo = Geometry.Parse("M 6 2.4 L 6 7.6 M 6 9.7 L 6 10.9");

        readonly Action _onClose;

        Action _confirmAction; // 确认类弹窗的回调（结果类为 null）

        public ResultVm(Action onClose)
        {
            _onClose = onClose;
        }

        [ObservableProperty] string title = "成功";

        [ObservableProperty] string message = "";

        /// <summary>确认类弹窗才显示「取消」按钮。</summary>
        [ObservableProperty] bool isConfirm;

        [ObservableProperty] Brush titleBrush = OkBrush;

        [ObservableProperty] Brush iconStroke = OkBrush;

        [ObservableProperty] Brush iconBg = OkBg;

        [ObservableProperty] Geometry iconData = TickGeo;

        /// <summary>显示结果弹窗（成功 / 失败）。</summary>
        public void ShowResult(bool ok, string text)
        {
            Title = ok ? "成功" : "失败";
            TitleBrush = ok ? OkBrush : FailBrush;
            IconBg = ok ? OkBg : FailBg;
            IconStroke = TitleBrush;
            IconData = ok ? TickGeo : CrossGeo;
            Message = text;
            IsConfirm = false;
            _confirmAction = null;
        }

        /// <summary>显示二次确认弹窗：点「确认」执行 onConfirm，取消 / Esc 不执行。</summary>
        public void ShowConfirm(string text, Action onConfirm)
        {
            Title = "确认";
            TitleBrush = NeutralBrush;
            IconBg = WarnBg;
            IconStroke = WarnBrush;
            IconData = BangGeo;
            Message = text;
            IsConfirm = true;
            _confirmAction = onConfirm;
        }

        /// <summary>「确认」：确认类先执行回调再关闭；结果类直接关闭。</summary>
        [RelayCommand]
        void Ok()
        {
            var act = _confirmAction;
            _confirmAction = null;
            _onClose();
            act?.Invoke();
        }

        /// <summary>「取消」/ Esc：只关闭，不执行回调。</summary>
        [RelayCommand]
        void Cancel()
        {
            _confirmAction = null;
            _onClose();
        }
    }
}
