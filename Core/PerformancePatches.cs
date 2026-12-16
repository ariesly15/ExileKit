#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExileKit;   // Log（与 Core 同项目，日志实现在此命名空间）

namespace ExileKit.Core
{
    /// <summary>
    /// 性能类批量补丁：尸体隐藏、粒子数量、泥人（递进三档）、技能屏蔽、灵体技能去除。
    /// 每一项都从「纯净内容」出发计算最终目标字节，再与客户端现状比较：开启、关闭、
    /// 换档、取消勾选都走同一条路径，不会累乘也不会留下残留补丁。
    /// 写回统一走 GameSession.WriteBack2 的事务保护。
    /// </summary>
    public static class PerformancePatches
    {
        public const string IdCorpse = "nocorpse";
        public const string IdParticle = "particle";
        public const string IdMud = "mud";
        public const string IdSkillBlock = "skillblock";
        public const string IdSpectre = "spectre";
        public const string IdRestore = "restore";

        // 粒子档位：1=少量去除(封顶15) 2=大量去除(封顶5) 3=全部去除(封顶0)
        public const int ParticleCapLight = 15, ParticleCapHeavy = 5, ParticleCapAll = 0;
        // 泥人档位（方案一递进）：1=低级(Bloom+环境粒子) 2=中级(+贴图占位) 3=高级(+技能粒子音效)
        public const int MudLow = 1, MudMedium = 2, MudHigh = 3;

        // 五军保护（config.ini LegionProtect，默认开启；写 0 关闭，内部开关不在界面显示）：
        // 军团专属资源最多按「粒子大量去除 / 泥人低级」处理，全部去除与贴图占位/技能音效清理都不碰。
        public const int ParticleProtectMaxLevel = 2;
        public const int MudProtectMaxLevel = MudLow;

