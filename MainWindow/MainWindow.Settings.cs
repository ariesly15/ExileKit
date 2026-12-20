using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using ExileKit.Core;
using ExileKit.ViewModels;
using ExileKit.Views.CoordinateDebugger;
using ExileKit.Utils;
using static ExileKit.Utils.HotkeyUtil;
using static ExileKit.Utils.TextFormat;

namespace ExileKit
{
    public partial class MainWindow
    {
        // ================= 设置页：国服凭证 / 联赛 / 汇率 =================

        void UpdateSessState()
        {
            if (SessStateText == null) return;
            bool has = !string.IsNullOrEmpty(_cnSess);
            SessDot.Fill = new SolidColorBrush(has
                ? Color.FromRgb(0x16, 0xA3, 0x4A) : Color.FromRgb(0xD4, 0xD7, 0xDC));
            SessStateText.Foreground = new SolidColorBrush(has
                ? Color.FromRgb(0x6B, 0x72, 0x80) : Color.FromRgb(0x9A, 0xA0, 0xA6));
            SessStateText.Text = has
                ? "已保存（本机加密，长度 " + _cnSess.Length + "）"
                : "未设置：无法查询国服市集价格";
        }

        /// <summary>读取凭证输入框的值，统一走清洗：支持粘贴 <c>POESESSID=xxx</c> 或整串 Cookie。</summary>
        string CurrentSessInput() =>
            CnTrade.SanitizeSess(_sessRevealed ? TxtSess.Text : PwdSess.Password);

        /// <summary>明文 / 密文切换（同一格内两个控件互换，值互相同步）。</summary>
        void BtnSessReveal_Click(object sender, RoutedEventArgs e)
        {
            string cur = CurrentSessInput();
            _sessRevealed = !_sessRevealed;
            if (_sessRevealed)
            {
                TxtSess.Text = cur;
                TxtSess.Visibility = Visibility.Visible;
                PwdSess.Visibility = Visibility.Collapsed;
                BtnSessReveal.Content = "隐藏";
                TxtSess.Focus();
                TxtSess.CaretIndex = TxtSess.Text.Length;
            }
            else
            {
                PwdSess.Password = cur;
                PwdSess.Visibility = Visibility.Visible;
                TxtSess.Visibility = Visibility.Collapsed;
                BtnSessReveal.Content = "显示";
            }
        }

        /// <summary>展开 / 收起「获取方法」说明（折叠时不占卡片高度）。</summary>
        void BtnSessHelp_Click(object sender, RoutedEventArgs e)
        {
            bool open = SessHelpText.Visibility != Visibility.Visible;
            SessHelpText.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            // 箭头在「右指 ▸ / 下指 ▾」之间切换（换 Data 比旋转 RenderTransform 更清晰，也不会糊）
            SessHelpChevron.Data = System.Windows.Media.Geometry.Parse(
                open ? "M 1 2.5 L 4 5.5 L 7 2.5" : "M 2.5 1 L 5.5 4 L 2.5 7");
            BtnSessHelp.ToolTip = open ? "收起获取步骤" : "展开获取步骤";
        }

        /// <summary>设置页入口：打开坐标调试独立窗口；已打开则置前，避免重复开多个实例。</summary>
        void BtnCoordDebug_Click(object sender, RoutedEventArgs e)
        {
            var existing = Application.Current.Windows
                .OfType<CoordinateDebugWindow>().FirstOrDefault();
            if (existing != null)
            {
                if (existing.WindowState == WindowState.Minimized)
                    existing.WindowState = WindowState.Normal;
                existing.Activate();
                return;
            }

            // 调试窗口的开关 / 点位变化 → 宿主绘制覆盖层（从 ThreadTool 移植的接线）。
            // 组件本身不建覆盖层，只通过静态委托提供数据与通知：
            //   GetActiveBoxes → 基础通货黄框；GetZones + DrawToggleChanged → 三组网格区域。
            CoordinateDebugWindow.GetActiveBoxes = CoordinateDebugWindow.CurrentActiveBoxes;
            CoordinateDebugWindow.GetZones = CoordinateDebugWindow.CurrentZones;
            CoordinateDebugWindow.DrawToggleChanged = ApplyDebugToggleToOverlay;
            CoordinateDebugWindow.DebugStateChanged = SyncDebugBoxes;

            // 独立工具窗口：自己读 exe 同目录的 coordinate_debug.ini，不碰主工程配置。
            new CoordinateDebugWindow { Owner = this }.Show();
        }

