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

        string CurrentSessInput() => (_sessRevealed ? TxtSess.Text : PwdSess.Password)?.Trim() ?? "";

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

        /// <summary>把联赛 / 汇率两个输入读进配置（无效值忽略）。</summary>
        void ReadQuerySettings()
        {
            if (CboLeague?.SelectedItem is string lg && !string.IsNullOrWhiteSpace(lg)) _cfgCnLeague = lg;
            if (double.TryParse(RateBox?.Text?.Trim(), out var r) && r > 0) _cfgDivineRate = r;
        }

        void BtnSaveSess_Click(object sender, RoutedEventArgs e)
        {
            _cnSess = CurrentSessInput();
            _cfgSessEnc = CnTrade.ProtectSess(_cnSess);
            ReadQuerySettings();
            SaveConfig();
            UpdateSessState();
            Log.Info($"设置已保存 · POESESSID 长度 {_cnSess.Length} · 联赛 {_cfgCnLeague} · 汇率 {_cfgDivineRate}");
            ShowResult(true, string.IsNullOrEmpty(_cnSess)
                ? $"已保存设置（POESESSID 为空，暂时无法查询国服价格）。联赛「{_cfgCnLeague}」，1D = {_cfgDivineRate:0.#}C。"
                : $"已保存：联赛「{_cfgCnLeague}」，1D = {_cfgDivineRate:0.#}C。POESESSID 已加密存到本机 config.ini。");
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
                var res = await CnTrade.QueryAsync(lg, "深海鸣蛙", sess, _cfgDivineRate, 1);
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
                if (changed) SaveConfig();   // 配置联赛被过滤掉时回退到永久，需落盘避免重启回退
                Log.Info("国服联赛列表 · " + string.Join(" / ", list));
            }
            catch (Exception ex)
            {
                Log.Warn("获取国服联赛列表失败: " + ex.Message);
                SetStatus("国服联赛列表获取失败，沿用本地配置（可点「刷新列表」重试）");
            }
            finally { _leagueLoading = false; }
        }

        void BtnReloadLeagues_Click(object sender, RoutedEventArgs e) => _ = LoadLeaguesAsync(force: true);

        void CboLeague_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_leagueLoading) return;   // 列表填充中，不当作人工修改
            if (CboLeague.SelectedItem is string lg && !string.IsNullOrWhiteSpace(lg))
            {
                _cfgCnLeague = lg;
                SaveConfig();
            }
        }

        void RateBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (double.TryParse(RateBox.Text?.Trim(), out var r) && r > 0 && Math.Abs(r - _cfgDivineRate) > 0.001)
            {
                _cfgDivineRate = r;
                SaveConfig();
            }
        }
    }
}
