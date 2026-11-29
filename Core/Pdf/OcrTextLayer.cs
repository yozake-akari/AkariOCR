using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OcrApp.Layout;
using OcrApp.Ocr;

namespace OcrApp.Pdf
{
    /// <summary>
    /// OCR結果から、不可視文字（Text Rendering Mode 3）を描くPDFの命令列を作る。
    /// 行は渡された順番のままPDFへ書き込む（＝テキスト抽出・読み上げの順番になる）。
    /// tagged が true のとき、文章のまとまり（ブロック）ごとに
    /// 「/P &lt;&lt;/MCID n&gt;&gt; BDC … EMC」で囲み、段落タグと結び付けられるようにする。
    /// </summary>
    public static class OcrTextLayer
    {
        private const double MinimumSize = 0.5;     // これより小さい行は無視（ポイント）
        private const double MinimumScale = 5;      // 水平倍率の下限（％）
        private const double MaximumScale = 1000;   // 水平倍率の上限（％）

        public static string Build(
            IReadOnlyList<OrderedLine> lines,
            int imageWidth,
            int imageHeight,
            PageGeometry geometry,
            string fontResourceName,
            bool tagged,
            out int writtenLineCount,
            out int markedContentCount)
        {
            if (lines == null) throw new ArgumentNullException(nameof(lines));
            if (geometry == null) throw new ArgumentNullException(nameof(geometry));
            if (imageWidth <= 0 || imageHeight <= 0) throw new ArgumentOutOfRangeException(nameof(imageWidth));

            var sb = new StringBuilder();
            writtenLineCount = 0;
            markedContentCount = 0;

            double unit = MedianLineHeight(lines.Select(l => l.Line).ToList());

            // 同じブロックの連続した行をまとめて書き込む
            int index = 0;
            while (index < lines.Count)
            {
                int block = lines[index].BlockIndex;
                var blockText = new StringBuilder();
                int blockLines = 0;

                while (index < lines.Count && lines[index].BlockIndex == block)
                {
                    if (AppendLine(blockText, lines[index].Line, imageWidth, imageHeight, geometry, fontResourceName, unit))
                    {
                        blockLines++;
                    }

                    index++;
                }

                if (blockLines == 0)
                {
                    continue;
                }

                if (tagged)
                {
                    sb.Append("/P <</MCID ").Append(markedContentCount.ToString(CultureInfo.InvariantCulture)).Append(">> BDC\n");
                }

                sb.Append("BT\n");
                sb.Append("3 Tr\n");   // 不可視文字モード（塗りも線も描かない）
                sb.Append(blockText);
                sb.Append("ET\n");

                if (tagged)
                {
                    sb.Append("EMC\n");
                    markedContentCount++;
                }

                writtenLineCount += blockLines;
            }

            return sb.ToString();
        }

