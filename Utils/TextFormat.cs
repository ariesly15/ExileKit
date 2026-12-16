using System;
using System.Globalization;
using System.IO;
using ExileKit.Core;

namespace ExileKit.Utils
{
    /// <summary>纯格式化 / 解析工具（无状态，不依赖窗口实例）。</summary>
    public static class TextFormat
    {
        /// <summary>目录路径归一化：统一反斜杠、去尾部斜杠，供跨来源路径比较。
        /// config.ini / 注册表 / 扫描器可能分别给出正斜杠或反斜杠，不归一化会误判成不同目录。</summary>
        public static string NormalizeDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return "";
            string p = dir.Trim().Replace('/', '\\');
            try { p = Path.GetFullPath(p); } catch { }
            return p.Length > 3 ? p.TrimEnd('\\', '/') : p;
        }

        /// <summary>允许选到上一层目录（如 WeGameApps），自动向下找一级。</summary>
        public static string ResolveGameDir(string dir)
        {
            if (File.Exists(Path.Combine(dir, "Bundles2", "_.index.bin"))) return dir;
            try
            {
                foreach (var sub in Directory.GetDirectories(dir))
                    if (File.Exists(Path.Combine(sub, "Bundles2", "_.index.bin")))
                        return sub;
            }
            catch { }
            return null;
        }

        public static string ShortPath(string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            var parts = p.Split('/');
            return parts.Length <= 2 ? p : parts[^2] + "/" + parts[^1];
        }

        public static int RelX(GameInput.Rect r, double percent) =>
            r.Left + (int)Math.Round(r.Width * percent / 100.0);

        public static int RelY(GameInput.Rect r, double percent) =>
            r.Top + (int)Math.Round(r.Height * percent / 100.0);

        public static bool TryPercent(string text, out double value)
        {
            value = 0;
            // 用户输入同时接受不变 culture（8.9）与本地 culture（逗号小数区域 8,9），
            // 与 config 保存用的 InvariantCulture 互不冲突。
            var s = text?.Trim();
            bool ok = double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                   || double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
            if (!ok) return false;
            return value >= 0 && value <= 100;
        }

        /// <summary>混沌石数值显示：千分位 + 最多一位小数。</summary>
        public static string FormatChaosCell(double v)
            => (v < 10 ? v.ToString("0.#") : v.ToString("#,0.#")) + "c";

        /// <summary>耗时可读化：不足 1 秒用毫秒，1 分钟内用秒（1 位小数），超过 1 分钟用「x 分 y 秒」。</summary>
        public static string FormatElapsed(long ms)
        {
            if (ms < 0) ms = 0;
            if (ms < 1000) return ms + " 毫秒";
            if (ms < 60_000)
                return (ms / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " 秒";
            int min = (int)(ms / 60_000);
            double sec = (ms % 60_000) / 1000.0;
            if (sec < 0.05) return min + " 分";
            return min + " 分 " + sec.ToString("0.#", CultureInfo.InvariantCulture) + " 秒";
        }

        /// <summary>挂单时间相对描述（Indexed 为 UTC）。</summary>
        public static string RelTime(DateTime utc)
        {
            if (utc == default) return "";
            var d = DateTime.UtcNow - utc;
            if (d < TimeSpan.Zero) d = TimeSpan.Zero;
            if (d.TotalMinutes < 1) return "刚刚";
            if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} 分前";
            if (d.TotalHours < 24) return $"{(int)d.TotalHours} 小时前";
            return $"{(int)d.TotalDays} 天前";
        }
    }
}
