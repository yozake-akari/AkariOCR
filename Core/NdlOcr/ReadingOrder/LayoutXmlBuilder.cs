// レイアウト認識の結果を、行（LINE）・文字ブロック（TEXTBLOCK）・その他のブロック（BLOCK）の
// 入れ子の形（XML）に組み立てる。
// NDLOCR-Lite の src/ndl_parser.py（convert_to_xml_string3 と、その中で使う関数）を C# に移植したもの。
// 元のプログラム：Copyright (c) 2023, National Diet Library, Japan（CC BY 4.0）
//   https://github.com/ndl-lab/ndlocr-lite
// 変更点：C# への書き換え。文字列を組み立てて読み直す代わりに、直接 XElement を作る。
// 元の動きを再現するため、元のコードの癖もそのまま写している（コメント参照）。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml.Linq;

namespace OcrApp.NdlOcr.ReadingOrder
{
    public static class LayoutXmlBuilder
    {
        private const double ScoreThr = 0.1;
        private const int MinBboxSize = 5;
        private const int RefineMargin = 50;

        /// <summary>英語のクラス名 → XML の TYPE に書く日本語名（ndl_parser.py の categories）。</summary>
        private static readonly Dictionary<string, string> OrgNames = new Dictionary<string, string>
        {
            { "text_block", "本文ブロック" },
            { "line_main", "本文" },
            { "line_caption", "キャプション" },
            { "line_ad", "広告文字" },
            { "line_note", "割注" },
            { "line_note_tochu", "頭注" },
            { "block_fig", "図版" },
            { "block_ad", "広告" },
            { "block_pillar", "柱" },
            { "block_folio", "ノンブル" },
            { "block_rubi", "ルビ" },
            { "block_chart", "組織図" },
            { "block_eqn", "数式" },
            { "block_cfm", "化学式" },
            { "block_eng", "欧文" },
            { "block_table", "表組" },
            { "line_title", "タイトル本文" },
        };

        public static string ToOrgName(string name) => OrgNames.TryGetValue(name, out string org) ? org : name;

        private sealed class Det
        {
            public int X0, Y0, X1, Y1;
            public double Conf;
            public double PredCharCnt;
            public double PredMarkdown;
        }

        private struct Pt
        {
            public int X, Y;
            public Pt(int x, int y) { X = x; Y = y; }
        }

