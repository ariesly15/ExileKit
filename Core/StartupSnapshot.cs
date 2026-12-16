using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ExileKit.Core
{
    /// <summary>
    /// 启动快照：把「画面增强三项状态 + 魔物清单 + 环境文件表」持久化到补丁清单里。
    /// 命中时启动完全不读取客户端文件（只读 _.index.bin 的元数据做失效判定），
    /// 既不解析 300 万条索引，也不启动状态检测子进程。
    /// 只有用户点「应用 / 还原 / 重新检测」时才按需加载完整索引。
    ///
    /// 两级指纹：
    /// ① 索引戳 IndexLength + IndexWriteUtcTicks：任何改动（游戏更新、本工具写回、其它工具）
    ///    都会变，决定快照还能不能用；
    /// ② 客户端版本 ClientVersion + exe 戳：只有游戏更新会变（补丁不碰 exe），
    ///    用来把「索引变了」归因为「游戏更新」还是「本工具写回」，并给用户显示可读版本号。
    /// </summary>
    public sealed class StartupSnapshot
    {
        public const int CurrentVersion = 2;

        public int Version { get; set; } = CurrentVersion;
        public string GameDir { get; set; } = "";
        /// <summary>客户端 _.index.bin 的 SHA256（写快照时的值），用于 PatchStore 版本基线。</summary>
        public string IndexHash { get; set; } = "";
        /// <summary>轻量失效指纹：index 文件长度 + 最后写入时间。只读 FileInfo，不读内容。</summary>
        public long IndexLength { get; set; }
        public long IndexWriteUtcTicks { get; set; }

        // ---------- 客户端版本指纹（新增字段，缺省 = 旧快照，归因降级为 Unknown） ----------
        /// <summary>客户端 exe 的 PE 版本，如 3.30.0.119。游戏更新必变，本工具写回不变。</summary>
        public string ClientVersion { get; set; } = "";
        public long ExeLength { get; set; }
        public long ExeWriteUtcTicks { get; set; }

        public bool PathsAvailable { get; set; }
        public string BestiaryPath { get; set; } = "";
        public string BestiaryBytesBase64 { get; set; } = "";
        public int BestiaryRowSize { get; set; }
        public int BestiaryToggleOffset { get; set; }

        public List<SnapshotRow> Rows { get; set; } = new();
        public List<string> EnvFiles { get; set; } = new();
        public List<string> AffFiles { get; set; } = new();

        // 画面增强三项：客户端磁盘实际状态
        public bool Minimap { get; set; }
        public string MinimapColor { get; set; } = "purple";
        public bool MinimapNeedsRepair { get; set; }
        public bool Fog { get; set; }
        public bool ViewOn { get; set; }
        public int ViewMult { get; set; } = 3;
        public double ViewRaw { get; set; } = 3;

        public string WrittenAt { get; set; } = "";
    }

    public sealed class SnapshotRow
    {
        public int Row { get; set; }
        public string Name { get; set; } = "";
        public string MonsterId { get; set; } = "";
        public bool Shown { get; set; }
        public long MvKey { get; set; }
        public string IconBase { get; set; } = "";
        public string BeastType { get; set; } = "normal";
        public string Use { get; set; } = "";
        public string NameEn { get; set; } = "";
    }

    /// <summary>
    /// 客户端轻量指纹。只读文件元数据 + PE 版本资源 + WeGame 构建号，
    /// 全流程不打开 _.index.bin 内容（实测约 5~6 ms），轻量态调用安全。
    /// </summary>
    public sealed class ClientStamp
    {
        public bool HasIndex { get; set; }
        public long IndexLength { get; set; }
        public long IndexWriteUtcTicks { get; set; }

        public bool HasExe { get; set; }
        public long ExeLength { get; set; }
        public long ExeWriteUtcTicks { get; set; }
        /// <summary>exe 的 PE 版本（3.30.0.119）；读不到时为空串。</summary>
        public string ClientVersion { get; set; } = "";
        /// <summary>渠道构建号（WeGame 的 rail_game_build_info.dat，如 prd_3.3000.23.0）；非 WeGame 为空。</summary>
        public string ChannelBuild { get; set; } = "";

        /// <summary>exe 最后写入时间的本地时间文本，供提示文案使用。
        /// 注意 ticks 来自 FileInfo.LastWriteTimeUtc.Ticks（DateTime 刻度，公元 1 年起），
        /// 不是 FILETIME（1601 年起），不能走 DateTime.FromFileTimeUtc。</summary>
        public string ExeTimeText => ExeWriteUtcTicks == 0
            ? ""
            : new DateTime(ExeWriteUtcTicks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm");

        /// <summary>「3.30.0.119（2026-12-12 14:03）」这类可读描述，缺字段时退化为可用部分。</summary>
        public string Describe()
        {
            string v = string.IsNullOrEmpty(ClientVersion) ? "未知版本" : ClientVersion;
            string t = ExeTimeText;
            return string.IsNullOrEmpty(t) ? v : $"{v}（{t}）";
        }
    }

    /// <summary>「索引为什么要重建」的归因。</summary>
    public enum ClientChangeKind
    {
        /// <summary>没有可比对的快照（首次运行 / 快照被删除 / 手动重新检测）。</summary>
        None,
        /// <summary>索引戳与客户端版本都没变，快照可用。</summary>
        Unchanged,
        /// <summary>索引变了但客户端版本没变：本工具写回、补丁或其它工具改动。</summary>
        ToolWrite,
        /// <summary>客户端版本变了：游戏更新。</summary>
        GameUpdated,
        /// <summary>索引变了，但快照没记录客户端版本，无法归因（旧快照）。</summary>
        Unknown,
    }

    /// <summary>快照与当前客户端的差异判定结果。</summary>
    public sealed class ClientChange
    {
        public ClientChangeKind Kind { get; set; } = ClientChangeKind.None;
        /// <summary>快照记录时的客户端版本（可能为空）。</summary>
        public string OldVersion { get; set; } = "";
        /// <summary>当前客户端版本。</summary>
        public string NewVersion { get; set; } = "";
        /// <summary>当前渠道构建号（WeGame）。</summary>
        public string ChannelBuild { get; set; } = "";
        /// <summary>给用户看的说明；Kind 为 Unchanged / None 时为空。</summary>
        public string Detail { get; set; } = "";

        public bool IsGameUpdated => Kind == ClientChangeKind.GameUpdated;
        public bool NeedsNotice => Kind == ClientChangeKind.GameUpdated || Kind == ClientChangeKind.Unknown;
    }

    /// <summary>启动快照在 exilekit_manifest.json 里的读写。保留文件里已有的 features 等节点。</summary>
    public static class StartupSnapshotStore
    {
        static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };

        /// <summary>客户端可执行文件候选名（国服 / 国际服 / Steam / EGS）。</summary>
        static readonly string[] ExeNames =
        {
            "PathOfExile_x64.exe", "PathOfExile.exe", "PathOfExileSteam.exe", "PathOfExileEGS.exe",
        };

        public static string ManifestPath(string gameDir) =>
            Path.Combine(gameDir, "__POE_Tools_Backup", GameSession.ExileKitManifestFileName);

        /// <summary>采集当前客户端的轻量指纹（不读 index 内容）。任何异常都退化为「字段缺失」。</summary>
        public static ClientStamp ReadClientStamp(string gameDir)
        {
            var st = new ClientStamp();
            if (string.IsNullOrWhiteSpace(gameDir)) return st;

            try
            {
                var fi = new FileInfo(Path.Combine(gameDir, "Bundles2", "_.index.bin"));
                if (fi.Exists)
                {
                    st.HasIndex = true;
                    st.IndexLength = fi.Length;
                    st.IndexWriteUtcTicks = fi.LastWriteTimeUtc.Ticks;
                }
            }
            catch { }

            foreach (var name in ExeNames)
            {
                try
                {
                    var fi = new FileInfo(Path.Combine(gameDir, name));
                    if (!fi.Exists) continue;
                    st.HasExe = true;
                    st.ExeLength = fi.Length;
                    st.ExeWriteUtcTicks = fi.LastWriteTimeUtc.Ticks;
                    try { st.ClientVersion = FileVersionInfo.GetVersionInfo(fi.FullName).FileVersion ?? ""; }
                    catch { }
                    break;
                }
                catch { }
            }

            // 渠道构建号：WeGame 安装/更新后写 rail_files/rail_game_build_info.dat（几十字节），
            // 只是给用户看的旁证，读失败不影响任何判定。
            try
            {
                string p = Path.Combine(gameDir, "rail_files", "rail_game_build_info.dat");
                if (File.Exists(p))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(p));
                    if (doc.RootElement.TryGetProperty("version_name", out var v) &&
                        v.ValueKind == JsonValueKind.String)
                        st.ChannelBuild = v.GetString() ?? "";
                }
            }
            catch { }

            return st;
        }

        /// <summary>把当前客户端的轻量指纹写进快照（index 戳 + 客户端版本）。</summary>
        public static void Stamp(string gameDir, StartupSnapshot s)
        {
            var st = ReadClientStamp(gameDir);
            if (st.HasIndex)
            {
                s.IndexLength = st.IndexLength;
                s.IndexWriteUtcTicks = st.IndexWriteUtcTicks;
            }
            if (st.HasExe)
            {
                s.ClientVersion = st.ClientVersion;
                s.ExeLength = st.ExeLength;
                s.ExeWriteUtcTicks = st.ExeWriteUtcTicks;
            }
        }

        /// <summary>索引戳是否与快照一致（只比元数据，不读内容）。</summary>
        public static bool IndexStampMatches(ClientStamp now, StartupSnapshot s)
            => now != null && now.HasIndex && now.IndexLength == s.IndexLength &&
               now.IndexWriteUtcTicks == s.IndexWriteUtcTicks;

        /// <summary>
        /// 归因：索引为什么和快照不一致。
        /// exe 版本变了 = 游戏更新；exe 没变而索引变了 = 工具/补丁写回。
        /// 这个区分让「本工具写回」不再被误报成「游戏更新」，也避免每次写回都打扰用户。
        /// </summary>
        public static ClientChange Classify(StartupSnapshot s, ClientStamp now)
        {
            var c = new ClientChange
            {
                NewVersion = now?.ClientVersion ?? "",
                OldVersion = s?.ClientVersion ?? "",
                ChannelBuild = now?.ChannelBuild ?? "",
            };
            if (s == null || now == null) { c.Kind = ClientChangeKind.None; return c; }

            bool indexSame = IndexStampMatches(now, s);
            bool hasOldExe = s.ExeWriteUtcTicks != 0;
            bool exeSame = hasOldExe && now.HasExe &&
                           now.ExeLength == s.ExeLength &&
                           now.ExeWriteUtcTicks == s.ExeWriteUtcTicks &&
                           string.Equals(now.ClientVersion ?? "", s.ClientVersion ?? "",
                                         StringComparison.OrdinalIgnoreCase);

            if (!hasOldExe)
            {
                // 早期快照没有版本字段：只能判断索引变没变，无法归因。
                if (indexSame) { c.Kind = ClientChangeKind.Unchanged; return c; }
                c.Kind = ClientChangeKind.Unknown;
                c.Detail = "启动快照未记录客户端版本，无法判断这次变化是游戏更新还是本工具写回。";
                return c;
            }

            if (!exeSame)
            {
                c.Kind = ClientChangeKind.GameUpdated;
                string from = string.IsNullOrEmpty(c.OldVersion) ? "旧版本" : c.OldVersion;
                string to = string.IsNullOrEmpty(now.ClientVersion) ? "未知版本" : now.ClientVersion;
                c.Detail = $"客户端已从 {from} 更新到 {to}（exe {now.ExeTimeText}）。" +
                           "游戏更新会覆盖已打的补丁，原版备份也不再适用于新客户端。";
                return c;
            }

            if (!indexSame)
            {
                c.Kind = ClientChangeKind.ToolWrite;
                c.Detail = "客户端索引在快照之后有变化，但客户端版本未变（本工具写回或其它工具改动）。";
                return c;
            }

            c.Kind = ClientChangeKind.Unchanged;
            return c;
        }

        /// <summary>读取并校验快照。任何异常/字段缺失/客户端已变化都返回 null，调用方回退到完整加载。</summary>
        public static StartupSnapshot TryLoad(string manifestPath, string gameDir)
            => TryLoad(manifestPath, gameDir, out _);

        /// <summary>同上，额外输出与当前客户端的差异归因；返回 null 时归因同样有效，供 UI 提示使用。</summary>
        public static StartupSnapshot TryLoad(string manifestPath, string gameDir, out ClientChange change)
        {
            change = new ClientChange { Kind = ClientChangeKind.None };
            try
            {
                if (string.IsNullOrEmpty(manifestPath) || !File.Exists(manifestPath)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                if (!doc.RootElement.TryGetProperty("snapshot", out var node) ||
                    node.ValueKind != JsonValueKind.Object) return null;
                var s = node.Deserialize<StartupSnapshot>(JsonOpts);
                if (s == null || s.Version < StartupSnapshot.CurrentVersion) return null;
                // 目录比较必须归一化：config.ini 存的是正斜杠路径，扫描器/文件夹选择器给的是反斜杠，
                // 直接比字符串会让快照永远失配、每次启动都退回 5 秒完整解析。
                if (!string.Equals(Utils.TextFormat.NormalizeDir(s.GameDir), Utils.TextFormat.NormalizeDir(gameDir),
                        StringComparison.OrdinalIgnoreCase)) return null;
                if (s.Rows == null || s.Rows.Count == 0) return null;
                if (string.IsNullOrEmpty(s.BestiaryPath) || string.IsNullOrEmpty(s.BestiaryBytesBase64)) return null;
                if (s.BestiaryRowSize <= 0 || s.BestiaryToggleOffset < 0) return null;

                var now = ReadClientStamp(gameDir);
                change = Classify(s, now);
                if (!IndexStampMatches(now, s)) return null;
                return s;
            }
            catch { return null; }
        }

        /// <summary>把快照合并写回补丁清单，保留 features / indexHash / writtenAt 等既有节点。</summary>
        public static void Write(string manifestPath, StartupSnapshot s)
        {
            JsonObject root;
            try
            {
                root = File.Exists(manifestPath)
                    ? JsonNode.Parse(File.ReadAllText(manifestPath)) as JsonObject ?? new JsonObject()
                    : new JsonObject();
            }
            catch { root = new JsonObject(); }

            root["version"] = StartupSnapshot.CurrentVersion;
            root["snapshot"] = JsonSerializer.SerializeToNode(s, JsonOpts);
            Directory.CreateDirectory(Path.GetDirectoryName(manifestPath));
            string tmp = manifestPath + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));
            File.Move(tmp, manifestPath, overwrite: true);
        }

        /// <summary>只移除快照节点（保留性能补丁清单），用于强制重新检测。</summary>
        public static void Remove(string manifestPath)
        {
            try
            {
                if (!File.Exists(manifestPath)) return;
                var root = JsonNode.Parse(File.ReadAllText(manifestPath)) as JsonObject;
                if (root == null || !root.Remove("snapshot")) return;
                string tmp = manifestPath + ".tmp";
                File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                    new UTF8Encoding(false));
                File.Move(tmp, manifestPath, overwrite: true);
            }
            catch { }
        }
    }
}
