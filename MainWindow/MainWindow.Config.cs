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
using ExileKit.Utils;
using static ExileKit.Utils.HotkeyUtil;
using static ExileKit.Utils.TextFormat;

namespace ExileKit
{
    public partial class MainWindow
    {
        // ---------- 配置 ----------
        string ConfigPath => Path.Combine(_exeDir, "config.ini");

        const string ConfigHeader =
            "; ===== ExileKit 配置文件 =====\n" +
            "; 本文件由程序自动生成；以 ; 或 # 开头的行是注释，读取时忽略。\n" +
            "; 可直接修改下面的值；程序再次保存时会保留这些注释。\n" +
            "\n" +
            "[General]";

        // 字段定义：读写两端共用这一张表。默认值来自各字段的声明处，
        // 解析校验与注释集中在 ConfigField，新增配置项只需在此加一行。
        ConfigField[] _fields;
        ConfigField[] Fields => _fields ??= BuildFields();

        ConfigField[] BuildFields()
        {
            // 第一组字段由 ConfigHeader 的 [General] 承接，group 传 null 不重复输出分组标题。
            string g = null;
            var rel = "自动释放魔物：目标点为相对游戏客户区的百分比坐标（0-100）";
            var perf = "性能补丁";
            return new[]
            {
                new ConfigField("gamedir", g, "游戏客户端目录（Path of Exile.exe 所在目录）", false, v => _cfgGameDir = v, () => _cfgGameDir.Replace('\\', '/')),
                F("marketurl", g, "市集搜索地址模板：{q} 为物品关键词占位符", true, v => _cfgMarketUrl = v, () => _cfgMarketUrl),
                F("marketcnurl", g, null, false, v => _cfgMarketCnUrl = v, () => _cfgMarketCnUrl),
                F("intlleague", g, "联赛名：国际服留空 = 自动获取；国服按实际赛季填写", true, v => _cfgIntlLeague = v, () => _cfgIntlLeague),
                F("cnleague", g, null, false, v => { if (!string.IsNullOrWhiteSpace(v)) _cfgCnLeague = v; }, () => _cfgCnLeague),
                F("divinerate", g, "汇率：1 神圣石 / 1 幻色石折合多少混沌石（仅用于物价折算统计）", true, v => { if (ConfigStore.TryDbl(v, double.Epsilon, double.MaxValue, out var d)) _cfgDivineRate = d; }, () => ConfigStore.Dbl(_cfgDivineRate)),
                F("chromarate", g, null, false, v => { if (ConfigStore.TryDbl(v, double.Epsilon, double.MaxValue, out var d)) _cfgChromaRate = d; }, () => ConfigStore.Dbl(_cfgChromaRate)),
                F("minimapcolor", g, "小地图标记颜色 与 界面主题（indigo/teal/violet/graphite/exile）", true, v => { if (!string.IsNullOrWhiteSpace(v)) _cfgMinimapColor = v; }, () => _cfgMinimapColor),
                F("theme", g, null, false, v => ThemePalette.Apply(ThemePalette.FromConfig(v)), () => ThemePalette.ToConfig(ThemePalette.Current)),

                F("releasehoverx", rel, null, false, v => { if (ConfigStore.TryDbl(v, 0, 100, out var d)) _cfgReleaseHoverX = d; }, () => ConfigStore.Dbl1(_cfgReleaseHoverX)),
                F("releasehovery", rel, null, false, v => { if (ConfigStore.TryDbl(v, 0, 100, out var d)) _cfgReleaseHoverY = d; }, () => ConfigStore.Dbl1(_cfgReleaseHoverY)),
                F("releaseremovex", rel, null, false, v => { if (ConfigStore.TryDbl(v, 0, 100, out var d)) _cfgReleaseRemoveX = d; }, () => ConfigStore.Dbl1(_cfgReleaseRemoveX)),
                F("releaseremovey", rel, null, false, v => { if (ConfigStore.TryDbl(v, 0, 100, out var d)) _cfgReleaseRemoveY = d; }, () => ConfigStore.Dbl1(_cfgReleaseRemoveY)),
                F("releaseokx", rel, null, false, v => { if (ConfigStore.TryDbl(v, 0, 100, out var d)) _cfgReleaseOkX = d; }, () => ConfigStore.Dbl1(_cfgReleaseOkX)),
                F("releaseoky", rel, null, false, v => { if (ConfigStore.TryDbl(v, 0, 100, out var d)) _cfgReleaseOkY = d; }, () => ConfigStore.Dbl1(_cfgReleaseOkY)),
                F("releaseinterval", rel, "各步骤等待时间 / 间隔，单位毫秒；ReleaseCount = 单次释放数量", true, v => { if (ConfigStore.TryInt(v, 0, int.MaxValue, out var i)) _cfgReleaseInterval = i; }, () => ConfigStore.Int(_cfgReleaseInterval)),
                F("releasehoverwait", rel, null, false, v => { if (ConfigStore.TryInt(v, 0, int.MaxValue, out var i)) _cfgHoverWait = i; }, () => ConfigStore.Int(_cfgHoverWait)),
                F("releasemovewait", rel, null, false, v => { if (ConfigStore.TryInt(v, 0, int.MaxValue, out var i)) _cfgMoveWait = i; }, () => ConfigStore.Int(_cfgMoveWait)),
                F("releasedialogwait", rel, null, false, v => { if (ConfigStore.TryInt(v, 0, int.MaxValue, out var i)) _cfgDialogWait = i; }, () => ConfigStore.Int(_cfgDialogWait)),
                F("releasecount", rel, null, false, v => { if (ConfigStore.TryInt(v, 0, int.MaxValue, out var i)) _cfgReleaseCount = i; }, () => ConfigStore.Int(_cfgReleaseCount)),

                F("starthotkey", rel, "启动 / 停止自动释放的热键", true, v => { if (!string.IsNullOrWhiteSpace(v)) _cfgStartHotkey = v; }, () => _cfgStartHotkey),
                F("stophotkey", rel, null, false, v => { if (!string.IsNullOrWhiteSpace(v)) _cfgStopHotkey = v; }, () => _cfgStopHotkey),

                F("showfirstborn", rel, "魔物列表列头显示：1 = 显示，0 = 隐藏", true, v => BeastVm.ShowFirstBorn = ConfigStore.On(v), () => ConfigStore.Bit(BeastVm.ShowFirstBorn)),
                F("shownameen", rel, null, false, v => BeastVm.ShowNameEn = ConfigStore.NotOff(v), () => ConfigStore.Bit(BeastVm.ShowNameEn)),
                F("showuse", rel, null, false, v => BeastVm.ShowUse = ConfigStore.NotOff(v), () => ConfigStore.Bit(BeastVm.ShowUse)),
                F("poesessid", rel, "POESESSID（程序加密存储，请勿手动修改）", true, v => _cfgSessEnc = v, () => _cfgSessEnc),

                F("nocorpse", perf, "NoCorpse/SkillBlock/SpectreBlock/BossProtect：1 = 开启，0 = 关闭\nParticleLevel 粒子档位：0 = 原版，1 = 少量去除，2 = 大量去除，3 = 全部去除\nMudLevel 泥人档位：0 = 原版，1 = 低级，2 = 中级（贴图占位），3 = 高级（技能粒子音效）", false, v => _uiNoCorpse = ConfigStore.On(v), () => ConfigStore.Bit(_uiNoCorpse)),
                F("particlelevel", perf, null, false, v => { if (ConfigStore.TryInt(v, 0, 3, out var i)) _uiParticleLevel = i; }, () => ConfigStore.Int(_uiParticleLevel)),
                F("mudlevel", perf, null, false, v => { if (ConfigStore.TryInt(v, 0, 3, out var i)) _uiMudLevel = i; }, () => ConfigStore.Int(_uiMudLevel)),
                F("legionprotect", perf, "五军保护（内部开关，界面不显示）：1 = 军团资源只按封顶档位优化，0 = 不保护", true, v => _cfgLegionProtect = ConfigStore.On(v), () => ConfigStore.Bit(_cfgLegionProtect)),
                F("skillblock", perf, null, false, v => _uiSkillBlock = ConfigStore.On(v), () => ConfigStore.Bit(_uiSkillBlock)),
                F("spectreblock", perf, null, false, v => _uiSpectre = ConfigStore.On(v), () => ConfigStore.Bit(_uiSpectre)),
                F("bossprotect", perf, null, false, v => _uiBossProtect = ConfigStore.NotOff(v), () => ConfigStore.Bit(_uiBossProtect)),
                F("selectedskills", perf, "选中的技能 / 灵体 ID 列表，多个用逗号分隔", true, v => { _selectedSkills.Clear(); foreach (var id in ConfigStore.SplitList(v)) _selectedSkills.Add(id); }, () => ConfigStore.JoinList(_selectedSkills)),
                F("selectedspectres", perf, null, false, v => { _selectedSpectres.Clear(); foreach (var id in ConfigStore.SplitList(v)) _selectedSpectres.Add(id); }, () => ConfigStore.JoinList(_selectedSpectres)),
            };
        }

