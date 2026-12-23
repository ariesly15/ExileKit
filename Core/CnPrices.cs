#nullable enable
using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ExileKit.Core
{
    /// <summary>国服通货汇率（poecurrency.top 汇总接口）：1 神圣石 / 1 幻色石各折合多少混沌石。</summary>
    public sealed class CnRateResult
    {
        public double DivineChaos;        // 1 神圣石 = N 混沌石
        public double ChromaticChaos;     // 1 幻色石 = N 混沌石
        public string UpdatedAt = "";     // 接口给出的最新数据时间
        public string Season = "";        // standard / 空（当前赛季）
        public string Error = "";
        public bool Ok => string.IsNullOrEmpty(Error) && DivineChaos > 0 && ChromaticChaos > 0;
    }

    /// <summary>
    /// 一乐过滤的国服物价源 poecurrency.top 的免费汇总接口：
    ///   GET https://poecurrency.top/api/summary?version=1[&amp;season=standard]
    /// 不传 season = 当前赛季；永久区传 season=standard。无需 token，缓存 1 小时。
    /// 取「今日买1均价」（buy_avg），无效时退回最新买1 / 卖均价 / 最新卖1。
    /// </summary>
    public static class CnPrices
    {
        const string SummaryUrl = "https://poecurrency.top/api/summary?version=1";

        static readonly HttpClient Http = CreateClient();

        static HttpClient CreateClient()
        {
            var c = new HttpClient(new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            })
            { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 64L * 1024 * 1024 };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("ExileKit/2.1 (Windows desktop price display)");
            c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            return c;
        }

        /// <summary>国服官方联赛名 → 物价接口赛季参数：永久（含专家/无情）→ standard；赛季 → 空（当前赛季）。</summary>
        public static string SeasonForLeague(string league)
            => !string.IsNullOrWhiteSpace(league) && league.Contains("永久", StringComparison.Ordinal)
                ? "standard" : "";

        public static async Task<CnRateResult> FetchRatesAsync(string league, CancellationToken ct = default)
        {
            var res = new CnRateResult { Season = SeasonForLeague(league) };
            try
            {
                string url = SummaryUrl + (res.Season.Length > 0 ? "&season=" + Uri.EscapeDataString(res.Season) : "");
                using var resp = await Http.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    res.Error = $"物价接口返回 {(int)resp.StatusCode}";
                    return res;
                }
                string text = await resp.Content.ReadAsStringAsync(ct);
                return Parse(text, res);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                res.Error = "网络请求失败：" + ex.Message;
                return res;
            }
        }

        /// <summary>解析 /api/summary 返回的分组数组，提取神圣石与幻色石的混沌价。</summary>
        public static CnRateResult Parse(string json, CnRateResult? target = null)
        {
            var res = target ?? new CnRateResult();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                res.Error = "物价接口返回格式异常";
                return res;
            }
            foreach (var cat in doc.RootElement.EnumerateArray())
            {
                if (cat.ValueKind != JsonValueKind.Object ||
                    !cat.TryGetProperty("items", out var items) ||
                    items.ValueKind != JsonValueKind.Array) continue;
                foreach (var it in items.EnumerateArray())
                {
                    if (it.ValueKind != JsonValueKind.Object) continue;
                    string name = it.TryGetProperty("item_name", out var n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString() ?? "" : "";
                    if (name == "神圣石")
                    {
                        double v = PickChaosPrice(it);
                        if (v > 0) res.DivineChaos = v;
                        res.UpdatedAt = ReadTime(it, res.UpdatedAt);
                    }
                    else if (name == "幻色石")
                    {
                        double v = PickChaosPrice(it);
                        if (v > 0) res.ChromaticChaos = v;
                        res.UpdatedAt = ReadTime(it, res.UpdatedAt);
                    }
                }
            }
            if (res.DivineChaos <= 0 || res.ChromaticChaos <= 0)
                res.Error = "物价接口未返回神圣石/幻色石价格";
            return res;
        }

        static double PickChaosPrice(JsonElement it)
        {
            foreach (var key in new[] { "buy_avg", "latest_buy1", "sell_avg", "latest_sell1" })
            {
                if (it.TryGetProperty(key, out var el) && TryDouble(el, out var v) && v > 0) return v;
            }
            return 0;
        }

        static bool TryDouble(JsonElement el, out double v)
        {
            v = 0;
            if (el.ValueKind == JsonValueKind.Number) return el.TryGetDouble(out v);
            if (el.ValueKind == JsonValueKind.String)
                return double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
            return false;
        }

        static string ReadTime(JsonElement it, string current)
        {
            if (it.TryGetProperty("latest_datetime", out var t) && t.ValueKind == JsonValueKind.String)
            {
                string s = t.GetString() ?? "";
                // 取较新的那条数据时间（字符串为 yyyy-MM-dd HH:mm:ss，可直接比较）
                if (s.Length > 0 && string.CompareOrdinal(s, current) > 0) return s;
            }
            return current;
        }
    }
}
