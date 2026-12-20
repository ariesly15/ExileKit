using System;
using System.IO;
using System.Text;
using ExileKit.Core;
using Xunit;

namespace ExileKit.Tests
{
    /// <summary>
    /// 坐标三层合并：内置基准 → 用户自定义默认 → 用户配置。
    /// 覆盖优先级、未取点清除、非法值降级、大小写与注释处理，以及「还原默认」专用的两层合并。
    /// </summary>
    public class CoordinateConfigTests
    {
        /// <summary>每个用例独占一个 GUID 临时目录，只删自己创建的文件。</summary>
        sealed class TempIniSet : IDisposable
        {
            public string Dir { get; }
            public TempIniSet()
            {
                Dir = Path.Combine(Path.GetTempPath(),
                    "ExileKit.CoordTests." + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Dir);
            }
            public string Write(string name, string content)
            {
                var p = Path.Combine(Dir, name);
                File.WriteAllText(p, content, new UTF8Encoding(false));
                return p;
            }
            public string Missing(string name) => Path.Combine(Dir, name);
            public void Dispose()
            {
                try { Directory.Delete(Dir, true); } catch { }
            }
        }

        static string Points(params string[] lines)
            => "; 测试注释\n\n[Points]\n" + string.Join("\n", lines) + "\n";

        static CoordinateConfig.Point At(Dictionary<int, CoordinateConfig.Point> map, int id)
        {
            Assert.True(map.TryGetValue(id, out var p), $"缺少 point_{id}");
            return p;
        }

        [Fact]
        public void 三层合并_用户配置优先于自定义默认与内置基准()
        {
            using var t = new TempIniSet();
            var builtin = t.Write("builtin.ini", Points("point_0=10,20", "point_1=11,21"));
            var def = t.Write("default.ini", Points("point_0=30,40", "point_1=31,41"));
            var user = t.Write("user.ini", Points("point_0=50,60"));

            var m = CoordinateConfig.Merge(builtin, def, user);

            Assert.Equal(50, At(m, 0).X);
            Assert.Equal(60, At(m, 0).Y);
            Assert.Equal(31, At(m, 1).X);   // 用户没写 point_1 → 取自定义默认
            Assert.Equal(41, At(m, 1).Y);
        }

        [Fact]
        public void 用户配置未提及的点_保留自定义默认_否则保留内置基准()
        {
            using var t = new TempIniSet();
            var builtin = t.Write("builtin.ini", Points("point_2=1,2", "point_3=5,6"));
            var def = t.Write("default.ini", Points("point_2=3,4"));
            var user = t.Write("user.ini", Points("point_9=9,9"));

            var m = CoordinateConfig.Merge(builtin, def, user);

            Assert.Equal(new CoordinateConfig.Point(3, 4), At(m, 2));
            Assert.Equal(new CoordinateConfig.Point(5, 6), At(m, 3));
            Assert.Equal(new CoordinateConfig.Point(9, 9), At(m, 9));
        }

        [Fact]
        public void 用户配置的未取点标记_清除下层坐标()
        {
            using var t = new TempIniSet();
            var builtin = t.Write("builtin.ini", Points("point_4=7,8"));
            var def = t.Write("default.ini", Points("point_4=9,10"));
            var user = t.Write("user.ini", Points("point_4=-1,-1"));

            var m = CoordinateConfig.Merge(builtin, def, user);

            Assert.False(m.ContainsKey(4));
        }

        [Fact]
        public void 自定义默认的未取点标记_清除内置基准_用户可再取回()
        {
            using var t = new TempIniSet();
            var builtin = t.Write("builtin.ini", Points("point_5=11,12", "point_6=13,14"));
            var def = t.Write("default.ini", Points("point_5=-1,-1", "point_6=-1,-1"));
            var user = t.Write("user.ini", Points("point_6=32,33"));

            var m = CoordinateConfig.Merge(builtin, def, user);

            Assert.False(m.ContainsKey(5));                               // 用户也没写 → 保持清除
            Assert.Equal(new CoordinateConfig.Point(32, 33), At(m, 6));    // 用户重新取点 → 覆盖清除
        }

        [Theory]
        [InlineData("-5,12")]
        [InlineData("12,-5")]
        [InlineData("-1,-1")]
        public void 任一坐标为负都视为未取点(string value)
        {
            using var t = new TempIniSet();
            var builtin = t.Write("builtin.ini", Points("point_7=7,8"));
            var user = t.Write("user.ini", Points("point_7=" + value));

            var m = CoordinateConfig.Merge(builtin, null, user);

            Assert.False(m.ContainsKey(7));
        }

