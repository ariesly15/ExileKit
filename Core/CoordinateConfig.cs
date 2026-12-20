using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ExileKit.Core
{
    /// <summary>
    /// 坐标调试的三层配置合并（纯逻辑，无 WPF 依赖，便于单元测试）。
    ///
    /// 层与优先级（后者覆盖前者）：
    ///   1. 内置基准   Assets/coordinate_debug_builtin.ini（随程序发布，只读）
    ///   2. 用户自定义默认 coordinate_debug_default.ini（「设置当前坐标为默认」生成）
    ///   3. 用户配置   coordinate_debug.ini（取点 / 微调实时写回）
    ///
    /// 约定：point_N=x,y 为 1080 高度基准；任一坐标为负数（惯例 -1,-1）表示该项未取点，
    /// 在合并结果中移除该项；非法数值/其它段/其它键一律忽略，不影响下层已合并的值。
    /// </summary>
    public static class CoordinateConfig
    {
        /// <summary>一个已解析的坐标点（1080 基准）。</summary>
        public readonly struct Point
        {
            public Point(int x, int y) { X = x; Y = y; }
            public int X { get; }
            public int Y { get; }
            public override string ToString() => $"({X},{Y})";
        }

        /// <summary>
        /// 读取单个 ini 的 [Points] 段；返回 point_N → 坐标。
        /// 负坐标会保留在结果中作为「清除标记」，由 ApplyLayer 统一从结果里移除。
        /// 文件不存在、读取失败、内容损坏均按空层处理，不抛异常。
        /// </summary>
        public static Dictionary<int, Point> ReadPoints(string path)
        {
            var map = new Dictionary<int, Point>();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return map;
            try
            {
                var section = IniText.Section(File.ReadAllText(path, Encoding.UTF8), "Points");
                foreach (var kv in section)
                {
                    if (!kv.Key.StartsWith("point_", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!int.TryParse(kv.Key.Substring(6), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out int id)) continue;
                    var parts = kv.Value.Split(',');
                    if (parts.Length < 2) continue;
                    if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
                        !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)) continue;
                    map[id] = new Point(x, y);
                }
            }
            catch { /* 损坏文件按空层处理，保留下层已合并的值 */ }
            return map;
        }

        /// <summary>把一层叠加到结果上：有效点覆盖，负坐标清除。</summary>
        static void ApplyLayer(Dictionary<int, Point> result, string path)
        {
            foreach (var kv in ReadPoints(path))
            {
                if (kv.Value.X < 0 || kv.Value.Y < 0) result.Remove(kv.Key);
                else result[kv.Key] = kv.Value;
            }
        }

        /// <summary>
        /// 三层合并后的最终点位。defaultPath 传 null 表示启动时跳过用户自定义默认
        /// （该层只参与「还原默认坐标」，不作为启动覆盖）。
        /// </summary>
        public static Dictionary<int, Point> Merge(string builtinPath, string defaultPath, string userPath)
        {
            var result = new Dictionary<int, Point>();
            ApplyLayer(result, builtinPath);
            ApplyLayer(result, defaultPath);
            ApplyLayer(result, userPath);
            return result;
        }

        /// <summary>「还原默认坐标」用：内置基准 → 用户自定义默认，不含用户配置。</summary>
        public static Dictionary<int, Point> MergeDefaults(string builtinPath, string defaultPath)
        {
            var result = new Dictionary<int, Point>();
            ApplyLayer(result, builtinPath);
            ApplyLayer(result, defaultPath);
            return result;
        }
    }
}
