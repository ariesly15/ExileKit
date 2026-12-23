using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using ExileKit.Utils;

namespace ExileKit.Core
{
    /// <summary>扫描到的一个客户端候选目录。Source 是展示用的来源标签。</summary>
    public sealed class ClientPathCandidate
    {
        public string Path { get; init; } = "";
        public string Source { get; init; } = "";
        public string Version { get; init; } = "";
        public bool IsCurrent { get; set; }

        public string DisplayPath => TextFormat.ShortPath(Path);
        public string DisplayVersion => string.IsNullOrEmpty(Version) ? "版本未知" : Version;
    }

    /// <summary>
    /// 启动时的只读客户端路径探测：注册表 / Steam VDF+ACF / WeGame 目录 / 国际服默认目录。
    /// 所有候选都必须通过 Bundles2\\_.index.bin 校验，避免注册表里的过期安装项。
    /// </summary>
    public static class ClientPathScanner
    {
        const int ScanTimeoutMs = 2500;
        const string SteamAppId = "238960";

        static readonly string[] SkipRoots =
        {
            "Windows", "ProgramData", "AppData", "$Recycle.Bin", "System Volume Information",
            "node_modules", ".git", "Recovery", "OneDriveTemp",
        };

        public static async Task<List<ClientPathCandidate>> ScanAsync(string currentPath = null, CancellationToken ct = default)
        {
            var sw = Stopwatch.StartNew();
            // 超时必须取消底层扫描任务：否则 WaitAsync 只让 await 侧返回，
            // 盘符枚举继续在后台跑，反复点「重新检测」会不断叠加。
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(ScanTimeoutMs);
            var scanCt = timeoutCts.Token;
            var tasks = new[]
            {
                Task.Run(() => Safe("Steam", ScanSteam, scanCt), scanCt),
                Task.Run(() => Safe("WeGame", ScanWeGame, scanCt), scanCt),
                Task.Run(() => Safe("Uninstall", ScanUninstall, scanCt), scanCt),
                Task.Run(() => Safe("Standalone", ScanStandalone, scanCt), scanCt),
                Task.Run(() => Safe("DriveRoots", ScanDriveRoots, scanCt), scanCt),
            };

            try { await Task.WhenAll(tasks).WaitAsync(scanCt); }
            catch (TimeoutException) { Log.Warn($"客户端路径扫描超时（{ScanTimeoutMs}ms），使用已完成的结果"); }
            catch (OperationCanceledException) { }

            var raw = new List<ClientPathCandidate>();
            if (!string.IsNullOrWhiteSpace(currentPath))
                raw.Add(new ClientPathCandidate { Path = currentPath, Source = "当前配置", IsCurrent = true });
            foreach (var t in tasks)
                if (t.IsCompletedSuccessfully) raw.AddRange(t.Result);

            var result = new List<ClientPathCandidate>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in raw.OrderByDescending(x => x.IsCurrent))
            {
                if (string.IsNullOrWhiteSpace(c.Path)) continue;
                // 先解析到真正的客户端目录再去重：父目录候选（如 D:\WeGameApps）
                // 与直接指向游戏的候选会解析成同一个路径。
                string valid = TextFormat.ResolveGameDir(c.Path);
                if (valid == null) continue;
                if (IsPoe2(valid)) continue; // ExileKit 只处理 PoE1 的索引结构
                string key = Normalize(valid);
                if (!seen.Add(key)) continue;
                result.Add(new ClientPathCandidate
                {
                    Path = key,
                    Source = GuessSource(valid, c.Source),
                    Version = ReadVersion(valid),
                    IsCurrent = c.IsCurrent || string.Equals(key, Normalize(currentPath), StringComparison.OrdinalIgnoreCase),
                });
            }

            // 当前配置永远在最前；其余按 国服 → Steam → 国际服 → 本地 排序
            result = result.OrderByDescending(x => x.IsCurrent).ThenBy(x => SourceOrder(x.Source)).ToList();
            sw.Stop();
            Log.Info($"客户端路径扫描完成 · {result.Count} 个候选 · {sw.Elapsed.TotalMilliseconds:0}ms");
            return result;
        }

