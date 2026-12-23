#nullable enable
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ExileKit.Core
{
    /// <summary>bundle 文件（60 字节头 + chunk 压缩大小表 + 顺序压缩块），布局与 E-farm Dn() 一致。</summary>
    public sealed class BundleFile : IDisposable
    {
        public int UncompressedSize;
        public int CompressedSize;
        public int HeadSize;
        public int Compressor;   // 0=裸数据, 9=Mermaid, 13=Leviathan ...
        public int Unknown;      // =1
        public int ChunkCount;
        public int ChunkSize;
        public int[] ChunkSizes = Array.Empty<int>();
        public int[] ChunkOffsets = Array.Empty<int>();
        readonly byte[]? _raw;   // 压缩数据（内存模式）；映射模式下为 null
        readonly Oodle _oodle;
        MemoryMappedFile? _mmf;   // 映射模式：只读，不把整包读进托管堆
        MemoryMappedViewAccessor? _view;

        const int ChunkSizeDefault = 256 * 1024;

        /// <summary>chunk 数硬上限。损坏的 header 里 CompressedSize 可能是负数或 0，
        /// 上面那条「60+count*4+comp > 数据长度」的完整性检查就拦不住上亿的 ChunkCount，
        /// 随后两次 new int[ChunkCount] 在最大 570MB 的包上会一次分配约 1.1GB。
        /// 真实客户端最大包 570MB / 256KB ≈ 2227 个 chunk，100 万远超任何合理值。</summary>
        const int MaxChunkCount = 1_000_000;
        /// <summary>解压后大小硬上限（1GB）。真实客户端最大包解压约 570MB，
        /// 损坏头里写 int.MaxValue 时 ReadAll 会直接分配 2GB 并 OOM。</summary>
        const int MaxUncompressedSize = 1 << 30;

        public BundleFile(byte[] data, Oodle oodle)
        {
            _oodle = oodle;
            _raw = data;
            if (data.Length < 60) throw new IOException("bundle 文件过小");
            UncompressedSize = BitConverter.ToInt32(data, 0);
            CompressedSize = BitConverter.ToInt32(data, 4);
            HeadSize = BitConverter.ToInt32(data, 8);
            Compressor = BitConverter.ToInt32(data, 12);
            Unknown = BitConverter.ToInt32(data, 16);
            ChunkCount = BitConverter.ToInt32(data, 36);
            ChunkSize = BitConverter.ToInt32(data, 40);
            if (ChunkCount < 0 || ChunkSize <= 0)
                throw new IOException($"bundle 头异常 chunkCount={ChunkCount}");
            if (ChunkCount > MaxChunkCount)
                throw new IOException($"bundle chunk 数超限 chunkCount={ChunkCount}");
            // 负 CompressedSize 会让下面的截断检查恒不成立；UncompressedSize 决定 ReadAll 的分配量。
            if (UncompressedSize <= 0 || UncompressedSize > MaxUncompressedSize || CompressedSize < 0)
                throw new IOException($"bundle 头异常 uncompressed={UncompressedSize} compressed={CompressedSize}");
            if (60L + ChunkCount * 4L + CompressedSize > data.Length)
                throw new IOException("bundle 数据不完整");
            ChunkSizes = new int[ChunkCount];
            ChunkOffsets = new int[ChunkCount];
            int spos = 60;                        // size 表游标
            int dpos = 60 + ChunkCount * 4;       // chunk 数据起始
            long sumChunks = 0;
            for (int i = 0; i < ChunkCount; i++)
            {
                int cs = BitConverter.ToInt32(data, spos); spos += 4;
                if (cs < 0) throw new IOException($"bundle chunk 尺寸异常 chunk[{i}]={cs}");
                sumChunks += cs;
                if (60L + ChunkCount * 4L + sumChunks > data.Length)
                    throw new IOException("bundle chunk 尺寸表超出实际数据");
                ChunkSizes[i] = cs;
                ChunkOffsets[i] = dpos;
                dpos += cs;
            }
        }

        /// <summary>只读映射模式：只解析文件头与 chunk 尺寸表，chunk 数据按需从映射里取。
        /// 批量解出少量文件时（状态检测 / 规划）不再为每个 bundle 把整包（约 18MB）读进 LOH：
        /// 一个文件通常只覆盖 1~2 个 chunk，实际读取量降到几百 KB。
        /// 失败时抛出异常，由调用方回退到 <see cref="BundleFile(byte[], Oodle)"/> 的整包读取。
        /// 句柄以 FileShare.ReadWrite|Delete 打开，不会阻塞后续的 Move/Copy 覆盖。</summary>
        public static BundleFile OpenMapped(string path, Oodle oodle)
        {
            var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            MemoryMappedFile? mmf = null;
            MemoryMappedViewAccessor? view = null;
            try
            {
                long len = fs.Length;
                if (len < 60) throw new IOException("bundle 文件过小");
                mmf = MemoryMappedFile.CreateFromFile(fs, null, 0, MemoryMappedFileAccess.Read,
                    HandleInheritability.None, leaveOpen: false);
                view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

                var head = new byte[60];
                view.ReadArray<byte>(0, head, 0, 60);
                int unc = BitConverter.ToInt32(head, 0);
                int comp = BitConverter.ToInt32(head, 4);
                int headSize = BitConverter.ToInt32(head, 8);
                int codec = BitConverter.ToInt32(head, 12);
                int unk = BitConverter.ToInt32(head, 16);
                int chunkCount = BitConverter.ToInt32(head, 36);
                int chunkSize = BitConverter.ToInt32(head, 40);
                if (chunkCount < 0 || chunkSize <= 0)
                    throw new IOException($"bundle 头异常 chunkCount={chunkCount}");
                if (chunkCount > MaxChunkCount)
                    throw new IOException($"bundle chunk 数超限 chunkCount={chunkCount}");
                if (unc <= 0 || unc > MaxUncompressedSize || comp < 0)
                    throw new IOException($"bundle 头异常 uncompressed={unc} compressed={comp}");
                if (60L + chunkCount * 4L + comp > len)
                    throw new IOException("bundle 数据不完整");

                var table = new byte[chunkCount * 4];
                if (table.Length > 0) view.ReadArray<byte>(60, table, 0, table.Length);
                var sizes = new int[chunkCount];
                var offsets = new int[chunkCount];
                int dpos = 60 + chunkCount * 4;
                long sumChunks = 0;
                for (int i = 0; i < chunkCount; i++)
                {
                    int cs = BitConverter.ToInt32(table, i * 4);
                    if (cs < 0) throw new IOException($"bundle chunk 尺寸异常 chunk[{i}]={cs}");
                    sumChunks += cs;
                    if (60L + chunkCount * 4L + sumChunks > len)
                        throw new IOException("bundle chunk 尺寸表超出实际数据");
                    sizes[i] = cs;
                    offsets[i] = dpos;
                    dpos += cs;
                }
                return new BundleFile(mmf, view, oodle)
                {
                    UncompressedSize = unc,
                    CompressedSize = comp,
                    HeadSize = headSize,
                    Compressor = codec,
                    Unknown = unk,
                    ChunkCount = chunkCount,
                    ChunkSize = chunkSize,
                    ChunkSizes = sizes,
                    ChunkOffsets = offsets,
                };
            }
            catch
            {
                view?.Dispose();
                mmf?.Dispose();
                fs.Dispose();
                throw;
            }
        }

        BundleFile(MemoryMappedFile mmf, MemoryMappedViewAccessor view, Oodle oodle)
        {
            _mmf = mmf;
            _view = view;
            _oodle = oodle;
            _raw = null;
        }

        /// <summary>压缩数据；映射模式下不可用（映射模式只支持只读解压）。</summary>
        byte[] RawOrThrow => _raw ?? throw new InvalidOperationException("映射模式的 BundleFile 只支持只读解压");

        /// <summary>是否只读映射模式（chunk 数据按需从文件映射读取）。</summary>
        public bool IsMapped => _raw == null;

        public void Dispose()
        {
            var v = _view; _view = null;
            var m = _mmf; _mmf = null;
            v?.Dispose();
            m?.Dispose();
        }

        /// <summary>解压第 idx 个 chunk 到 ArrayPool 缓冲，返回 (缓冲, 实际长度)。
        /// 缓冲长度可能大于实际长度，调用方用完必须 ArrayPool&lt;byte&gt;.Shared.Return(buf)。
        /// 原来每块都 new byte[256KB]（>85KB 即 LOH），一次写回几万个 chunk 会持续堆 LOH 垃圾。</summary>
        public (byte[] buf, int len) ReadChunkRented(int idx)
        {
            int off = ChunkOffsets[idx], size = ChunkSizes[idx];
            int unc = idx == ChunkCount - 1
                ? UncompressedSize - ChunkSize * (ChunkCount - 1)
                : ChunkSize;
            var src = ArrayPool<byte>.Shared.Rent(size);
            bool keepSrc = false;
            try
            {
                if (_raw != null) Buffer.BlockCopy(_raw, off, src, 0, size);
                else
                {
                    // 映射模式：越界要抛 IOException（上层回退整包读取），不能抛 ArgumentOutOfRange
                    var view = _view ?? throw new InvalidOperationException("映射模式的 BundleFile 缺少视图句柄");
                    if (off < 0 || size < 0 || (long)off + size > view.Capacity)
                        throw new IOException("bundle chunk 越界");
                    view.ReadArray<byte>(off, src, 0, size);
                }
                if (Compressor == 0) { keepSrc = true; return (src, size); }   // 裸数据块：原样返回
                var dst = ArrayPool<byte>.Shared.Rent(unc);
                try { _oodle.DecompressInto(src, size, dst, unc); }
                catch { ArrayPool<byte>.Shared.Return(dst); throw; }
                return (dst, unc);
            }
            finally { if (!keepSrc) ArrayPool<byte>.Shared.Return(src); }
        }

        public byte[] ReadChunk(int idx)
        {
            var (buf, len) = ReadChunkRented(idx);
            try
            {
                var outp = new byte[len];
                Buffer.BlockCopy(buf, 0, outp, 0, len);
                return outp;
            }
            finally { ArrayPool<byte>.Shared.Return(buf); }
        }

        public byte[] ReadAll()
        {
            var outp = new byte[UncompressedSize];
            for (int i = 0; i < ChunkCount; i++)
            {
                var (buf, len) = ReadChunkRented(i);
                try { Buffer.BlockCopy(buf, 0, outp, i * ChunkSize, len); }
                finally { ArrayPool<byte>.Shared.Return(buf); }
            }
            return outp;
        }

        /// <summary>重新打包：未变化的 chunk 复用旧压缩数据，修改过的重新压缩。布局严格按 Dn()。
        /// 注意：oo2core 的压缩流自带 codec 标识，OodleLZ_Decompress 不接收 codec 参数，
        /// 所以新块统一用 9（Mermaid）压缩、头部保留原 Compressor 字段是安全的（实测客户端
        /// Compressor=12 仍能正常写回并被游戏读取）。切勿改成用 Compressor 当 codec——12 不在
        /// 本 dll 的有效 codec 枚举（8/9/13）内，会直接压缩失败。Compressor=0 表示整块裸数据，
        /// 此时必须原样写入，不能压缩，否则头字段与数据格式不符。</summary>
        public byte[] Save(byte[] uncompressed, Oodle oodle, int codec = 9, int level = 4)
        {
            int chunkSize = ChunkSize > 0 ? ChunkSize : ChunkSizeDefault;
            int chunkCount = Math.Max(1, (uncompressed.Length + chunkSize - 1) / chunkSize);
            int headSize = 48 + chunkCount * 4;
            var sizes = new int[chunkCount];
            var blobs = new byte[chunkCount][];
            for (int i = 0; i < chunkCount; i++)
            {
                int len = Math.Min(chunkSize, uncompressed.Length - i * chunkSize);
                var piece = new byte[len];
                Buffer.BlockCopy(uncompressed, i * chunkSize, piece, 0, len);
                byte[]? reused = null;
                if (i < ChunkCount)
                {
                    int oldUncStart = i * ChunkSize;
                    if (oldUncStart < UncompressedSize)
                    {
                        var oldU = ReadChunk(i);
                        if (oldU.Length == piece.Length)
                        {
                            bool same = true;
                            for (int k = 0; k < piece.Length; k++)
                                if (oldU[k] != piece[k]) { same = false; break; }
                            if (same) reused = new byte[ChunkSizes[i]];
                            if (reused != null)
                                Buffer.BlockCopy(RawOrThrow, ChunkOffsets[i], reused, 0, ChunkSizes[i]);
                        }
                    }
                }
                // Compressor=0 的 bundle 是裸数据块（ReadChunk 直接返回 raw），新块也必须裸写；
                // 其余情况用默认 9 压缩，与复用块混用无碍（每块自带 codec 标识）。
                blobs[i] = reused ?? (Compressor == 0 ? piece : oodle.Compress(piece, codec, level));
                sizes[i] = blobs[i].Length;
            }
            int compTotal = 0;
            foreach (var s in sizes) compTotal += s;
            int total = 60 + chunkCount * 4 + compTotal;
            var outp = new byte[total];
            Action<int, int> w32 = (off, v) => Buffer.BlockCopy(BitConverter.GetBytes(v), 0, outp, off, 4);
            Action<int, long> w64 = (off, v) => Buffer.BlockCopy(BitConverter.GetBytes(v), 0, outp, off, 8);
            w32(0, uncompressed.Length);
            w32(4, compTotal);
            w32(8, headSize);
            w32(12, Compressor);
            w32(16, Unknown);
            w64(20, uncompressed.Length);
            w64(28, compTotal);
            w32(36, chunkCount);
            w32(40, chunkSize);
            int pos = 60;
            for (int i = 0; i < chunkCount; i++) { w32(pos, sizes[i]); pos += 4; }
            for (int i = 0; i < chunkCount; i++)
            {
                Buffer.BlockCopy(blobs[i], 0, outp, pos, blobs[i].Length);
                pos += blobs[i].Length;
            }
            return outp;
        }

        /// <summary>流式重打包到 .tmp_patch。与 Save() 字节布局完全一致，但：
        /// 1) 复用调用方已解压的 pristine 数据比较，不再对每个 chunk 调 ReadChunk() 二次解压旧包；
        /// 2) 逐块比较/压缩后直接写盘，不构造 blobs[][] 与最终 outp[] 两份全量数组。
        /// 单包峰值由 C+2U+2S 降到约 C+U+S（C=压缩数据, U=解压数据, S=重压缩数据）。</summary>
        public void SaveToFile(byte[] uncompressed, byte[] pristine, Oodle oodle, string path,
            int codec = 9, int level = 4)
        {
            int chunkSize = ChunkSize > 0 ? ChunkSize : ChunkSizeDefault;
            int chunkCount = Math.Max(1, (uncompressed.Length + chunkSize - 1) / chunkSize);
            int headSize = 48 + chunkCount * 4;
            int headerLen = 60 + chunkCount * 4;
            byte[] raw = RawOrThrow;   // 复用未变化 chunk 的原压缩数据时要用

            // 复用同一块缓冲：原来每块 new byte[256KB]（LOH）+ 压缩时再分配 srcLen+64KB，
            // 一个 570MB 的包就是 2200 个 LOH 数组 × 2。现在全部走 ArrayPool。
            var scratch = ArrayPool<byte>.Shared.Rent(chunkSize);
            try
            {
                using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None,
                           64 * 1024, FileOptions.SequentialScan))
                {
                    fs.SetLength(headerLen);   // 头部与 size 表占位，最后回填
                    fs.Position = headerLen;

                    var sizes = new int[chunkCount];
                    int compTotal = 0;

                    for (int i = 0; i < chunkCount; i++)
                    {
                        int len = Math.Min(chunkSize, uncompressed.Length - i * chunkSize);
                        int reusedOff = -1, reusedLen = 0;

                        if (i < ChunkCount)
                        {
                            int oldUncStart = i * ChunkSize;
                            if (oldUncStart < UncompressedSize)
                            {
                                int oldLen = i == ChunkCount - 1
                                    ? UncompressedSize - ChunkSize * (ChunkCount - 1)
                                    : ChunkSize;
                                if (oldLen == len && oldUncStart + oldLen <= (pristine?.Length ?? 0))
                                {
                                    // 向量化逐块比较（Span.SequenceEqual），比逐字节 for 循环快一个量级
                                    if (uncompressed.AsSpan(i * chunkSize, len)
                                            .SequenceEqual(pristine.AsSpan(oldUncStart, len)))
                                    { reusedOff = ChunkOffsets[i]; reusedLen = ChunkSizes[i]; }
                                }
                                else if (oldLen == len && pristine == null)
                                {
                                    // 未提供已解压数据时保留 Save() 的兼容路径
                                    var (oldBuf, oldLen2) = ReadChunkRented(i);
                                    try
                                    {
                                        if (oldLen2 == len && uncompressed.AsSpan(i * chunkSize, len)
                                                .SequenceEqual(new ReadOnlySpan<byte>(oldBuf, 0, oldLen2)))
                                        { reusedOff = ChunkOffsets[i]; reusedLen = ChunkSizes[i]; }
                                    }
                                    finally { ArrayPool<byte>.Shared.Return(oldBuf); }
                                }
                            }
                        }

                        if (reusedLen > 0)
                        {
                            fs.Write(raw, reusedOff, reusedLen);   // 未变化的块直接写原压缩数据
                            sizes[i] = reusedLen;
                        }
                        else
                        {
                            Buffer.BlockCopy(uncompressed, i * chunkSize, scratch, 0, len);
                            if (Compressor == 0)
                            {
                                fs.Write(scratch, 0, len);   // 裸数据块：不能压缩
                                sizes[i] = len;
                            }
                            else
                            {
                                var (blob, blobLen) = oodle.CompressRented(scratch, len, codec, level);
                                try { fs.Write(blob, 0, blobLen); }
                                finally { ArrayPool<byte>.Shared.Return(blob); }
                                sizes[i] = blobLen;
                            }
                        }
                        compTotal += sizes[i];
                    }

                    // 回填头与尺寸表
                    var head = new byte[headerLen];
                    Action<int, int> w32 = (off, v) => Buffer.BlockCopy(BitConverter.GetBytes(v), 0, head, off, 4);
                    Action<int, long> w64 = (off, v) => Buffer.BlockCopy(BitConverter.GetBytes(v), 0, head, off, 8);
                    w32(0, uncompressed.Length);
                    w32(4, compTotal);
                    w32(8, headSize);
                    w32(12, Compressor);
                    w32(16, Unknown);
                    w64(20, uncompressed.Length);
                    w64(28, compTotal);
                    w32(36, chunkCount);
                    w32(40, chunkSize);
                    Buffer.BlockCopy(sizes, 0, head, 60, chunkCount * 4);
                    fs.Position = 0;
                    fs.Write(head, 0, head.Length);
                }
            }
            finally { ArrayPool<byte>.Shared.Return(scratch); }
        }

        public static bool LooksLikeBundle(byte[] data)
        {
            if (data.Length < 60) return false;
            int unc = BitConverter.ToInt32(data, 0);
            int comp = BitConverter.ToInt32(data, 4);
            int headSize = BitConverter.ToInt32(data, 8);
            int compId = BitConverter.ToInt32(data, 12);
            int cc = BitConverter.ToInt32(data, 36);
            int cs = BitConverter.ToInt32(data, 40);
            if (cc < 0 || cc > MaxChunkCount) return false;
            if (headSize != 48 + cc * 4) return false;
            if (cs <= 0 || cs > 64 * 1024 * 1024) return false;
            if (compId < 0 || compId > 16) return false;
            if (unc <= 0) return false;
            if (60L + cc * 4L + comp > data.Length) return false;
            return true;
        }
    }

    public sealed class IndexBundle
    {
        public string Path = "";          // index 内记录的路径
        public int UncompressedSize;
        public int Idx;
        public string? FilePath;          // 磁盘上实际文件（未定位到时为 null）
    }

    public sealed class IndexFileRecord
    {
        public ulong Hash64;
        public int BundleId;
        public int Offset;
        public int Size;
        /// <summary>路径在所属 BundleIndex 的 UTF-8 字节池中的偏移；-1 表示无路径。
        /// 300 万条路径若各存一个 string，光对象头就 74MB、UTF-16 字符 361MB；
        /// 改为共享池后常驻从 435MB 降到约 190MB。</summary>
        public int PathOff = -1;
        public int PathLen;
    }

    /// <summary>
    /// 一次遍历索引同时匹配多组路径正则的查询项。
    /// Prefix 是「匹配串必须以这些小写 UTF-8 字节开头」的字面前缀，直接在 UTF-8 字节池上比较：
    /// 不解码、不分配 string，绝大多数记录在首字节就被排除，只有通过预筛的记录才解码一次并跑正则。
    /// 技能屏蔽这类「每个条目各扫一遍 300 万条」的场景，从 N 次全量扫描降为 1 次。
    /// 注意：Regex.IsMatch 是「任意位置匹配」，所以只有锚定开头（^ / \A）的模式才用 StartsWith 预筛，
    /// 其余用 IndexOf（包含）预筛——两者都只会多滤掉不可能命中的记录，不会漏命中。
    /// </summary>
    public sealed class PathQuery
    {
        public string Name;
        public string Pattern;
        /// <summary>小写 UTF-8 字面前缀；null 表示不做预筛。</summary>
        public byte[]? Prefix;
        /// <summary>模式是否锚定字符串开头（^ 或 \A）：决定预筛用 StartsWith 还是 IndexOf。</summary>
        public bool Anchored;
        /// <summary>锚定模式下前缀首字节集合（SearchValues）：比整段 StartsWith 更早排除不相关路径。</summary>
        public System.Buffers.SearchValues<byte>? FirstBytes;
        /// <summary>只要命中任意一条就够（用于「路径是否存在」核对），全部命中后提前结束扫描。</summary>
        public bool AnyOnly;
        public readonly List<IndexFileRecord> Matches = new();

        public PathQuery(string name, string pattern, bool anyOnly = false)
        {
            Name = name;
            Pattern = pattern;
            AnyOnly = anyOnly;
            if (string.IsNullOrEmpty(pattern)) return;
            int start = 0;
            if (pattern.StartsWith(@"\A", StringComparison.Ordinal)) { Anchored = true; start = 2; }
            else if (pattern[0] == '^') { Anchored = true; start = 1; }
            // 顶层交替（^foo|bar ＝ (^foo)|(bar)）时，字面前缀只对第一支成立，
            // 拿它预筛会漏掉其它分支的命中 → 直接放弃预筛，保证结果与纯正则一致。
            if (HasTopLevelAlternation(pattern)) return;
            string? prefix = LiteralPrefix(pattern, start);
            if (prefix != null && prefix.Length >= 3)
            {
                Prefix = Encoding.UTF8.GetBytes(prefix);
                if (Anchored) FirstBytes = System.Buffers.SearchValues.Create(new byte[] { Prefix[0] });
            }
        }

        /// <summary>模式里是否存在「括号/字符类之外」的 | ：有则字面前缀不是所有匹配都必须包含，不能预筛。</summary>
        public static bool HasTopLevelAlternation(string pattern)
        {
            if (string.IsNullOrEmpty(pattern)) return false;
            int depth = 0;
            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];
                if (c == '\\') { i++; continue; }
                if (c == '(' || c == '[' || c == '{') depth++;
                else if (c == ')' || c == ']' || c == '}') depth--;
                else if (c == '|' && depth <= 0) return true;
            }
            return false;
        }

        /// <summary>取正则从 start 起的字面前缀（遇到元字符即停），用于字节级预筛；无前缀返回 null。
        /// 只把「反斜杠 + 标点」当字面量（Regex.Escape 就是这么转义的），
        /// 「反斜杠 + 字母/数字」（\d \w \1 等字符类或反向引用）一律停止，保证前缀一定是匹配串的前缀。</summary>
        public static string? LiteralPrefix(string pattern, int start = 0)
        {
            if (string.IsNullOrEmpty(pattern) || start >= pattern.Length) return null;
            var sb = new StringBuilder();
            for (int i = start; i < pattern.Length; i++)
            {
                char c = pattern[i];
                if (c == '\\')
                {
                    if (i + 1 >= pattern.Length) break;
                    char n = pattern[i + 1];
                    if (char.IsLetterOrDigit(n)) break;
                    sb.Append(n); i++;
                    continue;
                }
                if ("^$.*+?()[]{}|".IndexOf(c) >= 0) break;
                sb.Append(c);
            }
            string s = sb.ToString().ToLowerInvariant();
            return s.Length == 0 ? null : s;
        }
    }

    /// <summary>_.index.bin 解析：bundle 表 + 文件表(hash→bundle/offset/size) + 目录表 + 路径数据。
    /// 另记录写回所需的原始索引数据与各表偏移，支持改文件尺寸后原地改索引。</summary>
    public sealed class BundleIndex
    {
        public List<IndexBundle> Bundles = new();
        public Dictionary<ulong, IndexFileRecord> Files = new();
        public List<IndexFileRecord> FileList = new();
        public int DirCount;
        public bool HasPaths;   // 路径段解析成功（按正则定位文件依赖它）

        byte[] _rawIndex;                 // 解压后的索引原始数据
        long _fileTablePos;               // 文件表起始位置（每条 20B）
        long[] _bundleSizePos;            // bundle 表中每条 UncompressedSize 字段的偏移
        // 300 万条路径共享一个 UTF-8 字节池：原来是 300 万个独立 string（对象头 74MB +
        // UTF-16 字符 361MB = 435MB 常驻），改为池后约 190MB，且不再是 300 万个 GC 对象。
        byte[] _pathPool = new byte[1 << 20];
        int _pathPoolLen;

        /// <summary>路径池预分配用的「平均每条路径字节数」估算（实测平均约 63 字节，留 14% 余量）。</summary>
        const int AvgPathBytesEstimate = 72;

        /// <summary>解压后的索引原始数据（写回时原地改文件表/包表后重压缩）。</summary>
        public byte[] RawIndexData => _rawIndex;

        string _resolveGameDir;
        bool _lightInit;   // 轻量模式：跳过路径段与全量 bundle 定位，Extract 时按需解析

        /// <summary>light=true 用于「只读少量文件」的场景（例如从原版备份解纯净内容），
        /// 省掉路径段解压和成千上万个 bundle 的文件定位；Files 哈希表仍完整构建。</summary>
        public BundleIndex(byte[] data, string gameDir, Oodle? oodle, bool light = false)
        {
            // _.index.bin 本身通常是 bundle 容器：先解压得到索引数据
            if (oodle != null && BundleFile.LooksLikeBundle(data))
                data = new BundleFile(data, oodle).ReadAll();
            _rawIndex = data;
            _resolveGameDir = gameDir;
            _lightInit = light;

            // 损坏索引头（例如 nBundles=5 亿）绝不能先 new long[nBundles] 再检查长度：
            // 每条 bundle 记录至少 4(ln)+4(usz)=8 字节，下面按数据长度夹紧所有计数与偏移。
            if (data.Length < 4) throw new IOException("索引数据过小");
            int pos = 0;
            uint nBundles = BitConverter.ToUInt32(data, pos); pos += 4;
            if ((long)nBundles * 8L > data.Length - pos)
                throw new IOException($"索引 bundle 数超出数据长度 nBundles={nBundles}");
            _bundleSizePos = new long[nBundles];
            for (int i = 0; i < nBundles; i++)
            {
                if (pos + 8 > data.Length) throw new IOException("索引 bundle 表截断");
                int ln = BitConverter.ToInt32(data, pos); pos += 4;
                if (ln < 0 || ln > data.Length - pos - 4)
                    throw new IOException($"索引 bundle 路径长度异常 ln={ln}");
                var p = Encoding.UTF8.GetString(data, pos, ln); pos += ln;
                _bundleSizePos[i] = pos;
                int usz = BitConverter.ToInt32(data, pos); pos += 4;
                Bundles.Add(new IndexBundle { Path = p, UncompressedSize = usz, Idx = Bundles.Count });
            }
            if (pos + 4 > data.Length) throw new IOException("索引文件表截断");
            uint nFiles = BitConverter.ToUInt32(data, pos); pos += 4;
            if ((long)nFiles * 20L > data.Length - pos)
                throw new IOException($"索引文件数超出数据长度 nFiles={nFiles}");
            _fileTablePos = pos;
            for (int i = 0; i < nFiles; i++)
            {
                ulong h = BitConverter.ToUInt64(data, pos);
                int bid = BitConverter.ToInt32(data, pos + 8);
                int off = BitConverter.ToInt32(data, pos + 12);
                int sz = BitConverter.ToInt32(data, pos + 16);
                pos += 20;
                var rec = new IndexFileRecord { Hash64 = h, BundleId = bid, Offset = off, Size = sz };
                FileList.Add(rec);
                Files[h] = rec;
            }
            if (pos + 4 > data.Length) throw new IOException("索引目录表截断");
            uint nDirs = BitConverter.ToUInt32(data, pos); pos += 4;
            long dirBytes = (long)nDirs * 20L; // 目录段 20B/项（hash8+offset4+size4+recursiveSize4）
            if (dirBytes > data.Length - pos)
                throw new IOException($"索引目录数超出数据长度 nDirs={nDirs}");
            DirCount = (int)nDirs;
            int dirTablePos = pos;
            int blobPos = pos + (int)dirBytes;   // 已验证不越界，不会 int 溢出
            if (!light)
            {
                // 一次性预分配路径池，避免从 1MB 翻倍扩容到 200MB 时产生 8 个中间大数组
                // （累计约 255MB LOH 垃圾，压缩后碎片仍占 WS，实测反而比改造前高 256MB）。
                // 不够时 AppendPath 按刚需再扩一次。
                long poolCap = (long)nFiles * AvgPathBytesEstimate;
                if (poolCap < 1 << 20) poolCap = 1 << 20;
                if (poolCap > int.MaxValue) poolCap = int.MaxValue;
                _pathPool = new byte[(int)poolCap];
                TryParsePaths(data, dirTablePos, blobPos, (int)nFiles, oodle);
                // 目录段之后没有可识别数据时退回旧逻辑（仅目录计数）
                ResolveBundleFiles();
            }
        }

        /// <summary>
        /// 按 LibBundle3 标准算法解析路径段：尾部的 bundle 解压后是「指令流」，
        /// 按目录表切片执行——index==0 切换 Base（前缀累积）模式，index&gt;0 为
        /// 「引用第 index-1 个前缀 + 拼接 null 结尾文件名」，Base=false 时把
        /// 拼接结果按 NameHash 查文件表赋路径。
        /// </summary>
        void TryParsePaths(byte[] data, int dirTablePos, int blobPos, int nFiles, Oodle? oodle)
        {
            try
            {
                if (blobPos >= data.Length - 60 || DirCount <= 0) return;
                var rest = new byte[data.Length - blobPos];
                Buffer.BlockCopy(data, blobPos, rest, 0, rest.Length);
                byte[] blob = oodle != null && BundleFile.LooksLikeBundle(rest) ? new BundleFile(rest, oodle).ReadAll() : rest;
                if (blob == null || blob.Length < nFiles) return;

                int assigned = 0;
                var temp = new List<byte[]>(16);
                for (int d = 0; d < DirCount; d++)
                {
                    int rec = dirTablePos + d * 20;
                    int off = BitConverter.ToInt32(data, rec + 8);
                    int size = BitConverter.ToInt32(data, rec + 12);
                    if (off < 0 || size < 0 || off + size > blob.Length) continue;

                    bool isBase = false;
                    temp.Clear();
                    int ptr = off, end = off + size;
                    while (ptr + 4 <= end)
                    {
                        int index = BitConverter.ToInt32(blob, ptr); ptr += 4;
                        if (index == 0)
                        {
                            isBase = !isBase;
                            if (isBase) temp.Clear();
                            continue;
                        }
                        // 只在本条记录的 [ptr, end) 内找 NUL：原来越界搜到整块 blob，
                        // 记录被截断时会读到下一条记录的数据并拼出错误路径（正常记录内必有 NUL）。
                        int nul = blob.AsSpan(ptr, end - ptr).IndexOf((byte)0);
                        if (nul < 0) break;
                        int slen = nul;
                        index -= 1;
                        if (index < temp.Count)
                        {
                            var pref = temp[index];
                            var full = new byte[pref.Length + slen];
                            Buffer.BlockCopy(pref, 0, full, 0, pref.Length);
                            Buffer.BlockCopy(blob, ptr, full, pref.Length, slen);
                            if (isBase) temp.Add(full);
                            else if (Files.TryGetValue(NameHash.Compute(full), out var f2) && f2.PathOff < 0)
                            { AppendPath(f2, full, 0, full.Length); assigned++; }
                        }
                        else
                        {
                            if (isBase)
                            {
                                var str = new byte[slen];
                                Buffer.BlockCopy(blob, ptr, str, 0, slen);
                                temp.Add(str);
                            }
                            else if (Files.TryGetValue(NameHash.Compute(blob, ptr, slen), out var f2) && f2.PathOff < 0)
                            { AppendPath(f2, blob, ptr, slen); assigned++; }
                        }
                        ptr += nul + 1;
                    }
                }

                // 哈希校验通过率不足 90%：布局不认识，放弃
                if (nFiles == 0 || assigned * 10 < nFiles * 9) return;
                HasPaths = true;
            }
            catch { HasPaths = false; }
        }

        /// <summary>把一条路径的 UTF-8 字节小写化后追加到共享池，记录 (off,len)。
        /// 路径均为 ASCII，小写化直接对字节做 A-Z→a-z，避免生成 string。</summary>
        void AppendPath(IndexFileRecord rec, byte[] src, int srcOff, int len)
        {
            if (_pathPoolLen + len > _pathPool.Length)
            {
                // 按刚需扩容（预分配通常已足够），避免翻倍产生中间大数组
                long cap = (long)_pathPoolLen + len + (1 << 20);
                if (cap > int.MaxValue) cap = int.MaxValue;
                Array.Resize(ref _pathPool, (int)cap);
            }
            rec.PathOff = _pathPoolLen;
            rec.PathLen = len;
            for (int i = 0; i < len; i++)
            {
                byte c = src[srcOff + i];
                _pathPool[_pathPoolLen + i] = (c >= (byte)'A' && c <= (byte)'Z') ? (byte)(c + 32) : c;
            }
            _pathPoolLen += len;
        }

        /// <summary>按需把池中路径解码为 string（正则匹配之外的场景才调用）。无路径时返回 null。</summary>
        public string? GetPath(IndexFileRecord rec)
            => rec.PathOff < 0 ? null : Encoding.UTF8.GetString(_pathPool, rec.PathOff, rec.PathLen);

        /// <summary>把池中路径解码到调用方提供的 char 缓冲，返回长度（零分配）。</summary>
        int DecodePath(IndexFileRecord rec, ref char[] buf)
        {
            if (rec.PathOff < 0) return 0;
            if (buf.Length < rec.PathLen) buf = new char[rec.PathLen];
            return Encoding.UTF8.GetChars(_pathPool, rec.PathOff, rec.PathLen, buf, 0);
        }

        static int CountNulls(byte[] b)
        {
            int n = 0;
            for (int i = 0; i < b.Length; i++) if (b[i] == 0) n++;
            return n;
        }

        /// <summary>按路径正则列出索引内文件（依赖路径段解析成功）。返回小写路径。
        /// 路径存在共享 UTF-8 池中，匹配时解码到复用的 char 缓冲，避免 300 万次 string 分配。</summary>
        public List<string> FindByPattern(string pathPattern)
        {
            var outp = new List<string>();
            if (!HasPaths) return outp;
            var q = new PathQuery("find", pathPattern);
            ScanPaths(new[] { q });
            outp.Capacity = q.Matches.Count;
            // ScanPaths 只收 PathOff >= 0 的记录，命中项必有路径；null 合并只为满足可空标注
            foreach (var rec in q.Matches) outp.Add(GetPath(rec) ?? "");
            return outp;
        }

        /// <summary>与 FindByPattern 相同，但结果按 (bundle, offset) 排序。
        /// 批量逐文件解压时，2 槽 bundle 缓存要求同 bundle 文件连续命中；
        /// 若按文件表原顺序，粒子文件会在 6 个 200~570MB 的 Tiny 包间来回跳，
        /// 每个文件都触发整包重解压——实测 2400 个文件耗时 140s、内存冲到 15GB。</summary>
        public List<string> FindByPatternGrouped(string pathPattern)
        {
            if (!HasPaths) return new List<string>();
            var q = new PathQuery("find", pathPattern);
            ScanPaths(new[] { q });
            return ToGroupedPaths(q.Matches);
        }

        /// <summary>
        /// 一次遍历 FileList（300 万条）同时匹配多组查询：每条记录先按字节前缀预筛，
        /// 通过预筛的才解码一次并对相关查询跑正则。N 组模式从 N 次全量扫描降为 1 次。
        /// 命中结果写入各查询的 Matches（保持文件表原顺序）。
        /// </summary>
        public void ScanPaths(IReadOnlyList<PathQuery> queries, CancellationToken ct = default)
        {
            if (queries == null || queries.Count == 0) return;
            foreach (var q in queries) q.Matches.Clear();
            if (!HasPaths) return;

            var rxs = new Regex[queries.Count];
            var hit = new bool[queries.Count];   // AnyOnly 查询是否已命中（每项只算一次）
            int pending = 0;                     // 仍需命中的 AnyOnly 查询数
            for (int i = 0; i < queries.Count; i++)
            {
                rxs[i] = new Regex(queries[i].Pattern, RegexOptions.IgnoreCase);
                if (queries[i].AnyOnly) pending++;
            }
            // 只有全部查询都是 AnyOnly 时才允许提前结束：否则会把同批里需要完整结果的查询截断
            bool allAnyOnly = pending == queries.Count;

            char[] buf = new char[256];
            var list = FileList;
            int n = list.Count;
            for (int i = 0; i < n; i++)
            {
                if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
                var rec = list[i];
                if (rec.PathOff < 0) continue;
                var span = new ReadOnlySpan<byte>(_pathPool, rec.PathOff, rec.PathLen);
                int decoded = -1;
                for (int q = 0; q < queries.Count; q++)
                {
                    var query = queries[q];
                    if (query.Prefix != null)
                    {
                        // 锚定开头 → StartsWith（配合首字节 SearchValues 快速排除）；
                        // 未锚定 → IndexOf（Regex.IsMatch 任意位置匹配，不能按开头筛，否则会漏命中）
                        if (query.Anchored)
                        {
                            if (span.Length < query.Prefix.Length) continue;
                            // 锚定模式下 FirstBytes 一定非空；判空只为满足可空标注，漏判时退化为整段 StartsWith，
                            // 结果与带首字节预筛完全一致
                            var firstBytes = query.FirstBytes;
                            if (firstBytes != null && !firstBytes.Contains(span[0])) continue;
                            if (!span.StartsWith(query.Prefix)) continue;
                        }
                        else if (span.IndexOf(query.Prefix) < 0) continue;
                    }
                    if (decoded < 0) decoded = DecodePath(rec, ref buf);
                    if (!rxs[q].IsMatch(new ReadOnlySpan<char>(buf, 0, decoded))) continue;
                    query.Matches.Add(rec);
                    // 每项只扣一次 pending：否则一项命中多次会把计数扣到 0，导致后面的查询被误判为「不存在」
                    if (query.AnyOnly && !hit[q])
                    {
                        hit[q] = true;
                        if (--pending == 0 && allAnyOnly) return;
                    }
                }
            }
        }

        /// <summary>把命中记录按 (bundle, offset) 排序后解码成路径列表。</summary>
        public List<string> ToGroupedPaths(List<IndexFileRecord> matches)
        {
            matches.Sort((a, b) =>
            {
                int c = a.BundleId.CompareTo(b.BundleId);
                return c != 0 ? c : a.Offset.CompareTo(b.Offset);
            });
            var outp = new List<string>(matches.Count);
            // 入参来自 ScanPaths 的命中集，必有路径；null 合并只为满足可空标注
            foreach (var rec in matches) outp.Add(GetPath(rec) ?? "");
            return outp;
        }

        /// <summary>写回：更新某文件在索引文件表里的 offset/size（原地 8 字节）。</summary>
        public void PatchFileEntry(string path, int offset, int size)
        {
            var rec = FindFile(path) ?? throw new FileNotFoundException("index 中找不到: " + path);
            int idx = FileList.IndexOf(rec);
            PatchFileEntryAt(idx, offset, size);
        }

        /// <summary>写回：按记录序号更新文件表里的 offset/size（原地 8 字节）。</summary>
        public void PatchFileEntryAt(int idx, int offset, int size)
        {
            if (idx < 0 || idx >= FileList.Count) throw new IOException("内部错误：文件记录序号越界");
            int basePos = (int)_fileTablePos + idx * 20 + 12;
            Buffer.BlockCopy(BitConverter.GetBytes(offset), 0, _rawIndex, basePos, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(size), 0, _rawIndex, basePos + 4, 4);
            FileList[idx].Offset = offset;
            FileList[idx].Size = size;
        }

        /// <summary>写回：更新 bundle 表中的解压后总大小（原地 4 字节）。</summary>
        public void PatchBundleSize(int bundleId, int uncompressedSize)
        {
            if (bundleId < 0 || bundleId >= Bundles.Count) return;
            Buffer.BlockCopy(BitConverter.GetBytes(uncompressedSize), 0, _rawIndex, (int)_bundleSizePos[bundleId], 4);
            Bundles[bundleId].UncompressedSize = uncompressedSize;
        }

        void ResolveBundleFiles()
        {
            foreach (var b in Bundles) ResolveBundleFile(b.Idx);
        }

        // 大小写不敏感按文件名兜底时，每个 root 只枚举一次并缓存：
        // 未命中的 bundle 可能有成千上万个，原来每个都要把 root 全量 Directory.GetFiles 一遍。
        readonly Dictionary<string, string[]> _rootFileCache = new(StringComparer.OrdinalIgnoreCase);
        readonly object _rootFileCacheLock = new();

        string[] GetRootFilesCached(string root)
        {
            lock (_rootFileCacheLock)
            {
                if (_rootFileCache.TryGetValue(root, out var cached)) return cached;
                string[] files;
                try { files = Directory.GetFiles(root); }
                catch (IOException) { files = Array.Empty<string>(); }
                _rootFileCache[root] = files;
                return files;
            }
        }

        static string NormalizeDir(string dir)
        {
            string full = System.IO.Path.GetFullPath(dir);
            string root = System.IO.Path.GetPathRoot(full) ?? "";
            // GetFullPath 会保留输入的尾部分隔符，统一去掉（盘符/UNC 根除外），便于做前缀比较
            while (full.Length > root.Length &&
                   (full[^1] == System.IO.Path.DirectorySeparatorChar ||
                    full[^1] == System.IO.Path.AltDirectorySeparatorChar))
                full = full[..^1];
            return full;
        }

        /// <summary>候选路径是否落在游戏目录之内。b.Path 只做了 TrimStart('/')，
        /// 其中的 ".." 会让 Path.Combine(root, v) 逃出游戏目录——而解析出的 FilePath
        /// 会被当作备份与写入目标，程序还是以管理员权限运行的。</summary>
        static bool IsUnderGameDir(string gameDirFull, string candidate)
        {
            string full;
            try { full = System.IO.Path.GetFullPath(candidate); }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is IOException)
            { return false; }
            if (!full.StartsWith(gameDirFull, StringComparison.OrdinalIgnoreCase)) return false;
            if (full.Length == gameDirFull.Length) return true;
            // 游戏目录本身就是盘符/UNC 根（NormalizeDir 保留了它的尾分隔符）时，前缀已带边界
            char last = gameDirFull[^1];
            if (last == System.IO.Path.DirectorySeparatorChar || last == System.IO.Path.AltDirectorySeparatorChar)
                return true;
            // 分隔符边界：C:\game2 不能算在 C:\game 内
            char sep = full[gameDirFull.Length];
            return sep == System.IO.Path.DirectorySeparatorChar || sep == System.IO.Path.AltDirectorySeparatorChar;
        }

        /// <summary>解析单个 bundle 的本地文件路径。轻量索引只在 Extract 命中该 bundle 时调用，
        /// 避免为成千上万个并不存在的 bundle 反复做文件定位。</summary>
        void ResolveBundleFile(int bundleId)
        {
            if (bundleId < 0 || bundleId >= Bundles.Count) return;
            var b = Bundles[bundleId];
            if (b.FilePath != null) return;

            var roots = new List<string>();
            string? gameRoot = null;
            if (!string.IsNullOrEmpty(_resolveGameDir))
            {
                roots.Add(System.IO.Path.Combine(_resolveGameDir, "Bundles2"));
                roots.Add(_resolveGameDir);
                try { gameRoot = NormalizeDir(_resolveGameDir); } catch { gameRoot = null; }
            }
            var rel = b.Path.Replace('\\', '/').TrimStart('/');
            string[] variants = { rel, rel + ".bundle", rel + ".bundle.bin" };
            if (rel.StartsWith("bundles2/", StringComparison.OrdinalIgnoreCase))
            {
                var sub = rel.Substring("bundles2/".Length);
                variants = new[] { rel, rel + ".bundle", rel + ".bundle.bin", sub, sub + ".bundle.bin" };
            }
            foreach (var v in variants)
                foreach (var root in roots)
                {
                    var cand = System.IO.Path.Combine(root, v);
                    if (!File.Exists(cand)) continue;
                    if (gameRoot == null || !IsUnderGameDir(gameRoot, cand)) continue;   // 逃出游戏目录的候选直接跳过
                    b.FilePath = cand; return;
                }
            // 大小写不敏感按文件名兜底
            var name = System.IO.Path.GetFileName(rel).ToLowerInvariant();
            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                foreach (var fn in GetRootFilesCached(root))
                {
                    if (gameRoot == null || !IsUnderGameDir(gameRoot, fn)) continue;
                    var low = System.IO.Path.GetFileName(fn).ToLowerInvariant();
                    if (low == name || low == name + ".bin" ||
                        (low.StartsWith(name) && (low.EndsWith(".bundle") || low.EndsWith(".bundle.bin"))))
                    { b.FilePath = fn; return; }
                }
            }
        }

        public IndexFileRecord? FindFile(string path)
        {
            ulong h = NameHash.Compute(path.ToLowerInvariant());
            if (Files.TryGetValue(h, out var rec)) return rec;
            return null;
        }

        // 批量解压时的小缓存（文件表按 bundle 有序，相邻文件常同 bundle；只留 2 个防内存暴涨）。
        // 缓存的是压缩态 BundleFile（约 20MB/包），不是 ReadAll() 的整包解压结果（最大 448MB/包）；
        // 每个文件只解压覆盖它的 1~2 个 chunk（256KB），状态检测不再把 LOH 撑到 GB 级。
        // 缓存里现在可能是内存映射句柄：ClearExtractCache 会 Dispose 它们，而它在
        // InitPatchState 的后台 GC 任务里也会被调用，所以整个「取缓存→解压→淘汰」必须加锁，
        // 否则另一个线程 Dispose 掉正在读的映射会抛 ObjectDisposedException。
        readonly long[] _cacheIds = new long[2];
        readonly BundleFile?[] _cacheFiles = new BundleFile?[2];
        readonly object _cacheLock = new();

        /// <summary>解出索引内文件。useCache=true 用于批量操作（同 bundle 多文件避免重复读盘解压）。</summary>
        public byte[] Extract(string path, Oodle oodle, bool useCache = false)
        {
            var rec = FindFile(path) ?? throw new FileNotFoundException("index 中找不到: " + path);
            if (!useCache) return ExtractUncached(rec, oodle);
            lock (_cacheLock)
            {
                BundleFile? bf = null;
                for (int i = 0; i < _cacheIds.Length; i++)
                    if (_cacheIds[i] == rec.BundleId && _cacheFiles[i] != null) { bf = _cacheFiles[i]; break; }
                if (bf == null)
                {
                    bf = OpenBundleFor(rec, oodle);
                    int slot = _cacheIds[0] == rec.BundleId ? 0
                             : (_cacheIds[1] == rec.BundleId ? 1
                             : (_cacheFiles[0] == null ? 0 : _cacheFiles[1] == null ? 1 : 0));
                    _cacheFiles[slot]?.Dispose();   // 映射句柄必须显式释放，不能等 GC
                    _cacheIds[slot] = rec.BundleId;
                    _cacheFiles[slot] = bf;
                }
                try { return ExtractRange(bf, rec); }
                catch (IOException) when (bf.IsMapped)
                {
                    // 映射读取失败（chunk 越界 / 文件被截断）：淘汰这份缓存，回退整包读取
                    for (int i = 0; i < _cacheFiles.Length; i++)
                        if (ReferenceEquals(_cacheFiles[i], bf)) { _cacheFiles[i] = null; _cacheIds[i] = 0; }
                    bf.Dispose();
                    return ExtractUncached(rec, oodle);
                }
            }
        }

        /// <summary>不落缓存的单次解压（句柄用完即释放）。</summary>
        byte[] ExtractUncached(IndexFileRecord rec, Oodle oodle)
        {
            string bundlePath = ResolveBundlePath(rec);
            var bf = OpenBundle(bundlePath, oodle);
            try { return ExtractRange(bf, rec); }
            catch (IOException) when (bf.IsMapped)
            {
                // 映射读取失败（chunk 越界 / 文件被截断）：回退整包读取，与改造前行为一致
                bf.Dispose();
                using (var full = new BundleFile(File.ReadAllBytes(bundlePath), oodle))
                    return ExtractRange(full, rec);
            }
            finally { bf.Dispose(); }
        }

        string ResolveBundlePath(IndexFileRecord rec)
        {
            var bundle = Bundles[rec.BundleId];
            if (bundle.FilePath == null && _lightInit) ResolveBundleFile(rec.BundleId);
            if (bundle.FilePath == null)
                throw new FileNotFoundException("bundle 文件未找到: " + bundle.Path);
            return bundle.FilePath;
        }

        BundleFile OpenBundleFor(IndexFileRecord rec, Oodle oodle) => OpenBundle(ResolveBundlePath(rec), oodle);

        /// <summary>打开 bundle：优先只读映射（只读文件头 + 按需读 chunk），
        /// 失败（权限/被占用/平台不支持）时回退到整包读入，与改造前行为一致。</summary>
        static BundleFile OpenBundle(string path, Oodle oodle)
        {
            try { return BundleFile.OpenMapped(path, oodle); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException
                                    || ex is NotSupportedException || ex is ArgumentException)
            { return new BundleFile(File.ReadAllBytes(path), oodle); }
        }

        /// <summary>只解压覆盖 [Offset, Offset+Size) 的 chunk，逐块拷入输出。
        /// 结果与 ReadAll() 全包解压后切片逐字节一致，但峰值内存从整包降到单 chunk。</summary>
        static byte[] ExtractRange(BundleFile bf, IndexFileRecord rec)
        {
            var outp = new byte[rec.Size];
            if (rec.Size == 0) return outp;
            int cs = bf.ChunkSize;
            if (cs <= 0 || bf.ChunkCount <= 0) throw new IOException("bundle chunk 表异常");
            long end = (long)rec.Offset + rec.Size;
            int first = (int)(rec.Offset / cs);
            int last = (int)((end - 1) / cs);
            if (last >= bf.ChunkCount) last = bf.ChunkCount - 1;
            for (int i = first; i <= last; i++)
            {
                var (buf, len) = bf.ReadChunkRented(i);
                try
                {
                    long chunkStart = (long)i * cs;
                    long from = Math.Max(rec.Offset, chunkStart);
                    long to = Math.Min(end, chunkStart + len);
                    if (to <= from) continue;
                    Buffer.BlockCopy(buf, (int)(from - chunkStart),
                                     outp, (int)(from - rec.Offset), (int)(to - from));
                }
                finally { ArrayPool<byte>.Shared.Return(buf); }
            }
            return outp;
        }

        public void ClearExtractCache()
        {
            lock (_cacheLock)
            {
                for (int i = 0; i < _cacheFiles.Length; i++)
                {
                    _cacheFiles[i]?.Dispose();
                    _cacheFiles[i] = null;
                }
                Array.Clear(_cacheIds);
            }
        }
    }
}
