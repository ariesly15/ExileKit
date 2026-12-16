using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace ExileKit.Utils
{
    /// <summary>主题标识。五套配色：靛蓝 / 青碧 / 紫罗兰 / 石墨深色 / 流放余烬。</summary>
    public enum ThemeId
    {
        Indigo = 0,
        Teal = 1,
        Violet = 2,
        Graphite = 3,
        Exile = 4,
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
        // 遮罩 / 加载幕 / 警示提示条：原先散落在各 XAML 里的硬编码颜色
        public const string KScrim = "ScrimBrush";
        public const string KScrimStrong = "ScrimStrongBrush";
        public const string KVeil = "VeilBrush";
        public const string KVeilHeavy = "VeilHeavyBrush";
        public const string KWarnBg = "WarnBgBrush";
        public const string KWarnStroke = "WarnStrokeBrush";
        public const string KWarnText = "WarnTextBrush";

        sealed class Palette
        {
            public string Accent, Hover, Pressed, Soft;
            public string AppBg, CardBg, CardStroke, CtrlStroke, CtrlStrokeHover;
            public string TextMain, Secondary, Muted, SurfaceAlt, LinkDeep, LinkSoft;
            public string InputBg, BtnBg, BtnBgHover, BtnBgPressed;
            public string InputBorder, InputBorderHover, InputRing, InputPlaceholder, InputDisabledBg;
            public string Scrim, ScrimStrong, Veil, VeilHeavy, WarnBg, WarnStroke, WarnText;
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
                Scrim = "#73000000", ScrimStrong = "#E6000000", Veil = "#A6FFFFFF", VeilHeavy = "#E6FFFFFF",
                WarnBg = "#FFF4E5", WarnStroke = "#F0B357", WarnText = "#8A4B08",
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
                Scrim = "#73000000", ScrimStrong = "#E6000000", Veil = "#A6FFFFFF", VeilHeavy = "#E6FFFFFF",
                WarnBg = "#FFF4E5", WarnStroke = "#F0B357", WarnText = "#8A4B08",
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
                Scrim = "#73000000", ScrimStrong = "#E6000000", Veil = "#A6FFFFFF", VeilHeavy = "#E6FFFFFF",
                WarnBg = "#FFF4E5", WarnStroke = "#F0B357", WarnText = "#8A4B08",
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
                // 深色下白色遮罩会把整窗洗白，遮罩一律换成压黑的半透明黑
                Scrim = "#99000000", ScrimStrong = "#F0000000", Veil = "#C4000000", VeilHeavy = "#F2000000",
                WarnBg = "#33260F", WarnStroke = "#8A6A2E", WarnText = "#F2C879",
            },
            // 流放余烬：取 PoE 的煤黑底 / 氧化铜 / 羊皮纸文字。
            // 主色压到 #A9541C，白字对比 5.3:1（悬停 4.8:1），主色对卡片 3.2:1；
            // 再亮一档的铜色虽然更"游戏"，但白字会掉到 4.5:1 以下，只留给链接文字用。
            [ThemeId.Exile] = new Palette
            {
                Accent = "#A9541C", Hover = "#B25B1F", Pressed = "#8F4313", Soft = "#2B1C10",
                AppBg = "#17130F", CardBg = "#211B15",
                CardStroke = "#3A2F23", CtrlStroke = "#4A3B2C", CtrlStrokeHover = "#6B5540",
                TextMain = "#E8DDC7", Secondary = "#B7A68B", Muted = "#8A7B66",
                SurfaceAlt = "#2B241B", LinkDeep = "#E8A45C", LinkSoft = "#2B1C10",
                InputBg = "#120F0C", BtnBg = "#2C241B", BtnBgHover = "#382E22", BtnBgPressed = "#46382A",
                InputBorder = "#4A3B2C", InputBorderHover = "#B8743E", InputRing = "#33A9541C",
                InputPlaceholder = "#7C6C57", InputDisabledBg = "#1B1712",
                // 深色主题一律用压黑遮罩，白幕会把煤黑底洗成灰白
                Scrim = "#A3000000", ScrimStrong = "#F0000000", Veil = "#C4000000", VeilHeavy = "#F2000000",
                WarnBg = "#352513", WarnStroke = "#9A6A2B", WarnText = "#F0C27A",
            },
        };

        public static ThemeId Current { get; private set; } = ThemeId.Indigo;

        /// <summary>当前主题是否为深色系（决定标题栏、图标等反向元素）。</summary>
        public static bool IsDark => Current == ThemeId.Graphite || Current == ThemeId.Exile;

        /// <summary>流放主题下部分语义色（魔物染色 / 通知信息色）走暖色调而非石墨的冷蓝。</summary>
        public static bool IsExile => Current == ThemeId.Exile;

        public static string ToConfig(ThemeId id) => id switch
        {
            ThemeId.Teal => "teal",
            ThemeId.Violet => "violet",
            ThemeId.Graphite => "graphite",
            ThemeId.Exile => "exile",
            _ => "indigo",
        };

        public static ThemeId FromConfig(string value) => value?.Trim().ToLowerInvariant() switch
        {
            "teal" => ThemeId.Teal,
            "violet" => ThemeId.Violet,
            "graphite" => ThemeId.Graphite,
            "exile" => ThemeId.Exile,
            _ => ThemeId.Indigo,
        };

        public static string DisplayName(ThemeId id) => id switch
        {
            ThemeId.Teal => "青碧 · 沉稳",
            ThemeId.Violet => "紫罗兰 · 质感",
            ThemeId.Graphite => "石墨 · 深色",
            ThemeId.Exile => "流放 · 余烬",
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
            Set(KScrim, p.Scrim);
            Set(KScrimStrong, p.ScrimStrong);
            Set(KVeil, p.Veil);
            Set(KVeilHeavy, p.VeilHeavy);
            Set(KWarnBg, p.WarnBg);
            Set(KWarnStroke, p.WarnStroke);
            Set(KWarnText, p.WarnText);

            System.Diagnostics.Debug.WriteLine($"[theme] applied {id}");
        }
    }
}
