using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ExileKit;   // Log（与 Core 同项目，日志实现在此命名空间）

namespace ExileKit.Core
{
    public sealed class BeastRow
    {
        public int Row;
        public string Name = "";
        public string MonsterId = "";
        public bool Shown;
        public long MvKey = -1;
        /// <summary>小图标文件名（如 CrabParasite）。部分行 MonsterVarietiesKey 为空，
        /// 靠它与野兽资料的 family 对应来还原名称。</summary>
        public string IconBase = "";
        // —— poe2lens 附加信息 ——
        public string BeastType = "normal";   // red / yellow / normal
        public string Use = "";               // 用途描述（多行，| 分隔）
        public string NameEn = "";
        public double PriceChaos = double.NaN;
        public string PriceDisplay = "";
        // —— poe.ninja 附加信息（价格来自在线行情，不再用内置快照）——
        public int PriceListings;          // 当前挂单数
        public string PriceLeague = "";    // 价格所属联赛（如 Allflame / Standard）
        public bool HasPrice => !double.IsNaN(PriceChaos);

        public string TypeLabel => BeastType == "red" ? "红" : BeastType == "yellow" ? "黄" : "普通";
    }

    /// <summary>poe2lens 野兽数据（分类/用途/价格），按内部 Metadata Id 匹配。</summary>
    public static class BeastsCatalog
    {
        static string Norm(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            return id.Trim().ToLowerInvariant().TrimEnd('_', '-');
        }

        public static Dictionary<string, JsonElement> Load(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var items = root.TryGetProperty("items", out var it) ? it : root;
            var map = new Dictionary<string, JsonElement>();
            foreach (var e in items.EnumerateArray())
            {
                string pid = e.TryGetProperty("primary_id", out var p) ? p.GetString() : null;
                if (!string.IsNullOrEmpty(pid)) map[pid] = e.Clone();
            }
            return map;
        }

        /// <summary>把 poe2lens 信息挂到 BeastRow 上。
        /// 策略：全局贪心一对一分配，得分 = 精确 id(1000) > 精确中文名(900) > id 前缀重叠长度。</summary>
        public static void Attach(IEnumerable<BeastRow> rows, Dictionary<string, JsonElement> catalog)
        {
            var entries = new List<(string normPid, string pid0, JsonElement el, string normCn, string family)>();
            foreach (var kv in catalog)
            {
                var el = kv.Value;
                string cn = el.TryGetProperty("name_cn", out var n) ? n.GetString() : null;
                string family = el.TryGetProperty("family", out var f) ? f.GetString() : null;
                entries.Add((Norm(kv.Key), kv.Key, el, cn ?? "", family ?? ""));
            }

            var rowList = rows.Where(r => !string.IsNullOrEmpty(r.MonsterId)).ToList();
            var nameIndex = new Dictionary<string, string>(); // norm 中文名 -> normPid
            foreach (var e in entries)
                if (e.normCn.Length > 0 && !nameIndex.ContainsKey(e.normCn))
                    nameIndex[e.normCn] = e.normPid;

            var cands = new List<(int score, BeastRow row, string pid0)>();
            foreach (var r in rowList)
            {
                string mid = Norm(r.MonsterId);
                string nameHit = nameIndex.TryGetValue(Norm(r.Name), out var pid2) ? pid2 : null;
                foreach (var e in entries)
                {
                    string pid = e.normPid;
                    if (pid.Length == 0) continue;
                    int score;
                    if (pid == mid) score = 1000;
                    else if (nameHit != null && nameHit == pid) score = 900;
                    else if (mid.StartsWith(pid, StringComparison.Ordinal)) score = mid.Length - pid.Length + 100;
                    else if (pid.StartsWith(mid, StringComparison.Ordinal) && mid.Length >= 8) score = pid.Length - mid.Length + 50;
                    else continue;
                    cands.Add((score, r, e.pid0));
                }
            }

            var assignedRows = new HashSet<BeastRow>();
            var assignedPids = new HashSet<string>();
            foreach (var (score, row, pid0) in cands.OrderByDescending(c => c.score))
            {
                if (assignedRows.Contains(row) || assignedPids.Contains(pid0)) continue;
                assignedRows.Add(row);
                assignedPids.Add(pid0);
                Apply(row, catalog[pid0]);
            }

            // 空 MonsterVarietiesKey 的行（如「深海野蛮巨蟹」所在行）没有 Metadata Id，
            // 用小图标文件名（family，如 CrabParasite）与资料里的 family 一对一对应，还原名称与分类。
            foreach (var r in rows)
            {
                if (assignedRows.Contains(r) || r.MonsterId.Length > 0 || r.IconBase.Length == 0) continue;
                int hitIdx = -1;
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (e.family.Length == 0) continue;
                    if (!string.Equals(e.family, r.IconBase, StringComparison.OrdinalIgnoreCase)) continue;
                    if (assignedPids.Contains(e.pid0)) continue;
                    hitIdx = i;
                    break;
                }
                if (hitIdx < 0) continue;
                var hit = entries[hitIdx];
                assignedPids.Add(hit.pid0);
                assignedRows.Add(r);
                r.MonsterId = hit.pid0;
                if (!string.IsNullOrEmpty(hit.normCn)) r.Name = hit.normCn;
                Apply(r, hit.el);
            }
        }

        static void Apply(BeastRow r, JsonElement hit)
        {
            if (hit.TryGetProperty("beast_type", out var bt))
            {
                var t = bt.GetString();
                if (t == "red" || t == "yellow") r.BeastType = t;
            }
            if (hit.TryGetProperty("use", out var use))
            {
                var s = use.GetString();
                if (!string.IsNullOrEmpty(s))
                    r.Use = s.Replace(" | ", "\n").Replace("|", "\n");
            }
            if (hit.TryGetProperty("name_en", out var ne))
                r.NameEn = ne.GetString() ?? "";
            // 价格不再取内置快照：统一由 NinjaPrices 从 poe.ninja 在线获取（启动读缓存 / 手动刷新）
        }

