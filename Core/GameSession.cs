using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace RedBeastTool.Core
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

        public GameSession(string gameDir)
        {
            GameDir = gameDir;
            string indexPath = Path.Combine(gameDir, "Bundles2", "_.index.bin");
            if (!File.Exists(indexPath))
                throw new FileNotFoundException($"未找到 {indexPath}，请确认这是流放之路客户端目录");
            string dll = Oodle.FindDll();
            Oodle.Load(dll);
            Oodle = new Oodle();
            Index = new BundleIndex(File.ReadAllBytes(indexPath), gameDir, Oodle);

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

        /// <summary>根据开关映射生成新的 bestiary datc64 字节。</summary>
        public byte[] NewBestiaryBytes(IEnumerable<KeyValuePair<int, bool>> shownMap)
        {
            var buf = (byte[])BestiaryBytes.Clone();
            int rs = _bestiary.RowSize;
            int off3 = _bestiary.ColOffsets[ColToggle];
            foreach (var kv in shownMap)
                buf[4 + kv.Key * rs + off3] = kv.Value ? (byte)1 : (byte)0;
            return buf;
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

        /// <summary>从 __POE_Tools_Backup 里的原版 index + bundle 解出某个文件的纯净内容。
        /// 用途：patchstore.json 为空（旧版本 / 其它工具打的补丁）时，仍能单独关闭某个画面增强功能。
        /// 备份里存的是整个原版 bundle 与索引，所以可以按需解出任意内部文件；
        /// 任何异常都返回 null，由调用方降级为提示，绝不影响正常写回。</summary>
        public byte[] ExtractPristine(string path)
        {
            if (!_pristineTried)
            {
                _pristineTried = true;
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
        public string WriteBack2(IReadOnlyList<FileWrite> writes, bool forceBackup = false)
        {
            if (writes.Count == 0) return null;

            if (IsGameRunning())
                throw new InvalidOperationException("检测到流放之路客户端正在运行，请先完全退出游戏再写回，避免文件占用导致客户端损坏。");

            string bdir = BackupRoot;
            string idxPath = Path.Combine(GameDir, "Bundles2", "_.index.bin");
            byte[] rawBackup = (byte[])Index.RawIndexData.Clone();   // 内存索引快照，失败时回滚
            // 元数据对象字段也一并快照：PatchFileEntryAt/PatchBundleSize 同时改 raw 与这些字段
            var offsetsBackup = Index.FileList.Select(r => r.Offset).ToArray();
            var sizesBackup = Index.FileList.Select(r => r.Size).ToArray();
            var bundleSizesBackup = Index.Bundles.Select(b => b.UncompressedSize).ToArray();
            string oldBackup = null;
            bool committed = false;

            // 第 0 步（forceBackup）：旧备份改名暂存，不删除——失败时还能拿回来
            if (forceBackup) oldBackup = StageOldBackup(bdir);

            // 收集所有待提交内容：(目标路径, 新字节)，全部算完并写 tmp 后才统一提交
            var pending = new List<(string dest, byte[] data, bool isIndex)>();
            try
            {
                // 1. 定位并按 bundle 分组（先全部校验，缺一个就整体失败，不写任何文件）
                var byBundle = new SortedDictionary<int, List<(IndexFileRecord rec, byte[] content)>>();
                foreach (var w in writes)
                {
                    var rec = Index.FindFile(w.Path) ?? throw new FileNotFoundException("index 中找不到: " + w.Path);
                    if (!byBundle.TryGetValue(rec.BundleId, out var list))
                        byBundle[rec.BundleId] = list = new();
                    list.Add((rec, w.NewBytes));
                }

                // 2. 备份原版文件（备份失败不影响后续，但记 manifest）
                Directory.CreateDirectory(bdir);
                var manifest = BackupManifest.Load(bdir);
                if (string.IsNullOrEmpty(manifest.IndexHash))
                    manifest.IndexHash = IndexFingerprint();   // 首次备份记录客户端版本基线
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
                    string dest = Path.Combine(bdir, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(dest)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    File.Copy(src, dest);
                    manifest.Add(rel, new FileInfo(dest).Length);
                }
                manifest.Save(bdir);

                // 3. 在内存索引副本上做全部改动，并把结果写入临时文件（尚未替换正式文件）
                var recIndex = new Dictionary<IndexFileRecord, int>(Index.FileList.Count);
                for (int i = 0; i < Index.FileList.Count; i++) recIndex[Index.FileList[i]] = i;
                foreach (var kv in byBundle)
                {
                    int bid = kv.Key;
                    var bundle = Index.Bundles[bid];
                    if (bundle.FilePath == null)
                        throw new FileNotFoundException("bundle 文件未找到: " + bundle.Path);
                    var contents = new Dictionary<IndexFileRecord, byte[]>();
                    foreach (var (rec, content) in kv.Value) contents[rec] = content;

                    var bf = new BundleFile(File.ReadAllBytes(bundle.FilePath), Oodle);
                    var data = bf.ReadAll();
                    var files = new List<IndexFileRecord>();
                    foreach (var rec in Index.FileList)
                        if (rec.BundleId == bid) files.Add(rec);
                    files.Sort((a, b) => a.Offset.CompareTo(b.Offset));

                    using var ms = new MemoryStream();
                    foreach (var rec in files)
                    {
                        byte[] content = contents.TryGetValue(rec, out var nb)
                            ? nb
                            : data.AsSpan(rec.Offset, rec.Size).ToArray();
                        int off = (int)ms.Position;
                        ms.Write(content, 0, content.Length);
                        Index.PatchFileEntryAt(recIndex[rec], off, content.Length);
                    }
                    var newData = ms.ToArray();
                    Index.PatchBundleSize(bid, newData.Length);
                    pending.Add((bundle.FilePath, bf.Save(newData, Oodle), false));
                }

                var oldIdxBf = new BundleFile(File.ReadAllBytes(idxPath), Oodle);
                pending.Add((idxPath, oldIdxBf.Save(Index.RawIndexData, Oodle), true));

                // 4. 全部内容就绪：先写全部 .tmp，成功后原子替换正式文件（同目录 Move 为原子操作）
                var staged = new List<string>();
                foreach (var (dest, data, _) in pending)
                {
                    string tmp = dest + ".tmp_patch";
                    File.WriteAllBytes(tmp, data);
                    staged.Add(tmp);
                }
                foreach (var (dest, _, _) in pending)
                {
                    string tmp = dest + ".tmp_patch";
                    File.Move(tmp, dest, overwrite: true);   // .NET 6+ 同卷原子替换，无 Delete 窗口
                }
                committed = true;

                // 5. 全部成功后才清理旧备份、失效会话缓存（强制备份后原版内容已变）
                DiscardOldBackup(oldBackup);
                _pristineIndex = null;
                _pristineTried = false;
                ClearExtractCache();
                return bdir;
            }
            catch
            {
                // 回滚内存索引：磁盘未提交，内存也必须回到写回前状态
                Buffer.BlockCopy(rawBackup, 0, Index.RawIndexData, 0, rawBackup.Length);
                for (int i = 0; i < Index.FileList.Count && i < offsetsBackup.Length; i++)
                {
                    Index.FileList[i].Offset = offsetsBackup[i];
                    Index.FileList[i].Size = sizesBackup[i];
                }
                for (int i = 0; i < Index.Bundles.Count && i < bundleSizesBackup.Length; i++)
                    Index.Bundles[i].UncompressedSize = bundleSizesBackup[i];
                foreach (var (dest, _, _) in pending)
                {
                    string tmp = dest + ".tmp_patch";
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
                }
                // 若已部分提交（有文件成功替换），尽力恢复：forceBackup 的旧备份改名退回
                if (!committed && oldBackup != null && Directory.Exists(oldBackup) && !Directory.Exists(bdir))
                    Directory.Move(oldBackup, bdir);
                throw;   // 保留旧备份（forceBackup 时 .old_ 目录未动），由上层提示用户
            }
        }

        /// <summary>按路径正则列出索引内文件（小写路径）。</summary>
        public List<string> FindFiles(string pathPattern) => Index.FindByPattern(pathPattern);

        /// <summary>解出索引内任意文件。</summary>
        public byte[] ExtractFile(string path, bool useCache = false) => Index.Extract(path, Oodle, useCache);

        /// <summary>清空批量解压缓存。</summary>
        public void ClearExtractCache() => Index.ClearExtractCache();

        /// <summary>索引路径段是否解析成功（画面增强功能依赖）。</summary>
        public bool PathsAvailable => Index.HasPaths;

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
            // 游戏更新后的版本失配由 PatchStore 的 IndexHash 基线在预览阶段拦截并提示。
            var manifest = BackupManifest.Load(root);
            foreach (var e in manifest.Entries)
            {
                string f = Path.Combine(root, e.Rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(f))
                    throw new FileNotFoundException("备份文件缺失，拒绝还原：" + e.Rel);
            }

            int n = 0;
            foreach (var rel in rels)
            {
                string src = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                string dest = Path.Combine(gameDir, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(src, dest, true);
                n++;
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
