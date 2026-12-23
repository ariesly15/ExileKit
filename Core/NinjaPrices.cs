#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace ExileKit.Core
{
    /// <summary>poe.ninja 返回的单只野兽行情。</summary>
    public sealed class NinjaBeastPrice
    {
        public string NameEn = "";
        public double Chaos;      // chaosValue
        public double Divine;     // divineValue
        public int Listings;      // listingCount 当前挂单数
        public int Count;         // count 采样数
    }

    /// <summary>
    /// poe.ninja 官方经济接口（国际服）。
    /// 文档：https://poe.ninja/docs/api
    ///   GET /poe1/api/economy/leagues
    ///   GET /poe1/api/economy/stash/current/item/overview?league={league}&type=Beast
    /// 特点：HTTP 缓存约 30 分钟（ETag），底层数据约 15 分钟刷新一次；支持 If-None-Match 返回 304。
    /// </summary>
    public static class NinjaPrices
    {
        const string Base = "https://poe.ninja/poe1/api/economy";

        /// <summary>本地缓存有效期：官方数据 15 分钟一刷，这里放宽到 60 分钟。</summary>
        public static TimeSpan CacheTtl = TimeSpan.FromMinutes(60);

        static readonly HttpClient Http = CreateClient();

        static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 64L * 1024 * 1024 };
            // 官方要求：可识别的 User-Agent（标识应用用途）
            c.DefaultRequestHeaders.UserAgent.ParseAdd("ExileKit/2.1 (Windows desktop price display)");
            return c;
        }

        public sealed class Result
        {
            public string League = "";
            public Dictionary<string, NinjaBeastPrice> Prices = [];
            public bool FromCache;
            public bool NotModified;      // 304：官方数据没变
            public DateTime FetchedAt;
            public string Warning = "";   // 网络失败但沿用了缓存时的提示
        }

        sealed class Meta
        {
            public string League { get; set; } = "";
            public string ETag { get; set; } = "";
            public DateTime FetchedAt { get; set; }
        }

        /// <summary>名称归一：去音标、小写、只保留字母数字与空格（"Black Mórrigan" == "black morrigan"）。</summary>
        public static string Normalize(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var decomposed = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (var ch in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
                else if (char.IsWhiteSpace(ch)) sb.Append(' ');
            }
            var parts = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" ", parts);
        }

        static string CacheDir(string exeDir) => Path.Combine(exeDir, "cache");
        static string BodyPath(string exeDir) => Path.Combine(CacheDir(exeDir), "ninja_beast.json");
        static string MetaPath(string exeDir) => Path.Combine(CacheDir(exeDir), "ninja_beast.meta.json");

        static Meta? LoadMeta(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return JsonSerializer.Deserialize<Meta>(File.ReadAllText(path));
            }
            catch { return null; }
        }

        static void SaveMeta(string path, Meta m)
        {
            try { WriteAtomic(path, JsonSerializer.Serialize(m)); } catch { }
        }

        /// <summary>先写临时文件再整体替换：直接 WriteAllText 到目标路径时中途崩溃会留下半截文件，
        /// 之后读回会解析失败（价格表/元数据都是这个模式）。</summary>
        static void WriteAtomic(string path, string content)
        {
            string tmp = path + ".tmp";
            try
            {
                File.WriteAllText(tmp, content);
                File.Move(tmp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(tmp)) { try { File.Delete(tmp); } catch { } }
            }
        }

        /// <summary>取当前经济联赛列表（第一个为当前赛季）。</summary>
        public static async Task<List<(string Id, string Name)>> FetchLeaguesAsync()
        {
            var json = await Http.GetStringAsync(Base + "/leagues");
            var list = new List<(string, string)>();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                string? id = e.TryGetProperty("id", out var i) ? i.GetString() : null;
                string? name = e.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (!string.IsNullOrWhiteSpace(id)) list.Add((id, name ?? id));
            }
            return list;
        }

        /// <summary>
        /// 拉取野兽行情。league 为空时自动取当前赛季。
        /// force=false 且缓存新鲜 → 不发请求；force=true → 带 ETag 条件请求（304 时复用缓存）。
        /// </summary>
        public static async Task<Result> FetchBeastsAsync(string exeDir, string league, bool force)
        {
            Directory.CreateDirectory(CacheDir(exeDir));
            var meta = LoadMeta(MetaPath(exeDir));
            string bodyPath = BodyPath(exeDir);

            // 1) 决定联赛
            string lg = league?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(lg))
            {
                bool metaUsable = meta != null && !string.IsNullOrWhiteSpace(meta.League)
                                  && DateTime.UtcNow - meta.FetchedAt < TimeSpan.FromDays(7);
                if (metaUsable) lg = meta!.League;
                else
                {
                    var leagues = await FetchLeaguesAsync();
                    lg = leagues.Count > 0 ? leagues[0].Id : "Standard";
                }
            }

            bool cacheUsable = meta != null && meta.League == lg && File.Exists(bodyPath);

            // 2) 缓存还新鲜：直接读盘，不打扰官方。
            //    Parse 必须在 try 内：上次崩溃留下的半截缓存会让每次启动都在缓存分支抛 JsonException。
            if (!force && cacheUsable && meta != null && DateTime.UtcNow - meta.FetchedAt < CacheTtl)
            {
                try
                {
                    return new Result
                    {
                        League = lg,
                        Prices = Parse(File.ReadAllText(bodyPath)),
                        FromCache = true,
                        FetchedAt = meta.FetchedAt,
                    };
                }
                catch (Exception)
                {
                    try { File.Delete(bodyPath); } catch { }
                    try { File.Delete(MetaPath(exeDir)); } catch { }
                    cacheUsable = false;
                    meta = null;
                    // 落到下方网络分支重新拉取，实现自愈
                }
            }

            string url = Base + "/stash/current/item/overview?league=" + Uri.EscapeDataString(lg) + "&type=Beast";

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (cacheUsable && meta != null && !string.IsNullOrEmpty(meta.ETag))
                    req.Headers.TryAddWithoutValidation("If-None-Match", meta.ETag);

                using var resp = await Http.SendAsync(req);
                if (resp.StatusCode == HttpStatusCode.NotModified && cacheUsable && meta != null)
                {
                    meta.FetchedAt = DateTime.UtcNow;
                    SaveMeta(MetaPath(exeDir), meta);
                    return new Result
                    {
                        League = lg,
                        Prices = Parse(File.ReadAllText(bodyPath)),
                        FromCache = true,
                        NotModified = true,
                        FetchedAt = meta.FetchedAt,
                    };
                }
                resp.EnsureSuccessStatusCode();
                string body = await resp.Content.ReadAsStringAsync();
                var prices = Parse(body);
                if (prices.Count == 0)
                    throw new InvalidOperationException("接口返回的野兽条目为空");

                WriteAtomic(bodyPath, body);
                // 注意：poe.ninja 的 ETag 是不带引号的弱校验值（W/xxx），.NET 强类型解析会失败，必须读原始头
                string etag = "";
                if (resp.Headers.TryGetValues("ETag", out var vals))
                    etag = string.Join(",", vals);
                SaveMeta(MetaPath(exeDir), new Meta
                {
                    League = lg,
                    ETag = etag,
                    FetchedAt = DateTime.UtcNow,
                });

                return new Result { League = lg, Prices = prices, FromCache = false, FetchedAt = DateTime.UtcNow };
            }
            catch (Exception ex)
            {
                // 有缓存就降级用缓存，别让界面没价
                if (cacheUsable && meta != null)
                {
                    // 缓存可能是上次崩溃留下的半截文件：解析失败不能再往外抛（会直接把界面打崩），
                    // 降级成空价格 + 警告
                    Dictionary<string, NinjaBeastPrice> cached;
                    try { cached = Parse(File.ReadAllText(bodyPath)); }
                    catch (Exception parseEx)
                    {
                        try { File.Delete(bodyPath); } catch { }
                        return new Result
                        {
                            League = lg,
                            Prices = [],
                            FromCache = true,
                            FetchedAt = meta.FetchedAt,
                            Warning = ex.Message + "；本地缓存已损坏：" + parseEx.Message,
                        };
                    }
                    return new Result
                    {
                        League = lg,
                        Prices = cached,
                        FromCache = true,
                        FetchedAt = meta.FetchedAt,
                        Warning = ex.Message,
                    };
                }
                throw;
            }
        }

        static Dictionary<string, NinjaBeastPrice> Parse(string json)
        {
            var dict = new Dictionary<string, NinjaBeastPrice>();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("lines", out var lines)) return dict;
            foreach (var l in lines.EnumerateArray())
            {
                string? name = l.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var p = new NinjaBeastPrice { NameEn = name };
                if (l.TryGetProperty("chaosValue", out var cv) && cv.ValueKind == JsonValueKind.Number) p.Chaos = cv.GetDouble();
                if (l.TryGetProperty("divineValue", out var dv) && dv.ValueKind == JsonValueKind.Number) p.Divine = dv.GetDouble();
                if (l.TryGetProperty("listingCount", out var lc) && lc.ValueKind == JsonValueKind.Number) p.Listings = lc.GetInt32();
                if (l.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number) p.Count = c.GetInt32();
                dict[Normalize(name)] = p;
            }
            return dict;
        }

        /// <summary>混沌石价格显示：≥1000 用 k 缩写。</summary>
        public static string FormatChaos(double chaos)
        {
            if (chaos >= 100000) return (chaos / 1000).ToString("0") + "k";
            if (chaos >= 1000) return (chaos / 1000).ToString("0.#") + "k";
            if (chaos >= 10) return chaos.ToString("0");
            return chaos.ToString("0.#");
        }
    }
}
