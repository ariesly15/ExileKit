using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RedBeastTool.Core
{
    /// <summary>bundle 文件（60 字节头 + chunk 压缩大小表 + 顺序压缩块），布局与 E-farm Dn() 一致。</summary>
    public sealed class BundleFile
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
        readonly byte[] _raw;
        readonly Oodle _oodle;

        const int ChunkSizeDefault = 256 * 1024;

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
            if (60L + ChunkCount * 4L + CompressedSize > data.Length)
                throw new IOException("bundle 数据不完整");
            ChunkSizes = new int[ChunkCount];
            ChunkOffsets = new int[ChunkCount];
            int spos = 60;                        // size 表游标
            int dpos = 60 + ChunkCount * 4;       // chunk 数据起始
            for (int i = 0; i < ChunkCount; i++)
            {
                ChunkSizes[i] = BitConverter.ToInt32(data, spos); spos += 4;
                ChunkOffsets[i] = dpos;
                dpos += ChunkSizes[i];
            }
        }

        public byte[] ReadChunk(int idx)
        {
            int off = ChunkOffsets[idx], size = ChunkSizes[idx];
            var raw = new byte[size];
            Buffer.BlockCopy(_raw, off, raw, 0, size);
            int unc = idx == ChunkCount - 1
                ? UncompressedSize - ChunkSize * (ChunkCount - 1)
                : ChunkSize;
            if (Compressor == 0) return raw;
            return _oodle.Decompress(raw, unc);
        }

        public byte[] ReadAll()
        {
            var outp = new byte[UncompressedSize];
            for (int i = 0; i < ChunkCount; i++)
            {
                var chunk = ReadChunk(i);
                Buffer.BlockCopy(chunk, 0, outp, i * ChunkSize, chunk.Length);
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
                byte[] reused = null;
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
                                Buffer.BlockCopy(_raw, ChunkOffsets[i], reused, 0, ChunkSizes[i]);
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

            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None,
                       64 * 1024, FileOptions.SequentialScan))
            {
                fs.SetLength(headerLen);   // 头部与 size 表占位，最后回填
                fs.Position = headerLen;

                var sizes = new int[chunkCount];
                var scratch = new byte[chunkSize];   // 复用同一缓冲，避免每块新建 LOH 数组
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
                                bool same = true;
                                for (int k = 0; k < len; k++)
                                    if (pristine[oldUncStart + k] != uncompressed[i * chunkSize + k])
                                    { same = false; break; }
                                if (same) { reusedOff = ChunkOffsets[i]; reusedLen = ChunkSizes[i]; }
                            }
                            else if (oldLen == len && pristine == null)
                            {
                                // 未提供已解压数据时保留 Save() 的兼容路径
                                var oldU = ReadChunk(i);
                                if (oldU.Length == len)
                                {
                                    bool same = true;
                                    for (int k = 0; k < len; k++)
                                        if (oldU[k] != uncompressed[i * chunkSize + k])
                                        { same = false; break; }
                                    if (same) { reusedOff = ChunkOffsets[i]; reusedLen = ChunkSizes[i]; }
                                }
                            }
                        }
                    }

                    if (reusedLen > 0)
                    {
                        fs.Write(_raw, reusedOff, reusedLen);   // 未变化的块直接写原压缩数据
                        sizes[i] = reusedLen;
                    }
                    else
                    {
                        // Oodle.Compress 用 src.Length，必须传长度精确等于 len 的数组
                        byte[] src = len == chunkSize ? scratch : new byte[len];
                        Buffer.BlockCopy(uncompressed, i * chunkSize, src, 0, len);
                        byte[] blob = Compressor == 0 ? src : oodle.Compress(src, codec, level);
                        int blobLen = Compressor == 0 ? len : blob.Length;
                        fs.Write(blob, 0, blobLen);
                        sizes[i] = blobLen;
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

        public static bool LooksLikeBundle(byte[] data)
        {
            if (data.Length < 60) return false;
            int unc = BitConverter.ToInt32(data, 0);
            int comp = BitConverter.ToInt32(data, 4);
            int headSize = BitConverter.ToInt32(data, 8);
            int compId = BitConverter.ToInt32(data, 12);
            int cc = BitConverter.ToInt32(data, 36);
            int cs = BitConverter.ToInt32(data, 40);
            if (cc < 0 || cc > 1_000_000) return false;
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
        public string Path;               // index 内记录的路径
        public int UncompressedSize;
        public int Idx;
        public string FilePath;           // 磁盘上实际文件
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

        /// <summary>解压后的索引原始数据（写回时原地改文件表/包表后重压缩）。</summary>
        public byte[] RawIndexData => _rawIndex;

        string _resolveGameDir;
        bool _lightInit;   // 轻量模式：跳过路径段与全量 bundle 定位，Extract 时按需解析

        /// <summary>light=true 用于「只读少量文件」的场景（例如从原版备份解纯净内容），
        /// 省掉路径段解压和成千上万个 bundle 的文件定位；Files 哈希表仍完整构建。</summary>
        public BundleIndex(byte[] data, string gameDir, Oodle oodle, bool light = false)
        {
            // _.index.bin 本身通常是 bundle 容器：先解压得到索引数据
            if (oodle != null && BundleFile.LooksLikeBundle(data))
                data = new BundleFile(data, oodle).ReadAll();
            _rawIndex = data;
            _resolveGameDir = gameDir;
            _lightInit = light;

            int pos = 0;
            uint nBundles = BitConverter.ToUInt32(data, pos); pos += 4;
            _bundleSizePos = new long[nBundles];
            for (int i = 0; i < nBundles; i++)
            {
                int ln = BitConverter.ToInt32(data, pos); pos += 4;
                var p = Encoding.UTF8.GetString(data, pos, ln); pos += ln;
                _bundleSizePos[i] = pos;
                int usz = BitConverter.ToInt32(data, pos); pos += 4;
                Bundles.Add(new IndexBundle { Path = p, UncompressedSize = usz, Idx = Bundles.Count });
            }
            uint nFiles = BitConverter.ToUInt32(data, pos); pos += 4;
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
            uint nDirs = BitConverter.ToUInt32(data, pos); pos += 4;
            DirCount = (int)nDirs;
            int dirTablePos = pos;
            pos += (int)nDirs * 20; // 目录段 20B/项（hash8+offset4+size4+recursiveSize4），之后是路径 bundle
            if (!light)
            {
                // 一次性预分配路径池，避免从 1MB 翻倍扩容到 200MB 时产生 8 个中间大数组
                // （累计约 255MB LOH 垃圾，压缩后碎片仍占 WS，实测反而比改造前高 256MB）。
                // 平均路径约 63 字节，72/条留 14% 余量；不够时 AppendPath 按刚需再扩一次。
                long poolCap = (long)nFiles * 72;
                if (poolCap < 1 << 20) poolCap = 1 << 20;
                if (poolCap > int.MaxValue) poolCap = int.MaxValue;
                _pathPool = new byte[(int)poolCap];
                TryParsePaths(data, dirTablePos, pos, (int)nFiles, oodle);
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
        void TryParsePaths(byte[] data, int dirTablePos, int blobPos, int nFiles, Oodle oodle)
        {
            try
            {
                if (blobPos >= data.Length - 60 || DirCount <= 0) return;
                var rest = new byte[data.Length - blobPos];
                Buffer.BlockCopy(data, blobPos, rest, 0, rest.Length);
                byte[] blob = BundleFile.LooksLikeBundle(rest) ? new BundleFile(rest, oodle).ReadAll() : rest;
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
                        int nul = Array.IndexOf(blob, (byte)0, ptr);
                        if (nul < 0) break;
                        int slen = nul - ptr;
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
                        ptr = nul + 1;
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

        /// <summary>按需把池中路径解码为 string（正则匹配之外的场景才调用）。</summary>
        public string GetPath(IndexFileRecord rec)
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
            var rx = new System.Text.RegularExpressions.Regex(pathPattern,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            char[] buf = new char[256];
            foreach (var rec in FileList)
            {
                if (rec.PathOff < 0) continue;
                int n = DecodePath(rec, ref buf);
                if (rx.IsMatch(new ReadOnlySpan<char>(buf, 0, n)))
                    outp.Add(new string(buf, 0, n));
            }
            return outp;
        }

        /// <summary>与 FindByPattern 相同，但结果按 (bundle, offset) 排序。
        /// 批量逐文件解压时，2 槽 bundle 缓存要求同 bundle 文件连续命中；
        /// 若按文件表原顺序，粒子文件会在 6 个 200~570MB 的 Tiny 包间来回跳，
        /// 每个文件都触发整包重解压——实测 2400 个文件耗时 140s、内存冲到 15GB。</summary>
        public List<string> FindByPatternGrouped(string pathPattern)
        {
            var matches = new List<IndexFileRecord>();
            if (!HasPaths) return [];
            var rx = new System.Text.RegularExpressions.Regex(pathPattern,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            char[] buf = new char[256];
            foreach (var rec in FileList)
            {
                if (rec.PathOff < 0) continue;
                int n = DecodePath(rec, ref buf);
                if (rx.IsMatch(new ReadOnlySpan<char>(buf, 0, n))) matches.Add(rec);
            }
            matches.Sort((a, b) =>
            {
                int c = a.BundleId.CompareTo(b.BundleId);
                return c != 0 ? c : a.Offset.CompareTo(b.Offset);
            });
            var outp = new List<string>(matches.Count);
            foreach (var rec in matches) outp.Add(GetPath(rec));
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

        /// <summary>解析单个 bundle 的本地文件路径。轻量索引只在 Extract 命中该 bundle 时调用，
        /// 避免为成千上万个并不存在的 bundle 反复做文件定位。</summary>
        void ResolveBundleFile(int bundleId)
        {
            if (bundleId < 0 || bundleId >= Bundles.Count) return;
            var b = Bundles[bundleId];
            if (b.FilePath != null) return;

            var roots = new List<string>();
            if (!string.IsNullOrEmpty(_resolveGameDir))
            {
                roots.Add(System.IO.Path.Combine(_resolveGameDir, "Bundles2"));
                roots.Add(_resolveGameDir);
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
                    if (File.Exists(cand)) { b.FilePath = cand; return; }
                }
            // 大小写不敏感按文件名兜底
            var name = System.IO.Path.GetFileName(rel).ToLowerInvariant();
            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (var fn in Directory.GetFiles(root))
                    {
                        var low = System.IO.Path.GetFileName(fn).ToLowerInvariant();
                        if (low == name || low == name + ".bin" ||
                            (low.StartsWith(name) && (low.EndsWith(".bundle") || low.EndsWith(".bundle.bin"))))
                        { b.FilePath = fn; return; }
                    }
                }
                catch (IOException) { }
            }
        }

        public IndexFileRecord FindFile(string path)
        {
            ulong h = NameHash.Compute(path.ToLowerInvariant());
            if (Files.TryGetValue(h, out var rec)) return rec;
            return null;
        }

        // 批量解压时的小缓存（文件表按 bundle 有序，相邻文件常同 bundle；只留 2 个防内存暴涨）。
        // 缓存的是压缩态 BundleFile（约 20MB/包），不是 ReadAll() 的整包解压结果（最大 448MB/包）；
        // 每个文件只解压覆盖它的 1~2 个 chunk（256KB），状态检测不再把 LOH 撑到 GB 级。
        readonly long[] _cacheIds = new long[2];
        readonly BundleFile[] _cacheFiles = new BundleFile[2];

        /// <summary>解出索引内文件。useCache=true 用于批量操作（同 bundle 多文件避免重复读盘解压）。</summary>
        public byte[] Extract(string path, Oodle oodle, bool useCache = false)
        {
            var rec = FindFile(path) ?? throw new FileNotFoundException("index 中找不到: " + path);
            BundleFile bf = null;
            if (useCache)
            {
                for (int i = 0; i < _cacheIds.Length; i++)
                    if (_cacheIds[i] == rec.BundleId && _cacheFiles[i] != null) { bf = _cacheFiles[i]; break; }
            }
            if (bf == null)
            {
                var bundle = Bundles[rec.BundleId];
                if (bundle.FilePath == null && _lightInit) ResolveBundleFile(rec.BundleId);
                if (bundle.FilePath == null)
                    throw new FileNotFoundException("bundle 文件未找到: " + bundle.Path);
                bf = new BundleFile(File.ReadAllBytes(bundle.FilePath), oodle);
                if (useCache)
                {
                    int slot = _cacheIds[0] == rec.BundleId ? 0 : (_cacheIds[1] == rec.BundleId ? 1 : (_cacheFiles[0] == null ? 0 : _cacheFiles[1] == null ? 1 : 0));
                    _cacheIds[slot] = rec.BundleId;
                    _cacheFiles[slot] = bf;
                }
            }
            return ExtractRange(bf, rec);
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
                var chunk = bf.ReadChunk(i);
                long chunkStart = (long)i * cs;
                long from = Math.Max(rec.Offset, chunkStart);
                long to = Math.Min(end, chunkStart + chunk.Length);
                if (to <= from) continue;
                Buffer.BlockCopy(chunk, (int)(from - chunkStart),
                                 outp, (int)(from - rec.Offset), (int)(to - from));
            }
            return outp;
        }

        public void ClearExtractCache()
        {
            for (int i = 0; i < _cacheFiles.Length; i++) _cacheFiles[i] = null;
            Array.Clear(_cacheIds);
        }
    }
}
