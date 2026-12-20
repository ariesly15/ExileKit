using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ExileKit.Core
{
    /// <summary>轻量 INI 文本解析：跳过空行、; / # 注释、[节名]；key=value 取第一个等号。</summary>
    public static class IniText
    {
        /// <summary>逐行回调，节名与键名均按原样给出（节名不含方括号）。</summary>
        public static void Each(string text, Action<string, string, string> visit)
        {
            if (string.IsNullOrEmpty(text) || visit == null) return;
            string section = "";
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r').Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[' && line[^1] == ']') { section = line[1..^1].Trim(); continue; }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                visit(section, line[..eq].Trim(), line[(eq + 1)..].Trim());
            }
        }

        public static Dictionary<string, string> Parse(string text)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Each(text, (_, k, v) => map[k] = v);
            return map;
        }

        /// <summary>只读某个节的 key=value；节名大小写不敏感。</summary>
        public static Dictionary<string, string> Section(string text, string section)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Each(text, (s, k, v) =>
            {
                if (string.Equals(s, section, StringComparison.OrdinalIgnoreCase)) map[k] = v;
            });
            return map;
        }
    }

    /// <summary>
    /// 一个配置字段的完整定义：键名、分组、注释、校验解析、序列化。
    /// 读写两端遍历同一份表，新增字段只改一处。
    /// </summary>
    public sealed class ConfigField
    {
        public string Key { get; }
        public string Group { get; }
        public string Comment { get; }
        public bool BlankBefore { get; }
        public Action<string> Apply { get; }
        public Func<string> Read { get; }

        public ConfigField(string key, string group, string comment, bool blankBefore,
                           Action<string> apply, Func<string> read)
        {
            Key = key;
            Group = group;
            Comment = comment;
            BlankBefore = blankBefore;
            Apply = apply;
            Read = read;
        }
    }

    /// <summary>字段表驱动的 ini 读写：默认值来自代码字段初值，写入按表顺序生成键值和注释。</summary>
    public static class ConfigStore
    {
        /// <summary>从 ini 文本批量应用字段；返回实际生效的键数。</summary>
        public static int Apply(IEnumerable<ConfigField> fields, string text)
        {
            var values = IniText.Parse(text);
            int n = 0;
            foreach (var f in fields)
                if (values.TryGetValue(f.Key, out var v)) { f.Apply(v); n++; }
            return n;
        }

        /// <summary>按表顺序生成 ini 行；header 原样输出，分组标题在组切换时插入。</summary>
        public static List<string> Serialize(IEnumerable<ConfigField> fields, string header)
        {
            var lines = new List<string>();
            if (!string.IsNullOrEmpty(header))
                lines.AddRange(header.Split('\n').Select(l => l.TrimEnd('\r')));
            string lastGroup = null;
            foreach (var f in fields)
            {
                if (!string.IsNullOrEmpty(f.Group) &&
                    !string.Equals(f.Group, lastGroup, StringComparison.Ordinal))
                {
                    lines.Add("");
                    lines.Add("; ===== " + f.Group + " =====");
                    lastGroup = f.Group;
                }
                else if (f.BlankBefore) lines.Add("");

                if (!string.IsNullOrEmpty(f.Comment))
                    foreach (var c in f.Comment.Split('\n')) lines.Add("; " + c.Trim());

                lines.Add(f.Key + "=" + f.Read());
            }
            return lines;
        }

        // ---- 常用解析辅助：集中校验口径 ----
        public static bool On(string v) => v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
        public static bool NotOff(string v) => !(v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase));
        public static string Bit(bool b) => b ? "1" : "0";

        public static bool TryDbl(string v, double min, double max, out double d)
            => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && d >= min && d <= max;

        public static bool TryInt(string v, int min, int max, out int i)
            => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out i) && i >= min && i <= max;

        public static string Dbl(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        public static string Dbl1(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        public static string Int(int v) => v.ToString(CultureInfo.InvariantCulture);

        public static string[] SplitList(string v)
            => v.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();
        public static string JoinList(IEnumerable<string> xs) => string.Join(",", xs);
    }
}
