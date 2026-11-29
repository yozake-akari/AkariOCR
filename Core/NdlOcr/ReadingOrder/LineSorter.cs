// 行の並べ替え（文字ブロック内の並べ替え、重複した行の除去、割注のまとめ）。
// NDLOCR-Lite の次のファイルを C# に移植したもの。
//   src/reading_order/order/reorder.py（sort_lines、sort_lines_local、remove_dup、check_dup、check_iou）
//   src/reading_order/order/warichu_block.py（group_warichu、ungroup_warichu）
// 元のプログラム：Copyright (c) 2023, National Diet Library, Japan（CC BY 4.0）
//   https://github.com/ndl-lab/ndlocr-lite
// 変更点：C# への書き換え。Python の xml.etree の代わりに System.Xml.Linq を使う。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace OcrApp.NdlOcr.ReadingOrder
{
    public static class LineSorter
    {
        // ---------------------------------------------------------------
        // 共通の小道具
        // ---------------------------------------------------------------

        internal static double AttrDouble(XElement e, string name, double defaultValue)
        {
            string s = (string)e.Attribute(name);
            if (s == null) return defaultValue;
            return double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        internal static int AttrInt(XElement e, string name)
        {
            return int.Parse((string)e.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture);
        }

        /// <summary>Python の parent[:] = list と同じ。list にない子要素は取り除かれる。</summary>
        internal static void SetChildren(XElement parent, IEnumerable<XElement> children)
        {
            var list = children.ToList();
            foreach (var e in list)
            {
                if (e.Parent != null) e.Remove();
            }
            parent.RemoveNodes();
            parent.Add(list);
        }

        /// <summary>np.median と同じ（要素数が偶数なら真ん中2つの平均）。</summary>
        internal static double Median(IEnumerable<double> values)
        {
            var a = values.ToList();
            a.Sort();
            if (a.Count == 0) return double.NaN;
            int m = a.Count / 2;
            return a.Count % 2 == 1 ? a[m] : (a[m - 1] + a[m]) / 2.0;
        }

        private static bool IsLineLike(XElement e) => e.Name == "LINE" || e.Name == "WARICHUBLOCK";

        // ---------------------------------------------------------------
        // reorder.py
        // ---------------------------------------------------------------

        /// <summary>check_iou：重なった面積が、小さい方の枠の面積の80%を超えるか。</summary>
        private static bool CheckIou(double[] a, double[] b)
        {
            double aArea = (a[2] - a[0]) * (a[3] - a[1]);
            double bArea = (b[2] - b[0]) * (b[3] - b[1]);
            double ixmin = Math.Max(a[0], b[0]);
            double iymin = Math.Max(a[1], b[1]);
            double ixmax = Math.Min(a[2], b[2]);
            double iymax = Math.Min(a[3], b[3]);
            double iw = Math.Max(0, ixmax - ixmin);
            double ih = Math.Max(0, iymax - iymin);
            double inter = iw * ih;
            double minArea = Math.Min(aArea, bArea);
            return minArea > 0 && inter / minArea > 0.8;
        }

        /// <summary>check_dup：0 = 重複なし、1 = 先の行を残す、2 = 後の行を残す。</summary>
        private static int CheckDup(double[] a, double[] b)
        {
            if (CheckIou(a, b))
            {
                return a[4] >= b[4] ? 1 : 2;
            }
            return 0;
        }

        /// <summary>remove_dup：直前に残した行と大きく重なる行は、信頼度の高い方だけを残す。</summary>
        public static List<XElement> RemoveDup(List<XElement> children)
        {
            var lines = new List<XElement>();
            var comp = new List<double[]>();
            foreach (var element in children)
            {
                if (IsLineLike(element))
                {
                    double w = AttrDouble(element, "WIDTH", -1);
                    double h = AttrDouble(element, "HEIGHT", -1);
                    double conf = AttrDouble(element, "CONF", -1);
                    double x = AttrDouble(element, "X", -1);
                    double y = AttrDouble(element, "Y", -1);
                    var cur = new[] { x, y, x + w, y + h, conf };
                    int check = 0;
                    if (lines.Count != 0 && IsLineLike(lines[lines.Count - 1]))
                    {
                        check = CheckDup(comp[comp.Count - 1], cur);
                    }
                    if (check == 0)
                    {
                        lines.Add(element);
                        comp.Add(cur);
                    }
                    else if (check == 1)
                    {
                        continue; // 今の行を捨てる
                    }
                    else
                    {
                        lines.RemoveAt(lines.Count - 1);
                        comp.RemoveAt(comp.Count - 1);
                        lines.Add(element);
                        comp.Add(cur);
                    }
                }
                else
                {
                    lines.Add(element);
                }
            }
            return lines;
        }

        private sealed class LocalItem
        {
            public double Cx, Cy, Order;
            public XElement Element;
        }

        /// <summary>
        /// sort_lines_local：要素の直下にある行（LINE と WARICHUBLOCK）を座標で並べ替える。
        /// 戻り値は、行の ORDER の中央値（行がなければ -1）。
        /// </summary>
        public static double SortLinesLocal(XElement root)
        {
            int numVertical = 0, numLines = 0;
            var lines = new List<LocalItem>();
            var notLines = new List<XElement>();
            var widths = new List<double>();
            var heights = new List<double>();

            foreach (var element in root.Elements().ToList())
            {
                if (IsLineLike(element))
                {
                    double w = AttrDouble(element, "WIDTH", -1);
                    double h = AttrDouble(element, "HEIGHT", -1);
                    if (w < h) numVertical++;
                    numLines++;
                    widths.Add(w);
                    heights.Add(h);
                    double x = AttrDouble(element, "X", -1);
                    double y = AttrDouble(element, "Y", -1);
                    double order = AttrDouble(element, "ORDER", double.NaN);
                    lines.Add(new LocalItem { Cx = x + w / 2, Cy = y + h / 2, Order = order, Element = element });
                }
                else
                {
                    notLines.Add(element);
                }
            }

            if (widths.Count == 0) return -1;

            bool isVertical = numLines < numVertical * 2;
            double spanMedian = isVertical ? Median(widths) : Median(heights);
            double margin = spanMedian * 0.3;

            Func<LocalItem, LocalItem, double> cmp;
            if (isVertical)
            {
                cmp = (a0, a1) =>
                {
                    if (margin < a1.Cx - a0.Cx) return 1;
                    if (margin < a0.Cx - a1.Cx) return -1;
                    return a0.Cy - a1.Cy;
                };
            }
            else
            {
                cmp = (a0, a1) =>
                {
                    if (margin < a0.Cy - a1.Cy) return 1;
                    if (margin < a1.Cy - a0.Cy) return -1;
                    return a0.Cx - a1.Cx;
                };
            }

            var sortedItems = new List<LocalItem>(lines);
            PySort.Sort(sortedItems, cmp);
            var sortedLines = sortedItems.Select(i => i.Element).ToList();
            if (sortedLines.Count > 0) sortedLines = RemoveDup(sortedLines);

            // 中央値（元のコードは、並べる前の行の ORDER を小さい順にして真ん中を取る）
            var valid = sortedItems.Select(i => i.Order).Where(o => !double.IsNaN(o)).ToList();
            valid.Sort();
            double median = valid.Count > 0 ? valid[valid.Count / 2] : double.NaN;

            SetChildren(root, sortedLines.Concat(notLines));
            return median;
        }

        /// <summary>sort_lines：ページ全体の行を並べ替え、最後に順番をなめらかにする。</summary>
        public static void SortLines(XElement page, bool smoothing = true)
        {
            GroupWarichu(page);
            try
            {
                Traverse(page);
            }
            finally
            {
                UngroupWarichu(page);
            }
            if (smoothing) SmoothOrder.Apply(page);
        }

        private static void Traverse(XElement pageOrBlock)
        {
            var toBeSorted = new List<(double key, XElement element)>();
            var unsorted = new List<XElement>();
            foreach (var element in pageOrBlock.Elements().ToList())
            {
                string tag = element.Name.LocalName;
                if (tag == "TEXTBLOCK")
                {
                    foreach (var wari in element.Elements("WARICHUBLOCK").ToList()) SortLinesLocal(wari);
                    double median = SortLinesLocal(element);
                    toBeSorted.Add((median, element));
                }
                else if (tag == "LINE")
                {
                    toBeSorted.Add((AttrDouble(element, "ORDER", double.NaN), element));
                }
                else if (tag == "WARICHUBLOCK")
                {
                    double median = SortLinesLocal(element);
                    toBeSorted.Add((median, element));
                }
                else if (tag == "BLOCK" || tag == "PAGE")
                {
                    Traverse(element);
                    unsorted.Add(element);
                }
                else
                {
                    unsorted.Add(element);
                }
            }

            // sorted(..., key=x[0]) は安定ソート。OrderBy も安定
            var sortedChildren = toBeSorted.OrderBy(t => t.key).Select(t => t.element).ToList();
            if (sortedChildren.Count > 0) sortedChildren = RemoveDup(sortedChildren);
            SetChildren(pageOrBlock, sortedChildren.Concat(unsorted));
        }

        // ---------------------------------------------------------------
        // warichu_block.py（割注：本文の間に2行に分けて小さく書かれた注）
        // ---------------------------------------------------------------

        private sealed class Warichu
        {
            public double[] Bbox;      // 少し広げた枠
            public int[] BboxOrig;     // 元の枠
            public XElement Obj;
            public double Order;
            public XElement Parent;
        }

        private static double Intersect1D(double x0, double x1, double y0, double y1)
        {
            if (y1 < x0) return 0;
            if (y0 < x0) return y1 - x0;
            if (y1 < x1) return y1 - y0;
            if (y0 < x1) return x1 - y0;
            return 0;
        }

        private static double IntersectBbox(double[] a, double[] b) =>
            Intersect1D(a[0], a[2], b[0], b[2]) * Intersect1D(a[1], a[3], b[1], b[3]);

        public static void GroupWarichu(XElement page)
        {
            var list = new List<Warichu>();
            foreach (var line in page.Descendants("LINE").Where(l => (string)l.Attribute("TYPE") == "割注").ToList())
            {
                int x = AttrInt(line, "X"), y = AttrInt(line, "Y"), w = AttrInt(line, "WIDTH"), h = AttrInt(line, "HEIGHT");
                var orig = new[] { x, y, x + w, y + h };
                double[] bbox;
                // dilate_bbox：行の太さの1割だけ横（縦書き）または縦（横書き）に広げる
                if (w < h)
                {
                    double step = w * 0.1;
                    bbox = new[] { x - step / 2, y, x + w + step / 2, (double)(y + h) };
                }
                else
                {
                    double step = h * 0.1;
                    bbox = new[] { x, y - step / 2, (double)(x + w), y + h + step / 2 };
                }
                list.Add(new Warichu
                {
                    Bbox = bbox,
                    BboxOrig = orig,
                    Obj = line,
                    Order = AttrDouble(line, "ORDER", double.NaN),
                    Parent = line.Parent,
                });
            }

            // 重なる割注どうしをまとめる（元のコードと同じく、最初の1つとだけ比べる）
            var groups = new List<List<Warichu>>();
            var grouped = new HashSet<Warichu>();
            foreach (var w0 in list)
            {
                if (grouped.Contains(w0)) continue;
                var g = new List<Warichu> { w0 };
                groups.Add(g);
                grouped.Add(w0);
                foreach (var w1 in list)
                {
                    if (grouped.Contains(w1)) continue;
                    if (0 < IntersectBbox(w0.Bbox, w1.Bbox))
                    {
                        g.Add(w1);
                        grouped.Add(w1);
                    }
                }
            }

            foreach (var g in groups)
            {
                int x0 = g.Min(w => w.BboxOrig[0]);
                int y0 = g.Min(w => w.BboxOrig[1]);
                int x1 = g.Max(w => w.BboxOrig[2]);
                int y1 = g.Max(w => w.BboxOrig[3]);
                double order = Median(g.Select(w => w.Order));
                var block = new XElement("WARICHUBLOCK",
                    new XAttribute("X", x0.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("Y", y0.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("WIDTH", (x1 - x0).ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("HEIGHT", (y1 - y0).ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("ORDER", order.ToString("R", CultureInfo.InvariantCulture)));

                // detect_parent：文字ブロックの中にある割注があれば、その位置に入れる
                Warichu anchor = g.FirstOrDefault(w => w.Parent != null && w.Parent.Name == "TEXTBLOCK") ?? g[0];
                anchor.Obj.AddBeforeSelf(block);
                foreach (var w in g)
                {
                    w.Obj.Remove();
                    block.Add(w.Obj);
                }
            }
        }

        public static void UngroupWarichu(XElement root)
        {
            foreach (var child in root.Elements().ToList()) UngroupWarichu(child);
            if (!root.Elements("WARICHUBLOCK").Any()) return;

            var newChildren = new List<XElement>();
            foreach (var child in root.Elements().ToList())
            {
                if (child.Name == "WARICHUBLOCK") newChildren.AddRange(child.Elements().ToList());
                else newChildren.Add(child);
            }
            SetChildren(root, newChildren);
        }
    }
}