        /// <summary>把联赛读进配置（无效值忽略）。</summary>
        void ReadQuerySettings()
        {
            if (CboLeague?.SelectedItem is string lg && !string.IsNullOrWhiteSpace(lg)) _cfgCnLeague = lg;
        }

        void BtnSaveSess_Click(object sender, RoutedEventArgs e)
        {
            _cnSess = CurrentSessInput();
            _cfgSessEnc = CnTrade.ProtectSess(_cnSess);
            // 回填规范化后的值：粘贴 "POESESSID=xxx" 或整串 Cookie 时，输入框立刻变回纯值，
            // 状态行的「长度」也不会带着 12 个多余字符，避免用户以为存错了
            if (TxtSess.Text != _cnSess) TxtSess.Text = _cnSess;
            if (PwdSess.Password != _cnSess) PwdSess.Password = _cnSess;
            ReadQuerySettings();
            SaveConfig();
            UpdateSessState();
            Log.Info($"设置已保存 · POESESSID 长度 {_cnSess.Length} · 联赛 {_cfgCnLeague} · 汇率 1神圣={_cfgDivineRate} 1换色={_cfgChromaRate}");
            ShowResult(true, string.IsNullOrEmpty(_cnSess)
                ? $"已保存设置（POESESSID 为空，暂时无法查询国服价格）。联赛「{_cfgCnLeague}」，1神圣={_cfgDivineRate:0.##}C，1换色={_cfgChromaRate:0.##}C。"
                : $"已保存：联赛「{_cfgCnLeague}」，1神圣={_cfgDivineRate:0.##}C，1换色={_cfgChromaRate:0.##}C。POESESSID 已加密存到本机 config.ini。");
        }

        void BtnClearSess_Click(object sender, RoutedEventArgs e)
        {
            ShowConfirm("清除已保存的 POESESSID？\n\n清除后「查询价格（国服）」将不可用，直到重新填写。", () =>
            {
                _cnSess = "";
                _cfgSessEnc = "";
                PwdSess.Password = "";
                TxtSess.Text = "";
                SaveConfig();
                UpdateSessState();
                Log.Info("POESESSID 已清除");
            });
        }

        async void BtnTestSess_Click(object sender, RoutedEventArgs e)
        {
            string sess = CurrentSessInput();
            if (string.IsNullOrEmpty(sess))
            {
                ShowResult(false, "请先填写 POESESSID（浏览器登录国服市集后，从 Cookie 里复制）。");
                return;
            }
            var btn = sender as Button;
            if (btn != null) btn.IsEnabled = false;
            try
            {
                string lg = (CboLeague?.SelectedItem as string) ?? _cfgCnLeague;
                Log.Info($"测试国服市集连接 · league={lg}");
                var res = await CnTrade.QueryAsync(lg, "深海鸣蛙", sess, _cfgDivineRate, _cfgChromaRate, 1);
                if (!res.Ok)
                {
                    Log.Warn("测试连接失败 · " + res.Error);
                    ShowResult(false, res.Error);
                    return;
                }
                Log.Info($"测试连接成功 · 深海鸣蛙 挂单 {res.Total} 条");
                ShowResult(true, $"连接正常：{lg} 中「深海鸣蛙」挂单 {res.Total} 条，第一页取到 {res.Listings.Count} 条。");
            }
            catch (Exception ex)
            {
                Log.Error("测试连接异常", ex);
                ShowResult(false, "测试失败：" + ex.Message);
            }
            finally { if (btn != null) btn.IsEnabled = true; }
        }

