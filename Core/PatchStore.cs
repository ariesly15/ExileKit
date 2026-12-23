using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ExileKit.Core
{
    /// <summary>补丁纯净存档：记录本工具打过补丁的文件的原始内容，
    /// 用于「还原到纯净客户端」与「与纯净客户端比较」预览。存 exe 同目录 patchstore.json。</summary>
    public sealed class PatchStore
    {
        // 必须是属性：System.Text.Json 默认只序列化属性，公共字段会被静默丢弃，
        // 导致 patchstore.json 恒为 {}，重启后关单项补丁无法还原客户端。
        public string GameDir { get; set; } = "";
        /// <summary>纯净内容采集时客户端 _.index.bin 的 SHA256。游戏更新后指纹变化，
        /// 旧纯净内容必须作废，否则「还原」会把上一版客户端的文件写进新版。</summary>
        public string IndexHash { get; set; } = "";
        public Dictionary<string, string> Files { get; set; } = [];   // 小写路径 -> 纯净内容 base64
        public Dictionary<string, string> States { get; set; } = [];  // featureId -> on/off（最近一次应用后的状态）

        static string StorePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "patchstore.json");

        public static PatchStore Load()
        {
            try
            {
                if (!File.Exists(StorePath)) return new PatchStore();
                return JsonSerializer.Deserialize<PatchStore>(File.ReadAllText(StorePath)) ?? new PatchStore();
            }
            catch { return new PatchStore(); }
        }

        /// <summary>原子落盘：先写 .tmp 再 Move 覆盖。直接覆盖时中途崩溃会留下半截 JSON，
        /// Load 会吞掉解析异常退化成空存档，用户此前采集的纯净内容就永久丢了。</summary>
        public void Save()
        {
            string tmp = StorePath + ".tmp";
            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(this,
                    new JsonSerializerOptions { WriteIndented = false }));
                File.Move(tmp, StorePath, overwrite: true);
            }
            catch { /* 存档失败只影响预览与还原，不打断写回 */ }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        /// <summary>存档是否适用于当前客户端。目录相同还不够：index 指纹不一致说明游戏已更新，
        /// 旧纯净内容必须作废（旧存档没有指纹时按兼容处理，仍认目录）。</summary>
        public bool IsForGame(string dir, string indexHash = null)
        {
            if (!string.Equals(Utils.TextFormat.NormalizeDir(GameDir), Utils.TextFormat.NormalizeDir(dir),
                    StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrEmpty(IndexHash) && !string.IsNullOrEmpty(indexHash))
                return string.Equals(IndexHash, indexHash, StringComparison.OrdinalIgnoreCase);
            return true;   // 旧格式存档无指纹：兼容，写回时会补记
        }

        public void SetGame(string dir) => GameDir = dir ?? "";

        /// <summary>记录/更新客户端指纹。写回时若存档无指纹则补记首次写回前的指纹。</summary>
        public void SetIndexHash(string hash)
        {
            if (!string.IsNullOrEmpty(hash)) IndexHash = hash;
        }

        public bool TryGetPristine(string path, out byte[] bytes)
        {
            bytes = null;
            if (Files.TryGetValue(path.ToLowerInvariant(), out var b64))
            {
                try { bytes = Convert.FromBase64String(b64); return bytes != null; }
                catch { return false; }
            }
            return false;
        }

        /// <summary>记录纯净内容：只有当前没有记录时才写入（保持最初状态）。</summary>
        public void SetPristineIfAbsent(string path, byte[] content)
        {
            var key = path.ToLowerInvariant();
            if (!Files.ContainsKey(key))
                Files[key] = Convert.ToBase64String(content);
        }

        public void RemovePristine(string path) => Files.Remove(path.ToLowerInvariant());
    }
}
