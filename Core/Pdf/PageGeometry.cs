using System;

namespace OcrApp.Pdf
{
    /// <summary>PDFの座標（ポイント、左下原点、Yは上向き）。</summary>
    public struct PdfPoint
    {
        public PdfPoint(double x, double y)
        {
            X = x;
            Y = y;
        }

        public double X { get; }
        public double Y { get; }

        public static double Distance(PdfPoint a, PdfPoint b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }

    /// <summary>
    /// ページの表示範囲（CropBox）と回転から、
    /// 「画面に表示された向きの画像のピクセル座標」を「PDF内部の座標」へ変換する。
    /// </summary>
    public sealed class PageGeometry
    {
        public PageGeometry(double left, double bottom, double right, double top, int rotation)
        {
            Left = Math.Min(left, right);
            Right = Math.Max(left, right);
            Bottom = Math.Min(bottom, top);
            Top = Math.Max(bottom, top);
            Rotation = NormalizeRotation(rotation);
        }

        /// <summary>CropBox（MediaBox との重なり部分）。単位はポイント。</summary>
        public double Left { get; }
        public double Bottom { get; }
        public double Right { get; }
        public double Top { get; }

        /// <summary>表示時の時計回りの回転（0 / 90 / 180 / 270）。</summary>
        public int Rotation { get; }

        public double BoxWidth => Right - Left;
        public double BoxHeight => Top - Bottom;

        /// <summary>画面に表示されたときの幅（ポイント）。</summary>
        public double DisplayWidth => Rotation == 90 || Rotation == 270 ? BoxHeight : BoxWidth;

        /// <summary>画面に表示されたときの高さ（ポイント）。</summary>
        public double DisplayHeight => Rotation == 90 || Rotation == 270 ? BoxWidth : BoxHeight;

        /// <summary>
        /// 表示向きの画像上の点（左上原点、Yは下向き、ピクセル）を、PDF内部の座標へ変換する。
        /// </summary>
        public PdfPoint ImageToPdf(double pixelX, double pixelY, int imageWidth, int imageHeight)
        {
            // 表示上の位置（ポイント）。u は左から、v は上から。
            double u = pixelX * DisplayWidth / imageWidth;
            double v = pixelY * DisplayHeight / imageHeight;

            switch (Rotation)
            {
                case 90:
                    return new PdfPoint(Left + v, Bottom + u);
                case 180:
                    return new PdfPoint(Right - u, Bottom + v);
                case 270:
                    return new PdfPoint(Right - v, Top - u);
                default:
                    return new PdfPoint(Left + u, Top - v);
            }
        }

        public static int NormalizeRotation(int rotation)
        {
            int r = ((rotation % 360) + 360) % 360;

            // 90度単位以外の値は規格外なので、最も近い90度単位に丸める
            return (int)(Math.Round(r / 90.0) * 90) % 360;
        }

        public override string ToString()
        {
            return FormattableString.Invariant(
                $"表示範囲 [{Left:0.##}, {Bottom:0.##}, {Right:0.##}, {Top:0.##}]　回転 {Rotation}°　表示サイズ {DisplayWidth:0.#} × {DisplayHeight:0.#} pt");
        }
    }
}
