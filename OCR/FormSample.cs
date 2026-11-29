using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OcrApp.Forms;
using OcrApp.Ocr;
using OcrApp.Pdf;

namespace OcrApp
{
    /// <summary>帳票の見本（1つ目のファイルの1ページ目）の画像化と読み取り。ファイルは読むだけ。</summary>
    internal static class FormSample
    {
        /// <summary>帳票は読み間違いの影響が大きいので、常に高い精度（300dpi）で読む。</summary>
        public const int OcrDpi = 300;

        /// <summary>プレビュー表示用の解像度。</summary>
        public const int PreviewDpi = 100;

        public static readonly string[] SupportedExtensions = { ".pdf", ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" };

        public const string FileFilter = "PDF・画像 (*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff)|*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff";

        public static bool IsPdf(string path) =>
            string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

        /// <summary>プレビュー用の画像（PDFなら1ページ目）を作る。</summary>
        public static Task<Bitmap> LoadPreviewAsync(string file)
        {
            return Task.Run(async () =>
            {
                if (IsPdf(file))
                {
                    byte[] bytes = PdfSourceFile.Read(file);
                    using (PdfPageRenderer renderer = await PdfPageRenderer.OpenAsync(bytes))
                    {
                        RenderedPdfPage page = await renderer.RenderPageAsync(1, PreviewDpi, CancellationToken.None);
                        return ToBitmap(page.Image);
                    }
                }

                return LoadImageFile(file);
            });
        }

        /// <summary>
        /// 見本のページを読み取る（PDFなら1ページ目）。チェックボックスの判定用の明るさの情報も返す。
        /// 帳票の抜き出しと同じく、図版の読み直しと向きの補正をする（向きを直したら、明るさの情報も同じ向きにする）。
        /// fields と sampleVertical は、既にあるテンプレートを編集するときの向きの確認に使う（新しいテンプレートなら空）。
        /// </summary>
        public static Task<(OcrImageResult Ocr, PageRaster Raster)> RecognizeFirstPageAsync(OcrEngine engine, string file, IReadOnlyList<FormField> fields, bool sampleVertical)
        {
            bool checkDirection = fields != null && fields.Count > 0;
            return Task.Run(async () =>
            {
                if (IsPdf(file))
                {
                    byte[] bytes = PdfSourceFile.Read(file);
                    using (PdfPageRenderer renderer = await PdfPageRenderer.OpenAsync(bytes))
                    {
                        RenderedPdfPage page = await renderer.RenderPageAsync(1, OcrDpi, CancellationToken.None);
                        OcrImageResult ocr = FormPageReader.Read(o => engine.Recognize(page.Image, o), fields, sampleVertical, checkDirection);
                        return (ocr, PageRaster.FromPageImage(page.Image).Rotate(ocr.Rotation));
                    }
                }

                using (Bitmap bitmap = LoadImageFile(file))
                {
                    OcrImageResult ocr = FormPageReader.Read(o => engine.Recognize(bitmap, o), fields, sampleVertical, checkDirection);
                    return (ocr, PageRaster.FromBitmap(bitmap).Rotate(ocr.Rotation));
                }
            });
        }

        /// <summary>時計回りの度数を、Bitmap.RotateFlip の指定に変える。</summary>
        public static RotateFlipType ToRotateFlip(int degrees)
        {
            switch (((degrees % 360) + 360) % 360)
            {
                case 90: return RotateFlipType.Rotate90FlipNone;
                case 180: return RotateFlipType.Rotate180FlipNone;
                case 270: return RotateFlipType.Rotate270FlipNone;
                default: return RotateFlipType.RotateNoneFlipNone;
            }
        }

        public static Bitmap LoadImageFile(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            using (var stream = new MemoryStream(bytes))
            using (Image image = Image.FromStream(stream))
            {
                return new Bitmap(image);
            }
        }

        public static Bitmap ToBitmap(PageImage image)
        {
            var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb);
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < image.Height; y++)
                {
                    Marshal.Copy(image.Pixels, y * image.Stride, data.Scan0 + y * data.Stride, image.Width * 4);
                }
            }
            finally
            {
                bitmap.UnlockBits(data);
            }

            return bitmap;
        }
    }
}
