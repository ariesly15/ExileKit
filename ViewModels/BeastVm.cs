using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using ExileKit.Core;

namespace ExileKit.ViewModels
{
    /// <summary>列表行视图模型。</summary>
    public class BeastVm : INotifyPropertyChanged
    {
        public BeastRow Source;
        public event PropertyChangedEventHandler PropertyChanged;

        // ---------- 名称列头「显示选项」：三个开关（运行时状态由 config.ini 回显） ----------
        /// <summary>是否在列表里显示魔物园初子（默认关闭：这 4 个不会在刷图出现）。</summary>
        public static bool ShowFirstBorn;
        /// <summary>是否显示英文名（默认打开 = 保持原状）。</summary>
        public static bool ShowNameEn = true;
        /// <summary>是否启用名称 cell 悬停用途浮层（默认打开 = 保持原状）。</summary>
        public static bool ShowUse = true;

        /// <summary>魔物园初子：通过魔物园击杀获得，不会在刷图出现。</summary>
        static readonly HashSet<string> FirstBornIds = new(StringComparer.OrdinalIgnoreCase)
        {
            "Metadata/Monsters/LeagueBestiary/TigerBestiarySpiritBoss",
            "Metadata/Monsters/LeagueBestiary/SpiderPlatedBestiarySpiritBossMine",
            "Metadata/Monsters/LeagueBestiary/NessaCrabBestiarySpiritBoss",
            "Metadata/Monsters/LeagueBestiary/MarakethBirdSpiritBoss",
        };
        /// <summary>按客户端行自带的完整 Metadata 路径判定，不依赖资料库贪心匹配。
        /// 注意 MarakethBirdSpiritBoss 不含 "BestiarySpiritBoss"，兜底只能用 "SpiritBoss"。</summary>
        public static bool IsFirstBornId(string monsterId) =>
            !string.IsNullOrEmpty(monsterId) &&
            (FirstBornIds.Contains(monsterId) ||
             (monsterId.StartsWith("Metadata/Monsters/LeagueBestiary/", StringComparison.OrdinalIgnoreCase) &&
              monsterId.IndexOf("SpiritBoss", StringComparison.OrdinalIgnoreCase) >= 0));

        // 名称底色带透明度：叠在白色行上更浅；行悬停（淡蓝）时能透出来，整行反馈一致
        static readonly Brush RedTint = new SolidColorBrush(Color.FromArgb(0x96, 0xFC, 0xEC, 0xEA)); // 红 → 极浅红
        static readonly Brush YellowTint = new SolidColorBrush(Color.FromArgb(0x96, 0xFA, 0xF5, 0xE0)); // 黄 → 淡黄
        static readonly Brush GrayTint = new SolidColorBrush(Color.FromArgb(0x96, 0xF4, 0xF5, 0xF8));  // 普通 → 灰
        static readonly Brush FirstBornTint = new SolidColorBrush(Color.FromArgb(0x96, 0xE6, 0xF1, 0xFB)); // 初子 → 淡蓝

        // 深色主题专用：淡色叠在深底上会变成刺眼的灰白，改用同色相的暗调，
        // 透明度略降以免暗底上完全糊成一片
        static readonly Brush RedTintDark = new SolidColorBrush(Color.FromArgb(0x8C, 0x5C, 0x2A, 0x26));
        static readonly Brush YellowTintDark = new SolidColorBrush(Color.FromArgb(0x8C, 0x5A, 0x4A, 0x1C));
        static readonly Brush GrayTintDark = new SolidColorBrush(Color.FromArgb(0x8C, 0x2A, 0x2D, 0x36));
        static readonly Brush FirstBornTintDark = new SolidColorBrush(Color.FromArgb(0x8C, 0x1E, 0x34, 0x55));

