// 読み順の「なめらか化」：ブロックや行の順番を、前のブロックの終わりと次のブロックの始まりが
// 近くなるように、少しだけ入れ替える。
// NDLOCR-Lite の src/reading_order/order/smooth_order.py を C# に移植したもの。
// 元のプログラム：Copyright (c) 2023, National Diet Library, Japan（CC BY 4.0）
//   https://github.com/ndl-lab/ndlocr-lite
// 変更点：C# への書き換え。networkx（グラフのライブラリ）の all_simple_paths と同じ順番で
// 経路をたどる処理を自前で書いている。
//   NetworkX：Copyright (c) 2004-2026, NetworkX Developers（3条項 BSD ライセンス。Docs\licenses\NetworkX-LICENSE.txt）
// 元の動きを再現するため、元のコードの癖もそのまま写している。
//   ・文字ブロックの「始まりの位置」も、最後の行の位置になる（is_first が更新されないため）
//   ・行のない文字ブロックは、並べ替えたときに取り除かれる

using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace OcrApp.NdlOcr.ReadingOrder
{
    public static class SmoothOrder
    {
        private sealed class Item
        {
            public double Order;
            public double BegX, BegY, EndX, EndY;
            public XElement Element;
        }

        public static void Apply(XElement page)
        {
            double w = LineSorter.AttrDouble(page, "WIDTH", double.NaN);
            double h = LineSorter.AttrDouble(page, "HEIGHT", double.NaN);
            double diam = Math.Sqrt(w * w + h * h);
            Traverse(page, diam);
        }

        private static void Traverse(XElement pageOrBlock, double diam)
        {
            var toBeSorted = new List<Item>();
            var unsorted = new List<XElement>();

            foreach (var element in pageOrBlock.Elements().ToList())
            {
                string tag = element.Name.LocalName;
                if (tag == "TEXTBLOCK")
                {
                    var orders = new List<double>();
                    double begX = double.NaN, begY = double.NaN, endX = double.NaN, endY = double.NaN;
                    foreach (var line in element.Elements("LINE"))
                    {
                        orders.Add(LineSorter.AttrDouble(line, "ORDER", double.NaN));
                        double x = LineSorter.AttrDouble(line, "X", double.NaN);
                        double y = LineSorter.AttrDouble(line, "Y", double.NaN);
                        double lw = LineSorter.AttrDouble(line, "WIDTH", double.NaN);
                        double lh = LineSorter.AttrDouble(line, "HEIGHT", double.NaN);
                        // 元のコードでは is_first が True のままなので、始まりも毎回更新される
                        begX = x + lw / 2; begY = y;
                        endX = x + lw / 2; endY = y + lh;
                    }
                    if (orders.Count == 0) continue; // 行のない文字ブロックは、どちらのリストにも入らない
                    toBeSorted.Add(new Item
                    {
                        Order = orders[orders.Count / 2],
                        BegX = begX, BegY = begY, EndX = endX, EndY = endY,
                        Element = element,
                    });
                }
                else if (tag == "LINE")
                {
                    double x = LineSorter.AttrDouble(element, "X", double.NaN);
                    double y = LineSorter.AttrDouble(element, "Y", double.NaN);
                    double lw = LineSorter.AttrDouble(element, "WIDTH", double.NaN);
                    double lh = LineSorter.AttrDouble(element, "HEIGHT", double.NaN);
                    toBeSorted.Add(new Item
                    {
                        Order = LineSorter.AttrDouble(element, "ORDER", double.NaN),
                        BegX = x + lw / 2, BegY = y,
                        EndX = x + lw / 2, EndY = y + lh,
                        Element = element,
                    });
                }
                else if (tag == "BLOCK")
                {
                    Traverse(element, diam);
                    unsorted.Add(element);
                }
                else
                {
                    unsorted.Add(element);
                }
            }

            int num = toBeSorted.Count;
            // 要素が1つだけのときは、元のコードでも順番は変わらないので何もしない
            if (num < 2) return;

            double minOrder = toBeSorted.Min(t => t.Order);
            double maxOrder = toBeSorted.Max(t => t.Order);
            double orderRange = maxOrder - minOrder;

            double Weight(int i, int j)
            {
                Item a = toBeSorted[i];
                Item b = toBeSorted[j];
                // 元のコードは orderRange が0だとエラーで止まる。ここでは順番の差を0として扱う
                double orderD = orderRange != 0 ? Math.Abs(a.Order - b.Order) / orderRange : 0;
                double dx = b.BegX - a.EndX;
                double dy = b.BegY - a.EndY;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                return dist / diam + orderD;
            }

            // グラフを作る。隣の要素（と、20個未満なら1つ飛ばしの要素）とだけつなぐ。
            // 辺を追加した順番が、たどる順番になる（networkx と同じ）
            var adjacency = new List<int>[num];
            var weights = new Dictionary<(int, int), double>();
            for (int i = 0; i < num; i++) adjacency[i] = new List<int>();
            void AddEdge(int u, int v, double wt)
            {
                if (!weights.ContainsKey((u, v))) adjacency[u].Add(v);
                weights[(u, v)] = wt;
            }
            int maxStep = num < 20 ? 3 : 2;
            for (int step = 1; step < maxStep; step++)
            {
                for (int i = 0; i < num - step; i++)
                {
                    AddEdge(i, i + step, Weight(i, i + step));
                    AddEdge(i + step, i, Weight(i + step, i));
                }
            }

            List<int> minPath = FindMinimumHamiltonianPath(num, adjacency, weights);
            if (minPath != null)
            {
                var ordered = minPath.Select(i => toBeSorted[i].Element).Concat(unsorted);
                LineSorter.SetChildren(pageOrBlock, ordered);
            }
        }

        /// <summary>
        /// 先頭（0）から最後（num-1）まで、すべての要素を1回ずつ通る経路のうち、重みの合計が最小のもの。
        /// networkx の all_simple_paths と同じ順番で経路をたどり、同じ重みなら先に見つかった方を使う。
        /// </summary>
        private static List<int> FindMinimumHamiltonianPath(int num, List<int>[] adjacency, Dictionary<(int, int), double> weights)
        {
            int target = num - 1;
            double minWeight = 99999;
            List<int> minPath = null;
            var path = new List<int> { 0 };
            var visited = new bool[num];
            visited[0] = true;

            void Consider(List<int> p)
            {
                double total = 0;
                for (int k = 0; k + 1 < p.Count; k++) total += weights[(p[k], p[k + 1])];
                if (total < minWeight)
                {
                    minWeight = total;
                    minPath = new List<int>(p);
                }
            }

            void Dfs(int node)
            {
                if (path.Count == num - 1)
                {
                    // 残りは終点だけ。終点につながっていれば、すべてを通る経路になる
                    if (!visited[target] && adjacency[node].Contains(target))
                    {
                        path.Add(target);
                        Consider(path);
                        path.RemoveAt(path.Count - 1);
                    }
                    return;
                }
                foreach (int child in adjacency[node])
                {
                    if (visited[child]) continue;
                    if (child == target) continue; // 途中で終点に着く経路は、すべてを通らないので数えない
                    visited[child] = true;
                    path.Add(child);
                    Dfs(child);
                    path.RemoveAt(path.Count - 1);
                    visited[child] = false;
                }
            }

            Dfs(0);
            return minPath;
        }
    }
}
