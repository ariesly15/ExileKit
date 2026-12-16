#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ExileKit.Core
{
    /// <summary>小地图迷雾颜色预设。</summary>
    public sealed class MinimapColorPreset
    {
        public string Id = "";
        public string Name = "";
        public float R, G, B;
    }

    /// <summary>单条文本编辑：正则替换、按块名清段或删除 JSON 顶层键。</summary>
    public sealed class TextEdit
    {
        public string? Target;       // 正则（替换目标）
        public string? Replacement;  // 替换文本（支持 $1 组引用）
        public string[]? ClearBlocks; // 非空时执行「按块名清整段」
        public string[]? JsonKeys;    // 非空时把内容当 JSON，删除这些顶层键
        public string? Desc;         // 预览摘要
        public string? OnlyIf;       // 仅当内容匹配该正则时才应用
        public string? Unless;       // 内容匹配该正则时跳过（防重复打补丁）
        public int MaxCount;         // 最多替换次数（0 = 不限）
    }

    /// <summary>作用于一批路径的规则。</summary>
    public sealed class PatchRule
    {
        public string PathPattern = "";   // 文件路径正则（小写匹配）
        public List<TextEdit> Edits = [];
    }

    /// <summary>一个画面增强功能（开启态的规则 + 检测标记）。</summary>
    public sealed class PatchFeature
    {
        public string Id = "";       // minimap / viewdist / fog
        public string Name = "";     // 显示名
        public List<PatchRule> RulesOn = [];
        public string? Marker;       // 开启状态标记（文件内容正则）
        public string MarkerFile = ""; // 标记所在文件（路径正则，取第一个命中文件检测）
    }

    /// <summary>写回计划中的一个文件。</summary>
    public sealed class FileWrite
    {
        public string Path = "";     // 小写完整路径
        public byte[]? OldBytes;     // 当前磁盘内容（纯净存档采集用）；大文件批量覆盖时为 null
        public byte[]? NewBytes;
        /// <summary>按需生成目标内容。用于还原海量文件时避免在规划阶段把全部原内容读进内存：
        /// WriteBack2 处理到该文件所属 bundle 时才调用，用完即弃，内存峰值不随文件数累积。</summary>
        public Func<byte[]>? NewBytesFactory;
        /// <summary>流式变换：输入为该文件在 bundle 原文中的字节，输出目标字节。
        /// 粒子等 3.8 万文本替换文件用它替代预先生成的 NewBytes——规划阶段只存委托，
        /// 写回时从已解压的 bundle 数据切片现改现写，峰值内存不随文件数累积。</summary>
        public Func<byte[], byte[]>? Transform;
        public byte[]? ResolveNewBytes() => NewBytesFactory != null ? NewBytesFactory() : NewBytes;
        public string? FeatureId;    // 归属功能（null = 魔物显示）
        public string? FeatureName;  // 预览用
        public string? Summary;      // 预览摘要（单文件时具体；分组时为通用描述）
        public string? Before;       // 预览：改动前片段
        public string? After;        // 预览：改动后片段
        public bool IsRestore;       // 还原（写回纯净内容）
    }

    /// <summary>画面增强补丁规则（实现方式与易刷「易泥」一致：客户端文件文本替换）。</summary>
    public static class Patches
    {
        public const string IdMinimap = "minimap";
        public const string IdViewDist = "viewdist";
        public const string IdFog = "fog";

        // 路径常量（与规则内 PathPattern 一致，供检测/统计复用）
        public const string PatMinimapVis = @"shaders/minimap_visibility_pixel\.hlsl$";
        public const string PatMinimapBlend = @"shaders/minimap_blending_pixel\.hlsl$";
        public const string PatCharacterOt = @"metadata/characters/character\.ot$";
        public const string PatEnv = @"environmentsettings/.*\.env$";
        public const string PatAffliction = @"metadata/effects/environment/league_affliction.*\.(aoc|ao)$";

        static TextEdit Rep(string target, string replacement, string desc,
            string? onlyIf = null, string? unless = null, int maxCount = 0) =>
            new() { Target = target, Replacement = replacement, Desc = desc,
                    OnlyIf = onlyIf, Unless = unless, MaxCount = maxCount };

        static string Esc(string s) => Regex.Escape(s);

        // ---------- 小地图迷雾颜色 ----------

        /// <summary>可选颜色预设（默认项与旧版补丁一致，保持向后兼容）。</summary>
        public static readonly MinimapColorPreset[] MinimapColors =
        [
            new() { Id = "purple", Name = "紫", R = 0.55f, G = 0.00f, B = 0.55f },
            new() { Id = "pink",   Name = "粉", R = 0.95f, G = 0.40f, B = 0.60f },
            new() { Id = "orange", Name = "橙", R = 0.95f, G = 0.55f, B = 0.10f },
            new() { Id = "blue",   Name = "蓝", R = 0.20f, G = 0.45f, B = 0.95f },
            new() { Id = "white",  Name = "白", R = 0.90f, G = 0.90f, B = 0.90f },
        ];

        /// <summary>按 Id 找预设；未知 Id 回退到第一个（紫）。</summary>
        public static MinimapColorPreset ColorById(string id)
        {
            foreach (var c in MinimapColors)
                if (c.Id == id) return c;
            return MinimapColors[0];
        }

        static string F(float v) => v.ToString("0.00", CultureInfo.InvariantCulture) + "f";

        /// <summary>生成着色器里的 float3 颜色字面量。</summary>
        public static string MistColorFloat3(string colorId)
        {
            var c = ColorById(colorId);
            return $"float3({F(c.R)}, {F(c.G)}, {F(c.B)})";
        }

        static readonly Regex MistColorRx =
            new(@"desired_mist_color_rgb\s*=\s*float3\(([^)]*)\)");

        /// <summary>从着色器中识别当前迷雾颜色，返回最接近的预设 Id（无补丁标记时返回 null）。</summary>
        public static string? DetectMinimapColor(string text)
        {
            var m = MistColorRx.Match(text);
            if (!m.Success) return null;
            var parts = m.Groups[1].Value.Split(',');
            if (parts.Length < 3) return null;
            float r, g, b;
            try
            {
                r = float.Parse(parts[0].Trim().TrimEnd('f'), CultureInfo.InvariantCulture);
                g = float.Parse(parts[1].Trim().TrimEnd('f'), CultureInfo.InvariantCulture);
                b = float.Parse(parts[2].Trim().TrimEnd('f'), CultureInfo.InvariantCulture);
            }
            catch { return null; }
            string? best = null;
            double bestDist = double.MaxValue;
            foreach (var c in MinimapColors)
            {
                double d = (r - c.R) * (r - c.R) + (g - c.G) * (g - c.G) + (b - c.B) * (b - c.B);
                if (d < bestDist) { bestDist = d; best = c.Id; }
            }
            return best;
        }

        /// <summary>小地图全开需要 RenderVisibility 给 visibility 设下限。只要不是这个形态
        /// （包括原版、旧版早退补丁、只改了 reset 颜色的半成品、强制全亮版本），都算需要修复。</summary>
        static readonly Regex MinimapForcedRevealRx = new(
            @"res_color\.r\s*=\s*max\(\s*res_color\.r\s*,\s*0\.18f\s*\);\s*return\s+res_color;\s*\}",
            RegexOptions.Compiled);

        public static bool NeedsMinimapRepair(string text) => !MinimapForcedRevealRx.IsMatch(text);

        /// <summary>仅改写已打补丁着色器里的迷雾颜色（用于已开启状态下的换色）。</summary>
        public static List<TextEdit> MinimapColorEdits(string colorId) => new()
        {
            Rep(@"desired_mist_color_rgb\s*=\s*float3\([^)]*\)",
                "desired_mist_color_rgb = " + MistColorFloat3(colorId) + ";",
                $"小地图迷雾颜色改为{ColorById(colorId).Name}色", onlyIf: "desired_mist_color_rgb"),
        };

        public static List<PatchFeature> All(int viewDistance, string minimapColor = "purple")
        {
            var list = new List<PatchFeature>();

            // —— 小地图全开：改两个小地图着色器 ——
            var minimap = new PatchFeature
            {
                Id = IdMinimap,
                Name = "小地图全开",
                Marker = @"desired_mist_color_rgb|res_color\.r\s*=\s*max\(\s*res_color\.r\s*,\s*0\.18f\s*\)",
                MarkerFile = @"shaders/minimap_.*pixel\.hlsl$",
            };
            minimap.RulesOn.Add(new PatchRule
            {
                PathPattern = @"shaders/minimap_visibility_pixel\.hlsl$",
                Edits =
                {
                    // 关键：不能 return，否则回城/换图触发 visibility_reset 时会挡住后面
                    // visibility_fully_revealed 的完全揭示覆盖，导致小地图看起来失效。
                    // 同时兼容旧版带 return 的错误补丁形态，点击应用即可自动修复。
                    Rep(@"if\s*\(\s*visibility_reset\s*>\s*0\.5f\s*\)\s*(?:\{\s*res_color\s*=\s*float4\([^;]*\);\s*return\s+res_color;\s*\}|res_color\s*=\s*float4\([^;]*\);)",
@"if(visibility_reset > 0.5f)
        res_color = float4(0.18f, 0.0f, 0.0f, 1.0f);",
                        "未探索区域改暗红（保留完全揭示覆盖）",
                        unless: @"visibility_reset\s*>\s*0\.5f\)\s*res_color\s*=\s*float4\(\s*0\.18f"),
                    // 游戏侧的 visibility_fully_revealed 在回城/重新进图后可能变 false。
                    // 这里给 visibility 一个下限：已探索区域保留原亮度，未探索区域至少 0.18
                    // （BlendMinimap 里 *2 后约 0.36，暗但可辨），这样既有全图，又能区分走过与否。
                    Rep(@"return\s+res_color;\s*\}",
@"res_color.r = max(res_color.r, 0.18f);
return res_color;
}",
                        "未探索区域保持最低可见度（保留已探索/未探索明暗区分）",
                        unless: @"res_color\.r\s*=\s*max\(\s*res_color\.r\s*,\s*0\.18f\s*\);\s*return\s+res_color;\s*\}"),
                },
            });
            string mist = MistColorFloat3(minimapColor);
            minimap.RulesOn.Add(new PatchRule
            {
                PathPattern = @"shaders/minimap_blending_pixel\.hlsl$",
                Edits =
                {
                    // 已打过补丁：只改写颜色（换色时走这里）
                    Rep(@"desired_mist_color_rgb\s*=\s*float3\([^)]*\)",
                        "desired_mist_color_rgb = " + mist + ";",
                        $"小地图迷雾颜色改为{ColorById(minimapColor).Name}色",
                        onlyIf: "desired_mist_color_rgb"),
                    Rep(Esc("res_color.rgb *= res_color.a;"),
$@"float3 desired_mist_color_rgb = {mist};
        res_color.rgb = lerp(res_color.rgb, desired_mist_color_rgb, 1.0f - visibility);
        res_color.a *= saturate(1.0f - walkability_sample.b * 2.0f);
        res_color.rgb *= res_color.a;
        ",
                        "迷雾区域混入自定义薄雾色", unless: "desired_mist_color_rgb"),
                    Rep(@"float4 walkable_color[^;]*;",
@"float4 walkable_color = float4(0.0f, 0.0f, 0.0f, 0.3f);
", "固定可走区域底色", unless: "desired_mist_color_rgb"),
                    Rep(@"float4 walkability_map_color[^;]*;",
@"float4 walkability_map_color = lerp(walkable_color, float4(12.48f, 7.41f, 2.47f, 0.15f), walkable_to_edge_ratio);
", "边缘高亮描边", unless: "desired_mist_color_rgb"),
                },
            });
            list.Add(minimap);

            // —— 视距：character.ot 插入 CreateCameraZoomNode（2-5 倍） ——
            string vd = Math.Clamp(viewDistance, 2, 5).ToString();
            var viewdist = new PatchFeature
            {
                Id = IdViewDist,
                Name = "视野距离",
                Marker = @"CreateCameraZoomNode\(",
                MarkerFile = @"metadata/characters/character\.ot$",
            };
            viewdist.RulesOn.Add(new PatchRule
            {
                PathPattern = @"metadata/characters/character\.ot$",
                Edits =
                {
                    // 已存在节点 → 只改第三参数（倍数）。替换结果与原文一致时天然幂等
                    // 真实语法：on_initial_position_set = {ClearCameraZoomNodes(); CreateCameraZoomNode(1e9f, 1e9f, 4f);}
                    Rep(@"CreateCameraZoomNode\(\s*[-0-9.eEf]+\s*,\s*[-0-9.eEf]+\s*,\s*[-0-9.eEf]+\s*\)",
$@"CreateCameraZoomNode(1000000000.0f, 1000000000.0f, {vd}f)",
                        $"调整镜头距离倍数为 ×{vd}", maxCount: 1),
                    // 没有节点（纯净客户端）→ 在 team = 1 行后、块结束前插入一行
                    Rep(@"(\n[ \t]*team[ \t]*=[ \t]*1[ \t]*)(\r?\n[ \t]*\})",
$@"$1
        on_initial_position_set = {{ClearCameraZoomNodes(); CreateCameraZoomNode(1000000000.0f, 1000000000.0f, {vd}f);}}$2",
                        $"在角色配置中新增镜头距离 ×{vd}",
                        unless: @"CreateCameraZoomNode\(", maxCount: 1),
                },
            });
            list.Add(viewdist);

            // —— 去雾：环境 JSON 删雾效顶层键 + 赛季迷雾特效（老式块格式）清粒子块 ——
            var fog = new PatchFeature
            {
                Id = IdFog,
                Name = "去雾",
                Marker = null, // 由「env 是否还含雾效键」检测（DetectPatchStates）
                MarkerFile = @"environmentsettings/.*\.env$",
            };
            fog.RulesOn.Add(new PatchRule
            {
                PathPattern = @"environmentsettings/.*\.env$",
                Edits = { new TextEdit { JsonKeys = FogJsonKeys,
                    Desc = "移除环境雾效 / 屏幕雾 / 水面 / 景深后处理" } },
            });
            fog.RulesOn.Add(new PatchRule
            {
                PathPattern = @"metadata/effects/environment/league_affliction.*\.(aoc|ao)$",
                Edits = { new TextEdit { ClearBlocks = [
                    "ParticleEffects", "WindEvents", "TrailsEffects",
                    "BaseAnimationEvents", "AttachedAnimatedObject", "SkinMesh" ],
                    Desc = "清空赛季迷雾关联特效块" } },
            });
            list.Add(fog);

            return list;
        }

        public static PatchFeature? Find(List<PatchFeature> all, string id) =>
            all.Find(f => f.Id == id);

        // ---------- 正则缓存 ----------
        // ApplyEdits / ClearBlocks 会被逐文件调用（去雾涉及 1466 个 env、泥人与技能屏蔽涉及上万个
        // .ao/.aoc），每次调用都 new Regex 就是几万次重新解析 + 编译。编译后的实例按 pattern 缓存，
        // RegexOptions.Compiled 只换执行方式，不影响匹配语义；默认选项与原 Regex.IsMatch /
        // Regex.Replace / Regex.Match 完全一致。
        static readonly Dictionary<(string Pattern, RegexOptions Options), Regex> _rxCache = new();
        static readonly Dictionary<string, Regex> _blockHeaderRx = new(StringComparer.Ordinal);
        static readonly object _rxLock = new();

        static Regex GetRegex(string pattern, RegexOptions options = RegexOptions.None)
        {
            lock (_rxLock)
            {
                var key = (pattern, options);
                if (_rxCache.TryGetValue(key, out var rx)) return rx;
                rx = new Regex(pattern, options | RegexOptions.Compiled);
                _rxCache[key] = rx;
                return rx;
            }
        }

        /// <summary>ClearBlocks 用的块头正则（行首 + 词边界 + 可选换行 + 花括号）。</summary>
        static Regex BlockHeaderRegex(string name)
        {
            lock (_rxLock)
            {
                if (_blockHeaderRx.TryGetValue(name, out var rx)) return rx;
                rx = new Regex(@"^[ \t]*" + Regex.Escape(name) + @"\b[ \t]*(\r?\n[ \t]*)?\{",
                    RegexOptions.Multiline | RegexOptions.Compiled);
                _blockHeaderRx[name] = rx;
                return rx;
            }
        }

        // ---------- 文本编辑执行 ----------

        /// <summary>环境文件中属于雾效的顶层 JSON 键。</summary>
        public static readonly string[] FogJsonKeys = ["fog", "screenspace_fog", "area", "water", "post_transform"];

        /// <summary>仅用于「是否已去雾」检测的键：area/water/post_transform 在很多 env 里常年存在，不能作为判断依据。</summary>
        public static readonly string[] FogDetectKeys = ["fog", "screenspace_fog"];

        /// <summary>内容是否含任一雾效 JSON 键（去雾状态检测用）。</summary>
        public static bool HasFogJsonKeys(string jsonText)
        {
            foreach (var k in FogDetectKeys)
                if (jsonText.Contains("\"" + k + "\"")) return true;
            return false;
        }

        /// <summary>自动识别 UTF-16LE（BOM 或无 BOM）/ UTF-8 并解码。</summary>
        public static (string text, bool utf16, bool bom) DecodeAuto(byte[]? data)
        {
            if (data == null || data.Length < 4) return ((data == null ? "" : Encoding.UTF8.GetString(data)), false, false);
            if (data[0] == 0xFF && data[1] == 0xFE)
                return (Encoding.Unicode.GetString(data, 2, data.Length - 2), true, true);
            // 无 BOM 的 UTF-16：奇数位大量 \0
            int zeros = 0, test = Math.Min(200, data.Length / 2);
            for (int i = 1; i < test * 2; i += 2) if (data[i] == 0) zeros++;
            if (data[1] == 0 && data.Length % 2 == 0 && zeros * 10 >= test * 9)
                return (Encoding.Unicode.GetString(data), true, false);
            return (Encoding.UTF8.GetString(data), false, false);
        }

        /// <summary>按 DecodeAuto 的识别结果编码回去（UTF-16 保留 BOM 状态）。</summary>
        public static byte[] EncodeText(string text, bool utf16, bool bom)
        {
            if (!utf16) return Encoding.UTF8.GetBytes(text);
            var body = Encoding.Unicode.GetBytes(text);
            if (!bom) return body;
            var outp = new byte[body.Length + 2];
            outp[0] = 0xFF; outp[1] = 0xFE;
            Buffer.BlockCopy(body, 0, outp, 2, body.Length);
            return outp;
        }

        /// <summary>对文本依次应用编辑，返回 (新文本, 实际发生的替换数)。
        /// OnlyIf/Unless 以「原始输入文本」为准判断，避免同批前面的编辑影响判断。</summary>
        public static (string text, int changes) ApplyEdits(string text, IEnumerable<TextEdit> edits)
        {
            string original = text;
            int n = 0;
            foreach (var e in edits)
            {
                if (e.OnlyIf != null && !GetRegex(e.OnlyIf).IsMatch(original)) continue;
                if (e.Unless != null && GetRegex(e.Unless).IsMatch(original)) continue;
                if (e.JsonKeys != null)
                {
                    var (t2, c2) = RemoveJsonKeys(text, e.JsonKeys);
                    if (c2 > 0) { text = t2; n += c2; }
                }
                else if (e.ClearBlocks != null)
                {
                    var (t2, c2) = ClearBlocks(text, e.ClearBlocks);
                    text = t2;
                    n += c2;
                }
                else if (!string.IsNullOrEmpty(e.Target))
                {
                    var t2 = e.MaxCount > 0
                        ? GetRegex(e.Target).Replace(text, e.Replacement ?? "", e.MaxCount)
                        : GetRegex(e.Target).Replace(text, e.Replacement ?? "");
                    if (t2 != text) { text = t2; n++; }
                }
            }
            return (text, n);
        }

        /// <summary>解析 JSON 并删除指定顶层键（雾效等）。解析失败或无键可删时原样返回。
        /// 客户端 env 存在尾逗号等非严格写法，需按宽松模式解析（否则会被静默跳过）。</summary>
        public static (string text, int removed) RemoveJsonKeys(string text, string[] keys)
        {
            try
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(text, null,
                    new System.Text.Json.JsonDocumentOptions
                    {
                        AllowTrailingCommas = true,
                        CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
                    });
                if (node is not System.Text.Json.Nodes.JsonObject obj) return (text, 0);
                int removed = 0;
                foreach (var k in keys)
                    if (obj.Remove(k)) removed++;
                if (removed == 0) return (text, 0);
                return (obj.ToJsonString(new System.Text.Json.JsonSerializerOptions()), removed);
            }
            catch { return (text, 0); }
        }

        /// <summary>按块名清除整段。支持 name { ... }（同行含内容）与 name 换行 { ... } 两种排版，
        /// 含嵌套花括号。块名按「行首 + 词边界」锚定，避免误伤 fog_density 之类的键。
        /// 逐个块名、逐次取「当前文本的第一个块头」再删——删掉一个块可能让上一行与块后的 '{'
        /// 拼出新的匹配，所以不能先扫完再统一删，扫描与删除顺序必须保持原样。</summary>
        public static (string text, int count) ClearBlocks(string text, string[] names)
        {
            int count = 0;
            foreach (var name in names)
            {
                var rx = BlockHeaderRegex(name);
                while (true)
                {
                    var m = rx.Match(text);
                    if (!m.Success) break;
                    int braceStart = m.Index + m.Length - 1; // 正则以 { 结尾
                    int depth = 0, i = braceStart, end = -1;
                    for (; i < text.Length; i++)
                    {
                        if (text[i] == '{') depth++;
                        else if (text[i] == '}')
                        {
                            depth--;
                            if (depth == 0) { end = i; break; }
                        }
                    }
                    if (end < 0) break;
                    int cut = end + 1;
                    // 吃掉行尾换行
                    while (cut < text.Length && (text[cut] == '\r' || text[cut] == '\n'))
                    {
                        cut++;
                        if (text[cut - 1] == '\n') break;
                    }
                    text = text.Remove(m.Index, cut - m.Index);
                    count++;
                }
            }
            return (text, count);
        }

        /// <summary>取文本中第一个与旧/新内容不同的区域片段（预览用），各裁剪到 ~360 字符。</summary>
        public static (string before, string after) DiffSnippet(string oldText, string newText)
        {
            int common = 0;
            int max = Math.Min(oldText.Length, newText.Length);
            while (common < max && oldText[common] == newText[common]) common++;
            int tailOld = oldText.Length, tailNew = newText.Length;
            while (tailOld > common && tailNew > common && oldText[tailOld - 1] == newText[tailNew - 1])
            { tailOld--; tailNew--; }

            static string Cut(string s, int from, int to)
            {
                if (from < 0) from = 0;
                if (to > s.Length) to = s.Length;
                if (to <= from) return "(无)";
                int len = to - from;
                string head = from > 0 ? "…" : "";
                string tail = to < s.Length ? "…" : "";
                var t = s.Substring(from, Math.Min(len, 360));
                return head + t + (len > 360 ? "…" : "") + tail;
            }
            string b = oldText.Length == 0 ? "(空)" : Cut(oldText, Math.Max(0, common - 40), Math.Min(oldText.Length, Math.Max(tailOld, common + 320)));
            string a = newText.Length == 0 ? "(空)" : Cut(newText, Math.Max(0, common - 40), Math.Min(newText.Length, Math.Max(tailNew, common + 320)));
            return (b, a);
        }
    }
}