        static List<ClientPathCandidate> Safe(string name, Func<List<ClientPathCandidate>> scan, CancellationToken ct)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                return scan();
            }
            catch (Exception ex) { Log.Warn($"客户端路径扫描[{name}]失败：" + ex.Message); return []; }
        }

        static string Normalize(string path)
        {
            string p = (path ?? "").Replace('/', '\\').TrimEnd('\\', ' ');
            try { return Path.GetFullPath(p).TrimEnd('\\', '/'); }
            catch { return p; }
        }

        static bool IsPoe2(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string p = path.ToLowerInvariant();
            return p.Contains("降临") || p.Contains("path of exile 2") || p.Contains("poe2");
        }

        static int SourceOrder(string source)
        {
            if (source.Contains("当前")) return 0;
            if (source.Contains("WeGame")) return 1;
            if (source.Contains("Steam")) return 2;
            if (source.Contains("独立")) return 3;
            return 4;
        }

        static string GuessSource(string path, string detected)
        {
            string p = path.ToLowerInvariant();
            if (p.Contains("wegame")) return "国服 · WeGame";
            if (p.Contains("steam")) return "国际服 · Steam";
            if (detected.Contains("Steam")) return "国际服 · Steam";
            if (detected.Contains("WeGame")) return "国服 · WeGame";
            if (detected.Contains("Standalone")) return "国际服 · 独立客户端";
            return "本地客户端";
        }

        static string ReadVersion(string dir)
        {
            try
            {
                foreach (string exe in new[] { "PathOfExile.exe", "PathOfExile_x64.exe" })
                {
                    string full = Path.Combine(dir, exe);
                    if (!File.Exists(full)) continue;
                    var v = FileVersionInfo.GetVersionInfo(full).FileVersion;
                    if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
                }
            }
            catch { }
            return "";
        }

        // ---------- 各数据源 ----------

        static List<ClientPathCandidate> ScanSteam()
        {
            var result = new List<ClientPathCandidate>();
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in ReadRegistryValues([
                @"HKEY_CURRENT_USER\Software\Valve\Steam",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam",
            ], ["SteamPath", "InstallPath"]))
                roots.Add(root);

            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrEmpty(pf86)) roots.Add(Path.Combine(pf86, "Steam"));

            foreach (string root in roots)
            {
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
                // 默认库
                AddSteamLibrary(result, root);
                // 其它库
                string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(vdf)) continue;
                string text = File.ReadAllText(vdf);
                foreach (Match m in Regex.Matches(text, "\"path\"\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase))
                {
                    string lib = m.Groups[1].Value.Replace("\\\\", "\\");
                    if (!string.IsNullOrWhiteSpace(lib)) AddSteamLibrary(result, lib);
                }
            }
            return result;
        }

        static void AddSteamLibrary(List<ClientPathCandidate> result, string lib)
        {
            string manifest = Path.Combine(lib, "steamapps", "appmanifest_" + SteamAppId + ".acf");
            if (!File.Exists(manifest)) return;
            string text = File.ReadAllText(manifest);
            var m = Regex.Match(text, "\"installdir\"\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
            if (!m.Success) return;
            result.Add(new ClientPathCandidate
            {
                Path = Path.Combine(lib, "steamapps", "common", m.Groups[1].Value),
                Source = "Steam",
            });
        }

        static List<ClientPathCandidate> ScanWeGame()
        {
            var result = new List<ClientPathCandidate>();
            foreach (string p in ReadRegistryValues([
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Tencent\WeGame\Games",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Tencent\WeGame\Games",
            ], ["InstallDir", "install_dir", "Path"], recurse: true))
                result.Add(new ClientPathCandidate { Path = p, Source = "WeGame" });
            return result;
        }

        static List<ClientPathCandidate> ScanUninstall()
        {
            var result = new List<ClientPathCandidate>();
            foreach (string hive in new[]
            {
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
                @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            })
            {
                try
                {
                    using var key = OpenRegistryKey(hive);
                    if (key == null) continue;
                    foreach (string sub in key.GetSubKeyNames())
                    {
                        try
                        {
                            using var app = key.OpenSubKey(sub);
                            if (app == null) continue;
                            string name = app.GetValue("DisplayName") as string ?? "";
                            // 排除 PoE2：ExileKit 的索引/补丁结构只针对 PoE1
                            if (name.Contains("降临") || name.Contains("Path of Exile 2")) continue;
                            if (!name.Contains("Path of Exile") && !name.Contains("流放之路") &&
                                !name.Contains("Grinding Gear")) continue;
                            string loc = app.GetValue("InstallLocation") as string ?? "";
                            if (!string.IsNullOrWhiteSpace(loc))
                                result.Add(new ClientPathCandidate { Path = loc, Source = "已安装程序" });
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return result;
        }

        static RegistryKey OpenRegistryKey(string full)
        {
            int cut = full.IndexOf('\\');
            string rootName = full.Substring(0, cut);
            string sub = full.Substring(cut + 1);
            RegistryKey root = rootName switch
            {
                "HKEY_CURRENT_USER" => Registry.CurrentUser,
                "HKEY_LOCAL_MACHINE" => Registry.LocalMachine,
                _ => null,
            };
            return root?.OpenSubKey(sub);
        }

        static List<ClientPathCandidate> ScanStandalone()
        {
            var result = new List<ClientPathCandidate>();
            foreach (string pf in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            })
            {
                if (string.IsNullOrEmpty(pf)) continue;
                result.Add(new ClientPathCandidate { Path = Path.Combine(pf, "Grinding Gear Games", "Path of Exile"), Source = "Standalone" });
                result.Add(new ClientPathCandidate { Path = Path.Combine(pf, "Grinding Gear Games"), Source = "Standalone" });
            }
            return result;
        }

        static List<ClientPathCandidate> ScanDriveRoots()
        {
            var result = new List<ClientPathCandidate>();
            foreach (string drive in Directory.GetLogicalDrives())
            {
                string root;
                try { root = Path.GetPathRoot(drive) ?? drive; }
                catch { continue; }
                if (!Directory.Exists(root)) continue;

                var probes = new List<string>();
                // 盘符一层（覆盖 WeGameApps / Steam / Games 这类目录的直属子项）
                try { probes.AddRange(Directory.GetDirectories(root)); } catch { }
                // WeGame / Steam 常见落地位置再下一层
                foreach (string name in new[] { "WeGameApps", "WeGame", "Games", "SteamLibrary", "Steam" })
                {
                    string candidate = Path.Combine(root, name);
                    if (!Directory.Exists(candidate)) continue;
                    try { probes.AddRange(Directory.GetDirectories(candidate)); } catch { }
                }

                foreach (string dir in probes)
                {
                    string leaf = Path.GetFileName(dir.TrimEnd('\\', '/'));
                    if (string.IsNullOrEmpty(leaf) || SkipRoots.Contains(leaf, StringComparer.OrdinalIgnoreCase)) continue;
                    result.Add(new ClientPathCandidate { Path = dir, Source = "本地目录" });
                }
            }
            return result;
        }

        static List<string> ReadRegistryValues(IEnumerable<string> keys, IEnumerable<string> names, bool recurse = false)
        {
            var values = new List<string>();
            foreach (string full in keys)
            {
                try
                {
                    using var key = OpenRegistryKey(full);
                    if (key == null) continue;
                    foreach (string name in names)
                        if (key.GetValue(name) is string s && !string.IsNullOrWhiteSpace(s)) values.Add(s);
                    if (recurse)
                    {
                        foreach (string sub in key.GetSubKeyNames())
                        {
                            using var child = key.OpenSubKey(sub);
                            if (child == null) continue;
                            foreach (string name in names)
                                if (child.GetValue(name) is string s && !string.IsNullOrWhiteSpace(s)) values.Add(s);
                        }
                    }
                }
                catch { }
            }
            return values;
        }
    }
}
