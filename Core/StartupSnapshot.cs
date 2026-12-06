using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace RedBeastTool.Core
{
    /// <summary>
    /// 启动快照：把「画面增强三项状态 + 魔物清单 + 环境文件表」持久化到补丁清单里。
    /// 命中时启动完全不读取客户端文件（只读 _.index.bin 的元数据做失效判定），
    /// 既不解析 300 万条索引，也不启动状态检测子进程。
    /// 只有用户点「应用 / 还原 / 重新检测」时才按需加载完整索引。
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

    /// <summary>启动快照在 exilekit_manifest.json 里的读写。保留文件里已有的 features 等节点。</summary>
    public static class StartupSnapshotStore
    {
        static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };

        public static string ManifestPath(string gameDir) =>
            Path.Combine(gameDir, "__POE_Tools_Backup", GameSession.ExileKitManifestFileName);

        /// <summary>读取并校验快照。任何异常/字段缺失/客户端已变化都返回 null，调用方回退到完整加载。</summary>
        public static StartupSnapshot TryLoad(string manifestPath, string gameDir)
        {
            try
            {
                if (string.IsNullOrEmpty(manifestPath) || !File.Exists(manifestPath)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                if (!doc.RootElement.TryGetProperty("snapshot", out var node) ||
                    node.ValueKind != JsonValueKind.Object) return null;
                var s = node.Deserialize<StartupSnapshot>(JsonOpts);
                if (s == null || s.Version < StartupSnapshot.CurrentVersion) return null;
                if (!string.Equals(s.GameDir ?? "", gameDir ?? "", StringComparison.OrdinalIgnoreCase)) return null;
                if (s.Rows == null || s.Rows.Count == 0) return null;
                if (string.IsNullOrEmpty(s.BestiaryPath) || string.IsNullOrEmpty(s.BestiaryBytesBase64)) return null;
                if (s.BestiaryRowSize <= 0 || s.BestiaryToggleOffset < 0) return null;
                if (!IndexStampMatches(gameDir, s)) return null;
                return s;
            }
            catch { return null; }
        }

        static bool IndexStampMatches(string gameDir, StartupSnapshot s)
        {
            try
            {
                var fi = new FileInfo(Path.Combine(gameDir, "Bundles2", "_.index.bin"));
                return fi.Exists && fi.Length == s.IndexLength &&
                       fi.LastWriteTimeUtc.Ticks == s.IndexWriteUtcTicks;
            }
            catch { return false; }
        }

        /// <summary>采集当前 index 文件的轻量指纹（只读元数据，不读内容）。</summary>
        public static void Stamp(string gameDir, StartupSnapshot s)
        {
            try
            {
                var fi = new FileInfo(Path.Combine(gameDir, "Bundles2", "_.index.bin"));
                if (!fi.Exists) return;
                s.IndexLength = fi.Length;
                s.IndexWriteUtcTicks = fi.LastWriteTimeUtc.Ticks;
            }
            catch { }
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