        /// <summary>拉取国服官方联赛列表填入下拉框（失败则保留本地默认值）。</summary>
        async Task LoadLeaguesAsync(bool force = false)
        {
            if (CboLeague == null || _leagueLoading) return;
            if (!force && CboLeague.Items.Count > 1) return;
            _leagueLoading = true;
            try
            {
                var list = await CnTrade.GetLeaguesAsync();
                if (list.Count == 0) list = [_cfgCnLeague, "永久"];
                // 去掉专家/无情类联赛，只保留普通模式；去重避免回退值与接口结果重叠出现两个「永久」
                list = list.Where(l => !string.IsNullOrWhiteSpace(l))
                           .Distinct()
                           .Where(l => !l.Contains("专家") && !l.Contains("无情"))
                           .ToList();
                if (list.Count == 0) list = ["永久"];
                CboLeague.Items.Clear();
                foreach (var l in list) CboLeague.Items.Add(l);
                int idx = list.IndexOf(_cfgCnLeague);
                CboLeague.SelectedIndex = idx >= 0 ? idx : 0;
                string picked = (string)CboLeague.SelectedItem;
                bool changed = !string.Equals(picked, _cfgCnLeague, StringComparison.Ordinal);
                _cfgCnLeague = picked;
                if (changed)
                {
                    SaveConfig();   // 配置联赛被过滤掉时回退到永久，需落盘避免重启回退
                    _ = RefreshCnRatesAsync();   // 联赛回退后重新查询对应区服物价
                }
                Log.Info("国服联赛列表 · " + string.Join(" / ", list));
            }
            catch (Exception ex)
            {
                Log.Warn("获取国服联赛列表失败: " + ex.Message);
                SetStatus(NoticeLevel.Warning, "国服联赛列表获取失败，沿用本地配置",
                          "重试", () => _ = LoadLeaguesAsync(force: true));
            }
            finally { _leagueLoading = false; }
        }

        void BtnReloadLeagues_Click(object sender, RoutedEventArgs e) => _ = LoadLeaguesAsync(force: true);

