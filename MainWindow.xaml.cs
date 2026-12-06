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
using RedBeastTool.Core;

namespace RedBeastTool.Wpf
{
    /// <summary>列表行视图模型。</summary>
    public class BeastVm : INotifyPropertyChanged
    {
        public BeastRow Source;
        public event PropertyChangedEventHandler PropertyChanged;

        // ---------- 名称列头「显示选项」：三个开关（运行时状态由 config.ini 回显） ----------
        /// <summary>是否在列表里显示魔物园初子（默认关闭：这 4 个不会在刷图出现）。</summary>
        public static bool ShowFirstBorn;
        /// <summary>是否显示英文名（默认打开 = 保持原状）。</summary>
        public static bool ShowNameEn = true;
        /// <summary>是否启用名称 cell 悬停用途浮层（默认打开 = 保持原状）。</summary>
        public static bool ShowUse = true;

        /// <summary>魔物园初子：通过魔物园击杀获得，不会在刷图出现。</summary>
        static readonly HashSet<string> FirstBornIds = new(StringComparer.OrdinalIgnoreCase)
        {
            "Metadata/Monsters/LeagueBestiary/TigerBestiarySpiritBoss",
            "Metadata/Monsters/LeagueBestiary/SpiderPlatedBestiarySpiritBossMine",
            "Metadata/Monsters/LeagueBestiary/NessaCrabBestiarySpiritBoss",
            "Metadata/Monsters/LeagueBestiary/MarakethBirdSpiritBoss",
        };
        /// <summary>按客户端行自带的完整 Metadata 路径判定，不依赖资料库贪心匹配。
        /// 注意 MarakethBirdSpiritBoss 不含 "BestiarySpiritBoss"，兜底只能用 "SpiritBoss"。</summary>
        public static bool IsFirstBornId(string monsterId) =>
            !string.IsNullOrEmpty(monsterId) &&
            (FirstBornIds.Contains(monsterId) ||
             (monsterId.StartsWith("Metadata/Monsters/LeagueBestiary/", StringComparison.OrdinalIgnoreCase) &&
              monsterId.IndexOf("SpiritBoss", StringComparison.OrdinalIgnoreCase) >= 0));

        // 名称底色带透明度：叠在白色行上更浅；行悬停（淡蓝）时能透出来，整行反馈一致
        static readonly Brush RedTint = new SolidColorBrush(Color.FromArgb(0x96, 0xFC, 0xEC, 0xEA)); // 红 → 极浅红
        static readonly Brush YellowTint = new SolidColorBrush(Color.FromArgb(0x96, 0xFA, 0xF5, 0xE0)); // 黄 → 淡黄
        static readonly Brush GrayTint = new SolidColorBrush(Color.FromArgb(0x96, 0xF4, 0xF5, 0xF8));  // 普通 → 灰
        static readonly Brush FirstBornTint = new SolidColorBrush(Color.FromArgb(0x96, 0xE6, 0xF1, 0xFB)); // 初子 → 淡蓝

        public string TypeLabel => Source.TypeLabel;
        public bool IsFirstBorn => IsFirstBornId(Source.MonsterId);
        /// <summary>初子行名称右侧的小标签。</summary>
        public Visibility FirstBornTag => IsFirstBorn ? Visibility.Visible : Visibility.Collapsed;
        /// <summary>名称单元格背景：初子→淡蓝，红→浅红，黄→淡黄，普通→灰。</summary>
        public Brush TintBrush =>
            IsFirstBorn ? FirstBornTint :
            Source.BeastType == "red" ? RedTint :
            Source.BeastType == "yellow" ? YellowTint : GrayTint;
        public string Name => Source.Name;
        public string NameEn => Source.NameEn;
        public string FullName => string.IsNullOrEmpty(Source.MonsterId)
            ? Source.Name : Source.Name + "\n" + Source.MonsterId;
        public Visibility HasNameEn => (!ShowNameEn || string.IsNullOrEmpty(Source.NameEn))
            ? Visibility.Collapsed : Visibility.Visible;
        public string UseText => Source.Use;
        public Visibility HasUse => string.IsNullOrEmpty(Source.Use)
            ? Visibility.Collapsed : Visibility.Visible;
        public string PriceText => Source.HasPrice ? Source.PriceDisplay : "";
        public double PriceChaos => Source.HasPrice ? Source.PriceChaos : double.PositiveInfinity;
        /// <summary>价格单元格悬停说明：挂单数 + 来源联赛。</summary>
        public string PriceTooltip => Source.HasPrice
            ? $"{Source.PriceDisplay} · {Source.PriceListings} 条挂单 · poe.ninja（{(string.IsNullOrEmpty(Source.PriceLeague) ? "国际服" : Source.PriceLeague)}）"
            : "暂无行情（点列头刷新图标获取）";
        public int RowIndex => Source.Row;

