using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OcrApp.Pdf
{
    /// <summary>
    /// 不可視OCR文字用の「形のないフォント」を作る。
    ///
    /// ・字形を1つも持たない最小のTrueTypeフォントをプログラム内で生成する（約250バイト）。
    ///   Yu Gothic などの既存フォントを埋め込まないので、フォントのライセンス問題や
    ///   TTC（フォントコレクション）の扱いの問題が起きない。
    /// ・文字コードは UTF-16 の値をそのまま CID として使い（Identity-H）、
    ///   ToUnicode で同じ値に戻すことで、検索・コピー・読み上げ時に正しい文字になる。
    /// ・全文字の幅は 1000/1000 em。実際の幅は Tz（水平倍率）で行の幅に合わせる。
    ///
    /// この方式は Tesseract などのOCRソフトが使う「glyphless font」と同じ考え方で、
    /// コードはこのプロジェクト用に新しく書いたもの。
    /// </summary>
    internal static class GlyphlessFont
    {
        public const string BaseFontName = "/OcrGlyphless";
        public const int UnitsPerEm = 1000;

        /// <summary>字形を持たない最小のTrueTypeフォント。</summary>
        public static byte[] CreateTrueType()
        {
            var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["glyf"] = new byte[0],
                ["head"] = CreateHead(),
                ["hhea"] = CreateHhea(),
                ["hmtx"] = CreateHmtx(),
                ["loca"] = CreateLoca(),
                ["maxp"] = CreateMaxp(),
            };

            int numTables = tables.Count;
            int entrySelector = 0;
            while ((1 << (entrySelector + 1)) <= numTables)
            {
                entrySelector++;
            }

            int searchRange = (1 << entrySelector) * 16;
            int rangeShift = numTables * 16 - searchRange;

            var header = new BigEndianWriter();
            header.U32(0x00010000);
            header.U16(numTables);
            header.U16(searchRange);
            header.U16(entrySelector);
            header.U16(rangeShift);

            var body = new BigEndianWriter();
            int dataStart = 12 + 16 * numTables;
            int headOffset = -1;

            foreach (KeyValuePair<string, byte[]> table in tables)
            {
                int offset = dataStart + body.Length;
                if (table.Key == "head")
                {
                    headOffset = offset;
                }

                header.Ascii(table.Key);
                header.U32(CheckSum(table.Value));
                header.U32((uint)offset);
                header.U32((uint)table.Value.Length);

                body.Bytes(table.Value);
                body.PadTo4();
            }

            byte[] font = new byte[header.Length + body.Length];
            Buffer.BlockCopy(header.ToArray(), 0, font, 0, header.Length);
            Buffer.BlockCopy(body.ToArray(), 0, font, header.Length, body.Length);

            // head.checkSumAdjustment = 0xB1B0AFBA - フォント全体のチェックサム
            uint adjustment = unchecked(0xB1B0AFBA - CheckSum(font));
            font[headOffset + 8] = (byte)(adjustment >> 24);
            font[headOffset + 9] = (byte)(adjustment >> 16);
            font[headOffset + 10] = (byte)(adjustment >> 8);
            font[headOffset + 11] = (byte)adjustment;
            return font;
        }

        /// <summary>CID（= UTF-16 の値）をそのまま Unicode に戻す対応表。</summary>
        public static byte[] CreateToUnicodeCMap()
        {
            const string cmap =
                "/CIDInit /ProcSet findresource begin\n" +
                "12 dict begin\n" +
                "begincmap\n" +
                "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
                "/CMapName /Adobe-Identity-UCS def\n" +
                "/CMapType 2 def\n" +
                "1 begincodespacerange\n" +
                "<0000> <FFFF>\n" +
                "endcodespacerange\n" +
                "1 beginbfrange\n" +
                "<0000> <FFFF> <0000>\n" +
                "endbfrange\n" +
                "endcmap\n" +
                "CMapName currentdict /CMap defineresource pop\n" +
                "end\n" +
                "end\n";
            return Encoding.ASCII.GetBytes(cmap);
        }

        /// <summary>すべての CID を字形番号1（空の字形）に対応させる表（圧縮前 128KB）。</summary>
        public static byte[] CreateCidToGidMap()
        {
            byte[] map = new byte[65536 * 2];
            for (int i = 0; i < 65536; i++)
            {
                map[i * 2] = 0;
                map[i * 2 + 1] = 1;
            }

            return map;
        }

        private static byte[] CreateHead()
        {
            const long created = 3600000000; // 1904年起点の秒数（2018年頃）
            var w = new BigEndianWriter();
            w.U32(0x00010000);      // version
            w.U32(0x00010000);      // fontRevision
            w.U32(0);               // checkSumAdjustment（後で設定）
            w.U32(0x5F0F3CF5);      // magicNumber
            w.U16(0x000B);          // flags
            w.U16(UnitsPerEm);      // unitsPerEm
            w.I64(created);         // created
            w.I64(created);         // modified
            w.I16(0);               // xMin
            w.I16(0);               // yMin
            w.I16(UnitsPerEm);      // xMax
            w.I16(UnitsPerEm);      // yMax
            w.U16(0);               // macStyle
            w.U16(3);               // lowestRecPPEM
            w.I16(2);               // fontDirectionHint
            w.I16(0);               // indexToLocFormat（短い形式）
            w.I16(0);               // glyphDataFormat
            return w.ToArray();
        }

        private static byte[] CreateHhea()
        {
            var w = new BigEndianWriter();
            w.U32(0x00010000);      // version
            w.I16(UnitsPerEm);      // ascender
            w.I16(0);               // descender
            w.I16(0);               // lineGap
            w.U16(UnitsPerEm);      // advanceWidthMax
            w.I16(0);               // minLeftSideBearing
            w.I16(0);               // minRightSideBearing
            w.I16(0);               // xMaxExtent
            w.I16(1);               // caretSlopeRise
            w.I16(0);               // caretSlopeRun
            w.I16(0);               // caretOffset
            w.I16(0);               // reserved
            w.I16(0);
            w.I16(0);
            w.I16(0);
            w.I16(0);               // metricDataFormat
            w.U16(2);               // numberOfHMetrics
            return w.ToArray();
        }

        private static byte[] CreateHmtx()
        {
            var w = new BigEndianWriter();
            w.U16(UnitsPerEm);      // 字形0 の送り幅
            w.I16(0);
            w.U16(UnitsPerEm);      // 字形1 の送り幅
            w.I16(0);
            return w.ToArray();
        }

        private static byte[] CreateLoca()
        {
            // 字形0・1とも中身が空（長さ0）
            var w = new BigEndianWriter();
            w.U16(0);
            w.U16(0);
            w.U16(0);
            return w.ToArray();
        }

        private static byte[] CreateMaxp()
        {
            var w = new BigEndianWriter();
            w.U32(0x00010000);      // version 1.0
            w.U16(2);               // numGlyphs
            w.U16(0);               // maxPoints
            w.U16(0);               // maxContours
            w.U16(0);               // maxCompositePoints
            w.U16(0);               // maxCompositeContours
            w.U16(2);               // maxZones
            w.U16(0);               // maxTwilightPoints
            w.U16(0);               // maxStorage
            w.U16(0);               // maxFunctionDefs
            w.U16(0);               // maxInstructionDefs
            w.U16(0);               // maxStackElements
            w.U16(0);               // maxSizeOfInstructions
            w.U16(0);               // maxComponentElements
            w.U16(0);               // maxComponentDepth
            return w.ToArray();
        }

        private static uint CheckSum(byte[] data)
        {
            uint sum = 0;
            int length = (data.Length + 3) & ~3;
            for (int i = 0; i < length; i += 4)
            {
                uint value = 0;
                for (int j = 0; j < 4; j++)
                {
                    int index = i + j;
                    value = (value << 8) | (uint)(index < data.Length ? data[index] : 0);
                }

                sum = unchecked(sum + value);
            }

            return sum;
        }

        private sealed class BigEndianWriter
        {
            private readonly MemoryStream _stream = new MemoryStream();

            public int Length => (int)_stream.Length;

            public void U16(int value)
            {
                _stream.WriteByte((byte)(value >> 8));
                _stream.WriteByte((byte)value);
            }

            public void I16(int value) => U16(value);

            public void U32(uint value)
            {
                _stream.WriteByte((byte)(value >> 24));
                _stream.WriteByte((byte)(value >> 16));
                _stream.WriteByte((byte)(value >> 8));
                _stream.WriteByte((byte)value);
            }

            public void I64(long value)
            {
                U32((uint)(value >> 32));
                U32((uint)value);
            }

            public void Ascii(string text)
            {
                byte[] bytes = Encoding.ASCII.GetBytes(text);
                _stream.Write(bytes, 0, bytes.Length);
            }

            public void Bytes(byte[] bytes) => _stream.Write(bytes, 0, bytes.Length);

            public void PadTo4()
            {
                while (_stream.Length % 4 != 0)
                {
                    _stream.WriteByte(0);
                }
            }

            public byte[] ToArray() => _stream.ToArray();
        }
    }
}