        /// <summary>1行分の命令を追加する。書き込んだら true。</summary>
        private static bool AppendLine(
            StringBuilder sb,
            OcrLineInfo line,
            int imageWidth,
            int imageHeight,
            PageGeometry geometry,
            string fontResourceName,
            double unit)
        {
            {
                string text = Sanitize(line.Text);
                if (text.Length == 0)
                {
                    return false;
                }

                OcrQuad q = FixSqueezedVerticalLine(line.Box, text.Length, unit, imageWidth);
                PdfPoint topLeft = geometry.ImageToPdf(q.X1, q.Y1, imageWidth, imageHeight);
                PdfPoint topRight = geometry.ImageToPdf(q.X2, q.Y2, imageWidth, imageHeight);
                PdfPoint bottomRight = geometry.ImageToPdf(q.X3, q.Y3, imageWidth, imageHeight);
                PdfPoint bottomLeft = geometry.ImageToPdf(q.X4, q.Y4, imageWidth, imageHeight);

                // 行の向き：上辺と下辺の向きの平均（傾いた行にも対応）
                double dx = ((bottomRight.X - bottomLeft.X) + (topRight.X - topLeft.X)) / 2;
                double dy = ((bottomRight.Y - bottomLeft.Y) + (topRight.Y - topLeft.Y)) / 2;
                double length = Math.Sqrt(dx * dx + dy * dy);

                // 行の高さ：左辺と右辺の長さの平均
                double height = (PdfPoint.Distance(topLeft, bottomLeft) + PdfPoint.Distance(topRight, bottomRight)) / 2;

                if (length < MinimumSize || height < MinimumSize)
                {
                    return false;
                }

                double cos = dx / length;
                double sin = dy / length;

                // 全文字の幅は 1em（= 文字サイズ）なので、水平倍率で行の幅に合わせる
                double scale = 100.0 * length / (text.Length * height);
                scale = Math.Max(MinimumScale, Math.Min(MaximumScale, scale));

                sb.Append('/').Append(fontResourceName).Append(' ').Append(Num(height)).Append(" Tf ");
                sb.Append(Num(scale)).Append(" Tz ");
                sb.Append(Num(cos)).Append(' ').Append(Num(sin)).Append(' ')
                  .Append(Num(-sin)).Append(' ').Append(Num(cos)).Append(' ')
                  .Append(Num(bottomLeft.X)).Append(' ').Append(Num(bottomLeft.Y)).Append(" Tm ");
                sb.Append('<');
                foreach (char c in text)
                {
                    sb.Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                }

                sb.Append("> Tj\n");
                return true;
            }
        }

        /// <summary>
        /// 縦書きなのに横長の四角形として返された行（背が高く、文字数に比べて極端に幅が狭い）は、
        /// 文字の選択範囲が周りの横書きの本文に大きくかぶってしまう。
        /// そこで、ページ端に近い側に寄せた細い縦長の帯に置き換え、文字を縦方向に並べる。
        /// </summary>
        private static OcrQuad FixSqueezedVerticalLine(OcrQuad q, int length, double unit, int imageWidth)
        {
            var bounds = q.GetBounds();
            double width = bounds.Width;
            double height = bounds.Height;
            bool horizontalTopEdge = Math.Abs(q.X2 - q.X1) >= Math.Abs(q.Y2 - q.Y1);

            if (!horizontalTopEdge || length < 2 || unit <= 0 || height <= unit * 2.5 || width >= length * height * 0.5)
            {
                return q;
            }

            float size = (float)Math.Max(1, Math.Min(width, height / length));
            bool nearLeftEdge = bounds.Left + width / 2 < imageWidth / 2.0;
            float left = nearLeftEdge ? bounds.Left : bounds.Right - size;
            float right = left + size;
            float top = bounds.Top;
            float bottom = bounds.Bottom;

            // 文字の進む向きが下向きになるよう、四隅を回転させた順で指定する
            // （1=右上, 2=右下, 3=左下, 4=左上 → 上辺は下向き、「上」は右向き）
            return new OcrQuad(right, top, right, bottom, left, bottom, left, top);
        }

        private static double MedianLineHeight(List<OcrLineInfo> lines)
        {
            var heights = new List<double>();
            foreach (OcrLineInfo line in lines)
            {
                OcrQuad q = line.Box;
                double left = Math.Sqrt((q.X4 - q.X1) * (q.X4 - q.X1) + (q.Y4 - q.Y1) * (q.Y4 - q.Y1));
                double right = Math.Sqrt((q.X3 - q.X2) * (q.X3 - q.X2) + (q.Y3 - q.Y2) * (q.Y3 - q.Y2));
                heights.Add((left + right) / 2);
            }

            if (heights.Count == 0)
            {
                return 0;
            }

            heights.Sort();
            return heights[heights.Count / 2];
        }

        /// <summary>制御文字を取り除く。</summary>
        private static string Sanitize(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c >= 0x20 && c != 0x7F)
                {
                    sb.Append(c);
                }
            }

            return sb.ToString().Trim();
        }

        private static string Num(double value)
        {
            return value.ToString("0.#####", CultureInfo.InvariantCulture);
        }
    }
}
