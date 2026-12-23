#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ExileKit;

namespace ExileKit.Core
{
    /// <summary>国服官方市集的一条挂单。</summary>
    public sealed class CnListing
    {
        public double Amount;
        public string Currency = "chaos";
        public double Chaos = double.NaN;   // 折合混沌石（无法折算的通货为 NaN）
        public string Seller = "";
        public string Account = "";
        public DateTime Indexed;
        public string ItemName = "";
        public string TypeLine = "";

        /// <summary>是否计入中位数/平均数统计（混沌石 / 神圣石 / 幻色石可按汇率折算）。</summary>
        public bool Counted => !double.IsNaN(Chaos);
    }

    /// <summary>一次国服价格查询的结果（服务端第一页挂单）。</summary>
    public sealed class CnPriceResult
    {
        public string League = "";
        public string TypeName = "";
        public int Total;                       // 服务端命中总数（在线挂单）
        public List<CnListing> Listings = [];
        public int Counted;                     // 参与统计的样本数
        public double Median = double.NaN;      // 中位数（混沌石）
        public double Average = double.NaN;     // 平均数（混沌石）
        public string Error = "";
        public bool Unauthorized;
        public bool RateLimited;
        public int RetryAfterSeconds;
        public bool Ok => string.IsNullOrEmpty(Error);
    }

    /// <summary>
    /// 国服官方市集（腾讯）trade API。
    /// 搜索需登录态：POESESSID（浏览器登录 poe.game.qq.com 后的会话 Cookie）。
    ///   POST /api/trade/search/{league}   → { id, total, result:[queryId…] }
    ///   GET  /api/trade/fetch/{ids}?query={id} → 挂单明细（每页最多 10 条）
    /// 官方限流严格（搜索约 30 次 / 300 秒），因此每次查询只发 1 次 search + 1 次 fetch。
    /// </summary>
    public static class CnTrade
    {
        const string Host = "https://poe.game.qq.com";

        static readonly HttpClient Http = CreateClient();

        static HttpClient CreateClient()
        {
            var c = new HttpClient(new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            })
            { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 64L * 1024 * 1024 };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("ExileKit/2.1 (Windows desktop price display)");
            c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            return c;
        }

        // ---------- POESESSID 本机加密存储（DPAPI，仅当前用户可解） ----------
        /// <summary>清洗凭证，兼容三种常见粘贴形态：
        /// 1) 纯值 <c>eea1d43f…</c>；
        /// 2) 单条键值 <c>POESESSID=eea1d43f…</c>；
        /// 3) 整串 Cookie <c>foo=1; POESESSID=eea1d43f…; bar=2</c>。
        /// 取值到下一个分号/空白为止，绝不把后续 Cookie 一起带上——否则请求头会变成
        /// "POESESSID=POESESSID=xxx; bar=2"，服务端视为未登录（国服还会报 400 而非 401）。</summary>
        public static string SanitizeSess(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim().Trim('"', '\'').Trim();

            // 先定位键名（允许 "POESESSID = xxx" 这种带空格的写法），再取等号后的值
            int i = s.IndexOf("POESESSID", StringComparison.OrdinalIgnoreCase);
            if (i >= 0)
            {
                s = s[(i + "POESESSID".Length)..].TrimStart();
                if (s.StartsWith("=")) s = s[1..].TrimStart();
            }

            int end = s.IndexOfAny(new[] { ';', ',', '\r', '\n', ' ', '\t' });
            if (end >= 0) s = s[..end];

            return s.Trim().Trim('"', '\'').Trim();
        }

        public static string ProtectSess(string plain)
        {
            plain = SanitizeSess(plain);
            if (string.IsNullOrEmpty(plain)) return "";
            try
            {
                var raw = Encoding.UTF8.GetBytes(plain);
                var enc = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
                return Convert.ToBase64String(enc);
            }
            catch { return ""; }
        }

        public static string UnprotectSess(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return "";
            try
            {
                var enc = Convert.FromBase64String(stored);
                var raw = ProtectedData.Unprotect(enc, null, DataProtectionScope.CurrentUser);
                return SanitizeSess(Encoding.UTF8.GetString(raw));   // 兼容旧版存入的带前缀值
            }
            catch { return ""; }   // 换了机器/用户 → 解不开，当作未设置
        }

