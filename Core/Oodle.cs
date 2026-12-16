#nullable enable
using System;
using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;

namespace ExileKit.Core
{
    /// <summary>Oodle 压缩库封装。oo2core.dll 随程序发布，与 exe 同目录
    /// （老枚举：Mermaid=9）。Decompress 为 14 参签名。</summary>
    public sealed class Oodle
    {
        [DllImport("oo2core.dll", EntryPoint = "OodleLZ_Decompress", CallingConvention = CallingConvention.Cdecl)]
        static extern long OodleLZ_Decompress(byte[] src, long srcLen, byte[] dst, long dstLen,
            int fuzzSafe, int checkCRC, int verbosity,
            IntPtr decBufBase, long decBufSize, IntPtr fpCallback, IntPtr callbackUserData,
            IntPtr decoder, IntPtr threadPhases, long pHalf);

        [DllImport("oo2core.dll", EntryPoint = "OodleLZ_Compress", CallingConvention = CallingConvention.Cdecl)]
        static extern long OodleLZ_Compress(int codec, byte[] src, long srcLen, byte[] dst, int level,
            IntPtr lpOptions, long lpOptionsSize, IntPtr pScratch, long scratchSize,
            IntPtr fpCallback, IntPtr callbackUserData, IntPtr threadPhases);

        /// <summary>只在程序目录（含一级子目录）里找 oo2core*.dll。</summary>
        public static string FindDll()
        {
            foreach (var p in Scan(AppDomain.CurrentDomain.BaseDirectory))
                if (File.Exists(p)) return p;
            throw new FileNotFoundException("未找到 oo2core.dll，请确认它与程序放在同一目录");
        }

        /// <summary>在目录及其一级子目录里找 oo2core*.dll。</summary>
        static System.Collections.Generic.List<string> Scan(string dir)
        {
            var list = new System.Collections.Generic.List<string>();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return list;
            list.AddRange(SafeGetFiles(dir, "oo2core*.dll"));
            foreach (var sd in SafeGetDirs(dir))
                list.AddRange(SafeGetFiles(sd, "oo2core*.dll"));
            return list;
        }

        static string[] SafeGetFiles(string dir, string pattern)
        {
            try { return Directory.GetFiles(dir, pattern); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return Array.Empty<string>(); }
        }

        static string[] SafeGetDirs(string dir)
        {
            try { return Directory.GetDirectories(dir); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return Array.Empty<string>(); }
        }

        /// <summary>提前 LoadLibrary 绝对路径，之后 DllImport("oo2core.dll") 即可解析。</summary>
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibrary(string path);

        public static void Load(string dllPath)
        {
            if (LoadLibrary(dllPath) == IntPtr.Zero)
                throw new InvalidOperationException("加载 Oodle dll 失败: " + dllPath);
        }

        public byte[] Decompress(byte[] src, int uncompressedSize)
        {
            var dst = new byte[uncompressedSize];
            long n = OodleLZ_Decompress(src, src.Length, dst, uncompressedSize,
                1, 0, 0, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0);
            if (n != uncompressedSize)
                throw new IOException($"Oodle 解压失败: got {n}, want {uncompressedSize}");
            return dst;
        }

        /// <summary>解压到调用方提供的缓冲（dst.Length 必须 &gt;= uncompressedSize），返回实际长度。
        /// 配合 ArrayPool 复用 256KB chunk 缓冲：原来每解压一个 chunk 就在 LOH 上新建一个
        /// 256KB 数组（>85KB 即 LOH），一次写回几万个 chunk 会持续制造 LOH 垃圾与压缩压力。</summary>
        public int DecompressInto(byte[] src, int srcLen, byte[] dst, int uncompressedSize)
        {
            long n = OodleLZ_Decompress(src, srcLen, dst, uncompressedSize,
                1, 0, 0, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0);
            if (n != uncompressedSize)
                throw new IOException($"Oodle 解压失败: got {n}, want {uncompressedSize}");
            return (int)n;
        }

        /// <summary>codec: 本 dll 枚举 8=Kraken 9=Mermaid 13=Leviathan；level 4=Normal。</summary>
        public byte[] Compress(byte[] src, int codec = 9, int level = 4)
        {
            var dst = new byte[src.Length + 65536];
            long n = OodleLZ_Compress(codec, src, src.Length, dst, level,
                IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (n <= 0) throw new IOException("Oodle 压缩失败");
            var outp = new byte[n];
            Buffer.BlockCopy(dst, 0, outp, 0, (int)n);
            return outp;
        }

        /// <summary>压缩到 ArrayPool 缓冲，返回 (缓冲, 实际长度)。缓冲长度可能大于实际长度，
        /// 调用方用完必须 ArrayPool&lt;byte&gt;.Shared.Return(buf)。
        /// 省掉 Compress() 里「先分配 srcLen+64KB 再拷贝成精确长度数组」的两份 LOH 分配。</summary>
        public (byte[] buf, int len) CompressRented(byte[] src, int srcLen, int codec = 9, int level = 4)
        {
            var dst = ArrayPool<byte>.Shared.Rent(srcLen + 65536);
            long n = OodleLZ_Compress(codec, src, srcLen, dst, level,
                IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (n <= 0) { ArrayPool<byte>.Shared.Return(dst); throw new IOException("Oodle 压缩失败"); }
            return (dst, (int)n);
        }
    }
}