        [Fact]
        public void 非法坐标被忽略且不覆盖下层有效值()
        {
            using var t = new TempIniSet();
            var builtin = t.Write("builtin.ini", Points("point_8=13,14"));
            var user = t.Write("user.ini", Points("point_8=abc,def", "point_9=15", "point_10=16,17,18"));

            var m = CoordinateConfig.Merge(builtin, null, user);

            Assert.Equal(new CoordinateConfig.Point(13, 14), At(m, 8));
            Assert.False(m.ContainsKey(9));   // 缺第二个分量
            Assert.Equal(new CoordinateConfig.Point(16, 17), At(m, 10)); // 多余分量忽略
        }

        [Fact]
        public void 节名与键名大小写不敏感_注释及其它段被忽略()
        {
            using var t = new TempIniSet();
            var builtin = t.Write("builtin.ini",
                "; point_11=1,1\n# point_11=2,2\n\n[Draw]\npoint_11=3,3\n[points]\nPOINT_11=18,19\n");

            var m = CoordinateConfig.Merge(builtin, null, null);

            Assert.Equal(new CoordinateConfig.Point(18, 19), At(m, 11));
        }

        [Fact]
        public void 数值两侧空格可解析_同层重复键后者覆盖()
        {
            using var t = new TempIniSet();
            var user = t.Write("user.ini", Points("point_12= 20 , 21 ", "point_12=22,23"));

            var m = CoordinateConfig.Merge(null, null, user);

            Assert.Equal(new CoordinateConfig.Point(22, 23), At(m, 12));
        }

        [Fact]
        public void 文件缺失或为空按空层处理_不影响其它层()
        {
            using var t = new TempIniSet();
            var builtin = t.Write("builtin.ini", Points("point_13=24,25"));
            var empty = t.Write("empty.ini", "");

            var m = CoordinateConfig.Merge(builtin, t.Missing("none.ini"), empty);

            Assert.Equal(new CoordinateConfig.Point(24, 25), At(m, 13));
            Assert.Single(m);
        }

        [Fact]
        public void 损坏文件不影响其它层()
        {
            using var t = new TempIniSet();
            var builtin = t.Write("builtin.ini", Points("point_14=1,1", "garbage", "=2,2", "point_x=3,3", "point_15=26,27"));
            var user = t.Write("user.ini", "not-an-ini-file\n[Points]\npoint_14=28,29");

            var m = CoordinateConfig.Merge(builtin, null, user);

            Assert.Equal(new CoordinateConfig.Point(28, 29), At(m, 14));
            Assert.Equal(new CoordinateConfig.Point(26, 27), At(m, 15));
        }

        [Fact]
        public void MergeDefaults_只合并内置与自定义默认_不含用户配置()
        {
            using var t = new TempIniSet();
            var builtin = t.Write("builtin.ini", Points("point_16=24,25"));
            var def = t.Write("default.ini", Points("point_16=26,27"));
            var user = t.Write("user.ini", Points("point_16=28,29"));

            var m = CoordinateConfig.MergeDefaults(builtin, def);

            Assert.Equal(new CoordinateConfig.Point(26, 27), At(m, 16));
        }

        [Fact]
        public void 启动时跳过默认层_等价于内置加用户两层()
        {
            using var t = new TempIniSet();
            var builtin = t.Write("builtin.ini", Points("point_17=1,1"));
            var def = t.Write("default.ini", Points("point_17=2,2"));
            var user = t.Write("user.ini", Points("point_17=30,31"));

            // 窗口构造用 Merge(builtin, null, user)：用户自定义默认只用于「还原默认坐标」
            var startup = CoordinateConfig.Merge(builtin, null, user);
            var restore = CoordinateConfig.MergeDefaults(builtin, def);

            Assert.Equal(new CoordinateConfig.Point(30, 31), At(startup, 17));
            Assert.Equal(new CoordinateConfig.Point(2, 2), At(restore, 17));
        }

        [Fact]
        public void 内置基准全部缺失时_结果为空_不静默回退到旧坐标()
        {
            using var t = new TempIniSet();

            var m = CoordinateConfig.Merge(t.Missing("builtin.ini"), null, t.Missing("user.ini"));

            Assert.Empty(m);
        }
    }
}
