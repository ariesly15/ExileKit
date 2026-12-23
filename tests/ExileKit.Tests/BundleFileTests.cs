using System;
using System.IO;
using ExileKit.Core;
using Xunit;

namespace ExileKit.Tests
{
    /// <summary>bundle 头解析的边界。真实客户端最大包 570MB / 256KB ≈ 2227 个 chunk，
    /// 这里只验证「合法头读得对、非法头一律抛 IOException 而不是分配上亿个 int」。</summary>
    public class BundleFileTests
    {
        const int ChunkSizeDefault = 256 * 1024;

        /// <summary>60 字节头 + chunkCount*4 尺寸表 + chunk 数据（长度 = 各 chunk 尺寸之和）。</summary>
        static byte[] MakeBundle(int unc, int comp, int headSize, int codec,
                                 int chunkCount, int chunkSize, int[] chunkSizes)
        {
            int dataLen = 0;
            foreach (int s in chunkSizes) dataLen += s;
            var buf = new byte[60 + chunkCount * 4 + dataLen];
            Put(buf, 0, unc);
            Put(buf, 4, comp);
            Put(buf, 8, headSize);
            Put(buf, 12, codec);
            Put(buf, 16, 1);   // Unknown，客户端里恒为 1
            Put(buf, 36, chunkCount);
            Put(buf, 40, chunkSize);
            for (int i = 0; i < chunkCount && i < chunkSizes.Length; i++)
                Put(buf, 60 + i * 4, chunkSizes[i]);
            return buf;
        }

        static void Put(byte[] buf, int off, int v) => BitConverter.GetBytes(v).CopyTo(buf, off);

        static byte[] ValidBundle() =>
            MakeBundle(1000, 8, 56, 9, 2, ChunkSizeDefault, new[] { 4, 4 });

        [Fact]
        public void 合法头_解析出各字段与_chunk_偏移()
        {
            using var b = new BundleFile(ValidBundle(), null);

            Assert.Equal(1000, b.UncompressedSize);
            Assert.Equal(8, b.CompressedSize);
            Assert.Equal(56, b.HeadSize);
            Assert.Equal(9, b.Compressor);
            Assert.Equal(1, b.Unknown);
            Assert.Equal(2, b.ChunkCount);
            Assert.Equal(ChunkSizeDefault, b.ChunkSize);
            Assert.Equal(new[] { 4, 4 }, b.ChunkSizes);
            // chunk 数据从 60 + 2*4 = 68 开始，逐个按尺寸表累加
            Assert.Equal(68, b.ChunkOffsets[0]);
            Assert.Equal(72, b.ChunkOffsets[1]);
            Assert.False(b.IsMapped);
        }

        [Fact]
        public void 数据不足_60_字节_抛异常()
            => Assert.Throws<IOException>(() => new BundleFile(new byte[59], null));

        [Theory]
        [InlineData(-1)]
        [InlineData(-1000)]
        public void chunk_数为负_抛异常(int chunkCount)
        {
            var data = ValidBundle();
            Put(data, 36, chunkCount);   // 只改头，不按负数去分配尺寸表
            Assert.Throws<IOException>(() => new BundleFile(data, null));
        }

        [Fact]
        public void chunk_数为_0_合法且尺寸表为空()
        {
            // 0 个 chunk 不在「< 0」的拦截范围内，尺寸表与偏移表都应是空数组。
            var data = MakeBundle(1000, 0, 48, 9, 0, ChunkSizeDefault, Array.Empty<int>());
            using var b = new BundleFile(data, null);
            Assert.Equal(0, b.ChunkCount);
            Assert.Empty(b.ChunkSizes);
            Assert.Empty(b.ChunkOffsets);
        }

        [Fact]
        public void chunk_数超过硬上限_抛异常而不是分配上亿个_int()
        {
            // MaxChunkCount = 1_000_000；超限时必须抛 IOException，
            // 否则两次 new int[ChunkCount] 会一次吃掉约 8MB×2，损坏头里更大的值更糟。
            var data = ValidBundle();
            Put(data, 36, 1_000_001);
            Assert.Throws<IOException>(() => new BundleFile(data, null));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void chunkSize_非正_抛异常(int chunkSize)
        {
            var data = ValidBundle();
            Put(data, 40, chunkSize);
            Assert.Throws<IOException>(() => new BundleFile(data, null));
        }

        [Fact]
        public void 压缩长度超出实际数据_抛异常()
        {
            // 头里声称 1000 字节压缩数据，实际只有 8 字节 → 数据不完整。
            var data = MakeBundle(1000, 1000, 56, 9, 2, ChunkSizeDefault, new[] { 4, 4 });
            Assert.Throws<IOException>(() => new BundleFile(data, null));
        }

        [Theory]
        [InlineData(-1, 8)]          // 负 CompressedSize 会绕过截断检查
        [InlineData(0, 8)]           // UncompressedSize 必须为正，否则 ReadAll 分配 0
        [InlineData(int.MaxValue, 8)] // 损坏头不能让 ReadAll 分配 2GB
        public void 头长度非法_抛异常(int unc, int comp)
        {
            var data = MakeBundle(1000, 8, 56, 9, 2, ChunkSizeDefault, new[] { 4, 4 });
            Put(data, 0, unc);
            Put(data, 4, comp);
            Assert.Throws<IOException>(() => new BundleFile(data, null));
        }

        [Fact]
        public void chunk_尺寸为负或超出数据_抛异常()
        {
            var data = MakeBundle(1000, 8, 56, 9, 2, ChunkSizeDefault, new[] { 4, 4 });
            Put(data, 60, -1);
            Assert.Throws<IOException>(() => new BundleFile(data, null));
            Put(data, 60, 1000000);
            Assert.Throws<IOException>(() => new BundleFile(data, null));
        }

        [Fact]
        public void 索引头_bundle_数巨大_抛异常而不是_OOM()
        {
            var data = new byte[64];
            BitConverter.GetBytes(500_000_000u).CopyTo(data, 0);
            Assert.Throws<IOException>(() => new BundleIndex(data, @"F:\game", null, light: true));
        }

        [Fact]
        public void 索引头_目录数溢出_抛异常()
        {
            // 0 bundle + 0 files + nDirs=0x7FFFFFFF：旧代码 (int)nDirs * 20 会溢出成负数
            var data = new byte[16];
            BitConverter.GetBytes(0x7FFFFFFFu).CopyTo(data, 8);
            Assert.Throws<IOException>(() => new BundleIndex(data, @"F:\game", null, light: true));
        }

        [Fact]
        public void LooksLikeBundle_合法头返回_true()
            => Assert.True(BundleFile.LooksLikeBundle(ValidBundle()));

        [Fact]
        public void LooksLikeBundle_短数据返回_false()
            => Assert.False(BundleFile.LooksLikeBundle(new byte[59]));

        [Fact]
        public void LooksLikeBundle_headSize_与_chunk_数不符返回_false()
        {
            // LooksLikeBundle 要求 headSize == 48 + chunkCount*4，解析器本身不查这一项。
            var data = MakeBundle(1000, 8, 999, 9, 2, ChunkSizeDefault, new[] { 4, 4 });
            Assert.False(BundleFile.LooksLikeBundle(data));
        }

        [Theory]
        [InlineData(0, true)]    // 未压缩大小必须为正
        [InlineData(17, false)]  // 压缩器编号超出 0~16
        public void LooksLikeBundle_非法字段返回_false(int value, bool isUncompressedSize)
        {
            var data = ValidBundle();
            Put(data, isUncompressedSize ? 0 : 12, value);
            Assert.False(BundleFile.LooksLikeBundle(data));
        }
    }
}
