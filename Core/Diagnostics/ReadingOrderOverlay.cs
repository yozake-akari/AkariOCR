using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OcrApp.Layout;
using OcrApp.Ocr;

namespace OcrApp.Diagnostics
{
    /// <summary>
    /// 読み順の確認用画像を作る。各行を枠で囲み、読む順番の番号を付ける。
    /// 枠の色は文章のまとまり（ブロック）ごとに変える。
    /// </summary>
    public static class ReadingOrderOverlay
    {
        private static readonly Color[] Palette =
        {
            Color.FromArgb(220, 30, 30),
            Color.FromArgb(30, 100, 220),
            Color.FromArgb(20, 150, 60),
            Color.FromArgb(200, 120, 0),
            Color.FromArgb(150, 40, 180),
            Color.FromArgb(0, 150, 160),
        };

        /// <summary>画素データに直接描き込んで PNG として保存する（描き込んだ画素データは元に戻らない）。</summary>
        public static void DrawAndSave(PageImage image, IReadOnlyList<OrderedLine> orderedLines, string pngPath)
        {
            GCHandle handle = GCHandle.Alloc(image.Pixels, GCHandleType.Pinned);
            try
            {
                using (var bitmap = new Bitmap(image.Width, image.Height, image.Stride, PixelFormat.Format32bppArgb, handle.AddrOfPinnedObject()))
                {
                    double unit = MedianHeight(orderedLines);
                    float penWidth = (float)Math.Max(2, unit / 8);
                    float fontSize = (float)Math.Max(10, unit * 0.6);

                    using (Graphics g = Graphics.FromImage(bitmap))
                    using (var font = new Font("Arial", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var labelBrush = new SolidBrush(Color.FromArgb(230, 255, 255, 255)))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        for (int i = 0; i < orderedLines.Count; i++)
                        {
                            OrderedLine ordered = orderedLines[i];
                            Color color = Palette[ordered.BlockIndex % Palette.Length];
                            OcrQuad q = ordered.Line.Box;
                            PointF[] points =
                            {
                                new PointF(q.X1, q.Y1),
                                new PointF(q.X2, q.Y2),
                                new PointF(q.X3, q.Y3),
                                new PointF(q.X4, q.Y4),
                            };

                            using (var pen = new Pen(color, penWidth))
                            using (var textBrush = new SolidBrush(color))
                            {
                                g.DrawPolygon(pen, points);

                                string label = (i + 1).ToString();
                                SizeF size = g.MeasureString(label, font);
                                var labelRect = new RectangleF(q.X1 - size.Width - 2, q.Y1, size.Width, size.Height);
                                g.FillRectangle(labelBrush, labelRect);
                                g.DrawString(label, font, textBrush, labelRect.Location);
                            }
                        }
                    }

                    bitmap.Save(pngPath, ImageFormat.Png);
                }
            }
            finally
            {
                handle.Free();
            }
        }

        private static double MedianHeight(IReadOnlyList<OrderedLine> lines)
        {
            var heights = new List<double>();
            foreach (OrderedLine line in lines)
            {
                RectangleF b = line.Line.Box.GetBounds();
                heights.Add(Math.Min(b.Width, b.Height));
            }

            if (heights.Count == 0)
            {
                return 20;
            }

            heights.Sort();
            return heights[heights.Count / 2];
        }
    }
}
