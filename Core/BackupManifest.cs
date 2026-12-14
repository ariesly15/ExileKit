using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ExileKit.Core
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

        // ---------- 客户端版本基线：判断「这份备份是否仍适用于当前客户端」 ----------
        // 不能用 index 戳做这个判断：打补丁本身就会重写 index。补丁不碰 exe，
        // 所以只有 exe 版本（或 exe 文件本身）变了才说明游戏更新过、备份作废。
        /// <summary>备份建立时的客户端 exe 版本（如 3.30.0.119）；旧备份为空。</summary>
        public string ClientVersion { get; set; } = "";
        public long ExeLength { get; set; }
        public long ExeWriteUtcTicks { get; set; }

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

        /// <summary>把当前客户端版本写进备份清单。只在首次建立备份时调用——
        /// 旧备份不能补记，否则等于把「旧版原版」标成新版，反而放行危险还原。</summary>
        public void StampClient(ClientStamp now)
        {
            if (now == null || !now.HasExe) return;
            ClientVersion = now.ClientVersion ?? "";
            ExeLength = now.ExeLength;
            ExeWriteUtcTicks = now.ExeWriteUtcTicks;
        }

        /// <summary>
        /// 这份备份是否仍适用于当前客户端。
        /// true = 适用；false = 已失效（建立之后游戏更新过，覆盖回去会损坏客户端）；
        /// null = 无法判定（旧备份没有版本记录，按时间也推不出结论）。
        /// </summary>
        public bool? MatchesClient(ClientStamp now, out string reason)
        {
            reason = "";
            if (now == null || !now.HasExe)
            {
                reason = "当前目录下找不到客户端可执行文件，无法确认备份版本。";
                return null;
            }

            // 1) 备份时记了 exe 戳：精确比对。补丁只改 bundle 与 index，不改 exe，
            //    所以 exe 一致即说明客户端未被更新过。
            if (ExeWriteUtcTicks != 0)
            {
                bool same = ExeWriteUtcTicks == now.ExeWriteUtcTicks && ExeLength == now.ExeLength;
                if (same && !string.IsNullOrEmpty(ClientVersion))
                    same = string.Equals(ClientVersion, now.ClientVersion ?? "", StringComparison.OrdinalIgnoreCase);

                if (same) return true;
                string old = string.IsNullOrEmpty(ClientVersion) ? "旧版本" : ClientVersion;
                reason = $"原版备份建立于客户端 {old}，当前客户端为 {now.Describe()}。";
                return false;
            }

            // 2) 旧备份（无版本字段）：用「exe 是否在备份建立之后被替换」推断。
            //    同上，补丁写回不碰 exe，因此 exe 修改时间晚于备份创建时间 ⇔ 之后游戏更新过。
            if (!string.IsNullOrEmpty(Created) &&
                DateTime.TryParse(Created, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            {
                long createdUtc = t.ToUniversalTime().Ticks;
                if (now.ExeWriteUtcTicks > createdUtc)
                {
                    reason = $"原版备份建立于 {Created}，此后客户端已被更新（当前 {now.Describe()}）。";
                    return false;
                }
                // exe 早于备份创建时间 = 备份建立之后 exe 没被替换过 = 客户端没更新过。
                // 旧备份缺版本字段时这就是可用的结论，不能一律判成「无法判定」——
                // 否则升级到本版本之前建立的备份会全部失去还原能力。
                reason = $"备份未记录客户端版本；按 exe 修改时间（{now.ExeTimeText}）早于备份创建时间（{Created}）推断为适用。";
                return true;
            }

            reason = "备份未记录客户端版本，无法确认是否适用于当前客户端。";
            return null;
        }

        public void Add(string rel, long size)
        {
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            if (string.IsNullOrEmpty(Created)) Created = now;
            Entries.Add(new BackupEntry { Rel = rel.Replace('\\', '/'), Size = size, Time = now });
        }

        public long TotalSize => Entries.Sum(e => e.Size);
    }
}
