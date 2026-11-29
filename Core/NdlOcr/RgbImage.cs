// RGB画像（1画素3バイト、R・G・Bの順、行の詰め物なし）。
// NDLOCR-Lite（Python）は PIL で読み込んだ RGB の numpy 配列を使っているため、同じ並びにそろえる。

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace OcrApp.NdlOcr
{
    public sealed class RgbImage
    {
        public int Width { get; }
        public int Height { get; }

        /// <summary>RGB の順に並んだ画素。添字は (y * Width + x) * 3 + c。</summary>
        public byte[] Data { get; }

        public RgbImage(int width, int height)
            : this(width, height, new byte[checked(width * height * 3)])
        {
        }

        public RgbImage(int width, int height, byte[] data)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "画像の大きさが0です。");
            if (data == null || data.Length != checked(width * height * 3)) throw new ArgumentException("画素の数が合いません。", nameof(data));
            Width = width;
            Height = height;
            Data = data;
        }

        /// <summary>画像ファイルを読み込む（PNG、JPEG、BMP、TIFF、GIF）。ファイルは読むだけで変更しない。</summary>
        public static RgbImage FromFile(string path)
        {
            using (var bmp = new Bitmap(path))
            {
                return FromBitmap(bmp);
            }
        }

        /// <summary>Bitmap から変換する。透明度は捨てる（PIL の convert('RGB') と同じ扱い）。</summary>
        public static RgbImage FromBitmap(Bitmap source)
        {
            int w = source.Width;
            int h = source.Height;
            using (var bmp24 = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(bmp24))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(source, new Rectangle(0, 0, w, h), 0, 0, w, h, GraphicsUnit.Pixel);
                }

                var result = new RgbImage(w, h);
                BitmapData bd = bmp24.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    var row = new byte[bd.Stride];
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), row, 0, bd.Stride);
                        int dst = y * w * 3;
                        for (int x = 0; x < w; x++)
                        {
                            // メモリ上は B, G, R の順
                            result.Data[dst + x * 3 + 0] = row[x * 3 + 2];
                            result.Data[dst + x * 3 + 1] = row[x * 3 + 1];
                            result.Data[dst + x * 3 + 2] = row[x * 3 + 0];
                        }
                    }
                }
                finally
                {
                    bmp24.UnlockBits(bd);
                }
                return result;
            }
        }

        /// <summary>
        /// numpy の img[y0:y1, x0:x1] と同じ切り出し。範囲外は画像の内側に詰める。
        /// 切り出せる部分がなければ null を返す。
        /// </summary>
        public RgbImage Crop(int x0, int y0, int x1, int y1)
        {
            x0 = Clamp(x0, 0, Width);
            x1 = Clamp(x1, 0, Width);
            y0 = Clamp(y0, 0, Height);
            y1 = Clamp(y1, 0, Height);
            int w = x1 - x0;
            int h = y1 - y0;
            if (w <= 0 || h <= 0) return null;

            var result = new RgbImage(w, h);
            for (int y = 0; y < h; y++)
            {
                Buffer.BlockCopy(Data, ((y0 + y) * Width + x0) * 3, result.Data, y * w * 3, w * 3);
            }
            return result;
        }

        /// <summary>反時計回りに90度回転する（cv2.ROTATE_90_COUNTERCLOCKWISE と同じ）。</summary>
        public RgbImage RotateCounterClockwise()
        {
            // 元の幅 W・高さ H → 新しい幅 H・高さ W。新(行 r, 列 c) = 元(行 c, 列 W-1-r)
            var result = new RgbImage(Height, Width);
            for (int r = 0; r < Width; r++)
            {
                int srcX = Width - 1 - r;
                for (int c = 0; c < Height; c++)
                {
                    int s = (c * Width + srcX) * 3;
                    int d = (r * Height + c) * 3;
                    result.Data[d] = Data[s];
                    result.Data[d + 1] = Data[s + 1];
                    result.Data[d + 2] = Data[s + 2];
                }
            }
            return result;
        }

        /// <summary>時計回りに90度回転する。新(行 r, 列 c) = 元(行 H-1-c, 列 r)</summary>
        public RgbImage RotateClockwise()
        {
            var result = new RgbImage(Height, Width);
            for (int r = 0; r < Width; r++)
            {
                for (int c = 0; c < Height; c++)
                {
                    int s = ((Height - 1 - c) * Width + r) * 3;
                    int d = (r * Height + c) * 3;
                    result.Data[d] = Data[s];
                    result.Data[d + 1] = Data[s + 1];
                    result.Data[d + 2] = Data[s + 2];
                }
            }
            return result;
        }

        /// <summary>180度回転する。</summary>
        public RgbImage Rotate180()
        {
            var result = new RgbImage(Width, Height);
            int n = Width * Height;
            for (int i = 0; i < n; i++)
            {
                int s = (n - 1 - i) * 3;
                int d = i * 3;
                result.Data[d] = Data[s];
                result.Data[d + 1] = Data[s + 1];
                result.Data[d + 2] = Data[s + 2];
            }
            return result;
        }

        /// <summary>時計回りに degrees 度（0・90・180・270）回転した画像を返す。0 ならそのまま。</summary>
        public RgbImage RotateBy(int degrees)
        {
            switch (((degrees % 360) + 360) % 360)
            {
                case 90: return RotateClockwise();
                case 180: return Rotate180();
                case 270: return RotateCounterClockwise();
                default: return this;
            }
        }

        /// <summary>左上に寄せて、黒で埋めた正方形に置く（DEIM の前処理と同じ）。</summary>
        public RgbImage PadToSquareTopLeft()
        {
            int side = Math.Max(Width, Height);
            if (side == Width && side == Height) return this;
            var result = new RgbImage(side, side);
            for (int y = 0; y < Height; y++)
            {
                Buffer.BlockCopy(Data, y * Width * 3, result.Data, y * side * 3, Width * 3);
            }
            return result;
        }

        private static int Clamp(int v, int min, int max) => v < min ? min : (v > max ? max : v);
    }
}