        static ConfigField F(string key, string group, string comment, Action<string> apply, Func<string> read)
            => new ConfigField(key, group, comment, false, apply, read);

        static ConfigField F(string key, string group, string comment, bool blank, Action<string> apply, Func<string> read)
            => new ConfigField(key, group, comment, blank, apply, read);

        void LoadConfig()
        {
            try
            {
                if (!File.Exists(ConfigPath))
                {
                    Log.Info("config.ini 不存在，使用默认配置");
                    RefreshHotkeys();
                    ApplyConfigToUi();
                    return;
                }
                int applied = ConfigStore.Apply(Fields, File.ReadAllText(ConfigPath));
                RefreshHotkeys();
                // 颜色 Id 归一（未知值回退到默认紫）
                _uiMinimapColor = Patches.ColorById(_cfgMinimapColor).Id;
                _diskMinimapColor = _uiMinimapColor;
                _cnSess = CnTrade.UnprotectSess(_cfgSessEnc);
                Log.Info($"配置加载完成 · 生效 {applied}/{Fields.Length} 项 · GameDir={_cfgGameDir} · MarketUrl={_cfgMarketUrl} · MarketCnUrl={_cfgMarketCnUrl} · IntlLeague={(string.IsNullOrWhiteSpace(_cfgIntlLeague) ? "auto" : _cfgIntlLeague)}");
            }
            catch (Exception ex)
            {
                // 读失败时内存字段仍是默认值，绝不能再全量写回覆盖原文件
                // （否则 POESESSID 密文与所有用户设置会被永久抹掉）。
                _cfgLoadFailed = true;
                Log.Warn("配置读取失败: " + ex.Message);
            }
            ApplyConfigToUi();
        }

