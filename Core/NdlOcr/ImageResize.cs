// 画像の縮小・拡大。
// NDLOCR-Lite（Python）と同じ結果になるよう、使っているライブラリの計算方法をそのまま再現する。
//   ・レイアウト認識（DEIM）の前処理 … Pillow の Image.resize（既定のバイキュービック）
//   ・文字認識（PARSeq）の前処理      … OpenCV の cv2.resize（INTER_LINEAR）
// どちらも整数（固定小数点）で計算しているため、ここでも同じ桁数・同じ丸め方で計算する。
//
// 計算の手順は、次のソースコードを参考に C# で書き直したもの（ライセンスは Docs\licenses を参照）：
//   ・Pillow の src/libImaging/Resample.c
//     Copyright (c) 1997-2011 by Secret Labs AB, Copyright (c) 1995-2011 by Fredrik Lundh and contributors,
//     Copyright (c) 2010 by Jeffrey 'Alex' Clark and contributors（MIT-CMU License）
//   ・OpenCV の modules/imgproc/src/resize.cpp
//     Copyright (C) 2000-2024, OpenCV contributors（Apache License 2.0）
//   変更点：C・C++ から C# への書き直し。必要な部分だけにした。

using System;

namespace OcrApp.NdlOcr
{
    public static class ImageResize
    {
        // ---------------------------------------------------------------
        // Pillow のバイキュービック（Resample.c の再現）
        // ---------------------------------------------------------------

        private const int PilPrecisionBits = 32 - 8 - 2;

        public static RgbImage PilBicubic(RgbImage src, int outWidth, int outHeight)
        {
            RgbImage current = src;
            if (outWidth != src.Width)
            {
                current = PilHorizontal(current, outWidth);
            }
            if (outHeight != src.Height)
            {
                current = PilVertical(current, outHeight);
            }
            return ReferenceEquals(current, src) ? Copy(src) : current;
        }

        private static double BicubicFilter(double x)
        {
            const double a = -0.5;
            if (x < 0.0) x = -x;
            if (x < 1.0) return ((a + 2.0) * x - (a + 3.0)) * x * x + 1;
            if (x < 2.0) return (((x - 5) * x + 8) * x - 4) * a;
            return 0.0;
        }

        /// <summary>Pillow の precompute_coeffs と normalize_coeffs_8bpc の再現。</summary>
        private static void PilCoefficients(int inSize, int outSize, out int ksize, out int[] bounds, out int[] kk)
        {
            const double filterSupport = 2.0;
            double scale = (double)inSize / outSize;
            double filterScale = scale < 1.0 ? 1.0 : scale;
            double support = filterSupport * filterScale;
            ksize = (int)Math.Ceiling(support) * 2 + 1;

            bounds = new int[outSize * 2];
            kk = new int[outSize * ksize];
            var pre = new double[ksize];

            for (int xx = 0; xx < outSize; xx++)
            {
                double center = (xx + 0.5) * scale;
                double ww = 0.0;
                double ss = 1.0 / filterScale;

                int xmin = (int)(center - support + 0.5);
                if (xmin < 0) xmin = 0;
                int xmax = (int)(center + support + 0.5);
                if (xmax > inSize) xmax = inSize;
                xmax -= xmin;

                Array.Clear(pre, 0, ksize);
                for (int x = 0; x < xmax; x++)
                {
                    double w = BicubicFilter((x + xmin - center + 0.5) * ss);
                    pre[x] = w;
                    ww += w;
                }
                for (int x = 0; x < xmax; x++)
                {
                    if (ww != 0.0) pre[x] /= ww;
                }
                for (int x = 0; x < ksize; x++)
                {
                    double v = pre[x] * (1 << PilPrecisionBits);
                    kk[xx * ksize + x] = pre[x] < 0 ? (int)(-0.5 + v) : (int)(0.5 + v);
                }
                bounds[xx * 2] = xmin;
                bounds[xx * 2 + 1] = xmax;
            }
        }

        private static byte PilClip8(int value)
        {
            // Pillow の clip8：負なら0、上限を超えたら255、それ以外は桁を戻す
            if (value <= 0) return 0;
            int shifted = value >> PilPrecisionBits;
            return shifted >= 255 ? (byte)255 : (byte)shifted;
        }

        private static RgbImage PilHorizontal(RgbImage src, int outWidth)
        {
            PilCoefficients(src.Width, outWidth, out int ksize, out int[] bounds, out int[] kk);
            var dst = new RgbImage(outWidth, src.Height);
            byte[] s = src.Data;
            byte[] d = dst.Data;
            int half = 1 << (PilPrecisionBits - 1);

            for (int y = 0; y < src.Height; y++)
            {
                int srcRow = y * src.Width * 3;
                int dstRow = y * outWidth * 3;
                for (int xx = 0; xx < outWidth; xx++)
                {
                    int xmin = bounds[xx * 2];
                    int xmax = bounds[xx * 2 + 1];
                    int kOff = xx * ksize;
                    int ss0 = half, ss1 = half, ss2 = half;
                    for (int x = 0; x < xmax; x++)
                    {
                        int p = srcRow + (x + xmin) * 3;
                        int k = kk[kOff + x];
                        ss0 += s[p] * k;
                        ss1 += s[p + 1] * k;
                        ss2 += s[p + 2] * k;
                    }
                    int q = dstRow + xx * 3;
                    d[q] = PilClip8(ss0);
                    d[q + 1] = PilClip8(ss1);
                    d[q + 2] = PilClip8(ss2);
                }
            }
            return dst;
        }

