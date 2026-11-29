// 読み順の整列の入り口。
// NDLOCR-Lite の src/reading_order/xy_cut/eval.py（eval_xml）を C# に移植したもの。
// 元のプログラム：Copyright (c) 2023, National Diet Library, Japan（CC BY 4.0）
//   https://github.com/ndl-lab/ndlocr-lite
// 変更点：C# への書き換え。時間計測とログ、可視化画像の出力は省略。

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace OcrApp.NdlOcr.ReadingOrder
{
    public static class NdlReadingOrder
    {
        /// <summary>
        /// PAGE 要素の中の行に読み順（ORDER）を付け、要素の並びを読む順番に入れ替える。
        /// 終わったあと、page.Descendants("LINE") の順番が読む順番になる。
        /// </summary>
        public static void Apply(XElement page)
        {
            var lines = page.Descendants("LINE").ToList();
            var boxes = new List<long[]>(lines.Count);
            foreach (var line in lines)
            {
                long x = LineSorter.AttrInt(line, "X");
                long y = LineSorter.AttrInt(line, "Y");
                long w = LineSorter.AttrInt(line, "WIDTH");
                long h = LineSorter.AttrInt(line, "HEIGHT");
                boxes.Add(new[] { x, y, x + w, y + h });
            }

            int[] ranks = BlockXyCut.Solve(boxes);
            for (int i = 0; i < lines.Count && i < ranks.Length; i++)
            {
                lines[i].SetAttributeValue("ORDER", ranks[i].ToString(CultureInfo.InvariantCulture));
            }

            LineSorter.SortLines(page, smoothing: true);
        }
    }
}
