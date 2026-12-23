using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using ExileKit.Core;
using ExileKit.ViewModels;
using static ExileKit.Utils.HotkeyUtil;
using static ExileKit.Utils.TextFormat;

namespace ExileKit
{
    public partial class MainWindow
    {
        // 行情刷新闸门：silent 与手动共用，避免并发请求把旧结果套到新会话上
        int _priceGeneration;

        /// <summary>
        /// 拉取 poe.ninja 国际服行情并套用到行上。
        /// silent=true（启动时）：只静默刷新，不弹窗、不进 loading 遮罩。
        /// </summary>
        async Task RefreshPricesAsync(bool silent)
        {
            if (_session == null) return;
            var session = _session;   // 绑定本次会话，加载新目录后旧请求结果直接丢弃
            int gen = ++_priceGeneration;
            try
            {
                if (!silent) { PriceSpinning = true; SetBusy(true, "正在获取最新魔物行情…"); }
                Log.Info($"开始获取 poe.ninja 行情 · league={(string.IsNullOrWhiteSpace(_cfgIntlLeague) ? "auto" : _cfgIntlLeague)} · force={!silent}");
                var sw = Stopwatch.StartNew();
                var res = await NinjaPrices.FetchBeastsAsync(_exeDir, _cfgIntlLeague, force: !silent);
                // 期间换了目录或有更新的请求：丢弃旧结果，绝不套到新会话
                if (gen != _priceGeneration || !ReferenceEquals(session, _session)) return;
                int priced = ApplyNinjaPrices(res);
                sw.Stop();
                Log.Info($"poe.ninja 行情完成 · {res.League} · {priced} 只有价 · {(res.FromCache ? "缓存" : "网络")}{(res.NotModified ? "(304)" : "")} · " +
                         $"{sw.ElapsedMilliseconds}ms{(string.IsNullOrEmpty(res.Warning) ? "" : " · 降级:" + res.Warning)}");
                RebuildVm();

                if (!silent)
                {
                    string extra = res.FromCache && !string.IsNullOrEmpty(res.Warning)
                        ? "（官方接口暂时不可用，沿用上次结果）"
                        : res.NotModified ? "（官方数据暂无更新）" : "";
                    ShowResult(true, $"已获取 {priced} 只红野兽行情 · {res.League} · poe.ninja{extra}");
                }
            }
            catch (Exception ex)
            {
                Log.Error("获取 poe.ninja 行情失败", ex);
                if (!silent) ShowResult(false, "获取行情失败：" + ex.Message + "\n\n请检查网络或代理设置。");
            }
            finally
            {
                if (!silent) { SetBusy(false); PriceSpinning = false; }
            }
        }

        /// <summary>把行情套到 BeastRow（按英文名匹配，忽略音标/大小写），返回有价行数。</summary>
        int ApplyNinjaPrices(NinjaPrices.Result res)
        {
            if (_session == null || res?.Prices == null) return 0;
            int n = 0;
            foreach (var r in _session.Rows)
            {
                var key = NinjaPrices.Normalize(r.NameEn);
                if (key.Length > 0 && res.Prices.TryGetValue(key, out var p))
                {
                    r.PriceChaos = p.Chaos;
                    r.PriceDisplay = NinjaPrices.FormatChaos(p.Chaos) + "c";
                    r.PriceListings = p.Listings;
                    r.PriceLeague = res.League;
                    n++;
                }
                else
                {
                    r.PriceChaos = double.NaN;   // 官方无该野兽行情 → 价格留空
                    r.PriceDisplay = "";
                    r.PriceListings = 0;
                }
            }
            return n;
        }

        // 市集查询 JSON：{name} 换成野兽名（monster.beast 分类 + 价格升序）
        // 国际服带 status=securable；国服不带 status（腾讯市集不提供在线状态，由站点自己处理）
        const string MarketQueryJson =
            "{\"query\":{\"status\":{\"option\":\"securable\"},\"type\":\"{name}\"," +
            "\"stats\":[{\"type\":\"and\",\"filters\":[]}]," +
            "\"filters\":{\"type_filters\":{\"filters\":{\"category\":{\"option\":\"monster.beast\"}}}}}," +
            "\"sort\":{\"price\":\"asc\"}}";