        /// <summary>从 poe.ninja 在线拉取野兽行情（国际服）。联赛为空则自动取当前赛季。</summary>
        public static Task<NinjaPrices.Result> FetchOnline(string exeDir, string league, bool force = true)
            => NinjaPrices.FetchBeastsAsync(exeDir, league, force);
    }

    /// <summary>一次加载的游戏目录会话。</summary>
    public sealed class GameSession
    {
        public const string BestiaryPath0 = "data/simplified chinese/bestiarycapturablemonsters.datc64";
        static readonly string[] BestiaryPaths =
        {
            BestiaryPath0,
            "data/traditional chinese/bestiarycapturablemonsters.datc64",
            "data/bestiarycapturablemonsters.datc64",
        };
        static readonly string[] MonsterVarietiesPaths =
        {
            "data/simplified chinese/monstervarieties.datc64",
            "data/traditional chinese/monstervarieties.datc64",
            "data/monstervarieties.datc64",
        };

        const int ColMvKey = 0;   // MonsterVarietiesKey (foreignrow)
        const int ColToggle = 3;  // Unknown0 —— 小地图红图标开关
        const int ColIconSmall = 4; // IconSmall（空外键行用它还原名称）
        const int ColId = 0;      // MonsterVarieties Id 列
        const int ColName = 32;   // MonsterVarieties Name 列

        public string GameDir;
        public Oodle Oodle;
        public BundleIndex Index;
        public string BestiaryPath;
        public byte[] BestiaryBytes;
        DatTable _bestiary;
        public List<BeastRow> Rows = [];

        // 轻量态：只持有启动快照里的展示数据，不解析 300 万条索引。
        // 直到真正需要读写客户端文件（应用 / 还原 / 技能路径核对）时才 EnsureFull()。
        public bool IsLight { get; private set; }
        bool _snapPathsAvailable;
        int _snapRowSize, _snapToggleOffset;
        readonly object _fullLock = new();

        public GameSession(string gameDir)
        {
            GameDir = gameDir;
            string indexPath = Path.Combine(gameDir, "Bundles2", "_.index.bin");
            if (!File.Exists(indexPath))
                throw new FileNotFoundException($"未找到 {indexPath}，请确认这是流放之路客户端目录");
            LoadOodleAndIndex(gameDir, indexPath);

            var schema = LoadSchema();
            var defB = PickTableDef(schema, "BestiaryCapturableMonsters");
            var defMv = PickTableDef(schema, "MonsterVarieties");

            BestiaryPath = Locate(BestiaryPaths, "BestiaryCapturableMonsters");
            string mvPath = LocateQuiet(MonsterVarietiesPaths);

            BestiaryBytes = Index.Extract(BestiaryPath, Oodle);
            _bestiary = new DatTable("BestiaryCapturableMonsters", BestiaryBytes, defB);

            DatTable mv = null;
            try
            {
                var mvBytes = Index.Extract(mvPath, Oodle);
                mv = new DatTable("MonsterVarieties", mvBytes, defMv);
            }
            catch { mv = null; }

            Rows = BuildRows(mv);
        }

        GameSession() { }

        /// <summary>从启动快照构造轻量会话：不读取任何客户端文件。</summary>
        public static GameSession FromSnapshot(string gameDir, StartupSnapshot s)
        {
            var g = new GameSession
            {
                GameDir = gameDir,
                IsLight = true,
                _snapPathsAvailable = s.PathsAvailable,
                _snapRowSize = s.BestiaryRowSize,
                _snapToggleOffset = s.BestiaryToggleOffset,
                BestiaryPath = s.BestiaryPath,
                BestiaryBytes = DecodeSnapshotBytes(s.BestiaryBytesBase64),
            };
            g.Rows = new List<BeastRow>(s.Rows.Count);
            foreach (var r in s.Rows)
                g.Rows.Add(new BeastRow
                {
                    Row = r.Row,
                    Name = r.Name ?? "",
                    MonsterId = r.MonsterId ?? "",
                    Shown = r.Shown,
                    MvKey = r.MvKey,
                    IconBase = r.IconBase ?? "",
                    BeastType = string.IsNullOrEmpty(r.BeastType) ? "normal" : r.BeastType,
                    Use = r.Use ?? "",
                    NameEn = r.NameEn ?? "",
                });
            return g;
        }

        /// <summary>快照里的 base64 字节。快照写盘中途崩溃会留下非法 base64，
        /// 直接 Convert.FromBase64String 会让整个启动流程抛异常；退化成 null（= 没有魔物表，
        /// 与快照里本就为空的情形一致）让调用方走既有的「缺魔物表」分支。</summary>
        static byte[] DecodeSnapshotBytes(string b64)
        {
            if (string.IsNullOrEmpty(b64)) return null;
            try { return Convert.FromBase64String(b64); }
            catch (FormatException) { return null; }
        }

        void LoadOodleAndIndex(string gameDir, string indexPath)
        {
            // 先记下磁盘戳再读内容：写回前用它确认「内存里的索引仍是磁盘上那一份」。
            // 顺序不能反——先读内容后记戳，万一读取期间被替换就会记到新戳、比对失效。
            var fi = new FileInfo(indexPath);
            _idxLen = fi.Length;
            _idxTicks = fi.LastWriteTimeUtc.Ticks;

            string dll = Oodle.FindDll();
            Oodle.Load(dll);
            Oodle = new Oodle();
            Index = new BundleIndex(File.ReadAllBytes(indexPath), gameDir, Oodle);
        }

        // 载入索引时的磁盘戳（长度 + mtime）。写回前重读一次做比对：
        // 工具开着的时候游戏完成更新，内存里的索引就属于旧版本，照它写回会覆盖掉
        // 游戏刚下发的新索引，索引与 bundle 内容随之错位。这是唯一能真正弄坏客户端的路径。
        long _idxLen;
        long _idxTicks;

        /// <summary>磁盘上的 _.index.bin 是否仍是载入时那一份（只读元数据，微秒级）。</summary>
        public bool IndexStampMatches()
        {
            try
            {
                var fi = new FileInfo(Path.Combine(GameDir, "Bundles2", "_.index.bin"));
                return fi.Exists && fi.Length == _idxLen && fi.LastWriteTimeUtc.Ticks == _idxTicks;
            }
            catch { return false; }
        }

        /// <summary>按需升级为完整会话（加载 Oodle + 解析索引）。线程安全，重复调用无副作用。</summary>
        public void EnsureFull()
        {
            if (!IsLight) return;
            lock (_fullLock)
            {
                if (!IsLight) return;
                string indexPath = Path.Combine(GameDir, "Bundles2", "_.index.bin");
                if (!File.Exists(indexPath))
                    throw new FileNotFoundException($"未找到 {indexPath}，请确认客户端目录有效");
                LoadOodleAndIndex(GameDir, indexPath);
                _snapPathsAvailable = Index.HasPaths;
                IsLight = false;
            }
        }

        static JsonElement LoadSchema()
        {
            var asmDir = AppDomain.CurrentDomain.BaseDirectory;
            var p = Path.Combine(asmDir, "Assets", "schema.json");
            return JsonDocument.Parse(File.ReadAllText(p)).RootElement;
        }

        static ColumnDef[] DefColumns(JsonElement table)
        {
            var cols = new List<ColumnDef>();
            int i = 0;
            foreach (var c in table.GetProperty("columns").EnumerateArray())
            {
                string name = c.TryGetProperty("name", out var n) ? n.GetString() : null;
                cols.Add(new ColumnDef
                {
                    Name = string.IsNullOrEmpty(name) ? "Unknown" + i : name,
                    Type = c.TryGetProperty("type", out var t) ? t.GetString() : null,
                    Array = c.TryGetProperty("array", out var a) && a.ValueKind == JsonValueKind.True,
                });
                i++;
            }
            return [.. cols];
        }

        static ColumnDef[] PickTableDef(JsonElement schema, string name)
        {
            ColumnDef[] fallback = null;
            foreach (var t in schema.GetProperty("tables").EnumerateArray())
            {
                if (t.GetProperty("name").GetString() != name) continue;
                var vf = t.TryGetProperty("validFor", out var v) ? v.GetInt32() : 0;
                if (vf == 3) return DefColumns(t);
                if (fallback == null || vf == 1) fallback = DefColumns(t);
            }
            if (fallback == null) throw new KeyNotFoundException(name);
            return fallback;
        }

        string Locate(string[] candidates, string label)
        {
            foreach (var p in candidates)
                if (Index.FindFile(p) != null) return p;
            throw new FileNotFoundException($"在 _.index.bin 中找不到 {label}");
        }

        string LocateQuiet(string[] candidates)
        {
            foreach (var p in candidates)
                if (Index.FindFile(p) != null) return p;
            return null;
        }

        List<BeastRow> BuildRows(DatTable mv)
        {
            // MV 行号 -> (Name, Id)
            var mapping = new Dictionary<long, (string name, string id)>();
            if (mv != null)
            {
                for (int ri = 0; ri < mv.RowCount; ri++)
                {
                    try
                    {
                        string name = mv.ReadString(ri, ColName);
                        string id = mv.ReadString(ri, ColId);
                        mapping[ri] = (name, id);
                    }
                    catch { }
                }
            }
            var rows = new List<BeastRow>();
            for (int ri = 0; ri < _bestiary.RowCount; ri++)
            {
                long v = _bestiary.ReadForeignKey(ri, ColMvKey);
                bool shown = _bestiary.ReadBool(ri, ColToggle);
                string name = null, mid = null;
                if (v >= 0 && mapping.TryGetValue(v, out var info)) { name = info.name; mid = info.id; }
                if (string.IsNullOrEmpty(name)) name = mid;
                if (string.IsNullOrEmpty(name)) name = "(未知#" + ri + ")";
                string iconBase = "";
                try { iconBase = FileBaseName(_bestiary.ReadString(ri, ColIconSmall)); }
                catch { }
                rows.Add(new BeastRow
                {
                    Row = ri,
                    Name = name,
                    MonsterId = mid ?? "",
                    Shown = shown,
                    MvKey = v,
                    IconBase = iconBase,
                });
            }
            return rows;
        }

        static string FileBaseName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            int i = path.LastIndexOf('/');
            return i >= 0 ? path[(i + 1)..] : path;
        }

        /// <summary>「原本就是红兽」的行号集合——本工具唯一允许改写的行。
        /// 判定只认随程序发布的野兽资料（Assets/beasts.json 的 beast_type == "red"），
        /// 不看客户端当前字节：本工具自己写过的补丁会改掉那一列，拿它当基准会把
        /// 「上次隐藏的结果」当成原版状态，越写越偏；资料是静态的，与补丁无关。
        /// 黄兽 / 普通行一旦被改，客户端里它们的红黄身份与魔物园工艺就变了，
        /// 而这一列在客户端里是同一个位，工具没有「只隐藏不影响工艺」的办法，所以一律不碰。
        /// 结果只取决于每行的 BeastType，而那一列只在 AttachCatalog 里被改写，所以缓存；
        /// 待应用重算 / 写回预览 / 启动自检都会全表扫一遍重建，不缓存就是每次勾选都重扫。
        /// 返回的是缓存实例，调用方只读，不要改它。</summary>
        public IReadOnlySet<int> OriginalRedRows() => _redRows ??= BuildRedRows();

        HashSet<int> _redRows;

        HashSet<int> BuildRedRows()
        {
            var set = new HashSet<int>();
            if (Rows == null) return set;
            foreach (var r in Rows)
                if (string.Equals(r.BeastType, "red", StringComparison.OrdinalIgnoreCase))
                    set.Add(r.Row);
            return set;
        }

        /// <summary>把野兽资料挂到行上并让红兽集合缓存失效。
        /// 必须走这里而不是直接调 BeastsCatalog.Attach：Attach 会改写每行的 BeastType，
        /// 绕过失效步骤会让 OriginalRedRows 停在挂之前的值——启动快照缺分类时
        /// 恰好是「挂之前一个红兽都没有」，缓存住就永远写不回任何行。</summary>
        public void AttachCatalog(Dictionary<string, JsonElement> catalog)
        {
            BeastsCatalog.Attach(Rows, catalog);
            _redRows = null;
        }

        /// <summary>写回规则的唯一实现：只有 OriginalRedRows 里的行允许改，
        /// 且只有目标值与当前字节的逻辑值不同才落笔，其余字节原样保留
        /// （避免把原版字节——可能是 0xFE 之类的非 0/1 值——顺手规范化）。
        /// dryRun = true 时只统计、不生成新字节（返回 null）。</summary>
        byte[] ApplyBeastToggles(IEnumerable<KeyValuePair<int, bool>> shownMap,
                                 out int written, out int skippedNonRed, bool dryRun)
        {
            written = 0; skippedNonRed = 0;
            byte[] src = BestiaryBytes;
            if (src == null) return null;
            byte[] buf = dryRun ? null : (byte[])src.Clone();
            int rs = _bestiary != null ? _bestiary.RowSize : _snapRowSize;
            int off3 = _bestiary != null ? _bestiary.ColOffsets[ColToggle] : _snapToggleOffset;
            var red = OriginalRedRows();
            foreach (var kv in shownMap)
            {
                if (!red.Contains(kv.Key)) { skippedNonRed++; continue; }
                int i = 4 + kv.Key * rs + off3;
                if (i < 0 || i >= src.Length) continue;
                if ((src[i] != 0) == kv.Value) continue;   // 逻辑值没变就不碰这个字节
                written++;
                if (buf != null) buf[i] = kv.Value ? (byte)1 : (byte)0;
            }
            return buf;
        }

        /// <summary>根据开关映射生成新的 bestiary datc64 字节。
        /// 轻量态下用快照里保存的行大小/开关列偏移，无需重建 DatTable。
        /// 只改原本就是红兽的行，其余行的字节保持原样。</summary>
        public byte[] NewBestiaryBytes(IEnumerable<KeyValuePair<int, bool>> shownMap)
            => ApplyBeastToggles(shownMap, out _, out _, false);

        /// <summary>同上，并回传实际改动的行数与因「不是红兽」而跳过的行数。</summary>
        public byte[] NewBestiaryBytes(IEnumerable<KeyValuePair<int, bool>> shownMap,
                                       out int written, out int skippedNonRed)
            => ApplyBeastToggles(shownMap, out written, out skippedNonRed, false);

        /// <summary>按同一口径数一数会改动多少行（不生成新字节），供待应用判定使用。</summary>
        public int CountBeastWrites(IEnumerable<KeyValuePair<int, bool>> shownMap)
        {
            ApplyBeastToggles(shownMap, out int written, out _, true);
            return written;
        }

        /// <summary>当前客户端字节里各行的显示位（true = 显示）。
        /// 写回计划与预览统计都以它为「客户端现状」，不用 UI 侧的磁盘快照——
        /// 快照路径下那份快照会被按清单修正，与实际要写的基准字节不一致。</summary>
        public Dictionary<int, bool> CurrentBeastToggles()
        {
            var map = new Dictionary<int, bool>(Rows.Count);
            byte[] src = BestiaryBytes;
            int rs = _bestiary != null ? _bestiary.RowSize : _snapRowSize;
            int off3 = _bestiary != null ? _bestiary.ColOffsets[ColToggle] : _snapToggleOffset;
            foreach (var r in Rows)
            {
                int i = 4 + r.Row * rs + off3;
                map[r.Row] = src != null && i >= 0 && i < src.Length && src[i] != 0;
            }
            return map;
        }

        /// <summary>启动自检：按当前客户端字节统计写回口径。
        /// red = 可写红兽行数；redHidden = 其中当前处于隐藏；nonRedShown = 不是红兽却处于显示
        /// （多半是旧版本「全部恢复显示」写坏的行，本版本不再触碰）。</summary>
        public (int red, int redHidden, int nonRedShown) BeastBaseline()
        {
            var red = OriginalRedRows();
            int redHidden = 0, nonRedShown = 0;
            foreach (var kv in CurrentBeastToggles())
            {
                if (red.Contains(kv.Key)) { if (!kv.Value) redHidden++; }
                else if (kv.Value) nonRedShown++;
            }
            return (red.Count, redHidden, nonRedShown);
        }

        Dictionary<int, bool> ShownMap() =>
            Rows.ToDictionary(r => r.Row, r => r.Shown);

        /// <summary>写回 bundle（含 Oodle 重压缩，未变 chunk 复用）。返回备份目录。
        /// 内部走 WriteBack2 通用管线（备份原版 _.index.bin + 受影响 bundle）。</summary>
        public string WriteBack() => WriteBack2(new List<FileWrite>
        {
            new() { Path = BestiaryPath, NewBytes = NewBestiaryBytes(ShownMap()), FeatureId = null },
        });

        /// <summary>原版备份根目录：游戏目录下 __POE_Tools_Backup。</summary>
        public string BackupRoot => Path.Combine(GameDir, "__POE_Tools_Backup");

        BundleIndex _pristineIndex;   // 备份目录里的原版索引（懒加载，只解析一次）
        bool _pristineTried;
        bool _pristineStale;          // 备份属于旧版客户端，里面的「原版」不能当纯净内容用

        /// <summary>从 __POE_Tools_Backup 里的原版 index + bundle 解出某个文件的纯净内容。
        /// 用途：patchstore.json 为空（旧版本 / 其它工具打的补丁）时，仍能单独关闭某个画面增强功能。
        /// 备份里存的是整个原版 bundle 与索引，所以可以按需解出任意内部文件；
        /// 任何异常都返回 null，由调用方降级为提示，绝不影响正常写回。</summary>
        public byte[] ExtractPristine(string path)
        {
            EnsureFull();   // 备份索引解压需要 Oodle
            if (!_pristineTried)
            {
                _pristineTried = true;
                // 闸门：备份若属于旧版客户端，里面的「原版」就是上一版的文件内容。
                // 把它当纯净内容写回新版客户端 = 跨版本污染（shader / env / aff 的结构可能已变），
                // 因此直接拒绝，让调用方退化为「缺少纯净存档，请重建备份」的提示。
                try
                {
                    _pristineStale = BackupManifest
                        .Load(BackupRoot)
                        .MatchesClient(StartupSnapshotStore.ReadClientStamp(GameDir), out _) == false;
                }
                // 清单读不出/已损坏时按「不可信」处理：BackupManifest.Load 现在会对损坏清单抛异常，
                // 若仍按未过期放行，就会拿一份来历不明的备份当纯净内容写回客户端。
                catch { _pristineStale = true; }

                if (_pristineStale)
                {
                    Log.Warn("原版备份已不适用于当前客户端，拒绝用旧版内容做纯净还原：" + BackupRoot);
                    return null;
                }
                try
                {
                    string idx = Path.Combine(BackupRoot, "Bundles2", "_.index.bin");
                    if (File.Exists(idx))
                        _pristineIndex = new BundleIndex(File.ReadAllBytes(idx), BackupRoot, Oodle, light: true);
                }
                catch { _pristineIndex = null; }
            }
            if (_pristineIndex == null) return null;
            try { return _pristineIndex.Extract(path, Oodle, useCache: true); }
            catch { return null; }
        }

        /// <summary>校验备份目录路径：必须在游戏目录内且目录名恰为 __POE_Tools_Backup。
        /// 强制备份与整体还原都走这里，绝不操作游戏目录之外的任何目录。</summary>
        string ValidBackupPath(string bdir)
        {
            if (string.IsNullOrWhiteSpace(GameDir) || !Path.IsPathRooted(GameDir))
                throw new InvalidOperationException("游戏目录无效，拒绝备份操作");

            string full = Path.GetFullPath(bdir);
            string root = Path.GetFullPath(GameDir).TrimEnd(Path.DirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar)),
                               "__POE_Tools_Backup", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("备份目录路径异常，拒绝操作：" + full);
            return full;
        }

        /// <summary>强制备份第一阶段：把旧备份改名为 .old_&lt;时间戳&gt; 保留，而不是直接删除。
        /// 这样即使后续备份/写回失败，旧还原点仍然在。写回全部成功后才由 DiscardOldBackup 删除。
        /// 返回旧备份改名后的路径（没有旧备份则为 null）。</summary>
        string StageOldBackup(string bdir)
        {
            string full = ValidBackupPath(bdir);
            if (!Directory.Exists(full)) return null;
            string old = full + ".old_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            Directory.Move(full, old);
            return old;
        }

        /// <summary>写回成功后丢弃暂存的旧备份；失败路径不调用它，旧还原点得以保留。</summary>
        void DiscardOldBackup(string oldBackup)
        {
            if (oldBackup == null) return;
            try { if (Directory.Exists(oldBackup)) Directory.Delete(oldBackup, true); }
            catch (IOException) { /* 旧备份残留不影响新备份可用，下次可手动清理 */ }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>当前客户端 _.index.bin 的指纹（SHA256）。游戏更新后必然变化，
        /// 用于给备份与纯净存档建立版本基线。</summary>
        public string IndexFingerprint()
        {
            string idxPath = Path.Combine(GameDir, "Bundles2", "_.index.bin");
            using var sha = SHA256.Create();
            using var fs = new FileStream(idxPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>写回前检查：游戏进程运行中拒绝写回，避免半写入且文件被占用导致损坏。</summary>
        public static bool IsGameRunning()
        {
            foreach (var name in new[] { "PathOfExile_x64", "PathOfExile" })
                try { if (Process.GetProcessesByName(name).Length > 0) return true; }
                catch (InvalidOperationException) { }
            return false;
        }

        /// <summary>通用写回：支持多文件、尺寸变化（重组 bundle + 原地改索引文件表/包表）。
        /// 事务性保证：① 写回前检测游戏进程，运行中拒绝；② 全部新内容先写 .tmp 临时文件，
        /// 全部成功后再逐个原子替换正式文件；③ 内存索引的改动在全部临时文件写完后才提交；
        /// ④ 任一步失败则回滚内存索引并保留旧备份（forceBackup 时旧备份只是改名暂存）。
        /// 写前把受影响文件的「原版」备份到游戏目录 __POE_Tools_Backup（已存在则不重复备份）。
        /// forceBackup=true 时以当前客户端重新建立一份完整原版备份。返回备份目录。</summary>
        public string WriteBack2(IReadOnlyList<FileWrite> writes, bool forceBackup = false, Action<int, int> bundleProgress = null)
        {
            if (writes.Count == 0) return null;
            EnsureFull();   // 写回需要完整索引

            // 规划/检测阶段留下的解压缓存可能还持有 bundle 的内存映射句柄；
            // 写回要 Move 覆盖这些文件，先释放句柄，避免占用导致替换失败。
            // 强制备份会重建备份目录（内容取自当前客户端，可能已打过补丁），
            // 已解析的备份索引随之过期，且新备份绝不能当「纯净内容」用来降档还原。
            // 普通写回只清缓存、保留 _pristineIndex：还原计划的工厂还要用它解原版内容。
            if (forceBackup)
            {
                ReleaseExtractHandles();
                _pristineIndex?.ClearExtractCache();
                _pristineIndex = null;
                _pristineTried = true;    // 本会话内不再从重建后的备份解「原版」
                _pristineStale = true;
            }
            else ReleaseExtractHandles();

            if (IsGameRunning())
                throw new InvalidOperationException("检测到流放之路客户端正在运行，请先完全退出游戏再写回，避免文件占用导致客户端损坏。");

            // 客户端在本次载入之后被改动过（最典型：工具开着的时候游戏完成了更新）：
            // 内存里的 Index 属于旧版本，写回会把它连同补丁一起盖到新版客户端上，
            // 造成索引文件表与 bundle 实际内容错位。必须在写任何文件之前拒绝。
            if (!IndexStampMatches())
            {
                Log.Warn("写回被拒绝：index 元数据与载入时不一致（客户端在本次载入后被改动）");
                throw new InvalidOperationException(
                    "客户端在本次载入之后已被改动（游戏可能刚完成更新）。\n" +
                    "为免用旧索引覆盖新版客户端，已取消写回，未改动任何文件。\n" +
                    "请点「重新检测客户端状态」后再应用。");
            }

            string bdir = BackupRoot;
            string idxPath = Path.Combine(GameDir, "Bundles2", "_.index.bin");
            // 回滚只记录「这次真正被改过的」索引项：PatchFileEntryAt/PatchBundleSize 同时改 raw 与
            // 对象字段，用原值重放即可完整还原。原来是 raw 全量 Clone(95MB) + 2×int[300万](24MB)
            // + bundleSizes 全量快照，写回一开始就白占 ~120MB。
            var rollbackFiles = new List<(int idx, int off, int size)>();
            var rollbackBundles = new List<(int bid, int size)>();
            string oldBackup = null;
            bool committed = false;
            var staged = new List<string>();   // 已写好的 .tmp_patch 路径，catch 回滚需要
            var stagedBag = new ConcurrentBag<string>();   // 重压缩阶段的产物，声明在 try 外以便异常时清理
            // 正式文件 → 备份相对路径。提交阶段失败时按它把已替换的正式文件从备份回写。
            var backupRel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var replaced = new ConcurrentBag<string>();   // 提交阶段已成功 Move 覆盖的正式文件

            // 第 0 步（forceBackup）：旧备份改名暂存，不删除——失败时还能拿回来
            if (forceBackup) oldBackup = StageOldBackup(bdir);

            try
            {
                // 1. 定位并按 bundle 分组（先全部校验，缺一个就整体失败，不写任何文件）。
                //    关键：这里只保存 FileWrite 引用，绝不调用 ResolveNewBytes()！
                //    降级还原 14 万个 DDS 时工厂会解出约 96GB 原内容，若在此一次性全部解析
                //    会直接把内存撑爆（实测 14GB+）。真正的内容在第 3 步按 bundle 现用现生成。
                var byBundle = new SortedDictionary<int, List<(IndexFileRecord rec, FileWrite w)>>();
                foreach (var w in writes)
                {
                    var rec = Index.FindFile(w.Path) ?? throw new FileNotFoundException("index 中找不到: " + w.Path);
                    if (!byBundle.TryGetValue(rec.BundleId, out var list))
                        byBundle[rec.BundleId] = list = new();
                    list.Add((rec, w));
                }

                // 2. 备份原版文件（任一项长度不符即中止写回，不做「尽力而为」）
                Directory.CreateDirectory(bdir);
                var manifest = BackupManifest.Load(bdir);
                // 只在「备份目录确实是空的」时才建立版本基线。已有条目却缺 IndexHash 的
                // （老版本遗留 / 手工删除清单）绝不能补记当前版本——那等于把旧版原版
                // 标成新版，反而放行危险还原；这种情况留给 MatchesClient 的时间推断。
                if (string.IsNullOrEmpty(manifest.IndexHash) && manifest.Entries.Count == 0)
                {
                    // 仅凭清单为空不能断定是「首次备份」：清单被手工删除，或上次复制循环中途
                    // 被强杀时，目录里可能已有旧版原版文件。给它们盖上当前 exe 戳等于放行
                    // 把旧版原版还原回新版客户端，必须在打戳前确认目录确实没有未登记的文件。
                    var stray = Directory.Exists(bdir)
                        ? Directory.EnumerateFileSystemEntries(bdir).FirstOrDefault(p =>
                            !string.Equals(Path.GetFileName(p), BackupManifest.FileName, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(Path.GetFileName(p), "exilekit_manifest.json", StringComparison.OrdinalIgnoreCase))
                        : null;
                    if (stray != null)
                        throw new InvalidOperationException(
                            "备份目录里有未登记的文件，但原版备份清单缺失/为空：" + stray + "\n" +
                            "为避免给来历不明的旧备份盖上当前客户端版本、还原时损坏客户端，已中止写回。\n" +
                            "请清理该目录后重新点「重建还原点」/「应用」。");
                    manifest.IndexHash = IndexFingerprint();   // 首次备份记录客户端版本基线
                    // exe 版本基线：还原前用它判断「这份原版是否还适用于当前客户端」。
                    // index 会因补丁重写而失效，exe 只在游戏更新时变化。
                    manifest.StampClient(StartupSnapshotStore.ReadClientStamp(GameDir));
                }
                var targets = new List<string> { idxPath };
                foreach (var bid in byBundle.Keys)
                {
                    var fp = Index.Bundles[bid].FilePath;
                    if (fp == null) throw new FileNotFoundException("bundle 文件未找到: " + Index.Bundles[bid].Path);
                    targets.Add(fp);
                }
                foreach (var src in targets)
                {
                    string rel = Path.GetRelativePath(GameDir, src);
                    if (Path.IsPathRooted(rel) || rel.StartsWith(".."))
                        rel = "Bundles2/" + Path.GetFileName(src);
                    rel = rel.Replace('\\', '/');
                    backupRel[src] = rel;
                    string dest = Path.Combine(bdir, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(dest))
                    {
                        // 已有备份不重采——它才是最初的原版，当前源文件可能已经打过补丁。
                        // 但要确认它不是上次崩溃留下的半截：与清单登记的长度不符就中止，
                        // 绝不能拿当前源文件去覆盖一份可能仍然完好的原版备份。
                        var known = manifest.Entries.FirstOrDefault(e =>
                            string.Equals(e.Rel, rel, StringComparison.OrdinalIgnoreCase));
                        if (known != null && new FileInfo(dest).Length != known.Size)
                            throw new IOException(
                                $"原版备份已损坏（实际 {new FileInfo(dest).Length} 字节 ≠ 清单登记 {known.Size} 字节）：{dest}" +
                                "\n为免覆盖掉仅存的原版，已中止写回。" +
                                "\n请确认客户端未打补丁后，在预览里选择「重建还原点」重新采集原版。");
                        if (known == null)
                            throw new IOException(
                                "备份目录里存在清单未登记的文件：" + dest +
                                "\n无法判断它是否是原版，已中止写回；请重建还原点。");
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    // 先写 .tmp 再 Move：直接 Copy 到 dest 时断电/磁盘满会留下半截备份，
                    // 而上面的 File.Exists 跳过逻辑会让它永远不会被重建。
                    string tmp = dest + ".tmp";
                    long srcLen = new FileInfo(src).Length;
                    File.Copy(src, tmp);
                    long gotLen = new FileInfo(tmp).Length;
                    if (gotLen != srcLen)
                    {
                        try { File.Delete(tmp); } catch { }
                        throw new IOException($"备份长度不符（源 {srcLen} / 备份 {gotLen}）：{src}");
                    }
                    File.Move(tmp, dest, overwrite: true);
                    manifest.Add(rel, srcLen);
                }
                manifest.Save(bdir);

                // 3. 在内存索引副本上做全部改动，逐个 bundle 立即写临时文件（尚未替换正式文件）。
                //    关键：不把各 bundle 的成品字节同时留在 pending 里——Tiny_* 包解压后达 200~570MB，
                //    全部累积会让内存冲到数 GB。改为算完一个就落盘 .tmp，释放后再处理下一个。
                // 一次性把受影响 bundle 的文件记录分桶。原来对 300 万条全部分桶（每条一个元组 +
                // 每包一个 List），泥人贴图涉及 26681 个包时光桶就占几百 MB；现在只收 byBundle 里
                // 真正要改的包，其余记录直接跳过——不涉及全量比较，也不再为无关包分配内存。
                var affected = new HashSet<int>(byBundle.Keys);
                var filesByBundle = new Dictionary<int, List<(IndexFileRecord rec, int idx)>>(affected.Count);
                for (int i = 0; i < Index.FileList.Count; i++)
                {
                    var rec = Index.FileList[i];
                    if (!affected.Contains(rec.BundleId)) continue;
                    if (!filesByBundle.TryGetValue(rec.BundleId, out var bucket))
                        filesByBundle[rec.BundleId] = bucket = new();
                    bucket.Add((rec, i));
                }

                int bundlesDone = 0, bundlesTotal = byBundle.Count;
                // 写回是「读包→解压→重组→重压缩→落盘」，纯 I/O + CPU 密集，串行处理 2.6 万个包
                // 就是几分钟。改为并行处理不同 bundle：每个线程只持有自己那一包的 C+U+S，
                // 峰值 = 并发数 × 单包峰值，受并发数上限约束，不会随包数累积。
                // 还原场景的 Factory 依赖备份索引的 2 槽缓存（非线程安全），此时退化为串行。
                bool hasFactory = writes.Any(w => w.NewBytesFactory != null);
                int maxPar = hasFactory ? 1 : Math.Min(8, Environment.ProcessorCount);
                // 并发度再按内存预算收口：每个线程同时持有「压缩字节 + 解压字节 + 重组后字节」，
                // Tiny_* 包单包峰值可到 570MB+448MB，8 路并行就是数 GB。先用索引里的
                // uncompressed size 与磁盘上的压缩长度估出最坏单包峰值，反推并发上限，
                // 免得在 8GB 内存的机器上直接换页甚至被系统杀掉。
                if (maxPar > 1)
                {
                    long worstPeak = 1;
                    foreach (var bid in byBundle.Keys)
                    {
                        var b = Index.Bundles[bid];
                        long comp = 0;
                        try { if (b.FilePath != null) comp = new FileInfo(b.FilePath).Length; }
                        catch { /* 读不到长度就按 0 估，下面的上限仍由 uncompressed size 兜住 */ }
                        long peak = comp + 2L * Math.Max(0L, b.UncompressedSize);
                        if (peak > worstPeak) worstPeak = peak;
                    }
                    long budget = (long)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes * 0.5);
                    int memPar = (int)Math.Max(1L, budget / worstPeak);
                    if (memPar < maxPar)
                    {
                        Log.Info($"并发度按内存预算收口 · {maxPar} → {memPar}（最坏单包峰值约 {worstPeak / 1048576}MB）");
                        maxPar = memPar;
                    }
                }
                var patchEntries = new ConcurrentBag<(int idx, int off, int size)>();
                var bundleSizes = new ConcurrentBag<(int bid, int size)>();
                var swBundles = Stopwatch.StartNew();

                Parallel.ForEach(byBundle,
                    new ParallelOptions { MaxDegreeOfParallelism = maxPar },
                    kv =>
                    {
                        int bid = kv.Key;
                        var bundle = Index.Bundles[bid];
                        if (bundle.FilePath == null)
                            throw new FileNotFoundException("bundle 文件未找到: " + bundle.Path);

                        var bf = new BundleFile(File.ReadAllBytes(bundle.FilePath), Oodle);
                        var data = bf.ReadAll();

                        // 先读包再解析内容：流式变换（Transform）需要从 bundle 原文切片出现改现写。
                        // 粒子 3.8 万个文件只存委托，目标字节不预先生成，峰值内存不随文件数累积。
                        var contents = new Dictionary<IndexFileRecord, byte[]>();
                        foreach (var (rec, w) in kv.Value)
                        {
                            if (w.Transform != null)
                            {
                                var original = new byte[rec.Size];
                                Buffer.BlockCopy(data, rec.Offset, original, 0, rec.Size);
                                contents[rec] = w.Transform(original)
                                    ?? throw new IOException("流式变换失败: " + w.Path);
                            }
                            else
                                contents[rec] = w.ResolveNewBytes()
                                    ?? throw new IOException("目标内容生成失败: " + w.Path);
                        }
                        // bucket 由多线程共享，只读；在本线程内按 offset 排序生成副本
                        var files = filesByBundle.TryGetValue(bid, out var bucketForBid)
                            ? bucketForBid
                            : new List<(IndexFileRecord rec, int idx)>();
                        var ordered = files.OrderBy(x => x.rec.Offset).ToArray();

                        long total = 0;
                        foreach (var (rec, _idx) in ordered)
                            total += contents.TryGetValue(rec, out var nb) ? nb.Length : rec.Size;
                        if (total > int.MaxValue) throw new IOException("bundle 解压后过大，无法写回: " + bundle.Path);
                        var newData = new byte[(int)total];
                        int pos = 0;
                        foreach (var (rec, fileIdx) in ordered)
                        {
                            int len;
                            if (contents.TryGetValue(rec, out var nb))
                            {
                                Buffer.BlockCopy(nb, 0, newData, pos, nb.Length);
                                len = nb.Length;
                            }
                            else
                            {
                                Buffer.BlockCopy(data, rec.Offset, newData, pos, rec.Size);
                                len = rec.Size;
                            }
                            patchEntries.Add((fileIdx, pos, len));
                            pos += len;
                        }
                        bundleSizes.Add((bid, newData.Length));

                        string tmp = bundle.FilePath + ".tmp_patch";
                        bf.SaveToFile(newData, data, Oodle, tmp);
                        stagedBag.Add(tmp);
                        int d = Interlocked.Increment(ref bundlesDone);
                        // 8 路并行每秒完成数百包，每包都回调会用 Dispatcher 消息淹没 UI 线程，
                        // 表现为窗口「未响应」。每 200 包（或最后一包）上报一次即可。
                        if (d % 200 == 0 || d == bundlesTotal)
                            bundleProgress?.Invoke(d, bundlesTotal);
                    });

                // 索引改动串行统一应用：300 万条记录的 raw index 与对象字段不做并发写。
                // 先记下每条被改记录的原值（同一序号只记一次），失败时按原值重放即可完整回滚。
                var seenIdx = new HashSet<int>();
                foreach (var (idx, _, _) in patchEntries)
                {
                    if (!seenIdx.Add(idx)) continue;
                    var old = Index.FileList[idx];
                    rollbackFiles.Add((idx, old.Offset, old.Size));
                }
                foreach (var (idx, off, size) in patchEntries)
                    Index.PatchFileEntryAt(idx, off, size);
                var seenBid = new HashSet<int>();
                foreach (var (bid, _) in bundleSizes)
                {
                    if (!seenBid.Add(bid)) continue;
                    rollbackBundles.Add((bid, Index.Bundles[bid].UncompressedSize));
                }
                foreach (var (bid, size) in bundleSizes)
                    Index.PatchBundleSize(bid, size);
                staged.AddRange(stagedBag);
                swBundles.Stop();
                Log.Info($"bundle 重压缩完成 · {bundlesTotal} 包 · 并发={maxPar} · {swBundles.ElapsedMilliseconds}ms");

                var oldIdxBf = new BundleFile(File.ReadAllBytes(idxPath), Oodle);
                var idxPristine = oldIdxBf.ReadAll();
                string idxTmp = idxPath + ".tmp_patch";
                oldIdxBf.SaveToFile(Index.RawIndexData, idxPristine, Oodle, idxTmp);
                staged.Add(idxTmp);
                idxPristine = null; oldIdxBf = null;

                // 提交前复查两道闸门：备份与重压缩可能耗时数分钟，期间平台可能完成更新或用户启动游戏。
                // 此时尚未替换任何正式文件，拒绝的代价只是删掉 .tmp_patch，不触碰客户端。
                if (IsGameRunning())
                    throw new InvalidOperationException("提交前检测到流放之路客户端正在运行，已取消写回，未改动任何文件。");
                if (!IndexStampMatches())
                    throw new InvalidOperationException("提交前检测到客户端 _.index.bin 已被外部改动（游戏可能刚完成更新），已取消写回，未改动任何文件。");

                // 4. 全部临时文件写成功：原子替换正式文件（同目录 Move，无 Delete 窗口）。
                //    2.6 万个 Move 串行也要几十秒，各文件互不依赖，可并行。
                //    索引放最后替换：它描述全部 bundle 的新布局，索引先落地而 bundle 只换一半时，
                //    回滚要连索引一起还原；放最后则失败时索引仍是原版，只需回写已换的 bundle。
                var commitOpts = new ParallelOptions { MaxDegreeOfParallelism = maxPar };
                void Commit(string tmp)
                {
                    string dest = tmp.Substring(0, tmp.Length - ".tmp_patch".Length);
                    File.Move(tmp, dest, overwrite: true);
                    replaced.Add(dest);
                }
                Parallel.ForEach(staged.Where(t => !string.Equals(t, idxTmp, StringComparison.Ordinal)),
                    commitOpts, Commit);
                Commit(idxTmp);
                committed = true;

                // 索引已被我们自己改写：刷新「载入戳」，否则同一会话里的第二次应用
                // 会被上方的闸门误判成「客户端被外部改动」而拒绝。
                var fiAfter = new FileInfo(idxPath);
                if (fiAfter.Exists)
                {
                    _idxLen = fiAfter.Length;
                    _idxTicks = fiAfter.LastWriteTimeUtc.Ticks;
                }

                // 魔物表基准同步成本次写入的内容（详见 SyncBestiaryBaseline）
                SyncBestiaryBaseline(writes);

                // 5. 全部成功后才清理旧备份、失效会话缓存（强制备份后原版内容已变）
                DiscardOldBackup(oldBackup);
                return bdir;
            }
            catch
            {
                // committed 之后（SyncBestiaryBaseline / DiscardOldBackup）才失败时磁盘已是完整的
                // 新状态，内存索引也与磁盘一致，此时任何回滚都会把两者改成不一致，必须跳过。
                if (!committed)
                {
                    // 回滚内存索引：磁盘未提交，内存也必须回到写回前状态。
                    // PatchFileEntryAt / PatchBundleSize 同时还原 raw 字节与对象字段，
                    // 只需重放这次真正改过的项，不必恢复 95MB 的全量快照。
                    foreach (var (idx, off, size) in rollbackFiles)
                        Index.PatchFileEntryAt(idx, off, size);
                    foreach (var (bid, size) in rollbackBundles)
                        Index.PatchBundleSize(bid, size);

                    // 提交阶段可能已经替换了一部分正式文件，磁盘已不是「未提交」状态。
                    // 必须按备份逐个回写，否则客户端停在半新半旧的损坏态——这是本方法
                    // 唯一真正会损坏客户端的窗口。
                    var rollbackFailed = new List<string>();
                    foreach (var dest in replaced)
                    {
                        if (!backupRel.TryGetValue(dest, out var rel)) continue;
                        try
                        {
                            string from = Path.Combine(bdir, rel.Replace('/', Path.DirectorySeparatorChar));
                            if (File.Exists(from)) File.Copy(from, dest, overwrite: true);
                            else rollbackFailed.Add(dest + "（备份缺失）");
                        }
                        catch (Exception ex)
                        {
                            Log.Warn("提交回滚失败 · " + dest + " · " + ex.Message);
                            rollbackFailed.Add(dest + "（" + ex.Message + "）");
                        }
                    }
                    if (rollbackFailed.Count > 0)
                    {
                        // 回滚失败不能当警告继续：紧接着删 bdir 会毁掉最精确的还原点，
                        // 客户端可能停在半写回态，必须保留备份并明确告知用户手动还原。
                        Log.Error($"提交回滚失败 {rollbackFailed.Count} 项，保留备份目录 {bdir}");
                        throw new IOException(
                            "写回失败且部分文件回滚失败，客户端可能处于半写回状态！\n" +
                            $"已保留本次备份目录：{bdir}\n" +
                            "请先用 __POE_Tools_Backup 手动还原（或重新点「还原」），不要直接启动游戏。\n" +
                            "回滚失败项（前 5 条）：" + string.Join("；", rollbackFailed.Take(5)));
                    }
                }

                // 重压缩阶段任一 bundle 抛异常时 staged 还是空的，必须先合并 stagedBag
                // 再清理，否则已写好的 .tmp_patch 会成批残留在 Bundles2/ 里。
                staged.AddRange(stagedBag);
                foreach (var tmp in staged)
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
                // forceBackup 的旧备份复位。原条件是「bdir 不存在」，但备份目录在步骤 2
                // 就已 CreateDirectory，该条件几乎永不成立，旧还原点会永远停在被改名的
                // .old_ 目录里、而 __POE_Tools_Backup 留着半成品。
                // 仅当回滚完整成功时才删本次新建的 bdir 并复位旧备份；回滚不完整必须保留 bdir。
                if (!committed && oldBackup != null && Directory.Exists(oldBackup) && replaced.IsEmpty)
                {
                    try
                    {
                        if (Directory.Exists(bdir)) Directory.Delete(bdir, true);
                        Directory.Move(oldBackup, bdir);
                        Log.Warn("写回失败：已把旧原版备份复位回 __POE_Tools_Backup");
                    }
                    catch (Exception ex2)
                    {
                        Log.Warn("写回失败：旧备份复位未完成（半成品保留在 " + oldBackup + "）：" + ex2.Message);
                    }
                }
                throw;   // 保留旧备份（forceBackup 时 .old_ 目录未动），由上层提示用户
            }
            finally
            {
                // 成功/失败都清两套解压缓存：主索引与备份索引各有 2 槽，每槽可占 200~570MB
                ClearAllExtractCaches();
            }
        }

        /// <summary>写回成功后把内存里的魔物表基准同步成本次写入的内容。
        /// NewBestiaryBytes 只在基准之上改写「与基准不同」的行，基准若停在写回前，
        /// 同一会话里第二次应用会把上次已写回的行误判成「无需改动」而漏写。
        /// 只做等长原地覆盖：_bestiary 仍引用同一份数组，行大小 / 列偏移不受影响。</summary>
        void SyncBestiaryBaseline(IReadOnlyList<FileWrite> writes)
        {
            if (BestiaryBytes == null || string.IsNullOrEmpty(BestiaryPath)) return;
            foreach (var w in writes)
            {
                if (w?.NewBytes == null) continue;
                if (!string.Equals(w.Path, BestiaryPath, StringComparison.OrdinalIgnoreCase)) continue;
                if (w.NewBytes.Length != BestiaryBytes.Length)
                {
                    Log.Warn($"魔物表基准未同步：写回长度 {w.NewBytes.Length} 与载入长度 {BestiaryBytes.Length} 不一致");
                    return;
                }
                Buffer.BlockCopy(w.NewBytes, 0, BestiaryBytes, 0, BestiaryBytes.Length);
                return;
            }
        }

        // ---------- 路径扫描 ----------
        // 规划期缓存：同一份计划里同一模式只扫一次（BuildPlan 中 DDS 会被扫两遍，
        // 开关某个功能与还原扫描也会命中同一模式）。索引在一次计划内不变，缓存安全。
        Dictionary<string, List<string>> _scanCache;
        Dictionary<string, List<string>> _scanGroupedCache;

        /// <summary>开启规划期路径扫描缓存（计划构建开始时调用）。</summary>
        public void BeginScanCache()
        {
            _scanCache = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            _scanGroupedCache = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        }

        /// <summary>关闭规划期路径扫描缓存并释放其中的路径列表。</summary>
        public void EndScanCache()
        {
            _scanCache = null;
            _scanGroupedCache = null;
        }

        /// <summary>按路径正则列出索引内文件（小写路径）。</summary>
        public List<string> FindFiles(string pathPattern)
        {
            EnsureFull();
            if (_scanCache != null && _scanCache.TryGetValue(pathPattern, out var cached)) return cached;
            var files = Index.FindByPattern(pathPattern);
            if (_scanCache != null) _scanCache[pathPattern] = files;
            return files;
        }

        /// <summary>按 bundle 分组的文件列表：批量解压时同 bundle 文件连续，2 槽缓存高效命中。</summary>
        public List<string> FindFilesGrouped(string pathPattern)
        {
            EnsureFull();
            if (_scanGroupedCache != null && _scanGroupedCache.TryGetValue(pathPattern, out var cached)) return cached;
            var files = Index.FindByPatternGrouped(pathPattern);
            if (_scanGroupedCache != null) _scanGroupedCache[pathPattern] = files;
            return files;
        }

        /// <summary>一次遍历索引同时匹配多组模式，返回每组按 (bundle, offset) 排序的路径列表。
        /// N 组模式从 N 次 300 万条全量扫描降为 1 次（每条记录先按字节前缀预筛）。</summary>
        public List<string>[] FindFilesGroupedMulti(IReadOnlyList<string> patterns)
        {
            EnsureFull();
            var queries = new List<PathQuery>(patterns.Count);
            foreach (var p in patterns) queries.Add(new PathQuery(p, p));
            Index.ScanPaths(queries);
            var result = new List<string>[queries.Count];
            for (int i = 0; i < queries.Count; i++) result[i] = Index.ToGroupedPaths(queries[i].Matches);
            return result;
        }

        /// <summary>一次遍历索引同时匹配多组查询，命中记录留在各查询里（不解码成 string）。
        /// AnyOnly=true 的查询只要命中一条即可，全部命中后扫描提前结束。</summary>
        public void ScanPaths(IReadOnlyList<PathQuery> queries, CancellationToken ct = default)
        {
            EnsureFull();
            Index.ScanPaths(queries, ct);
        }

        /// <summary>把一次扫描的命中记录按 (bundle, offset) 排序后解码成路径列表。</summary>
        public List<string> ToGroupedPaths(List<IndexFileRecord> matches) => Index.ToGroupedPaths(matches);

        /// <summary>解出索引内任意文件。</summary>
        public byte[] ExtractFile(string path, bool useCache = false)
        {
            EnsureFull();
            return Index.Extract(path, Oodle, useCache);
        }

        /// <summary>清空批量解压缓存。轻量态下没有索引，直接跳过（不触发加载）。</summary>
        public void ClearExtractCache() => Index?.ClearExtractCache();

        /// <summary>同时清空主索引与备份索引的解压缓存，并释放备份索引对象。</summary>
        public void ClearAllExtractCaches()
        {
            ClearExtractCache();
            _pristineIndex?.ClearExtractCache();
            _pristineIndex = null;
            _pristineTried = false;
            _pristineStale = false;   // 备份可能刚被重建，适用性要重新判定
        }

        /// <summary>只释放两套索引的解压缓存（含内存映射句柄），保留已解析的备份索引对象。
        /// 写回前调用：避免句柄占用挡住 Move 覆盖，同时不让还原工厂重新解析 95MB 备份索引。</summary>
        public void ReleaseExtractHandles()
        {
            ClearExtractCache();
            _pristineIndex?.ClearExtractCache();
        }

        /// <summary>索引路径段是否解析成功（画面增强功能依赖）。
        /// 轻量态返回快照里的值，不触发索引加载——UI 刷新会高频读取此属性。</summary>
        public bool PathsAvailable => Index != null ? Index.HasPaths : _snapPathsAvailable;

        /// <summary>快照采集用：bestiary 表的行大小与显示开关列偏移。</summary>
        public int BestiaryRowSize => _bestiary != null ? _bestiary.RowSize : _snapRowSize;
        public int BestiaryToggleOffset => _bestiary != null ? _bestiary.ColOffsets[ColToggle] : _snapToggleOffset;

        /// <summary>备份目录下的原版文件清单（相对路径，/ 分隔）。</summary>
        /// <summary>本软件写入备份目录的补丁状态清单文件名（不是原版备份，还原时不参与覆盖）。</summary>
        public const string ExileKitManifestFileName = "exilekit_manifest.json";

        public static List<string> ListBackupFiles(string gameDir)
        {
            string root = Path.Combine(gameDir, "__POE_Tools_Backup");
            if (!Directory.Exists(root)) return [];
            return Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Where(f => Path.GetFileName(f) != BackupManifest.FileName
                         && Path.GetFileName(f) != ExileKitManifestFileName)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>用 __POE_Tools_Backup 里的原版文件整体还原客户端（逐文件覆盖回原路径）。
        /// 备份只保存首次打补丁前的原版，因此还原后即回到最初状态。返回还原的文件数。</summary>
        public static int RestoreAll(string gameDir)
        {
            if (IsGameRunning())
                throw new InvalidOperationException("检测到流放之路客户端正在运行，请先完全退出游戏再还原。");

            string root = Path.Combine(gameDir, "__POE_Tools_Backup");
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException("游戏目录下没有备份（__POE_Tools_Backup）");
            var rels = ListBackupFiles(gameDir);
            if (rels.Count == 0)
                throw new InvalidOperationException("备份目录为空，没有可还原的原版文件");

            // 备份完整性校验：manifest 声明的每个原版文件都在，才允许整体覆盖。
            // 注意 index 指纹在打补丁后本来就会变化（补丁重写索引），不能拿当前 index 与备份直接比；
            // 备份是否过期改由客户端 exe 版本判定（见下）——exe 只在游戏更新时变化。
            var manifest = BackupManifest.Load(root);

            // 版本校验：备份建立后游戏若更新过，把旧原版文件覆盖面回去会直接损坏客户端。
            // 旧备份没有版本字段时，按「exe 修改时间晚于备份创建时间」推断，同样能拦住。
            var stampNow = StartupSnapshotStore.ReadClientStamp(gameDir);
            bool? fresh = manifest.MatchesClient(stampNow, out string why);
            if (fresh == false)
                throw new InvalidOperationException(
                    "拒绝还原：原版备份已不适用于当前客户端。\n" + why +
                    "\n游戏更新后请重新应用补丁并在预览里选择「重建还原点」，用当前客户端重建备份后再还原。");
            // 无法判定（exe 读不到 / 备份创建时间不可解析）同样不放行：
            // 一旦备份属于旧版客户端，覆盖面回去是不可逆的损坏，宁可让用户重建备份。
            if (fresh != true)
                throw new InvalidOperationException(
                    "拒绝还原：无法确认原版备份是否适用于当前客户端。\n" + why +
                    "\n请重新应用补丁并在预览里选择「重建还原点」，用当前客户端重建备份后再还原。");

            // 还原集合以清单为准：备份目录里可能混进非本工具写入的野文件，
            // 按目录枚举还原会把它们一起写回客户端。清单为空（早期版本没写清单）
            // 时才退回目录枚举，此时没有登记长度可校验，记一条警告。
            var plan = new List<(string rel, string src, string dest)>();
            string gameRoot = Path.GetFullPath(gameDir).TrimEnd(Path.DirectorySeparatorChar)
                              + Path.DirectorySeparatorChar;
            if (manifest.Entries.Count > 0)
            {
                foreach (var e in manifest.Entries)
                {
                    string src = Path.Combine(root, e.Rel.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(src))
                        throw new FileNotFoundException("备份文件缺失，拒绝还原：" + e.Rel);
                    long got = new FileInfo(src).Length;
                    if (got != e.Size)
                        throw new InvalidDataException(
                            $"备份文件长度与清单不符（实际 {got} ≠ 登记 {e.Size}），拒绝还原：" + e.Rel);
                    string dest = Path.GetFullPath(
                        Path.Combine(gameDir, e.Rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!dest.StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("备份条目路径越出游戏目录，拒绝还原：" + e.Rel);
                    plan.Add((e.Rel, src, dest));
                }
            }
            else
            {
                Log.Warn("备份清单为空（早期版本备份），还原退回按目录枚举，无法校验长度：" + root);
                foreach (var rel in rels)
                {
                    string src = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                    string dest = Path.GetFullPath(
                        Path.Combine(gameDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!dest.StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("备份条目路径越出游戏目录，拒绝还原：" + rel);
                    plan.Add((rel, src, dest));
                }
            }

            // 与写回相反的顺序原则：索引必须最后替换。
            // 若先盖上原版索引而 bundle 还留着补丁版，中途失败就会造成
            // 「原版索引 + 部分补丁 bundle」的不一致态，客户端直接进不去。
            int idxPos = plan.FindIndex(p => string.Equals(
                p.rel.Replace('\\', '/'), "Bundles2/_.index.bin", StringComparison.OrdinalIgnoreCase));
            if (idxPos >= 0 && idxPos < plan.Count - 1)
            {
                var idxItem = plan[idxPos];
                plan.RemoveAt(idxPos);
                plan.Add(idxItem);
            }

            // 预检全部通过后才开始覆盖：任何一项不过都不动任何文件，
            // 否则「缺第 50 个文件」会变成「前 49 个已还原、客户端半还原」。
            // 先清掉上次崩溃残留的 .tmp_restore，避免与本次结果混淆。
            foreach (var (_, _, dest) in plan)
            {
                string stale = dest + ".tmp_restore";
                try { if (File.Exists(stale)) File.Delete(stale); } catch (IOException) { }
            }
            int n = 0;
            string failedTmp = null;
            try
            {
                foreach (var (rel, src, dest) in plan)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    // 先写 .tmp 再 Move：直接覆盖 dest 时中途崩溃会留下半截的客户端文件，
                    // 比「没还原」更难恢复。
                    string tmp = dest + ".tmp_restore";
                    failedTmp = tmp;
                    File.Copy(src, tmp, true);
                    File.Move(tmp, dest, overwrite: true);
                    failedTmp = null;
                    n++;
                }
            }
            catch (Exception ex)
            {
                if (failedTmp != null)
                    try { if (File.Exists(failedTmp)) File.Delete(failedTmp); } catch (IOException) { }
                throw new IOException(
                    $"还原中断：已还原 {n} 个，剩余 {plan.Count - n} 个未还原（{ex.Message}）。\n" +
                    "请重新执行还原；索引放在最后替换，未完成的客户端不会处于「索引已还原但 bundle 仍是补丁版」的状态。", ex);
            }
            return n;
        }

        public string SchemeJson()
        {
            var rows = new Dictionary<string, object>();
            var names = new Dictionary<string, string>();
            foreach (var r in Rows)
            {
                rows[r.Row.ToString()] = r.Shown;
                names[r.Row.ToString()] = r.Name;
            }
            var obj = new Dictionary<string, object>
            {
                ["game"] = "poe1-cn",
                ["bestiary_path"] = BestiaryPath,
                ["rows"] = rows,
                ["names"] = names,
            };
            return JsonSerializer.Serialize(obj);
        }

        public void ApplySchemeJson(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var rowsEl = doc.RootElement.GetProperty("rows");
            foreach (var r in Rows)
            {
                if (rowsEl.TryGetProperty(r.Row.ToString(), out var v) &&
                    (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
                    r.Shown = v.GetBoolean();
            }
        }

        public void ExportZip(string zipPath)
        {
            using var fs = new FileStream(zipPath, FileMode.Create);
            using var z = new ZipArchive(fs, ZipArchiveMode.Create);
            var newBytes = NewBestiaryBytes(ShownMap());
            var entry = z.CreateEntry(Path.GetFileName(BestiaryPath.Replace('\\', '/')));
            using (var w = entry.Open())
                w.Write(newBytes, 0, newBytes.Length);
            var se = z.CreateEntry("scheme.json");
            using (var w = se.Open())
            {
                var b = Encoding.UTF8.GetBytes(SchemeJson());
                w.Write(b, 0, b.Length);
            }
        }
    }
}
