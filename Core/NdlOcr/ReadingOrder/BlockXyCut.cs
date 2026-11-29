// 読み順の推定（XY-cut）。
// NDLOCR-Lite の src/reading_order/xy_cut/block_xy_cut.py を C# に移植したもの。
// 元のプログラム：Copyright (c) 2023, National Diet Library, Japan（CC BY 4.0）
//   https://github.com/ndl-lab/ndlocr-lite
// 変更点：C# への書き換え。可視化（draw_partition_tree）と未使用の calc_max_gap は省略。
// 元の動きを再現するため、元のコードの癖（下記）もそのまま写している。
//   ・sort_nodes の葉では、縦書き・横書きにかかわらず「x の大きい順、同じなら y の小さい順」で並べる
//     （元のコードで is_vertical が括弧なしで書かれているため、常にこちらになる）
//   ・calc_iou の面積の式

using System;
using System.Collections.Generic;
using System.Threading;

namespace OcrApp.NdlOcr.ReadingOrder
{
    public static class BlockXyCut
    {
        private sealed class BlockNode
        {
            public readonly int X0, Y0, X1, Y1;
            public readonly List<BlockNode> Children = new List<BlockNode>();
            public readonly List<int> LineIdx = new List<int>();
            public int NumLines;
            public int NumVerticalLines;

            public BlockNode(int x0, int y0, int x1, int y1)
            {
                X0 = x0; Y0 = y0; X1 = x1; Y1 = y1;
            }

            public bool SameCoords(int x0, int y0, int x1, int y1) => X0 == x0 && Y0 == y0 && X1 == x1 && Y1 == y1;

            public bool IsXSplit()
            {
                foreach (var c in Children)
                {
                    if (c.Y0 != Y0 || c.Y1 != Y1) return false;
                }
                return true;
            }

            public bool IsVertical() => NumLines < NumVerticalLines * 2;
        }

        private sealed class Table
        {
            public readonly int Width, Height;
            public readonly byte[] Cells;
            public Table(int w, int h) { Width = w; Height = h; Cells = new byte[checked(w * h)]; }
        }

        /// <summary>
        /// 行の枠（x0, y0, x1, y1）の配列から、各行の読む順番（0始まり）を返す。
        /// 元の solve(bboxes, scale=1.0) に相当。
        /// </summary>
        public static int[] Solve(IReadOnlyList<long[]> boxes)
        {
            int n = boxes.Count;
            if (n == 0) return new int[0];

            int[] result = null;
            Exception error = null;
            // 再帰が深くなっても大丈夫なよう、大きめのスタックの別スレッドで計算する
            var thread = new Thread(() =>
            {
                try { result = SolveCore(boxes); }
                catch (Exception ex) { error = ex; }
            }, 64 * 1024 * 1024);
            thread.Start();
            thread.Join();
            if (error != null) throw new InvalidOperationException("読み順の計算に失敗しました。", error);
            return result;
        }

        private static int[] SolveCore(IReadOnlyList<long[]> source)
        {
            int n = source.Count;
            double grid = 100 * Math.Sqrt(n); // get_optimal_grid

            // normalize_bboxes
            var b = new long[n][];
            for (int i = 0; i < n; i++) b[i] = (long[])source[i].Clone();
            for (int i = 0; i < n; i++)
            {
                if (!(b[i][0] < b[i][2])) b[i][2] = b[i][0];
                if (!(b[i][1] < b[i][3])) b[i][3] = b[i][1];
            }
            long xMin = long.MaxValue, yMin = long.MaxValue, xMax = long.MinValue, yMax = long.MinValue;
            for (int i = 0; i < n; i++)
            {
                xMin = Math.Min(xMin, b[i][0]);
                yMin = Math.Min(yMin, b[i][1]);
                xMax = Math.Max(xMax, b[i][2]);
                yMax = Math.Max(yMax, b[i][3]);
            }
            long wPage = xMax - xMin;
            long hPage = yMax - yMin;
            // 元のコードでは 0 で割ると壊れた値になる。ここでは 1 として扱う（行が1本で幅0などの特殊な場合だけ）
            double wDiv = wPage == 0 ? 1 : wPage;
            double hDiv = hPage == 0 ? 1 : hPage;
            double xGrid = wPage < hPage ? grid : grid * (wDiv / hDiv);
            double yGrid = hPage < wPage ? grid : grid * (hDiv / wDiv);
            for (int i = 0; i < n; i++)
            {
                b[i][0] = ToGrid(b[i][0] - xMin, xGrid, wDiv);
                b[i][1] = ToGrid(b[i][1] - yMin, yGrid, hDiv);
                b[i][2] = ToGrid(b[i][2] - xMin, xGrid, wDiv);
                b[i][3] = ToGrid(b[i][3] - yMin, yGrid, hDiv);
                for (int k = 0; k < 4; k++) if (b[i][k] < 0) b[i][k] = 0;
            }

            // make_mesh_table
            long tw = 0, th = 0;
            for (int i = 0; i < n; i++) { tw = Math.Max(tw, b[i][2]); th = Math.Max(th, b[i][3]); }
            var table = new Table((int)tw + 1, (int)th + 1);
            for (int i = 0; i < n; i++)
            {
                for (long y = b[i][1]; y < b[i][3]; y++)
                {
                    int row = (int)y * table.Width;
                    for (long x = b[i][0]; x < b[i][2]; x++) table.Cells[row + (int)x] = 1;
                }
            }

            var root = new BlockNode(0, 0, table.Width, table.Height);
            Cut(table, root);
            AssignBoxesToNodes(root, b);
            SortNodes(root, b);

            var ranks = new int[n];
            for (int i = 0; i < n; i++) ranks[i] = -1;
            int rank = 0;
            GetRanking(root, ranks, ref rank);
            return ranks;
        }