        /// <summary>convert_to_xml_string3 に相当。PAGE 要素を返す。</summary>
        public static XElement Build(IReadOnlyList<NdlDetection> detections, string[] classes, int imgW, int imgH)
        {
            int nClasses = classes.Length;
            var resBbox = new List<Det>[nClasses];
            for (int c = 0; c < nClasses; c++) resBbox[c] = new List<Det>();
            var resTextboxes = new List<Det>();

            foreach (var d in detections)
            {
                if (d.ClassIndex < 0 || d.ClassIndex >= nClasses) continue;
                var det = new Det
                {
                    X0 = d.X0, Y0 = d.Y0, X1 = d.X1, Y1 = d.Y1,
                    Conf = d.Confidence,
                    PredCharCnt = d.PredCharCount,
                    PredMarkdown = d.PredMarkdown,
                };
                if (d.ClassIndex == 0) resTextboxes.Add(det);
                resBbox[d.ClassIndex].Add(det);
            }

            int tbCls = IndexOf(classes, "text_block");
            int baCls = IndexOf(classes, "block_ad");
            int tableCls = IndexOf(classes, "block_table");

            // textblock_to_rect：小さすぎる文字ブロック（幅も高さも5未満）は除く
            var tbPolygons = new List<Pt[]>();
            foreach (var t in resTextboxes)
            {
                if (t.X1 - t.X0 < MinBboxSize && t.Y1 - t.Y0 < MinBboxSize) continue;
                tbPolygons.Add(new[] { new Pt(t.X0, t.Y0), new Pt(t.X0, t.Y1), new Pt(t.X1, t.Y1), new Pt(t.X1, t.Y0) });
            }

            // get_relationship_rect：行を、中心点を含む文字ブロック・広告・表のどれかに振り分ける
            var tbInfo = new List<List<(int c, int j)>>();
            for (int i = 0; i < tbPolygons.Count; i++) tbInfo.Add(new List<(int, int)>());
            var adInfo = new List<List<(int c, int j)>>();
            for (int i = 0; i < resBbox[baCls].Count; i++) adInfo.Add(new List<(int, int)>());
            var tableInfo = new List<List<(int c, int j)>>();
            for (int i = 0; i < resBbox[tableCls].Count; i++) tableInfo.Add(new List<(int, int)>());
            var independLines = new List<(int c, int j)>();

            for (int c = 0; c < nClasses; c++)
            {
                if (!classes[c].StartsWith("line_", StringComparison.Ordinal)) continue;
                for (int j = 0; j < resBbox[c].Count; j++)
                {
                    Det line = resBbox[c][j];
                    if (line.Conf < ScoreThr) continue;
                    bool inAny = false;
                    int cx = (line.X0 + line.X1) / 2;
                    int cy = (line.Y0 + line.Y1) / 2;
                    for (int i = 0; i < tbPolygons.Count; i++)
                    {
                        if (PointInPolygon(cx, cy, tbPolygons[i], false) >= 0)
                        {
                            tbInfo[i].Add((c, j));
                            inAny = true;
                            break;
                        }
                    }
                    if (!inAny)
                    {
                        for (int i = 0; i < resBbox[baCls].Count; i++)
                        {
                            if (IsInBlock(resBbox[baCls][i], line))
                            {
                                adInfo[i].Add((c, j));
                                inAny = true;
                                break;
                            }
                        }
                    }
                    if (!inAny)
                    {
                        for (int i = 0; i < resBbox[tableCls].Count; i++)
                        {
                            if (IsInBlock(resBbox[tableCls][i], line))
                            {
                                tableInfo[i].Add((c, j));
                                inAny = true;
                                break;
                            }
                        }
                    }
                    if (!inAny) independLines.Add((c, j));
                }
            }

            RefineTbRelationship(tbPolygons, tbInfo, tbCls);

            var page = new XElement("PAGE",
                new XAttribute("IMAGENAME", "image"),
                new XAttribute("WIDTH", imgW.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("HEIGHT", imgH.ToString(CultureInfo.InvariantCulture)));

            // 表の中身
            for (int i = 0; i < resBbox[tableCls].Count; i++)
            {
                Det tb = resBbox[tableCls][i];
                var block = BlockElement("表組", tb);
                foreach (var (c, j) in tableInfo[i])
                {
                    Det line = resBbox[c][j];
                    if (line.Conf < ScoreThr) continue;
                    block.Add(LineElement(ToOrgName(classes[c]), line));
                }
                page.Add(block);
            }

            // 広告の中身（広告は、後の「その他のブロック」でも空の BLOCK として出力される。元のコードと同じ）
            for (int i = 0; i < resBbox[baCls].Count; i++)
            {
                Det ad = resBbox[baCls][i];
                var block = BlockElement("広告", ad);
                foreach (var (c, j) in adInfo[i])
                {
                    Det line = resBbox[c][j];
                    if (line.Conf < ScoreThr) continue;
                    block.Add(LineElement(ToOrgName(classes[c]), line));
                }
                page.Add(block);
            }

            // 文字ブロックと、その中の行
            for (int j = 0; j < tbInfo.Count; j++)
            {
                if (tbInfo[j] == null) continue;
                var textBlock = new XElement("TEXTBLOCK",
                    new XElement("SHAPE", new XElement("POLYGON", new XAttribute("POINTS", PolygonPoints(tbPolygons[j])))));

                if (tbInfo[j].Count == 0)
                {
                    // 行のない文字ブロックは、ブロック全体を1行として扱う（CONF と PRED_CHAR_CNT はなし）
                    BboxFromPoly(tbPolygons[j], out int x, out int y, out int w, out int h);
                    if (w >= MinBboxSize && h >= MinBboxSize)
                    {
                        textBlock.Add(new XElement("LINE",
                            new XAttribute("TYPE", ToOrgName(classes[1])),
                            new XAttribute("X", Str(x)), new XAttribute("Y", Str(y)),
                            new XAttribute("WIDTH", Str(w)), new XAttribute("HEIGHT", Str(h))));
                    }
                }
                else
                {
                    foreach (var (cId, i) in tbInfo[j])
                    {
                        // 元のコードは、文字ブロックの番号で res_bbox[text_block] を引いている
                        // （小さすぎて除いたブロックがあると番号がずれるが、そのまま再現する）
                        if (i >= resBbox[cId].Count) continue;
                        Det line = resBbox[cId][i];
                        if (line.Conf < ScoreThr) continue;
                        if (cId == tbCls)
                        {
                            BboxFromPoly(tbPolygons[i], out int x, out int y, out int w, out int h);
                            if (w >= MinBboxSize && h >= MinBboxSize)
                            {
                                textBlock.Add(LineElement(ToOrgName(classes[1]), x, y, w, h, line));
                            }
                        }
                        else
                        {
                            textBlock.Add(LineElement(ToOrgName(classes[cId]), line));
                        }
                    }
                }
                page.Add(textBlock);
            }

            // どのブロックにも入らない行
            foreach (var (c, j) in independLines)
            {
                Det line = resBbox[c][j];
                if (line.Conf < ScoreThr) continue;
                page.Add(LineElement(ToOrgName(classes[c]), line));
            }

            // 表以外のブロック（図、柱、ノンブルなど）
            for (int c = 0; c < nClasses; c++)
            {
                string cls = classes[c];
                if (!cls.StartsWith("block_", StringComparison.Ordinal) || cls == "block_table") continue;
                foreach (Det b in resBbox[c])
                {
                    if (b.Conf < ScoreThr) continue;
                    page.Add(BlockElement(ToOrgName(cls), b));
                }
            }

            return page;
        }

        private static int IndexOf(string[] classes, string name)
        {
            int i = Array.IndexOf(classes, name);
            if (i < 0) throw new InvalidOperationException($"ndl.yaml に {name} がありません。");
            return i;
        }

        private static string Str(int v) => v.ToString(CultureInfo.InvariantCulture);

        private static string ConfStr(double conf) =>
            Math.Round(conf, 3, MidpointRounding.ToEven).ToString("0.000", CultureInfo.InvariantCulture);

        private static string CountStr(double v) =>
            Math.Round(v, 0, MidpointRounding.ToEven).ToString("0", CultureInfo.InvariantCulture);

        private static XElement LineElement(string type, Det line) =>
            LineElement(type, line.X0, line.Y0, line.X1 - line.X0, line.Y1 - line.Y0, line);

        private static XElement LineElement(string type, int x, int y, int w, int h, Det src) =>
            new XElement("LINE",
                new XAttribute("TYPE", type),
                new XAttribute("X", Str(x)), new XAttribute("Y", Str(y)),
                new XAttribute("WIDTH", Str(w)), new XAttribute("HEIGHT", Str(h)),
                new XAttribute("CONF", ConfStr(src.Conf)),
                new XAttribute("PRED_CHAR_CNT", CountStr(src.PredCharCnt)),
                new XAttribute("PRED_MARKDOWN", CountStr(src.PredMarkdown)));

        private static XElement BlockElement(string type, Det b) =>
            new XElement("BLOCK",
                new XAttribute("TYPE", type),
                new XAttribute("X", Str(b.X0)), new XAttribute("Y", Str(b.Y0)),
                new XAttribute("WIDTH", Str(b.X1 - b.X0)), new XAttribute("HEIGHT", Str(b.Y1 - b.Y0)),
                new XAttribute("CONF", ConfStr(b.Conf)));

        private static string PolygonPoints(Pt[] poly)
        {
            var parts = new List<string>();
            foreach (var p in poly) { parts.Add(Str(p.X)); parts.Add(Str(p.Y)); }
            return string.Join(",", parts);
        }

        private static void BboxFromPoly(Pt[] poly, out int x, out int y, out int w, out int h)
        {
            int x1 = poly[0].X, y1 = poly[0].Y, x2 = poly[0].X, y2 = poly[0].Y;
            for (int i = 1; i < poly.Length; i++)
            {
                x1 = Math.Min(x1, poly[i].X);
                y1 = Math.Min(y1, poly[i].Y);
                x2 = Math.Max(x2, poly[i].X);
                y2 = Math.Max(y2, poly[i].Y);
            }
            x = x1; y = y1; w = x2 - x1; h = y2 - y1;
        }

        /// <summary>is_in_block_ad（行の中心が、ブロックの枠の中（境界を含む）にあるか）。</summary>
        private static bool IsInBlock(Det block, Det line)
        {
            int cx = (line.X0 + line.X1) / 2;
            int cy = (line.Y0 + line.Y1) / 2;
            return block.X0 <= cx && cx <= block.X1 && block.Y0 <= cy && cy <= block.Y1;
        }

        /// <summary>
        /// point_in_polygon の再現。内側なら1（measureDist なら辺までの距離）、
        /// 外側なら-1（measureDist なら負の距離）、境界上なら0。
        /// </summary>
        private static double PointInPolygon(int x, int y, Pt[] polygon, bool measureDist)
        {
            int n = polygon.Length;
            bool inside = false;
            double minDist = double.PositiveInfinity;
            double xinters = 0;

            int px = polygon[0].X, py = polygon[0].Y;
            for (int i = 1; i <= n; i++)
            {
                int sx = polygon[i % n].X, sy = polygon[i % n].Y;
                if (Math.Min(py, sy) < y && y <= Math.Max(py, sy) && x <= Math.Max(px, sx))
                {
                    if (py != sy)
                    {
                        xinters = (double)(y - py) * (sx - px) / (sy - py) + px;
                    }
                    if (px == sx || x <= xinters) inside = !inside;
                }
                if (measureDist)
                {
                    double dist = PointLineDistance(x, y, px, py, sx, sy);
                    if (dist < minDist) minDist = dist;
                }
                px = sx; py = sy;
            }

            for (int i = 0; i < n; i++)
            {
                int sx = polygon[i].X, sy = polygon[i].Y;
                int ex = polygon[(i + 1) % n].X, ey = polygon[(i + 1) % n].Y;
                if ((sy == ey && sy == y && Math.Min(sx, ex) <= x && x <= Math.Max(sx, ex)) ||
                    (sx == ex && sx == x && Math.Min(sy, ey) <= y && y <= Math.Max(sy, ey)))
                {
                    return 0;
                }
            }

            if (measureDist) return inside ? minDist : -minDist;
            return inside ? 1 : -1;
        }

        private static double PointLineDistance(double px, double py, double x1, double y1, double x2, double y2)
        {
            double lenSq = (x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1);
            if (lenSq == 0) return Hypot(px - x1, py - y1);
            double t = ((px - x1) * (x2 - x1) + (py - y1) * (y2 - y1)) / lenSq;
            t = Math.Max(0, Math.Min(1, t));
            double projX = x1 + t * (x2 - x1);
            double projY = y1 + t * (y2 - y1);
            return Hypot(px - projX, py - projY);
        }

        private static double Hypot(double a, double b) => Math.Sqrt(a * a + b * b);

        /// <summary>refine_tb_relationship：他の文字ブロックにすっぽり入っているブロックを、外側にまとめる。</summary>
        private static void RefineTbRelationship(List<Pt[]> polygons, List<List<(int c, int j)>> tbInfo, int tbCls)
        {
            for (int ci = 0; ci < polygons.Count; ci++)
            {
                if (tbInfo[ci] == null) continue;
                for (int pi = 0; pi < polygons.Count; pi++)
                {
                    if (ci == pi) continue;
                    if (tbInfo[pi] == null) continue;
                    bool allIn = true;
                    foreach (var p in polygons[ci])
                    {
                        if (PointInPolygon(p.X, p.Y, polygons[pi], true) < -RefineMargin) allIn = false;
                    }
                    if (allIn)
                    {
                        if (tbInfo[ci].Count == 0) tbInfo[pi].Add((tbCls, ci));
                        else tbInfo[pi].AddRange(tbInfo[ci]);
                        tbInfo[ci] = null;
                        break;
                    }
                }
            }

            // 中身が「文字ブロック」だけのものは空にする
            for (int i = 0; i < tbInfo.Count; i++)
            {
                if (tbInfo[i] == null) continue;
                bool onlyTb = true;
                foreach (var (c, _) in tbInfo[i])
                {
                    if (c != tbCls) { onlyTb = false; break; }
                }
                if (onlyTb) tbInfo[i] = new List<(int, int)>();
            }
        }
    }
}