        // 军团资源路径：league_legion 覆盖五军特效/粒子/技能 ao，
        // legionleague 覆盖军团怪物与 templars 贴图，legionmaraketh 覆盖马克拉克斯贴图。
        const string LegionPath = @"(league_legion|legionleague|legionmaraketh)";
        static readonly Regex LegionRx = new(LegionPath, RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static bool IsLegionPath(string path) => !string.IsNullOrEmpty(path) && LegionRx.IsMatch(path);

        /// <summary>五军保护下的实际档位：粒子封顶「大量去除」，泥人封顶「低级」。</summary>
        public static int EffectiveParticleLevel(int level, bool legionProtect)
            => legionProtect ? Math.Min(level, ParticleProtectMaxLevel) : level;

        public static int EffectiveMudLevel(int level, bool legionProtect)
            => legionProtect ? Math.Min(level, MudProtectMaxLevel) : level;

        /// <summary>五军保护下军团粒子文件的实际封顶值（15 / 5 / 0）。</summary>
        public static int EffectiveParticleCap(int level, bool legionProtect)
            => ParticleCap(EffectiveParticleLevel(level, legionProtect));

        static int ParticleCap(int level)
            => level == 1 ? ParticleCapLight : level == 2 ? ParticleCapHeavy : level == 3 ? ParticleCapAll : -1;

        const string MonsterOt = "metadata/monsters/monster.ot";
        const string PetPath = @"metadata/(particles|effects)/.*\.pet$";
        // 负向前瞻排除 league_affliction*：那批文件归「去雾」功能管理（它清的块更多），
        // 泥人补丁若碰它们会与去雾互相覆盖；还原扫描也不能把它们当性能补丁还原。
        const string EnvAoPath = @"metadata/effects/environment/(?!league_affliction).*\.(ao|aoc)$";
        const string SpellAoPath = @"metadata/effects/spells/.*\.(ao|aoc)$";
        const string BloomPath = @"shaders/(bloomcutoff|bloomgather)\.hlsl$";
        // 全量 dds：仅用于「还原兜底」和 IsPerfManaged 判定。
        // 早期版本把这条用于正向替换，一次要改 14.5 万个贴图（含 UI 图标、字体图集、天空盒），
        // 分散在 2.6 万个 bundle 里，重压缩按小时计，而且会把界面图标一起糊掉——是错误范围。
        const string DdsPath = @"\.dds$";
        // 泥人「替换」只针对怪物与角色贴图：8394 个文件 / 3114 个 bundle（实测）。
        // 全量 \.dds$ 是 144739 个文件 / 26681 个包——每个包都要解压+重压缩，按小时计，
        // 而且会把 UI 图标、字体图集一起糊掉，属于错误范围。
        // 想扩大效果（地形/环境）时再单独加：terrain+environment 是 21249 个文件 / 8090 个包。
        const string DdsReplacePath = @"^art/(models|textures)/(monsters|characters)/.*\.dds$";

        // 尸体补丁三行（社区工具权威做法：复活时恢复渲染，召唤 BD 不受影响）
        const string CorpseOnDeath = "on_death = {RemoveEffects(); DisableRendering();}";
        const string CorpseOnSpawnedDead = "on_spawned_dead = {RemoveEffects(); DisableRendering();}";
        const string CorpseOnRevive = "on_start_Revive = {RemoveEffects(); EnableRendering();}";

        static readonly Regex ParticlesPerSecondRx = new(
            @"particles_per_second\s*=\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // IsPerfManaged 会在「还原扫描」里对存档中的每个路径调用（数万次）：原来每次 5 条未编译正则，
        // 等于几万次解释执行。编译一次后只建这 5 个实例，判定语义不变（模式与路径都已小写，仍大小写敏感）。
        static readonly Regex PetPathRx = new(PetPath, RegexOptions.Compiled);
        static readonly Regex BloomPathRx = new(BloomPath, RegexOptions.Compiled);
        static readonly Regex EnvAoPathRx = new(EnvAoPath, RegexOptions.Compiled);
        static readonly Regex SpellAoPathRx = new(SpellAoPath, RegexOptions.Compiled);
        static readonly Regex DdsPathRx = new(DdsPath, RegexOptions.Compiled);

        // ---------- 技能映射表 ----------

        public sealed class SkillItem
        {
            public string Id = "", Cn = "", En = "", PathPrefix = "";
            public bool Verified, Boss, Wildcard;
        }

        public sealed class SkillGroup
        {
            public string Id = "", Name = "";
            public List<SkillItem> Items = [];
        }

        public sealed class SkillMap
        {
            public List<SkillGroup> Groups = [];
            public List<string> BossProtection = [];
            public IEnumerable<SkillItem> AllItems => Groups.SelectMany(g => g.Items);
            public SkillGroup? Group(string id) => Groups.FirstOrDefault(g => g.Id == id);
            public SkillItem? Item(string id) => AllItems.FirstOrDefault(i => i.Id == id);
        }

        /// <summary>载荷路径：优先 Assets/SkillsMap.json（内置，随软件发布），再合并 dist/user_skills.json（用户自定义，按 id 覆盖/隐藏）。</summary>
        public static SkillMap LoadSkillMap(string exeDir, out List<string> warnings)
        {
            warnings = [];
            var map = new SkillMap();
            string builtin = Path.Combine(exeDir, "Assets", "SkillsMap.json");
            string user = Path.Combine(exeDir, "user_skills.json");
            var doc = LoadDoc(builtin, warnings);
            if (doc == null) return map;
            ParseDoc(doc, map, warnings);
            // 用户表：同 id 覆盖，新增 id 追加，hidden=true 的从显示中移除（tombstone）
            var udoc = LoadDoc(user, warnings);
            if (udoc != null)
            {
                foreach (var gEl in udoc.RootElement.GetProperty("groups").EnumerateArray())
                {
                    string gid = gEl.TryGetProperty("id", out var ge) ? ge.GetString() ?? "" : "";
                    string gname = gEl.TryGetProperty("name", out var gn) ? gn.GetString() ?? gid : gid;
                    var group = map.Group(gid);
                    if (group == null) { group = new SkillGroup { Id = gid, Name = gname }; map.Groups.Add(group); }
                    foreach (var iEl in gEl.GetProperty("items").EnumerateArray())
                    {
                        string id = iEl.TryGetProperty("id", out var ie) ? ie.GetString() ?? "" : "";
                        bool hidden = iEl.TryGetProperty("hidden", out var he) && he.ValueKind == JsonValueKind.True;
                        var existing = group.Items.FirstOrDefault(x => x.Id == id);
                        if (hidden) { if (existing != null) group.Items.Remove(existing); continue; }
                        var item = ParseItem(iEl);
                        if (existing != null) group.Items[group.Items.IndexOf(existing)] = item;
                        else group.Items.Add(item);
                    }
                }
                if (udoc.RootElement.TryGetProperty("bossProtection", out var bp))
                    foreach (var p in bp.EnumerateArray())
                    {
                        var s = p.GetString();
                        if (!string.IsNullOrEmpty(s) && !map.BossProtection.Contains(s)) map.BossProtection.Add(s.ToLowerInvariant());
                    }
            }
            return map;
        }

        static JsonDocument? LoadDoc(string path, List<string> warnings)
        {
            try
            {
                if (!File.Exists(path)) { warnings.Add("缺少文件：" + path); return null; }
                return JsonDocument.Parse(File.ReadAllText(path),
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            }
            catch (Exception ex) { warnings.Add("读取失败 " + Path.GetFileName(path) + "：" + ex.Message); return null; }
        }

        static void ParseDoc(JsonDocument doc, SkillMap map, List<string> warnings)
        {
            var root = doc.RootElement;
            if (root.TryGetProperty("bossProtection", out var bp))
                foreach (var p in bp.EnumerateArray())
                {
                    var s = p.GetString();
                    if (!string.IsNullOrEmpty(s)) map.BossProtection.Add(s.ToLowerInvariant());
                }
            if (!root.TryGetProperty("groups", out var groups)) return;
            foreach (var g in groups.EnumerateArray())
            {
                var group = new SkillGroup
                {
                    Id = g.TryGetProperty("id", out var gi) ? gi.GetString() ?? "" : "",
                    Name = g.TryGetProperty("name", out var gn) ? gn.GetString() ?? "" : "",
                };
                if (g.TryGetProperty("items", out var items))
                    foreach (var i in items.EnumerateArray()) group.Items.Add(ParseItem(i));
                map.Groups.Add(group);
            }
        }

        static SkillItem ParseItem(JsonElement i) => new()
        {
            Id = i.TryGetProperty("id", out var a) ? a.GetString() ?? "" : "",
            Cn = i.TryGetProperty("cn", out var b) ? b.GetString() ?? "" : "",
            En = i.TryGetProperty("en", out var c) ? c.GetString() ?? "" : "",
            // pathPrefix 可能缺失/为 null：直接 .ToLowerInvariant() 会在可空检查下 NRE
            PathPrefix = i.TryGetProperty("pathPrefix", out var d) ? d.GetString()?.ToLowerInvariant() ?? "" : "",
            Verified = i.TryGetProperty("verified", out var e) && e.ValueKind == JsonValueKind.True,
            Boss = i.TryGetProperty("boss", out var f) && f.ValueKind == JsonValueKind.True,
            Wildcard = i.TryGetProperty("wildcard", out var g) && g.ValueKind == JsonValueKind.True,
        };

        // ---------- 生成写回计划 ----------

        public sealed class BuildOptions
        {
            public bool Corpse, SkillBlock, SpectreBlock, BossProtect = true;
            public int ParticleLevel, MudLevel;   // 0 = 关闭
            public int PrevMudLevel;              // 上次已应用的泥人档位（manifest），用于判断是否需要还原 DDS 占位
            public bool LegionProtect;            // 五军保护：军团资源按封顶档位处理
            public bool PrevLegionProtect;        // 上次已应用值（manifest），用于定向还原军团贴图占位
            public HashSet<string> SelectedSkillIds = [], SelectedSpectreIds = [];
            public Action<int, string>? Progress;   // (百分比, 当前文件) 用于写入反馈遮罩
        }

        /// <summary>某一文件的最终目标内容；同一文件可能被多个功能命中，合并展示。</summary>
        sealed class Target
        {
            public string Path = "";
            public byte[] Bytes = [];
            /// <summary>目标字节按需生成（还原海量文件时用）。非空时不预先分配 Bytes。</summary>
            public Func<byte[]>? Factory;
            /// <summary>批量覆盖类文件（如 DDS 占位）：不读原内容、不入纯净存档、不做逐文件比对。</summary>
            public bool Bulk;
            /// <summary>流式变换委托：输入 bundle 原文字节，输出目标字节。非空时不预先生成 Bytes。</summary>
            public Func<byte[], byte[]>? Transform;
            /// <summary>性能补丁目标：内容已由 Base()/Cur() 从纯净内容重建，幂等且不依赖现状存档。
            /// emit 阶段无需再 ExtractFile 做逐文件比对——粒子等 3.8 万文件散落各 bundle，
            /// 重复解压会耗时 136 秒并把 LOH 推到 14GB。还原走 __POE_Tools_Backup 整包备份。</summary>
            public bool NoCompare;
            public HashSet<string> FeatureIds = new(StringComparer.OrdinalIgnoreCase);
            public List<string> Names = [];
            public List<string> Summaries = [];
        }

        /// <summary>轻量预览项（Core 层不依赖 WPF）。MainWindow 会转成 ApplyItemVm。</summary>
        public sealed class ApplyItemVmLike
        {
            public string Tag = "", File = "", Summary = "";
        }

        static byte[] Base(GameSession session, PatchStore store, string path)
        {
            if (store.TryGetPristine(path, out var p)) return p;
            // 直接从当前客户端索引解：备份索引只有首次打补丁时的 6 个 bundle，
            // 对 3.8 万个粒子文件逐个 ExtractPristine 会反复尝试解压不存在的 bundle，
            // 实测把规划阶段从 10s 拖到 60s、内存冲到 15GB。当前内容即补丁基准。
            return session.ExtractFile(path, useCache: true);
        }

        static bool IsPerfManaged(string p)
        {
            p = p.ToLowerInvariant();
            return p == MonsterOt
                || PetPathRx.IsMatch(p)
                || BloomPathRx.IsMatch(p)
                || EnvAoPathRx.IsMatch(p)
                || SpellAoPathRx.IsMatch(p)
                || DdsPathRx.IsMatch(p);
        }

        /// <summary>
        /// 根据目标状态生成全部性能补丁的写回文件。每一项都从纯净内容重建，
        /// 因此反复开关/切档不会累乘，撤销时也能干净还原。
        /// </summary>
        public static void BuildPlan(GameSession session, PatchStore store, BuildOptions opt,
            List<FileWrite> writes, List<ApplyItemVmLike> items)
        {
            var targets = new Dictionary<string, Target>(StringComparer.OrdinalIgnoreCase);
            var local = new List<FileWrite>();

            void Put(string path, byte[] data, string fid, string fname, string summary)
            {
                string key = path.ToLowerInvariant();
                if (targets.TryGetValue(key, out var t))
                {
                    t.Bytes = data;
                    t.FeatureIds.Add(fid);
                    if (!t.Names.Contains(fname)) t.Names.Add(fname);
                    t.Summaries.Add(summary);
                }
                else targets[key] = new Target
                {
                    Path = path, Bytes = data, NoCompare = true,
                    FeatureIds = [fid], Names = [fname], Summaries = [summary],
                };
            }
            // 读取累积目标（同一文件后一个功能在前一个基础上改），没有则回退到纯净内容
            byte[] Cur(string path)
                => targets.TryGetValue(path.ToLowerInvariant(), out var t) ? t.Bytes : Base(session, store, path);

            // 流式变换：规划阶段只登记「输入原文→目标字节」的委托，不生成/持有内容。
            // 写回时从已解压的 bundle 里取出该文件原文切片，现改现写，用完即弃。
            // 仅用于互不依赖的功能（粒子文件只被 BuildParticle 处理）。
            void PutTransform(string path, Func<byte[], byte[]> transform, string fid, string fname, string summary)
            {
                string key = path.ToLowerInvariant();
                if (targets.TryGetValue(key, out var t))
                {
                    t.Transform = transform; t.Bytes = []; t.NoCompare = true; t.FeatureIds.Add(fid);
                    if (!t.Names.Contains(fname)) t.Names.Add(fname);
                    t.Summaries.Add(summary);
                }
                else targets[key] = new Target
                {
                    Path = path, Transform = transform, Bytes = [], NoCompare = true,
                    FeatureIds = [fid], Names = [fname], Summaries = [summary],
                };
            }

            // 批量覆盖：整文件替换为固定字节（如 DDS → 占位图）。与 Put 的区别是标记 Bulk，
            // 后续统一写回时不读原内容、不做逐文件比对——原内容总量可达 96GB，逐文件读会
            // 直接撑爆内存（实测 20GB+）。真正的替换在 WriteBack2 按 bundle 流式完成。
            void PutBulk(string path, byte[] data, string fid, string fname, string summary)
            {
                string key = path.ToLowerInvariant();
                if (targets.TryGetValue(key, out var t))
                {
                    t.Bytes = data; t.Bulk = true; t.Factory = null; t.FeatureIds.Add(fid);
                    if (!t.Names.Contains(fname)) t.Names.Add(fname);
                    t.Summaries.Add(summary);
                }
                else targets[key] = new Target
                {
                    Path = path, Bytes = data, Bulk = true,
                    FeatureIds = [fid], Names = [fname], Summaries = [summary],
                };
            }

            int step = 0, total = 6;
            void Prog(string msg) => opt.Progress?.Invoke(Math.Min(95, ++step * 100 / total), msg);

            // 只有「开启」的功能才正向重建；关闭/降档的文件交给后面的纯净存档还原扫描处理，
            // 避免为了关掉一个功能又去全盘扫描粒子/贴图。
            if (opt.Corpse)
            {
                Prog("生成尸体隐藏补丁…");
                BuildCorpse(session, store, opt.Corpse, Put, Cur);
            }

            if (opt.ParticleLevel > 0)
            {
                Prog("扫描粒子文件…");
                BuildParticle(session, store, opt.ParticleLevel, opt.LegionProtect, PutTransform, opt.Progress);
            }

            if (opt.MudLevel > 0)
            {
                Prog("生成泥人补丁…");
                BuildMud(session, store, opt.MudLevel, opt.PrevMudLevel, opt.LegionProtect, opt.PrevLegionProtect,
                    Put, PutBulk, Cur, opt.Progress);
            }

            // 技能屏蔽与灵体各走一次 BuildByMap：技能表（读盘 + JSON 解析）只加载一次，两处复用
            SkillMap? skillMap = null;
            if (opt.SkillBlock || opt.SpectreBlock)
                skillMap = LoadSkillMap(AppDomain.CurrentDomain.BaseDirectory, out _);

            if (opt.SkillBlock)
            {
                Prog("生成技能屏蔽补丁…");
                BuildByMap(session, store, opt, IdSkillBlock, "技能屏蔽", opt.SelectedSkillIds,
                    ["ParticleEffects", "SkinMesh"], Put, Cur, skillMap);
            }

            if (opt.SpectreBlock)
            {
                Prog("生成灵体技能去除补丁…");
                BuildByMap(session, store, opt, IdSpectre, "怪物灵体技能去除", opt.SelectedSpectreIds,
                    ["ParticleEffects", "SoundEvents"], Put, Cur, skillMap);
            }

            // 泥人中/高档 → 关闭/低档：DDS 占位需要批量还原为原版。
            // 这些文件不进 patchstore（96GB 原内容存不下），因此走独立分支：用工厂延迟从备份
            // bundle 解出原内容，WriteBack2 按 bundle 流式处理，内存峰值不随文件数增长。
            // 全局降档（中/高 → 低/关）还原全部占位；首次打开五军保护时只还原军团那批，
            // 其它贴图仍按用户选中的中/高档保留。只在「保护态发生变化」时做定向扫描，
            // 否则每次点应用都会重写这 76 个已经纯净的文件。
            bool restoreAllDds = opt.PrevMudLevel >= MudMedium && opt.MudLevel < MudMedium;
            bool restoreLegionDds = opt.LegionProtect && !opt.PrevLegionProtect && opt.PrevMudLevel >= MudMedium;
            if (restoreAllDds || restoreLegionDds)
            {
                Prog("还原贴图占位…");
                foreach (var path in session.FindFiles(DdsPath))
                {
                    bool legion = IsLegionPath(path);
                    if (!restoreAllDds && !legion) continue;
                    string key = path.ToLowerInvariant();
                    if (targets.ContainsKey(key)) continue;
                    // 定向还原只处理确实在纯净存档里的文件，避免重写本来就没打过补丁的军团贴图
                    if (restoreLegionDds && !store.Files.ContainsKey(key)) continue;
                    targets[key] = new Target
                    {
                        Path = path,
                        Factory = () => session.ExtractPristine(path),
                        Bulk = true,
                        FeatureIds = [IdRestore], Names = ["还原为纯净内容"],
                        Summaries = ["撤销贴图占位"],
                    };
                }
            }

            opt.Progress?.Invoke(96, "比对客户端现状…");

            // 曾打过补丁、但这次目标里不再需要的文件 → 还原为纯净内容
            var pristinePaths = store.Files.Keys.ToList();
            int restored = 0, done = 0;
            foreach (var path in pristinePaths)
            {
                done++;
                if (done % 500 == 0 || done == pristinePaths.Count)
                    opt.Progress?.Invoke(96 + (int)(100.0 * done / Math.Max(1, pristinePaths.Count)), "比对 " + done + "/" + pristinePaths.Count);
                if (!IsPerfManaged(path) || targets.ContainsKey(path)) continue;
                if (!store.TryGetPristine(path, out var pristine)) continue;
                byte[] current;
                try { current = session.ExtractFile(path, useCache: true); } catch { continue; }
                if (current.Length == pristine.Length && current.SequenceEqual(pristine)) continue;
                targets[path.ToLowerInvariant()] = new Target
                {
                    Path = path, Bytes = pristine,
                    FeatureIds = [IdRestore], Names = ["还原为纯净内容"], Summaries = ["撤销该补丁"],
                };
                restored++;
            }

            // 统一发出写回：现状 == 目标则不写。
            // 两类文件分开处理：
            //  - 批量覆盖（DDS 占位）：目标字节固定且与原文无关，不读原内容、不做逐文件比对。
            //    原内容合计 96GB，逐文件读进内存会直接撑爆；替换在 WriteBack2 按 bundle 流式完成。
            //  - 普通文件：保留现状比对与 OldBytes 采集，维持精确预览/幂等。
            int emitDone = 0, emitTotal = targets.Count;
            foreach (var kv in targets)
            {
                var t = kv.Value;
                bool pureRestore = t.FeatureIds.Count == 1 && t.FeatureIds.Contains(IdRestore);
                string featureId = pureRestore ? IdRestore : string.Join("+", t.FeatureIds.Where(x => x != IdRestore));
                string featureName = string.Join(" / ", t.Names.Distinct());
                string summary = string.Join("；", t.Summaries.Distinct());

                if (t.Bulk)
                {
                    local.Add(new FileWrite
                    {
                        Path = t.Path,
                        NewBytes = t.Factory == null ? t.Bytes : null,
                        NewBytesFactory = t.Factory,
                        OldBytes = null,   // 不存档：原始内容已从 __POE_Tools_Backup 整包备份
                        FeatureId = featureId, FeatureName = featureName,
                        Summary = summary, IsRestore = pureRestore,
                    });
                }
                else
                {
                    // 还原类文件（Factory 非空）：目标内容从备份按需解出，只读一次；
                    // 这类文件同样不做逐文件现状比对——备份内容本身就是基准，重复写幂等。
                    if (t.Factory != null)
                    {
                        local.Add(new FileWrite
                        {
                            Path = t.Path,
                            NewBytesFactory = t.Factory, OldBytes = null,
                            FeatureId = featureId, FeatureName = featureName,
                            Summary = summary, IsRestore = true,
                        });
                    }
                    else if (t.Transform != null)
                    {
                        // 流式变换：规划阶段不生成目标字节，写回时从 bundle 原文切片现改现写。
                        // 粒子 3.8 万个文件走这里，规划内存不再随文件数累积。
                        local.Add(new FileWrite
                        {
                            Path = t.Path, Transform = t.Transform, OldBytes = null,
                            FeatureId = featureId, FeatureName = featureName,
                            Summary = summary, IsRestore = pureRestore,
                        });
                    }
                    else if (t.NoCompare)
                    {
                        // 性能补丁目标：内容已由 Base() 从纯净内容重建，无需再读现状比对。
                        // 这些文件散落各 bundle，逐文件 ExtractFile 会整包重复解压。
                        // 还原靠整包备份。
                        local.Add(new FileWrite
                        {
                            Path = t.Path, NewBytes = t.Bytes, OldBytes = null,
                            FeatureId = featureId, FeatureName = featureName,
                            Summary = summary, IsRestore = pureRestore,
                        });
                    }
                    else
                    {
                        byte[] current;
                        try { current = session.ExtractFile(t.Path, useCache: true); }
                        catch { continue; }
                        if (current.Length == t.Bytes.Length && current.SequenceEqual(t.Bytes)) continue;
                        local.Add(new FileWrite
                        {
                            Path = t.Path, NewBytes = t.Bytes, OldBytes = current,
                            FeatureId = featureId, FeatureName = featureName,
                            Summary = summary, IsRestore = pureRestore,
                        });
                    }
                }
                if (++emitDone % 2000 == 0)
                    opt.Progress?.Invoke(Math.Min(99, 97 + emitDone * 2 / Math.Max(1, emitTotal)),
                        "生成写回 " + emitDone + "/" + emitTotal);
            }

            opt.Progress?.Invoke(99, "准备完成");
            writes.AddRange(local);

            // 预览项：按功能名聚合
            foreach (var g in local.GroupBy(w => w.FeatureName).OrderBy(g => g.Key))
                items.Add(new ApplyItemVmLike
                {
                    Tag = (g.Key ?? "").Split(" / ")[0],
                    File = g.Count() == 1 ? Path.GetFileName(g.First().Path) : $"{g.Count()} 个文件",
                    Summary = g.First().Summary ?? "",
                });
        }

        static void InsertIntoBlock(StringBuilder sb, string blockName, string line)
        {
            var rx = new Regex(@"(^[ \t]*)" + Regex.Escape(blockName) + @"[ \t]*\{", RegexOptions.Multiline);
            var m = rx.Match(sb.ToString());
            if (!m.Success) return;
            int open = m.Index + m.Length - 1;
            int indentLen = m.Groups[1].Length + 4;
            string indent = new string(' ', indentLen);
            sb.Insert(open + 1, "\n" + indent + line);
        }

        // —— 尸体 —— 
        static void BuildCorpse(GameSession session, PatchStore store, bool on,
            Action<string, byte[], string, string, string> put, Func<string, byte[]> cur)
        {
            try
            {
                var (text, utf16, bom) = Patches.DecodeAuto(cur(MonsterOt));
                string result = text;
                if (on && !(text.Contains(CorpseOnRevive) && text.Contains(CorpseOnDeath)))
                {
                    var sb = new StringBuilder(text);
                    InsertIntoBlock(sb, "Life", CorpseOnDeath + "\n" + CorpseOnSpawnedDead);
                    InsertIntoBlock(sb, "Actor", CorpseOnRevive);
                    result = sb.ToString();
                }
                put(MonsterOt, Patches.EncodeText(result, utf16, bom), IdCorpse, "去除怪物尸体",
                    on ? "隐藏尸体渲染，保留复活恢复" : "恢复尸体渲染");
            }
            catch (Exception ex) { Log.Error("尸体补丁生成失败", ex); }
        }

        // —— 粒子数量：把 particles_per_second 数值封顶 —— 
        // 3.8 万个文件的目标内容改为流式变换：规划阶段只登记 cap 规则，真正解码/替换/编码
        // 推迟到 WriteBack2 从 bundle 原文切片现改现写。避免 3.8 万个目标字节常驻堆（约 3.8GB）。
        static void BuildParticle(GameSession session, PatchStore store, int level, bool legionProtect,
            Action<string, Func<byte[], byte[]>, string, string, string> putTransform,
            Action<int, string>? progress)
        {
            int fullCap = ParticleCap(level);
            // 五军保护下「全部去除」对军团资源降级为「大量去除」，其余档位不变
            int legionCap = EffectiveParticleCap(level, legionProtect);
            var files = session.FindFilesGrouped(PetPath);
            int done = 0;

            // 同一份变换委托被 3.8 万个文件共享：纯函数、无状态，可安全并行调用。
            Func<byte[], byte[]> MakeTransform(int cap) => original =>
            {
                var (text, utf16, bom) = Patches.DecodeAuto(original);
                string result = text;
                if (cap >= 0)
                {
                    result = ParticlesPerSecondRx.Replace(text, m =>
                    {
                        if (!double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out var v)) return m.Value;
                        if (v <= cap) return m.Value;
                        return m.Value.Substring(0, m.Groups[1].Index - m.Index) + cap;
                    });
                }
                return Patches.EncodeText(result, utf16, bom);
            };
            Func<byte[], byte[]> fullTransform = MakeTransform(fullCap);
            Func<byte[], byte[]> legionTransform = legionCap == fullCap ? fullTransform : MakeTransform(legionCap);

            foreach (var path in files)
            {
                done++;
                if (done % 200 == 0) progress?.Invoke(Math.Min(95, done * 90 / Math.Max(1, files.Count)), "粒子 " + done + "/" + files.Count);
                bool legion = legionProtect && IsLegionPath(path);
                int cap = legion ? legionCap : fullCap;
                try
                {
                    putTransform(path, legion ? legionTransform : fullTransform, IdParticle, "粒子效果数量",
                        cap >= 0 ? $"particles_per_second 封顶 {cap}" : "恢复原版粒子数量");
                }
                catch (Exception ex) { Log.Warn("粒子文件跳过 " + path + "：" + ex.Message); }
            }
        }

        // —— 泥人（方案一递进）—— 
        static void BuildMud(GameSession session, PatchStore store, int level, int prevLevel,
            bool legionProtect, bool prevLegionProtect,
            Action<string, byte[], string, string, string> put,
            Action<string, byte[], string, string, string> putBulk,
            Func<string, byte[]> cur, Action<int, string>? progress)
        {
            // 五军保护只把军团资源压到低级：Bloom 与环境粒子属于低级、保持全局生效；
            // 贴图占位与技能粒子/音效清理属于中/高级，对军团资源跳过、其它文件照常处理。
            // 1. 关 Bloom（低级起）
            foreach (var path in session.FindFilesGrouped(BloomPath))
            {
                try
                {
                    var (text, utf16, bom) = Patches.DecodeAuto(cur(path));
                    string result = level >= MudLow ? "return 0.0f;\n" : text;
                    put(path, Patches.EncodeText(result, utf16, bom), IdMud, "泥人补丁",
                        level >= MudLow ? "关闭 Bloom 泛光" : "恢复 Bloom 泛光");
                }
                catch (Exception ex) { Log.Warn("Bloom 跳过 " + path + "：" + ex.Message); }
            }
            // 2. 环境粒子的 ParticleEffects（低级起）
            ClearBlocks(session, store, EnvAoPath, level >= MudLow ? ["ParticleEffects"] : [],
                IdMud, "泥人补丁", "清理环境粒子特效", progress, "环境特效", put, cur);
            // 3. 首次进入中级起：贴图占位（64x64 dds）。
            //    贴图占位内容与档位无关（中/高都是同一张占位图），且 Bulk 跳过现状比对，
            //    若每次应用都生成，切换尸体/技能等无关功能会重写 14.5 万个 DDS。
            //    仅从关闭/低档跨入中/高档时才需要生成；中→高、高→中一律不重写。
            //    五军保护从开切到关时档位没变，但军团贴图此前被跳过，需单独补上这一批。
            bool generateAllDds = level >= MudMedium && prevLevel < MudMedium;
            bool generateLegionDds = prevLegionProtect && !legionProtect && level >= MudMedium && !generateAllDds;
            if (generateAllDds || generateLegionDds)
            {
                string placeholderPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "placeholder_64x64.dds");
                if (!File.Exists(placeholderPath)) placeholderPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "placeholder_64x64.dds");
                if (File.Exists(placeholderPath))
                {
                    byte[] ph = File.ReadAllBytes(placeholderPath);
                    // 只替换 3D 模型贴图：14.5 万个全量 dds 里绝大多数是 UI/图标/字体，替换它们又慢又会糊界面
                    var ddsFiles = session.FindFiles(DdsReplacePath);
                    Log.Info($"泥人贴图占位 · 命中 {ddsFiles.Count} 个 3D 贴图（不含 UI/2dart）");
                    int done = 0;
                    foreach (var path in ddsFiles)
                    {
                        done++;
                        if (done % 500 == 0) progress?.Invoke(Math.Min(95, done * 90 / Math.Max(1, ddsFiles.Count)), "贴图 " + done + "/" + ddsFiles.Count);
                        bool legion = IsLegionPath(path);
                        if (legionProtect && legion) continue;
                        if (generateLegionDds && !legion) continue;
                        try { putBulk(path, ph, IdMud, "泥人补丁", "贴图替换为 64×64 占位图"); }
                        catch { }
                    }
                }
                else Log.Warn("泥人贴图占位文件缺失，跳过贴图处理：" + placeholderPath);
            }
            // 4. 高级起：技能粒子的 ParticleEffects + SoundEvents
            if (level >= MudHigh)
                ClearBlocks(session, store, SpellAoPath, ["ParticleEffects", "SoundEvents"],
                    IdMud, "泥人补丁", "清理技能粒子与音效", progress, "技能特效", put, cur,
                    legionProtect ? IsLegionPath : null);
        }

