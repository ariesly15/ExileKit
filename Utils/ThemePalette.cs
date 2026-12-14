using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace ExileKit.Utils
{
    /// <summary>主题标识。四套配色：靛蓝 / 青碧 / 紫罗兰 / 石墨深色。</summary>
    public enum ThemeId
    {
        Indigo = 0,
        Teal = 1,
        Violet = 2,
        Graphite = 3,
    }

    /// <summary>
    /// 运行时换肤引擎。所有主题相关颜色都由 ResourceDictionary 里的语义画刷承载，
    /// XAML 通过 DynamicResource 引用；Apply 替换画刷对象后，全部已创建/待创建控件即时更新。
    /// 语义色（涨跌提示、失败/注意标记、风险弹窗）不在此列，保持固定含义。
    /// </summary>
    public static class ThemePalette
    {
        public const string ThemeKeyConfig = "theme";

        // 语义画刷键名：与 UiKit.xaml 中的 SolidColorBrush x:Key 一一对应
        public const string KAccent = "AccentBrush";
        public const string KAccentHover = "AccentHover";
        public const string KAccentPressed = "AccentPressed";
        public const string KAccentSoft = "AccentSoftBrush";
        public const string KAppBg = "AppBgBrush";
        public const string KCardBg = "CardBgBrush";
        public const string KCardStroke = "CardStroke";
        public const string KCtrlStroke = "CtrlStroke";
        public const string KCtrlStrokeHover = "CtrlStrokeHover";
        public const string KTextMain = "TextMain";
        public const string KSecondaryText = "SecondaryText";
        public const string KMutedText = "MutedText";
        public const string KSurfaceAlt = "SurfaceAltBrush";
        public const string KLinkDeep = "LinkDeepBrush";
        public const string KLinkSoft = "LinkSoftBrush";
        public const string KInputBg = "InputBgBrush";
        public const string KBtnBg = "BtnBgBrush";
        public const string KBtnBgHover = "BtnBgHoverBrush";
        public const string KBtnBgPressed = "BtnBgPressedBrush";
        // Ant Design 输入框：常规描边 / 悬停描边 / 聚焦光晕 / 占位文字 / 禁用底
        public const string KInputBorder = "InputBorderBrush";
        public const string KInputBorderHover = "InputBorderHoverBrush";
        public const string KInputRing = "InputRingBrush";
        public const string KInputPlaceholder = "InputPlaceholderBrush";
        public const string KInputDisabledBg = "InputDisabledBgBrush";

        sealed class Palette
        {
            public string Accent, Hover, Pressed, Soft;
            public string AppBg, CardBg, CardStroke, CtrlStroke, CtrlStrokeHover;
            public string TextMain, Secondary, Muted, SurfaceAlt, LinkDeep, LinkSoft;
            public string InputBg, BtnBg, BtnBgHover, BtnBgPressed;
            public string InputBorder, InputBorderHover, InputRing, InputPlaceholder, InputDisabledBg;
        }

        static readonly Dictionary<ThemeId, Palette> Palettes = new()
        {
            [ThemeId.Indigo] = new Palette
            {
                Accent = "#2563EB", Hover = "#1D4ED8", Pressed = "#1E40AF", Soft = "#EFF6FF",
                AppBg = "#F5F7FA", CardBg = "#FFFFFF",
                CardStroke = "#E2E8F0", CtrlStroke = "#CBD5E1", CtrlStrokeHover = "#94A3B8",
                TextMain = "#1F2937", Secondary = "#6B7280", Muted = "#9AA0A6",
                SurfaceAlt = "#F7F8FA", LinkDeep = "#2563EB", LinkSoft = "#EFF6FF",
                InputBg = "#FFFFFF", BtnBg = "#FFFFFF", BtnBgHover = "#F7F8FA", BtnBgPressed = "#EDEFF3",
                InputBorder = "#D9D9D9", InputBorderHover = "#7BA5F5", InputRing = "#1F2563EB",
                InputPlaceholder = "#BFBFBF", InputDisabledBg = "#F5F5F5",
            },
            [ThemeId.Teal] = new Palette
            {
                Accent = "#0D9488", Hover = "#0F766E", Pressed = "#115E59", Soft = "#F0FDFA",
                AppBg = "#F4F8F7", CardBg = "#FFFFFF",
                CardStroke = "#D6E5E1", CtrlStroke = "#C5D9D4", CtrlStrokeHover = "#8FB8B0",
                TextMain = "#1F2937", Secondary = "#6B7280", Muted = "#9AA0A6",
                SurfaceAlt = "#F4F8F7", LinkDeep = "#0F766E", LinkSoft = "#F0FDFA",
                InputBg = "#FFFFFF", BtnBg = "#FFFFFF", BtnBgHover = "#F2F7F6", BtnBgPressed = "#E8F1EF",
                InputBorder = "#D9D9D9", InputBorderHover = "#5FBFB5", InputRing = "#1F0D9488",
                InputPlaceholder = "#BFBFBF", InputDisabledBg = "#F4F6F6",
            },
            [ThemeId.Violet] = new Palette
            {
                Accent = "#7C3AED", Hover = "#6D28D9", Pressed = "#5B21B6", Soft = "#F5F3FF",
                AppBg = "#F7F6FA", CardBg = "#FFFFFF",
                CardStroke = "#E4DDF2", CtrlStroke = "#D6CBE8", CtrlStrokeHover = "#A991D1",
                TextMain = "#1F2937", Secondary = "#6B7280", Muted = "#9AA0A6",
                SurfaceAlt = "#F7F6FA", LinkDeep = "#7C3AED", LinkSoft = "#F5F3FF",
                InputBg = "#FFFFFF", BtnBg = "#FFFFFF", BtnBgHover = "#F7F5FC", BtnBgPressed = "#EFEBF8",
                InputBorder = "#D9D9D9", InputBorderHover = "#B18CF6", InputRing = "#1F7C3AED",
                InputPlaceholder = "#BFBFBF", InputDisabledBg = "#F6F5F9",
            },
            // 石墨深色：以「层级靠明度差、不靠描边」为原则重排
            // AppBg < InputBg < CardBg < BtnBg < SurfaceAlt，形成压深-卡片-控件的三级层次
            [ThemeId.Graphite] = new Palette
            {
                Accent = "#4A8AF7", Hover = "#6BA0F8", Pressed = "#3A78DC", Soft = "#1E2E4A",
                AppBg = "#151619", CardBg = "#1C1D22",
                CardStroke = "#2A2C34", CtrlStroke = "#383B45", CtrlStrokeHover = "#4C5060",
                TextMain = "#E9EBEF", Secondary = "#9BA2B0", Muted = "#6C7280",
                SurfaceAlt = "#262832", LinkDeep = "#6BA6FF", LinkSoft = "#1E2E4A",
                InputBg = "#111216", BtnBg = "#232530", BtnBgHover = "#2C2F3B", BtnBgPressed = "#343748",
                // 深色下描边只比卡片略亮一点，靠光晕（20% 主色）承担聚焦反馈
                InputBorder = "#3A3D44", InputBorderHover = "#7FAEFB", InputRing = "#334A8AF7",
                InputPlaceholder = "#5F6572", InputDisabledBg = "#191A1E",
            },
        };

        public static ThemeId Current { get; private set; } = ThemeId.Indigo;

        /// <summary>当前主题是否为深色系（决定标题栏、图标等反向元素）。</summary>
        public static bool IsDark => Current == ThemeId.Graphite;

        public static string ToConfig(ThemeId id) => id switch
        {
            ThemeId.Teal => "teal",
            ThemeId.Violet => "violet",
            ThemeId.Graphite => "graphite",
            _ => "indigo",
        };

        public static ThemeId FromConfig(string value) => value?.Trim().ToLowerInvariant() switch
        {
            "teal" => ThemeId.Teal,
            "violet" => ThemeId.Violet,
            "graphite" => ThemeId.Graphite,
            _ => ThemeId.Indigo,
        };

        public static string DisplayName(ThemeId id) => id switch
        {
            ThemeId.Teal => "青碧 · 沉稳",
            ThemeId.Violet => "紫罗兰 · 质感",
            ThemeId.Graphite => "石墨 · 深色",
            _ => "靛蓝 · 专业",
        };

        /// <summary>替换指定画刷对象；DynamicResource 会在下一次解析时取到新值。</summary>
        static void Set(string key, string hex)
        {
            var res = Application.Current?.Resources;
            if (res == null) return;
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            res[key] = brush;
        }

        public static void Apply(ThemeId id)
        {
            if (!Palettes.TryGetValue(id, out var p)) return;
            Current = id;

            Set(KAccent, p.Accent);
            Set(KAccentHover, p.Hover);
            Set(KAccentPressed, p.Pressed);
            Set(KAccentSoft, p.Soft);
            Set(KAppBg, p.AppBg);
            Set(KCardBg, p.CardBg);
            Set(KCardStroke, p.CardStroke);
            Set(KCtrlStroke, p.CtrlStroke);
            Set(KCtrlStrokeHover, p.CtrlStrokeHover);
            Set(KTextMain, p.TextMain);
            Set(KSecondaryText, p.Secondary);
            Set(KMutedText, p.Muted);
            Set(KSurfaceAlt, p.SurfaceAlt);
            Set(KLinkDeep, p.LinkDeep);
            Set(KLinkSoft, p.LinkSoft);
            Set(KInputBg, p.InputBg);
            Set(KBtnBg, p.BtnBg);
            Set(KBtnBgHover, p.BtnBgHover);
            Set(KBtnBgPressed, p.BtnBgPressed);
            Set(KInputBorder, p.InputBorder);
            Set(KInputBorderHover, p.InputBorderHover);
            Set(KInputRing, p.InputRing);
            Set(KInputPlaceholder, p.InputPlaceholder);
            Set(KInputDisabledBg, p.InputDisabledBg);

            System.Diagnostics.Debug.WriteLine($"[theme] applied {id}");
        }
    }
}
