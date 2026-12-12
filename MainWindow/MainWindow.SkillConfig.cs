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
        // ---------- 技能配置弹窗 ----------
        // 弹窗本体在 Views/SkillConfigDialog + ViewModels/SkillConfigVm；
        // 宿主只负责读静态技能表、实测路径、写回选中集合与收起遮罩。
        HashSet<string> SelectedSet => _configuringGroup == "spectres" ? _selectedSpectres : _selectedSkills;

        SkillConfigVm _skillConfigVm;

        void OpenSkillConfig(string groupId)
        {
            _configuringGroup = groupId;
            if (_skillMap == null)
            {
                _skillMap = PerformancePatches.LoadSkillMap(_exeDir, out var warns);
                foreach (var w in warns) Log.Warn("技能表：" + w);
            }
            var group = _skillMap.Group(groupId);
            var set = SelectedSet;
            _configItems = (group?.Items ?? []).Select(i => new SkillItemVm
            {
                Id = i.Id, Cn = i.Cn, En = i.En, PathPrefix = i.PathPrefix, Verified = i.Verified,
                Checked = set.Contains(i.Id),
            }).ToList();
            // Boss 保护只对「技能屏蔽」有意义（灵体去除不涉及 Boss 抬手提示）
            _skillConfigVm.Load(group?.Name ?? "技能配置", _configItems, _uiBossProtect, groupId == "skills");
            SkillConfigOverlay.Visibility = Visibility.Visible;
            // 静态表里的 verified 是手工标的，和当前客户端未必一致：异步用 bundle 索引实测一次，
            // 把 ✓/? 改成真实结果（找不到的项写入时本来也会跳过，这里只是提前让用户看到）。
            _ = VerifySkillPathsAsync(groupId);
        }

        /// <summary>用当前客户端 bundle 索引核对每个条目的路径是否存在，刷新弹窗里的 ✓/?。</summary>
        async Task VerifySkillPathsAsync(string groupId)
        {
            var session = _session;
            if (session == null || !session.PathsAvailable) return;
            // 轻量启动态不为此加载整份索引（几百 MB）：保留静态 verified，
            // 写回计划生成时仍会实测路径，不影响正确性。想恢复实测可点「重新检测客户端状态」。
            if (session.IsLight)
            {
                Log.Info("技能路径核对 · 启动快照模式跳过实测（写回时会自动核对）");
                return;
            }
            var items = _configItems;
            if (items.Count == 0) return;
            // 上一次核对还没跑完就又开了弹窗/换了分组：直接取消，别让两次扫描抢 CPU
            _verifyCts?.Cancel();
            var cts = new CancellationTokenSource();
            _verifyCts = cts;
            List<(SkillItemVm item, bool ok)> results;
            try
            {
                results = await Task.Run(() =>
                {
                    // 全部条目合成一次索引扫描（AnyOnly：每项只要命中一条即可，全部命中后提前结束），
                    // 原来每项各扫一遍 300 万条记录。
                    var queries = new List<PathQuery>(items.Count);
                    foreach (var it in items)
                        queries.Add(new PathQuery(it.Id,
                            Regex.Escape(it.PathPrefix).Replace(@"\*", ".*") + @".*\.(ao|aoc)$", anyOnly: true));
                    session.ScanPaths(queries, cts.Token);
                    var list = new List<(SkillItemVm item, bool ok)>(items.Count);
                    for (int i = 0; i < items.Count; i++)
                        list.Add((items[i], queries[i].Matches.Count > 0));
                    return list;
                }, cts.Token);
            }
            catch (OperationCanceledException) { Log.Info("技能路径核对 · 已取消"); return; }
            catch { return; }
            // 弹窗已关闭或已切到另一分组，丢弃这次结果
            if (_configuringGroup != groupId || !ReferenceEquals(items, _configItems)) return;
            int changed = 0, hit = 0;
            foreach (var (item, ok) in results)
            {
                if (ok) hit++;
                if (item.Verified != ok) { item.Verified = ok; changed++; }
            }
            if (changed > 0) _skillConfigVm.Refresh();
            Log.Info($"技能路径核对 · {hit}/{results.Count} 命中 · {changed} 项状态更新");
        }

        /// <summary>关闭技能弹窗时取消还在跑的路径核对，避免为已经看不到的列表白扫索引。</summary>
        void CancelSkillVerify()
        {
            try { _verifyCts?.Cancel(); } catch (ObjectDisposedException) { }
        }

        private void BtnSkillConfig_Click(object sender, RoutedEventArgs e) => OpenSkillConfig("skills");

        private void BtnSpectreConfig_Click(object sender, RoutedEventArgs e) => OpenSkillConfig("spectres");

        /// <summary>「取消」/ Esc：只收起弹窗，不写回选中集合。</summary>
        void CancelSkillConfig()
        {
            CancelSkillVerify();
            SkillConfigOverlay.Visibility = Visibility.Collapsed;
        }

        /// <summary>「确定」：把勾选写回当前分组的选中集合，并记为待应用改动。</summary>
        void ApplySkillConfig(IReadOnlyList<SkillItemVm> items, bool bossProtect)
        {
            var set = SelectedSet;
            set.Clear();
            foreach (var i in items.Where(i => i.Checked)) set.Add(i.Id);
            _uiBossProtect = bossProtect;
            CancelSkillVerify();
            SkillConfigOverlay.Visibility = Visibility.Collapsed;
            UpdateSkillCounts();
            MarkPerfChanged();
        }
    }
}
