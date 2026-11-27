using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace RedBeastTool.Core
{
    /// <summary>原版备份清单：记录「游戏目录下 __POE_Tools_Backup」里保存了哪些原始文件。
    /// 备份策略——只存原版、只存一份：同一文件首次被打补丁前复制一次，之后无论改多少次都不再覆盖，
    /// 因此任何时候还原都会回到最初的原始状态。</summary>
    public sealed class BackupManifest
    {
        public const string FileName = "_backup_manifest.json";

        public string Created { get; set; } = "";
        /// <summary>备份采集时客户端 _.index.bin 的 SHA256，用于识别游戏更新。
        /// 当前索引指纹不匹配时拒绝还原，避免用旧版原版污染新版客户端。</summary>
        public string IndexHash { get; set; } = "";
        public List<BackupEntry> Entries { get; set; } = [];

        public sealed class BackupEntry
        {
            /// <summary>相对游戏目录的路径（统一用 / 分隔）。</summary>
            public string Rel { get; set; } = "";
            public long Size { get; set; }
            public string Time { get; set; } = "";
        }

        public static string PathOf(string backupRoot) => Path.Combine(backupRoot, FileName);

        public static BackupManifest Load(string backupRoot)
        {
            try
            {
                string p = PathOf(backupRoot);
                if (!File.Exists(p)) return new BackupManifest();
                return JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(p)) ?? new BackupManifest();
            }
            catch { return new BackupManifest(); }
        }

        public void Save(string backupRoot)
        {
            Directory.CreateDirectory(backupRoot);
            File.WriteAllText(PathOf(backupRoot),
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }

        public bool Has(string rel) =>
            Entries.Any(e => string.Equals(e.Rel, rel, StringComparison.OrdinalIgnoreCase));

        public void Add(string rel, long size)
        {
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            if (string.IsNullOrEmpty(Created)) Created = now;
            Entries.Add(new BackupEntry { Rel = rel.Replace('\\', '/'), Size = size, Time = now });
        }

        public long TotalSize => Entries.Sum(e => e.Size);
    }
}
