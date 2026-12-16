using System.Text;
using ExileKit.Core;
using Xunit;

namespace ExileKit.Tests
{
    /// <summary>路径预筛的三条硬规则。预筛只会多滤掉不可能命中的记录，绝不能漏命中——
    /// 漏命中在技能屏蔽里表现为「勾了却没屏蔽」，用户很难归因，所以这里逐条钉死。</summary>
    public class PathQueryTests
    {
        static string PrefixOf(string pattern)
        {
            var q = new PathQuery("t", pattern);
            return q.Prefix == null ? null : Encoding.UTF8.GetString(q.Prefix);
        }

        [Fact]
        public void 锚定模式_取字面前缀并启用首字节预筛()
        {
            var q = new PathQuery("t", "^metadata/effects/.*");

            Assert.True(q.Anchored);
            Assert.Equal("metadata/effects/", Encoding.UTF8.GetString(q.Prefix));
            Assert.NotNull(q.FirstBytes);
        }

        [Fact]
        public void 非锚定模式_仍取前缀但不启用首字节预筛()
        {
            // Regex.IsMatch 是「任意位置匹配」，非锚定模式只能用 IndexOf 预筛，不能用 StartsWith。
            var q = new PathQuery("t", "metadata/effects/.*");

            Assert.False(q.Anchored);
            Assert.Equal("metadata/effects/", Encoding.UTF8.GetString(q.Prefix));
            Assert.Null(q.FirstBytes);
        }

        [Fact]
        public void 反斜杠_A_锚定_同样按锚定处理()
        {
            var q = new PathQuery("t", @"\Afoo/bar");

            Assert.True(q.Anchored);
            Assert.Equal("foo/bar", Encoding.UTF8.GetString(q.Prefix));
        }

        [Fact]
        public void 顶层交替_放弃预筛()
        {
            // ^foo|bar ＝ (^foo)|(bar)：字面前缀只对第一支成立，拿它预筛会漏掉 bar 分支。
            var q = new PathQuery("t", "^foo|bar");

            Assert.True(q.Anchored);
            Assert.Null(q.Prefix);
            Assert.Null(q.FirstBytes);
        }

        [Fact]
        public void 括号内的交替_不属于顶层_仍可预筛()
        {
            var q = new PathQuery("t", "^foo(bar|baz)");

            Assert.Equal("foo", Encoding.UTF8.GetString(q.Prefix));
        }

        [Fact]
        public void 字符类里的竖线_不算交替()
        {
            // 前缀在 [ 处就停了，所以 Prefix 为 null；但结论是「没有顶层交替」，不是「放弃预筛」。
            Assert.False(PathQuery.HasTopLevelAlternation("^[a|b]c"));
            Assert.Null(PrefixOf("^[a|b]c"));
        }

        [Fact]
        public void 转义竖线_不算交替_并作为字面量进入前缀()
        {
            Assert.False(PathQuery.HasTopLevelAlternation(@"^foo\|bar"));
            Assert.Equal("foo|bar", PrefixOf(@"^foo\|bar"));
        }

        [Fact]
        public void 反斜杠加字母_立即停止前缀()
        {
            // \d \w \1 这类是字符类或反向引用，绝不能当字面量塞进前缀。
            Assert.Null(PathQuery.LiteralPrefix(@"\dabc", 0));
            Assert.Null(PrefixOf(@"^\dabc"));
        }

        [Fact]
        public void 前缀不足三字节_不做预筛()
        {
            // 两字节前缀的排除率太低，SearchValues/StartsWith 的开销反而不划算。
            Assert.Null(PrefixOf("^ab"));
            Assert.Equal("ab", PathQuery.LiteralPrefix("^ab", 1));
        }

        [Fact]
        public void 转义标点_作为字面量进入前缀()
            => Assert.Equal("a.b", PathQuery.LiteralPrefix(@"a\.b", 0));

        [Fact]
        public void 前缀统一转小写()
            => Assert.Equal("abc", PathQuery.LiteralPrefix("ABC", 0));

        [Fact]
        public void 空模式_返回_null()
            => Assert.Null(PathQuery.LiteralPrefix("", 0));

        [Fact]
        public void 起点越界_返回_null()
            => Assert.Null(PathQuery.LiteralPrefix("abc", 5));

        [Fact]
        public void 空模式_不预筛且不锚定()
        {
            var q = new PathQuery("t", "");

            Assert.False(q.Anchored);
            Assert.Null(q.Prefix);
        }

        [Theory]
        [InlineData("^foo|bar", true)]
        [InlineData("(a|b)|c", true)]
        [InlineData("a{1,2}|b", true)]
        [InlineData("^foo(bar|baz)", false)]
        [InlineData("^[a|b]c", false)]
        [InlineData(@"^foo\|bar", false)]
        [InlineData("^plain/path", false)]
        [InlineData("", false)]
        public void 顶层交替判定(string pattern, bool expected)
            => Assert.Equal(expected, PathQuery.HasTopLevelAlternation(pattern));
    }
}