        void CboLeague_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_leagueLoading) return;   // 列表填充中，不当作人工修改
            if (CboLeague.SelectedItem is string lg && !string.IsNullOrWhiteSpace(lg))
            {
                bool changed = !string.Equals(lg, _cfgCnLeague, StringComparison.Ordinal);
                _cfgCnLeague = lg;
                SaveConfig();
                if (changed) _ = RefreshCnRatesAsync();   // 永久 / 赛季切换 → 重新查询汇率
            }
        }

        // ================= 设置页：国服汇率（启动与切换联赛时自动查询） =================

        int _cnRateGen;
        string _cnRateUpdatedAt = "";

        /// <summary>1 神圣石 / 1 幻色石 → 混沌石。数据源 poecurrency.top，按联赛区分永久区 / 当前赛季。</summary>
        async Task RefreshCnRatesAsync()
        {
            int gen = ++_cnRateGen;
            string league = _cfgCnLeague;
            if (RateInfoText != null) RateInfoText.Text = "正在查询汇率…";
            var sw = Stopwatch.StartNew();
            try
            {
                var res = await CnPrices.FetchRatesAsync(league);
                if (gen != _cnRateGen) return;
                sw.Stop();
                if (!res.Ok)
                {
                    Log.Warn($"国服汇率查询失败 · league={league} · {res.Error}");
                    UpdateRateUi("查询失败，沿用上次结果");
                    return;
                }
                _cfgDivineRate = res.DivineChaos;
                _cfgChromaRate = res.ChromaticChaos;
                _cnRateUpdatedAt = res.UpdatedAt;
                SaveConfig();
                UpdateRateUi();
                Log.Info($"国服汇率已更新 · league={league} · season={(res.Season.Length == 0 ? "当前赛季" : res.Season)} · " +
                         $"1神圣={res.DivineChaos:0.##}C · 1换色={res.ChromaticChaos:0.##}C · 数据时间 {res.UpdatedAt} · {sw.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                if (gen != _cnRateGen) return;
                Log.Warn("国服汇率查询异常: " + ex.Message);
                UpdateRateUi("查询失败，沿用上次结果");
            }
        }

        static string FormatRate(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>刷新设置页汇率行；note 非空时追加到悬停说明（如查询失败）。</summary>
        void UpdateRateUi(string note = "")
        {
            if (RateInfoText == null) return;
            string d = _cfgDivineRate > 0 ? FormatRate(_cfgDivineRate) : "—";
            string c = _cfgChromaRate > 0 ? FormatRate(_cfgChromaRate) : "—";
            string x = _cfgDivineRate > 0 && _cfgChromaRate > 0
                ? FormatRate(_cfgDivineRate / _cfgChromaRate) : "—";
            RateInfoText.Text = $"1 神圣 = {d} 混沌={x} 换色，1 换色 = {c} 混沌";
            string tip = "国服物价（poecurrency.top）：1 神圣石 / 1 幻色石折合多少混沌石；启动与切换联赛时自动查询";
            if (!string.IsNullOrEmpty(note)) tip += "\n" + note;
            else if (!string.IsNullOrEmpty(_cnRateUpdatedAt)) tip += "\n数据时间：" + _cnRateUpdatedAt;
            RateInfoText.ToolTip = tip;
        }

        // ================= 设置页：外观主题 =================

        /// <summary>主题下拉框的数据项：只承载展示与配置键，色块颜色随主题自身固定。</summary>
        sealed class ThemeOption
        {
            public string Id { get; init; } = "";
            public string Name { get; init; } = "";
            public string Swatch { get; init; } = "";
            public string SwatchStroke { get; init; } = "";
        }

        static readonly ThemeOption[] ThemeOptions =
        {
            new() { Id = "indigo",   Name = "靛蓝 · 专业", Swatch = "#2563EB", SwatchStroke = "#1D4ED8" },
            new() { Id = "teal",     Name = "青碧 · 沉稳", Swatch = "#0D9488", SwatchStroke = "#0F766E" },
            new() { Id = "violet",   Name = "紫罗兰 · 质感", Swatch = "#7C3AED", SwatchStroke = "#6D28D9" },
            new() { Id = "graphite", Name = "石墨 · 深色", Swatch = "#3B82F6", SwatchStroke = "#27282C" },
            new() { Id = "exile",    Name = "流放 · 余烬", Swatch = "#A9541C", SwatchStroke = "#8F4313" },
        };

        /// <summary>初始化主题下拉框并回显已保存的主题（LoadConfig 已应用画刷）。</summary>
        void InitThemeCombo()
        {
            CboTheme.ItemsSource = ThemeOptions;
            CboTheme.SelectedValuePath = "Id";
            CboTheme.SelectedValue = ThemePalette.ToConfig(ThemePalette.Current);
        }

        void CboTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CboTheme.SelectedValue is not string tag) return;
            var id = ThemePalette.FromConfig(tag);
            if (id == ThemePalette.Current) return; // 初始化回显时也会触发，跳过

            ThemePalette.Apply(id);
            WindowChrome.SetDarkTitleBar(this, ThemePalette.IsDark); // 主窗口已打开，立即同步标题栏
            // 名称列的类别染色是 VM 里的计算属性，浅/深两套画刷需逐行重发通知才会重绘
            foreach (var vm in _all) vm.RefreshTint();
            RefreshPendingUi(); // 卡片改动标记跟随新主色重算
            NoticeCenter.MarkThemeChanged();  // 通知色点浅/深两套
            NoticeBar.RefreshTheme();
            SaveConfig();
            Log.Info("外观主题已切换 · " + ThemePalette.DisplayName(id));
        }
    }
}
