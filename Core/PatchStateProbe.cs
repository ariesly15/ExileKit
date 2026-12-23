#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ExileKit.Core
{
    /// <summary>启动期补丁状态检测的结果。由独立子进程计算后序列化回主进程，
    /// 主进程因此不必在自身堆上展开 1466 个 env 文件与 GB 级解压缓存。</summary>
    public sealed class PatchStateResult
    {
        public bool Ok { get; set; }
        public string Error { get; set; } = "";
        public string Fingerprint { get; set; } = "";
        public bool PathsAvailable { get; set; }
        public List<string> EnvFiles { get; set; } = new();
        public List<string> AffFiles { get; set; } = new();
        public bool Minimap { get; set; }
        public bool Fog { get; set; }
        public bool ViewOn { get; set; }
        public bool NeedsMinimapRepair { get; set; }
        public double ViewRaw { get; set; } = 3;
        public int ViewMult { get; set; } = 3;
        public string MinimapColor { get; set; } = "purple";
        public List<string> Warnings { get; set; } = new();
        public int ElapsedMs { get; set; }
    }

    public static class PatchStateProbe
    {
        public const string Arg = "--detect";

        /// <summary>子进程入口：只构造索引并做状态检测，不建窗口、不建 Rows。
        /// 结果写 JSON 后进程立即退出，全部内存随进程销毁归还 OS。</summary>
        public static PatchStateResult Run(string gameDir, string cfgMinimapColor)
        {
            var r = new PatchStateResult { MinimapColor = cfgMinimapColor ?? "purple" };
            var sw = Stopwatch.StartNew();
            try
            {
                string indexPath = Path.Combine(gameDir, "Bundles2", "_.index.bin");
                using (var sha = SHA256.Create())
                using (var fs = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    r.Fingerprint = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();

                Oodle.Load(Oodle.FindDll());
                var oodle = new Oodle();
                var index = new BundleIndex(File.ReadAllBytes(indexPath), gameDir, oodle);
                r.PathsAvailable = index.HasPaths;
                if (index.HasPaths)
                {
                    // 五个模式合成一次索引扫描：原来 5 次全量遍历 300 万条记录（每次约 1s）。
                    var queries = new List<PathQuery>
                    {
                        new("env", Patches.PatEnv),
                        new("aff", Patches.PatAffliction),
                        new("miniVis", Patches.PatMinimapVis),
                        new("miniBlend", Patches.PatMinimapBlend),
                        new("ot", Patches.PatCharacterOt),
                    };
                    index.ScanPaths(queries);
                    r.EnvFiles = index.ToGroupedPaths(queries[0].Matches);
                    r.AffFiles = index.ToGroupedPaths(queries[1].Matches);
                    DetectStates(index, oodle, r,
                        index.ToGroupedPaths(queries[2].Matches),
                        index.ToGroupedPaths(queries[3].Matches),
                        index.ToGroupedPaths(queries[4].Matches));
                }
                r.Ok = true;
            }
            catch (Exception ex)
            {
                r.Ok = false;
                r.Error = ex.GetType().Name + ": " + ex.Message;
            }
            sw.Stop();
            r.ElapsedMs = (int)sw.ElapsedMilliseconds;
            return r;
        }

        static void DetectStates(BundleIndex index, Oodle oodle, PatchStateResult r,
            List<string> miniVis, List<string> miniBlend, List<string> ot)
        {
            var mini = Patches.Find(Patches.All(3), Patches.IdMinimap);
            // Patches.All(3) 里 minimap 恒存在、Marker 恒非空；这里判空只是让可空分析通过，
            // Marker 缺失时退化成只看 res_color 判定（原来会 NRE）
            string? miniMarker = mini?.Marker;
            foreach (var p in miniVis)
            {
                var (text, _, _) = Patches.DecodeAuto(index.Extract(p, oodle));
                if (Patches.NeedsMinimapRepair(text)) r.NeedsMinimapRepair = true;
                if ((miniMarker != null && Regex.IsMatch(text, miniMarker)) ||
                    !Regex.IsMatch(text, @"res_color\s*=\s*float4\(\s*0\.0f\s*,\s*0\.0f\s*,\s*0\.0f"))
                { r.Minimap = true; break; }
            }
            foreach (var p in miniBlend)
            {
                var (text, _, _) = Patches.DecodeAuto(index.Extract(p, oodle));
                var c = Patches.DetectMinimapColor(text);
                if (c != null) { r.MinimapColor = c; break; }
            }
            if (ot.Count > 0)
            {
                var (text, _, _) = Patches.DecodeAuto(index.Extract(ot[0], oodle));
                r.ViewOn = Regex.IsMatch(text, @"CreateCameraZoomNode\(");
                var m = Regex.Match(text,
                    @"CreateCameraZoomNode\(\s*[^,)]+\s*,\s*[^,)]+\s*,\s*([0-9.]+)f\s*\)");
                if (m.Success && double.TryParse(m.Groups[1].Value,
                        NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                {
                    r.ViewRaw = d;
                    r.ViewMult = (int)Math.Round(d);
                }
            }
            if (r.EnvFiles.Count > 0)
            {
                int fogLeft = 0;
                foreach (var p in r.EnvFiles)
                {
                    if (p.Replace('\\', '/').Contains("/hideouts/")) continue;
                    string text;
                    try { (text, _, _) = Patches.DecodeAuto(index.Extract(p, oodle, true)); }
                    catch { continue; }
                    if (Patches.HasFogJsonKeys(text)) fogLeft++;
                }
                r.Fog = fogLeft == 0 && r.EnvFiles.Count > 0;
                if (fogLeft > 0)
                    r.Warnings.Add($"去雾检测 · 仍有雾效的 env 文件 {fogLeft} 个");
            }
        }

        public static void WriteResult(string path, PatchStateResult r)
        {
            // 无 BOM：主进程用 File.ReadAllText 读回后直接交给 JsonSerializer，带 BOM 会解析失败。
            try { File.WriteAllText(path, JsonSerializer.Serialize(r), new UTF8Encoding(false)); }
            catch { r.Ok = false; }   // 写失败必须让父进程知道本次检测未成功
        }
    }
}
