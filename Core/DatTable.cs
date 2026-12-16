#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ExileKit.Core
{
    /// <summary>国服 PoE1 datc64 解析器（新格式，经 easyfarm.node 权威验证）。
    /// 布局: [u32 rowCount][rows: rc×rowSize][u64 magic 0xBBBB…][变长数据段]
    /// 列宽: bool/i8/u8=1, i16/u16=2, i32/u32/f32/extern=4, string/row=8,
    ///       foreignrow=16, 数组=16。空引用 0xFE 填充；字符串偏移相对 magic 位置。</summary>
    public sealed class ColumnDef
    {
        public string Name = "";
        public string Type = "";
        public bool Array;
    }

    public sealed class DatTable
    {
        /// <summary>单个字符串最多向前扫描的字节数：datc64 里没有长度前缀，
        /// 只靠 NUL 结尾，超长扫描遇到损坏表会遍历整个变长数据段。</summary>
        const int MaxStringScanBytes = 2400;

        static int BaseSize(string type)
        {
            switch (type)
            {
                case "bool": case "i8": case "u8": return 1;
                case "i16": case "u16": return 2;
                case "i32": case "u32": case "f32": case "extern": return 4;
                case "string": case "row": return 8;
                case "foreignrow": return 16;
                default: return 8;
            }
        }

        static int ColSize(ColumnDef c) => c.Array ? 16 : BaseSize(c.Type);

        public readonly string Name;
        public readonly byte[] Raw;
        public readonly ColumnDef[] Columns;
        public readonly int[] ColOffsets;
        public readonly int RowSize;
        public readonly int RowCount;
        public readonly int DataStart;
        public readonly int RowsEnd;

        public DatTable(string name, byte[] data, ColumnDef[] columns)
        {
            Name = name;
            Raw = data;
            Columns = columns;
            ColOffsets = new int[columns.Length];
            int pos = 0;
            for (int i = 0; i < columns.Length; i++)
            {
                ColOffsets[i] = pos;
                pos += ColSize(columns[i]);
            }
            RowSize = ColOffsets[columns.Length - 1] + ColSize(columns[columns.Length - 1]);
            RowCount = BitConverter.ToInt32(data, 0);
            RowsEnd = 4 + RowCount * RowSize;
            int magic = FindMagic(data, 4);
            if (magic < 0) throw new IOException($"{name}: 找不到数据段魔数");
            if (magic != RowsEnd)
                throw new IOException($"{name}: 列定义行区 {RowsEnd - 4} 字节 != 实际 {magic - 4} 字节（rowSize 定义 {RowSize}, 实际 {(magic - 4) / Math.Max(1, RowCount)}）—— schema 版本不匹配");
            DataStart = magic;
        }

        static int FindMagic(byte[] data, int start)
        {
            // 0xBBBBBBBBBBBBBBBB
            for (int i = start; i + 8 <= data.Length; i++)
            {
                if (data[i] == 0xBB && BitConverter.ToUInt64(data, i) == 0xBBBBBBBBBBBBBBBBUL)
                    return i;
            }
            return -1;
        }

        int RowOff(int row)
        {
            if (row < 0 || row >= RowCount) throw new IndexOutOfRangeException($"row {row} 超界 (0..{RowCount - 1})");
            return 4 + row * RowSize;
        }

        public bool ReadBool(int row, int col) => Raw[RowOff(row) + ColOffsets[col]] != 0;

        public ulong ReadU64(int row, int col) =>
            BitConverter.ToUInt64(Raw, RowOff(row) + ColOffsets[col]);

        public void WriteBool(int row, int col, bool value) =>
            Raw[RowOff(row) + ColOffsets[col]] = value ? (byte)1 : (byte)0;

        public bool IsNull(int row, int col) => Raw[RowOff(row) + ColOffsets[col]] == 0xFE;

        public string? ReadString(int row, int col)
        {
            if (IsNull(row, col)) return null;
            ulong v = ReadU64(row, col);
            return StringAt(v);
        }

        public string? StringAt(ulong offset)
        {
            if (offset >= 0xFFFFFFFFUL) return null;
            int pos = (int)(DataStart + (long)offset);
            if (pos <= 0 || pos >= Raw.Length - 1) return null;
            var sb = new StringBuilder();
            int limit = Math.Min(Raw.Length - 1, pos + MaxStringScanBytes);
            int q = pos;
            while (q < limit)
            {
                char c = (char)BitConverter.ToUInt16(Raw, q);
                if (c == 0) return sb.ToString();
                sb.Append(c);
                q += 2;
            }
            return null;
        }

        /// <summary>foreignrow 的 key1（被引用表的行号）；空引用返回 -1。</summary>
        public long ReadForeignKey(int row, int col)
        {
            if (IsNull(row, col)) return -1;
            return (long)(ReadU64(row, col) & 0xFFFFFFFFUL);
        }
    }
}