        static void ClearBlocks(GameSession session, PatchStore store, string pattern, string[] blocks,
            string featureId, string featureName, string desc, Action<int, string>? progress, string label,
            Action<string, byte[], string, string, string> put, Func<string, byte[]> cur,
            Func<string, bool>? skip = null)
        {
            var files = session.FindFilesGrouped(pattern);
            int done = 0;
            foreach (var path in files)
            {
                done++;
                if (done % 300 == 0) progress?.Invoke(Math.Min(95, done * 90 / Math.Max(1, files.Count)), label + " " + done + "/" + files.Count);
                if (skip?.Invoke(path) == true) continue;
                try
                {
                    var (text, utf16, bom) = Patches.DecodeAuto(cur(path));
                    var (t2, n) = Patches.ClearBlocks(text, blocks);
                    if (n == 0 && blocks.Length > 0) continue;
                    put(path, Patches.EncodeText(t2, utf16, bom), featureId, featureName, desc);
                }
                catch (Exception ex) { Log.Warn(label + "跳过 " + path + "：" + ex.Message); }
            }
        }

        // —— 技能屏蔽 / 灵体去除 ——
        static void BuildByMap(GameSession session, PatchStore store, BuildOptions opt,
            string featureId, string featureName, HashSet<string> selected, string[] blocks,
            Action<string, byte[], string, string, string> put, Func<string, byte[]> cur, SkillMap? map)
        {
            if (map == null) return;
            var chosen = map.AllItems.Where(i => selected.Contains(i.Id)).ToList();
            var bossPrefixes = opt.BossProtect ? map.BossProtection : [];
            // 全部条目合成一次索引扫描：原来每个条目各扫一遍 300 万条记录（选 30 个技能就是 30 次、
            // 约 30s），现在一次遍历 + 字节前缀预筛即可拿到全部命中。
            var queries = new List<PathQuery>(chosen.Count);
            foreach (var item in chosen)
                queries.Add(new PathQuery(item.Id,
                    Regex.Escape(item.PathPrefix).Replace(@"\*", ".*") + @".*\.(ao|aoc)$"));
            if (queries.Count > 0) session.ScanPaths(queries);

            int skipped = 0, done = 0;
            for (int qi = 0; qi < chosen.Count; qi++)
            {
                var item = chosen[qi];
                done++;
                opt.Progress?.Invoke(Math.Min(95, done * 100 / Math.Max(1, chosen.Count)), featureName + " " + done + "/" + chosen.Count);
                var query = queries[qi];
                if (query.Matches.Count == 0)
                {
                    Log.Warn($"{featureName} · {item.Cn} 的路径在客户端不存在，已跳过：{item.PathPrefix}");
                    skipped++;
                    continue;
                }
                var files = session.ToGroupedPaths(query.Matches);   // 同 bundle 连续，2 槽解压缓存才高效
                foreach (var path in files)
                {
                    string low = path.ToLowerInvariant();
                    if (bossPrefixes.Any(bp => low.StartsWith(bp))) continue;   // Boss 关键提示白名单
                    try
                    {
                        var (text, utf16, bom) = Patches.DecodeAuto(cur(path));
                        var (t2, n) = Patches.ClearBlocks(text, blocks);
                        if (n == 0) continue;
                        put(path, Patches.EncodeText(t2, utf16, bom), featureId, featureName,
                            $"清除 {item.Cn} 的 {string.Join("/", blocks)}");
                    }
                    catch (Exception ex) { Log.Warn(featureName + "跳过 " + path + "：" + ex.Message); }
                }
            }
            if (skipped > 0) Log.Warn(featureName + " · " + skipped + " 项路径未命中，已跳过");
        }
    }
}