        private static RgbImage PilVertical(RgbImage src, int outHeight)
        {
            PilCoefficients(src.Height, outHeight, out int ksize, out int[] bounds, out int[] kk);
            var dst = new RgbImage(src.Width, outHeight);
            byte[] s = src.Data;
            byte[] d = dst.Data;
            int half = 1 << (PilPrecisionBits - 1);
            int rowBytes = src.Width * 3;

            for (int yy = 0; yy < outHeight; yy++)
            {
                int ymin = bounds[yy * 2];
                int ymax = bounds[yy * 2 + 1];
                int kOff = yy * ksize;
                int dstRow = yy * rowBytes;
                for (int i = 0; i < rowBytes; i++)
                {
                    int ss = half;
                    for (int y = 0; y < ymax; y++)
                    {
                        ss += s[(y + ymin) * rowBytes + i] * kk[kOff + y];
                    }
                    d[dstRow + i] = PilClip8(ss);
                }
            }
            return dst;
        }

        // ---------------------------------------------------------------
        // OpenCV の INTER_LINEAR（resize.cpp の8ビット経路の再現）
        // ---------------------------------------------------------------

        private const int CvCoefBits = 11;
        private const int CvCoefScale = 1 << CvCoefBits; // 2048

        public static RgbImage Cv2Linear(RgbImage src, int outWidth, int outHeight)
        {
            int sw = src.Width;
            int sh = src.Height;
            double scaleX = (double)sw / outWidth;
            double scaleY = (double)sh / outHeight;

            // 横方向の参照位置と重み
            var xofs0 = new int[outWidth];
            var xofs1 = new int[outWidth];
            var alpha0 = new int[outWidth];
            var alpha1 = new int[outWidth];
            for (int dx = 0; dx < outWidth; dx++)
            {
                float fx = (float)((dx + 0.5) * scaleX - 0.5);
                int sx = (int)Math.Floor(fx);
                fx -= sx;
                if (sx < 0) { fx = 0; sx = 0; }
                if (sx >= sw - 1) { fx = 0; sx = sw - 1; }
                xofs0[dx] = sx;
                xofs1[dx] = Math.Min(sx + 1, sw - 1);
                alpha0[dx] = SaturateShort((1f - fx) * CvCoefScale);
                alpha1[dx] = SaturateShort(fx * CvCoefScale);
            }

            // 縦方向の参照位置と重み
            var yofs0 = new int[outHeight];
            var yofs1 = new int[outHeight];
            var beta0 = new int[outHeight];
            var beta1 = new int[outHeight];
            for (int dy = 0; dy < outHeight; dy++)
            {
                float fy = (float)((dy + 0.5) * scaleY - 0.5);
                int sy = (int)Math.Floor(fy);
                fy -= sy;
                if (sy < 0) { fy = 0; sy = 0; }
                if (sy >= sh - 1) { fy = 0; sy = sh - 1; }
                yofs0[dy] = sy;
                yofs1[dy] = Math.Min(sy + 1, sh - 1);
                beta0[dy] = SaturateShort((1f - fy) * CvCoefScale);
                beta1[dy] = SaturateShort(fy * CvCoefScale);
            }

            // 各元の行を横方向に縮小した結果（整数、2048倍）。必要な行だけ作る
            var rowCache = new int[sh][];
            int[] HRow(int sy)
            {
                if (rowCache[sy] != null) return rowCache[sy];
                var r = new int[outWidth * 3];
                int baseIdx = sy * sw * 3;
                for (int dx = 0; dx < outWidth; dx++)
                {
                    int p0 = baseIdx + xofs0[dx] * 3;
                    int p1 = baseIdx + xofs1[dx] * 3;
                    for (int c = 0; c < 3; c++)
                    {
                        r[dx * 3 + c] = src.Data[p0 + c] * alpha0[dx] + src.Data[p1 + c] * alpha1[dx];
                    }
                }
                rowCache[sy] = r;
                return r;
            }

            var dst = new RgbImage(outWidth, outHeight);
            for (int dy = 0; dy < outHeight; dy++)
            {
                int[] s0 = HRow(yofs0[dy]);
                int[] s1 = HRow(yofs1[dy]);
                int b0 = beta0[dy];
                int b1 = beta1[dy];
                int dstRow = dy * outWidth * 3;
                for (int i = 0; i < outWidth * 3; i++)
                {
                    int v = (((b0 * (s0[i] >> 4)) >> 16) + ((b1 * (s1[i] >> 4)) >> 16) + 2) >> 2;
                    dst.Data[dstRow + i] = v < 0 ? (byte)0 : (v > 255 ? (byte)255 : (byte)v);
                }
            }
            return dst;
        }

        private static int SaturateShort(float v)
        {
            // OpenCV の saturate_cast<short>：最も近い整数へ（ちょうど半分なら偶数側）
            double r = Math.Round((double)v, MidpointRounding.ToEven);
            if (r > short.MaxValue) return short.MaxValue;
            if (r < short.MinValue) return short.MinValue;
            return (int)r;
        }

        private static RgbImage Copy(RgbImage src)
        {
            var data = new byte[src.Data.Length];
            Buffer.BlockCopy(src.Data, 0, data, 0, data.Length);
            return new RgbImage(src.Width, src.Height, data);
        }
    }
}