        void ApplyConfigToUi()
        {
            // 设置页：凭证、联赛、汇率回显
            if (PwdSess != null)
            {
                PwdSess.Password = _cnSess;
                // 只有用户主动点「显示」时才把凭证明文放进隐藏文本框；
                // 启动时无条件写进去等于在内存/可视化树里多留一份明文。
                if (_sessRevealed) TxtSess.Text = _cnSess;
            }
            if (RateInfoText != null) UpdateRateUi();
            if (CboLeague != null && CboLeague.Items.Count == 0)
            {
                CboLeague.Items.Add(_cfgCnLeague);
                CboLeague.SelectedIndex = 0;
            }
            UpdateSessState();
            ApplyDisplayPrefsToUi();
            ApplyPerfUi();
        }

        /// <summary>把五项性能补丁的配置回显到卡片（开关控制档位行显隐）。</summary>
        void ApplyPerfUi()
        {
            // 关键：WPF 的 IsChecked 赋值会「同步」触发 Checked/Unchecked 事件。
            // 必须先用 _loadingPerf 屏蔽事件，再做任何回显赋值。
            // 原实现把 _loadingPerf=true 放在开关赋值之后：TglParticle.IsChecked=true
            // 会当场触发 TglParticle_Changed，此时档位芯片还没赋值（三个都未选中），
            // handler 按「都没选中」算出 3（全部去除）并 SaveConfig，把 config 的档位
            // 从 2 改写成 3；泥人同理（2→3 高级）。UI 显示的档位也随之错乱。
            bool prevLoading = _loadingPerf;
            _loadingPerf = true;
            try
            {
                if (TglNoCorpse != null) TglNoCorpse.IsChecked = _uiNoCorpse;
                if (TglParticle != null) TglParticle.IsChecked = _uiParticleLevel > 0;
                if (TglMud != null) TglMud.IsChecked = _uiMudLevel > 0;
                if (TglSkillBlock != null) TglSkillBlock.IsChecked = _uiSkillBlock;
                if (TglSpectreBlock != null) TglSpectreBlock.IsChecked = _uiSpectre;
                // Boss 保护勾选框在技能配置弹窗里，打开弹窗时由 SkillConfigVm.Load 回显，这里不再直接触碰控件
                foreach (var rb in new[] { ChipParticleLight, ChipParticleHeavy, ChipParticleAll })
                    rb.IsChecked = int.TryParse(rb.Tag as string, out var pv) && pv == _uiParticleLevel;
                foreach (var rb in new[] { ChipMudLow, ChipMudMedium, ChipMudHigh })
                    rb.IsChecked = int.TryParse(rb.Tag as string, out var mv) && mv == _uiMudLevel;
            }
            finally { _loadingPerf = prevLoading; }
            UpdateParticleRow();
            UpdateMudRow();
            UpdateSkillCounts();
        }

