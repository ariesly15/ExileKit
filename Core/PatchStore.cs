using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace RedBeastTool.Core
{
    /// <summary>补丁纯净存档：记录本工具打过补丁的文件的原始内容，
    /// 用于「还原到纯净客户端」与「与纯净客户端比较」预览。存 exe 同目录 patchstore.json。</summary>
    public sealed class PatchStore
    {
        public string GameDir = "";
        public Dictionary<string, string> Files = [];   // 小写路径 -> 纯净内容 base64
        public Dictionary<string, string> States = [];  // featureId -> on/off（最近一次应用后的状态）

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

        public void Save()
        {
            try
            {
                File.WriteAllText(StorePath, JsonSerializer.Serialize(this,
                    new JsonSerializerOptions { WriteIndented = false }));
            }
            catch { /* 存档失败只影响预览与还原，不打断写回 */ }
        }

        public bool IsForGame(string dir) =>
            string.Equals(GameDir ?? "", dir ?? "", StringComparison.OrdinalIgnoreCase);

        public void SetGame(string dir) => GameDir = dir ?? "";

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
