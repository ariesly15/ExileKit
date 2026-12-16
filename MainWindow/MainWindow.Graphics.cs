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
using ExileKit.Controls;
using ExileKit.ViewModels;
using ExileKit.Utils;
using static ExileKit.Utils.HotkeyUtil;
using static ExileKit.Utils.TextFormat;

namespace ExileKit
{
    public partial class MainWindow
    {
        private void TglParticle_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingPerf) return;
            if (TglParticle.IsChecked == true)
            {
                // 关闭状态下打开、且没有任何已选档位（没读到默认值）→ 默认选中第一项
                if (ChipParticleLight.IsChecked != true && ChipParticleHeavy.IsChecked != true && ChipParticleAll.IsChecked != true)
                {
                    _loadingPerf = true;
                    ChipParticleLight.IsChecked = true;
                    _loadingPerf = false;
                }
                _uiParticleLevel = ChipParticleLight.IsChecked == true ? 1 : ChipParticleHeavy.IsChecked == true ? 2 : 3;
            }
            else _uiParticleLevel = 0;
            UpdateParticleRow(); MarkPerfChanged();
        }

        private void ChipParticle_Checked(object sender, RoutedEventArgs e)
        {
            if (_loadingPerf) return;
            if (int.TryParse((sender as RadioButton)?.Tag as string, out var v)) _uiParticleLevel = v;
            _uiParticleLevel = Math.Max(1, _uiParticleLevel);
            MarkPerfChanged();
        }

        private void TglMud_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingPerf) return;
            if (TglMud.IsChecked == true)
            {
                // 关闭状态下打开、且没有任何已选档位（没读到默认值）→ 默认选中第一项
                if (ChipMudLow.IsChecked != true && ChipMudMedium.IsChecked != true && ChipMudHigh.IsChecked != true)
                {
                    _loadingPerf = true;
                    ChipMudLow.IsChecked = true;
                    _loadingPerf = false;
                }
                _uiMudLevel = ChipMudLow.IsChecked == true ? 1 : ChipMudMedium.IsChecked == true ? 2 : 3;
            }
            else _uiMudLevel = 0;
            UpdateMudRow(); MarkPerfChanged();
        }

        private void ChipMud_Checked(object sender, RoutedEventArgs e)
        {
            if (_loadingPerf) return;
            if (int.TryParse((sender as RadioButton)?.Tag as string, out var v)) _uiMudLevel = v;
            _uiMudLevel = Math.Max(1, _uiMudLevel);
            MarkPerfChanged();
        }

        private void TglNoCorpse_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingPerf) return;
            _uiNoCorpse = TglNoCorpse.IsChecked == true; MarkPerfChanged();
        }

        private void TglSkillBlock_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingPerf) return;
            _uiSkillBlock = TglSkillBlock.IsChecked == true; MarkPerfChanged();
        }

        private void TglSpectreBlock_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingPerf) return;
            _uiSpectre = TglSpectreBlock.IsChecked == true; MarkPerfChanged();
        }

        // 魔物显示总开关：关闭 = 客户端全部魔物恢复显示（还原），打开 = 按配置弹窗里的清单隐藏。
        // 开关关着时改清单不产生任何补丁（与技能 / 灵体一致），不应让顶部出现「应用」按钮。
        private void TglBeastShow_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingPerf) return;
            _uiBeastShow = TglBeastShow.IsChecked == true;
            UpdateBeastCountText();
            MarkPerfChanged();
        }

        /// <summary>卡片副标题：当前清单里选了多少个魔物要隐藏。
        /// 开关关着时文案改口径——那只是「待隐藏的勾选」，客户端尚未改动，否则容易被读成「已生效」。</summary>
        void UpdateBeastCountText()
        {
            if (BeastCountText == null) return;
            int hidden = _session == null ? 0
                : _session.Rows.Count(r => r.BeastType == "red" && !r.Shown);   // 只有红兽行可写回
            BeastCountText.Text = hidden > 0
                ? (_uiBeastShow
                    ? $"清单已隐藏 {hidden} 个魔物 · 其余全部显示"
                    : $"清单已选 {hidden} 个魔物待隐藏 · 开关未开启，尚未写入客户端")
                : "按清单隐藏指定魔物，保留要抓的";
        }

        /// <summary>回显魔物开关。只影响开关外观，不参与待应用判定（判定看客户端实际状态）。</summary>
        void EchoBeastUi()
        {
            _uiBeastShow = _manBeastShow;
            _loadingPerf = true;
            if (TglBeastShow != null) TglBeastShow.IsChecked = _uiBeastShow;
            _loadingPerf = false;
            UpdateBeastCountText();
        }

        /// <summary>
        /// 芯片区展开/收起：动画宿主 Border 的高度与透明度，不动 GridLength
        /// （GridLength 没有可直接用的 AnimationTimeline，自定义 Timeline 风险更高）。
        /// 目标态记在 Tag 里，重复调用不会打断正在跑的动画。
        /// </summary>
        void SetRowExpanded(Border row, bool expand)
        {
            if (row == null) return;
            if (row.Tag is bool want && want == expand) return;
            if (!expand && row.Visibility != Visibility.Visible) { row.Tag = false; return; }
            row.Tag = expand;

            const int dur = 180;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            row.BeginAnimation(UIElement.OpacityProperty, null);

            if (expand)
            {
                row.BeginAnimation(FrameworkElement.HeightProperty, null);
                row.Visibility = Visibility.Visible;
                row.Height = double.NaN;   // 先按内容量一次真实高度
                row.UpdateLayout();
                double to = row.ActualHeight;
                row.Height = 0;
                row.Opacity = 0;
                var grow = new DoubleAnimation(0, to, TimeSpan.FromMilliseconds(dur)) { EasingFunction = ease };
                grow.Completed += (s, e) =>
                {
                    row.BeginAnimation(FrameworkElement.HeightProperty, null);
                    row.Height = double.NaN;
                };
                row.BeginAnimation(FrameworkElement.HeightProperty, grow);
                row.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(dur)));
            }
            else
            {
                double from = row.ActualHeight;
                row.BeginAnimation(FrameworkElement.HeightProperty, null);
                row.Height = from;
                var shrink = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(dur)) { EasingFunction = ease };
                shrink.Completed += (s, e) =>
                {
                    row.BeginAnimation(FrameworkElement.HeightProperty, null);
                    row.BeginAnimation(UIElement.OpacityProperty, null);
                    row.Height = 0;
                    row.Opacity = 1;
                    row.Visibility = Visibility.Collapsed;
                };
                row.BeginAnimation(FrameworkElement.HeightProperty, shrink);
                row.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(dur)));
            }
        }

        void UpdateParticleRow() => SetRowExpanded(ParticleRow, _uiParticleLevel > 0);

        void UpdateMudRow() => SetRowExpanded(MudRow, _uiMudLevel > 0);

        void UpdateViewDistRow() => SetRowExpanded(ViewDistRow, _uiViewOn);

        void UpdateMinimapColorRow() => SetRowExpanded(MinimapColorRow, _uiMinimap);

        void UpdateSkillCounts()
        {
            if (SkillCountText != null)
                SkillCountText.Text = _selectedSkills.Count > 0
                    ? $"已选 {_selectedSkills.Count} 项 · 屏蔽指定技能的特效"
                    : "屏蔽指定技能的特效，保留 Boss 提示";
            if (SpectreCountText != null)
                SpectreCountText.Text = _selectedSpectres.Count > 0
                    ? $"已选 {_selectedSpectres.Count} 项 · 去除灵体技能特效"
                    : "去除指定灵体的技能特效";
        }

        // ---------- 开关 / 芯片 ----------
        private void TglMinimap_Changed(object sender, RoutedEventArgs e)
        {
            if (TglMinimap == null || TglFog == null || _updatingFog) return; // _updatingFog=回显中
            _uiMinimap = TglMinimap.IsChecked == true;
            UpdateMinimapColorRow(); // 关闭开关时收起迷雾颜色选项行
            if (_uiMinimap)
            {
                // 关闭状态下打开、且没有任何颜色选中（没读到默认值）→ 默认选中第一项（白）
                if (!_updatingColor &&
                    ChipColorWhite.IsChecked != true && ChipColorPurple.IsChecked != true &&
                    ChipColorPink.IsChecked != true && ChipColorOrange.IsChecked != true &&
                    ChipColorBlue.IsChecked != true)
                {
                    ChipColorWhite.IsChecked = true; // 触发 ChipMinimapColor_Checked → 保存配置 + 刷新待应用
                }
                // 开启小地图全开时自动打开去雾（不锁定，用户仍可自由开关）
                if (!_uiFog)
                {
                    _uiFog = true;
                    TglFog.IsChecked = true; // 触发 TglFog_Changed → 刷新待应用
                    return;
                }
            }
            RefreshPendingUi();
        }

        private void TglFog_Changed(object sender, RoutedEventArgs e)
        {
            if (TglFog == null || _updatingFog) return;
            _uiFog = TglFog.IsChecked == true;
            RefreshPendingUi();
        }

        private void TglViewDist_Changed(object sender, RoutedEventArgs e)
        {
            if (_updatingView) return;
            _uiViewOn = TglViewDist.IsChecked == true;
            if (_uiViewOn)
            {
                // 关闭状态下打开、且没有已读档位（<=0）→ 默认选中第一项（×2）
                if (_uiViewDist <= 0) _uiViewDist = 2;
                _updatingView = true;
                foreach (var rb in new[] { ChipVd2, ChipVd3, ChipVd4, ChipVd5 })
                    rb.IsChecked = int.TryParse(rb.Tag as string, out var v) && v == _uiViewDist;
                _updatingView = false;
            }
            else
            {
                // 关闭 = 默认（不改动客户端）
                _uiViewDist = 0;
            }
            UpdateViewDistRow();
            if (_session != null) RefreshPendingUi();
        }

        private void ChipViewDist_Checked(object sender, RoutedEventArgs e)
        {
            if (_updatingView) return;
            if (sender is RadioButton rb && int.TryParse(rb.Tag as string, out var v) && v >= 2 && v <= 5)
            {
                _uiViewDist = v;
                _uiViewOn = true;   // 选档位即视为开启
                if (TglViewDist.IsChecked != true)
                {
                    _updatingView = true;
                    TglViewDist.IsChecked = true;
                    _updatingView = false;
                }
                UpdateViewDistRow();
                if (_session != null) RefreshPendingUi();
            }
        }

        private void ChipMinimapColor_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is not RadioButton rb || rb.Tag is not string id) return;
            _uiMinimapColor = Patches.ColorById(id).Id;
            _cfgMinimapColor = _uiMinimapColor;
            if (_updatingColor) return; // 回显阶段：仅更新状态，不保存/不算待应用
            SaveConfigDeferred();
            if (_session != null) RefreshPendingUi();
        }

        // ---------- 状态检测 / 回显 ----------
        /// <summary>并行启动无窗口检测子进程。主进程自身解析索引的同时，子进程完成
        /// env/aff 枚举与补丁状态判定；子进程退出后其 LOH 段随进程销毁，主进程不再
        /// 经历 1466 次文件提取与堆段扩张。任何失败返回 null，回退进程内检测。</summary>
        ProcessStartInfo MakeProbePsi(string fileName, string dll, string[] args)
        {
            var psi = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = _exeDir,
            };
            if (dll != null) psi.ArgumentList.Add(dll);
            foreach (var a in args) psi.ArgumentList.Add(a);
            return psi;
        }

        async Task<PatchStateResult> WaitProbe(ProcessStartInfo psi, string outPath)
        {
            using var p = Process.Start(psi);
            if (p == null) return null;
            var exitTask = p.WaitForExitAsync();
            if (await Task.WhenAny(exitTask, Task.Delay(30000)) != exitTask)
            {
                try { p.Kill(true); } catch { }
                return null;
            }
            await exitTask;
            if (!File.Exists(outPath)) return null;
            string text = await File.ReadAllTextAsync(outPath);
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            try { File.Delete(outPath); } catch { }
            if (p.ExitCode != 0) return null;
            return JsonSerializer.Deserialize<PatchStateResult>(text);
        }

        async Task<PatchStateResult> StartPatchStateProbeAsync(string gameDir, string color)
        {
            string outPath = Path.Combine(Path.GetTempPath(),
                $"exilekit_probe_{Guid.NewGuid():N}.json");
            string[] args = { PatchStateProbe.Arg, gameDir, outPath,
                              string.IsNullOrEmpty(color) ? "purple" : color };
            // 1) apphost：用户双击 exe 时主进程已提权，子进程继承令牌，直接可用。
            try
            {
                string exe = Path.Combine(_exeDir, "ExileKit.exe");
                if (File.Exists(exe))
                {
                    var r = await WaitProbe(MakeProbePsi(exe, null, args), outPath);
                    if (r != null && r.Ok) return r;
                }
            }
            catch (Exception ex) { Log.Warn("apphost 检测子进程不可用：" + ex.Message); }

            // 2) 未提权环境下 apphost 的 requireAdministrator 清单会被 CreateProcess 拒绝；
            //    退回 dotnet 宿主运行同一 dll（dotnet.exe 无提权清单），A 仍然生效。
            try
            {
                string dll = Path.Combine(_exeDir, "ExileKit.dll");
                if (File.Exists(dll))
                {
                    var r = await WaitProbe(MakeProbePsi("dotnet", dll, args), outPath);
                    if (r != null && r.Ok) return r;
                }
            }
            catch (Exception ex) { Log.Warn("dotnet 宿主检测子进程不可用：" + ex.Message); }

            try { File.Delete(outPath); } catch { }
            Log.Warn("检测子进程均未成功，回退进程内检测");
            return null;
        }

        async Task InitPatchStateAsync(string gameDir, Task<PatchStateResult> probeTask)
        {
            PatchStateResult probe = null;
            try { if (probeTask != null) probe = await probeTask; }
            catch (Exception ex) { Log.Warn("等待状态检测子进程失败：" + ex.Message); }

            // 版本基线：目录相同但客户端 index 指纹变了（游戏更新），旧纯净内容必须作废，
            // 否则关闭补丁时会把上一版客户端的文件写进新版。子进程已顺带算出指纹，省一次 78MB 读盘。
            string fp = probe != null && probe.Ok && !string.IsNullOrEmpty(probe.Fingerprint)
                ? probe.Fingerprint : null;
            if (fp == null)
            {
                try { fp = _session.IndexFingerprint(); }
                catch (Exception ex) { Log.Warn("读取客户端索引指纹失败：" + ex.Message); }
            }
            _currentIndexHash = fp;   // 供启动快照与补丁清单指纹校验复用
            InitStoreBaseline(gameDir, fp);

            if (probe != null && probe.Ok)
            {
                _envFiles = probe.EnvFiles ?? new List<string>();
                _affFiles = probe.AffFiles ?? new List<string>();
                _diskMinimap = probe.Minimap;
                _diskFog = probe.Fog;
                _diskViewOn = probe.ViewOn;
                _diskViewMult = probe.ViewMult;
                _diskViewRaw = probe.ViewRaw;
                _diskMinimapColor = probe.MinimapColor ?? _uiMinimapColor;
                _minimapNeedsRepair = probe.NeedsMinimapRepair;
                if (!probe.PathsAvailable)
                    Log.Warn("索引路径段解析失败，画面增强功能不可用");
                foreach (var w in probe.Warnings ?? new List<string>()) Log.Warn(w);
                Log.Info($"补丁状态检测（子进程 {probe.ElapsedMs}ms） · 小地图={_diskMinimap}({_diskMinimapColor})" +
                         $" · 去雾={_diskFog} · 视距={(_diskViewOn ? "×" + _diskViewRaw.ToString("0.##") : "关")}");
            }
            else
            {
                // 子进程不可用/失败：保留原来的进程内检测路径（此时 B 的按 chunk 解压仍生效）。
                if (probe != null) Log.Warn("子进程状态检测未成功：" + probe.Error);
                try
                {
                    if (_session.PathsAvailable)
                    {
                        // 分组版：同 bundle 文件连续，2 槽缓存命中。B 之后缓存的是压缩态
                        // BundleFile（约 18MB），每文件只解压覆盖它的 chunk，不再整包 448MB。
                        // 两个模式合成一次索引扫描（原来各扫一遍 300 万条记录）。
                        var both = await Task.Run(() => _session.FindFilesGroupedMulti(
                            new[] { Patches.PatEnv, Patches.PatAffliction }));
                        _envFiles = both[0];
                        _affFiles = both[1];
                    }
                    else
                    {
                        Log.Warn("索引路径段解析失败，画面增强功能不可用");
                        _envFiles.Clear();
                        _affFiles.Clear();
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("画面增强文件枚举失败", ex);
                }
                await DetectPatchStatesAsync();
            }
            EchoPatchUi();
            RefreshPendingUi();
            // 索引解析期（路径段解压）会留下几份百 MB 级临时大数组；后台做一次 LOH
            // 压缩 GC 即可。子进程方案下主进程已无 GB 级解压垃圾，不再需要反复压缩
            // （实测多次压缩反而让 GC 多提交段）。
            _ = Task.Run(() =>
            {
                _session?.ClearAllExtractCaches();
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                    System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
            });
        }

        async Task DetectPatchStatesAsync()
        {
            try
            {
                // 后台线程只碰本地副本：_session 可能被 UI 线程换掉，_uiMinimapColor / _envFiles
                // 可能被它改；往回写字段（_minimapNeedsRepair / _diskViewRaw）更糟——UI 线程
                // 会在 ComputeCardPending 里读到半更新的状态。全部经返回值带回 UI 线程再赋值。
                var session = _session;
                string colorCfg = _uiMinimapColor;
                var envFiles = _envFiles;
                var (mm, fog, vOn, vMult, vRaw, colorId, needsRepair) = await Task.Run(() =>
                {
                    bool mmLocal = false, fogLocal = false, vOnLocal = false;
                    bool repair = false;
                    int vMultLocal = 3;
                    double vRawLocal = 3;
                    string color = colorCfg;
                    if (session.PathsAvailable)
                    {
                        var mini = Patches.Find(Patches.All(3), Patches.IdMinimap);
                        // 三个模式合成一次索引扫描（原来各扫一遍 300 万条记录）；
                        // 按 (bundle, offset) 分组返回，逐文件解压时同包连续，缓存命中更好。
                        var scans = session.FindFilesGroupedMulti(new[]
                        {
                            Patches.PatMinimapVis, Patches.PatMinimapBlend, Patches.PatCharacterOt,
                        });
                        foreach (var p in scans[0])
                        {
                            var (text, _, _) = Patches.DecodeAuto(session.ExtractFile(p));
                            if (Patches.NeedsMinimapRepair(text)) repair = true;
                            // 我们自己的标记；或原版黑色迷雾渲染已被移除（＝被任意工具改过）
                            if (Regex.IsMatch(text, mini.Marker) ||
                                !Regex.IsMatch(text, @"res_color\s*=\s*float4\(\s*0\.0f\s*,\s*0\.0f\s*,\s*0\.0f"))
                            {
                                mmLocal = true;
                                break;
                            }
                        }
                        // 当前迷雾颜色（无补丁标记时沿用配置值）
                        foreach (var p in scans[1])
                        {
                            var (text, _, _) = Patches.DecodeAuto(session.ExtractFile(p));
                            var c = Patches.DetectMinimapColor(text);
                            if (c != null) { color = c; break; }
                        }
                        var ot = scans[2];
                        if (ot.Count > 0)
                        {
                            // character.ot 多为 UTF-16（无 BOM），必须按实际编码解码
                            var (text, _, _) = Patches.DecodeAuto(session.ExtractFile(ot[0]));
                            vOnLocal = Regex.IsMatch(text, @"CreateCameraZoomNode\(");
                            var m = Regex.Match(text,
                                @"CreateCameraZoomNode\(\s*[^,)]+\s*,\s*[^,)]+\s*,\s*([0-9.]+)f\s*\)");
                            if (m.Success && double.TryParse(m.Groups[1].Value,
                                    NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                            {
                                vRawLocal = d;
                                vMultLocal = (int)Math.Round(d);
                            }
                        }
                        if (envFiles.Count > 0)
                        {
                            // env 是 JSON（多为 UTF-16）：任一文件仍含雾效键 → 视为未去雾。
                            // 藏身处（hideouts）的雾效不影响实际游玩，且个别文件格式差异可能导致清理失败，
                            // 不作为「去雾未开启」的判定依据，避免开关反复回弹为关闭。
                            var fogLeft = new List<string>();
                            foreach (var p in envFiles)
                            {
                                if (p.Replace('\\', '/').Contains("/hideouts/")) continue;
                                string text;
                                try { (text, _, _) = Patches.DecodeAuto(session.ExtractFile(p, useCache: true)); }
                                catch { continue; }
                                if (Patches.HasFogJsonKeys(text)) fogLeft.Add(p);
                            }
                            fogLocal = fogLeft.Count == 0 && envFiles.Count > 0;
                            if (fogLeft.Count > 0)
                                Log.Warn("去雾检测 · 仍有雾效的 env 文件 " + fogLeft.Count + " 个："
                                    + string.Join(", ", fogLeft.Take(3)) + (fogLeft.Count > 3 ? " …" : ""));
                        }
                    }
                    return (mmLocal, fogLocal, vOnLocal, vMultLocal, vRawLocal, color, repair);
                });
                _diskMinimap = mm;
                _diskFog = fog;
                _diskViewOn = vOn;
                _diskViewMult = vMult;
                _diskViewRaw = vRaw;
                _diskMinimapColor = colorId;
                _minimapNeedsRepair = needsRepair;
                Log.Info($"补丁状态检测 · 小地图={_diskMinimap}({_diskMinimapColor}) · 去雾={_diskFog} · 视距={(_diskViewOn ? "×" + _diskViewRaw.ToString("0.##") : "关")}");
            }
            catch (Exception ex)
            {
                Log.Error("补丁状态检测失败", ex);
            }
        }

        /// <summary>把客户端实际状态回显到 UI（开关 / 芯片）。</summary>
        void EchoPatchUi()
        {
            _uiMinimap = _diskMinimap;
            _uiFog = _diskFog;
            _updatingFog = true;
            TglMinimap.IsChecked = _uiMinimap;
            TglFog.IsChecked = _uiFog;
            _updatingFog = false;
            UpdateMinimapColorRow(); // 回显期间事件被守卫拦截，需手动同步行显隐

            // 小地图迷雾颜色：以客户端实际值为准回显
            _uiMinimapColor = _diskMinimapColor;
            _updatingColor = true;
            foreach (var rb in new[] { ChipColorPurple, ChipColorPink, ChipColorOrange, ChipColorBlue, ChipColorWhite })
                rb.IsChecked = (rb.Tag as string) == _uiMinimapColor;
            _updatingColor = false;

            // 视距：开关直接回显客户端是否打了补丁；档位按真实倍数就近落到 2/3/4/5。
            // 关闭 = 保持客户端默认，不做任何改动（写回时会走还原）。
            _updatingView = true;
            _uiViewOn = _diskViewOn;
            TglViewDist.IsChecked = _uiViewOn;
            int vd = _diskViewMult >= 2 && _diskViewMult <= 5 ? _diskViewMult : 3;
            foreach (var rb in new[] { ChipVd2, ChipVd3, ChipVd4, ChipVd5 })
                rb.IsChecked = int.TryParse(rb.Tag as string, out var v) && v == vd;
            _updatingView = false;
            _uiViewDist = _uiViewOn ? vd : 0;
            UpdateViewDistRow();
        }

        // ---------- 待应用计数 + 卡片改动标记 ----------
        // 卡片"已改动"样式：边框跟随当前主题主色，背景用主色的极淡混合，深浅主题都可读。
        static Brush ThemeBrush(string key)
            => Application.Current?.Resources[key] as Brush
               ?? Brushes.Transparent;

        /// <summary>
        /// 以底色为基准向主色混入 k 比例，返回冻结后的画刷。
        /// 深色主题下不能直接铺淡色（会整块发白），必须从底色出发混染。
        /// </summary>
        static SolidColorBrush MixTowardAccent(string baseKey, string accentKey, double k)
        {
            var b = (ThemeBrush(baseKey) as SolidColorBrush)?.Color ?? Colors.Transparent;
            var a = (ThemeBrush(accentKey) as SolidColorBrush)?.Color ?? Colors.Transparent;
            var mixed = Color.FromRgb(
                (byte)(b.R + (a.R - b.R) * k),
                (byte)(b.G + (a.G - b.G) * k),
                (byte)(b.B + (a.B - b.B) * k));
            var brush = new SolidColorBrush(mixed);
            brush.Freeze();
            return brush;
        }

        /// <summary>改动卡片的浅底色：底色混入 10% 主色。</summary>
        static Brush ChangedCardBackground()
            => MixTowardAccent(ThemePalette.KCardBg, ThemePalette.KAccent, 0.10);

        /// <summary>改动卡片的描边：只混 18% 主色，接近常态描边，让流光自己成为视觉焦点。</summary>
        static Brush ChangedCardStroke()
            => MixTowardAccent(ThemePalette.KCardStroke, ThemePalette.KAccent, 0.18);

        /// <summary>九张卡片的待应用状态；卡片高亮与顶部计数共用同一份判定，避免两处逻辑漂移。</summary>
        sealed class CardPendingState
        {
            public bool Minimap, Fog, View, NoCorpse, Particle, Mud, Beast, Skill, Spectre;
            public int Count => (Minimap ? 1 : 0) + (Fog ? 1 : 0) + (View ? 1 : 0)
                              + (NoCorpse ? 1 : 0) + (Particle ? 1 : 0) + (Mud ? 1 : 0)
                              + (Beast ? 1 : 0) + (Skill ? 1 : 0) + (Spectre ? 1 : 0);
        }

        /// <summary>一次算清每张卡片是否与目标态不一致；魔物变更行数（会实际改写的字节数）单独回传。</summary>
        CardPendingState ComputeCardPending(out int beastChanged)
        {
            var s = new CardPendingState();
            beastChanged = 0;
            if (_session == null || _diskShown.Count == 0) return s;

            // 魔物：与写回同一口径——只有红兽行可写，且只有字节真会变才算待应用。
            // 开关打开 = 按勾选清单；开关关闭 = 把红兽行全部恢复显示。
            // 直接数「会改动多少字节」，不依赖 _diskShown（快照路径下它可能被修正过）。
            beastChanged = _session.CountBeastWrites(BeastToggleMap(!_uiBeastShow));
            s.Beast = beastChanged > 0;

            if (_session.PathsAvailable)
            {
                s.Minimap = _uiMinimap != _diskMinimap ||
                            (_uiMinimap && (_uiMinimapColor != _diskMinimapColor || _minimapNeedsRepair));
                s.View = _uiViewOn != _diskViewOn ||
                         (_uiViewOn && _uiViewDist > 0 && _uiViewDist != _diskViewMult);
                s.Fog = _uiFog != _diskFog;
            }
            // 性能补丁：与目标态不一致时各算 1 项（只读 manifest，不扫描客户端）。
            s.NoCorpse = _uiNoCorpse != _manNoCorpse;
            bool legionChanged = _cfgLegionProtect != _manLegionProtect;
            s.Particle = _uiParticleLevel != _manParticleLevel
                         || (legionChanged && (_uiParticleLevel > 0 || _manParticleLevel > 0));
            s.Mud = _uiMudLevel != _manMudLevel
                    || (legionChanged && (_uiMudLevel > 0 || _manMudLevel > 0));
            // 开关关着时勾选清单不产生任何补丁：只有开关本身变化，或开关打开时清单/档位变化才算改动。
            s.Skill = _uiSkillBlock != _manSkillBlock
                      || (_uiSkillBlock && (_uiBossProtect != _manBossProtect || !_selectedSkills.SetEquals(_manSkills)));
            s.Spectre = _uiSpectre != _manSpectre
                        || (_uiSpectre && !_selectedSpectres.SetEquals(_manSpectres));
            return s;
        }

        static void MarkCard(Border card, bool changed)
        {
            if (card == null) return;
            // 强调交给边框流光（AntD BorderBeam）：描边不再加粗、不再用实心主色，
            // 只留一条混了 40% 主色的"轨道"，否则实线 + 流光两道高亮叠在边缘会发脏。
            card.BorderBrush = changed ? ChangedCardStroke() : ThemeBrush(ThemePalette.KCardStroke);
            card.Background = changed ? ChangedCardBackground() : ThemeBrush(ThemePalette.KCardBg);
            card.BorderThickness = new Thickness(1);   // 常亮 1px，避免改动时内容被顶 0.4px
            if (card is BeamBorder beam)
            {
                beam.BeamBrush = ThemeBrush(ThemePalette.KAccent);
                beam.BeamActive = changed;
            }
            card.ToolTip = changed ? "此项有未应用的改动，点顶部「应用」写回客户端" : null;
        }

        /// <summary>五项性能补丁是否有任一项与上次写回的清单不一致（需要重建写回计划）。</summary>
        bool PerfPending()
            => _uiNoCorpse != _manNoCorpse
            || _uiParticleLevel != _manParticleLevel
            || _uiMudLevel != _manMudLevel
            // 五军保护是内部开关：只有粒子/泥人确实参与时才算待应用，避免空开关刷出假待办
            || (_cfgLegionProtect != _manLegionProtect &&
                (_uiParticleLevel > 0 || _uiMudLevel > 0 || _manParticleLevel > 0 || _manMudLevel > 0))
            || _uiSkillBlock != _manSkillBlock
            || (_uiSkillBlock && (_uiBossProtect != _manBossProtect || !_selectedSkills.SetEquals(_manSkills)))
            || _uiSpectre != _manSpectre
            || (_uiSpectre && !_selectedSpectres.SetEquals(_manSpectres));

        bool _pendingRefreshQueued;
        bool _shownDerivedQueued;

        /// <summary>合并高频勾选变化：一帧内多次改动只刷新一次（批量勾选时避免 480 次重算）。</summary>
        void QueuePendingRefresh()
        {
            if (_pendingRefreshQueued) return;
            _pendingRefreshQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _pendingRefreshQueued = false;
                RefreshPendingUi();
            }), DispatcherPriority.Background);
        }

        /// <summary>表头三态与魔物计数都要全量重建筛选列表（FilteredVm 内含 OrderBy + ToList）。
        /// 表头全选 480 行时每行都会触发一次，同步跑就是 O(n²) 且全在 UI 线程，必须并帧。</summary>
        void QueueShownDerivedRefresh()
        {
            if (_shownDerivedQueued) return;
            _shownDerivedQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _shownDerivedQueued = false;
                UpdateShowHeader();
                UpdateBeastCountText();
            }), DispatcherPriority.Background);
        }

        void RefreshPendingUi()
        {
            var pending = ComputeCardPending(out _);
            int files = pending.Count;
            ApplyCountText.Text = files > 0 ? $"共 {files} 项改动" : "";
            // 顶部「改动数 + 应用」是唯一的待应用入口；与客户端一致时整体隐藏。
            // 注意：可见性只看「有无改动」，不看 busy/禁用状态——否则构建预览期间按钮会闪隐
            bool show = _session != null && files > 0;
            BtnApplyTop.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ApplyCountText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            BtnApplyTop.IsEnabled = show && ToolbarEnabled && !_planBusy;

            // 卡片高亮：只在使用中可见的画面增强页标记，与顶部计数同一份判定。
            MarkCard(CardMinimap, pending.Minimap);
            MarkCard(CardFog, pending.Fog);
            MarkCard(CardViewDist, pending.View);
            MarkCard(CardNoCorpse, pending.NoCorpse);
            MarkCard(CardParticle, pending.Particle);
            MarkCard(CardMud, pending.Mud);
            MarkCard(CardBeast, pending.Beast);
            MarkCard(CardSkillBlock, pending.Skill);
            MarkCard(CardSpectre, pending.Spectre);
            UpdateMoreLabel(pending);
        }
    }
}