        // ---------- 通货显示 ----------
        public static string CurrencyName(string code) => (code ?? "").ToLowerInvariant() switch
        {
            "chaos" => "混沌石",
            "divine" => "神圣石",
            "exalted" => "崇高石",
            "mirror" => "卡兰德魔镜",
            "alch" => "点金石",
            "vaal" => "瓦尔宝珠",
            "regal" => "富豪石",
            "gcp" => "宝石匠的棱镜",
            "chrome" => "幻色石",
            "jewellers" => "链结石",
            "fuse" => "工匠石",
            "alteration" => "改造石",
            "blessed" => "祝福石",
            "chisel" => "制图钉",
            "annul" => "剥离石",
            "ancient" => "远古石",
            "harbinger" => "先驱石",
            "binding" => "束缚石",
            "chance" => "机会石",
            "transmute" => "蜕变石",
            "augmentation" => "增幅石",
            "scour" => "重铸石",
            "regret" => "悔恨石",
            "sextant" => "六分仪",
            "breach" => "裂隙石",
            "simulacrum" => "幻景玉",
            "fossil" => "化石",
            "resonator" => "共振器",
            "essence" => "精华",
            "oil" => "圣油",
            "catalyst" => "催化剂",
            "delirium" => "谵妄玉",
            "incubator" => "孵化器",
            "artifact" => "神器",
            "tattoo" => "纹身",
            _ => code ?? "",
        };

        /// <summary>挂单价格显示：混沌石 c、神圣石 D、其它通货用中文名。</summary>
        public static string FormatPrice(double amount, string currency)
        {
            string amt = amount >= 10 ? amount.ToString("0.#") : amount.ToString("0.##");
            return (currency ?? "").ToLowerInvariant() switch
            {
                "chaos" => amt + "c",
                "divine" => amt + "D",
                _ => amt + " " + CurrencyName(currency ?? ""),
            };
        }