        const string MarketQueryJsonCn =
            "{\"query\":{\"type\":\"{name}\"," +
            "\"stats\":[{\"type\":\"and\",\"filters\":[]}]," +
            "\"filters\":{\"type_filters\":{\"filters\":{\"category\":{\"option\":\"monster.beast\"}}}}}," +
            "\"sort\":{\"price\":\"asc\"}}";

        /// <summary>右键「市集（国际服）」。</summary>
        void OpenMarketGlobal(BeastVm vm)
            => OpenMarket(vm, _cfgMarketUrl, MarketQueryJson, "国际服");

        /// <summary>右键「市集（国服）」。</summary>
        void OpenMarketCn(BeastVm vm)
            => OpenMarket(vm, _cfgMarketCnUrl, MarketQueryJsonCn, "国服", cn: true);

        /// <summary>打开市集搜索页：行右键菜单的 DataContext 经可视化树继承自行 → BeastVm。
        /// 国服市集的物品名是中文（type 用中文名），国际服用英文名。</summary>
        void OpenMarket(BeastVm vm, string template, string queryJson, string label, bool cn = false)
        {
            if (vm == null) return;
            string name = cn
                ? (string.IsNullOrEmpty(vm.Source.Name) ? vm.Source.NameEn : vm.Source.Name)
                : (string.IsNullOrEmpty(vm.Source.NameEn) ? vm.Source.Name : vm.Source.NameEn);
            string q = Uri.EscapeDataString(queryJson.Replace("{name}", name ?? ""));
            string url = (template ?? "")
                         .Replace("{q}", q)
                         .Replace("{name}", Uri.EscapeDataString(name ?? ""));
            try
            {
                // 模板来自 config.ini，绝不能把任意字符串交给 UseShellExecute：
                // 裸路径或 file:// 会直接执行程序。只允许 http/https。
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    Log.Warn($"拒绝打开{label}市集：URL scheme 非法 · {url}");
                    SetStatus(NoticeLevel.Error, $"打开{label}市集失败：配置的市集地址无效（仅允许 http/https）。");
                    return;
                }
                // 中文赛季名等非 ASCII 字符交给 Uri 归一化编码（不会双编码已转义的 %xx）
                string finalUrl = uri.AbsoluteUri;
                Log.Info($"打开{label}市集 · {vm.Name} · " + finalUrl);
                Process.Start(new ProcessStartInfo(finalUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error($"打开{label}市集失败", ex);
                SetStatus(NoticeLevel.Error, $"打开{label}市集失败: " + ex.Message);
            }
        }


        // ================= 国服价格查询（右键菜单） =================
        // 弹窗本体在 Views/PriceDialog + ViewModels/PriceVm；这里只负责发起查询与写回状态。

        bool _priceBusy;

        PriceVm _priceDialogVm;   // 价格弹窗的呈现状态（宿主创建，绑到 Views/PriceDialog）

        /// <summary>行右键「查询价格（国服）」：打开弹窗并立即查一次。</summary>
        async void QueryCnPrice(BeastVm vm)
        {
            if (vm == null) return;
            _priceVm = vm;
            ShowPriceOverlay(vm);
            await RunPriceQueryAsync();
        }

        void ShowPriceOverlay(BeastVm vm)
        {
            _priceDialogVm.Begin(string.IsNullOrEmpty(_cfgCnLeague)
                ? vm.Name : $"{vm.Name} · {_cfgCnLeague}");
            _priceDialogVm.RefreshEnabled = true;
            PriceOverlay.Visibility = Visibility.Visible;
            PriceOverlay.Focus();          // 让 Esc / 键盘事件能被遮罩接收
        }

        /// <summary>收起价格弹窗（PriceVm 的「关闭」/ 点遮罩 / Esc 最终都回到这里）。</summary>
        void ClosePriceOverlay() => PriceOverlay.Visibility = Visibility.Collapsed;

        async Task RunPriceQueryAsync()
        {
            var vm = _priceVm;
            if (vm == null || _priceBusy) return;

            string name = vm.Source.Name;
            _priceDialogVm.Subtitle = $"{name} · {_cfgCnLeague}";
            _priceDialogVm.Median = _priceDialogVm.Average = _priceDialogVm.Sample = "—";
            _priceDialogVm.Listings = null;
            _priceDialogVm.Hint = "";

            if (string.IsNullOrEmpty(_cnSess))
            {
                _priceDialogVm.ShowEmpty("未设置 POESESSID。\n请到「设置」页填写国服登录凭证后再查询。");
                return;
            }

            _priceBusy = true;
            _priceDialogVm.RefreshEnabled = false;
            _priceDialogVm.ShowEmpty("正在查询…");
            try
            {
                Log.Info($"查询国服价格 · {name} · league={_cfgCnLeague}");
                var sw = Stopwatch.StartNew();
                var res = await CnTrade.QueryAsync(_cfgCnLeague, name, _cnSess, _cfgDivineRate, _cfgChromaRate);
                sw.Stop();

                if (!res.Ok)
                {
                    _priceDialogVm.ShowEmpty(res.Error);
                    _priceDialogVm.Hint = res.Unauthorized
                        ? "在浏览器重新登录 poe.game.qq.com，复制新的 POESESSID 到「设置」页。"
                        : "";
                    Log.Warn($"查询失败 · {name} · {res.Error}");
                    return;
                }

                if (res.Listings.Count == 0)
                {
                    _priceDialogVm.ShowEmpty(res.Total > 0
                        ? $"暂时取不到挂单明细（服务端命中 {res.Total} 条）。"
                        : "该魔物在国服市集当前没有挂单。");
                    _priceDialogVm.Hint = $"联赛「{_cfgCnLeague}」· 查询于 {DateTime.Now:HH:mm:ss}";
                    return;
                }

                // 统计
                string median = double.IsNaN(res.Median) ? "—" : FormatChaosCell(res.Median);
                string average = double.IsNaN(res.Average) ? "—" : FormatChaosCell(res.Average);
                // 国服接口的 total 在超过 10000 时会被截断成 10000，显示时加上「+」避免误导
                string sample = res.Total >= 10000
                    ? $"{res.Counted} / 10000+"
                    : $"{res.Counted} / {res.Total}";

                var rows = res.Listings.Select(l =>
                {
                    string price = CnTrade.FormatPrice(l.Amount, l.Currency);
                    if (l.Counted && !string.Equals(l.Currency, "chaos", StringComparison.OrdinalIgnoreCase))
                        price += $"（≈ {FormatChaosCell(l.Chaos)}）";
                    return new CnPriceRowVm
                    {
                        Price = price,
                        Seller = l.Seller,
                        Time = RelTime(l.Indexed),
                    };
                }).ToList();

                int other = res.Listings.Count - res.Counted;
                _priceDialogVm.ShowResult(median, average, sample, rows,
                    $"官方市集第一页 {res.Listings.Count} 条 · 1D = {_cfgDivineRate:0.#}C"
                    + (other > 0 ? $" · {other} 条非混沌/神圣/幻色未计入统计" : "")
                    + $" · {DateTime.Now:HH:mm:ss}");
                Log.Info($"价格查询完成 · {name} · {res.Listings.Count} 条 · 中位 {res.Median:0.#}c · 均值 {res.Average:0.#}c · {sw.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                Log.Error("价格查询异常", ex);
                _priceDialogVm.ShowEmpty("查询失败：" + ex.Message);
            }
            finally
            {
                _priceBusy = false;
                _priceDialogVm.RefreshEnabled = true;
            }
        }
    }
}