        // ---------- 性能补丁事件 ----------
        void MarkPerfChanged()
        {
            if (_loadingPerf) return;
            SaveConfigDeferred();
            QueuePendingRefresh();
        }

        bool _loadingPerf;


        // ---------- 补丁清单 manifest（备份目录，启动秒读，不扫描客户端） ----------

        /// <summary>读取备份目录里的 exilekit_manifest.json，回显本软件上次写回了什么。
        /// 只读本软件自己写的记录，不猜别的工具改动，避免误报。</summary>
        void LoadManifest()
        {
            _perfReset = false;   // 仅标记「本次 LoadManifest 因指纹过期而重置」，下次加载必须重新计算
            _manNoCorpse = _manSkillBlock = _manSpectre = false;
            _manBossProtect = true;
            _manParticleLevel = _manMudLevel = 0;
            _manLegionProtect = false;
            _manSkills = new HashSet<string>(); _manSpectres = new HashSet<string>();
            _manIndexHash = "";
            _manBeastShow = false;
            string mp = ManifestPath;
            // 只有 manifest 文件不存在时才允许按客户端实际内容推断（见 MainWindow.Catalog.cs）；
            // 文件存在但缺 beastshow 字段 = 老版本清单，默认关着，不做兼容推断。
            _manFileExists = mp != null && File.Exists(mp);
            if (!_manFileExists) return;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(mp));
                var r = doc.RootElement;
                if (r.TryGetProperty("indexHash", out var h)) _manIndexHash = h.GetString() ?? "";
                if (r.TryGetProperty("features", out var fs))
                {
                    foreach (var f in fs.EnumerateObject())
                    {
                        string k = f.Name.ToLowerInvariant();
                        switch (k)
                        {
                            case "nocorpse": _manNoCorpse = f.Value.ValueKind == JsonValueKind.True; break;
                            case "particlelevel": _manParticleLevel = f.Value.ValueKind == JsonValueKind.Number ? f.Value.GetInt32() : 0; break;
                            case "mudlevel": _manMudLevel = f.Value.ValueKind == JsonValueKind.Number ? f.Value.GetInt32() : 0; break;
                            case "legionprotect": _manLegionProtect = f.Value.ValueKind == JsonValueKind.True; break;
                            case "skillblock": _manSkillBlock = f.Value.ValueKind == JsonValueKind.True; break;
                            case "spectreblock": _manSpectre = f.Value.ValueKind == JsonValueKind.True; break;
                            case "beastshow": _manBeastShow = f.Value.ValueKind == JsonValueKind.True; break;
                            case "bossprotect": _manBossProtect = f.Value.ValueKind != JsonValueKind.False; break;
                            case "selectedskills": foreach (var x in f.Value.EnumerateArray()) _manSkills.Add(x.GetString()); break;
                            case "selectedspectres": foreach (var x in f.Value.EnumerateArray()) _manSpectres.Add(x.GetString()); break;
                        }
                    }
                }
                Log.Info($"补丁清单已读 · 尸体={_manNoCorpse} 粒子={_manParticleLevel} 泥人={_manMudLevel} 五军保护={_manLegionProtect} 技能={_manSkillBlock} 灵体={_manSpectre} 魔物={_manBeastShow}");
                // 客户端指纹与清单不符 = 上次写回的内容已被覆盖（游戏更新 / 其它工具改过客户端）。
                // 轻量态也能判定：清单指纹与启动快照指纹都在内存里，零成本。
                // 此时五项性能补丁在客户端里已经不存在，界面必须跟着归零，否则会出现
                // 「小地图/去雾显示关闭、粒子/泥人却显示开启」这种自相矛盾的状态。
                bool stale;
                if (_session.IsLight) stale = ManifestHashStale();
                else { try { stale = ManifestHashStale(); } catch { stale = false; } }
                if (stale)
                {
                    Log.Warn("补丁清单指纹与当前客户端不符（游戏更新或其它工具改动），五项性能补丁状态重置为未应用。");
                    ResetPerfToVanilla();
                }
            }
            catch (Exception ex) { Log.Warn("读取补丁清单失败：" + ex.Message); }
        }

        /// <summary>
        /// 客户端被换掉（游戏更新 / 其它工具）后，把五项性能补丁的「上次写回」基准与界面开关一起归零。
        /// 为什么连界面开关一起归零：五项补丁与小地图/去雾/视距一样是写进客户端文件的，
        /// 客户端一变就整体消失，开关必须反映客户端真实状态（小地图那三项本来就是这么做的）。
        /// 勾选清单（魔物 / 技能 / 灵体）属于用户配置，保留不动，重新打开开关即可恢复。
        /// </summary>
        /// <summary>本次加载是否因为「客户端已被换掉」把五项性能补丁归零（供 LoadAsync 修正魔物磁盘基准）。</summary>
        bool _perfReset;

        void ResetPerfToVanilla()
        {
            bool wasOn = _manNoCorpse || _manParticleLevel > 0 || _manMudLevel > 0
                         || _manSkillBlock || _manSpectre || _manBeastShow
                         || _uiNoCorpse || _uiParticleLevel > 0 || _uiMudLevel > 0
                         || _uiSkillBlock || _uiSpectre || _uiBeastShow;

            _manNoCorpse = _manSkillBlock = _manSpectre = false;
            _manParticleLevel = _manMudLevel = 0;
            _manLegionProtect = false;   // config 里的用户偏好保留，只把「上次写回」基准归零
            _manBeastShow = false;
            _manBossProtect = true;

            _uiNoCorpse = _uiSkillBlock = _uiSpectre = _uiBeastShow = false;
            _uiParticleLevel = _uiMudLevel = 0;
            _perfReset = true;

            ApplyPerfUi();      // 内部用 _loadingPerf 压住事件，不会反过来改写配置
            EchoBeastUi();
            QueuePendingRefresh();
            if (!wasOn) return; // 本来就是全关：只把清单指正，不打扰用户

            SaveConfig();
            // 清单立即改成「全部未应用 + 当前客户端指纹」，避免每次启动都重新判定、重复提示
            SaveManifest(_currentIndexHash);
            PostNotice(NoticeLevel.Warning, "客户端已更新 · 补丁状态已重置",
                "五项性能补丁（尸体 / 粒子 / 泥人 / 技能屏蔽 / 灵体 / 魔物）都是写进客户端文件的，" +
                "客户端一变就整体失效，界面上的开关已按「未应用」归零。" +
                "勾选清单仍然保留，重新打开开关后点「应用」即可恢复。");
        }

        /// <summary>
        /// 补丁清单记录的客户端指纹是否已与当前客户端不符。
        /// 轻量态直接用启动快照带来的指纹（内存里，零成本）；完整态缺指纹时实测一次。
        /// 索引路径解析失败时指纹不可信，不做判断（避免把解析失败误报成游戏更新）。
        /// </summary>
        bool ManifestHashStale()
        {
            if (string.IsNullOrEmpty(_manIndexHash)) return false;
            if (_session == null || !_session.PathsAvailable) return false;

            string fp = _currentIndexHash;
            if (string.IsNullOrEmpty(fp) && !_session.IsLight)
            {
                try { fp = _session.IndexFingerprint(); _currentIndexHash = fp; }
                catch { return false; }
            }
            return !string.IsNullOrEmpty(fp) &&
                   !string.Equals(_manIndexHash, fp, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>写回成功后写清单：只记本软件本次写回的功能状态。
        /// indexHashOverride 用于「客户端已变、清单作废」时把基准挪到当前客户端（此时不适合再读客户端指纹）。</summary>
        void SaveManifest(string indexHashOverride = null)
        {
            string mp = ManifestPath;
            if (mp == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(mp));
                // 合并写入：保留文件里已有的 snapshot 等节点，只更新 features / writtenAt / indexHash。
                // 早期版本是整体重写，会把启动快照一起抹掉。
                System.Text.Json.Nodes.JsonObject root;
                try
                {
                    root = File.Exists(mp)
                        ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(mp)) as System.Text.Json.Nodes.JsonObject
                          ?? new System.Text.Json.Nodes.JsonObject()
                        : new System.Text.Json.Nodes.JsonObject();
                }
                catch { root = new System.Text.Json.Nodes.JsonObject(); }

                var f = new System.Text.Json.Nodes.JsonObject
                {
                    ["nocorpse"] = _uiNoCorpse,
                    ["particlelevel"] = _uiParticleLevel,
                    ["mudlevel"] = _uiMudLevel,
                    ["legionprotect"] = _cfgLegionProtect,
                    ["skillblock"] = _uiSkillBlock,
                    ["spectreblock"] = _uiSpectre,
                    ["beastshow"] = _uiBeastShow,
                    ["bossprotect"] = _uiBossProtect,
                    ["selectedskills"] = new System.Text.Json.Nodes.JsonArray(_selectedSkills.Select(x => (System.Text.Json.Nodes.JsonNode)System.Text.Json.Nodes.JsonValue.Create(x)).ToArray()),
                    ["selectedspectres"] = new System.Text.Json.Nodes.JsonArray(_selectedSpectres.Select(x => (System.Text.Json.Nodes.JsonNode)System.Text.Json.Nodes.JsonValue.Create(x)).ToArray()),
                };
                root["version"] = StartupSnapshot.CurrentVersion;
                root["writtenAt"] = DateTime.Now.ToString("o");
                root["features"] = f;
                try
                {
                    // 有外部给定的指纹就用它：归零场景下客户端已经被换掉，再读一次既没意义也更慢
                    string fp = indexHashOverride;
                    if (string.IsNullOrEmpty(fp) && _session != null) fp = _session.IndexFingerprint();
                    if (!string.IsNullOrEmpty(fp))
                    {
                        root["indexHash"] = fp;
                        _currentIndexHash = fp;   // 写回后 index 已变化，同步给启动快照
                        _manIndexHash = fp;       // 基准同步，避免同一会话里反复判定成「已过期」
                    }
                }
                catch { }
                string tmp = mp + ".tmp";
                File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                    new UTF8Encoding(false));
                File.Move(tmp, mp, overwrite: true);
                _manNoCorpse = _uiNoCorpse; _manParticleLevel = _uiParticleLevel; _manMudLevel = _uiMudLevel;
                _manLegionProtect = _cfgLegionProtect;
                _manSkillBlock = _uiSkillBlock; _manSpectre = _uiSpectre; _manBossProtect = _uiBossProtect;
                _manBeastShow = _uiBeastShow; _manFileExists = true;
                _manSkills = new HashSet<string>(_selectedSkills); _manSpectres = new HashSet<string>(_selectedSpectres);
                Log.Info("补丁清单已写入：" + mp);
            }
            catch (Exception ex) { Log.Warn("写入补丁清单失败：" + ex.Message); }
        }

        /// <summary>把三个显示选项回显到下拉里的开关（回显期间禁用 Changed 处理）。</summary>
        void ApplyDisplayPrefsToUi()
        {
            // 三个开关在魔物配置弹窗里：回显时由视图自己压住 Checked/Unchecked 事件，避免误触发保存
            BeastConfigView.SyncDisplayOpts();
            Raise(nameof(DisplayPrefsBadge));
        }

        DispatcherTimer _cfgSaveTimer;

        /// <summary>立即落盘。用于用户明确点了「保存」这类不能延迟的场合。</summary>
        void SaveConfig()
        {
            _cfgSaveTimer?.Stop();   // 已有最新状态要写，防抖那一发不必再重复一次
            WriteConfig();
        }

        /// <summary>合并连续的隐式改动（连拨几个开关、换颜色芯片）：每次都同步写盘会在 UI 线程上
        /// 反复落盘。停止改动 500ms 后写一次；窗口关闭时由 FlushConfig 冲刷，不会丢配置。</summary>
        void SaveConfigDeferred()
        {
            if (_exeDir == null) return;
            if (_cfgSaveTimer == null)
            {
                _cfgSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _cfgSaveTimer.Tick += (s, e) => { _cfgSaveTimer.Stop(); WriteConfig(); };
            }
            _cfgSaveTimer.Stop();
            _cfgSaveTimer.Start();
        }

        /// <summary>窗口关闭前把还停在防抖窗口里的配置写出去。</summary>
        void FlushConfig()
        {
            if (_cfgSaveTimer == null || !_cfgSaveTimer.IsEnabled) return;
            _cfgSaveTimer.Stop();
            WriteConfig();
        }

        void WriteConfig()
        {
            if (_exeDir == null) return; // XAML 初始化触发 SelectionChanged 时 exe 目录尚未赋值
            if (_cfgLoadFailed) return;  // 读失败后禁止用默认值覆盖磁盘上仍完好的配置
            try
            {
                // 原子写：先写同目录临时文件再 Move 覆盖，避免写盘中断留下截断的 config
                var lines = ConfigStore.Serialize(Fields, ConfigHeader);
                // 临时文件名带 pid，避免两个实例同时保存时抢同一个 .tmp 导致这次保存丢失
                string tmp = ConfigPath + "." + Environment.ProcessId + ".tmp";
                File.WriteAllLines(tmp, lines);
                File.Move(tmp, ConfigPath, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Warn("配置写入失败: " + ex.Message);
                // 明确告知用户，避免「已保存」的错觉
                if (_uiReady) SetStatus(NoticeLevel.Warning, "配置保存失败，请检查目录权限（" + ex.Message + "）");
            }
        }
    }
}
