using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using OcrApp.Ocr;
using Windows.UI;

namespace OcrApp.Pdf
{
    /// <summary>PDFページの寸法などの情報（Windows.Data.Pdf が返す値）。</summary>
    public sealed class PdfPageInfo
    {
        public PdfPageInfo(int pageNumber, double widthDip, double heightDip, int rotationDegrees, string mediaBox, string cropBox)
        {
            PageNumber = pageNumber;
            WidthDip = widthDip;
            HeightDip = heightDip;
            RotationDegrees = rotationDegrees;
            MediaBox = mediaBox;
            CropBox = cropBox;
        }

        /// <summary>1から始まるページ番号。</summary>
        public int PageNumber { get; }

        /// <summary>表示上の幅（DIP = 1/96インチ）。回転を反映した値。</summary>
        public double WidthDip { get; }

        /// <summary>表示上の高さ（DIP = 1/96インチ）。回転を反映した値。</summary>
        public double HeightDip { get; }

        /// <summary>表示上の幅（ポイント = 1/72インチ）。</summary>
        public double WidthPt => WidthDip * 72.0 / 96.0;

        /// <summary>表示上の高さ（ポイント = 1/72インチ）。</summary>
        public double HeightPt => HeightDip * 72.0 / 96.0;

        /// <summary>ページの回転（0 / 90 / 180 / 270）。</summary>
        public int RotationDegrees { get; }

        /// <summary>診断用の MediaBox 表記。</summary>
        public string MediaBox { get; }

        /// <summary>診断用の CropBox 表記。</summary>
        public string CropBox { get; }
    }

    /// <summary>画像化した1ページ。</summary>
    public sealed class RenderedPdfPage
    {
        public RenderedPdfPage(PdfPageInfo info, int requestedDpi, double effectiveDpi, PageImage image, TimeSpan elapsed)
        {
            Info = info;
            RequestedDpi = requestedDpi;
            EffectiveDpi = effectiveDpi;
            Image = image;
            Elapsed = elapsed;
        }

        public PdfPageInfo Info { get; }
        public int RequestedDpi { get; }

        /// <summary>実際に使った解像度。巨大なページでは上限を超えないよう下げることがある。</summary>
        public double EffectiveDpi { get; }

        /// <summary>BGRA の画素データ。</summary>
        public PageImage Image { get; }

        public TimeSpan Elapsed { get; }
    }

    /// <summary>
    /// Windows.Data.Pdf を使ってPDFのページを画像にする。
    /// PDFはメモリ上のデータから開くので、処理中に元ファイルをロックし続けない。
    /// </summary>
    public sealed class PdfPageRenderer : IDisposable
    {
        /// <summary>1ページの画像の最大ピクセル数（約4000万。A3を300dpiで余裕を持って描画できる程度）。</summary>
        public const long MaxPixelsPerPage = 40000000;

        private const int ErrorWrongPasswordHResult = unchecked((int)0x8007052B);

        private readonly InMemoryRandomAccessStream _source;
        private readonly PdfDocument _document;
        private bool _disposed;

        private PdfPageRenderer(InMemoryRandomAccessStream source, PdfDocument document)
        {
            _source = source;
            _document = document;
        }

        public int PageCount => (int)_document.PageCount;

        /// <summary>所有者パスワード（印刷制限など）付きのPDFでも true になることがある。</summary>
        public bool IsPasswordProtected => _document.IsPasswordProtected;

