#nullable enable
using System;

namespace ExileKit.Core
{
    /// <summary>_.index.bin 文件路径哈希（libbundle3 算法 1）。
    /// 与 E-farm worker.js zs() 逐位一致，已用 monstervarieties 记录验证。</summary>
    public static class NameHash
    {
        static uint Imul(uint a, uint b) => unchecked(a * b);
        static uint HiMul(uint a, uint b) => (uint)(((ulong)a * b) >> 32);

        public static ulong Compute(byte[] data) => Compute(data, 0, data?.Length ?? 0);

        /// <summary>对 data 的 [offset, offset+len) 区间计算哈希（避免切片分配）。</summary>
        public static ulong Compute(byte[] data, int offset, int len)
        {
            if (data == null || len <= 0) return 0xF42A94E69CFF42FEUL;
            var seg = new byte[len];
            Buffer.BlockCopy(data, offset, seg, 0, len);
            return ComputeCore(seg);
        }

        static ulong ComputeCore(byte[] data)
        {
            if (data == null || data.Length == 0) return 0xF42A94E69CFF42FEUL;
            int t = data.Length;
            if (data[t - 1] == 47) t--;               // 去尾部 '/'
            const uint n = 1540483477, i = 3332679571;
            uint seedLow = 0x1337B33F, seedHigh = 0;
            uint s = seedLow ^ Imul((uint)t, n);
            uint o = seedHigh ^ unchecked(HiMul((uint)t, n) + Imul((uint)t, i));
            int h = 0;
            for (int c = 0; c < t / 8; c++)
            {
                h = c * 8;
                uint d = BitConverter.ToUInt32(data, h);
                uint u = BitConverter.ToUInt32(data, h + 4);
                uint p = unchecked(HiMul(d, n) + Imul(d, i) + Imul(u, n));
                d = Imul(d, n);
                u = p;
                d = d ^ (u >> 15);
                p = unchecked(HiMul(d, n) + Imul(d, i) + Imul(u, n));
                d = Imul(d, n);
                u = p;
                s ^= d;
                o ^= u;
                p = unchecked(HiMul(s, n) + Imul(s, i) + Imul(o, n));
                s = Imul(s, n);
                o = p;
            }
            int l = t % 8;
            if (l > 0)
            {
                uint c2 = 0, h2 = 0;
                int b2 = (t / 8) * 8;
                for (int p2 = 0; p2 < l; p2++)
                {
                    if (p2 < 4) c2 |= (uint)(data[b2 + p2] << (p2 * 8));
                    else h2 |= (uint)(data[b2 + p2] << ((p2 - 4) * 8));
                }
                s ^= c2;
                o ^= h2;
                uint u2 = unchecked(HiMul(s, n) + Imul(s, i) + Imul(o, n));
                s = Imul(s, n);
                o = u2;
            }
            s ^= o >> 15;
            uint f = unchecked(HiMul(s, n) + Imul(s, i) + Imul(o, n));
            s = Imul(s, n);
            o = f;
            s ^= o >> 15;
            return ((ulong)o << 32) | s;
        }

        public static ulong Compute(string path) => Compute(
            System.Text.Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
    }
}
