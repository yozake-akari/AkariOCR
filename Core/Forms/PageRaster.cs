using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OcrApp.Ocr;

namespace OcrApp.Forms
{
    /// <summary>
    /// ページ画像の明るさ（グレー、1画素1バイト）。チェックボックスが塗られているかの判定に使う。
    /// OCRに使った画像と同じ大きさで作るので、OCR結果の座標をそのまま使える。
    /// </summary>
    public sealed class PageRaster
    {
        private readonly byte[] _gray;

        public int Width { get; }
        public int Height { get; }

        private PageRaster(byte[] gray, int width, int height)
        {
            _gray = gray;
            Width = width;
            Height = height;
            Threshold = ComputeThreshold(gray);
        }

        /// <summary>
        /// 「暗い（インクがある）」とみなす明るさの境目。ページごとに決める。
        /// 紙の明るさ（明るさの中央値。ページの大部分は紙なので）と、インクの明るさ（暗いほうから0.5%の明るさ）の真ん中。
        /// くすんで暗い紙や、薄いコピーでも、紙とインクを見分けられるようにするため。
        /// 紙とインクの差がほとんどない（白紙など）ときは、128（明るさの半分）を使う。
        /// </summary>
        public int Threshold { get; }

        private static int ComputeThreshold(byte[] gray)
        {
            if (gray == null || gray.Length == 0) return 128;
            var histogram = new int[256];
            foreach (byte v in gray) histogram[v]++;

            int Percentile(double p)
            {
                long target = (long)(gray.Length * p);
                long sum = 0;
                for (int i = 0; i < 256; i++)
                {
                    sum += histogram[i];
                    if (sum > target) return i;
                }
                return 255;
            }

            int paper = Percentile(0.5);
            int ink = Percentile(0.005);
            if (paper - ink < 40) return 128;
            return (paper + ink) / 2;
        }

        /// <summary>PDFのページ画像（BGRA）から作る。</summary>
        public static PageRaster FromPageImage(PageImage image)
        {
            var gray = new byte[image.Width * image.Height];
            for (int y = 0; y < image.Height; y++)
            {
                int s = y * image.Stride;
                int d = y * image.Width;
                for (int x = 0; x < image.Width; x++, s += 4)
                {
                    gray[d + x] = ToGray(image.Pixels[s + 2], image.Pixels[s + 1], image.Pixels[s]);
                }
            }
            return new PageRaster(gray, image.Width, image.Height);
        }

        /// <summary>画像ファイルの Bitmap から作る（透明な部分は白とみなす）。</summary>
        public static PageRaster FromBitmap(Bitmap source)
        {
            int w = source.Width, h = source.Height;
            using (var flat = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(flat))
                {
                    g.Clear(Color.White);
                    g.DrawImage(source, new Rectangle(0, 0, w, h), 0, 0, w, h, GraphicsUnit.Pixel);
                }

                var gray = new byte[w * h];
                BitmapData bd = flat.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    var row = new byte[bd.Stride];
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), row, 0, bd.Stride);
                        for (int x = 0; x < w; x++)
                        {
                            gray[y * w + x] = ToGray(row[x * 3 + 2], row[x * 3 + 1], row[x * 3]);
                        }
                    }
                }
                finally
                {
                    flat.UnlockBits(bd);
                }
                return new PageRaster(gray, w, h);
            }
        }

        /// <summary>時計回りに degrees 度（0・90・180・270）回した画像を作る。0 ならそのまま返す。</summary>
        public PageRaster Rotate(int degrees)
        {
            degrees = ((degrees % 360) + 360) % 360;
            if (degrees == 0) return this;
            int w = Width, h = Height;
            if (degrees == 180)
            {
                var g180 = new byte[w * h];
                for (int i = 0; i < g180.Length; i++) g180[i] = _gray[g180.Length - 1 - i];
                return new PageRaster(g180, w, h);
            }

            // 90・270 度は幅と高さが入れ替わる
            var g = new byte[w * h];
            for (int r = 0; r < w; r++)          // 新しい行（元の列）
            {
                for (int c = 0; c < h; c++)      // 新しい列（元の行）
                {
                    int src = degrees == 90
                        ? (h - 1 - c) * w + r            // 時計回り：新(r, c) = 元(行 h-1-c, 列 r)
                        : c * w + (w - 1 - r);           // 反時計回り：新(r, c) = 元(行 c, 列 w-1-r)
                    g[r * h + c] = _gray[src];
                }
            }
            return new PageRaster(g, h, w);
        }

        private static byte ToGray(byte r, byte g, byte b) => (byte)((r * 299 + g * 587 + b * 114) / 1000);

        /// <summary>その画素が暗い（インクがある）か。境目はページごとに決めた Threshold。画像の外なら false。</summary>
        public bool IsDark(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height && _gray[y * Width + x] < Threshold;

        /// <summary>範囲の中で、暗い画素（インクがある画素）の割合（0〜1）。</summary>
        public double DarkRatio(Rectangle area)
        {
            area.Intersect(new Rectangle(0, 0, Width, Height));
            if (area.Width <= 0 || area.Height <= 0) return 0;
            long dark = 0;
            for (int y = area.Top; y < area.Bottom; y++)
            {
                int row = y * Width;
                for (int x = area.Left; x < area.Right; x++)
                {
                    if (_gray[row + x] < Threshold) dark++;
                }
            }
            return (double)dark / ((long)area.Width * area.Height);
        }
    }
}