        /// <summary>メモリに読み込んだPDFを開く（読み込みは PdfSourceFile.Read で行う）。</summary>
        public static async Task<PdfPageRenderer> OpenAsync(byte[] bytes)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes));
            }

            var stream = new InMemoryRandomAccessStream();
            try
            {
                await stream.WriteAsync(bytes.AsBuffer());
                stream.Seek(0);
                PdfDocument document = await PdfDocument.LoadFromStreamAsync(stream);
                return new PdfPageRenderer(stream, document);
            }
            catch (Exception ex)
            {
                stream.Dispose();

                if (ex.HResult == ErrorWrongPasswordHResult)
                {
                    throw new PdfProcessingException(
                        PdfErrorKind.PasswordProtected,
                        "このPDFはパスワードで保護されているため開けません。パスワード付きPDFには対応していません。",
                        ex);
                }

                throw new PdfProcessingException(
                    PdfErrorKind.InvalidPdf,
                    "PDFを開けませんでした。ファイルが壊れているか、PDF形式ではない可能性があります。",
                    ex);
            }
        }

        /// <summary>指定ページ（1から始まる番号）を画像にする。</summary>
        public async Task<RenderedPdfPage> RenderPageAsync(int pageNumber, int dpi, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            if (pageNumber < 1 || pageNumber > PageCount)
            {
                throw new ArgumentOutOfRangeException(nameof(pageNumber));
            }

            if (dpi < 72 || dpi > 1200)
            {
                throw new ArgumentOutOfRangeException(nameof(dpi));
            }

            cancellationToken.ThrowIfCancellationRequested();
            Stopwatch stopwatch = Stopwatch.StartNew();

            try
            {
                using (PdfPage page = _document.GetPage((uint)(pageNumber - 1)))
                {
                    PdfPageInfo info = CreateInfo(page, pageNumber);

                    double effectiveDpi = dpi;
                    double pixelCount = ToPixels(info.WidthDip, effectiveDpi) * (double)ToPixels(info.HeightDip, effectiveDpi);
                    if (pixelCount > MaxPixelsPerPage)
                    {
                        effectiveDpi = Math.Floor(dpi * Math.Sqrt(MaxPixelsPerPage / pixelCount));
                    }

                    var options = new PdfPageRenderOptions
                    {
                        DestinationWidth = ToPixels(info.WidthDip, effectiveDpi),
                        DestinationHeight = ToPixels(info.HeightDip, effectiveDpi),
                        BackgroundColor = Colors.White,

                        // すぐに読み戻すので、圧縮のないBMPにして時間を節約する
                        BitmapEncoderId = BitmapEncoder.BmpEncoderId,
                    };

                    byte[] pixels;
                    int width;
                    int height;
                    using (var output = new InMemoryRandomAccessStream())
                    {
                        await page.RenderToStreamAsync(output, options).AsTask(cancellationToken);
                        output.Seek(0);

                        // 画素データを直接取り出す（System.Drawing を介さず、コピーを減らす）
                        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.BmpDecoderId, output);
                        PixelDataProvider provider = await decoder.GetPixelDataAsync(
                            BitmapPixelFormat.Bgra8,
                            BitmapAlphaMode.Ignore,
                            new BitmapTransform(),
                            ExifOrientationMode.IgnoreExifOrientation,
                            ColorManagementMode.DoNotColorManage);
                        pixels = provider.DetachPixelData();
                        width = (int)decoder.PixelWidth;
                        height = (int)decoder.PixelHeight;
                    }

                    // 不透明（アルファ=255）にそろえる
                    for (int i = 3; i < pixels.Length; i += 4)
                    {
                        pixels[i] = 255;
                    }

                    var image = new PageImage(pixels, width, height, width * 4);
                    stopwatch.Stop();
                    return new RenderedPdfPage(info, dpi, effectiveDpi, image, stopwatch.Elapsed);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (!(ex is ArgumentOutOfRangeException))
            {
                throw new PdfProcessingException(
                    PdfErrorKind.PageRenderFailed,
                    $"{pageNumber}ページ目を画像にできませんでした。",
                    ex);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _source.Dispose();
            _disposed = true;
        }

        private static uint ToPixels(double dip, double dpi)
        {
            return (uint)Math.Max(1, Math.Round(dip * dpi / 96.0));
        }

        private static PdfPageInfo CreateInfo(PdfPage page, int pageNumber)
        {
            int rotation;
            switch (page.Rotation)
            {
                case PdfPageRotation.Rotate90: rotation = 90; break;
                case PdfPageRotation.Rotate180: rotation = 180; break;
                case PdfPageRotation.Rotate270: rotation = 270; break;
                default: rotation = 0; break;
            }

            PdfPageDimensions d = page.Dimensions;
            return new PdfPageInfo(
                pageNumber,
                page.Size.Width,
                page.Size.Height,
                rotation,
                FormatRect(d.MediaBox),
                FormatRect(d.CropBox));
        }

        private static string FormatRect(Windows.Foundation.Rect r)
        {
            return $"[{r.X:0.##}, {r.Y:0.##}, {r.Width:0.##} × {r.Height:0.##}]";
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(PdfPageRenderer));
            }
        }
    }
}
