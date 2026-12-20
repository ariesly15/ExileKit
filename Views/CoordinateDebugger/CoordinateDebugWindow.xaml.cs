using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ExileKit.Views.CoordinateDebugger
{
    /// <summary>
    /// 自动搬砖坐标调试窗口（自包含组件）。
    ///
    /// 【接入位置】设置页「坐标调试」卡片 → 打开；由 MainWindow.Settings.cs 的 BtnCoordDebug_Click 调用。
    /// 【坐标系】相对游戏客户区左上角，x/y 同用「客户区高度 / 1080」单轴缩放（保证正方形格）。
    /// 【取点】点「取点」→ 窗口最小化 → 鼠标移到游戏目标按 Ctrl+Insert → Esc 取消。
    /// 【配置】exe 同目录 coordinate_debug.ini；默认基准 coordinate_debug_default.ini。
    /// 本组件不引用主工程任何类型/样式/配置，Win32、1080 换算、INI 读写全部内联，
    /// 因此配色独立于 App 主题（独立工具窗口，不是主界面卡片）。
    /// </summary>
    public partial class CoordinateDebugWindow : Window
    {
        // ============ 对外静态状态：供宿主暂停自己的 Ctrl+Insert 热键，避免与取点冲突 ============
        /// <summary>是否正处于取点模式（宿主可据此暂停自己的全局热键）。</summary>
        public static bool IsPicking => _instance != null && _instance._pickingRow != null;
        static CoordinateDebugWindow _instance;

        /// <summary>用户配置文件路径（可写）：默认 exe 目录下的 coordinate_debug.ini，可在构造前静态设置。</summary>
        public static string IniPath;

        /// <summary>
        /// 工程内置基准配置（只读）：默认 exe 目录下 Assets/coordinate_debug_builtin.ini。
        /// 窗口启动时先加载它作为基准，再用用户配置 IniPath 覆盖；
        /// 「还原默认坐标」从它恢复（若用户存过自定义默认则优先用自定义）。
        /// </summary>
        public static string BuiltinIniPath;

        /// <summary>
        /// 用户自定义默认基准文件路径；为空时使用 IniPath 同目录的 coordinate_debug_default.ini。
        /// 「设置当前坐标为默认」写入此文件，「还原默认坐标」优先从这里读取。
        /// </summary>
        public static string DefaultIniPath;

        /// <summary>是否处于「调整位置」模式（供行模板绑定，控制 hover/可点击反馈）。</summary>
        public static readonly DependencyProperty AdjustModeProperty =
            DependencyProperty.Register(nameof(AdjustMode), typeof(bool), typeof(CoordinateDebugWindow),
                new PropertyMetadata(false));
        public bool AdjustMode
        {
            get => (bool)GetValue(AdjustModeProperty);
            set => SetValue(AdjustModeProperty, value);
        }

        /// <summary>
        /// 绘制开关变化回调（供宿主把开关联动到自己的网格覆盖层）。
        /// 参数 group = currency/extra/bag/stash，on = 是否勾选。
        /// 宿主可在打开窗口前设置该委托；组件本身不依赖主工程任何类型。
        /// </summary>
        public static Action<string, bool> DrawToggleChanged;

        /// <summary>
        /// 可选的初始值查询回调（宿主提供）：打开窗口时用宿主当前覆盖层分区状态初始化 4 个开关，
        /// 使"开关状态 = 覆盖层展示状态"始终一致。返回 null 表示沿用 ini/默认。
        /// </summary>
        public static Func<string, bool?> QueryToggleState;

        /// <summary>供宿主绘制「黄色框 + 文字」的点位盒子（只含当前开关打开且已取点的行）。</summary>
        public sealed class DebugBox
        {
            public string Label;
            public string Group;
            public int X1080;
            public int Y1080;
            /// <summary>调整模式下被单选的点位：宿主据此在黄框上加浅黄色背景。</summary>
            public bool Selected;

            /// <summary>
            /// 框的锚点语义（决定黄框相对该点位怎么画）：
            /// center = 点位是格子中心（通货类散点）；
            /// topleft = 点位是区域左上角（背包/扩充/仓库的左上点）；
            /// bottomright = 点位是区域右下角（对应的右下点）。
            /// </summary>
            public string Anchor;
        }

        /// <summary>宿主提供：取当前应显示的黄色框列表；组件本身只提供数据，不自建覆盖层窗口。</summary>
        public static Func<List<DebugBox>> GetActiveBoxes;

        /// <summary>区域网格的角点与规格（供宿主画扩充通货/背包/仓库的网格覆盖层）。</summary>
        public sealed class DebugZone
        {
            public string Group;                       // extra / bag / stash
            public int AX, AY, BX, BY;                 // 左上/右下（1080 基准）
            public int Cols, Rows;                     // 格子数
            public bool AnchorRight;                   // 背包按 1920 基准从客户区右边反推 x
            public bool ShowGrid;                      // false = 只画整块区域背景+外框（仓库）
            public string ColorHex;                    // #RRGGBB
        }

        /// <summary>宿主提供：取三组区域网格规格；角点取当前点位（含用户调整后的值）。</summary>
        public static Func<List<DebugZone>> GetZones;

        /// <summary>
        /// 组件自带实现：三组区域网格的角点与规格；未取点的角点返回 null（由宿主跳过）。
        /// 规格与原 ThreadTool 默认一致：仓库 12×12 不画格线、背包 12×5 右锚定、扩充通货 7×2。
        /// </summary>
        public static List<DebugZone> CurrentZones()
        {
            var list = new List<DebugZone>();
            var w = _instance;
            if (w == null) return list;
            CoordinateRow Find(int id) => w._rows.FirstOrDefault(r => r.PointId == id && r.HasValue);

            var stashTL = Find(1009); var stashBR = Find(1010);
            if (stashTL != null && stashBR != null)
                list.Add(new DebugZone { Group = "stash", AX = stashTL.X1080, AY = stashTL.Y1080,
                    BX = stashBR.X1080, BY = stashBR.Y1080, Cols = 12, Rows = 12,
                    ShowGrid = false, ColorHex = "#2E7D32" });

            var bagTL = Find(1001); var bagBR = Find(1002);
            if (bagTL != null && bagBR != null)
                list.Add(new DebugZone { Group = "bag", AX = bagTL.X1080, AY = bagTL.Y1080,
                    BX = bagBR.X1080, BY = bagBR.Y1080, Cols = 12, Rows = 5,
                    AnchorRight = true, ShowGrid = true, ColorHex = "#EF6C00" });

            var extraTL = Find(1007); var extraBR = Find(1008);
            if (extraTL != null && extraBR != null)
                list.Add(new DebugZone { Group = "extra", AX = extraTL.X1080, AY = extraTL.Y1080,
                    BX = extraBR.X1080, BY = extraBR.Y1080, Cols = 7, Rows = 2,
                    ShowGrid = true, ColorHex = "#1565C0" });
            return list;
        }

        /// <summary>开关/点位变化通知：宿主据此重绘黄色框覆盖层。</summary>
        public static Action DebugStateChanged;

        static void NotifyDebugStateChanged()
        {
            try { DebugStateChanged?.Invoke(); } catch { }
        }

        /// <summary>组件自带实现，宿主可直接把 GetActiveBoxes 指向它。</summary>
        public static List<DebugBox> CurrentActiveBoxes()
        {
            var list = new List<DebugBox>();
            var w = _instance;
            if (w == null) return list;
            foreach (var row in w._rows)
            {
                if (!row.HasValue) continue;
                bool selected = ReferenceEquals(row, w._selectedRow);
                if (!selected)
                {
                    // 背包/扩充/仓库这三组打开时只显示对应网格，不再画黄色单格框；
                    // 黄框只给「基础通货」这类散点用（网格组没有散点可看）。
                    if (row.Group != "currency") continue;
                    if (w.DrawCurrency.IsChecked != true) continue;
                }
                list.Add(new DebugBox
                {
                    Label = row.Label,
                    Group = row.Group,
                    X1080 = row.X1080,
                    Y1080 = row.Y1080,
                    Selected = selected,
                    Anchor = AnchorOf(row.PointId),
                });
            }
            return list;
        }

        /// <summary>
        /// 点位语义：1001/1007/1009 是「区域左上角」，1002/1008/1010 是「区域右下角」，
        /// 其余（通货散点）是格子中心。宿主据此把黄框画到正确的格子上。
        /// </summary>
        static string AnchorOf(int id)
        {
            if (id == 1001 || id == 1007 || id == 1009) return "topleft";
            if (id == 1002 || id == 1008 || id == 1010) return "bottomright";
            return "center";
        }

        // ============ 数据模型 ============
        public sealed class CoordinateRow : INotifyPropertyChanged
        {
            public int PointId { get; set; }
            public string Group { get; set; }
            public string Label { get; set; }
            int _x, _y;
            bool _has, _sel;
            public int X1080 { get => _x; set { _x = value; On(); } }
            public int Y1080 { get => _y; set { _y = value; On(); } }
            public bool HasValue { get => _has; set { _has = value; On(); } }
            public bool IsSelected { get => _sel; set { _sel = value; On(nameof(IsSelected)); } }
            /// <summary>该分组是否参与「调整位置」（由 [Adjust] Groups 配置决定）。</summary>
            public bool CanAdjust { get; set; }
            public string Display => HasValue ? $"({X1080}, {Y1080})" : "(未取点)";
            public event PropertyChangedEventHandler PropertyChanged;
            void On([CallerMemberName] string n = null)
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Display)));
            }
        }

        readonly List<CoordinateRow> _rows = new List<CoordinateRow>();
        CoordinateRow _pickingRow;
        CoordinateRow _selectedRow;          // 调整模式下单选的行
        bool _adjustMode;                    // 是否处于「调整位置」模式
        // 参与「调整位置」的分组：默认只开放基础通货，可在 ini 的 [Adjust] Groups 打开其它组
        readonly HashSet<string> _adjustGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "currency" };
        bool _prevInsert, _prevEsc;
        readonly DispatcherTimer _pickTimer;

        public CoordinateDebugWindow()
        {
            InitializeComponent();
            _instance = this;
            if (string.IsNullOrEmpty(IniPath))
                IniPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "coordinate_debug.ini");

            BuildDefaultRows();
            // 双配置：先工程内置基准（只读），再用用户配置覆盖（用户改动单独存一份）
            if (string.IsNullOrEmpty(BuiltinIniPath))
                BuiltinIniPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "Assets", "coordinate_debug_builtin.ini");
            LoadBuiltin();
            LoadIni();
            CurrencyRows.ItemsSource = _rows.Where(r => r.Group == "currency").ToList();
            BagRows.ItemsSource = _rows.Where(r => r.Group == "bag").ToList();
            ExtraRows.ItemsSource = _rows.Where(r => r.Group == "extra").ToList();
            StashRows.ItemsSource = _rows.Where(r => r.Group == "stash").ToList();
            // 按配置标记哪些行允许「调整位置」
            foreach (var r in _rows) r.CanAdjust = _adjustGroups.Contains(r.Group);

            _pickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            _pickTimer.Tick += PickTimer_Tick;
        }

        // ============ 点位行结构：只定义分组/ID/标签，坐标一律来自内置基准 ============
        /// <summary>只建行结构，坐标留空；由 LoadBuiltin() 从内置基准填入，用户配置随后覆盖。</summary>
        void Add(string group, int id, string label)
            => _rows.Add(new CoordinateRow { Group = group, PointId = id, Label = label });

        void BuildDefaultRows()
        {
            // 基础通货（坐标见 Assets/coordinate_debug_builtin.ini，代码不再内嵌）
            Add("currency", 0, "鉴定");
            Add("currency", 1, "蜕变");
            Add("currency", 2, "改造");
            Add("currency", 3, "剥离");
            Add("currency", 4, "机会");
            Add("currency", 5, "崇高");
            Add("currency", 6, "富豪");
            Add("currency", 7, "点金");
            Add("currency", 8, "混沌");
            Add("currency", 9, "增幅");
            Add("currency", 10, "重铸");
            Add("currency", 11, "远古");
            Add("currency", 12, "瓦尔");
            Add("currency", 19, "命运卡");
            Add("currency", 1000, "中心");
            // 背包格子基准
            Add("bag", 1001, "背包左上");
            Add("bag", 1002, "背包右下");
            // 扩充通货 2×7
            Add("extra", 1007, "下方两行左上");
            Add("extra", 1008, "下方两行右下");
            // 仓库坐标
            Add("stash", 1009, "仓库区域左上");
            Add("stash", 1010, "仓库区域右下");
            Add("stash", 1011, "仓库页标签左上");
            Add("stash", 1012, "仓库页标签右下");
        }

        // ============ INI 读写（自包含，key 与 PoeTools 一致：point_N=x,y） ============
        /// <summary>从工程内置基准加载点位（只读，不写回）；用户配置随后覆盖。</summary>
        void LoadBuiltin()
        {
            try
            {
                if (!File.Exists(BuiltinIniPath)) return;
                string section = "";
                foreach (var raw in File.ReadAllLines(BuiltinIniPath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                    if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2); continue; }
                    if (!section.Equals("Points", StringComparison.OrdinalIgnoreCase)) continue;
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    if (!k.StartsWith("point_", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!int.TryParse(k.Substring(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) continue;
                    var p = line.Substring(eq + 1).Trim().Split(',');
                    if (p.Length < 2) continue;
                    if (!int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
                        !int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)) continue;
                    var row = _rows.FirstOrDefault(r => r.PointId == id);
                    if (row == null) continue;
                    if (x < 0 || y < 0) row.HasValue = false;
                    else { row.X1080 = x; row.Y1080 = y; row.HasValue = true; }
                }
            }
            catch { /* 内置基准损坏：保持未取点，不静默回退到任何旧坐标 */ }
        }

        void LoadIni()
        {
            try
            {
                if (!File.Exists(IniPath)) return;
                string section = "";
                var values = new Dictionary<int, string>();
                foreach (var raw in File.ReadAllLines(IniPath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                    if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2); continue; }
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    // Draw 段不再读取：开关每次打开都强制默认全关（见 Window_Loaded）
                    if (section == "Points" && k.StartsWith("point_", StringComparison.OrdinalIgnoreCase))
                    {
                        if (int.TryParse(k.Substring(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id))
                            values[id] = v;
                    }
                    else if (section == "Adjust" && k.Equals("Groups", StringComparison.OrdinalIgnoreCase))
                    {
                        // 参与「调整位置」的分组，逗号分隔；默认 currency
                        var gs = v.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        if (gs.Length > 0)
                        {
                            _adjustGroups.Clear();
                            foreach (var g in gs) _adjustGroups.Add(g.Trim());
                        }
                    }
                }
                foreach (var row in _rows)
                {
                    if (!values.TryGetValue(row.PointId, out string v)) continue;
                    var p = v.Split(',');
                    if (p.Length < 2) { row.HasValue = false; continue; }
                    if (int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) &&
                        int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
                    {
                        if (x < 0 || y < 0) { row.HasValue = false; }
                        else { row.X1080 = x; row.Y1080 = y; row.HasValue = true; }
                    }
                }
            }
            catch { /* 用户配置损坏：保留内置基准已填入的坐标 */ }
        }

        static bool ParseB(string s, bool def) => bool.TryParse(s, out bool v) ? v : def;

        void SaveIni()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("; 自动搬砖坐标调试（1080 高度基准，相对游戏客户区左上角）");
                sb.AppendLine("; 由 CoordinateDebugWindow 生成；point_N=x,y，-1 表示未取点");
                sb.AppendLine();
                sb.AppendLine("[Draw]");
                sb.AppendLine($"Currency={DrawCurrency.IsChecked == true}");
                sb.AppendLine($"Extra={DrawExtra.IsChecked == true}");
                sb.AppendLine($"Bag={DrawBag.IsChecked == true}");
                sb.AppendLine($"Stash={DrawStash.IsChecked == true}");
                sb.AppendLine();
                sb.AppendLine("[Adjust]");
                sb.AppendLine("; 允许「调整位置」的分组：currency/extra/bag/stash（逗号分隔）");
                sb.AppendLine($"Groups={string.Join(",", _adjustGroups.OrderBy(g => g, StringComparer.OrdinalIgnoreCase))}");
                sb.AppendLine();
                sb.AppendLine("[Points]");
                foreach (var row in _rows.OrderBy(r => r.PointId))
                    sb.AppendLine($"point_{row.PointId}={(row.HasValue ? row.X1080 + "," + row.Y1080 : "-1,-1")}");
                File.WriteAllText(IniPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch { /* 写失败不影响运行 */ }
        }

        // ============ 生命周期 ============
        void Window_Loaded(object sender, RoutedEventArgs e)
        {
            // 用户需求：每次打开调试弹窗，4 个绘制开关默认全部关闭，不继承上次状态或宿主覆盖层状态。
            DrawCurrency.IsChecked = false;
            DrawExtra.IsChecked = false;
            DrawBag.IsChecked = false;
            DrawStash.IsChecked = false;
            // 打开即通知宿主关闭所有分区：弹窗存在时覆盖层只由这里的开关控制。
            BroadcastToggles();
            NotifyDebugStateChanged();
        }

        void BroadcastToggles()
        {
            if (DrawToggleChanged == null) return;
            DrawToggleChanged("currency", false);
            DrawToggleChanged("extra", false);
            DrawToggleChanged("bag", false);
            DrawToggleChanged("stash", false);
        }

        void Window_Closing(object sender, CancelEventArgs e)
        {
            _pickTimer.Stop();
            // 若仍在调整模式，关闭即视为「完成」：把当前微调结果写回。
            if (_adjustMode)
            {
                ExitAdjustMode(save: true);
            }
            if (_instance == this) _instance = null;
            // 关闭弹窗时全部关掉：同步宿主覆盖层分区并移除覆盖层窗口。
            if (DrawToggleChanged != null)
            {
                DrawToggleChanged("currency", false);
                DrawToggleChanged("extra", false);
                DrawToggleChanged("bag", false);
                DrawToggleChanged("stash", false);
            }
            NotifyDebugStateChanged(); // _instance 已清空 → 宿主收到空列表并移除黄框
        }

        // ============ 取点 / 清除 / 还原 ============
        void Pick_Click(object sender, RoutedEventArgs e)
        {
            var row = (sender as Button)?.Tag as CoordinateRow;
            if (row == null) return;
            var hwnd = DebugNative.FindGameWindow();
            if (hwnd == IntPtr.Zero)
            {
                HintText.Text = "未找到游戏窗口，无法取点。请先打开流放之路。";
                return;
            }
            _pickingRow = row;
            _prevInsert = _prevEsc = false;
            HintText.Text = $"取「{row.Label}」：把鼠标移到游戏目标，按 Ctrl+Insert 记录，Esc 取消…";
            WindowState = WindowState.Minimized;
            _pickTimer.Start();
        }

        void PickTimer_Tick(object sender, EventArgs e)
        {
            if (_pickingRow == null) { _pickTimer.Stop(); return; }
            bool ctrl = DebugNative.IsKeyDown(0x11);      // VK_CONTROL
            bool ins = DebugNative.IsKeyDown(0x2D);       // VK_INSERT
            bool esc = DebugNative.IsKeyDown(0x1B);       // VK_ESCAPE
            bool insEdge = ctrl && ins && !_prevInsert;
            bool escEdge = esc && !_prevEsc;
            _prevInsert = ctrl && ins;
            _prevEsc = esc;

            if (escEdge)
            {
                CancelPick("已取消取点。");
                return;
            }
            if (!insEdge) return;

            var hwnd = DebugNative.FindGameWindow();
            if (hwnd != IntPtr.Zero)
            {
                var cur = DebugNative.CursorPosition();
                var rect = DebugNative.GetClientScreenRect(hwnd);
                int x = (int)Math.Round((cur.X - rect.Left) * 1080.0 / Math.Max(1, rect.Height));
                int y = (int)Math.Round((cur.Y - rect.Top) * 1080.0 / Math.Max(1, rect.Height));
                _pickingRow.X1080 = x;
                _pickingRow.Y1080 = y;
                _pickingRow.HasValue = true;
                HintText.Text = $"已记录「{_pickingRow.Label}」→ ({x}, {y})  [1080 基准]";
                SaveIni();
                NotifyDebugStateChanged();
            }
            else HintText.Text = "未找到游戏窗口，取点失败。";
            CancelPick(null, keepHint: true);
        }

        void CancelPick(string hint, bool keepHint = false)
        {
            _pickingRow = null;
            _pickTimer.Stop();
            if (!keepHint) HintText.Text = hint;
            WindowState = WindowState.Normal;
            Activate();
        }

        void Clear_Click(object sender, RoutedEventArgs e)
        {
            var row = (sender as Button)?.Tag as CoordinateRow;
            if (row == null) return;
            row.HasValue = false;
            HintText.Text = $"已清除「{row.Label}」坐标。";
            SaveIni();
            NotifyDebugStateChanged();
        }

        void RestoreDefaults_Click(object sender, RoutedEventArgs e)
        {
            // 内置基准是唯一坐标来源：缺失或读不到任何点时不改动现有坐标，避免误清空
            if (string.IsNullOrEmpty(BuiltinIniPath) || !File.Exists(BuiltinIniPath))
            {
                HintText.Text = $"内置基准文件不存在：{BuiltinIniPath}，未改动坐标。";
                return;
            }
            var defaults = DefaultMap();
            if (defaults.Count == 0)
            {
                HintText.Text = $"内置基准未包含任何坐标：{BuiltinIniPath}，未改动坐标。";
                return;
            }
            // 重新载入默认（只改行内容，保留对象引用以维持绑定）
            foreach (var row in _rows)
            {
                if (defaults.TryGetValue(row.PointId, out var xy))
                { row.X1080 = xy.Item1; row.Y1080 = xy.Item2; row.HasValue = true; }
                else row.HasValue = false;   // 默认基准里标记为未取点
            }
            HintText.Text = "已恢复为内置基准坐标。";
            SaveIni();
            NotifyDebugStateChanged();
        }

        /// <summary>默认坐标基准文件路径（默认与主配置同目录的 coordinate_debug_default.ini）。</summary>
        string ResolveDefaultIniPath()
        {
            if (!string.IsNullOrEmpty(DefaultIniPath)) return DefaultIniPath;
            string dir = Path.GetDirectoryName(IniPath);
            if (string.IsNullOrEmpty(dir)) dir = AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(dir, "coordinate_debug_default.ini");
        }

        /// <summary>
        /// 默认坐标集合：以工程内置基准（Assets/coordinate_debug_builtin.ini）为唯一来源，
        /// 再用「设置当前坐标为默认」保存的用户自定义文件覆盖。代码不再内嵌任何坐标。
        /// 文件里 point_N=-1,-1 表示该项默认“未取点”，会从结果中移除。
        /// </summary>
        Dictionary<int, Tuple<int, int>> DefaultMap()
        {
            var m = new Dictionary<int, Tuple<int, int>>();
            // 内置基准是唯一坐标来源；缺失时返回空字典，由 RestoreDefaults 提示且不改动
            ReadDefaultFile(BuiltinIniPath, m);
            // 用户自定义默认文件优先
            ReadDefaultFile(ResolveDefaultIniPath(), m);
            return m;
        }

        /// <summary>把某个 ini 的 [Points] 段读进默认字典；-1,-1 表示未取点（移除该项）。</summary>
        static void ReadDefaultFile(string path, Dictionary<int, Tuple<int, int>> m)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                string section = "";
                foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                    if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2); continue; }
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    if (section != "Points" || !k.StartsWith("point_", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!int.TryParse(k.Substring(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) continue;
                    var p = v.Split(',');
                    if (p.Length < 2) continue;
                    if (!int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
                        !int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)) continue;
                    if (x < 0 || y < 0) m.Remove(id);          // -1,-1 = 默认未取点
                    else m[id] = Tuple.Create(x, y);
                }
            }
            catch { /* 默认文件损坏则退回已读到的值 */ }
        }

        // ============ 把当前坐标保存为默认基准 ============
        void SetCurrentAsDefault_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("; 默认坐标基准（由「设置当前坐标为默认」生成）");
                sb.AppendLine("; point_N=x,y 为 1080 高度基准；-1,-1 表示未取点");
                sb.AppendLine();
                sb.AppendLine("[Points]");
                foreach (var row in _rows.OrderBy(r => r.PointId))
                    sb.AppendLine($"point_{row.PointId}={(row.HasValue ? row.X1080 + "," + row.Y1080 : "-1,-1")}");
                string path = ResolveDefaultIniPath();
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                HintText.Text = $"已把当前 {_rows.Count(r => r.HasValue)} 个坐标保存为默认基准：{Path.GetFileName(path)}";
            }
            catch (Exception ex)
            {
                HintText.Text = "保存默认坐标失败：" + ex.Message;
            }
        }

        // ============ 调整位置：基础通货行单选 + 方向键微调 + 完成写回 ============
        void BtnAdjust_Click(object sender, RoutedEventArgs e)
        {
            if (!_adjustMode)
            {
                _adjustMode = true;
                AdjustMode = true;      // 行模板绑定：hover 反馈 + 手型
                BtnAdjust.Content = "完成";
                BtnAdjust.Style = (Style)FindResource("CDPrimaryBtn"); // 编辑中：主色按钮更醒目
                SelectRow(null);
                HintText.Text = "调整模式：点选下方「基础通货坐标」中的一项（单选），再用 ↑↓←→ 微调；完成后点「完成」写回。";
            }
            else
            {
                ExitAdjustMode(save: true);
                HintText.Text = "调整完成，坐标已写回。";
            }
        }

        void Row_Click(object sender, RoutedEventArgs e)
        {
            if (!_adjustMode) return;
            var row = (sender as FrameworkElement)?.Tag as CoordinateRow;
            if (row == null) return;
            if (!row.CanAdjust)
            {
                // 该分组暂未开放位置调整（可在 ini [Adjust] Groups 打开）
                HintText.Text = $"「{row.Label}」所在分组暂未开放位置调整。";
                return;
            }
            SelectRow(row);
            HintText.Text = row.HasValue
                ? $"已选「{row.Label}」：用 ↑↓←→ 微调（Shift 步进 10）；再点其它行可切换。"
                : $"「{row.Label}」尚未取点，方向键调整无效。";
        }

        void SelectRow(CoordinateRow row)
        {
            foreach (var r in _rows) r.IsSelected = false;
            _selectedRow = row;
            if (row != null) row.IsSelected = true;
            NotifyDebugStateChanged(); // 黄框浅黄背景跟随单选
        }

        void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_adjustMode || _selectedRow == null || !_selectedRow.HasValue) return;
            int dx = 0, dy = 0;
            switch (e.Key)
            {
                case Key.Left: dx = -1; break;
                case Key.Right: dx = 1; break;
                case Key.Up: dy = -1; break;
                case Key.Down: dy = 1; break;
                default: return;
            }
            int step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
            _selectedRow.X1080 = Math.Max(0, _selectedRow.X1080 + dx * step);
            _selectedRow.Y1080 = Math.Max(0, _selectedRow.Y1080 + dy * step);
            HintText.Text = $"「{_selectedRow.Label}」→ ({_selectedRow.X1080}, {_selectedRow.Y1080})  [1080 基准]";
            NotifyDebugStateChanged(); // 覆盖层黄框实时跟随
            e.Handled = true;
        }

        void ExitAdjustMode(bool save)
        {
            if (!_adjustMode) return;
            if (save) SaveIni();
            _adjustMode = false;
            AdjustMode = false;
            BtnAdjust.Content = "调整位置";
            BtnAdjust.Style = (Style)FindResource("CDSmallBtn");
            SelectRow(null);
        }

        // ============ 绘制开关：唯一作用是通知宿主控制网格覆盖层对应区域展示 ============
        // 组件自身不再绘制任何点/覆盖层窗口：开关勾选 → 通过回调交给主界面显示/隐藏对应网格。
        // 这样既无“每 250ms 重建窗口”造成的闪烁，也符合“开关控制覆盖层而非两个点”的语义。
        void DrawToggle_Changed(object sender, RoutedEventArgs e)
        {
            SaveIni();
            var cb = sender as CheckBox;
            if (cb == null) return;
            string group = cb.Name == "DrawCurrency" ? "currency"
                         : cb.Name == "DrawExtra" ? "extra"
                         : cb.Name == "DrawBag" ? "bag"
                         : cb.Name == "DrawStash" ? "stash" : null;
            if (group != null && DrawToggleChanged != null)
                DrawToggleChanged(group, cb.IsChecked == true);
            NotifyDebugStateChanged();
        }

        // ============ 自包含 Win32 ============
        static class DebugNative
        {
            public struct Point { public int X, Y; public override string ToString() => $"({X},{Y})"; }
            public struct Rect
            {
                public int Left, Top, Right, Bottom;
                public int Width => Right - Left;
                public int Height => Bottom - Top;
            }

            delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
            [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
            [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
            [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
            [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out Rect r);
            [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref Point p);
            [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
            [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
            [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, uint pid);
            [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
            static extern int GetWindowTextW(IntPtr hwnd, StringBuilder sb, int max);

            public static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
            public static Point CursorPosition() { GetCursorPos(out Point p); return p; }

            public static Rect GetClientScreenRect(IntPtr hwnd)
            {
                GetClientRect(hwnd, out Rect r);
                var p = new Point { X = 0, Y = 0 };
                ClientToScreen(hwnd, ref p);
                return new Rect { Left = p.X, Top = p.Y, Right = p.X + r.Right, Bottom = p.Y + r.Bottom };
            }

            static bool IsPoe(uint pid)
            {
                if (pid == 0) return false;
                try
                {
                    var name = Process.GetProcessById((int)pid).ProcessName;
                    return name.Equals("PathOfExile_x64", StringComparison.OrdinalIgnoreCase) ||
                           name.Equals("PathOfExile", StringComparison.OrdinalIgnoreCase);
                }
                catch { return false; }
            }

            public static IntPtr FindGameWindow()
            {
                IntPtr found = IntPtr.Zero;
                EnumWindows((hwnd, _) =>
                {
                    if (!IsWindowVisible(hwnd)) return true;
                    GetWindowThreadProcessId(hwnd, out uint pid);
                    if (!IsPoe(pid)) return true;
                    found = hwnd;
                    return false;
                }, IntPtr.Zero);
                return found;
            }
        }
    }
}