        // 流放主题专用：石墨那套蓝灰底在煤黑底上会泛冷，整套换成暖棕/血红/焦黄
        static readonly Brush RedTintExile = new SolidColorBrush(Color.FromArgb(0x8C, 0x6B, 0x2E, 0x25));
        static readonly Brush YellowTintExile = new SolidColorBrush(Color.FromArgb(0x8C, 0x66, 0x50, 0x1E));
        static readonly Brush GrayTintExile = new SolidColorBrush(Color.FromArgb(0x8C, 0x32, 0x2A, 0x20));
        static readonly Brush FirstBornTintExile = new SolidColorBrush(Color.FromArgb(0x8C, 0x24, 0x40, 0x45));

        public string TypeLabel => Source.TypeLabel;
        public bool IsFirstBorn => IsFirstBornId(Source.MonsterId);
        /// <summary>初子行名称右侧的小标签。</summary>
        public Visibility FirstBornTag => IsFirstBorn ? Visibility.Visible : Visibility.Collapsed;
        /// <summary>名称单元格背景：初子→淡蓝，红→浅红，黄→淡黄，普通→灰。
        /// 浅色/深色主题各一套，深色下用暗调避免整列发白。</summary>
        public Brush TintBrush => Utils.ThemePalette.IsExile
            ? (IsFirstBorn ? FirstBornTintExile : Source.BeastType == "red" ? RedTintExile :
               Source.BeastType == "yellow" ? YellowTintExile : GrayTintExile)
            : Utils.ThemePalette.IsDark
                ? (IsFirstBorn ? FirstBornTintDark : Source.BeastType == "red" ? RedTintDark :
                   Source.BeastType == "yellow" ? YellowTintDark : GrayTintDark)
                : (IsFirstBorn ? FirstBornTint : Source.BeastType == "red" ? RedTint :
                   Source.BeastType == "yellow" ? YellowTint : GrayTint);

        /// <summary>主题切换后只重发染色通知，避免逐行整表刷新带来的多余重排。</summary>
        public void RefreshTint() =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TintBrush)));
        public string Name => Source.Name;
        public string NameEn => Source.NameEn;
        public string FullName => string.IsNullOrEmpty(Source.MonsterId)
            ? Source.Name : Source.Name + "\n" + Source.MonsterId;
        public Visibility HasNameEn => (!ShowNameEn || string.IsNullOrEmpty(Source.NameEn))
            ? Visibility.Collapsed : Visibility.Visible;
        public string UseText => Source.Use;
        public Visibility HasUse => string.IsNullOrEmpty(Source.Use)
            ? Visibility.Collapsed : Visibility.Visible;
        public string PriceText => Source.HasPrice ? Source.PriceDisplay : "";
        public double PriceChaos => Source.HasPrice ? Source.PriceChaos : double.PositiveInfinity;
        /// <summary>价格单元格悬停说明：挂单数 + 来源联赛。</summary>
        public string PriceTooltip => Source.HasPrice
            ? $"{Source.PriceDisplay} · {Source.PriceListings} 条挂单 · poe.ninja（{(string.IsNullOrEmpty(Source.PriceLeague) ? "国际服" : Source.PriceLeague)}）"
            : "暂无行情（点列头刷新图标获取）";
        public int RowIndex => Source.Row;

        bool _usePopupOpen;
        /// <summary>用途弹层是否打开（点 info 图标切换，点外部自动关闭）。</summary>
        public bool UsePopupOpen
        {
            get => _usePopupOpen;
            set
            {
                if (_usePopupOpen == value) return;
                _usePopupOpen = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UsePopupOpen)));
            }
        }

        public bool Shown
        {
            get => Source.Shown;
            set
            {
                if (Source.Shown == value) return;
                Source.Shown = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Shown)));
                ShownChanged?.Invoke(); // 通知窗口重算待应用计数
            }
        }

        /// <summary>任一行「显示」勾选变化（勾/取消勾/双击/批量切换都会触发）。</summary>
        public static event Action ShownChanged;

        public void Refresh()
        {
            foreach (var p in new[] { nameof(TintBrush), nameof(Name), nameof(NameEn),
                     nameof(FullName), nameof(HasNameEn), nameof(UseText), nameof(HasUse),
                     nameof(PriceText), nameof(PriceTooltip), nameof(Shown) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
        }
    }
}
