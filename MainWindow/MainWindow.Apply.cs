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
        // ---------- 预览条目的标签色 / 路径显示名 ----------

        static readonly Brush TagBlueBrush = new SolidColorBrush(Color.FromRgb(0x1E, 0x63, 0xB8));

        static readonly Brush TagRedBrush = new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28));

        static readonly Dictionary<string, string> PatDisplay = new()
        {
            [Patches.PatMinimapVis] = "shaders/minimap_visibility_pixel.hlsl",
            [Patches.PatMinimapBlend] = "shaders/minimap_blending_pixel.hlsl",
            [Patches.PatCharacterOt] = "metadata/characters/character.ot",
            [Patches.PatEnv] = "environmentsettings/*.env",
            [Patches.PatAffliction] = "metadata/effects/environment/league_affliction/*.aoc|ao",
        };

        static ApplyItemVm WarnItem(string name, string file, string summary) =>
            new() { Tag = name, TagBrush = TagRedBrush, File = file, Summary = "注意：" + summary };

        /// <summary>魔物显示位的目标映射：开关关着 = 全部恢复显示；开着 = 按当前勾选清单。
        /// 写回计划与待应用判定共用这一份口径，避免两处漂移。
        /// 注意：真正落笔的只有红兽行（GameSession.OriginalRedRows），
        /// 这里给出的目标值对黄兽 / 普通行不生效。</summary>
        IEnumerable<KeyValuePair<int, bool>> BeastToggleMap(bool restoreAll) =>
            _session.Rows.Select(r => new KeyValuePair<int, bool>(r.Row, restoreAll || r.Shown));

        // ---------- 写回计划与预览 ----------
        int BuildApplyPlan(Action<int, string> progress = null)
        {
            // 一次计划内同一路径模式只扫一次索引：去雾/小地图/性能补丁会命中同一批模式，
            // BuildPlan 里 DDS 也会被扫两遍。索引在一次计划内不变，缓存安全。
            _session?.BeginScanCache();
            try { return BuildApplyPlanCore(progress); }
            finally { _session?.EndScanCache(); }
        }

        int BuildApplyPlanCore(Action<int, string> progress = null)
        {
            _planWrites = [];
            _planItems = [];
            if (_session == null) return 0;

            int hiddenChanged = 0, lockedChanged = 0;
            // 写回口径：只有「原本就是红兽」的行允许改（GameSession.OriginalRedRows）。
            // 黄兽 / 普通行的字节一个都不动；方案导入等途径改到这些行时只在预览里提示「不写回」，
            // 避免用户以为改了生效。开关关闭（恢复显示）时目标本来就是「全显示」，
            // 非红兽行不在此列，不算被忽略的改动。
            bool restoreAll = !_uiBeastShow;
            var redRows = _session.OriginalRedRows();
            var baseToggles = _session.CurrentBeastToggles();   // 客户端现状 = 写回的基准字节
            // 可见集（名称过滤 / 初子开关）与写回集口径不同：隐藏行的勾选仍会持久化到客户端。
            // 这里统计被隐藏的改动数，在预览里明确告知，避免用户「改完隐藏就以为没生效」。
            var visibleRowIds = new HashSet<int>(FilteredVm().Select(vm => vm.Source.Row));
            foreach (var r in _session.Rows)
            {
                if (!baseToggles.TryGetValue(r.Row, out var cur) || cur == r.Shown) continue;
                if (!redRows.Contains(r.Row))
                {
                    if (!restoreAll) lockedChanged++;
                    continue;
                }
                if (!visibleRowIds.Contains(r.Row)) hiddenChanged++;
            }
            // 魔物显示受总开关控制：打开 = 按清单隐藏；关闭 = 把红兽行全部恢复显示。
            // 判定用「实际会改动多少字节」这一唯一口径（CountBeastWrites 与写回同一套规则），
            // 既不受 UI 侧磁盘快照被修正的影响，也不会把本来就该是隐藏的黄兽行算进来。
            string beastFile = "data/…/" + System.IO.Path.GetFileName(_session.BestiaryPath);
            // 物化一次：计数与生成新字节必须读同一份目标值，否则两次枚举之间勾选变了，
            // 预览里的「N 行变更」就会和真正写出去的字节数对不上。
            var map = BeastToggleMap(restoreAll).ToList();
            int beastWrites = _session.CountBeastWrites(map);
            if (beastWrites > 0)
            {
                var bytes = _session.NewBestiaryBytes(map, out int written, out _);
                int hiddenNow = _session.Rows.Count(r => redRows.Contains(r.Row) && !r.Shown);
                string detail = restoreAll
                    ? $"关闭魔物显示控制 · 恢复 {written} 个原本为红兽的显示位（其余行不动）"
                    : $"{written} 个红兽显示位变更"
                      + (hiddenChanged > 0 ? $"（其中 {hiddenChanged} 项当前被筛选隐藏，仍会写回）" : "")
                      + (hiddenNow > 0 ? $" · 清单共隐藏 {hiddenNow} 个" : "");
                _planWrites.Add(new FileWrite
                {
                    Path = _session.BestiaryPath,
                    NewBytes = bytes,
                    FeatureName = "魔物显示",
                    Summary = detail,
                });
                _planItems.Add(new ApplyItemVm
                {
                    Tag = "魔物显示",
                    TagBrush = TagBlueBrush,
                    File = beastFile,
                    Summary = detail,
                });
            }
            if (lockedChanged > 0)
            {
                _planItems.Add(WarnItem("魔物显示", beastFile,
                    $"{lockedChanged} 行不是红兽，按规则不写回（原本的黄兽 / 普通行保持原样）"));
                Log.Info($"魔物显示 · {lockedChanged} 行非红兽改动被忽略（只写红兽行）");
            }
            if (_uiBeastShow && redRows.Count == 0)
            {
                _planItems.Add(WarnItem("魔物显示", beastFile,
                    "野兽资料没匹配到任何红兽行，本项不会写回客户端"));
                Log.Warn("魔物显示 · 野兽资料未匹配到任何红兽行，已跳过写回");
            }

            if (!_session.PathsAvailable) return _planWrites.Count;
            var feats = Patches.All(_uiViewDist > 0 ? _uiViewDist : _diskViewMult, _uiMinimapColor);

            if (MinimapPending())
            {
                var mini = Patches.Find(feats, Patches.IdMinimap);
                if (!_uiMinimap) PlanRestore([Patches.PatMinimapVis, Patches.PatMinimapBlend], "小地图全开");
                else if (_diskMinimap && !_minimapNeedsRepair) PlanMinimapRecolor();   // 已开启且无需修复，仅换色
                else PlanPatchOn(mini);   // 新开启，或旧补丁需要重写 visibility 着色器
            }

            if (ViewPending())
            {
                var vd = Patches.Find(feats, Patches.IdViewDist);
                if (_uiViewOn) PlanPatchOn(vd);
                else PlanRestore([Patches.PatCharacterOt], "视野距离");
            }

            if (FogPending())
            {
                var fog = Patches.Find(feats, Patches.IdFog);
                if (_uiFog) PlanPatchOn(fog);
                else PlanRestore([Patches.PatEnv, Patches.PatAffliction], "去雾");
            }

            // 性能补丁（尸体/粒子/泥人/技能/灵体）：统一从纯净内容重建目标状态。
            // manifest 是唯一基准（不扫描客户端猜状态），因此任何一项与清单不一致就整体重建一次，
            // 关闭/降档的文件由核心模块的纯净存档还原扫描处理。
            if (PerfPending())
            {
                var opt = new PerformancePatches.BuildOptions
                {
                    Corpse = _uiNoCorpse,
                    ParticleLevel = _uiParticleLevel,
                    MudLevel = _uiMudLevel,
                    PrevMudLevel = _manMudLevel,
                    LegionProtect = _cfgLegionProtect,
                    PrevLegionProtect = _manLegionProtect,
                    SkillBlock = _uiSkillBlock,
                    SpectreBlock = _uiSpectre,
                    BossProtect = _uiBossProtect,
                    SelectedSkillIds = new HashSet<string>(_selectedSkills),
                    SelectedSpectreIds = new HashSet<string>(_selectedSpectres),
                    Progress = progress,
                };
                var perfItems = new List<PerformancePatches.ApplyItemVmLike>();
                PerformancePatches.BuildPlan(_session, _store, opt, _planWrites, perfItems);
                foreach (var it in perfItems)
                    _planItems.Add(new ApplyItemVm
                    {
                        Tag = it.Tag, TagBrush = TagRedBrush, File = it.File, Summary = it.Summary,
                    });
            }
            return _planWrites.Count;
        }

        /// <summary>为开启某功能生成写回计划（逐文件应用编辑）。</summary>
        void PlanPatchOn(PatchFeature f)
        {
            foreach (var rule in f.RulesOn)
            {
                List<string> files;
                try { files = _session.FindFiles(rule.PathPattern); }
                catch (Exception ex)
                {
                    Log.Error("补丁文件枚举失败: " + rule.PathPattern, ex);
                    continue;
                }
                if (files.Count == 0)
                {
                    _planItems.Add(WarnItem(f.Name, PatDisplay.GetValueOrDefault(rule.PathPattern, rule.PathPattern),
                        "索引中未找到匹配文件（客户端版本可能不同），已跳过"));
                    continue;
                }
                int changed = 0;
                string firstFile = null;
                foreach (var path in files)
                {
                    byte[] old;
                    string text;
                    bool utf16 = false, bom = false;
                    try
                    {
                        old = _session.ExtractFile(path, useCache: true);
                        (text, utf16, bom) = Patches.DecodeAuto(old); // env 等文件多为 UTF-16
                    }
                    catch (Exception ex)
                    {
                        Log.Error("补丁文件读取失败: " + path, ex);
                        continue;
                    }
                    var (t2, n) = Patches.ApplyEdits(text, rule.Edits);
                    if (n == 0) continue;
                    changed++;
                    firstFile ??= path;
                    _planWrites.Add(new FileWrite
                    {
                        Path = path,
                        OldBytes = old,
                        NewBytes = utf16 ? Patches.EncodeText(t2, true, bom)
                                         : Encoding.UTF8.GetBytes(t2),
                        FeatureId = f.Id,
                        FeatureName = f.Name,
                        Summary = string.Join("；",
                            rule.Edits.Select(e => e.Desc).Distinct()),
                    });
                }
                if (changed > 0)
                {
                    _planItems.Add(new ApplyItemVm
                    {
                        Tag = f.Name,
                        TagBrush = TagRedBrush,
                        File = changed > 1
                            ? $"{PatDisplay.GetValueOrDefault(rule.PathPattern, rule.PathPattern)}（{changed} 个文件）"
                            : ShortPath(firstFile),
                        Summary = string.Join("；", rule.Edits.Select(e => e.Desc).Distinct()),
                    });
                }
                else
                {
                    // 有改动意图但文件内容无变化：明确告知，避免预览弹窗看起来「什么都没有」
                    _planItems.Add(WarnItem(f.Name,
                        PatDisplay.GetValueOrDefault(rule.PathPattern, rule.PathPattern),
                        "客户端文件内容已符合目标状态，本次无需写入"));
                }
            }
        }

        /// <summary>已开启小地图全开时换色：只改写迷雾色，不动其它编辑。</summary>
        void PlanMinimapRecolor()
        {
            var edits = Patches.MinimapColorEdits(_uiMinimapColor);
            int changed = 0;
            string firstFile = null;
            try
            {
                foreach (var path in _session.FindFiles(Patches.PatMinimapBlend))
                {
                    byte[] old;
                    string text;
                    bool utf16 = false, bom = false;
                    try
                    {
                        old = _session.ExtractFile(path, useCache: true);
                        (text, utf16, bom) = Patches.DecodeAuto(old);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("小地图颜色读取失败: " + path, ex);
                        continue;
                    }
                    var (t2, n) = Patches.ApplyEdits(text, edits);
                    if (n == 0) continue;
                    changed++;
                    firstFile ??= path;
                    _planWrites.Add(new FileWrite
                    {
                        Path = path,
                        OldBytes = old,
                        NewBytes = utf16 ? Patches.EncodeText(t2, true, bom) : Encoding.UTF8.GetBytes(t2),
                        FeatureId = Patches.IdMinimap,
                        FeatureName = "小地图全开",
                        Summary = "调整小地图迷雾颜色",
                    });
                }
            }
            catch (Exception ex)
            {
                Log.Error("小地图颜色补丁失败", ex);
            }
            if (changed > 0)
            {
                _planItems.Add(new ApplyItemVm
                {
                    Tag = "小地图全开",
                    TagBrush = TagRedBrush,
                    File = ShortPath(firstFile),
                    Summary = $"小地图迷雾颜色改为{Patches.ColorById(_uiMinimapColor).Name}色",
                });
            }
            else
            {
                _planItems.Add(WarnItem("小地图全开",
                    PatDisplay.GetValueOrDefault(Patches.PatMinimapBlend, Patches.PatMinimapBlend),
                    "客户端文件内容已符合目标状态，本次无需写入"));
            }
        }

        /// <summary>为关闭某功能生成还原计划（写回纯净内容；缺存档时回退到原版备份）。</summary>
        void PlanRestore(string[] patterns, string name)
        {
            int restored = 0, missing = 0;
            string firstFile = null;
            foreach (var pat in patterns)
            {
                List<string> files;
                try { files = _session.FindFiles(pat); }
                catch { continue; }
                foreach (var path in files)
                {
                    // patchstore.json 可能为空（旧版本 / 其它工具打的补丁）。
                    // 回退到游戏目录 __POE_Tools_Backup 里的原版 index + bundle 解出纯净内容，
                    // 让「单独关闭某功能」在纯净存档丢失时依然可用。
                    byte[] pristine;
                    if (!_store.TryGetPristine(path, out pristine))
                        pristine = _session.ExtractPristine(path);
                    if (pristine == null) { missing++; continue; }
                    byte[] old;
                    try { old = _session.ExtractFile(path, useCache: true); }
                    catch { continue; }
                    if (old.SequenceEqual(pristine)) continue;
                    restored++;
                    firstFile ??= path;
                    _planWrites.Add(new FileWrite
                    {
                        Path = path,
                        OldBytes = old,
                        NewBytes = pristine,
                        FeatureName = name,
                        Summary = "还原为纯净内容",
                        IsRestore = true,
                    });
                }
            }
            string fileLabel = restored == 1 ? ShortPath(firstFile)
                             : restored > 1 ? $"{name} 匹配文件（{restored} 个）"
                             : PatDisplay.GetValueOrDefault(patterns[0], patterns[0]);
            string summary = restored > 0
                ? $"还原为纯净内容（{restored} 个文件）"
                : missing > 0
                    ? $"缺少 {missing} 个文件的纯净存档，无法单独关闭"
                    : "已与纯净内容一致，无需还原";
            if (missing > 0)
                summary += "；请点顶部「还原」用原版备份恢复客户端";
            _planItems.Add(new ApplyItemVm
            {
                Tag = name,
                TagBrush = TagRedBrush,
                File = fileLabel,
                Summary = summary,
            });
            Log.Info($"还原计划 · {name} · 可还原 {restored} 个文件 · 缺纯净存档 {missing} 个");
        }

        // ---------- 应用 / 预览 ----------
        /// <summary>后台构建写回计划（扫描客户端文件）。期间只禁用按钮，不切换加载态，避免界面闪烁。</summary>
        async Task<int> BuildApplyPlanSafeAsync(Action<int, string> progress = null)
        {
            if (_planBusy) return -1;
            _planBusy = true;
            RefreshPendingUi();
            int n;
            try { n = await Task.Run(() => BuildApplyPlan(progress)); }
            finally
            {
                _session?.ClearExtractCache();
                _planBusy = false;
                RefreshPendingUi();
            }
            return n;
        }

        private async void BtnApplyTop_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null) return;
            // 轻量启动态：首次「应用」才按需载入客户端索引（约 5 秒 / 几百 MB）。
            // 先给 feedback，避免用户以为点按钮没反应。
            if (_session.IsLight)
            {
                SetBusy(true, "首次应用：正在载入客户端索引…");
                try { await Task.Run(() => _session.EnsureFull()); }
                catch (Exception ex)
                {
                    SetBusy(false);
                    Log.Error("载入客户端索引失败", ex);
                    ShowResult(false, "载入客户端索引失败：" + ex.Message);
                    return;
                }
                finally { SetBusy(false); }
            }
            // 规划阶段在后台读 _ui* / _man* / _session.Rows：全程加输入遮罩，
            // 防止用户在扫描期间继续勾选、换目录导致预览与写回不一致。
            ShowWriteBusy("正在扫描客户端文件…");
            int n;
            try
            {
                n = await BuildApplyPlanSafeAsync(PerfProgress);
            }
            catch (Exception ex)
            {
                Log.Error("构建写回计划失败", ex);
                ShowResult(false, "扫描客户端文件失败：" + ex.Message);
                return;
            }
            finally
            {
                HideWriteBusy();
            }
            if (n < 0) return;
            if (n == 0)
            {
                // 有改动意图却没生成写回文件时（缺纯净存档、客户端已符合目标状态等），
                // 仍打开预览把说明展示出来，别用「没有改动」把原因吞掉。
                // 此时「确认写回」是禁用的，不会误写客户端。
                if (_planItems.Count > 0) ShowPreview(0);
                else ShowResult(true, "当前没有待应用的改动。");
                return;
            }
            ShowPreview(n);
        }

        PreviewVm _previewVm;   // 应用预览弹窗的呈现状态（宿主创建，绑到 Views/PreviewDialog）

        void ShowPreview(int writeCount)
        {
            _previewVm.Load(_planItems, writeCount > 0
                ? $"与纯净客户端比较 · 共 {writeCount} 个文件待写回"
                : _planItems.Count > 0
                    ? "未生成可写回的文件 · 请查看下方说明"
                    : "当前与客户端一致，无需写回", writeCount > 0);
            PreviewOverlay.Visibility = Visibility.Visible;
        }

        /// <summary>收起预览弹窗（PreviewVm 的「取消」/ Esc 最终都回到这里）。</summary>
        void ClosePreview() => PreviewOverlay.Visibility = Visibility.Collapsed;

        /// <summary>
        /// 「确认写回」。若原版备份已因游戏更新而过期（备份里的原版属于旧版客户端），
        /// 先弹「重建备份 / 不备份」的选择框，再把选择结果交给 <see cref="ApplyPlanAsync"/>。
        /// 备份有效或从未备份时按原路径直写。
        /// </summary>
        void ConfirmPreview(bool forceBackup)
        {
            if (_planWrites.Count == 0) return;
            // 用户已在预览里勾了「强制备份」，等于已经做了决定，不再多问一次。
            if (!forceBackup && BackupIsStale(out string staleWhy))
            {
                Log.Warn("备份过期 · 写回前询问是否重建 · " + staleWhy);
                ShowChoice(
                    "原版备份已过期",
                    "游戏客户端已更新，现有的原版备份属于旧版本，已不适用于当前客户端，无法再用来「还原」。\n\n" +
                    "推荐以当前客户端重建一次备份再写回。\n\n" +
                    "· 重建备份并写回：先按当前客户端重新采集原版文件，再执行写回。旧备份会在写回成功后清除，" +
                    "新的还原点以当前客户端为准，之后随时能还原回纯净状态。\n\n" +
                    "· 不备份，直接写回：沿用过期的旧备份直接写回，不重建还原点。" +
                    "本次写回后将无法还原到当前版本，日后想回到纯净原版只能用游戏自带的「修复/校验文件」。",
                    "重建备份并写回", () => _ = ApplyPlanAsync(true),
                    "不备份，直接写回", () => _ = ApplyPlanAsync(false));
                return;
            }
            _ = ApplyPlanAsync(forceBackup);
        }

        /// <summary>
        /// 原版备份是否已不适用于当前客户端（游戏更新过）。
        /// 只看 exe 版本戳，不读客户端大文件；从未备份、备份为空、无法判定时一律返回 false——
        /// 那些情况走正常备份流程即可，不该打扰用户。
        /// </summary>
        bool BackupIsStale(out string why)
        {
            why = "";
            if (_session == null) return false;
            try
            {
                string root = Path.Combine(_session.GameDir, "__POE_Tools_Backup");
                if (!File.Exists(Path.Combine(root, BackupManifest.FileName))) return false;
                var m = BackupManifest.Load(root);
                if (m.Entries.Count == 0) return false;
                return m.MatchesClient(StartupSnapshotStore.ReadClientStamp(_session.GameDir), out why) == false;
            }
            catch (Exception ex)
            {
                Log.Warn("备份适用性检查失败（按未过期处理）：" + ex.Message);
                return false;
            }
        }
        async Task ApplyPlanAsync(bool forceBackup = false)
        {
            _writeRunning = true;
            ShowWriteBusy("正在备份原版文件…");
            try
            {
                SetBusy(true, "正在写回（Oodle 重压缩）…");
                Log.Info($"开始写回客户端（{_planWrites.Count} 个文件）· 强制备份={forceBackup} …");
                if (forceBackup)
                    Log.Info($"强制备份 · 将清除已有原版备份（{GameSession.ListBackupFiles(_session.GameDir).Count} 个文件），以当前客户端重新建立");
                PerfProgress(8, $"写回 {_planWrites.Count} 个文件 · 备份原版并校验");
                var sw = Stopwatch.StartNew();
                var writes = _planWrites;
                // 重压缩阶段没有逐文件回调（WriteBack2 内部事务），按阶段推进度 + 日志
                PerfProgress(20, "Oodle 重压缩中，请勿关闭软件…");
                string bdir = await Task.Run(() => _session.WriteBack2(writes, forceBackup,
                    (done, total) => PerfProgress(20 + (int)(65.0 * done / Math.Max(1, total)),
                        $"Oodle 重压缩中 · bundle {done}/{total} · 请勿关闭软件")));
                PerfProgress(90, "写回完成 · 正在记录补丁状态");

                // 纯净存档：首次打补丁时记下原始内容；还原后移除存档
                _store.SetGame(_session.GameDir);
                foreach (var w in writes)
                {
                    if (string.IsNullOrEmpty(w.FeatureId)) continue;
                    if (w.IsRestore) _store.RemovePristine(w.Path);
                    else if (w.OldBytes != null) _store.SetPristineIfAbsent(w.Path, w.OldBytes);
                }
                // 记录本次写回后的客户端指纹：下次启动若指纹未变则存档有效，变了说明游戏更新过
                try { _store.SetIndexHash(_session.IndexFingerprint()); }
                catch (Exception ex) { Log.Warn("写回后记录索引指纹失败：" + ex.Message); }
                _store.States[Patches.IdMinimap] = _uiMinimap ? "on" : "off";
                _store.States[Patches.IdViewDist] = _uiViewOn ? "on" : "off";
                _store.States[Patches.IdFog] = _uiFog ? "on" : "off";
                _store.Save();
                // 补丁清单写入备份目录：下次启动秒读回显，作为待应用比对的唯一基准
                SaveManifest();

                // 磁盘状态同步（写回后客户端 = UI 状态）
                // 仅在真的执行了「恢复显示」时把内存行状态一起归位；
                // 开关关闭但客户端本来就没有隐藏的红兽时不能动，否则会把用户在弹窗里勾好的清单清掉。
                // 归位也只动红兽行：其余行的字节这次一个都没写，内存值必须保持与客户端一致。
                if (!_uiBeastShow && writes.Any(w => w.FeatureName == "魔物显示"))
                {
                    var redRows = _session.OriginalRedRows();
                    foreach (var r in _session.Rows)
                        if (redRows.Contains(r.Row)) r.Shown = true;
                    foreach (var vm in _all) vm.Refresh();
                    // Refresh() 只发 PropertyChanged，不触发 BeastVm.ShownChanged；
                    // 写回后必须主动刷新卡片副标题与表头三态，否则一直停在旧文案。
                    UpdateBeastCountText();
                    UpdateShowHeader();
                }
                _diskShown = _session.Rows.ToDictionary(r => r.Row, r => r.Shown);
                _diskMinimap = _uiMinimap;
                _diskMinimapColor = _uiMinimapColor;
                _minimapNeedsRepair = false;
                _diskFog = _uiFog;
                _diskViewOn = _uiViewOn;
                if (_uiViewDist > 0)
                {
                    _diskViewMult = _uiViewDist;
                    _diskViewRaw = _uiViewDist;
                }
                // 客户端已被改写：重建启动快照，否则下次启动会读到过期状态或触发误回退。
                SaveStartupSnapshot();
                sw.Stop();
                PerfProgress(100, "全部完成");
                // 写回成功后释放计划对象（此前 18 万条 FileWrite 会一直驻留到下次规划）；
                // 失败时保留，便于用户排查后重试。
                _planWrites = [];
                Log.Info($"写回完成 · {writes.Count} 个文件 · 原版备份={bdir} · 强制备份={forceBackup} · {sw.ElapsedMilliseconds}ms");
                HideWriteBusy();
                ShowResult(true,
                    $"已写回 {writes.Count} 个文件（耗时 {FormatElapsed(sw.ElapsedMilliseconds)}）。\n\n" +
                    (forceBackup
                        ? $"已强制重新备份：旧备份已清除，当前备份取自本次写回前的客户端。\n{bdir}"
                        : $"原版备份：{bdir}\n（只保存首次修改前的原版文件，重复补丁不会覆盖）"));
            }
            catch (Exception ex)
            {
                Log.Error("写回失败", ex);
                HideWriteBusy();
                string msg = ex is AggregateException agg && agg.Flatten().InnerExceptions.Count > 0
                    ? "写回失败：" + agg.Flatten().InnerExceptions[0].Message
                    : "写回失败：" + ex.Message;
                ShowResult(false, msg);
            }
            _writeRunning = false;
            SetBusy(false);
        }

        private void BtnRestore_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null) return;
            var files = GameSession.ListBackupFiles(_session.GameDir);
            if (files.Count == 0)
            {
                ShowResult(false,
                    "游戏目录下没有原版备份（__POE_Tools_Backup）。\n本工具只在写回前备份被修改的文件。");
                return;
            }

            // 版本闸门：备份建立后游戏若更新过，旧原版文件覆盖面回去会直接损坏客户端。
            // 在进确认框之前就拦住——不能在用户点了「确定」之后才失败。
            // false = 已确认失效；null = 无法判定（exe 读不到 / 创建时间不可解析），同样不放行。
            var backupRoot = Path.Combine(_session.GameDir, "__POE_Tools_Backup");
            bool? fresh;
            string staleWhy;
            try
            {
                fresh = BackupManifest.Load(backupRoot)
                    .MatchesClient(StartupSnapshotStore.ReadClientStamp(_session.GameDir), out staleWhy);
            }
            catch (InvalidDataException ex)
            {
                // 清单损坏既不能按「版本匹配」放行，也不适用下面那两套固定文案，单独说明。
                Log.Warn("拒绝还原：备份清单不可用 · " + ex.Message);
                ShowResult(false, "无法还原：原版备份清单已损坏。\n\n" + ex.Message);
                return;
            }
            if (fresh != true)
            {
                Log.Warn($"拒绝还原：{(fresh == false ? "原版备份已过期" : "无法确认备份版本")} · " + staleWhy);
                ShowResult(false,
                    (fresh == false
                        ? "无法还原：原版备份已不适用于当前客户端。\n\n"
                        : "无法还原：无法确认原版备份是否适用于当前客户端。\n\n") +
                    staleWhy +
                    (fresh == false
                        ? "\n\n备份里的原版文件属于旧版客户端，覆盖回去会损坏当前客户端。\n"
                        : "\n\n覆盖前无法证明备份与当前客户端同版本，风险不可逆。\n") +
                    "请重新应用补丁，在弹出的提示里选「重建备份并写回」，用当前客户端重建备份后再还原。");
                return;
            }
            ShowConfirm(
                $"将用游戏目录下的 __POE_Tools_Backup 还原 {files.Count} 个原版文件，" +
                "客户端会回到最初（未打任何补丁）的状态。\n\n" +
                "注意：备份是本工具第一次写回前保存的。若客户端此前已被其他工具（如易刷）改过，" +
                "还原后仍是那个状态，需用游戏自带「修复/校验文件」才能回到纯净原版。\n\n" +
                "⚠️ 请先关闭游戏，否则文件被占用会失败。",
                () => _ = RestoreAsync(files.Count));
        }

        async Task RestoreAsync(int count)
        {
            _writeRunning = true;
            try
            {
                SetBusy(true, "正在还原原版文件…");
                Log.Info($"开始还原原版备份（{count} 个文件）…");
                var sw = Stopwatch.StartNew();
                int n = await Task.Run(() => GameSession.RestoreAll(_session.GameDir));
                sw.Stop();
                Log.Info($"还原完成 · {n} 个文件 · {sw.ElapsedMilliseconds}ms");
                ClearManifest();   // 客户端已回到最初状态，清掉性能补丁清单
                ShowResult(true, $"已还原 {n} 个原版文件（耗时 {FormatElapsed(sw.ElapsedMilliseconds)}）。\n客户端已回到最初状态。");
                await LoadAsync();
            }
            catch (Exception ex)
            {
                SetBusy(false);
                Log.Error("还原原版备份失败", ex);
                ShowResult(false, "还原失败：" + ex.Message);
            }
            finally { _writeRunning = false; }
        }
    }
}
