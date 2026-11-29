using System;

namespace OcrApp.Ocr
{
    /// <summary>
    /// BGRA（1画素4バイト）の画素データ。上の行から順に並ぶ。
    /// PDFのページを画像化した結果を、System.Drawing.Bitmap を介さずにOCRへ渡すために使う。
    /// </summary>
    public sealed class PageImage
    {
        public PageImage(byte[] pixels, int width, int height, int stride)
        {
            if (pixels == null) throw new ArgumentNullException(nameof(pixels));
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (stride < width * 4) throw new ArgumentOutOfRangeException(nameof(stride));
            if ((long)stride * height > pixels.LongLength) throw new ArgumentException("画素データの長さが足りません。", nameof(pixels));

            Pixels = pixels;
            Width = width;
            Height = height;
            Stride = stride;
        }

        public byte[] Pixels { get; }
        public int Width { get; }
        public int Height { get; }
        public int Stride { get; }
    }
}
