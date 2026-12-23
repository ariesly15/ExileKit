using ExileKit.Core;
using Xunit;

namespace ExileKit.Tests
{
    /// <summary>补丁纯净存档的适用性判定。目录相同还不够——index 指纹不一致说明游戏已更新，
    /// 旧纯净内容必须作废，否则「还原」会把上一版客户端的文件写进新版。</summary>
    public class PatchStoreTests
    {
        const string Dir = @"F:\game";

        [Fact]
        public void 目录不同_不适用()
        {
            var s = new PatchStore { GameDir = Dir, IndexHash = "h" };
            Assert.False(s.IsForGame(@"E:\other", "h"));
        }

        [Fact]
        public void 目录与指纹都一致_适用_且大小写不敏感()
        {
            var s = new PatchStore { GameDir = Dir, IndexHash = "h" };
            Assert.True(s.IsForGame(@"f:\GAME", "H"));
        }

        [Fact]
        public void 指纹不一致_不适用()
        {
            var s = new PatchStore { GameDir = Dir, IndexHash = "h1" };
            Assert.False(s.IsForGame(Dir, "h2"));
        }

        [Fact]
        public void 旧存档无指纹_按目录兼容()
        {
            // 旧格式存档没有指纹，写回时会补记；这里必须仍认目录，否则升级后全部失去还原能力。
            var s = new PatchStore { GameDir = Dir };
            Assert.True(s.IsForGame(Dir, "h2"));
        }

        [Fact]
        public void 未提供当前指纹_只比目录()
        {
            var s = new PatchStore { GameDir = Dir, IndexHash = "h1" };
            Assert.True(s.IsForGame(Dir));
        }

        [Fact]
        public void SetGame_null_归一成空串且不匹配任何目录()
        {
            var s = new PatchStore();
            s.SetGame(null);

            Assert.Equal("", s.GameDir);
            Assert.False(s.IsForGame(Dir));
        }

        [Fact]
        public void 新存档默认字段为空()
        {
            var s = new PatchStore();

            Assert.Equal("", s.GameDir);
            Assert.Equal("", s.IndexHash);
            Assert.Empty(s.Files);
            Assert.Empty(s.States);
        }

        [Fact]
        public void Json_往返序列化保留目录_指纹_纯净内容_状态()
        {
            // 回归 A6：曾因四个成员是公共字段，System.Text.Json 默认不序列化字段，
            // 导致 patchstore.json 恒为 {}，重启后关单项补丁无法还原客户端。
            var s = new PatchStore
            {
                GameDir = Dir,
                IndexHash = "abc123",
                Files = { ["metadata/foo.ao"] = Convert.ToBase64String(new byte[] { 1, 2, 3 }) },
                States = { ["nocorpse"] = "on" },
            };
            var json = System.Text.Json.JsonSerializer.Serialize(s,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = false });
            var back = System.Text.Json.JsonSerializer.Deserialize<PatchStore>(json);

            Assert.NotNull(back);
            Assert.Equal(Dir, back.GameDir);
            Assert.Equal("abc123", back.IndexHash);
            Assert.True(back.TryGetPristine("Metadata/Foo.ao", out var bytes));
            Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
            Assert.Equal("on", back.States["nocorpse"]);
        }
    }
}