        /// <summary>(v * grid) // page を numpy の浮動小数点の切り捨て除算と同じ方法で計算し、整数にする。</summary>
        private static long ToGrid(long v, double gridSize, double page)
        {
            double a = v * gridSize;
            double r = PyFloorDiv(a, page);
            if (double.IsNaN(r) || double.IsInfinity(r)) return 0;
            return (long)r;
        }

        /// <summary>numpy の npy_floor_divide（浮動小数点）の再現。</summary>
        internal static double PyFloorDiv(double a, double b)
        {
            if (b == 0) return a / b;
            double mod = a % b; // C# の % は C の fmod と同じ（切り捨て方向の余り）
            double div = (a - mod) / b;
            if (mod != 0)
            {
                if ((b < 0) != (mod < 0))
                {
                    mod += b;
                    div -= 1.0;
                }
            }
            double floordiv;
            if (div != 0)
            {
                floordiv = Math.Floor(div);
                if (div - floordiv > 0.5) floordiv += 1.0;
            }
            else
            {
                floordiv = (a / b) < 0 ? -0.0 : 0.0;
            }
            return floordiv;
        }

        private static void CalcHist(Table t, int x0, int y0, int x1, int y1, out int[] xHist, out int[] yHist)
        {
            xHist = new int[x1 - x0];
            yHist = new int[y1 - y0];
            for (int y = y0; y < y1; y++)
            {
                int row = y * t.Width;
                int sum = 0;
                for (int x = x0; x < x1; x++)
                {
                    int v = t.Cells[row + x];
                    if (v != 0)
                    {
                        xHist[x - x0] += v;
                        sum += v;
                    }
                }
                yHist[y - y0] = sum;
            }
        }

        /// <summary>calc_min_span：最小値が続く一番長い区間と、その「きれいさ」の値。</summary>
        private static void CalcMinSpan(int[] hist, out int start, out int end, out double val)
        {
            if (hist.Length == 1)
            {
                // 元のコードは配列そのものを返している（比較では中の値1つが使われる）
                start = 0; end = 1; val = hist[0];
                return;
            }
            int min = int.MaxValue, max = int.MinValue;
            foreach (int v in hist) { if (v < min) min = v; if (v > max) max = v; }

            int bestStart = 0, bestLen = -1;
            int i = 0;
            while (i < hist.Length)
            {
                if (hist[i] == min)
                {
                    int s = i;
                    while (i < hist.Length && hist[i] == min) i++;
                    int len = i - s;
                    if (len > bestLen) { bestLen = len; bestStart = s; } // 同じ長さなら先のもの（np.argmax）
                }
                else
                {
                    i++;
                }
            }
            start = bestStart;
            end = bestStart + bestLen;
            val = 0.0 < max ? -(double)min / max : 0.0;
        }

        private static void Cut(Table t, BlockNode node)
        {
            int x0 = node.X0, y0 = node.Y0, x1 = node.X1, y1 = node.Y1;
            CalcHist(t, x0, y0, x1, y1, out int[] xHist, out int[] yHist);
            CalcMinSpan(xHist, out int xBeg, out int xEnd, out double xVal);
            CalcMinSpan(yHist, out int yBeg, out int yEnd, out double yVal);
            xBeg += x0; xEnd += x0; yBeg += y0; yEnd += y0;
            if (x0 == xBeg && x1 == xEnd && y0 == yBeg && y1 == yEnd) return;

            if (yVal < xVal) SplitX(t, node, xBeg, xEnd);
            else if (xVal < yVal) SplitY(t, node, yBeg, yEnd);
            else if ((xEnd - xBeg) < (yEnd - yBeg)) SplitY(t, node, yBeg, yEnd);
            else SplitX(t, node, xBeg, xEnd);
        }

