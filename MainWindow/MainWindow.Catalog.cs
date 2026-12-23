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
        // ---------- 数据 ----------
        /// <summary>加载内置野兽资料库，全局只执行一次；返回共享的 Task 供 LoadAsync await。
        /// 结果始终在 UI 线程写回 _catalog，后台线程绝不触碰该字段。</summary>
        Task LoadCatalogAsync() => _catalogTask ??= LoadCatalogCoreAsync();

        async Task LoadCatalogCoreAsync()
        {
            try
            {
                var p = Path.Combine(_exeDir, "Assets", "beasts.json");
                if (File.Exists(p))
                {
                    var loaded = await Task.Run(() => BeastsCatalog.Load(File.ReadAllText(p)));
                    _catalog = loaded;
                    Log.Info($"内置野兽数据加载完成（{_catalog.Count} 条）");
                }
                else Log.Warn("Assets\\beasts.json 缺失");
            }
            catch (Exception ex)
            {
                Log.Error("内置野兽数据加载失败", ex);
                SetStatus(NoticeLevel.Error, "内置野兽数据加载失败: " + ex.Message);
            }
        }

        /// <summary>加载客户端。forceFull=true 时忽略启动快照，重新完整检测并重建快照。返回是否成功。</summary>
        async Task<bool> LoadAsync(string dir = null, bool forceFull = false)
        {
            var gameDir = Utils.TextFormat.NormalizeDir(dir ?? _cfgGameDir);
            if (string.IsNullOrWhiteSpace(gameDir))
            {
                // 首次启动（尚未选择目录）：不加载，表格区显示引导文案
                SetBusy(false);
                SetStatus("");
                ShowEmptyHint("尚未加载数据。\n到「设置 → 客户端状态缓存」重新选择目录后开始。");
                return false;
            }
            try
            {
                Log.Info($"开始加载客户端数据 · {gameDir}");
                var sw = Stopwatch.StartNew();
                // 资料库必须在 Attach 前就绪：共享同一 Task，杜绝后台读半初始化字典
                await LoadCatalogAsync();

                // 启动快照：命中则完全不读取客户端文件（只比对 index 元数据），
                // 魔物清单与画面增强状态都从补丁清单的 snapshot 节点恢复。
                string manifestPath = StartupSnapshotStore.ManifestPath(gameDir);
                // 客户端轻量指纹（版本号 + index 元数据，约 6ms，不读内容）：
                // 同时供快照归因、目录徽标版本号、原版备份适用性检查使用。
                var stamp = StartupSnapshotStore.ReadClientStamp(gameDir);
                ClientChange change = null;
                StartupSnapshot snap = null;
                if (!forceFull) snap = StartupSnapshotStore.TryLoad(manifestPath, gameDir, out change);
                // 快照命中时恢复只需几十毫秒，不弹加载遮罩，避免「点使用此目录后又开始加载」的闪烁；
                // 需要完整解析（首次 / 游戏更新 / 重新检测）才显示加载态。
                if (snap == null) SetBusy(true, "正在加载客户端数据…");
                GameSession session;
                Task<PatchStateResult> probeTask = null;

                if (snap != null)
                {
                    session = GameSession.FromSnapshot(gameDir, snap);
                    _currentIndexHash = snap.IndexHash;
                    // 写回只认红兽行（GameSession.OriginalRedRows），分类来自野兽资料。
                    // 旧版本写的快照可能没带 beast_type（缺省 normal），那样整项会失效，
                    // 这里用与完整解析路径相同的匹配逻辑补挂一次。
                    if (session.OriginalRedRows().Count == 0)
                    {
                        var catalog = _catalog;
                        await Task.Run(() => session.AttachCatalog(catalog));
                        Log.Info($"启动快照缺少野兽分类 · 已用资料库补挂 · 红 {session.OriginalRedRows().Count} 行");
                    }
                    Log.Info($"启动快照命中 · {snap.Rows.Count} 行 · env {snap.EnvFiles.Count} 个 · 未读取客户端文件");
                }
                else
                {
                    // 未命中（首次运行 / 客户端已变化 / 手动重新检测）：完整解析索引 + 子进程状态检测。
                    // 两份索引各自解析（墙钟时间基本重叠），子进程结束即退出，堆段随进程销毁。
                    probeTask = StartPatchStateProbeAsync(gameDir, _uiMinimapColor);
                    session = await Task.Run(() => new GameSession(gameDir));
                    var catalog = _catalog;   // UI 线程取值，后台只读局部副本
                    await Task.Run(() => session.AttachCatalog(catalog));
                }
                // 换目录 / 重新检测前先释放旧会话的 bundle 内存映射句柄，
                // 否则旧索引的 MMF 会一直挡住平台覆盖文件（句柄只能等终结器）。
                if (!ReferenceEquals(_session, session))
                    _session?.ClearAllExtractCaches();
                _session = session;
                // 只读备份目录里本软件上次写回的补丁清单（秒读，不扫描客户端），作为待应用比对基准
                LoadManifest();
                _priceSort = -1; // 默认按价格降序
                RebuildVm();
                sw.Stop();
                int firstBorn = _all.Count(x => x.IsFirstBorn);
                Log.Info($"初子识别 · {firstBorn}/4" +
                         (firstBorn == 4 ? "" : " · 未全部命中，请检查客户端 MonsterVarieties 关联"));
                Log.Info($"{(snap != null ? "快照恢复完成" : "解析完成")} · {session.Rows.Count} 行 · 红 {_all.Count(x => x.Source.BeastType == "red")} · " +
                         $"黄 {_all.Count(x => x.Source.BeastType == "yellow")} · {sw.ElapsedMilliseconds}ms");
                _diskShown = session.Rows.ToDictionary(r => r.Row, r => r.Shown); // 磁盘勾选快照（改动比对基准）
                // 写回口径自检：只有资料标红的行允许改，其余行一个字节都不碰。
                // 「非红兽却处于显示」多半是旧版本「全部恢复显示」写坏的行，本版本不再触碰，
                // 只能靠顶部「还原」或游戏内修复文件复原——这里明确记一笔，免得当成正常状态。
                var redRowIds = session.OriginalRedRows();
                var baseline = session.BeastBaseline();
                Log.Info($"魔物写回口径 · 可写红兽 {baseline.red} 行 · 其中当前隐藏 {baseline.redHidden} 行 · " +
                         $"非红兽却为显示 {baseline.nonRedShown} 行" +
                         (baseline.nonRedShown > 0 ? "（本版本不会改这些行，如需修正请用顶部「还原」或游戏内修复文件）" : ""));
                if (baseline.red == 0)
                    Log.Warn("野兽资料没匹配到任何红兽行：魔物显示项将被跳过，不会写回客户端");
                // 客户端已被换掉（五项补丁整体失效，见 ResetPerfToVanilla）：魔物在实际客户端里已经全部恢复显示，
                // 快照/旧解析里那份「隐藏了 N 个」不能当真。用户的勾选清单（session.Rows.Shown）保留不动，
                // 只把「客户端实际状态」标成全显示，否则会凭空多出一项「魔物还原」的待应用。
                //
                // 快照路径同理，而且必须每次都修正、不能只在 ResetPerfToVanilla 那一次修：
                // 快照行里的 shown 是「上次检测时客户端的隐藏态」（即本工具上次写回的结果），
                // 游戏更新换掉客户端后这份内容就过期了，但快照的 index 戳已经被重写过、不会再失配。
                // 清单 features.beastshow 才是「上次写回有没有真的留下隐藏」的权威记录：
                // false = 客户端应当全显示。以它为准，否则下次启动又会凭空多出一项「魔物还原」。
                bool beastVanillaInClient = _perfReset || (snap != null && !_manBeastShow);
                if (beastVanillaInClient)
                {
                    foreach (var k in _diskShown.Keys.ToList()) _diskShown[k] = true;
                    QueuePendingRefresh();
                }
                // 只有备份目录里根本没有 manifest 文件（首次使用）才读客户端实际内容推断开关状态；
                // manifest 存在但缺 beastshow 字段 = 老版本清单，不再兼容，一律按默认关着。
                // 只认红兽行：原版客户端里黄兽 / 普通行本来就是「不显示」，不能拿来推断开关。
                if (!_manFileExists &&
                    session.Rows.Any(r => redRowIds.Contains(r.Row) &&
                                          _diskShown.TryGetValue(r.Row, out var d) && !d))
                {
                    _manBeastShow = true;
                    Log.Info("无补丁清单 · 按客户端实际隐藏的红兽行推断魔物开关为「已启用」");
                }
                EchoBeastUi();
                SetStatus("");
                SetDirChip(gameDir, stamp.ClientVersion);

                if (snap != null)
                {
                    RestoreFromSnapshot(snap);
                }
                else
                {
                    // 先检测补丁状态再撤 loading：检测要扫 1400+ 个 env 文件（约 2 秒），
                    // 否则界面先恢复可操作、画面增强开关还是默认关闭，2 秒后才跳成真实值。
                    SetBusy(true, "正在检测客户端状态…");
                    await InitPatchStateAsync(gameDir, probeTask);
                    SaveStartupSnapshot();   // 完整检测后落盘，下次启动直接命中
                }
                SetBusy(false);
                // 客户端版本归因与备份适用性：都只读元数据，不触发任何客户端文件解析
                NotifyClientChange(change, stamp);
                CheckBackupFreshness(stamp);
                _ = RefreshPricesAsync(true); // 静默拉行情：缓存新鲜则零请求，否则一次条件请求（304 也走缓存）
                return true;
            }
            catch (Exception ex)
            {
                SetBusy(false);
                if (_session == null) // 尚无数据：恢复空态引导（加载态曾临时隐藏它）
                    ShowEmptyHint("尚未加载数据。\n到「设置 → 客户端状态缓存」重新选择目录后开始。");
                Log.Error("客户端解析失败（dir=" + (dir ?? _cfgGameDir) + "）", ex);
                ShowResult(false, "加载失败：" + ex.Message +
                                  "\n\n请确认所选目录是流放之路客户端（含 Bundles2\\_.index.bin）。");
                return false;
            }
        }

        /// <summary>从启动快照恢复画面增强三项状态与待应用基准，不触碰客户端文件。</summary>
        void RestoreFromSnapshot(StartupSnapshot s)
        {
            _envFiles = new List<string>(s.EnvFiles ?? new List<string>());
            _affFiles = new List<string>(s.AffFiles ?? new List<string>());
            _diskMinimap = s.Minimap;
            _diskMinimapColor = string.IsNullOrEmpty(s.MinimapColor) ? _uiMinimapColor : s.MinimapColor;
            _minimapNeedsRepair = s.MinimapNeedsRepair;
            _diskFog = s.Fog;
            _diskViewOn = s.ViewOn;
            _diskViewMult = s.ViewMult;
            _diskViewRaw = s.ViewRaw;
            InitStoreBaseline(_session.GameDir, s.IndexHash);
            EchoPatchUi();
            RefreshPendingUi();
            Log.Info($"补丁状态（启动快照） · 小地图={_diskMinimap}({_diskMinimapColor}) · 去雾={_diskFog} · " +
                     $"视距={(_diskViewOn ? "×" + _diskViewRaw.ToString("0.##") : "关")}");
        }

        /// <summary>PatchStore 版本基线：客户端 index 指纹变了就作废旧纯净内容。</summary>
        void InitStoreBaseline(string gameDir, string fp)
        {
            _store = PatchStore.Load();
            if (!_store.IsForGame(gameDir, fp))
                _store = new PatchStore { GameDir = gameDir, IndexHash = fp ?? "" };
        }

        /// <summary>把当前会话的魔物清单与画面增强状态写进补丁清单的 snapshot 节点。</summary>
        void SaveStartupSnapshot()
        {
            string mp = ManifestPath;
            if (mp == null || _session == null) return;
            try
            {
                var s = new StartupSnapshot
                {
                    GameDir = _session.GameDir,
                    IndexHash = _currentIndexHash ?? "",
                    PathsAvailable = _session.PathsAvailable,
                    BestiaryPath = _session.BestiaryPath ?? "",
                    BestiaryBytesBase64 = _session.BestiaryBytes == null
                        ? "" : Convert.ToBase64String(_session.BestiaryBytes),
                    BestiaryRowSize = _session.BestiaryRowSize,
                    BestiaryToggleOffset = _session.BestiaryToggleOffset,
                    EnvFiles = new List<string>(_envFiles),
                    AffFiles = new List<string>(_affFiles),
                    Minimap = _diskMinimap,
                    MinimapColor = _diskMinimapColor ?? "purple",
                    MinimapNeedsRepair = _minimapNeedsRepair,
                    Fog = _diskFog,
                    ViewOn = _diskViewOn,
                    ViewMult = _diskViewMult,
                    ViewRaw = _diskViewRaw,
                    WrittenAt = DateTime.Now.ToString("o"),
                };
                foreach (var r in _session.Rows)
                    s.Rows.Add(new SnapshotRow
                    {
                        Row = r.Row, Name = r.Name ?? "", MonsterId = r.MonsterId ?? "",
                        Shown = r.Shown, MvKey = r.MvKey, IconBase = r.IconBase ?? "",
                        BeastType = r.BeastType ?? "normal", Use = r.Use ?? "", NameEn = r.NameEn ?? "",
                    });
                StartupSnapshotStore.Stamp(_session.GameDir, s);
                StartupSnapshotStore.Write(mp, s);
                Log.Info($"启动快照已写入 · {s.Rows.Count} 行 · env {s.EnvFiles.Count} 个 · " +
                         $"小地图={s.Minimap} · 去雾={s.Fog} · 视距={(s.ViewOn ? "×" + s.ViewMult : "关")}");
            }
            catch (Exception ex) { Log.Warn("写入启动快照失败：" + ex.Message); }
        }

        void RebuildVm()
        {
            _all.Clear();
            if (_session != null)
                foreach (var r in _session.Rows)
                    _all.Add(new BeastVm { Source = r });
            ApplyView();
        }

        /// <summary>当前筛选条件下可见的行（红魔物 + 初子开关 + 名称过滤 + 价格排序）。</summary>
        List<BeastVm> FilteredVm()
        {
            IEnumerable<BeastVm> view = _all.Where(x =>
                x.Source.BeastType == TargetType &&
                (BeastVm.ShowFirstBorn || !x.IsFirstBorn));   // 初子默认隐藏，开启后才进列表

            // 名称过滤：中文名 Name 或英文名 NameEn 包含关键词（不区分大小写）。
            // 与「展示英文」解耦：关掉英文名显示后，仍可按英文名搜索。
            if (!string.IsNullOrEmpty(_nameFilter))
            {
                view = view.Where(x =>
                    (x.Source.Name?.IndexOf(_nameFilter, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (x.Source.NameEn?.IndexOf(_nameFilter, StringComparison.OrdinalIgnoreCase) >= 0));
            }

            // 无价行 PriceChaos=NaN，NaN 的比较恒为 false 会导致组内顺序不确定；
            // 用 0 作排序键（无价行已被前一层分到组 1），保证稳定。
            if (_priceSort == 1)
                view = view.OrderBy(x => x.Source.HasPrice ? 0 : 1)
                           .ThenBy(x => x.Source.HasPrice ? x.Source.PriceChaos : 0);
            else if (_priceSort == -1)
                view = view.OrderBy(x => x.Source.HasPrice ? 0 : 1)
                           .ThenByDescending(x => x.Source.HasPrice ? x.Source.PriceChaos : 0);

            var list = view.ToList();
            // 开启初子时置顶：OrderBy 是稳定排序，组内仍保持上面的价格顺序
            if (BeastVm.ShowFirstBorn)
                list = list.OrderByDescending(x => x.IsFirstBorn).ToList();
            return list;
        }

        void ApplyView()
        {
            if (_session == null)
            {
                BeastConfigView.SetItems(null);
                return; // 未加载时空态文案由 LoadAsync 控制
            }

            var list = FilteredVm();
            BeastConfigView.SetItems(list);
            ShowEmptyHint(list.Count == 0
                ? "没有符合条件的野兽。\n试试清空名称过滤关键词" +
                  (BeastVm.ShowFirstBorn ? "。" : "；初子已隐藏，可在「名称」列头的筛选图标里开启。")
                : null);
            UpdateShowHeader();
        }

        /// <summary>表头三态复选框：全选 / 部分选中 / 全部没选中。</summary>
        void UpdateShowHeader()
        {
            if (_session == null) return;
            var rows = FilteredVm();
            bool any = rows.Any(x => x.Source.Shown);
            bool all = rows.Count > 0 && rows.All(x => x.Source.Shown);
            BeastConfigView.SetHeaderState(all ? true : (any ? (bool?)null : false),
                all ? "全选（点击取消全选）" : (any ? "部分选中（点击取消全选）" : "全部没选中（点击全选）"));
        }

        /// <summary>点表头复选框：只有「全部没选中」时变全选，其余状态变取消全选。</summary>
        void ToggleHeaderShow()
        {
            if (_session == null) return;
            var rows = FilteredVm();
            if (rows.Count == 0) { UpdateShowHeader(); return; }

            bool select = !rows.Any(x => x.Source.Shown);
            foreach (var vm in rows)
                if (vm.Shown != select) vm.Shown = select;

            Log.Info($"表头批量{(select ? "全选" : "取消全选")} · {rows.Count} 行");
            UpdateShowHeader();
        }

        /// <summary>空态引导文案（null = 隐藏）。加载态由 SetBusy 临时压住。</summary>
        void ShowEmptyHint(string text) => BeastConfigView.SetEmptyHint(text);

        // ---------- 名称列头「显示选项」 ----------
        /// <summary>三个显示开关变化：即时刷新列表与用途浮层，并落盘 config.ini。</summary>
        void ApplyDisplayOpts()
        {
            if (!_uiReady) return;
            BeastConfigView.ReadDisplayOpts(out bool firstBorn, out bool nameEn, out bool use);
            BeastVm.ShowFirstBorn = firstBorn;
            BeastVm.ShowNameEn = nameEn;
            BeastVm.ShowUse = use;
            foreach (var vm in _all) vm.Refresh();   // 英文名显隐 / 名称底色
            if (!BeastVm.ShowUse) BeastConfigView.CloseUsePopup();
            ApplyView();
            Raise(nameof(DisplayPrefsBadge));
            SaveConfigDeferred();
            Log.Info($"显示选项 · 初子={BeastVm.ShowFirstBorn} · 英文={BeastVm.ShowNameEn} · 用途={BeastVm.ShowUse}");
        }

        /// <summary>名称过滤：输入即生效（同时匹配中文 Name 与英文 NameEn）。</summary>
        void OnFilterChanged(string text)
        {
            _nameFilter = text ?? "";
            if (_session != null) ApplyView();
        }

        /// <summary>复制已勾选（显示）的魔物名称，多个用 "|" 分割；名称含空格的用双引号包裹；排除初子。</summary>
        void CopyShownNames()
        {
            var names = _all.Where(x => x.Source.Shown && !x.IsFirstBorn)
                            .Select(x => string.IsNullOrEmpty(x.Source.Name) ? x.Source.NameEn : x.Source.Name)
                            .Where(n => !string.IsNullOrWhiteSpace(n))
                            .Select(n => n.Contains(' ') ? "\"" + n + "\"" : n)
                            .ToList();
            if (names.Count == 0) return;

            try
            {
                Clipboard.SetText(string.Join("|", names));
                Log.Info($"复制已选中魔物名称 · {names.Count} 个");
            }
            catch (Exception ex)
            {
                Log.Error("复制已选中魔物名称失败", ex);
            }
        }
    }
}