        bool _usePopupOpen;
        /// <summary>用途弹层是否打开（点 info 图标切换，点外部自动关闭）。</summary>
        public bool UsePopupOpen
        {
            get => _usePopupOpen;
            set
            {
                if (_usePopupOpen == value) return;
                _usePopupOpen = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UsePopupOpen)));
            }
        }

        public bool Shown
        {
            get => Source.Shown;
            set
            {
                if (Source.Shown == value) return;
                Source.Shown = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Shown)));
                ShownChanged?.Invoke(); // 通知窗口重算待应用计数
            }
        }

        /// <summary>任一行「显示」勾选变化（勾/取消勾/双击/批量切换都会触发）。</summary>
        public static event Action ShownChanged;

        public void Refresh()
        {
            foreach (var p in new[] { nameof(TintBrush), nameof(Name), nameof(NameEn),
                     nameof(FullName), nameof(HasNameEn), nameof(UseText), nameof(HasUse),
                     nameof(PriceText), nameof(PriceTooltip), nameof(Shown) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
        }
    }

    /// <summary>应用预览弹窗的改动条目（只展示来源/文件/摘要，不展示具体内容差异）。</summary>
    public class ApplyItemVm
    {
        public string Tag { get; init; } = "";
        public Brush TagBrush { get; init; } = Brushes.Gray;
        public string File { get; init; } = "";
        public string Summary { get; init; } = "";
    }

    /// <summary>技能配置弹窗里的可勾选条目。</summary>
    public class SkillItemVm : INotifyPropertyChanged
    {
        // 必须是属性：WPF 数据绑定（{Binding Cn}）不认公共字段，写成字段会静默绑定失败、显示为空。
        public string Id { get; set; } = "";
        public string Cn { get; set; } = "";
        public string En { get; set; } = "";
        public string PathPrefix { get; set; } = "";
        public bool Verified { get; set; }
        bool _checked;
        public bool Checked
        {
            get => _checked;
            set { if (_checked == value) return; _checked = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Checked))); }
        }
        public string PathHint => Verified ? "✓ " + PathPrefix : "? " + PathPrefix + "（路径待核对，写入时会跳过）";
        public event PropertyChangedEventHandler PropertyChanged;
    }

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

        // 滚动条（已彻底隐藏）；列头反向平移实现视觉固定
        ScrollViewer _scrollSv;
        TranslateTransform _headerShift;

        // 用途弹层：悬停名称 cell 300ms 后显示，移出 cell 延迟关闭
        DispatcherTimer _popCloseTimer;
        DispatcherTimer _popShowTimer;
        FrameworkElement _popCell; // 当前悬停的名称 cell

        // 名称过滤关键词（中文/英文，同时匹配 Name 与 NameEn）
        string _nameFilter = "";

        // config.ini（key=value，忽略节名）
        // GameDir 默认为空：首次启动不预填，用户在菜单里选择后才写入 config.ini
        string _cfgGameDir = "";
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
        string _cnSess = "";                  // 内存中的明文凭证
        bool _sessRevealed;                   // 凭证是否明文显示
        bool _leagueLoading;                  // 联赛列表填充中（避免误存配置）
        BeastVm _priceVm;                     // 价格弹窗对应的魔物
        // 固定只处理红魔物（类型下拉框已移除）
        const string TargetType = "red";

        // ---------- 名称列头显示选项 ----------
        bool _uiReady;               // 构造完成，才允许下拉开关变更生效
        bool _loadingDisplayPrefs;   // 配置回显中（避免 Checked 事件误触发保存）
        DateTime _filterPopupClosedAt = DateTime.MinValue; // 抑制「点列头图标关闭时又被 Click 重开」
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
        bool _planBusy;   // 正在后台构建改动预览（防重入，避免按钮闪隐）

        // ---------- 性能补丁（五项）状态 ----------
        bool _uiNoCorpse, _uiSkillBlock, _uiSpectre, _uiBossProtect = true;
        int _uiParticleLevel, _uiMudLevel;   // 0=关闭; 粒子1/2/3, 泥人1/2/3
        PerformancePatches.SkillMap _skillMap;
        readonly HashSet<string> _selectedSkills = new(), _selectedSpectres = new();
        HashSet<string> _autoSelectedSkills = new(), _autoSelectedSpectres = new(); // 满足选中条件但无写入的项，写回后自动取消勾选
        string _configuringGroup = "";   // 当前弹窗对应分组 id
        List<SkillItemVm> _configItems = new();

        // manifest 回显：上次本软件写回的性能补丁状态（只读备份目录里的 exilekit_manifest.json）
        bool _manNoCorpse, _manSkillBlock, _manSpectre, _manBossProtect = true;
        int _manParticleLevel, _manMudLevel;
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
            _manIndexHash = "";
            _manSkills = new HashSet<string>();
            _manSpectres = new HashSet<string>();
        }

        // ---------- 释放魔物（模拟鼠标：悬停魔物 → 点 X → 点弹窗「确定」，循环） ----------
        bool _releaseRunning;
        IntPtr _releaseHwnd;
        CancellationTokenSource _releaseCts;

        void OnShownChanged()
        {
            QueuePendingRefresh();
            UpdateShowHeader();
        }
        // 三个标定点（相对游戏客户区的百分比）：① 魔物卡片 ② X 按钮 ③ 弹窗「确定」
        double _cfgReleaseHoverX = 8.9, _cfgReleaseHoverY = 28.5;
        double _cfgReleaseRemoveX = 4.7, _cfgReleaseRemoveY = 22.2;
        double _cfgReleaseOkX = 40.1, _cfgReleaseOkY = 53.5;
        int _cfgReleaseInterval = 800;  // 每轮之间的等待（毫秒，设置弹窗可改）
        int _cfgReleaseCount = 5;       // 执行次数（0 = 不限制，一直执行）
        string _cfgStartHotkey = "Ctrl+Insert";  // 开启快捷键（设置弹窗可改）
        string _cfgStopHotkey = "Ctrl+Delete";   // 停止快捷键（设置弹窗可改）
        int _startMod, _startVk, _stopMod, _stopVk; // 快捷键解析缓存（mod: 1=Ctrl 2=Alt 4=Shift）
        bool _startHotDown, _stopHotDown;           // 轮询边沿检测
        bool _settingsOpen;                         // 设置弹窗打开时暂停热键轮询

        // 坐标预览：透明覆盖层 + 可拖动/方向键微调的三个圆点
        sealed class PreviewMarker
        {
            public System.Windows.Shapes.Ellipse Dot;
            public TextBlock Tag;
            public double X, Y; // 圆心（Canvas 坐标，DIP）
        }
        Window _previewWin;
        Canvas _previewCanvas;
        GameInput.Rect _previewRect;                // 游戏客户区（屏幕物理像素）
        readonly List<PreviewMarker> _previewMarks = [];
        int _previewSel = -1;                       // 当前选中的圆点
        Point _dragFrom, _dragOrigin;               // 拖动起点 / 圆点原始位置

        DispatcherTimer _hotkeyPoll;    // 轮询快捷键（比 RegisterHotKey 更可靠）
        // 三步之间的等待（毫秒，设置弹窗可改）
        int _cfgHoverWait = 300;    // ① 悬停魔物后等 X 按钮出现
        int _cfgMoveWait = 120;     // 鼠标移到按钮后、点击前的缓冲
        int _cfgDialogWait = 500;   // ② 点 X 后等「确定」弹窗

        public MainWindow()
        {
            InitializeComponent();
            _exeDir = AppDomain.CurrentDomain.BaseDirectory;
            Log.Info($"启动 · exe={_exeDir} · 管理员={GameInput.IsSelfElevated()}");
            _popCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _popCloseTimer.Tick += (s, e) =>
            {
                _popCloseTimer.Stop();
                UsePopup.IsOpen = false;
            };
            _popShowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _popShowTimer.Tick += (s, e) =>
            {
                _popShowTimer.Stop();
                if (BeastVm.ShowUse && _popCell?.DataContext is BeastVm vm && !string.IsNullOrEmpty(vm.UseText))
                {
                    UsePopupText.Text = vm.UseText;
                    UsePopup.IsOpen = true;
                }
            };
            FilterBox.TextChanged += FilterBox_TextChanged;
            // 圆角裁剪：让表头/行内容不盖住卡片圆角
            GridCard.SizeChanged += (s, e) =>
                GridCard.Clip = new RectangleGeometry(
                    new Rect(0, 0, GridCard.ActualWidth, GridCard.ActualHeight), 10, 10);
            LoadConfig();
            SaveConfig(); // 默认值落盘（首次启动即生成带默认配置的 config.ini）
            HookOverlayScroll();
            BeastVm.ShownChanged += OnShownChanged;
            BeastGrid.ContextMenuOpening += BeastGrid_ContextMenuOpening;
            BtnApplyTop.Content = "应用";
            SetBusy(false); // 初始：未加载 → 价格输入框/按钮全部禁用
            // 全局键轮询：按配置的开启 / 停止快捷键触发释放
            StartHotkeyPoll();
            Closed += (s, e) =>
            {
                _releaseRunning = false;
                BeastVm.ShownChanged -= OnShownChanged;   // 静态事件不退订会持有窗口实例
                _popShowTimer?.Stop();
                _popCloseTimer?.Stop();
                _releaseCts?.Cancel();   // 由 BtnRelease_Click 的 finally 负责 Dispose
                _hotkeyPoll?.Stop();
                CloseNameFilter();
                UsePopup.IsOpen = false;
                CloseCoordinatePreview();
                CloseTopNotice();
                RemoveTray();
            };
            _ = LoadAsync();   // 资料库在 LoadAsync 内统一 await，避免双管线竞态
            // 窗口移动时收起下拉（Popup 跟随 PlacementTarget 会漂移）
            LocationChanged += (s, e) => CloseNameFilter();
            _uiReady = true;
            Raise(nameof(DisplayPrefsBadge));
        }

        // ---------- 配置 ----------
        string ConfigPath => Path.Combine(_exeDir, "config.ini");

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
                foreach (var raw in File.ReadAllLines(ConfigPath))
                {
                    var line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0 || line.StartsWith(";") || line.StartsWith("#") || line.StartsWith("[")) continue;
                    var key = line[..eq].Trim().ToLowerInvariant();
                    var val = line[(eq + 1)..].Trim();
                    switch (key)
                    {
                        case "gamedir": _cfgGameDir = val; break;
                        case "marketurl": _cfgMarketUrl = val; break;
                        case "marketcnurl": _cfgMarketCnUrl = val; break;
                        case "intlleague": _cfgIntlLeague = val; break;
                        case "poesessid": _cfgSessEnc = val; break;
                        case "cnleague" when !string.IsNullOrWhiteSpace(val): _cfgCnLeague = val; break;
                        case "divinerate" when double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var dr) && dr > 0: _cfgDivineRate = dr; break;
                        case "minimapcolor" when !string.IsNullOrWhiteSpace(val): _cfgMinimapColor = val; break;
                        case "releasehoverx" when double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var rhx) && rhx >= 0 && rhx <= 100: _cfgReleaseHoverX = rhx; break;
                        case "releasehovery" when double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var rhy) && rhy >= 0 && rhy <= 100: _cfgReleaseHoverY = rhy; break;
                        case "releaseremovex" when double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var rrx) && rrx >= 0 && rrx <= 100: _cfgReleaseRemoveX = rrx; break;
                        case "releaseremovey" when double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var rry) && rry >= 0 && rry <= 100: _cfgReleaseRemoveY = rry; break;
                        case "releaseokx" when double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var rox) && rox >= 0 && rox <= 100: _cfgReleaseOkX = rox; break;
                        case "releaseoky" when double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var roy) && roy >= 0 && roy <= 100: _cfgReleaseOkY = roy; break;
                        case "releaseinterval" when int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv) && iv >= 0: _cfgReleaseInterval = iv; break;
                        case "releasehoverwait" when int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hw) && hw >= 0: _cfgHoverWait = hw; break;
                        case "releasemovewait" when int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mw) && mw >= 0: _cfgMoveWait = mw; break;
                        case "releasedialogwait" when int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dw) && dw >= 0: _cfgDialogWait = dw; break;
                        case "releasecount" when int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rc) && rc >= 0: _cfgReleaseCount = rc; break;
                        case "starthotkey" when !string.IsNullOrWhiteSpace(val): _cfgStartHotkey = val; break;
                        case "stophotkey" when !string.IsNullOrWhiteSpace(val): _cfgStopHotkey = val; break;
                        // 名称列头显示选项（缺键时沿用静态默认值：初子关 / 英文开 / 用途开）
                        case "showfirstborn": BeastVm.ShowFirstBorn = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                        case "shownameen": BeastVm.ShowNameEn = !(val == "0" || val.Equals("false", StringComparison.OrdinalIgnoreCase)); break;
                        case "showuse": BeastVm.ShowUse = !(val == "0" || val.Equals("false", StringComparison.OrdinalIgnoreCase)); break;
                        // 性能补丁开关与档位
                        case "nocorpse": _uiNoCorpse = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                        case "particlelevel" when int.TryParse(val, out var pl) && pl >= 0 && pl <= 3: _uiParticleLevel = pl; break;
                        case "mudlevel" when int.TryParse(val, out var ml) && ml >= 0 && ml <= 3: _uiMudLevel = ml; break;
                        case "skillblock": _uiSkillBlock = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                        case "spectreblock": _uiSpectre = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                        case "bossprotect": _uiBossProtect = !(val == "0" || val.Equals("false", StringComparison.OrdinalIgnoreCase)); break;
                        case "selectedskills": foreach (var id in val.Split(',', StringSplitOptions.RemoveEmptyEntries)) _selectedSkills.Add(id.Trim()); break;
                        case "selectedspectres": foreach (var id in val.Split(',', StringSplitOptions.RemoveEmptyEntries)) _selectedSpectres.Add(id.Trim()); break;
                    }
                }
                RefreshHotkeys();
                // 颜色 Id 归一（未知值回退到默认紫）
                _uiMinimapColor = Patches.ColorById(_cfgMinimapColor).Id;
                _diskMinimapColor = _uiMinimapColor;
                _cnSess = CnTrade.UnprotectSess(_cfgSessEnc);
                Log.Info($"配置加载完成 · GameDir={_cfgGameDir} · MarketUrl={_cfgMarketUrl} · MarketCnUrl={_cfgMarketCnUrl} · IntlLeague={(string.IsNullOrWhiteSpace(_cfgIntlLeague) ? "auto" : _cfgIntlLeague)}");
            }
            catch (Exception ex)
            {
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
                TxtSess.Text = _cnSess;
            }
            if (RateBox != null) RateBox.Text = _cfgDivineRate.ToString("0.##");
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
            if (TglNoCorpse != null) TglNoCorpse.IsChecked = _uiNoCorpse;
            if (TglParticle != null) TglParticle.IsChecked = _uiParticleLevel > 0;
            if (TglMud != null) TglMud.IsChecked = _uiMudLevel > 0;
            if (TglSkillBlock != null) TglSkillBlock.IsChecked = _uiSkillBlock;
            if (TglSpectreBlock != null) TglSpectreBlock.IsChecked = _uiSpectre;
            if (BossProtectCheck != null) BossProtectCheck.IsChecked = _uiBossProtect;
            _loadingPerf = true;
            foreach (var rb in new[] { ChipParticleLight, ChipParticleHeavy, ChipParticleAll })
                rb.IsChecked = int.TryParse(rb.Tag as string, out var pv) && pv == _uiParticleLevel;
            foreach (var rb in new[] { ChipMudLow, ChipMudMedium, ChipMudHigh })
                rb.IsChecked = int.TryParse(rb.Tag as string, out var mv) && mv == _uiMudLevel;
            _loadingPerf = false;
            UpdateParticleRow();
            UpdateMudRow();
            UpdateSkillCounts();
        }

        // ---------- 性能补丁事件 ----------
        void MarkPerfChanged()
        {
            if (_loadingPerf) return;
            SaveConfig();
            QueuePendingRefresh();
        }

        private void TglParticle_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingPerf) return;
            _uiParticleLevel = TglParticle.IsChecked == true ? (ChipParticleLight.IsChecked == true ? 1 : ChipParticleHeavy.IsChecked == true ? 2 : 3) : 0;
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
            _uiMudLevel = TglMud.IsChecked == true ? (ChipMudLow.IsChecked == true ? 1 : ChipMudMedium.IsChecked == true ? 2 : 3) : 0;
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

        bool _loadingPerf;

        // ---------- 技能配置弹窗 ----------
        HashSet<string> SelectedSet => _configuringGroup == "spectres" ? _selectedSpectres : _selectedSkills;

        void OpenSkillConfig(string groupId)
        {
            _configuringGroup = groupId;
            if (_skillMap == null)
            {
                _skillMap = PerformancePatches.LoadSkillMap(_exeDir, out var warns);
                foreach (var w in warns) Log.Warn("技能表：" + w);
            }
            var group = _skillMap.Group(groupId);
            SkillConfigTitle.Text = group?.Name ?? "技能配置";
            SkillSearchBox.Text = "";
            var set = SelectedSet;
            _configItems = (group?.Items ?? []).Select(i => new SkillItemVm
            {
                Id = i.Id, Cn = i.Cn, En = i.En, PathPrefix = i.PathPrefix, Verified = i.Verified,
                Checked = set.Contains(i.Id),
            }).ToList();
            // Boss 保护只对「技能屏蔽」有意义（灵体去除不涉及 Boss 抬手提示），勾选框与说明一起显隐
            var bossVis = groupId == "skills" ? Visibility.Visible : Visibility.Collapsed;
            BossProtectCheck.Visibility = bossVis;
            BossProtectHint.Visibility = bossVis;
            BossProtectCheck.IsChecked = _uiBossProtect;
            RefreshSkillList();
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
            List<(SkillItemVm item, bool ok)> results;
            try
            {
                results = await Task.Run(() =>
                {
                    var list = new List<(SkillItemVm item, bool ok)>(items.Count);
                    foreach (var it in items)
                    {
                        bool ok = false;
                        try
                        {
                            string pat = Regex.Escape(it.PathPrefix).Replace(@"\*", ".*") + @".*\.(ao|aoc)$";
                            ok = session.FindFiles(pat).Count > 0;
                        }
                        catch { }
                        list.Add((it, ok));
                    }
                    return list;
                });
            }
            catch { return; }
            // 弹窗已关闭或已切到另一分组，丢弃这次结果
            if (_configuringGroup != groupId || !ReferenceEquals(items, _configItems)) return;
            int changed = 0, hit = 0;
            foreach (var (item, ok) in results)
            {
                if (ok) hit++;
                if (item.Verified != ok) { item.Verified = ok; changed++; }
            }
            if (changed > 0) RefreshSkillList();
            Log.Info($"技能路径核对 · {hit}/{results.Count} 命中 · {changed} 项状态更新");
        }

        void RefreshSkillList()
        {
            string q = SkillSearchBox.Text.Trim().ToLowerInvariant();
            var shown = string.IsNullOrEmpty(q)
                ? _configItems
                : _configItems.Where(i => i.Cn.ToLowerInvariant().Contains(q) || i.En.ToLowerInvariant().Contains(q)).ToList();
            SkillItemList.ItemsSource = shown;
            SkillCountInfo.Text = $"已选 {_configItems.Count(i => i.Checked)} · 显示 {shown.Count}";
        }

        private void BtnSkillConfig_Click(object sender, RoutedEventArgs e) => OpenSkillConfig("skills");
        private void BtnSpectreConfig_Click(object sender, RoutedEventArgs e) => OpenSkillConfig("spectres");
        private void SkillSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshSkillList();
        private void SkillClearSearch_Click(object sender, RoutedEventArgs e) => SkillSearchBox.Text = "";

        /// <summary>点击整行切换勾选（CheckBox 本身 IsHitTestVisible=false，避免与行点击重复触发）。</summary>
        private void SkillRow_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not SkillItemVm vm) return;
            vm.Checked = !vm.Checked;
            SkillCountInfo.Text = $"已选 {_configItems.Count(i => i.Checked)} · 显示 {(SkillItemList.ItemsSource as System.Collections.ICollection)?.Count ?? 0}";
            e.Handled = true;
        }

        private void SkillSelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var i in SkillItemList.ItemsSource as IEnumerable<SkillItemVm> ?? []) i.Checked = true;
            RefreshSkillList();
        }

        private void SkillSelectNone_Click(object sender, RoutedEventArgs e)
        {
            foreach (var i in SkillItemList.ItemsSource as IEnumerable<SkillItemVm> ?? []) i.Checked = false;
            RefreshSkillList();
        }

        private void SkillConfigCancel_Click(object sender, RoutedEventArgs e)
            => SkillConfigOverlay.Visibility = Visibility.Collapsed;

        private void SkillConfigOverlay_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { SkillConfigOverlay.Visibility = Visibility.Collapsed; e.Handled = true; }
        }

        private void SkillConfigOk_Click(object sender, RoutedEventArgs e)
        {
            var set = SelectedSet;
            set.Clear();
            foreach (var i in _configItems.Where(i => i.Checked)) set.Add(i.Id);
            _uiBossProtect = BossProtectCheck.IsChecked == true;
            SkillConfigOverlay.Visibility = Visibility.Collapsed;
            UpdateSkillCounts();
            MarkPerfChanged();
        }

        // ---------- 补丁清单 manifest（备份目录，启动秒读，不扫描客户端） ----------

        /// <summary>读取备份目录里的 exilekit_manifest.json，回显本软件上次写回了什么。
        /// 只读本软件自己写的记录，不猜别的工具改动，避免误报。</summary>
        void LoadManifest()
        {
            _manNoCorpse = _manSkillBlock = _manSpectre = false;
            _manBossProtect = true;
            _manParticleLevel = _manMudLevel = 0;
            _manSkills = new HashSet<string>(); _manSpectres = new HashSet<string>();
            _manIndexHash = "";
            string mp = ManifestPath;
            if (mp == null || !File.Exists(mp)) return;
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
                            case "skillblock": _manSkillBlock = f.Value.ValueKind == JsonValueKind.True; break;
                            case "spectreblock": _manSpectre = f.Value.ValueKind == JsonValueKind.True; break;
                            case "bossprotect": _manBossProtect = f.Value.ValueKind != JsonValueKind.False; break;
                            case "selectedskills": foreach (var x in f.Value.EnumerateArray()) _manSkills.Add(x.GetString()); break;
                            case "selectedspectres": foreach (var x in f.Value.EnumerateArray()) _manSpectres.Add(x.GetString()); break;
                        }
                    }
                }
                Log.Info($"补丁清单已读 · 尸体={_manNoCorpse} 粒子={_manParticleLevel} 泥人={_manMudLevel} 技能={_manSkillBlock} 灵体={_manSpectre}");
                // 轻量态：启动快照已用 _.index.bin 的 length + mtime 做过失效判定，
                // 绝不为一句警告去读 78MB 客户端文件，彻底保持「不读客户端文件」。
                if (_session.IsLight) return;
                try
                {
                    string fp = !string.IsNullOrEmpty(_currentIndexHash)
                        ? _currentIndexHash : _session.IndexFingerprint();
                    if (!string.IsNullOrEmpty(_manIndexHash) && _session.PathsAvailable &&
                        !string.Equals(_manIndexHash, fp, StringComparison.OrdinalIgnoreCase))
                        Log.Warn("补丁清单的客户端版本指纹与当前不符（游戏可能已更新），建议重新应用。");
                }
                catch { }
            }
            catch (Exception ex) { Log.Warn("读取补丁清单失败：" + ex.Message); }
        }

        /// <summary>写回成功后写清单：只记本软件本次写回的功能状态。</summary>
        void SaveManifest()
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
                    ["skillblock"] = _uiSkillBlock,
                    ["spectreblock"] = _uiSpectre,
                    ["bossprotect"] = _uiBossProtect,
                    ["selectedskills"] = new System.Text.Json.Nodes.JsonArray(_selectedSkills.Select(x => (System.Text.Json.Nodes.JsonNode)System.Text.Json.Nodes.JsonValue.Create(x)).ToArray()),
                    ["selectedspectres"] = new System.Text.Json.Nodes.JsonArray(_selectedSpectres.Select(x => (System.Text.Json.Nodes.JsonNode)System.Text.Json.Nodes.JsonValue.Create(x)).ToArray()),
                };
                root["version"] = StartupSnapshot.CurrentVersion;
                root["writtenAt"] = DateTime.Now.ToString("o");
                root["features"] = f;
                try
                {
                    string fp = _session.IndexFingerprint();
                    root["indexHash"] = fp;
                    _currentIndexHash = fp;   // 写回后 index 已变化，同步给启动快照
                }
                catch { }
                string tmp = mp + ".tmp";
                File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                    new UTF8Encoding(false));
                File.Move(tmp, mp, overwrite: true);
                _manNoCorpse = _uiNoCorpse; _manParticleLevel = _uiParticleLevel; _manMudLevel = _uiMudLevel;
                _manSkillBlock = _uiSkillBlock; _manSpectre = _uiSpectre; _manBossProtect = _uiBossProtect;
                _manSkills = new HashSet<string>(_selectedSkills); _manSpectres = new HashSet<string>(_selectedSpectres);
                Log.Info("补丁清单已写入：" + mp);
            }
            catch (Exception ex) { Log.Warn("写入补丁清单失败：" + ex.Message); }
        }

        void UpdateParticleRow()
        {
            if (ParticleRow != null) ParticleRow.Height = _uiParticleLevel > 0 ? GridLength.Auto : new GridLength(0);
        }
        void UpdateMudRow()
        {
            if (MudRow != null) MudRow.Height = _uiMudLevel > 0 ? GridLength.Auto : new GridLength(0);
        }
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

        /// <summary>把三个显示选项回显到下拉里的开关（回显期间禁用 Changed 处理）。</summary>
        void ApplyDisplayPrefsToUi()
        {
            _loadingDisplayPrefs = true;
            if (OptFirstBorn != null) OptFirstBorn.IsChecked = BeastVm.ShowFirstBorn;
            if (OptNameEn != null) OptNameEn.IsChecked = BeastVm.ShowNameEn;
            if (OptUse != null) OptUse.IsChecked = BeastVm.ShowUse;
            _loadingDisplayPrefs = false;
            Raise(nameof(DisplayPrefsBadge));
        }

        void SaveConfig()
        {
            if (_exeDir == null) return; // XAML 初始化触发 SelectionChanged 时 exe 目录尚未赋值
            try
            {
                // 原子写：先写同目录临时文件再 Move 覆盖，避免写盘中断留下截断的 config
                var lines = new[]
                {
                    "[General]",
                    "GameDir=" + _cfgGameDir.Replace('\\', '/'),
                    "MarketUrl=" + _cfgMarketUrl,
                    "MarketCnUrl=" + _cfgMarketCnUrl,
                    "IntlLeague=" + _cfgIntlLeague,
                    "CnLeague=" + _cfgCnLeague,
                    "DivineRate=" + _cfgDivineRate.ToString("0.##"),
                    "MinimapColor=" + _uiMinimapColor,
                    "ReleaseHoverX=" + _cfgReleaseHoverX.ToString("0.#", CultureInfo.InvariantCulture),
                    "ReleaseHoverY=" + _cfgReleaseHoverY.ToString("0.#", CultureInfo.InvariantCulture),
                    "ReleaseRemoveX=" + _cfgReleaseRemoveX.ToString("0.#", CultureInfo.InvariantCulture),
                    "ReleaseRemoveY=" + _cfgReleaseRemoveY.ToString("0.#", CultureInfo.InvariantCulture),
                    "ReleaseOkX=" + _cfgReleaseOkX.ToString("0.#", CultureInfo.InvariantCulture),
                    "ReleaseOkY=" + _cfgReleaseOkY.ToString("0.#", CultureInfo.InvariantCulture),
                    "ReleaseInterval=" + _cfgReleaseInterval,
                    "ReleaseHoverWait=" + _cfgHoverWait,
                    "ReleaseMoveWait=" + _cfgMoveWait,
                    "ReleaseDialogWait=" + _cfgDialogWait,
                    "ReleaseCount=" + _cfgReleaseCount,
                    "StartHotkey=" + _cfgStartHotkey,
                    "StopHotkey=" + _cfgStopHotkey,
                    "ShowFirstBorn=" + (BeastVm.ShowFirstBorn ? "1" : "0"),
                    "ShowNameEn=" + (BeastVm.ShowNameEn ? "1" : "0"),
                    "ShowUse=" + (BeastVm.ShowUse ? "1" : "0"),
                    "Poesessid=" + _cfgSessEnc,
                    // 性能补丁
                    "NoCorpse=" + (_uiNoCorpse ? "1" : "0"),
                    "ParticleLevel=" + _uiParticleLevel,
                    "MudLevel=" + _uiMudLevel,
                    "SkillBlock=" + (_uiSkillBlock ? "1" : "0"),
                    "SpectreBlock=" + (_uiSpectre ? "1" : "0"),
                    "BossProtect=" + (_uiBossProtect ? "1" : "0"),
                    "SelectedSkills=" + string.Join(",", _selectedSkills),
                    "SelectedSpectres=" + string.Join(",", _selectedSpectres),
                };
                string tmp = ConfigPath + ".tmp";
                File.WriteAllLines(tmp, lines);
                File.Move(tmp, ConfigPath, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Warn("配置写入失败: " + ex.Message);
                // 明确告知用户，避免「已保存」的错觉
                if (_uiReady) SetStatus("警告：配置保存失败，请检查目录权限（" + ex.Message + "）");
            }
        }

        // ---------- 滚动条彻底隐藏（滚动时也不显示），仅保留滚动时收起用途弹层的钩子 ----------
        void HookOverlayScroll()
        {
            BeastGrid.Loaded += (s, e) =>
            {
                _scrollSv = FindDescendant<ScrollViewer>(BeastGrid);
                if (_scrollSv == null) return;
                // 把滚动视图下所有滚动条永久隐藏（含模板内置的）
                foreach (var sb in FindDescendants<ScrollBar>(_scrollSv))
                    sb.Visibility = Visibility.Collapsed;
                Log.Info("滚动条已彻底隐藏");
                _headerShift = FindDescendant<DataGridColumnHeadersPresenter>(BeastGrid)?
                               .RenderTransform as TranslateTransform;
                _scrollSv.ScrollChanged += (a, b) =>
                {
                    if (_headerShift != null) _headerShift.Y = _scrollSv.VerticalOffset; // 列头视觉固定
                    if (b.VerticalChange == 0 && b.HorizontalChange == 0) return;
                    _popCell = null;
                    _popShowTimer.Stop();
                    UsePopup.IsOpen = false; // 滚动时收起用途弹层
                    CloseNameFilter(); // 滚动时收起显示选项下拉
                };
            };
        }

        static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            foreach (var d in FindDescendants<T>(root)) return d;
            return null;
        }

        static T FindAncestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null)
            {
                if (node is T t) return t;
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) yield break;
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is T t) yield return t;
                foreach (var d in FindDescendants<T>(c)) yield return d;
            }
        }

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
                SetStatus("内置野兽数据加载失败: " + ex.Message);
            }
        }

        /// <summary>加载客户端。forceFull=true 时忽略启动快照，重新完整检测并重建快照。返回是否成功。</summary>
        async Task<bool> LoadAsync(string dir = null, bool forceFull = false)
        {
            var gameDir = dir ?? _cfgGameDir;
            if (string.IsNullOrWhiteSpace(gameDir))
            {
                // 首次启动（尚未选择目录）：不加载，表格区显示引导文案
                SetBusy(false);
                SetStatus("");
                ShowEmptyHint("尚未加载数据。\n点菜单「加载游戏目录」选择流放之路客户端目录后开始。");
                return false;
            }
            try
            {
                SetBusy(true, "正在加载客户端数据…");
                Log.Info($"开始加载客户端数据 · {gameDir}");
                var sw = Stopwatch.StartNew();
                // 资料库必须在 Attach 前就绪：共享同一 Task，杜绝后台读半初始化字典
                await LoadCatalogAsync();

                // 启动快照：命中则完全不读取客户端文件（只比对 index 元数据），
                // 魔物清单与画面增强状态都从补丁清单的 snapshot 节点恢复。
                string manifestPath = StartupSnapshotStore.ManifestPath(gameDir);
                StartupSnapshot snap = forceFull ? null : StartupSnapshotStore.TryLoad(manifestPath, gameDir);
                GameSession session;
                Task<PatchStateResult> probeTask = null;

                if (snap != null)
                {
                    session = GameSession.FromSnapshot(gameDir, snap);
                    _currentIndexHash = snap.IndexHash;
                    Log.Info($"启动快照命中 · {snap.Rows.Count} 行 · env {snap.EnvFiles.Count} 个 · 未读取客户端文件");
                }
                else
                {
                    // 未命中（首次运行 / 客户端已变化 / 手动重新检测）：完整解析索引 + 子进程状态检测。
                    // 两份索引各自解析（墙钟时间基本重叠），子进程结束即退出，堆段随进程销毁。
                    probeTask = StartPatchStateProbeAsync(gameDir, _uiMinimapColor);
                    session = await Task.Run(() => new GameSession(gameDir));
                    var catalog = _catalog;   // UI 线程取值，后台只读局部副本
                    await Task.Run(() => BeastsCatalog.Attach(session.Rows, catalog));
                }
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
                SetStatus("");
                DirText.Text = $"客户端目录: {gameDir}";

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
                _ = RefreshPricesAsync(true); // 静默拉行情：缓存新鲜则零请求，否则一次条件请求（304 也走缓存）
                return true;
            }
            catch (Exception ex)
            {
                SetBusy(false);
                if (_session == null) // 尚无数据：恢复空态引导（加载态曾临时隐藏它）
                    ShowEmptyHint("尚未加载数据。\n点菜单「加载游戏目录」选择流放之路客户端目录后开始。");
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
                BeastGrid.ItemsSource = null;
                return; // 未加载时空态文案由 LoadAsync 控制
            }

            var list = FilteredVm();
            BeastGrid.ItemsSource = list;
            ShowEmptyHint(list.Count == 0
                ? "没有符合条件的野兽。\n试试清空名称过滤关键词" +
                  (BeastVm.ShowFirstBorn ? "。" : "；初子已隐藏，可在「名称」列头的筛选图标里开启。")
                : null);
            UpdateShowHeader();
        }

        /// <summary>表头三态复选框：全选 / 部分选中 / 全部没选中。</summary>
        void UpdateShowHeader()
        {
            if (HdrShowChk == null || _session == null) return;
            var rows = FilteredVm();
            bool any = rows.Any(x => x.Source.Shown);
            bool all = rows.Count > 0 && rows.All(x => x.Source.Shown);
            HdrShowChk.IsChecked = all ? true : (any ? (bool?)null : false);
            HdrShowChk.ToolTip = all ? "全选（点击取消全选）" : (any ? "部分选中（点击取消全选）" : "全部没选中（点击全选）");
        }

        /// <summary>点表头复选框：只有「全部没选中」时变全选，其余状态变取消全选。</summary>
        private void HdrShow_Click(object sender, RoutedEventArgs e)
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

        /// <summary>空态引导文案（null = 隐藏）。记录文案便于加载态结束后恢复。</summary>
        string _emptyHintText;

        void ShowEmptyHint(string text)
        {
            _emptyHintText = text;
            if (text == null)
            {
                EmptyHint.Visibility = Visibility.Collapsed;
                return;
            }
            EmptyHint.Text = text;
            EmptyHint.Visibility = Visibility.Visible;
        }

        /// <summary>双击行：切换该野兽的显示/隐藏。</summary>
        private void BeastGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is FrameworkElement fe && fe.DataContext is BeastVm vm)
            {
                vm.Shown = !vm.Shown;
                Log.Info($"双击切换 · 行 {vm.RowIndex} · {vm.Name} → {(vm.Shown ? "显示" : "隐藏")}");
            }
        }

        // ---------- 用途弹层（全窗口唯一，MouseMove 统一控制） ----------
        /// <summary>悬停名称 cell 300ms → 弹层跟随显示；移出 cell → 延迟关闭。</summary>
        private void BeastGrid_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            var el = e.OriginalSource as DependencyObject;
            FrameworkElement cell = null;
            while (el != null)
            {
                if (el is FrameworkElement fe && fe.Tag as string == "usecell") { cell = fe; break; }
                el = VisualTreeHelper.GetParent(el);
            }

            bool onUseCell = BeastVm.ShowUse && cell?.DataContext is BeastVm vm && !string.IsNullOrEmpty(vm.UseText);

            if (onUseCell)
            {
                // 换了 cell：立即收起旧弹层，重新计 300ms
                if (!ReferenceEquals(cell, _popCell))
                {
                    _popCell = cell;
                    UsePopup.IsOpen = false;
                    _popShowTimer.Stop();
                    _popShowTimer.Start();
                }
                if (UsePopup.IsOpen)
                    _popCloseTimer.Stop(); // 在 cell 上且已弹出：保持打开
            }
            else if (UsePopup.IsOpen || _popShowTimer.IsEnabled)
            {
                // 移出 cell：取消计时，宽限 220ms 后关闭
                _popCell = null;
                _popShowTimer.Stop();
                _popCloseTimer.Stop();
                _popCloseTimer.Start();
            }
        }

        private void BeastGrid_MouseLeave(object sender, MouseEventArgs e)
        {
            _popShowTimer.Stop();
            _popCloseTimer.Stop();
            _popCell = null;
            UsePopup.IsOpen = false;
        }

        // 可见性全部由代码统一管理（本地值优先级高于样式触发器，避免空文本残留占位）
        void SetStatus(string text)
        {
            StatusText.Text = text;
            StatusText.Visibility = string.IsNullOrEmpty(text)
                ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---------- 操作结果弹窗（成功 / 失败） ----------
        static readonly Brush OkBrush = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
        static readonly Brush FailBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#C62828"));
        static readonly Brush WarnBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x7A, 0x1F));
        static readonly Brush WarnBg = new SolidColorBrush(Color.FromRgb(0xFD, 0xF1, 0xE2));
        static readonly Brush OkBg = new SolidColorBrush(Color.FromRgb(0xE7, 0xF6, 0xEC));
        static readonly Brush FailBg = new SolidColorBrush(Color.FromRgb(0xF9, 0xE6, 0xE6));
        static readonly Brush TitleBrush = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37));
        static readonly Geometry TickGeo = Geometry.Parse("M 1.6 6.4 L 4.6 9.4 L 10.2 2.6");
        static readonly Geometry CrossGeo = Geometry.Parse("M 2.2 2.2 L 9.8 9.8 M 9.8 2.2 L 2.2 9.8");
        static readonly Geometry BangGeo = Geometry.Parse("M 6 2.4 L 6 7.6 M 6 9.7 L 6 10.9");

        Action _confirmAction; // 确认类弹窗的回调（结果类弹窗为 null）

        /// <summary>显示结果弹窗（成功 / 失败）。不再写底部状态栏。</summary>
        void ShowResult(bool ok, string message)
        {
            ResultTitle.Text = ok ? "成功" : "失败";
            ResultTitle.Foreground = ok ? OkBrush : FailBrush;
            ResultIconBg.Fill = ok ? OkBg : FailBg;
            ResultIcon.Stroke = ResultTitle.Foreground;
            ResultIcon.Data = ok ? TickGeo : CrossGeo;
            ResultText.Text = message;
            ResultOk.Content = "确认";
            ResultCancel.Visibility = Visibility.Collapsed;
            _confirmAction = null;
            ResultOverlay.Visibility = Visibility.Visible;
            ResultOk.Focus();
        }

        /// <summary>显示二次确认弹窗（同一张卡片）：点「确认」执行 onConfirm，取消/Esc 不执行。</summary>
        void ShowConfirm(string message, Action onConfirm)
        {
            ResultTitle.Text = "确认";
            ResultTitle.Foreground = TitleBrush;
            ResultIconBg.Fill = WarnBg;
            ResultIcon.Stroke = WarnBrush;
            ResultIcon.Data = BangGeo;
            ResultText.Text = message;
            ResultOk.Content = "确认";
            ResultCancel.Visibility = Visibility.Visible;
            _confirmAction = onConfirm;
            ResultOverlay.Visibility = Visibility.Visible;
            ResultOk.Focus();
        }

        void HideResult(object sender, RoutedEventArgs e)
        {
            ResultOverlay.Visibility = Visibility.Collapsed;
            _confirmAction = null;
        }

        /// <summary>「确认」按钮：确认类先执行回调再关闭；结果类直接关闭。</summary>
        void ResultOk_Click(object sender, RoutedEventArgs e)
        {
            var act = _confirmAction;
            ResultOverlay.Visibility = Visibility.Collapsed;
            _confirmAction = null;
            act?.Invoke();
        }

        /// <summary>弹窗内键盘：Enter / Space 等于点确认；Esc 等于取消（不执行）。</summary>
        void ResultOverlay_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter || e.Key == Key.Space)
            {
                ResultOk_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                HideResult(sender, e);
                e.Handled = true;
            }
        }

        /// <summary>加载态统一呈现：进度条 + 「加载中...」。busy 时禁用顶部价格输入与应用按钮。</summary>
        void SetBusy(bool busy, string msg = null)
        {
            BusyBar.IsIndeterminate = busy;
            BusyPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            // 加载态显示在数据区中央（与空态同一位置），此时隐藏空态文案，结束后按记录恢复
            EmptyHint.Visibility = busy
                ? Visibility.Collapsed
                : (_emptyHintText == null ? Visibility.Collapsed : Visibility.Visible);
            StatusText.Visibility = busy || string.IsNullOrEmpty(StatusText.Text)
                ? Visibility.Collapsed : Visibility.Visible;
            // 未加载 / 加载中：应用按钮、行情刷新按钮均禁用
            ToolbarEnabled = !busy && _session != null;
            RefreshPendingUi();
            if (busy) BusyText.Text = string.IsNullOrEmpty(msg) ? "加载中..." : msg;
            MiLoad.IsEnabled = !busy;
            MiRestore.IsEnabled = !busy;
        }

        // ---------- 写入反馈遮罩（方案 B：全窗遮罩 + 进度 + 日志）----------
        // 后台线程只经 Dispatcher 触碰 UI，保证进度实时刷新且不跨线程。
        void ShowWriteBusy(string msg = "准备中…")
        {
            WriteBusyLog.Text = "";
            WriteBusyBar.Value = 0;
            WriteBusyPct.Text = "0%";
            WriteBusyMsg.Text = msg;
            WriteBusyOverlay.Visibility = Visibility.Visible;
        }

        void HideWriteBusy() => WriteBusyOverlay.Visibility = Visibility.Collapsed;

        /// <summary>补丁构建回调（可能在后台线程）：百分比 0-100 + 当前文件说明。</summary>
        void PerfProgress(int pct, string msg)
        {
            void Apply()
            {
                int v = Math.Max(0, Math.Min(100, pct));
                WriteBusyBar.Value = v;
                WriteBusyPct.Text = v + "%";
                if (!string.IsNullOrEmpty(msg))
                {
                    WriteBusyMsg.Text = msg;
                    string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg;
                    WriteBusyLog.Text = string.IsNullOrEmpty(WriteBusyLog.Text)
                        ? line : WriteBusyLog.Text + "\n" + line;
                    WriteBusyLogScroll.ScrollToEnd();
                }
            }
            if (Dispatcher.CheckAccess()) Apply();
            else Dispatcher.BeginInvoke(new Action(Apply));
        }

        // ---------- 事件 ----------
        /// <summary>「加载游戏目录」：弹出文件夹选择，保存所选路径并解析。</summary>
        private async void BtnLoad_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog
            {
                Title = "选择流放之路安装目录",
            };
            if (dlg.ShowDialog(this) != true) return;

            string gameDir = ResolveGameDir(dlg.FolderName);
            if (gameDir == null)
            {
                Log.Warn("所选目录无 Bundles2\\_.index.bin: " + dlg.FolderName);
                MessageBox.Show(this,
                    "所选目录（含一级子目录）下没有 Bundles2\\_.index.bin。\n请选择流放之路安装目录，例如 F:\\WeGameApps\\流放之路。",
                    "未找到游戏数据", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Log.Info($"选择游戏目录: {gameDir}");
            _cfgGameDir = gameDir;
            SaveConfig();
            await LoadAsync(gameDir);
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

        /// <summary>允许选到上一层目录（如 WeGameApps），自动向下找一级。</summary>
        static string ResolveGameDir(string dir)
        {
            if (File.Exists(Path.Combine(dir, "Bundles2", "_.index.bin"))) return dir;
            try
            {
                foreach (var sub in Directory.GetDirectories(dir))
                    if (File.Exists(Path.Combine(sub, "Bundles2", "_.index.bin")))
                        return sub;
            }
            catch { }
            return null;
        }

        // ================= 画面增强：Tab / 开关 / 补丁 =================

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

        static string ShortPath(string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            var parts = p.Split('/');
            return parts.Length <= 2 ? p : parts[^2] + "/" + parts[^1];
        }

        static ApplyItemVm WarnItem(string name, string file, string summary) =>
            new() { Tag = name, TagBrush = TagRedBrush, File = file, Summary = "注意：" + summary };

        // ---------- Tab 切换 ----------
        private void TabBeasts_Checked(object sender, RoutedEventArgs e)
        {
            if (BeastsPage == null || GraphicsPage == null || SettingsPage == null) return;
            CloseNameFilter();
            BeastsPage.Visibility = Visibility.Visible;
            GraphicsPage.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Collapsed;
            RecomputeColumnWidths();
        }

        // 页面隐藏期间 DataGrid 会以 0 宽度预算列宽并缓存（* 列塌缩到 MinColumnWidth、
        // 固定列被压到 40），切回可见后不会自动重算 → 这里重设一遍列宽强制重算。
        private void RecomputeColumnWidths()
        {
            if (BeastGrid == null || BeastGrid.Columns.Count == 0) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                foreach (var col in BeastGrid.Columns)
                {
                    var w = col.Width;
                    col.Width = DataGridLength.Auto;   // 先摘掉，触发宽度失效
                    col.Width = w;                      // 再还原，按当前实际宽度重算
                }
            }));
        }

        private void TabGraphics_Checked(object sender, RoutedEventArgs e)
        {
            if (BeastsPage == null || GraphicsPage == null || SettingsPage == null) return;
            CloseNameFilter();
            BeastsPage.Visibility = Visibility.Collapsed;
            GraphicsPage.Visibility = Visibility.Visible;
            SettingsPage.Visibility = Visibility.Collapsed;
        }

        private void TabSettings_Checked(object sender, RoutedEventArgs e)
        {
            if (BeastsPage == null || GraphicsPage == null || SettingsPage == null) return;
            CloseNameFilter();
            BeastsPage.Visibility = Visibility.Collapsed;
            GraphicsPage.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = Visibility.Visible;
            _ = LoadLeaguesAsync();   // 进设置页时顺手拉一次官方联赛列表（失败用本地默认值）
        }

        // ---------- 名称列头「显示选项」下拉 ----------
        bool _filterPopupProgrammaticClose;   // 区分程序性关闭与「点外部」关闭，避免误吞下次点击

        /// <summary>统一收起显示选项下拉（切 Tab / 滚动 / 移动窗口 / 按钮再点）。
        /// 这类关闭不应触发「点外部」的 300ms 点击抑制。</summary>
        void CloseNameFilter()
        {
            if (NameFilterPopup == null || !NameFilterPopup.IsOpen) return;
            _filterPopupProgrammaticClose = true;
            NameFilterPopup.IsOpen = false;
        }

        private void BtnNameFilter_Click(object sender, RoutedEventArgs e)
        {
            if (NameFilterPopup == null) return;
            if (NameFilterPopup.IsOpen) { CloseNameFilter(); return; }
            // StaysOpen=False：点列头图标会先自动关闭 Popup，紧随其后的 Click 不要立刻重开。
            // 只有「点外部」导致的关闭才需要抑制；切 Tab / 滚动 / 移动窗口的程序性关闭不该吞点击。
            if ((DateTime.UtcNow - _filterPopupClosedAt).TotalMilliseconds < 300) return;
            NameFilterPopup.PlacementTarget = sender as FrameworkElement;
            NameFilterPopup.IsOpen = true;
        }

        private void NameFilterPopup_Closed(object sender, EventArgs e)
        {
            if (_filterPopupProgrammaticClose) { _filterPopupProgrammaticClose = false; return; }
            _filterPopupClosedAt = DateTime.UtcNow;
        }

        /// <summary>三个显示开关变化：即时刷新列表与用途浮层，并落盘 config.ini。</summary>
        private void DisplayOpt_Changed(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _loadingDisplayPrefs) return;
            BeastVm.ShowFirstBorn = OptFirstBorn.IsChecked == true;
            BeastVm.ShowNameEn = OptNameEn.IsChecked == true;
            BeastVm.ShowUse = OptUse.IsChecked == true;
            foreach (var vm in _all) vm.Refresh();   // 英文名显隐 / 名称底色
            if (!BeastVm.ShowUse)
            {
                _popShowTimer.Stop();
                _popCell = null;
                UsePopup.IsOpen = false;
            }
            ApplyView();
            Raise(nameof(DisplayPrefsBadge));
            SaveConfig();
            Log.Info($"显示选项 · 初子={BeastVm.ShowFirstBorn} · 英文={BeastVm.ShowNameEn} · 用途={BeastVm.ShowUse}");
        }

        // ---------- 开关 / 芯片 ----------
        private void TglMinimap_Changed(object sender, RoutedEventArgs e)
        {
            if (TglMinimap == null || TglFog == null || _updatingFog) return; // _updatingFog=回显中
            _uiMinimap = TglMinimap.IsChecked == true;
            // 开启小地图全开时自动打开去雾（不锁定，用户仍可自由开关）
            if (_uiMinimap && !_uiFog)
            {
                _uiFog = true;
                TglFog.IsChecked = true; // 触发 TglFog_Changed → 刷新待应用
                return;
            }
            RefreshPendingUi();
        }

        private void TglFog_Changed(object sender, RoutedEventArgs e)
        {
            if (TglFog == null || _updatingFog) return;
            _uiFog = TglFog.IsChecked == true;
            RefreshPendingUi();
        }

        private void ChipViewDist_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && int.TryParse(rb.Tag as string, out var v))
            {
                // Tag=0「默认（真实数值）」：保持客户端原样，不改开/关与倍数
                _uiViewOn = v > 0 ? true : _diskViewOn;
                _uiViewDist = v;
                if (_session != null) RefreshPendingUi();
            }
        }

        private void ChipMinimapColor_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is not RadioButton rb || rb.Tag is not string id) return;
            _uiMinimapColor = Patches.ColorById(id).Id;
            _cfgMinimapColor = _uiMinimapColor;
            if (_updatingColor) return; // 回显阶段：仅更新状态，不保存/不算待应用
            SaveConfig();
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
                        _envFiles = await Task.Run(() => _session.FindFilesGrouped(Patches.PatEnv));
                        _affFiles = await Task.Run(() => _session.FindFilesGrouped(Patches.PatAffliction));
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
                (_diskMinimap, _diskFog, _diskViewOn, _diskViewMult, _diskMinimapColor) = await Task.Run(() =>
                {
                    bool mm = false, fog = false, vOn = false;
                    _minimapNeedsRepair = false;
                    int vMult = 3;
                    double vRaw = 3;
                    string colorId = _uiMinimapColor;
                    if (_session.PathsAvailable)
                    {
                        var mini = Patches.Find(Patches.All(3), Patches.IdMinimap);
                        foreach (var p in _session.FindFiles(Patches.PatMinimapVis))
                        {
                            var (text, _, _) = Patches.DecodeAuto(_session.ExtractFile(p));
                            if (Patches.NeedsMinimapRepair(text)) _minimapNeedsRepair = true;
                            // 我们自己的标记；或原版黑色迷雾渲染已被移除（＝被任意工具改过）
                            if (Regex.IsMatch(text, mini.Marker) ||
                                !Regex.IsMatch(text, @"res_color\s*=\s*float4\(\s*0\.0f\s*,\s*0\.0f\s*,\s*0\.0f"))
                            {
                                mm = true;
                                break;
                            }
                        }
                        // 当前迷雾颜色（无补丁标记时沿用配置值）
                        foreach (var p in _session.FindFiles(Patches.PatMinimapBlend))
                        {
                            var (text, _, _) = Patches.DecodeAuto(_session.ExtractFile(p));
                            var c = Patches.DetectMinimapColor(text);
                            if (c != null) { colorId = c; break; }
                        }
                        var ot = _session.FindFiles(Patches.PatCharacterOt);
                        if (ot.Count > 0)
                        {
                            // character.ot 多为 UTF-16（无 BOM），必须按实际编码解码
                            var (text, _, _) = Patches.DecodeAuto(_session.ExtractFile(ot[0]));
                            vOn = Regex.IsMatch(text, @"CreateCameraZoomNode\(");
                            var m = Regex.Match(text,
                                @"CreateCameraZoomNode\(\s*[^,)]+\s*,\s*[^,)]+\s*,\s*([0-9.]+)f\s*\)");
                            if (m.Success && double.TryParse(m.Groups[1].Value,
                                    NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                            {
                                vRaw = d;
                                vMult = (int)Math.Round(d);
                            }
                        }
                        if (_envFiles.Count > 0)
                        {
                            // env 是 JSON（多为 UTF-16）：任一文件仍含雾效键 → 视为未去雾。
                            // 藏身处（hideouts）的雾效不影响实际游玩，且个别文件格式差异可能导致清理失败，
                            // 不作为「去雾未开启」的判定依据，避免开关反复回弹为关闭。
                            var fogLeft = new List<string>();
                            foreach (var p in _envFiles)
                            {
                                if (p.Replace('\\', '/').Contains("/hideouts/")) continue;
                                string text;
                                try { (text, _, _) = Patches.DecodeAuto(_session.ExtractFile(p, useCache: true)); }
                                catch { continue; }
                                if (Patches.HasFogJsonKeys(text)) fogLeft.Add(p);
                            }
                            fog = fogLeft.Count == 0 && _envFiles.Count > 0;
                            if (fogLeft.Count > 0)
                                Log.Warn("去雾检测 · 仍有雾效的 env 文件 " + fogLeft.Count + " 个："
                                    + string.Join(", ", fogLeft.Take(3)) + (fogLeft.Count > 3 ? " …" : ""));
                        }
                    }
                    _diskViewRaw = vRaw;
                    return (mm, fog, vOn, vMult, colorId);
                });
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

            // 小地图迷雾颜色：以客户端实际值为准回显
            _uiMinimapColor = _diskMinimapColor;
            _updatingColor = true;
            foreach (var rb in new[] { ChipColorPurple, ChipColorPink, ChipColorOrange, ChipColorBlue, ChipColorWhite })
                rb.IsChecked = (rb.Tag as string) == _uiMinimapColor;
            _updatingColor = false;

            // 视距：真实倍数是 2/3/4/5 时直接选中对应项；
            // 不是（例如 1.6）或未开启时，选中第一项「默认」，非标准值显示在括号里。
            double raw = _diskViewRaw;
            bool rawIsStd = raw == 2 || raw == 3 || raw == 4 || raw == 5;
            _uiViewDist = 0;
            if (_diskViewOn && rawIsStd)
            {
                foreach (var rb in new[] { ChipVd2, ChipVd3, ChipVd4, ChipVd5 })
                {
                    if (int.TryParse(rb.Tag as string, out var v) && v == (int)raw)
                    {
                        rb.IsChecked = true;   // 触发 ChipViewDist_Checked
                        break;
                    }
                }
                _uiViewDist = (int)raw;
            }
            else
            {
                ChipVdDefault.Content = _diskViewOn && raw > 0
                    ? $"默认（{raw.ToString("0.##", CultureInfo.InvariantCulture)}）"
                    : "默认";
                ChipVdDefault.IsChecked = true;
                _uiViewDist = 0;
            }
            _uiViewOn = _diskViewOn; // 回显不算改动：恢复磁盘状态
        }

        // ---------- 待应用计数 ----------
        /// <summary>按功能项计数（魔物/小地图/视距/去雾各算 1 项），具体文件数在预览里显示。</summary>
        int CountPendingFiles(out int beastChanged)
        {
            beastChanged = 0;
            if (_session == null || _diskShown.Count == 0) return 0;
            foreach (var r in _session.Rows)
                if (_diskShown.TryGetValue(r.Row, out var d) && d != r.Shown) beastChanged++;
            int n = beastChanged > 0 ? 1 : 0;
            if (_session.PathsAvailable)
            {
                if (_uiMinimap != _diskMinimap ||
                    (_uiMinimap && (_uiMinimapColor != _diskMinimapColor || _minimapNeedsRepair))) n++;
                if (_uiViewOn != _diskViewOn ||
                    (_uiViewOn && _uiViewDist > 0 && _uiViewDist != _diskViewMult)) n++;
                if (_uiFog != _diskFog) n++;
            }
            // 性能补丁：与目标状态不一致时各算 1 项（只读 manifest，不扫描客户端）
            if (_uiNoCorpse != _manNoCorpse) n++;
            if (_uiParticleLevel != _manParticleLevel) n++;
            if (_uiMudLevel != _manMudLevel) n++;
            // 开关关着时勾选清单不产生任何补丁，改动它不应让主页出现「应用」按钮；
            // 只有开关本身变化，或开关打开时清单/档位变化才算待应用。
            if (_uiSkillBlock != _manSkillBlock
                || (_uiSkillBlock && (_uiBossProtect != _manBossProtect || !_selectedSkills.SetEquals(_manSkills)))) n++;
            if (_uiSpectre != _manSpectre
                || (_uiSpectre && !_selectedSpectres.SetEquals(_manSpectres))) n++;
            return n;
        }

        /// <summary>五项性能补丁是否有任一项与上次写回的清单不一致（需要重建写回计划）。</summary>
        bool PerfPending()
            => _uiNoCorpse != _manNoCorpse
            || _uiParticleLevel != _manParticleLevel
            || _uiMudLevel != _manMudLevel
            || _uiSkillBlock != _manSkillBlock
            || (_uiSkillBlock && (_uiBossProtect != _manBossProtect || !_selectedSkills.SetEquals(_manSkills)))
            || _uiSpectre != _manSpectre
            || (_uiSpectre && !_selectedSpectres.SetEquals(_manSpectres));

        bool _pendingRefreshQueued;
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

        void RefreshPendingUi()
        {
            int files = CountPendingFiles(out _);
            ApplyCountText.Text = files > 0 ? $"共 {files} 项改动" : "";
            // 顶部「改动数 + 应用」是唯一的待应用入口；与客户端一致时整体隐藏。
            // 注意：可见性只看「有无改动」，不看 busy/禁用状态——否则构建预览期间按钮会闪隐
            bool show = _session != null && files > 0;
            BtnApplyTop.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ApplyCountText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            BtnApplyTop.IsEnabled = show && ToolbarEnabled && !_planBusy;
        }

        // ---------- 写回计划与预览 ----------
        int BuildApplyPlan(Action<int, string> progress = null)
        {
            _planWrites = [];
            _planItems = [];
            if (_session == null) return 0;

            int beastChanged = 0, hiddenChanged = 0;
            // 可见集（名称过滤 / 初子开关）与写回集口径不同：隐藏行的勾选仍会持久化到客户端。
            // 这里统计被隐藏的改动数，在预览里明确告知，避免用户「改完隐藏就以为没生效」。
            var visibleRows = new HashSet<BeastVm>(FilteredVm());
            foreach (var r in _session.Rows)
            {
                if (!_diskShown.TryGetValue(r.Row, out var d) || d == r.Shown) continue;
                beastChanged++;
                if (!visibleRows.Any(vm => vm.Source.Row == r.Row)) hiddenChanged++;
            }
            if (beastChanged > 0)
            {
                var map = _session.Rows.Select(r => new KeyValuePair<int, bool>(r.Row, r.Shown));
                string detail = $"{beastChanged} 个显示位勾选变更"
                    + (hiddenChanged > 0 ? $"（其中 {hiddenChanged} 项当前被筛选隐藏，仍会写回）" : "");
                _planWrites.Add(new FileWrite
                {
                    Path = _session.BestiaryPath,
                    NewBytes = _session.NewBestiaryBytes(map),
                    FeatureName = "魔物显示",
                    Summary = detail,
                });
                _planItems.Add(new ApplyItemVm
                {
                    Tag = "魔物显示",
                    TagBrush = TagBlueBrush,
                    File = "data/…/" + System.IO.Path.GetFileName(_session.BestiaryPath),
                    Summary = detail,
                });
            }

            if (!_session.PathsAvailable) return _planWrites.Count;
            var feats = Patches.All(_uiViewDist > 0 ? _uiViewDist : _diskViewMult, _uiMinimapColor);

            bool minimapPending = _uiMinimap != _diskMinimap ||
                                  (_uiMinimap && (_uiMinimapColor != _diskMinimapColor || _minimapNeedsRepair));
            if (minimapPending)
            {
                var mini = Patches.Find(feats, Patches.IdMinimap);
                if (!_uiMinimap) PlanRestore([Patches.PatMinimapVis, Patches.PatMinimapBlend], "小地图全开");
                else if (_diskMinimap && !_minimapNeedsRepair) PlanMinimapRecolor();   // 已开启且无需修复，仅换色
                else PlanPatchOn(mini);   // 新开启，或旧补丁需要重写 visibility 着色器
            }

            bool viewPending = _uiViewOn != _diskViewOn ||
                               (_uiViewOn && _uiViewDist > 0 && _uiViewDist != _diskViewMult);
            if (viewPending)
            {
                var vd = Patches.Find(feats, Patches.IdViewDist);
                if (_uiViewOn) PlanPatchOn(vd);
                else PlanRestore([Patches.PatCharacterOt], "视野距离");
            }

            if (_uiFog != _diskFog)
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
            // 性能补丁要扫描成千上万个客户端文件：先给全窗进度反馈，再出预览。
            bool perf = PerfPending();
            if (perf) ShowWriteBusy("正在扫描性能补丁文件…");
            int n = await BuildApplyPlanSafeAsync(perf ? PerfProgress : null);
            if (perf) HideWriteBusy();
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

        void ShowPreview(int writeCount)
        {
            PreviewList.ItemsSource = _planItems;
            PreviewSubtitle.Text = writeCount > 0
                ? $"与纯净客户端比较 · 共 {writeCount} 个文件待写回"
                : _planItems.Count > 0
                    ? "未生成可写回的文件 · 请查看下方说明"
                    : "当前与客户端一致，无需写回";
            PreviewOk.IsEnabled = writeCount > 0;
            // 一次性动作：每次打开预览都重置，避免上次的勾选残留导致下次误清备份
            ForceBackupCheck.IsChecked = false;
            PreviewOverlay.Visibility = Visibility.Visible;
        }

        private void PreviewCancel_Click(object sender, RoutedEventArgs e)
            => PreviewOverlay.Visibility = Visibility.Collapsed;

        private void PreviewOverlay_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                PreviewOverlay.Visibility = Visibility.Collapsed;
                e.Handled = true;
            }
        }

        private void PreviewConfirm_Click(object sender, RoutedEventArgs e)
        {
            bool forceBackup = ForceBackupCheck.IsChecked == true;
            PreviewOverlay.Visibility = Visibility.Collapsed;
            if (_planWrites.Count == 0) return;
            _ = ApplyPlanAsync(forceBackup);
        }

        async Task ApplyPlanAsync(bool forceBackup = false)
        {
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
                    $"已写回 {writes.Count} 个文件（耗时 {sw.ElapsedMilliseconds}ms）。\n\n" +
                    (forceBackup
                        ? $"已强制重新备份：旧备份已清除，当前备份取自本次写回前的客户端。\n{bdir}"
                        : $"原版备份：{bdir}\n（只保存首次修改前的原版文件，重复补丁不会覆盖）"));
            }
            catch (Exception ex)
            {
                Log.Error("写回失败", ex);
                HideWriteBusy();
                ShowResult(false, "写回失败：" + ex.Message);
            }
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
            try
            {
                SetBusy(true, "正在还原原版文件…");
                Log.Info($"开始还原原版备份（{count} 个文件）…");
                var sw = Stopwatch.StartNew();
                int n = await Task.Run(() => GameSession.RestoreAll(_session.GameDir));
                sw.Stop();
                Log.Info($"还原完成 · {n} 个文件 · {sw.ElapsedMilliseconds}ms");
                ClearManifest();   // 客户端已回到最初状态，清掉性能补丁清单
                ShowResult(true, $"已还原 {n} 个原版文件（耗时 {sw.ElapsedMilliseconds}ms）。\n客户端已回到最初状态。");
                await LoadAsync();
            }
            catch (Exception ex)
            {
                SetBusy(false);
                Log.Error("还原原版备份失败", ex);
                ShowResult(false, "还原失败：" + ex.Message + "\n\n请确认游戏已关闭，且客户端目录可写。");
            }
        }

        private async void BtnPrice_Click(object sender, RoutedEventArgs e) => await RefreshPricesAsync(false);

        // 行情刷新闸门：silent 与手动共用，避免并发请求把旧结果套到新会话上
        int _priceGeneration;

        /// <summary>
        /// 拉取 poe.ninja 国际服行情并套用到行上。
        /// silent=true（启动时）：只静默刷新，不弹窗、不进 loading 遮罩。
        /// </summary>
        async Task RefreshPricesAsync(bool silent)
        {
            if (_session == null) return;
            var session = _session;   // 绑定本次会话，加载新目录后旧请求结果直接丢弃
            int gen = ++_priceGeneration;
            try
            {
                if (!silent) { PriceSpinning = true; SetBusy(true, "正在获取最新魔物行情…"); }
                Log.Info($"开始获取 poe.ninja 行情 · league={(string.IsNullOrWhiteSpace(_cfgIntlLeague) ? "auto" : _cfgIntlLeague)} · force={!silent}");
                var sw = Stopwatch.StartNew();
                var res = await NinjaPrices.FetchBeastsAsync(_exeDir, _cfgIntlLeague, force: !silent);
                // 期间换了目录或有更新的请求：丢弃旧结果，绝不套到新会话
                if (gen != _priceGeneration || !ReferenceEquals(session, _session)) return;
                int priced = ApplyNinjaPrices(res);
                sw.Stop();
                Log.Info($"poe.ninja 行情完成 · {res.League} · {priced} 只有价 · {(res.FromCache ? "缓存" : "网络")}{(res.NotModified ? "(304)" : "")} · " +
                         $"{sw.ElapsedMilliseconds}ms{(string.IsNullOrEmpty(res.Warning) ? "" : " · 降级:" + res.Warning)}");
                RebuildVm();

                if (!silent)
                {
                    string extra = res.FromCache && !string.IsNullOrEmpty(res.Warning)
                        ? "（官方接口暂时不可用，沿用上次结果）"
                        : res.NotModified ? "（官方数据暂无更新）" : "";
                    ShowResult(true, $"已获取 {priced} 只红野兽行情 · {res.League} · poe.ninja{extra}");
                }
            }
            catch (Exception ex)
            {
                Log.Error("获取 poe.ninja 行情失败", ex);
                if (!silent) ShowResult(false, "获取行情失败：" + ex.Message + "\n\n请检查网络或代理设置。");
            }
            finally
            {
                if (!silent) { SetBusy(false); PriceSpinning = false; }
            }
        }

        /// <summary>把行情套到 BeastRow（按英文名匹配，忽略音标/大小写），返回有价行数。</summary>
        int ApplyNinjaPrices(NinjaPrices.Result res)
        {
            if (_session == null || res?.Prices == null) return 0;
            int n = 0;
            foreach (var r in _session.Rows)
            {
                var key = NinjaPrices.Normalize(r.NameEn);
                if (key.Length > 0 && res.Prices.TryGetValue(key, out var p))
                {
                    r.PriceChaos = p.Chaos;
                    r.PriceDisplay = NinjaPrices.FormatChaos(p.Chaos) + "c";
                    r.PriceListings = p.Listings;
                    r.PriceLeague = res.League;
                    n++;
                }
                else
                {
                    r.PriceChaos = double.NaN;   // 官方无该野兽行情 → 价格留空
                    r.PriceDisplay = "";
                    r.PriceListings = 0;
                }
            }
            return n;
        }

        /// <summary>名称过滤：输入即生效（同时匹配中文 Name 与英文 NameEn）。</summary>
        void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _nameFilter = FilterBox.Text?.Trim() ?? "";
            if (_session != null) ApplyView();
        }

        /// <summary>复制已勾选（显示）的魔物名称，多个用 "|" 分割；名称含空格的用双引号包裹；排除初子。</summary>
        private void BtnCopyNames_Click(object sender, RoutedEventArgs e)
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

        // ---------- 释放魔物（按百分比坐标循环执行，支持快捷键 / 次数 / 间隔设置） ----------

        /// <summary>启动全局按键轮询（RegisterHotKey 可能被其他实例占用，轮询更可靠）。</summary>
        void StartHotkeyPoll()
        {
            _hotkeyPoll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            _hotkeyPoll.Tick += (s, e) => PollHotkeys();
            _hotkeyPoll.Start();
        }

        void PollHotkeys()
        {
            if (_settingsOpen) // 设置弹窗内按键用于录入快捷键，不触发释放
            {
                _startHotDown = _stopHotDown = false;
                return;
            }
            bool startNow = HotkeyDown(_startMod, _startVk);
            bool stopNow = HotkeyDown(_stopMod, _stopVk);
            if (startNow && !_startHotDown)
            {
                if (_releaseRunning) Log.Info("快捷键已按下，但当前正在释放，忽略");
                else if (HotkeyGameForeground()) StartRelease();
            }
            if (stopNow && !_stopHotDown && _releaseRunning) StopRelease("已停止释放");
            _startHotDown = startNow;
            _stopHotDown = stopNow;
        }

        /// <summary>快捷键触发释放前的「游戏前台」校验：游戏不在前台时提示（顶层卡片 + 托盘气泡）并取消，避免模拟点击落到别的窗口。</summary>
        bool HotkeyGameForeground()
        {
            var game = GameInput.FindGameWindow();
            if (game == IntPtr.Zero) return true; // 未找到游戏窗口：交给 StartRelease 统一提示
            var fg = GameInput.ForegroundWindow();
            if (fg == game) return true;           // 游戏已在前台：正常启动
            Log.Warn($"快捷键触发但游戏未在前台 · 前台 0x{fg.ToInt64():X}「{GameInput.WindowTitle(fg)}」");
            NotifyUser("游戏未在前台",
                "当前《流放之路》不在前台，已取消释放。\n请切回游戏窗口后再按开启快捷键。");
            return false;
        }

        /// <summary>主键按下且修饰键状态与快捷键完全一致（避免 Ctrl+Insert 被 Ctrl+Shift+Insert 误触发）。</summary>
        static bool HotkeyDown(int mod, int vk)
        {
            if (vk == 0) return false;
            int cur = (GameInput.IsKeyDown(GameInput.VkControl) ? 1 : 0)
                    | (GameInput.IsKeyDown(GameInput.VkAlt) ? 2 : 0)
                    | (GameInput.IsKeyDown(GameInput.VkShift) ? 4 : 0);
            return cur == mod && GameInput.IsKeyDown(vk);
        }

        /// <summary>把 "Ctrl+Insert" 解析成 修饰键位 + 虚拟键码；失败返回 false。</summary>
        static bool TryParseHotkey(string text, out int mod, out int vk)
        {
            mod = 0;
            vk = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            foreach (var raw in text.Split('+'))
            {
                var part = raw.Trim();
                if (part.Length == 0) return false;
                switch (part.ToLowerInvariant())
                {
                    case "ctrl":
                    case "control": mod |= 1; continue;
                    case "alt": mod |= 2; continue;
                    case "shift": mod |= 4; continue;
                }
                if (vk != 0) return false; // 只允许一个主键
                vk = VkFromPart(part);
                if (vk == 0) return false;
            }
            return mod != 0 && vk != 0;
        }

        /// <summary>主键名 → 虚拟键码（支持 A-Z / 0-9 / Insert / Delete / F1 等 Key 枚举名）。</summary>
        static int VkFromPart(string part)
        {
            if (part.Length == 1)
            {
                char c = char.ToUpperInvariant(part[0]);
                if (c >= 'A' && c <= 'Z') return c;
                if (c >= '0' && c <= '9') return 0x30 + (c - '0');
                return 0;
            }
            if (Enum.TryParse<Key>(part, true, out var key))
                return KeyInterop.VirtualKeyFromKey(key);
            return 0;
        }

        static string KeyName(Key key)
        {
            if (key >= Key.D0 && key <= Key.D9) return ((int)(key - Key.D0)).ToString();
            return key.ToString();
        }

        /// <summary>修饰键位 + 虚拟键码 → "Ctrl+Insert" 形式的文本。</summary>
        static string HotkeyText(int mod, int vk)
        {
            var sb = new StringBuilder();
            if ((mod & 1) != 0) sb.Append("Ctrl+");
            if ((mod & 2) != 0) sb.Append("Alt+");
            if ((mod & 4) != 0) sb.Append("Shift+");
            sb.Append(KeyName(KeyInterop.KeyFromVirtualKey(vk)));
            return sb.ToString();
        }

        /// <summary>按配置文本刷新快捷键缓存；非法值回退到默认 Ctrl+Insert / Ctrl+Delete，并回写规范文本。</summary>
        void RefreshHotkeys()
        {
            if (!TryParseHotkey(_cfgStartHotkey, out _startMod, out _startVk))
            {
                _startMod = 1;
                _startVk = KeyInterop.VirtualKeyFromKey(Key.Insert);
            }
            if (!TryParseHotkey(_cfgStopHotkey, out _stopMod, out _stopVk))
            {
                _stopMod = 1;
                _stopVk = KeyInterop.VirtualKeyFromKey(Key.Delete);
            }
            _cfgStartHotkey = HotkeyText(_startMod, _startVk);
            _cfgStopHotkey = HotkeyText(_stopMod, _stopVk);
        }

        /// <summary>「释放」按钮：开始 / 停止。</summary>
        void BtnRelease_Click(object sender, RoutedEventArgs e)
        {
            if (_releaseRunning) StopRelease("已停止释放");
            else StartRelease();
        }

        /// <summary>开始释放：找游戏窗口 → 最小化工具 → 循环三步点击（次数由设置决定，0 = 一直执行）。</summary>
        async void StartRelease()
        {
            if (_releaseRunning) return;
            CloseCoordinatePreview(); // 预览覆盖层会挡住点击，开始前先关掉
            var hwnd = GameInput.FindGameWindow();
            if (hwnd == IntPtr.Zero)
            {
                // 后台/最小化时主窗口内的 ResultOverlay 看不见 → 走顶层卡片 + 托盘气泡
                NotifyUser("未找到游戏窗口", "没有找到《流放之路》的游戏窗口，已取消释放。\n请先启动游戏，再按开启快捷键。");
                return;
            }
            _releaseHwnd = hwnd;
            // 游戏由 WeGame 以管理员权限启动时，普通权限进程的模拟点击会被 UIPI 丢弃，
            // 且 GetAsyncKeyState 在前台为高权限窗口时返回 0（快捷键也会失效）。
            if (GameInput.IsWindowElevated(hwnd) && !GameInput.IsSelfElevated())
            {
                Log.Warn("权限不足：游戏以管理员运行，本工具是普通权限");
                NotifyUser("权限不足", "游戏以管理员权限运行，本工具需要同等权限才能模拟点击和识别快捷键。\n请关闭本工具后右键「以管理员身份运行」，或重新以管理员身份启动。");
                return;
            }
            _releaseRunning = true;
            BtnRelease.Content = "停止";
            GameInput.Activate(hwnd); // 先让游戏到前台，否则点击可能落在其他窗口上
            var cr = GameInput.GetClientScreenRect(hwnd);
            Log.Info($"开始释放 · 窗口 0x{hwnd.ToInt64():X}「{GameInput.WindowTitle(hwnd)}」 · " +
                     $"客户区 {cr.Left},{cr.Top} {cr.Width}x{cr.Height} · " +
                     $"卡片 {_cfgReleaseHoverX:0.#}% , {_cfgReleaseHoverY:0.#}% · " +
                     $"X {_cfgReleaseRemoveX:0.#}% , {_cfgReleaseRemoveY:0.#}% · " +
                     $"确定 {_cfgReleaseOkX:0.#}% , {_cfgReleaseOkY:0.#}% · " +
                     $"步骤等待 悬停{_cfgHoverWait}/缓冲{_cfgMoveWait}/弹窗{_cfgDialogWait}ms · " +
                     $"间隔 {_cfgReleaseInterval}ms · " +
                     $"次数 {(_cfgReleaseCount == 0 ? "不限" : _cfgReleaseCount.ToString())}");
            // 工具窗口默认居中，可能正好盖住游戏内的点击位置，最小化后再操作
            WindowState = WindowState.Minimized;
            var cts = new CancellationTokenSource();
            _releaseCts = cts;
            try
            {
                await Task.Delay(250, cts.Token); // 等最小化动画结束，再确保游戏在前台
                if (!_releaseRunning) return;
                GameInput.Activate(_releaseHwnd);
                await RunReleaseLoop(cts.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Error("释放循环异常", ex);
                StopRelease("释放出错：" + ex.Message);
            }
            finally
            {
                // 循环已退出（含被取消），此刻释放 CTS 才安全
                if (ReferenceEquals(_releaseCts, cts)) _releaseCts = null;
                cts.Dispose();
            }
        }

        /// <summary>循环：① 悬停第一只魔物等 X 出现 ② 点 X ③ 点弹窗「确定」④ 等间隔；次数用尽自动停止。</summary>
        async Task RunReleaseLoop(CancellationToken token)
        {
            int loops = 0;
            while (_releaseRunning)
            {
                if (!GameInput.IsValidWindow(_releaseHwnd))
                {
                    _releaseHwnd = GameInput.FindGameWindow();
                    if (_releaseHwnd == IntPtr.Zero)
                    {
                        StopRelease("游戏窗口已关闭，停止释放");
                        return;
                    }
                }
                var r = GameInput.GetClientScreenRect(_releaseHwnd);
                if (r.Width <= 0 || r.Height <= 0)
                {
                    if (!await ReleaseDelay(300, token)) return;
                    continue;
                }
                loops++;

                // 确保游戏在前台：工具最小化后若焦点被别的窗口抢走，模拟点击会落空
                if (GameInput.ForegroundWindow() != _releaseHwnd)
                {
                    GameInput.Activate(_releaseHwnd);
                    if (loops == 1 && GameInput.ForegroundWindow() != _releaseHwnd)
                        Log.Warn($"激活游戏窗口失败 · 前台 0x{GameInput.ForegroundWindow().ToInt64():X}「{GameInput.WindowTitle(GameInput.ForegroundWindow())}」");
                }

                // 第一步：鼠标移动到第一只魔物上，X 按钮才会出现
                int ax = RelX(r, _cfgReleaseHoverX), ay = RelY(r, _cfgReleaseHoverY);
                GameInput.MoveTo(ax, ay);
                if (loops == 1)
                {
                    var cur = GameInput.CursorPosition();
                    Log.Info($"首轮坐标 · 客户区 {r.Left},{r.Top} {r.Width}x{r.Height} · 卡片目标 {ax},{ay} · 实际光标 {cur.X},{cur.Y}");
                }
                if (!await ReleaseDelay(_cfgHoverWait, token)) return;

                // 第二步：移动到 X 上并左键点击
                int bx = RelX(r, _cfgReleaseRemoveX), by = RelY(r, _cfgReleaseRemoveY);
                GameInput.MoveTo(bx, by);
                if (!await ReleaseDelay(_cfgMoveWait, token)) return;
                GameInput.LeftClickHere();
                if (!await ReleaseDelay(_cfgDialogWait, token)) return;

                // 第三步：移动到弹窗「确定」并点击
                int cx = RelX(r, _cfgReleaseOkX), cy = RelY(r, _cfgReleaseOkY);
                GameInput.MoveTo(cx, cy);
                if (!await ReleaseDelay(_cfgMoveWait, token)) return;
                GameInput.LeftClickHere();
                if (!await ReleaseDelay(_cfgReleaseInterval, token)) return; // 等释放动画和列表刷新

                if (_cfgReleaseCount > 0 && loops >= _cfgReleaseCount)
                {
                    StopRelease($"已完成 {_cfgReleaseCount} 次释放，自动停止");
                    return;
                }
            }
        }

        /// <summary>释放循环内的可取消等待；返回 false 表示已停止。</summary>
        async Task<bool> ReleaseDelay(int ms, CancellationToken token)
        {
            try { await Task.Delay(Math.Max(1, ms), token); }
            catch (OperationCanceledException) { return false; }
            return _releaseRunning;
        }

        static int RelX(GameInput.Rect r, double percent) =>
            r.Left + (int)Math.Round(r.Width * percent / 100.0);

        static int RelY(GameInput.Rect r, double percent) =>
            r.Top + (int)Math.Round(r.Height * percent / 100.0);

        void StopRelease(string message)
        {
            if (!_releaseRunning) return;
            _releaseRunning = false;
            _releaseCts?.Cancel();
            _releaseCts = null;
            _releaseHwnd = IntPtr.Zero;
            BtnRelease.Content = "释放";
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            if (!string.IsNullOrEmpty(message))
            {
                SetStatus(message);
                Log.Info(message);
            }
        }

        // ---------- 释放设置弹窗（齿轮图标打开） ----------

        void BtnReleaseSettings_Click(object sender, RoutedEventArgs e)
        {
            if (_releaseRunning) StopRelease("已停止释放");
            HkStartBox.Text = _cfgStartHotkey;
            HkStopBox.Text = _cfgStopHotkey;
            TxtReleaseCount.Text = _cfgReleaseCount.ToString();
            TxtReleaseInterval.Text = _cfgReleaseInterval.ToString();
            TxtHoverWait.Text = _cfgHoverWait.ToString();
            TxtMoveWait.Text = _cfgMoveWait.ToString();
            TxtDialogWait.Text = _cfgDialogWait.ToString();
            TxtHoverX.Text = _cfgReleaseHoverX.ToString("0.#", CultureInfo.InvariantCulture);
            TxtHoverY.Text = _cfgReleaseHoverY.ToString("0.#", CultureInfo.InvariantCulture);
            TxtRemoveX.Text = _cfgReleaseRemoveX.ToString("0.#", CultureInfo.InvariantCulture);
            TxtRemoveY.Text = _cfgReleaseRemoveY.ToString("0.#", CultureInfo.InvariantCulture);
            TxtOkX.Text = _cfgReleaseOkX.ToString("0.#", CultureInfo.InvariantCulture);
            TxtOkY.Text = _cfgReleaseOkY.ToString("0.#", CultureInfo.InvariantCulture);
            _startHotDown = _stopHotDown = false;
            _settingsOpen = true;
            ReleaseHint("");
            ReleaseOverlay.Visibility = Visibility.Visible;
            ReleaseOverlay.Focus();
        }

        /// <summary>弹窗内的校验提示（空字符串 = 隐藏）。</summary>
        void ReleaseHint(string message)
        {
            TxtReleaseHint.Text = message ?? "";
            TxtReleaseHint.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        void HideReleaseSettings(object sender, RoutedEventArgs e)
        {
            CloseCoordinatePreview(); // 关闭预览（不回填）
            ReleaseOverlay.Visibility = Visibility.Collapsed;
            _settingsOpen = false;
            _startHotDown = _stopHotDown = false;
        }

        void ReleaseOverlay_Backdrop(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource == ReleaseOverlay) HideReleaseSettings(null, null);
        }

        void ReleaseOverlay_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                HideReleaseSettings(null, null);
            }
        }

        /// <summary>快捷键输入框：点进去直接按组合键录入（需含 Ctrl / Alt / Shift）。</summary>
        void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            if (sender is not TextBox box) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape)
            {
                HideReleaseSettings(null, null);
                return;
            }
            // 只按修饰键：继续等待主键
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
                or Key.None or Key.ImeProcessed or Key.DeadCharProcessed)
                return;
            int mod = 0;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mod |= 1;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mod |= 2;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mod |= 4;
            if (mod == 0)
            {
                ReleaseHint("快捷键需包含 Ctrl / Alt / Shift");
                return;
            }
            var vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk != 0)
            {
                box.Text = HotkeyText(mod, vk);
                ReleaseHint("");
            }
        }

        void SaveReleaseSettings(object sender, RoutedEventArgs e)
        {
            if (!TryParseHotkey(HkStartBox.Text, out var sm, out var sv))
            {
                ReleaseHint("开启快捷键无效：请点输入框后按 Ctrl / Alt / Shift + 主键");
                return;
            }
            if (!TryParseHotkey(HkStopBox.Text, out var pm, out var pv))
            {
                ReleaseHint("停止快捷键无效：请点输入框后按 Ctrl / Alt / Shift + 主键");
                return;
            }
            if (sm == pm && sv == pv)
            {
                ReleaseHint("开启与停止快捷键不能相同");
                return;
            }
            if (!int.TryParse(TxtReleaseCount.Text.Trim(), out var count) || count < 0)
            {
                ReleaseHint("执行次数需为 0 或正整数（0 = 不限制）");
                return;
            }
            if (!int.TryParse(TxtReleaseInterval.Text.Trim(), out var interval) || interval < 0)
            {
                ReleaseHint("间隔时间需为不小于 0 的整数（毫秒）");
                return;
            }
            if (!int.TryParse(TxtHoverWait.Text.Trim(), out var hoverWait) || hoverWait < 0)
            {
                ReleaseHint("步骤①悬停后等待需为不小于 0 的整数（毫秒）");
                return;
            }
            if (!int.TryParse(TxtMoveWait.Text.Trim(), out var moveWait) || moveWait < 0)
            {
                ReleaseHint("点击前缓冲需为不小于 0 的整数（毫秒）");
                return;
            }
            if (!int.TryParse(TxtDialogWait.Text.Trim(), out var dialogWait) || dialogWait < 0)
            {
                ReleaseHint("步骤②点击后等待需为不小于 0 的整数（毫秒）");
                return;
            }
            if (!TryPercent(TxtHoverX.Text, out var hvx) || !TryPercent(TxtHoverY.Text, out var hvy)
                || !TryPercent(TxtRemoveX.Text, out var rvx) || !TryPercent(TxtRemoveY.Text, out var rvy)
                || !TryPercent(TxtOkX.Text, out var okx) || !TryPercent(TxtOkY.Text, out var oky))
            {
                ReleaseHint("点击坐标需为 0 ~ 100 的百分比");
                return;
            }
            _startMod = sm; _startVk = sv;
            _stopMod = pm; _stopVk = pv;
            _cfgStartHotkey = HotkeyText(sm, sv);
            _cfgStopHotkey = HotkeyText(pm, pv);
            _cfgReleaseCount = count;
            _cfgReleaseInterval = interval;
            _cfgHoverWait = hoverWait;
            _cfgMoveWait = moveWait;
            _cfgDialogWait = dialogWait;
            _cfgReleaseHoverX = hvx; _cfgReleaseHoverY = hvy;
            _cfgReleaseRemoveX = rvx; _cfgReleaseRemoveY = rvy;
            _cfgReleaseOkX = okx; _cfgReleaseOkY = oky;
            SaveConfig();
            HideReleaseSettings(null, null);
            SetStatus($"释放设置已保存 · 开启 {_cfgStartHotkey} · 停止 {_cfgStopHotkey} · " +
                      $"次数 {(_cfgReleaseCount == 0 ? "不限" : _cfgReleaseCount.ToString())} · 间隔 {_cfgReleaseInterval}ms");
            Log.Info($"释放设置已保存 · 开启 {_cfgStartHotkey} · 停止 {_cfgStopHotkey} · " +
                     $"次数 {_cfgReleaseCount} · 间隔 {_cfgReleaseInterval}ms · " +
                     $"步骤等待 悬停{_cfgHoverWait}/缓冲{_cfgMoveWait}/弹窗{_cfgDialogWait}ms · " +
                     $"卡片 {_cfgReleaseHoverX:0.#},{_cfgReleaseHoverY:0.#} · " +
                     $"X {_cfgReleaseRemoveX:0.#},{_cfgReleaseRemoveY:0.#} · " +
                     $"确定 {_cfgReleaseOkX:0.#},{_cfgReleaseOkY:0.#}");
        }

        static bool TryPercent(string text, out double value)
        {
            value = 0;
            // 用户输入同时接受不变 culture（8.9）与本地 culture（逗号小数区域 8,9），
            // 与 config 保存用的 InvariantCulture 互不冲突。
            var s = text?.Trim();
            bool ok = double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                   || double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
            if (!ok) return false;
            return value >= 0 && value <= 100;
        }

        // ---------- 坐标预览（可拖动 / 方向键微调，点「确定」回填） ----------

        const int WM_NCHITTEST = 0x0084;

        /// <summary>「预览」/「确定」：开启或结束坐标预览模式。</summary>
        void BtnReleasePreview_Click(object sender, RoutedEventArgs e)
        {
            if (_previewWin != null)
            {
                EndCoordinatePreview(true);
                return;
            }
            if (!TryPercent(TxtHoverX.Text, out var hvx) || !TryPercent(TxtHoverY.Text, out var hvy)
                || !TryPercent(TxtRemoveX.Text, out var rvx) || !TryPercent(TxtRemoveY.Text, out var rvy)
                || !TryPercent(TxtOkX.Text, out var okx) || !TryPercent(TxtOkY.Text, out var oky))
            {
                ReleaseHint("点击坐标需为 0 ~ 100 的百分比");
                return;
            }
            var hwnd = GameInput.FindGameWindow();
            if (hwnd == IntPtr.Zero)
            {
                ReleaseHint("未找到游戏窗口，请先启动流放之路。");
                return;
            }
            var r = GameInput.GetClientScreenRect(hwnd);
            if (r.Width <= 0 || r.Height <= 0)
            {
                ReleaseHint("游戏窗口当前不可见，无法预览");
                return;
            }
            ReleaseHint("");
            StartCoordinatePreview(r, new[]
            {
                (hvx, hvy, "① 魔物卡片"),
                (rvx, rvy, "② X 按钮"),
                (okx, oky, "③ 确定按钮"),
            });
        }

        /// <summary>开启预览：全屏透明层只画三个圆点，其余区域鼠标穿透（对话框仍可点）。</summary>
        void StartCoordinatePreview(GameInput.Rect gameRect, (double X, double Y, string Label)[] points)
        {
            CloseCoordinatePreview();
            _previewRect = gameRect;
            var canvas = new Canvas { Background = Brushes.Transparent, Focusable = true };
            _previewCanvas = canvas;
            var win = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = SystemParameters.VirtualScreenLeft,
                Top = SystemParameters.VirtualScreenTop,
                Width = SystemParameters.VirtualScreenWidth,
                Height = SystemParameters.VirtualScreenHeight,
            };
            win.Content = canvas;
            win.SourceInitialized += (s, e) =>
            {
                var src = HwndSource.FromHwnd(new WindowInteropHelper(win).Handle);
                src?.AddHook(PreviewHitTest);
            };
            win.Loaded += (s, e) =>
            {
                canvas.Focus();
                foreach (var p in points)
                {
                    int sx = gameRect.Left + (int)Math.Round(gameRect.Width * p.X / 100.0);
                    int sy = gameRect.Top + (int)Math.Round(gameRect.Height * p.Y / 100.0);
                    var at = canvas.PointFromScreen(new Point(sx, sy));

                    var dot = new System.Windows.Shapes.Ellipse
                    {
                        Width = 26,
                        Height = 26,
                        Stroke = new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28)),
                        StrokeThickness = 2,
                        Fill = new SolidColorBrush(Color.FromArgb(0x55, 0xC6, 0x28, 0x28)),
                        Cursor = Cursors.SizeAll,
                    };
                    Canvas.SetLeft(dot, at.X - 13);
                    Canvas.SetTop(dot, at.Y - 13);
                    canvas.Children.Add(dot);

                    var tag = new TextBlock
                    {
                        Text = p.Label,
                        FontSize = 12,
                        Foreground = Brushes.White,
                        Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x1F, 0x29, 0x37)),
                        Padding = new Thickness(6, 2, 6, 2),
                        IsHitTestVisible = false,
                    };
                    Canvas.SetLeft(tag, at.X + 16);
                    Canvas.SetTop(tag, at.Y - 12);
                    canvas.Children.Add(tag);

                    _previewMarks.Add(new PreviewMarker { Dot = dot, Tag = tag, X = at.X, Y = at.Y });
                }
            };
            // 拖动
            canvas.MouseLeftButtonDown += (s, e) =>
            {
                int idx = HitPreviewMarker(e.GetPosition(canvas));
                if (idx < 0) return;
                _previewSel = idx;
                _dragFrom = e.GetPosition(canvas);
                _dragOrigin = new Point(_previewMarks[idx].X, _previewMarks[idx].Y);
                canvas.CaptureMouse();
                canvas.Focus();
                RefreshPreviewStyles();
            };
            canvas.MouseMove += (s, e) =>
            {
                if (_previewSel < 0 || !canvas.IsMouseCaptured) return;
                var p = e.GetPosition(canvas);
                MovePreviewMarker(_previewSel,
                    _dragOrigin.X + (p.X - _dragFrom.X),
                    _dragOrigin.Y + (p.Y - _dragFrom.Y));
            };
            canvas.MouseLeftButtonUp += (s, e) =>
            {
                if (canvas.IsMouseCaptured) canvas.ReleaseMouseCapture();
            };
            // 方向键微调（Shift = 10 px）
            win.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    EndCoordinatePreview(false);
                    return;
                }
                if (_previewSel < 0) return;
                double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
                double dx = 0, dy = 0;
                switch (e.Key)
                {
                    case Key.Left: dx = -step; break;
                    case Key.Right: dx = step; break;
                    case Key.Up: dy = -step; break;
                    case Key.Down: dy = step; break;
                    default: return;
                }
                e.Handled = true;
                var m = _previewMarks[_previewSel];
                MovePreviewMarker(_previewSel, m.X + dx, m.Y + dy);
            };
            _previewWin = win;
            win.Show();
            win.Activate();
            BtnReleasePreview.Content = "确定";
        }

        /// <summary>覆盖层命中测试：只有圆点附近接受鼠标，其他区域穿透给下层对话框 / 游戏。</summary>
        IntPtr PreviewHitTest(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_NCHITTEST) return IntPtr.Zero;
            handled = true;
            var v = lParam.ToInt64();
            int sx = unchecked((short)(v & 0xFFFF));
            int sy = unchecked((short)((v >> 16) & 0xFFFF));
            if (_previewWin == null || _previewCanvas == null) return (IntPtr)(-1); // HTTRANSPARENT
            double scale = VisualTreeHelper.GetDpi(_previewWin).DpiScaleX;
            double radius = 24 * scale;
            foreach (var m in _previewMarks)
            {
                var p = _previewCanvas.PointToScreen(new Point(m.X, m.Y));
                if (Math.Abs(p.X - sx) <= radius && Math.Abs(p.Y - sy) <= radius)
                    return (IntPtr)1; // HTCLIENT
            }
            return (IntPtr)(-1);
        }

        int HitPreviewMarker(Point p)
        {
            int best = -1;
            double bestD = 28;
            for (int i = 0; i < _previewMarks.Count; i++)
            {
                var m = _previewMarks[i];
                double d = Math.Max(Math.Abs(p.X - m.X), Math.Abs(p.Y - m.Y));
                if (d <= bestD) { bestD = d; best = i; }
            }
            return best;
        }

        void MovePreviewMarker(int index, double x, double y)
        {
            var m = _previewMarks[index];
            m.X = x;
            m.Y = y;
            Canvas.SetLeft(m.Dot, x - 13);
            Canvas.SetTop(m.Dot, y - 13);
            Canvas.SetLeft(m.Tag, x + 16);
            Canvas.SetTop(m.Tag, y - 12);
        }

        void RefreshPreviewStyles()
        {
            for (int i = 0; i < _previewMarks.Count; i++)
            {
                var m = _previewMarks[i];
                bool sel = i == _previewSel;
                m.Dot.StrokeThickness = sel ? 3 : 2;
                m.Dot.Fill = new SolidColorBrush(sel
                    ? Color.FromArgb(0x99, 0xC6, 0x28, 0x28)
                    : Color.FromArgb(0x55, 0xC6, 0x28, 0x28));
            }
        }

        /// <summary>结束预览；apply = true 时把三个圆点的当前位置换算成百分比回填到输入框。</summary>
        void EndCoordinatePreview(bool apply)
        {
            if (_previewWin == null) return;
            if (apply && _previewCanvas != null && _previewRect.Width > 0 && _previewRect.Height > 0)
            {
                var vals = new double[6];
                for (int i = 0; i < _previewMarks.Count && i < 3; i++)
                {
                    var sp = _previewCanvas.PointToScreen(new Point(_previewMarks[i].X, _previewMarks[i].Y));
                    vals[i * 2] = Math.Max(0, Math.Min(100, Math.Round((sp.X - _previewRect.Left) * 100.0 / _previewRect.Width, 1)));
                    vals[i * 2 + 1] = Math.Max(0, Math.Min(100, Math.Round((sp.Y - _previewRect.Top) * 100.0 / _previewRect.Height, 1)));
                }
                TxtHoverX.Text = vals[0].ToString("0.#", CultureInfo.InvariantCulture);
                TxtHoverY.Text = vals[1].ToString("0.#", CultureInfo.InvariantCulture);
                TxtRemoveX.Text = vals[2].ToString("0.#", CultureInfo.InvariantCulture);
                TxtRemoveY.Text = vals[3].ToString("0.#", CultureInfo.InvariantCulture);
                TxtOkX.Text = vals[4].ToString("0.#", CultureInfo.InvariantCulture);
                TxtOkY.Text = vals[5].ToString("0.#", CultureInfo.InvariantCulture);
                ReleaseHint("");
            }
            CloseCoordinatePreview();
            Activate();
        }

        void CloseCoordinatePreview()
        {
            var win = _previewWin;
            _previewWin = null;
            _previewCanvas = null;
            _previewMarks.Clear();
            _previewSel = -1;
            BtnReleasePreview.Content = "预览";
            if (win != null)
            {
                try { win.Close(); } catch { }
            }
        }

        // 市集查询 JSON：{name} 换成野兽名（monster.beast 分类 + 价格升序）
        // 国际服带 status=securable；国服不带 status（腾讯市集不提供在线状态，由站点自己处理）
        const string MarketQueryJson =
            "{\"query\":{\"status\":{\"option\":\"securable\"},\"type\":\"{name}\"," +
            "\"stats\":[{\"type\":\"and\",\"filters\":[]}]," +
            "\"filters\":{\"type_filters\":{\"filters\":{\"category\":{\"option\":\"monster.beast\"}}}}}," +
            "\"sort\":{\"price\":\"asc\"}}";
        const string MarketQueryJsonCn =
            "{\"query\":{\"type\":\"{name}\"," +
            "\"stats\":[{\"type\":\"and\",\"filters\":[]}]," +
            "\"filters\":{\"type_filters\":{\"filters\":{\"category\":{\"option\":\"monster.beast\"}}}}}," +
            "\"sort\":{\"price\":\"asc\"}}";

        /// <summary>右键菜单打开时：选中该行并收起用途弹层。</summary>
        void BeastGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            _popCell = null;
            _popShowTimer.Stop();
            _popCloseTimer.Stop();
            UsePopup.IsOpen = false;
            if (e.OriginalSource is DependencyObject src)
            {
                var row = FindAncestor<DataGridRow>(src);
                if (row != null) row.IsSelected = true;
            }
        }

        /// <summary>右键「市集（国际服）」。</summary>
        private void MarketGlobal_Click(object sender, RoutedEventArgs e)
            => OpenMarket(sender as FrameworkElement, _cfgMarketUrl, MarketQueryJson, "国际服");

        /// <summary>右键「市集（国服）」。</summary>
        private void MarketCn_Click(object sender, RoutedEventArgs e)
            => OpenMarket(sender as FrameworkElement, _cfgMarketCnUrl, MarketQueryJsonCn, "国服", cn: true);

        /// <summary>打开市集搜索页：MenuItem 的 DataContext 经可视化树继承自行 → BeastVm。
        /// 国服市集的物品名是中文（type 用中文名），国际服用英文名。</summary>
        void OpenMarket(FrameworkElement menuItem, string template, string queryJson, string label, bool cn = false)
        {
            if (menuItem?.DataContext is not BeastVm vm) return;
            string name = cn
                ? (string.IsNullOrEmpty(vm.Source.Name) ? vm.Source.NameEn : vm.Source.Name)
                : (string.IsNullOrEmpty(vm.Source.NameEn) ? vm.Source.Name : vm.Source.NameEn);
            string q = Uri.EscapeDataString(queryJson.Replace("{name}", name ?? ""));
            string url = (template ?? "")
                         .Replace("{q}", q)
                         .Replace("{name}", Uri.EscapeDataString(name ?? ""));
            try
            {
                // 中文赛季名等非 ASCII 字符交给 Uri 归一化编码（不会双编码已转义的 %xx）
                string finalUrl = Uri.IsWellFormedUriString(url, UriKind.Absolute)
                    ? new Uri(url).AbsoluteUri : url;
                Log.Info($"打开{label}市集 · {vm.Name} · " + finalUrl);
                Process.Start(new ProcessStartInfo(finalUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error($"打开{label}市集失败", ex);
                SetStatus($"打开{label}市集失败: " + ex.Message);
            }
        }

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

        // ================= 国服价格查询（右键菜单） =================

        bool _priceBusy;

        private async void QueryCnPrice_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not BeastVm vm) return;
            _priceVm = vm;
            ShowPriceOverlay(vm);
            await RunPriceQueryAsync();
        }

        void ShowPriceOverlay(BeastVm vm)
        {
            PriceSubtitle.Text = string.IsNullOrEmpty(_cfgCnLeague)
                ? vm.Name : $"{vm.Name} · {_cfgCnLeague}";
            PriceMedian.Text = "—";
            PriceAverage.Text = "—";
            PriceSample.Text = "—";
            PriceList.ItemsSource = null;
            PriceEmpty.Text = "正在查询…";
            PriceEmpty.Visibility = Visibility.Visible;
            PriceHint.Text = "";
            PriceRefreshBtn.IsEnabled = true;
            PriceOverlay.Visibility = Visibility.Visible;
            PriceOverlay.Focus();          // 让 Esc / 键盘事件能被遮罩接收
            Keyboard.Focus(PriceOverlay);
        }

        async Task RunPriceQueryAsync()
        {
            var vm = _priceVm;
            if (vm == null || _priceBusy) return;

            string name = vm.Source.Name;
            PriceSubtitle.Text = $"{name} · {_cfgCnLeague}";

            PriceMedian.Text = PriceAverage.Text = PriceSample.Text = "—";
            PriceList.ItemsSource = null;
            PriceHint.Text = "";

            if (string.IsNullOrEmpty(_cnSess))
            {
                PriceEmpty.Text = "未设置 POESESSID。\n请到「设置」页填写国服登录凭证后再查询。";
                PriceEmpty.Visibility = Visibility.Visible;
                return;
            }

            _priceBusy = true;
            PriceRefreshBtn.IsEnabled = false;
            PriceEmpty.Text = "正在查询…";
            PriceEmpty.Visibility = Visibility.Visible;
            try
            {
                Log.Info($"查询国服价格 · {name} · league={_cfgCnLeague}");
                var sw = Stopwatch.StartNew();
                var res = await CnTrade.QueryAsync(_cfgCnLeague, name, _cnSess, _cfgDivineRate);
                sw.Stop();

                if (!res.Ok)
                {
                    PriceEmpty.Text = res.Error;
                    PriceEmpty.Visibility = Visibility.Visible;
                    PriceHint.Text = res.Unauthorized
                        ? "在浏览器重新登录 poe.game.qq.com，复制新的 POESESSID 到「设置」页。"
                        : "";
                    Log.Warn($"查询失败 · {name} · {res.Error}");
                    return;
                }

                if (res.Listings.Count == 0)
                {
                    PriceEmpty.Text = res.Total > 0
                        ? $"暂时取不到挂单明细（服务端命中 {res.Total} 条）。"
                        : "该魔物在国服市集当前没有挂单。";
                    PriceEmpty.Visibility = Visibility.Visible;
                    PriceHint.Text = $"联赛「{_cfgCnLeague}」· 查询于 {DateTime.Now:HH:mm:ss}";
                    return;
                }

                // 统计
                PriceMedian.Text = double.IsNaN(res.Median) ? "—" : FormatChaosCell(res.Median);
                PriceAverage.Text = double.IsNaN(res.Average) ? "—" : FormatChaosCell(res.Average);
                // 国服接口的 total 在超过 10000 时会被截断成 10000，显示时加上「+」避免误导
                PriceSample.Text = res.Total >= 10000
                    ? $"{res.Counted} / 10000+"
                    : $"{res.Counted} / {res.Total}";

                var rows = res.Listings.Select(l => new CnPriceRowVm
                {
                    Price = CnTrade.FormatPrice(l.Amount, l.Currency),
                    ChaosText = l.Counted ? "≈ " + FormatChaosCell(l.Chaos) : "未折算",
                    Seller = l.Seller,
                    Time = RelTime(l.Indexed),
                }).ToList();
                PriceList.ItemsSource = rows;
                PriceEmpty.Visibility = Visibility.Collapsed;

                int other = res.Listings.Count - res.Counted;
                PriceHint.Text = $"官方市集第一页 {res.Listings.Count} 条 · 1D = {_cfgDivineRate:0.#}C"
                                 + (other > 0 ? $" · {other} 条非混沌/神圣未计入统计" : "")
                                 + $" · {DateTime.Now:HH:mm:ss}";
                Log.Info($"价格查询完成 · {name} · {res.Listings.Count} 条 · 中位 {res.Median:0.#}c · 均值 {res.Average:0.#}c · {sw.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                Log.Error("价格查询异常", ex);
                PriceEmpty.Text = "查询失败：" + ex.Message;
                PriceEmpty.Visibility = Visibility.Visible;
            }
            finally
            {
                _priceBusy = false;
                PriceRefreshBtn.IsEnabled = true;
            }
        }

        void PriceClose_Click(object sender, RoutedEventArgs e) => PriceOverlay.Visibility = Visibility.Collapsed;

        /// <summary>窗口级 Esc：价格弹窗开着时优先关闭它（不依赖焦点位置）。</summary>
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Key == Key.Escape && PriceOverlay != null && PriceOverlay.Visibility == Visibility.Visible)
            {
                PriceOverlay.Visibility = Visibility.Collapsed;
                e.Handled = true;
            }
        }

        /// <summary>点遮罩空白处（非卡片内容）关闭。</summary>
        void PriceOverlay_Backdrop(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource == PriceOverlay)
                PriceOverlay.Visibility = Visibility.Collapsed;
        }

        private async void PriceRefresh_Click(object sender, RoutedEventArgs e) => await RunPriceQueryAsync();

        void PriceOverlay_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                PriceOverlay.Visibility = Visibility.Collapsed;
                e.Handled = true;
            }
        }

        /// <summary>混沌石数值显示：千分位 + 最多一位小数。</summary>
        static string FormatChaosCell(double v)
            => (v < 10 ? v.ToString("0.#") : v.ToString("#,0.#")) + "c";

        /// <summary>挂单时间相对描述（Indexed 为 UTC）。</summary>
        static string RelTime(DateTime utc)
        {
            if (utc == default) return "";
            var d = DateTime.UtcNow - utc;
            if (d < TimeSpan.Zero) d = TimeSpan.Zero;
            if (d.TotalMinutes < 1) return "刚刚";
            if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} 分前";
            if (d.TotalHours < 24) return $"{(int)d.TotalHours} 小时前";
            return $"{(int)d.TotalDays} 天前";
        }
    }

    /// <summary>国服价格弹窗的单行挂单。</summary>
    public sealed class CnPriceRowVm
    {
        public string Price { get; init; } = "";
        public string ChaosText { get; init; } = "";
        public string Seller { get; init; } = "";
        public string Time { get; init; } = "";
    }
}