        private static void Split(Table t, BlockNode parent, int x0, int y0, int x1, int y1)
        {
            if (!(x0 < x1 && y0 < y1)) return;
            if (parent.SameCoords(x0, y0, x1, y1)) return;
            var child = new BlockNode(x0, y0, x1, y1);
            parent.Children.Add(child);
            Cut(t, child);
        }

        private static void SplitX(Table t, BlockNode p, int beg, int end)
        {
            Split(t, p, p.X0, p.Y0, beg, p.Y1);
            Split(t, p, beg, p.Y0, end, p.Y1);
            Split(t, p, end, p.Y0, p.X1, p.Y1);
        }

        private static void SplitY(Table t, BlockNode p, int beg, int end)
        {
            Split(t, p, p.X0, p.Y0, p.X1, beg);
            Split(t, p, p.X0, beg, p.X1, end);
            Split(t, p, p.X0, end, p.X1, p.Y1);
        }

        private static void AssignBoxesToNodes(BlockNode root, long[][] boxes)
        {
            var leaves = new List<BlockNode>();
            CollectLeaves(root, leaves);

            for (int i = 0; i < boxes.Length; i++)
            {
                long[] box = boxes[i];
                int best = -1;
                double bestValue = 0;
                for (int j = 0; j < leaves.Count; j++)
                {
                    BlockNode l = leaves[j];
                    // calc_iou（元の式のまま）
                    long ix0 = Math.Max(box[0], l.X0);
                    long iy0 = Math.Max(box[1], l.Y0);
                    long ix1 = Math.Min(box[2], l.X1);
                    long iy1 = Math.Min(box[3], l.Y1);
                    long inter = Math.Max(0, ix1 - ix0 + 1) * Math.Max(0, iy1 - iy0 + 1);
                    long boxArea = (box[2] - l.X0 + 1) * (box[3] - l.Y0 + 1);
                    long leafArea = (l.X1 - box[0] + 1) * (l.Y1 - box[1] + 1);
                    double iou = (double)inter / (double)(boxArea + leafArea - inter);
                    if (double.IsNaN(iou)) continue; // np.nanargmax は NaN を無視する
                    if (best < 0 || iou > bestValue)
                    {
                        best = j;
                        bestValue = iou;
                    }
                }
                if (best < 0) best = 0; // 元のコードではすべて NaN だとエラーになる。ここでは最初の葉に入れる
                leaves[best].LineIdx.Add(i);
            }
        }

        private static void CollectLeaves(BlockNode node, List<BlockNode> leaves)
        {
            if (node.Children.Count == 0) leaves.Add(node);
            foreach (var c in node.Children) CollectLeaves(c, leaves);
        }

        private static void SortNodes(BlockNode node, long[][] boxes)
        {
            if (node.LineIdx.Count > 0)
            {
                node.NumLines = node.LineIdx.Count;
                int vertical = 0;
                foreach (int i in node.LineIdx)
                {
                    long w = boxes[i][2] - boxes[i][0];
                    long h = boxes[i][3] - boxes[i][1];
                    if (w < h) vertical++;
                }
                node.NumVerticalLines = vertical;
                if (node.NumLines > 1)
                {
                    // np.lexsort((y0, -x0))：x0 の大きい順 → y0 の小さい順。同じなら元の順（安定）
                    var idx = new List<(int lineIndex, int pos)>();
                    for (int k = 0; k < node.LineIdx.Count; k++) idx.Add((node.LineIdx[k], k));
                    idx.Sort((a, c) =>
                    {
                        int r = boxes[c.lineIndex][0].CompareTo(boxes[a.lineIndex][0]);
                        if (r != 0) return r;
                        r = boxes[a.lineIndex][1].CompareTo(boxes[c.lineIndex][1]);
                        if (r != 0) return r;
                        return a.pos.CompareTo(c.pos);
                    });
                    for (int k = 0; k < idx.Count; k++) node.LineIdx[k] = idx[k].lineIndex;
                }
            }
            else
            {
                foreach (var child in node.Children)
                {
                    SortNodes(child, boxes);
                    node.NumLines += child.NumLines;
                    node.NumVerticalLines += child.NumVerticalLines;
                }
                if (node.IsXSplit() && node.IsVertical()) node.Children.Reverse();
            }
        }

        private static void GetRanking(BlockNode node, int[] ranks, ref int rank)
        {
            foreach (int i in node.LineIdx)
            {
                ranks[i] = rank;
                rank++;
            }
            foreach (var c in node.Children) GetRanking(c, ranks, ref rank);
        }
    }
}
