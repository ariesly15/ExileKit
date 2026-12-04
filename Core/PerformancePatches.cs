using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RedBeastTool.Wpf;   // Log（与 Core 同项目，日志实现在此命名空间）

namespace RedBeastTool.Core
{
    /// <summary>
    /// 性能类批量补丁：尸体隐藏、粒子数量、泥人（递进三档）、技能屏蔽、灵体技能去除。
    /// 每一项都复用 PatchStore 纯净存档（首次写回前的原始内容）实现「从原始重建」，
    /// 保证反复切档不会累乘、还原干净。写回仍统一走 GameSession.WriteBack2 的事务保护。
    /// </summary>
    public static class PerformancePatches
    {
        public const string IdCorpse = "nocorpse";
        public const string IdParticle = "particle";
        public const string IdMud = "mud";
        public const string IdSkillBlock = "skillblock";
        public const string IdSpectre = "spectre";
        public const string IdAllSkill = "skillblock+spectre";   // 预览里两个功能合并时的标识

        // 粒子档位：1=少量去除(封顶15) 2=大量去除(封顶5) 3=全部去除(封顶0)
        public const int ParticleCapLight = 15, ParticleCapHeavy = 5, ParticleCapAll = 0;
        // 泥人档位（方案一递进）：1=低级(Bloom+环境粒子) 2=中级(+贴图占位) 3=高级(+技能粒子音效)
        public const int MudLow = 1, MudMedium = 2, MudHigh = 3;

        const string MonsterOt = "metadata/monsters/monster.ot";
        const string PetPath = @"metadata/(particles|effects)/.*\.pet$";
        const string EnvAoPath = @"metadata/effects/environment/.*\.(ao|aoc)$";
        const string SpellAoPath = @"metadata/effects/spells/.*\.(ao|aoc)$";
        const string BloomPath = @"shaders/(bloomcutoff|bloomgather)\.hlsl$";
        const string DdsPath = @"\.dds$";

        // 尸体补丁三行（SneedSmoother/PoeFixer 权威做法：复活时恢复渲染，召唤 BD 不受影响）
        const string CorpseOnDeath = "on_death = {RemoveEffects(); DisableRendering();}";
        const string CorpseOnSpawnedDead = "on_spawned_dead = {RemoveEffects(); DisableRendering();}";
        const string CorpseOnRevive = "on_start_Revive = {RemoveEffects(); EnableRendering();}";

        static readonly Regex ParticlesPerSecondRx = new(
            @"particles_per_second\s*=\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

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
            public SkillGroup Group(string id) => Groups.FirstOrDefault(g => g.Id == id);
            public SkillItem Item(string id) => AllItems.FirstOrDefault(i => i.Id == id);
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
                    string gid = gEl.TryGetProperty("id", out var ge) ? ge.GetString() : "";
                    string gname = gEl.TryGetProperty("name", out var gn) ? gn.GetString() : gid;
                    var group = map.Group(gid);
                    if (group == null) { group = new SkillGroup { Id = gid, Name = gname }; map.Groups.Add(group); }
                    foreach (var iEl in gEl.GetProperty("items").EnumerateArray())
                    {
                        string id = iEl.TryGetProperty("id", out var ie) ? ie.GetString() : "";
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
                        if (!string.IsNullOrEmpty(s) && !map.BossProtection.Contains(s)) map.BossProtection.Add(s);
                    }
            }
            return map;
        }

