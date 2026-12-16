using System;
using System.IO;
using ExileKit.Core;
using Xunit;

namespace ExileKit.Tests
{
    /// <summary>原版备份清单。核心不变量：文件不存在 = 首次备份（空清单）；
    /// 文件存在但读不出/解析失败必须抛异常——静默退化成空清单会被写回管线当成「首次备份」，
    /// 把已打过补丁的索引盖章成原版基线，之后放行跨版本污染。</summary>
    public class BackupManifestTests : IDisposable
    {
        readonly string _root;

        public BackupManifestTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "exilekit-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { /* 测试临时目录，删不掉不影响结论 */ }
        }

        static ClientStamp Stamp(long len, long ticks, string version = "3.30.0.119") => new()
        {
            HasExe = true,
            ExeLength = len,
            ExeWriteUtcTicks = ticks,
            ClientVersion = version,
        };

        [Fact]
        public void 清单文件不存在_返回空实例()
        {
            var m = BackupManifest.Load(_root);

            Assert.NotNull(m);
            Assert.Empty(m.Entries);
            Assert.Equal("", m.Created);
            Assert.Equal(0, m.ExeWriteUtcTicks);
        }

        [Theory]
        [InlineData("{ not json")]
        [InlineData("null")]
        [InlineData("[]")]
        public void 清单损坏_抛异常而不是退化成空清单(string content)
        {
            File.WriteAllText(BackupManifest.PathOf(_root), content);
            Assert.Throws<InvalidDataException>(() => BackupManifest.Load(_root));
        }

        [Fact]
        public void Save_后_Load_往返一致()
        {
            var m = new BackupManifest { IndexHash = "abc" };
            m.Add("Bundles2/foo.bin", 123);
            m.Add(@"Bundles2\bar.bin", 456);
            m.Save(_root);

            var back = BackupManifest.Load(_root);

            Assert.Equal("abc", back.IndexHash);
            Assert.Equal(2, back.Entries.Count);
            Assert.Equal("Bundles2/foo.bin", back.Entries[0].Rel);   // 反斜杠统一成 /
            Assert.Equal(123, back.Entries[0].Size);
            Assert.Equal("Bundles2/bar.bin", back.Entries[1].Rel);
            Assert.Equal(456, back.Entries[1].Size);
            Assert.Equal(579, back.TotalSize);
            Assert.True(back.Has("Bundles2/FOO.BIN"));              // Has 大小写不敏感
            Assert.False(back.Has("Bundles2/missing.bin"));
        }

        [Fact]
        public void Save_不留临时文件()
        {
            var m = new BackupManifest();
            m.Add("a", 1);
            m.Save(_root);

            Assert.True(File.Exists(BackupManifest.PathOf(_root)));
            Assert.False(File.Exists(BackupManifest.PathOf(_root) + ".tmp"));
        }

        [Fact]
        public void Save_可覆盖已有清单()
        {
            var first = new BackupManifest();
            first.Add("old", 1);
            first.Save(_root);

            var second = new BackupManifest();
            second.Add("new", 2);
            second.Save(_root);

            var back = BackupManifest.Load(_root);
            Assert.Single(back.Entries);
            Assert.Equal("new", back.Entries[0].Rel);
        }

        [Fact]
        public void MatchesClient_exe_戳完全一致_适用()
        {
            var m = new BackupManifest();
            m.StampClient(Stamp(1000, 5000));

            Assert.True(m.MatchesClient(Stamp(1000, 5000), out _));
        }

        [Fact]
        public void MatchesClient_exe_长度变了_已失效()
        {
            var m = new BackupManifest();
            m.StampClient(Stamp(1000, 5000));

            Assert.False(m.MatchesClient(Stamp(1001, 5000), out string why));
            Assert.NotEqual("", why);
        }

        [Fact]
        public void MatchesClient_版本号变了_已失效()
        {
            var m = new BackupManifest();
            m.StampClient(Stamp(1000, 5000, "3.30.0.119"));

            Assert.False(m.MatchesClient(Stamp(1000, 5000, "3.31.0.1"), out _));
        }

        [Fact]
        public void MatchesClient_找不到_exe_无法判定()
        {
            var m = new BackupManifest();
            m.StampClient(Stamp(1000, 5000));

            Assert.Null(m.MatchesClient(new ClientStamp { HasExe = false }, out _));
            Assert.Null(m.MatchesClient(null, out _));
        }

        [Fact]
        public void StampClient_没有_exe_时什么都不写()
        {
            var m = new BackupManifest();
            m.StampClient(new ClientStamp { HasExe = false });

            Assert.Equal(0, m.ExeWriteUtcTicks);
            Assert.Equal(0, m.ExeLength);
            Assert.Equal("", m.ClientVersion);
        }

        [Fact]
        public void 旧备份无版本戳_exe_早于备份创建_推断为适用()
        {
            // 补丁写回不碰 exe，所以「exe 比备份还旧」= 备份建立之后客户端没被更新过。
            var m = new BackupManifest { Created = "2026-01-01 00:00:00" };
            long before = new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

            Assert.True(m.MatchesClient(Stamp(1000, before), out _));
        }

        [Fact]
        public void 旧备份无版本戳_exe_晚于备份创建_已失效()
        {
            var m = new BackupManifest { Created = "2026-01-01 00:00:00" };
            long after = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

            Assert.False(m.MatchesClient(Stamp(1000, after), out _));
        }

        [Fact]
        public void 既无版本戳也无创建时间_无法判定()
        {
            var m = new BackupManifest();

            Assert.Null(m.MatchesClient(Stamp(1000, 5000), out _));
        }
    }
}
