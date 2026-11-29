using System;
using System.Collections.Generic;
using OcrApp.Ocr;

namespace OcrApp.Layout
{
    /// <summary>読み順に並べた1行と、それが属する文章のまとまり（ブロック）の番号。</summary>
    public sealed class OrderedLine
    {
        public OrderedLine(OcrLineInfo line, int blockIndex)
        {
            Line = line;
            BlockIndex = blockIndex;
        }

        public OcrLineInfo Line { get; }

        /// <summary>0から始まるブロック番号。段落タグ付けや確認画像の色分けに使う。</summary>
        public int BlockIndex { get; }
    }

    /// <summary>
    /// 読み順。NDLOCR-Lite のエンジンが、本家と同じ方法（XY-cut ほか）で並べ替えた順番をそのまま使う。
    /// ここでは、ブロック番号が連続した行ごとにまとまるよう番号を振り直すだけ。
    /// </summary>
    public static class ReadingOrder
    {
        public static IReadOnlyList<OrderedLine> FromEngine(IReadOnlyList<OcrLineInfo> lines)
        {
            if (lines == null) throw new ArgumentNullException(nameof(lines));

            var result = new List<OrderedLine>(lines.Count);
            int block = -1;
            int previous = int.MinValue;
            foreach (OcrLineInfo line in lines)
            {
                // 同じまとまりの行が続く間は同じ番号。まとまりのない行（-1）は1行ずつ別の番号
                if (line.BlockIndex < 0 || line.BlockIndex != previous)
                {
                    block++;
                }
                previous = line.BlockIndex;
                result.Add(new OrderedLine(line, block));
            }
            return result;
        }
    }
}