        static JsonDocument LoadDoc(string path, List<string> warnings)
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
                    Id = g.TryGetProperty("id", out var gi) ? gi.GetString() : "",
                    Name = g.TryGetProperty("name", out var gn) ? gn.GetString() : "",
                };
                if (g.TryGetProperty("items", out var items))
                    foreach (var i in items.EnumerateArray()) group.Items.Add(ParseItem(i));
                map.Groups.Add(group);
            }
        }

        static SkillItem ParseItem(JsonElement i) => new()
        {
            Id = i.TryGetProperty("id", out var a) ? a.GetString() : "",
            Cn = i.TryGetProperty("cn", out var b) ? b.GetString() : "",
            En = i.TryGetProperty("en", out var c) ? c.GetString() : "",
            PathPrefix = i.TryGetProperty("pathPrefix", out var d) ? d.GetString().ToLowerInvariant() : "",
            Verified = i.TryGetProperty("verified", out var e) && e.ValueKind == JsonValueKind.True,
            Boss = i.TryGetProperty("boss", out var f) && f.ValueKind == JsonValueKind.True,
            Wildcard = i.TryGetProperty("wildcard", out var g) && g.ValueKind == JsonValueKind.True,
        };

        // ---------- 生成写回计划 ----------

        public sealed class BuildOptions
        {
            public bool Corpse, SkillBlock, SpectreBlock, BossProtect = true;
            public int ParticleLevel, MudLevel;
            public HashSet<string> SelectedSkillIds = [];
            public HashSet<string> SelectedSpectreIds = [];
            public Action<int, string> Progress;   // (百分比, 当前文件) 用于写入反馈遮罩
        }

        /// <summary>根据目标状态生成写回文件列表。每一项都从纯净内容重建，避免档位累乘。</summary>
        public static void BuildPlan(GameSession session, PatchStore store, BuildOptions opt,
            List<FileWrite> writes, List<ApplyItemVmLike> items)
        {
            int step = 0, total = 6;
            void Prog(string msg) => opt.Progress?.Invoke(Math.Min(98, step * 100 / total), msg);

            if (opt.Corpse) { step++; Prog("生成尸体隐藏补丁…"); BuildCorpse(session, store, writes, items); }
            if (opt.ParticleLevel > 0) { step++; Prog("扫描粒子文件…"); BuildParticle(session, store, opt.ParticleLevel, writes, items, opt.Progress); }
            if (opt.MudLevel > 0) { step++; Prog("生成泥人补丁…"); BuildMud(session, store, opt.MudLevel, writes, items, opt.Progress); }
            if (opt.SkillBlock) { step++; Prog("生成技能屏蔽补丁…"); BuildSkillBlock(session, store, opt, writes, items, opt.Progress); }
            if (opt.SpectreBlock) { step++; Prog("生成灵体技能去除补丁…"); BuildSpectreBlock(session, store, opt, writes, items, opt.Progress); }
            opt.Progress?.Invoke(99, "准备完成");
        }

        /// <summary>写回是否已把某功能置为关闭（需要用纯净内容还原）。由 MainWindow 判断 previously applied。</summary>
        public static void BuildRestore(GameSession session, PatchStore store, string[] patterns,
            string name, List<FileWrite> writes, List<ApplyItemVmLike> items)
        {
            var existing = MainWindowRestore(session, store, patterns, name, writes);
            if (existing > 0)
                items.Add(new ApplyItemVmLike { Tag = name, File = $"{name} 匹配文件（{existing} 个）", Summary = "还原为纯净内容" });
        }

        // 由 MainWindow 注入的还原实现（避免 Core 依赖 WPF 的 ApplyItemVm）
        static Func<GameSession, PatchStore, string[], string, List<FileWrite>, int> _restoreImpl;
        public static void SetRestoreImpl(Func<GameSession, PatchStore, string[], string, List<FileWrite>, int> impl) => _restoreImpl = impl;
        static int MainWindowRestore(GameSession s, PatchStore p, string[] pat, string name, List<FileWrite> w)
            => _restoreImpl?.Invoke(s, p, pat, name, w) ?? 0;

        /// <summary>轻量预览项（Core 层不依赖 WPF）。MainWindow 会转成 ApplyItemVm。</summary>
        public sealed class ApplyItemVmLike
        {
            public string Tag = "", File = "", Summary = "";
        }

        static byte[] Base(GameSession session, PatchStore store, string path)
        {
            if (store.TryGetPristine(path, out var p)) return p;
            return session.ExtractPristine(path) ?? session.ExtractFile(path, useCache: true);
        }

        static void AddWrite(List<FileWrite> writes, GameSession session, string path, byte[] result,
            string featureId, string featureName, string summary)
        {
            byte[] current;
            try { current = session.ExtractFile(path, useCache: true); }
            catch { return; }
            if (current.SequenceEqual(result)) return;   // 已是目标状态，不写
            writes.Add(new FileWrite
            {
                Path = path, NewBytes = result, OldBytes = current,
                FeatureId = featureId, FeatureName = featureName, Summary = summary,
            });
        }

        // —— 尸体 —— 
        static void BuildCorpse(GameSession session, PatchStore store, List<FileWrite> writes, List<ApplyItemVmLike> items)
        {
            try
            {
                var old = Base(session, store, MonsterOt);
                var (text, utf16, bom) = Patches.DecodeAuto(old);
                if (text.Contains(CorpseOnRevive) && text.Contains(CorpseOnDeath)) return;  // 已是目标状态
                var sb = new StringBuilder(text);
                // 在 Life 块开头插入 on_death/on_spawned_dead；在 Actor 块开头插入 on_start_Revive
                InsertIntoBlock(sb, "Life", CorpseOnDeath + "\n" + CorpseOnSpawnedDead);
                InsertIntoBlock(sb, "Actor", CorpseOnRevive);
                var result = Patches.EncodeText(sb.ToString(), utf16, bom);
                AddWrite(writes, session, MonsterOt, result, IdCorpse, "去除怪物尸体", "尸体死亡后隐藏渲染，复活时恢复（不影响召唤）");
                items.Add(new ApplyItemVmLike { Tag = "去除怪物尸体", File = "metadata/monsters/monster.ot", Summary = "隐藏尸体渲染，保留复活恢复" });
            }
            catch (Exception ex) { Log.Error("尸体补丁生成失败", ex); }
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

        // —— 粒子数量：把 particles_per_second 数值封顶 —— 
        static void BuildParticle(GameSession session, PatchStore store, int level,
            List<FileWrite> writes, List<ApplyItemVmLike> items, Action<int, string> progress)
        {
            int cap = level == 1 ? ParticleCapLight : level == 2 ? ParticleCapHeavy : ParticleCapAll;
            string capStr = cap.ToString();
            var files = session.FindFiles(PetPath);
            int changed = 0, done = 0;
            foreach (var path in files)
            {
                done++;
                if (done % 200 == 0) progress?.Invoke(Math.Min(95, done * 90 / Math.Max(1, files.Count)), "粒子 " + done + "/" + files.Count);
                try
                {
                    var old = Base(session, store, path);
                    var (text, utf16, bom) = Patches.DecodeAuto(old);
                    var newText = ParticlesPerSecondRx.Replace(text, m =>
                    {
                        if (!double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out var v)) return m.Value;
                        if (v <= cap) return m.Value;
                        return m.Value.Substring(0, m.Groups[1].Index - m.Index) + capStr;
                    });
                    if (newText == text) continue;
                    AddWrite(writes, session, path, Patches.EncodeText(newText, utf16, bom),
                        IdParticle, "粒子效果数量", $"particles_per_second 封顶 {cap}");
                    changed++;
                }
                catch (Exception ex) { Log.Warn("粒子文件跳过 " + path + "：" + ex.Message); }
            }
            items.Add(new ApplyItemVmLike
            {
                Tag = "粒子效果数量",
                File = changed > 0 ? $"粒子文件（{changed} 个）" : "粒子文件",
                Summary = changed > 0 ? $"{changed} 个文件 · 封顶 {cap}" : "已符合目标状态或文件未找到",
            });
        }

        // —— 泥人（方案一递进）—— 
        static void BuildMud(GameSession session, PatchStore store, int level,
            List<FileWrite> writes, List<ApplyItemVmLike> items, Action<int, string> progress)
        {
            int changedBloom = 0, changedAo = 0, changedDds = 0;
            // 1. 关 Bloom（低级起）
            foreach (var path in session.FindFiles(BloomPath))
            {
                try
                {
                    var old = Base(session, store, path);
                    var (text, utf16, bom) = Patches.DecodeAuto(old);
                    if (Regex.IsMatch(text, @"return\s+0\.0f\s*;")) continue;
                    var (t2, n) = Patches.ApplyEdits(text,
                        [new TextEdit { Target = @"(?s)^.*$", Replacement = "return 0.0f;\n" }]);
                    if (n == 0) continue;
                    AddWrite(writes, session, path, Patches.EncodeText(t2, utf16, bom), IdMud, "泥人补丁", "关闭 Bloom 泛光");
                    changedBloom++;
                }
                catch (Exception ex) { Log.Warn("Bloom 跳过 " + path + "：" + ex.Message); }
            }
            // 2. 清环境粒子的 ParticleEffects（低级起）
            changedAo += ClearBlocks(session, store, EnvAoPath, ["ParticleEffects"],
                IdMud, "泥人补丁", "清理环境粒子特效", progress, "环境特效", writes);
            // 3. 中级起：贴图占位（64x64 dds）
            if (level >= MudMedium)
            {
                string placeholderPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "placeholder_64x64.dds");
                if (!File.Exists(placeholderPath)) placeholderPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "placeholder_64x64.dds");
                if (File.Exists(placeholderPath))
                {
                    byte[] ph = File.ReadAllBytes(placeholderPath);
                    var ddsFiles = session.FindFiles(DdsPath);
                    int done = 0;
                    foreach (var path in ddsFiles)
                    {
                        done++;
                        if (done % 500 == 0) progress?.Invoke(Math.Min(95, done * 90 / Math.Max(1, ddsFiles.Count)), "贴图 " + done + "/" + ddsFiles.Count);
                        try
                        {
                            var old = Base(session, store, path);
                            if (old.SequenceEqual(ph)) continue;
                            AddWrite(writes, session, path, ph, IdMud, "泥人补丁", "贴图替换为 64×64 占位图");
                            changedDds++;
                        }
                        catch { }
                    }
                }
                else Log.Warn("泥人贴图占位文件缺失，跳过贴图处理：" + placeholderPath);
            }
            // 4. 高级起：清技能粒子的 ParticleEffects + SoundEvents
            if (level >= MudHigh)
                changedAo += ClearBlocks(session, store, SpellAoPath, ["ParticleEffects", "SoundEvents"],
                    IdMud, "泥人补丁", "清理技能粒子与音效", progress, "技能特效", writes);

            string lv = level == 1 ? "低级" : level == 2 ? "中级" : "高级";
            items.Add(new ApplyItemVmLike
            {
                Tag = "泥人补丁",
                File = $"Bloom {changedBloom} · 贴图 {changedDds} · 特效 {changedAo}",
                Summary = $"{lv}：关Bloom + 环境粒子" + (level >= 2 ? " + 贴图占位" : "") + (level >= 3 ? " + 技能粒子音效" : ""),
            });
        }

        static int ClearBlocks(GameSession session, PatchStore store, string pattern, string[] blocks,
            string featureId, string featureName, string desc, Action<int, string> progress, string label,
            List<FileWrite> writes)
        {
            var files = session.FindFiles(pattern);
            int changed = 0, done = 0;
            foreach (var path in files)
            {
                done++;
                if (done % 300 == 0) progress?.Invoke(Math.Min(95, done * 90 / Math.Max(1, files.Count)), label + " " + done + "/" + files.Count);
                try
                {
                    var old = Base(session, store, path);
                    var (text, utf16, bom) = Patches.DecodeAuto(old);
                    var (t2, n) = Patches.ClearBlocks(text, blocks);
                    if (n == 0) continue;
                    AddWrite(writes, session, path, Patches.EncodeText(t2, utf16, bom), featureId, featureName, desc);
                    changed++;
                }
                catch (Exception ex) { Log.Warn(label + "跳过 " + path + "：" + ex.Message); }
            }
            return changed;
        }

        // —— 技能屏蔽 / 灵体去除 —— 
        static void BuildSkillBlock(GameSession session, PatchStore store, BuildOptions opt,
            List<FileWrite> writes, List<ApplyItemVmLike> items, Action<int, string> progress)
            => BuildByMap(session, store, opt, "skillblock", "技能屏蔽", opt.SelectedSkillIds,
                ["ParticleEffects", "SkinMesh"], writes, items, progress);

        static void BuildSpectreBlock(GameSession session, PatchStore store, BuildOptions opt,
            List<FileWrite> writes, List<ApplyItemVmLike> items, Action<int, string> progress)
            => BuildByMap(session, store, opt, "spectre", "怪物灵体技能去除", opt.SelectedSpectreIds,
                ["ParticleEffects", "SoundEvents"], writes, items, progress);

        static void BuildByMap(GameSession session, PatchStore store, BuildOptions opt,
            string featureId, string featureName, HashSet<string> selected, string[] blocks,
            List<FileWrite> writes, List<ApplyItemVmLike> items, Action<int, string> progress)
        {
            var map = LoadSkillMap(AppDomain.CurrentDomain.BaseDirectory, out _);
            var chosen = map.AllItems.Where(i => selected.Contains(i.Id)).ToList();
            int changed = 0, skipped = 0, done = 0;
            var bossPrefixes = opt.BossProtect ? map.BossProtection : [];
            foreach (var item in chosen)
            {
                done++;
                progress?.Invoke(Math.Min(95, done * 100 / Math.Max(1, chosen.Count)), featureName + " " + done + "/" + chosen.Count);
                // 路径存在性校验：找不到就跳过并记日志，不静默失败
                var files = session.FindFiles(Regex.Escape(item.PathPrefix).Replace(@"\*", ".*") + @".*\.(ao|aoc)$");
                if (files.Count == 0)
                {
                    Log.Warn($"{featureName} · {item.Cn} 的路径在客户端不存在，已跳过：{item.PathPrefix}");
                    skipped++;
                    continue;
                }
                foreach (var path in files)
                {
                    // Boss 保护：命中白名单前缀则跳过（保留 Boss 抬手提示）
                    string low = path.ToLowerInvariant();
                    if (bossPrefixes.Any(bp => low.StartsWith(bp))) continue;
                    try
                    {
                        var old = Base(session, store, path);
                        var (text, utf16, bom) = Patches.DecodeAuto(old);
                        var (t2, n) = Patches.ClearBlocks(text, blocks);
                        if (n == 0) continue;
                        AddWrite(writes, session, path, Patches.EncodeText(t2, utf16, bom),
                            featureId, featureName, $"清除 {item.Cn} 的 {string.Join("/", blocks)}");
                        changed++;
                    }
                    catch (Exception ex) { Log.Warn(featureName + "跳过 " + path + "：" + ex.Message); }
                }
            }
            items.Add(new ApplyItemVmLike
            {
                Tag = featureName,
                File = changed > 0 ? $"{changed} 个文件" : "无匹配文件",
                Summary = $"已选 {chosen.Count} 项 · 改动 {changed} 个文件" + (skipped > 0 ? $" · {skipped} 项路径未命中已跳过" : ""),
            });
        }
    }
}