        // ---------- 联赛列表 ----------
        /// <summary>国服官方联赛列表（永久 / 赛季…）。无需登录即可读取。</summary>
        public static async Task<List<string>> GetLeaguesAsync(CancellationToken ct = default)
        {
            var list = new List<string>();
            try
            {
                using var resp = await Http.GetAsync(Host + "/api/trade/data/leagues", ct);
                if (!resp.IsSuccessStatusCode) return list;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                if (!doc.RootElement.TryGetProperty("result", out var arr)) return list;
                foreach (var e in arr.EnumerateArray())
                {
                    if (e.TryGetProperty("id", out var id))
                    {
                        var s = id.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // 不再完全吞掉：调用方据此区分「官方无联赛」与「拉取失败」
                Log.Warn("国服联赛列表拉取失败: " + ex.Message);
                throw;
            }
            return list;
        }

        // ---------- 查询 ----------
        /// <summary>按中文魔物名查询第一页挂单价（每页 10 条）。</summary>
        public static async Task<CnPriceResult> QueryAsync(string league, string typeName, string poesessid,
                                                          double divineRate, double chromaRate = 0, int pageSize = 10,
                                                          CancellationToken ct = default)
        {
            var res = new CnPriceResult { League = league, TypeName = typeName };
            if (string.IsNullOrWhiteSpace(poesessid))
            {
                res.Unauthorized = true;
                res.Error = "未设置 POESESSID：请到「设置」页填写国服登录凭证。";
                return res;
            }
            if (string.IsNullOrWhiteSpace(league))
            {
                res.Error = "未指定国服联赛，请到「设置」页选择。";
                return res;
            }
            if (string.IsNullOrWhiteSpace(typeName))
            {
                res.Error = "该魔物没有中文名，无法在国服市集查询。";
                return res;
            }

            // 1) search：按魔物名 + 野兽类别，价格升序
            // 注意：国服接口的 status=online 恒返回 0 条（挂单的 account.online 为 null，腾讯侧不提供在线状态），
            // 因此只能用 any；category 必须是 monster.beast（旧值 monster 不是合法选项，会命中 0 条）。
            string body =
                "{\"query\":{\"status\":{\"option\":\"any\"},\"type\":" + JsonStr(typeName) + "," +
                "\"stats\":[{\"type\":\"and\",\"filters\":[]}]," +
                "\"filters\":{\"type_filters\":{\"filters\":{\"category\":{\"option\":\"monster.beast\"}}}}}," +
                "\"sort\":{\"price\":\"asc\"}}";

            using var search = new HttpRequestMessage(HttpMethod.Post, $"{Host}/api/trade/search/{Uri.EscapeDataString(league)}")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            AddCookie(search, poesessid);

            string? qid;
            List<string> ids;
            try
            {
                using var resp = await Http.SendAsync(search, ct);
                string text = await resp.Content.ReadAsStringAsync(ct);
                // 国服维护/风控时请求会被重定向到 https://poe.qq.com/503.shtml（返回 HTML），
                // 直接解析 JSON 会抛「'<' is an invalid start of a value」，这里提前识别并给出明确提示。
                if (IsMaintenance(resp, text))
                {
                    res.Error = MsgMaintenance;
                    return res;
                }
                if (IsHtmlResponse(text))
                {
                    res.Error = "官方市集返回了网页而不是数据（通常为维护或凭证失效）。\n请稍后重试；若持续出现，请到「设置」页重新复制保存 POESESSID。";
                    return res;
                }
                if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
                {
                    res.Unauthorized = true;
                    res.Error = "POESESSID 无效或已过期。\n" +
                                "凭证必须取自 poe.game.qq.com（不是 pathofexile.com），且复制时浏览器仍处于登录状态。";
                    return res;
                }
                if ((int)resp.StatusCode == 429)
                {
                    res.RateLimited = true;
                    res.RetryAfterSeconds = RetryAfterSeconds(resp);
                    res.Error = $"官方市集限流，请约 {Utils.TextFormat.FormatElapsed(res.RetryAfterSeconds * 1000L)}后重试。";
                    return res;
                }
                if (!resp.IsSuccessStatusCode)
                {
                    // 400 常见两类：base type 不存在（不可交易野兽）/ 凭证没生效（整串粘贴等）
                    if (text.Contains("Unknown item base type", StringComparison.OrdinalIgnoreCase))
                        res.Error = "国服市集没有这个魔物的可交易条目（可能不是可捕捉野兽），无法查询价格。";
                    else if (text.Contains("Invalid query", StringComparison.OrdinalIgnoreCase))
                        res.Error = "请求被国服市集拒绝（多为凭证未生效）。请到「设置」页重新复制保存 POESESSID（只粘贴值本身或整串都可以，会自动清洗）。";
                    else
                        res.Error = $"官方市集返回 {(int)resp.StatusCode}：" + Short(text);
                    return res;
                }

                using var doc = JsonDocument.Parse(text);
                qid = doc.RootElement.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                res.Total = ReadTotal(doc.RootElement);
                ids = doc.RootElement.TryGetProperty("result", out var arr)
                    ? arr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
                          .Select(x => x.GetString() ?? "").Where(s => !string.IsNullOrEmpty(s))
                          .Take(Math.Max(1, pageSize)).ToList()
                    : [];
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                res.Error = "网络请求失败：" + ex.Message;
                return res;
            }

            // id 是服务端可控字符串，且 fetch 请求带 POESESSID：必须限制字符集，
            // 防止 ../ 之类的 dot-segment 被 Uri 折叠后把带凭证的请求发到同域其它路径。
            ids = ids.Where(id => id.Length <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')).ToList();
            if (string.IsNullOrEmpty(qid) || ids.Count == 0) return res;   // 无在线挂单

            // 2) fetch：一次取回第一页明细
            try
            {
                using var fetch = new HttpRequestMessage(HttpMethod.Get,
                    $"{Host}/api/trade/fetch/{string.Join(",", ids)}?query={Uri.EscapeDataString(qid)}");
                AddCookie(fetch, poesessid);
                using var resp = await Http.SendAsync(fetch, ct);
                string text = await resp.Content.ReadAsStringAsync(ct);
                if (IsMaintenance(resp, text))
                {
                    res.Error = MsgMaintenance;
                    return res;
                }
                if (IsHtmlResponse(text))
                {
                    res.Error = "官方市集返回了网页而不是数据（通常为维护或凭证失效），请稍后重试。";
                    return res;
                }
                if (!resp.IsSuccessStatusCode)
                {
                    res.Error = $"获取挂单明细失败（{(int)resp.StatusCode}）：" + Short(text);
                    return res;
                }
                using var doc = JsonDocument.Parse(text);
                if (!doc.RootElement.TryGetProperty("result", out var arr)) return res;
                foreach (var e in arr.EnumerateArray())
                {
                    var l = ParseListing(e, divineRate, chromaRate);
                    if (l != null) res.Listings.Add(l);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                res.Error = "获取挂单明细失败：" + ex.Message;
                return res;
            }

            FillStats(res);
            return res;
        }

        static CnListing? ParseListing(JsonElement e, double divineRate, double chromaRate)
        {
            if (e.ValueKind != JsonValueKind.Object) return null;
            if (!e.TryGetProperty("listing", out var listing) || listing.ValueKind != JsonValueKind.Object) return null;
            if (!listing.TryGetProperty("price", out var price) || price.ValueKind != JsonValueKind.Object) return null;

            var l = new CnListing();
            if (price.TryGetProperty("amount", out var amt) && amt.ValueKind == JsonValueKind.Number)
                l.Amount = amt.GetDouble();
            if (price.TryGetProperty("currency", out var cur))
                l.Currency = cur.GetString() ?? "chaos";

            if (listing.TryGetProperty("account", out var acc))
            {
                if (acc.TryGetProperty("name", out var n)) l.Account = n.GetString() ?? "";
                if (acc.TryGetProperty("lastCharacterName", out var cn) && string.IsNullOrEmpty(l.Account))
                    l.Account = cn.GetString() ?? "";
            }
            l.Seller = l.Account;

            if (listing.TryGetProperty("indexed", out var idx) &&
                DateTime.TryParse(idx.GetString(), null, System.Globalization.DateTimeStyles.AdjustToUniversal,
                                  out var t))
                l.Indexed = t;

            if (e.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object)
            {
                if (item.TryGetProperty("name", out var nm)) l.ItemName = nm.GetString() ?? "";
                if (item.TryGetProperty("typeLine", out var tl)) l.TypeLine = tl.GetString() ?? "";
            }

            var c = (l.Currency ?? "").ToLowerInvariant();
            if (c == "chaos") l.Chaos = l.Amount;
            else if (c == "divine" && divineRate > 0) l.Chaos = l.Amount * divineRate;
            else if ((c == "chrome" || c == "chromatic" || c == "chrom") && chromaRate > 0) l.Chaos = l.Amount * chromaRate;
            return l;
        }

        static void FillStats(CnPriceResult res)
        {
            var vals = res.Listings.Where(x => x.Counted).Select(x => x.Chaos).OrderBy(x => x).ToList();
            res.Counted = vals.Count;
            if (vals.Count == 0) return;
            res.Average = vals.Average();
            res.Median = vals.Count % 2 == 1
                ? vals[vals.Count / 2]
                : (vals[vals.Count / 2 - 1] + vals[vals.Count / 2]) / 2.0;

            // 展示顺序：可折算的按价格升序在前，无法折算的排后面
            res.Listings =
            [.. res.Listings.OrderBy(x => x.Counted ? 0 : 1).ThenBy(x => x.Counted ? x.Chaos : 0)];
        }

        static void AddCookie(HttpRequestMessage req, string sess)
            => req.Headers.TryAddWithoutValidation("Cookie", "POESESSID=" + SanitizeSess(sess));

        const string MsgMaintenance = "官方市集维护中（503），请稍后再试。";

        /// <summary>响应内容是 HTML 而不是市集 JSON（维护页 / 登录页 / 风控页）。</summary>
        static bool IsHtmlResponse(string text)
            => !string.IsNullOrWhiteSpace(text) && text.TrimStart().StartsWith("<", StringComparison.Ordinal);

        /// <summary>请求是否被重定向到国服维护页（poe.qq.com/503.shtml）。</summary>
        static bool IsMaintenance(HttpResponseMessage resp, string text)
        {
            if ((int)resp.StatusCode == 503) return true;
            var finalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? "";
            if (finalUrl.Contains("503.shtml", StringComparison.OrdinalIgnoreCase)) return true;
            return IsHtmlResponse(text) &&
                   (text.Contains("503.shtml", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("维护", StringComparison.Ordinal));
        }

        static int RetryAfterSeconds(HttpResponseMessage resp)
        {
            var ra = resp.Headers.RetryAfter;
            if (ra?.Delta is TimeSpan d) return (int)Math.Ceiling(d.TotalSeconds);
            if (ra?.Date is DateTimeOffset when) return (int)Math.Max(1, (when - DateTimeOffset.UtcNow).TotalSeconds);
            return 60;
        }

        static int ReadTotal(JsonElement root)
        {
            if (!root.TryGetProperty("total", out var t)) return 0;
            if (t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out var i)) return i;
            if (t.ValueKind == JsonValueKind.String && int.TryParse(t.GetString(), out var s)) return s;
            return 0;
        }

        static string JsonStr(string s) => JsonSerializer.Serialize(s ?? "");

        static string Short(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length <= 160 ? s : s[..160] + "…";
        }
    }
}
