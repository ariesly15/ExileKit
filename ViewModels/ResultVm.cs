using System;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ExileKit.ViewModels
{
    /// <summary>结果 / 二次确认弹窗的视图模型。
    /// 同一张卡片四种形态：成功、失败、确认（多一个「取消」按钮 + 确认回调）、
    /// 选择（一个主按钮 + 一个次按钮，各自带回调，用于「两个都要做点事」的分支确认）。</summary>
    public partial class ResultVm : ObservableObject
    {
        // 画刷 / 几何放在视图模型里：与 BeastVm.TintBrush、ApplyItemVm.TagBrush 的既有做法一致，
        // 换来 XAML 里不需要 12 条 DataTrigger。
        // 每套语义色分浅/深两版：深色主题下浅底会变成亮块，深色标题字也会糊在深底上。
        static readonly Brush OkBrush = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
        static readonly Brush OkBrushDark = new SolidColorBrush(Color.FromRgb(0x3D, 0xD6, 0x8C));

        static readonly Brush FailBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#C62828"));
        static readonly Brush FailBrushDark = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));

        static readonly Brush WarnBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x7A, 0x1F));
        static readonly Brush WarnBrushDark = new SolidColorBrush(Color.FromRgb(0xE9, 0xA2, 0x3B));

        static readonly Brush WarnBg = new SolidColorBrush(Color.FromRgb(0xFD, 0xF1, 0xE2));
        static readonly Brush WarnBgDark = new SolidColorBrush(Color.FromRgb(0x3A, 0x2A, 0x16));

        static readonly Brush OkBg = new SolidColorBrush(Color.FromRgb(0xE7, 0xF6, 0xEC));
        static readonly Brush OkBgDark = new SolidColorBrush(Color.FromRgb(0x16, 0x30, 0x1F));

        static readonly Brush FailBg = new SolidColorBrush(Color.FromRgb(0xF9, 0xE6, 0xE6));
        static readonly Brush FailBgDark = new SolidColorBrush(Color.FromRgb(0x3A, 0x1D, 0x1D));

        static readonly Brush NeutralBrush = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37));
        static readonly Brush NeutralBrushDark = new SolidColorBrush(Color.FromRgb(0xE9, 0xEB, 0xEF));
        static readonly Brush NeutralBrushExile = new SolidColorBrush(Color.FromRgb(0xE8, 0xDD, 0xC7));

        static bool Dark => Utils.ThemePalette.IsDark;
        static Brush OkNow => Dark ? OkBrushDark : OkBrush;
        static Brush FailNow => Dark ? FailBrushDark : FailBrush;
        static Brush WarnNow => Dark ? WarnBrushDark : WarnBrush;
        static Brush OkBgNow => Dark ? OkBgDark : OkBg;
        static Brush FailBgNow => Dark ? FailBgDark : FailBg;
        static Brush WarnBgNow => Dark ? WarnBgDark : WarnBg;
        static Brush NeutralNow => Utils.ThemePalette.IsExile ? NeutralBrushExile : Dark ? NeutralBrushDark : NeutralBrush;

        static readonly Geometry TickGeo = Geometry.Parse("M 1.6 6.4 L 4.6 9.4 L 10.2 2.6");

        static readonly Geometry CrossGeo = Geometry.Parse("M 2.2 2.2 L 9.8 9.8 M 9.8 2.2 L 2.2 9.8");

        static readonly Geometry BangGeo = Geometry.Parse("M 6 2.4 L 6 7.6 M 6 9.7 L 6 10.9");

        readonly Action _onClose;

        Action _confirmAction; // 确认类弹窗的回调（结果类为 null）

        Action _secondaryAction; // 选择类弹窗的次按钮回调

        public ResultVm(Action onClose)
        {
            _onClose = onClose;
        }

        [ObservableProperty] string title = "成功";

        [ObservableProperty] string message = "";

        /// <summary>确认类弹窗才显示「取消」按钮。</summary>
        [ObservableProperty] bool isConfirm;

        /// <summary>选择类弹窗才显示第三个（次）按钮。文案与回调由调用方给定。</summary>
        [ObservableProperty] bool hasSecondary;

        /// <summary>次按钮文案；HasSecondary 为 false 时被忽略。</summary>
        [ObservableProperty] string secondaryText = "";

        /// <summary>主按钮文案：默认「确认」，选择类弹窗可改成具体动作名（如「重建备份并写回」）。</summary>
        [ObservableProperty] string primaryText = "确认";

        [ObservableProperty] Brush titleBrush = OkBrush;

        [ObservableProperty] Brush iconStroke = OkBrush;

        [ObservableProperty] Brush iconBg = OkBg;
        [ObservableProperty] Geometry iconData = TickGeo;

        /// <summary>显示结果弹窗（成功 / 失败）。</summary>
        public void ShowResult(bool ok, string text)
        {
            Title = ok ? "成功" : "失败";
            TitleBrush = ok ? OkNow : FailNow;
            IconBg = ok ? OkBgNow : FailBgNow;
            IconStroke = TitleBrush;
            IconData = ok ? TickGeo : CrossGeo;
            Message = text;
            IsConfirm = false;
            HasSecondary = false;
            SecondaryText = "";
            PrimaryText = "确认";
            _confirmAction = null;
            _secondaryAction = null;
        }

        /// <summary>显示二次确认弹窗：点「确认」执行 onConfirm，取消 / Esc 不执行。</summary>
        public void ShowConfirm(string text, Action onConfirm)
        {
            Title = "确认";
            TitleBrush = NeutralNow;
            IconBg = WarnBgNow;
            IconStroke = WarnNow;
            IconData = BangGeo;
            Message = text;
            IsConfirm = true;
            HasSecondary = false;
            SecondaryText = "";
            PrimaryText = "确认";
            _confirmAction = onConfirm;
            _secondaryAction = null;
        }

        /// <summary>
        /// 显示选择弹窗：左侧「取消」+ 次按钮 + 主按钮（主按钮在右，视觉上是被推荐的那个）。
        /// 两个按钮各自执行自己的回调，取消 / Esc 不执行任何回调。
        /// </summary>
        public void ShowChoice(string title, string text,
                               string primaryText, Action onPrimary,
                               string secondaryText, Action onSecondary)
        {
            Title = title;
            TitleBrush = NeutralNow;
            IconBg = WarnBgNow;
            IconStroke = WarnNow;
            IconData = BangGeo;
            Message = text;
            IsConfirm = true;
            HasSecondary = true;
            PrimaryText = primaryText;
            SecondaryText = secondaryText;
            _confirmAction = onPrimary;
            _secondaryAction = onSecondary;
        }

        /// <summary>「确认」/ 主按钮：先执行回调再关闭；结果类直接关闭。</summary>
        [RelayCommand]
        void Ok()
        {
            var act = _confirmAction;
            _confirmAction = null;
            _secondaryAction = null;
            _onClose();
            act?.Invoke();
        }

        /// <summary>次按钮（选择类弹窗的另一次要分支）。</summary>
        [RelayCommand]
        void Secondary()
        {
            var act = _secondaryAction;
            _confirmAction = null;
            _secondaryAction = null;
            _onClose();
            act?.Invoke();
        }

        /// <summary>「取消」/ Esc：只关闭，不执行回调。</summary>
        [RelayCommand]
        void Cancel()
        {
            _confirmAction = null;
            _secondaryAction = null;
            _onClose();
        }
    }
}
