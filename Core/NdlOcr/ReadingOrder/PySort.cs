// Python の list.sort（sorted）と同じ順番で比較・並べ替えをする。
//
// CPython の Objects/listobject.c（count_run、binarysort）の手順を参考に C# で書き直したもの。
//   Copyright (c) 2001 Python Software Foundation; All Rights Reserved
//   ライセンス：PSF License Agreement for Python（Docs\licenses\Python-LICENSE.txt）
//   変更点：C から C# への書き直し。64個以上の要素の並べ替えは簡略化（下記）。
// NDLOCR-Lite の読み順（reorder.py の sort_lines_local）は、矛盾を含みうる比較関数で
// 並べ替えているため、並べ替えの手順そのものを Python に合わせる必要がある。
//
// ・要素が64個未満のとき：CPython の count_run と binarysort を、そのまま再現する。
//   count_run は Python 3.13 で作り直されているため、3.12 まで用と 3.13 以降用の両方を用意した。
//   3.13 以降用は、Python 3.13 の sorted() と2万通りの試験で結果が一致することを確かめてある。
//   1つの文字ブロックに64行以上あることはまれなので、実際にはほぼこちらだけが使われる。
// ・64個以上のとき：同じ考え方（連続区間＋挿入ソート＋安定マージ）で並べる。
//   CPython が使う「ギャロップ」の細かい手順は省略しているため、比較関数に矛盾がある場合だけ
//   順番が Python と異なることがある。

using System;
using System.Collections.Generic;

namespace OcrApp.NdlOcr.ReadingOrder
{
    public static class PySort
    {
        /// <summary>
        /// 再現する Python の版。NDLOCR-Lite のデスクトップ版に入っている Python に合わせる。
        /// true なら 3.13 以降、false なら 3.12 まで。
        /// NDLOCR-Lite ver.2.0.0 のデスクトップ版には python313.dll が入っているので true。
        /// </summary>
        public static bool UsePython313 { get; set; } = true;

        /// <summary>cmp(a, b) が負なら「a は b より前」。Python の functools.cmp_to_key と同じ意味。</summary>
        public static void Sort<T>(List<T> list, Func<T, T, double> cmp)
        {
            int n = list.Count;
            if (n < 2) return;
            bool Lt(T a, T b) => cmp(a, b) < 0;

            int minrun = ComputeMinRun(n);
            var runs = new List<(int start, int length)>();
            int lo = 0;
            int remaining = n;
            while (remaining > 0)
            {
                int runLen;
                if (UsePython313)
                {
                    runLen = CountRun313(list, lo, remaining, Lt);
                }
                else
                {
                    runLen = CountRun(list, lo, lo + remaining, Lt, out bool descending);
                    if (descending) list.Reverse(lo, runLen);
                }
                if (runLen < minrun)
                {
                    int force = remaining <= minrun ? remaining : minrun;
                    BinarySort(list, lo, lo + force, lo + runLen, Lt);
                    runLen = force;
                }
                runs.Add((lo, runLen));
                lo += runLen;
                remaining -= runLen;
            }

            // 区間を左から順に安定マージする（64個未満なら区間は1つなので何もしない）
            while (runs.Count > 1)
            {
                var merged = new List<(int start, int length)>();
                for (int i = 0; i < runs.Count; i += 2)
                {
                    if (i + 1 < runs.Count)
                    {
                        MergeAdjacent(list, runs[i].start, runs[i].length, runs[i + 1].length, Lt);
                        merged.Add((runs[i].start, runs[i].length + runs[i + 1].length));
                    }
                    else
                    {
                        merged.Add(runs[i]);
                    }
                }
                runs = merged;
            }
        }

        private static int ComputeMinRun(int n)
        {
            int r = 0;
            while (n >= 64)
            {
                r |= n & 1;
                n >>= 1;
            }
            return n + r;
        }

        /// <summary>CPython 3.12 までの count_run。</summary>
        private static int CountRun<T>(List<T> a, int lo, int hi, Func<T, T, bool> lt, out bool descending)
        {
            descending = false;
            int p = lo + 1;
            if (p == hi) return 1;
            int n = 2;
            if (lt(a[p], a[p - 1]))
            {
                descending = true;
                for (p = p + 1; p < hi; ++p, ++n)
                {
                    if (!lt(a[p], a[p - 1])) break;
                }
            }
            else
            {
                for (p = p + 1; p < hi; ++p, ++n)
                {
                    if (lt(a[p], a[p - 1])) break;
                }
            }
            return n;
        }

        /// <summary>
        /// CPython 3.13 以降の count_run。先頭から続く「並んでいる区間」の長さを返す。
        /// 下がっていく区間だった場合は、ここで向きを反転する。
        /// </summary>
        private static int CountRun313<T>(List<T> a, int lo, int nRemaining, Func<T, T, bool> lt)
        {
            int n;
            for (n = 1; n < nRemaining; ++n)
            {
                if (lt(a[lo + n], a[lo + n - 1])) break;
            }
            if (n == nRemaining) return n;

            if (n > 1)
            {
                if (lt(a[lo], a[lo + n - 1])) return n;
                a.Reverse(lo, n); // ここまで全部「等しい」ので反転して下がる区間として続ける
            }
            ++n;

            int neq = 0;
            void ReverseLastNeq()
            {
                if (neq != 0)
                {
                    ++neq;
                    a.Reverse(lo + n - neq, neq);
                    neq = 0;
                }
            }

            for (; n < nRemaining; ++n)
            {
                if (lt(a[lo + n], a[lo + n - 1]))
                {
                    ReverseLastNeq();
                }
                else
                {
                    if (lt(a[lo + n - 1], a[lo + n])) break;
                    ++neq;
                }
            }
            ReverseLastNeq();
            a.Reverse(lo, n);

            for (; n < nRemaining; ++n)
            {
                if (lt(a[lo + n], a[lo + n - 1])) break;
            }
            return n;
        }

        /// <summary>CPython の binarysort（二分探索つき挿入ソート）。[lo, start) は並び済み。</summary>
        private static void BinarySort<T>(List<T> a, int lo, int hi, int start, Func<T, T, bool> lt)
        {
            if (lo == start) ++start;
            for (; start < hi; ++start)
            {
                int l = lo;
                int r = start;
                T pivot = a[r];
                do
                {
                    int p = l + ((r - l) >> 1);
                    if (lt(pivot, a[p])) r = p;
                    else l = p + 1;
                } while (l < r);
                for (int p = start; p > l; --p) a[p] = a[p - 1];
                a[l] = pivot;
            }
        }

        private static void MergeAdjacent<T>(List<T> a, int start, int lenA, int lenB, Func<T, T, bool> lt)
        {
            var left = a.GetRange(start, lenA);
            var right = a.GetRange(start + lenA, lenB);
            int i = 0, j = 0, k = start;
            while (i < left.Count && j < right.Count)
            {
                // 右が左より「小さい」ときだけ右を先に出す（安定）
                if (lt(right[j], left[i])) a[k++] = right[j++];
                else a[k++] = left[i++];
            }
            while (i < left.Count) a[k++] = left[i++];
            while (j < right.Count) a[k++] = right[j++];
        }
    }
}
