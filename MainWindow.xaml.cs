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
    public partial class MainWindow : Window, INotifyPropertyChanged
    {
        /// <summary>顶部价格输入框 / 应用按钮 / 行情刷新按钮是否可用（有数据且非加载中）。</summary>
        public bool ToolbarEnabled
        {
            get => _toolbarEnabled;
            private set
            {
                if (_toolbarEnabled == value) return;
                _toolbarEnabled = value;
                Raise(nameof(ToolbarEnabled));
            }
        }

        bool _toolbarEnabled;

        /// <summary>是否正在获取行情（驱动列头图标自转）。</summary>
        public bool PriceSpinning
        {
            get => _priceSpinning;
            private set
            {
                if (_priceSpinning == value) return;
                _priceSpinning = value;
                Raise(nameof(PriceSpinning));
            }
        }

        bool _priceSpinning;

        public event PropertyChangedEventHandler PropertyChanged;

        void Raise(string prop) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));

        GameSession _session;

        readonly List<BeastVm> _all = [];

        Dictionary<string, JsonElement> _catalog = [];

        // 资料库加载只做一次并被所有 LoadAsync 共享，避免启动双管线并发读写 _catalog
        Task _catalogTask;

        int _priceSort = -1; // 0=无 1=升序 -1=降序（默认降序：高价值在前）

        string _exeDir;

        // 名称过滤关键词（中文/英文，同时匹配 Name 与 NameEn）
        string _nameFilter = "";

        // config.ini（key=value，忽略节名）
        // GameDir 默认为空：首次启动不预填，用户在菜单里选择后才写入 config.ini
        string _cfgGameDir = "";
        bool _cfgLoadFailed;   // config.ini 读取失败：禁止用内存默认值回写覆盖磁盘配置
        bool _writeRunning;    // 写回/还原事务进行中：Closing 必须拦截

        // 启动即后台扫描客户端路径；风险声明确认时结果通常已经就绪
        Task<List<ClientPathCandidate>> _clientScanTask;

        // 市集搜索链接模板：{q}=URL 编码的完整查询 JSON，{name}=URL 编码的野兽英文名
        // 国际服（poe.com 网页市集）
        string _cfgMarketUrl = "https://www.pathofexile.com/trade/search/Allflame?q={q}";

        // 国服（腾讯网页市集，路径里的赛季名随赛季更新，可自行在 config.ini 修改）
        string _cfgMarketCnUrl = "https://poe.game.qq.com/trade/search/S30赛季?q={q}";

        // poe.ninja 国际服联赛 id（空 = 自动取当前赛季，如 Allflame；填 Standard 看永久区）
        string _cfgIntlLeague = "";

        // —— 国服官方市集（价格查询）——
        string _cfgSessEnc = "";              // POESESSID（DPAPI 密文，存 config.ini）

        string _cfgCnLeague = "永久";         // 查询用联赛（永久 / 赛季）

        double _cfgDivineRate = 800;          // 1 神圣石 = N 混沌石（仅用于折算统计）

        double _cfgChromaRate = 0;            // 1 幻色石 = N 混沌石（设置页展示，随物价接口更新）

        // 五军保护：config.ini 里的内部开关（界面不显示），军团资源按封顶档位处理。
        // 默认开启；只有显式写 LegionProtect=0（或 false）才关闭。
        bool _cfgLegionProtect = true;

        string _cnSess = "";                  // 内存中的明文凭证

        bool _sessRevealed;                   // 凭证是否明文显示

        bool _leagueLoading;                  // 联赛列表填充中（避免误存配置）

        BeastVm _priceVm;                     // 价格弹窗对应的魔物

        // 固定只处理红魔物（类型下拉框已移除）
        const string TargetType = "red";

        // ---------- 名称列头显示选项 ----------
        bool _uiReady;               // 构造完成，才允许下拉开关变更生效

        /// <summary>有任一显示选项偏离默认时，列头筛选图标显示小蓝点。</summary>
        public Visibility DisplayPrefsBadge => (BeastVm.ShowFirstBorn || !BeastVm.ShowNameEn || !BeastVm.ShowUse)
            ? Visibility.Visible : Visibility.Collapsed;

        // ---------- 画面增强（补丁）状态 ----------
        PatchStore _store = new();

        bool _diskMinimap, _diskFog, _diskViewOn;   // 客户端当前实际状态

        bool _minimapNeedsRepair;                   // 旧版补丁带 return，回城后失效，需重写 visibility 着色器

        int _diskViewMult = 3;

        double _diskViewRaw = 3;                    // 客户端实际倍数的原始值（可能不在 2/3/4/5）

        bool _uiMinimap, _uiFog, _uiViewOn;         // UI 目标状态（加载后回显磁盘状态）

        int _uiViewDist;                            // 0 = 使用客户端真实值（默认，不改动）

        // 小地图迷雾颜色（预设 Id：purple/pink/orange/blue/white）
        string _cfgMinimapColor = "purple";

        string _uiMinimapColor = "purple";

        string _diskMinimapColor = "purple";

        Dictionary<int, bool> _diskShown = new();   // 加载时各魔物行的磁盘勾选快照

        List<string> _envFiles = new(), _affFiles = new();

        List<FileWrite> _planWrites = new();

        List<ApplyItemVm> _planItems = new();

        bool _updatingFog;

        bool _updatingColor;   // 颜色芯片回显中（不触发保存/待应用重算）

        bool _updatingView;    // 视距开关/芯片回显中（不触发保存/待应用重算）

        bool _planBusy;   // 正在后台构建改动预览（防重入，避免按钮闪隐）

        // ---------- 性能补丁（五项）状态 ----------
        bool _uiNoCorpse, _uiSkillBlock, _uiSpectre, _uiBossProtect = true;

        int _uiParticleLevel, _uiMudLevel;   // 0=关闭; 粒子1/2/3, 泥人1/2/3

        PerformancePatches.SkillMap _skillMap;

        readonly HashSet<string> _selectedSkills = new(), _selectedSpectres = new();

        HashSet<string> _autoSelectedSkills = new(), _autoSelectedSpectres = new(); // 满足选中条件但无写入的项，写回后自动取消勾选

        string _configuringGroup = "";   // 当前弹窗对应分组 id

        List<SkillItemVm> _configItems = new();

        CancellationTokenSource _verifyCts;   // 技能路径核对的取消源（弹窗关闭/重开时取消）

        // manifest 回显：上次本软件写回的性能补丁状态（只读备份目录里的 exilekit_manifest.json）
        bool _manNoCorpse, _manSkillBlock, _manSpectre, _manBossProtect = true;

        // 魔物显示控制总开关：UI 目标 / manifest 记录的上次写回状态。
        // 关闭 = 客户端全部魔物恢复显示（与「技能屏蔽」关闭即还原的语义一致）。
        bool _uiBeastShow, _manBeastShow;

        // 备份目录里是否真的存在 manifest 文件。
        // 只有「manifest 文件不存在」才按客户端实际内容推断状态（首次使用）；
        // manifest 存在但缺字段 = 老版本清单，一律按默认关着处理，不做旧版本兼容推断。
        bool _manFileExists;

        int _manParticleLevel, _manMudLevel;
        bool _manLegionProtect;   // 上次写回时五军保护是否开启（manifest features.legionprotect）

        string _manIndexHash = "";

        HashSet<string> _manSkills = new(), _manSpectres = new();

        /// <summary>当前会话的客户端索引指纹。轻量态来自启动快照，避免为校验再读 78MB 游戏文件。</summary>
        string _currentIndexHash;

        string ManifestPath => _session == null ? null : Path.Combine(_session.BackupRoot, GameSession.ExileKitManifestFileName);

        /// <summary>整体还原后清除补丁清单：客户端已回到最初状态，下次启动不该再显示待应用。</summary>
        void ClearManifest()
        {
            string mp = ManifestPath;
            if (mp == null) return;
            try { if (File.Exists(mp)) File.Delete(mp); } catch (Exception ex) { Log.Warn("清除补丁清单失败：" + ex.Message); }
            _manNoCorpse = _manSkillBlock = _manSpectre = false;
            _manBossProtect = true;
            _manParticleLevel = _manMudLevel = 0;
            _manLegionProtect = false;
            _manIndexHash = "";
            _manBeastShow = false;
            _manFileExists = false;
            _manSkills = new HashSet<string>();
            _manSpectres = new HashSet<string>();
        }

        void OnShownChanged()
        {
            QueuePendingRefresh();
            QueueShownDerivedRefresh();
        }

        public MainWindow()
        {
            InitializeComponent();
            InitializeOverflow(); // 按代码级配置把指定卡片收进「更多」
            // 释放设置弹窗：视图模型由宿主创建（保存 / 取消 / 坐标预览都要窗口级能力）
            _releaseVm = new ReleaseSettingsVm(ApplyReleaseSettings, CloseReleaseSettings, ToggleCoordinatePreview);
            ReleaseView.DataContext = _releaseVm;
            // 结果 / 确认弹窗与写入进度遮罩：宿主只提供「收起遮罩」这一个能力
            _resultVm = new ResultVm(CloseResult);
            ResultView.DataContext = _resultVm;
            _writeBusyVm = new WriteBusyVm();
            WriteBusyView.DataContext = _writeBusyVm;
            // 国服价格弹窗：宿主提供「收起遮罩」与「重新发起查询」两个能力
            _priceDialogVm = new PriceVm(ClosePriceOverlay, () => _ = RunPriceQueryAsync());
            PriceView.DataContext = _priceDialogVm;
            // 应用预览弹窗：宿主提供「收起遮罩」与「执行写回」两个能力
            _previewVm = new PreviewVm(ClosePreview, ConfirmPreview);
            PreviewView.DataContext = _previewVm;
            // 技能 / 灵体配置弹窗：宿主提供「取消」与「确定后写回选中集合」两个能力
            _skillConfigVm = new SkillConfigVm(ApplySkillConfig, CancelSkillConfig);
            SkillConfigView.DataContext = _skillConfigVm;
            // 启动风险确认：勾选并点「确定并进入」后收起最高层遮罩，才允许用户操作主界面
            RiskView.Confirmed += () =>
            {
                RiskOverlay.Visibility = Visibility.Collapsed;
                Log.Info("用户已确认启动风险声明");
                _ = ShowClientPickerAsync();
            };
            ClientPickerView.Confirmed += OnClientPathConfirmed;
            ClientPickerView.ManualRequested += OnClientPathManual;
            ClientPickerView.Cancelled += () => ClientPickerOverlay.Visibility = Visibility.Collapsed;
            // 魔物配置弹窗：表格自己管滚动条 / 浮层 / 列宽，宿主只接数据与业务回调
            BeastConfigView.FilterChanged += OnFilterChanged;
            BeastConfigView.DisplayOptsChanged += ApplyDisplayOpts;
            BeastConfigView.HeaderShowClicked += ToggleHeaderShow;
            BeastConfigView.RefreshPricesRequested += () => _ = RefreshPricesAsync(false);
            BeastConfigView.CopyNamesRequested += CopyShownNames;
            BeastConfigView.ReleaseSettingsRequested += OpenReleaseSettings;
            BeastConfigView.CloseRequested += CloseBeastConfig;
            BeastConfigView.QueryCnPriceRequested += QueryCnPrice;
            BeastConfigView.OpenMarketRequested += (vm, cn) =>
            {
                if (cn) OpenMarketCn(vm); else OpenMarketGlobal(vm);
            };
            _exeDir = AppDomain.CurrentDomain.BaseDirectory;
            Log.Info($"启动 · exe={_exeDir} · 管理员={GameInput.IsSelfElevated()}");
            LoadConfig();
            InitThemeCombo(); // 回显已保存的主题选中态（LoadConfig 已应用主题画刷）
            SaveConfig(); // 默认值落盘（首次启动即生成带默认配置的 config.ini）
            _ = RefreshCnRatesAsync(); // 启动查一次国服汇率（神圣石 / 幻色石 → 混沌石）
            _clientScanTask = ClientPathScanner.ScanAsync(_cfgGameDir); // 后台扫描，不阻塞风险确认
            BeastVm.ShownChanged += OnShownChanged;
            BtnApplyTop.Content = "应用";
            SetBusy(false); // 初始：未加载 → 价格输入框/按钮全部禁用
            // 全局键轮询：按配置的开启 / 停止快捷键触发释放
            StartHotkeyPoll();
            // 写回 / 还原期间禁止关窗：WPF 关窗即杀进程，后台事务的 catch 回滚根本不会执行，
            // 可能把客户端留在「索引与 bundle 不一致」的半写回态。
            Closing += (s, e) =>
            {
                if (!_writeRunning) return;
                e.Cancel = true;
                ShowResult(false, "正在写回或还原客户端，不能关闭软件。\n请等待当前操作完成后再关闭，以免客户端处于半写回状态。");
            };
            Closed += (s, e) =>
            {
                _releaseRunning = false;
                BeastVm.ShownChanged -= OnShownChanged;   // 静态事件不退订会持有窗口实例
                _releaseCts?.Cancel();   // 由 StartRelease 的 finally 负责 Dispose
                CancelSkillVerify();     // 窗口关闭后索引扫描还在跑就纯属白烧 CPU
                FlushConfig();           // 防抖窗口里还没落盘的配置必须写出去，否则用户设置丢失
                _hotkeyPoll?.Stop();
                BeastConfigView.ClosePopups();
                CloseCoordinatePreview();
                CloseTopNotice();
                RemoveTray();
            };
            // 客户端目录选择弹窗确认后再加载：避免按旧配置先加载一遍、确认后又重载一次。
            // 弹窗无取消入口：必须选择候选或手动指定目录后才能进入主界面。
            ShowEmptyHint("尚未加载数据。\n请在弹窗中选择流放之路客户端目录（或手动指定）后开始。");
            // 窗口移动时收起下拉（Popup 跟随 PlacementTarget 会漂移）
            LocationChanged += (s, e) => BeastConfigView.CloseNameFilter();
            _uiReady = true;
            Raise(nameof(DisplayPrefsBadge));
        }

        // ---------- 事件 ----------
        /// <summary>设置页入口：重新扫描并弹出目录选择（也支持手动指定）。</summary>
        private void BtnChooseDir_Click(object sender, RoutedEventArgs e)
        {
            _clientScanTask = Core.ClientPathScanner.ScanAsync(_cfgGameDir);
            _ = ShowClientPickerAsync(allowCancel: true);
        }

        /// <summary>手动重新检测：丢弃启动快照，完整解析客户端并重建快照。
        /// 用于游戏更新 / 其它工具改过客户端后恢复正确状态。</summary>
        private async void BtnRescan_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null) return;
            try
            {
                BtnRescan.IsEnabled = false;
                string mp = ManifestPath;
                if (mp != null) StartupSnapshotStore.Remove(mp);
                if (await LoadAsync(null, forceFull: true))
                    ShowResult(true, "已重新检测客户端状态并刷新启动快照。\n下次启动仍会直接读取缓存，不再解析客户端。");
            }
            catch (Exception ex)
            {
                Log.Error("重新检测客户端状态失败", ex);
                ShowResult(false, "重新检测失败：" + ex.Message);
            }
            finally { if (BtnRescan != null) BtnRescan.IsEnabled = true; }
        }

        // ---------- Tab 切换 ----------
        private void TabGraphics_Checked(object sender, RoutedEventArgs e)
        {
            if (GraphicsPage == null || SettingsPage == null) return;
            BeastConfigView.CloseNameFilter();
            GraphicsPage.Visibility = Visibility.Visible;
            SettingsPage.Visibility = Visibility.Collapsed;
        }

        private void TabSettings_Checked(object sender, RoutedEventArgs e)
        {
            if (GraphicsPage == null || SettingsPage == null) return;
            BeastConfigView.CloseNameFilter();
            GraphicsPage.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Visible;
            _ = LoadLeaguesAsync();   // 进设置页时顺手拉一次官方联赛列表（失败用本地默认值）
        }

        /// <summary>窗口级 Esc：弹窗开着时优先关闭它（不依赖焦点位置）。</summary>
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Key != Key.Escape) return;
            // 释放设置弹窗叠在魔物配置弹窗之上，必须先判，否则 Esc 关掉的是下面那层
            if (ReleaseOverlay != null && ReleaseOverlay.Visibility == Visibility.Visible)
            {
                CloseReleaseSettings();
                e.Handled = true;
            }
            else if (PriceOverlay != null && PriceOverlay.Visibility == Visibility.Visible)
            {
                ClosePriceOverlay();
                e.Handled = true;
            }
            else if (BeastConfigOverlay != null && BeastConfigOverlay.Visibility == Visibility.Visible)
            {
                CloseBeastConfig();
                e.Handled = true;
            }
        }
    }
}
