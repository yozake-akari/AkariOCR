// OCRエンジン（NDLOCR-Lite のモデルを使う）。
// 画面側からはこのクラスだけを使う。中身は Core\NdlOcr の移植部分に任せ、
// 結果をこのプログラム共通の形（OcrImageResult）に変換する。
//
// このクラスは EXE のフォルダーの model\ と config\ を読むだけで、
// 通信やファイルの書き込み・削除は行わない。

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using OcrApp.NdlOcr;

namespace OcrApp.Ocr
{
    public sealed class OcrEngine : IDisposable
    {
        private readonly string _baseDirectory;
        private readonly object _sync = new object();
        private NdlOcrEngine _engine;
        private bool _disposed;

        public OcrEngine(string baseDirectory)
        {
            if (string.IsNullOrWhiteSpace(baseDirectory))
            {
                throw new ArgumentException("フォルダーが指定されていません。", nameof(baseDirectory));
            }

            _baseDirectory = Path.GetFullPath(baseDirectory);
        }

        public string BaseDirectory => _baseDirectory;
        public string ModelDirectory => Path.Combine(_baseDirectory, "model");
        public string ConfigDirectory => Path.Combine(_baseDirectory, "config");

        public bool IsAvailable
        {
            get { lock (_sync) { return _engine != null && !_disposed; } }
        }

        /// <summary>足りないファイルの説明を返す（足りていれば空）。</summary>
        public static IReadOnlyList<string> FindMissingFiles(string directory)
        {
            var missing = new List<string>();
            string model = Path.Combine(directory, "model");
            string config = Path.Combine(directory, "config");
            if (!File.Exists(Path.Combine(config, "ndl.yaml"))) missing.Add(@"config\ndl.yaml");
            if (!File.Exists(Path.Combine(config, "NDLmoji.yaml"))) missing.Add(@"config\NDLmoji.yaml");
            if (!HasModel(model, NdlOcrEngine.DetectorPrefix, null)) missing.Add(@"model\deim-…onnx（レイアウト認識）");
            if (!HasModel(model, NdlOcrEngine.RecognizerPrefix, "-30-")) missing.Add(@"model\parseq-…-30-…onnx（文字認識）");
            if (!HasModel(model, NdlOcrEngine.RecognizerPrefix, "-50-")) missing.Add(@"model\parseq-…-50-…onnx（文字認識）");
            if (!HasModel(model, NdlOcrEngine.RecognizerPrefix, "-100-")) missing.Add(@"model\parseq-…-100-…onnx（文字認識）");
            return missing;
        }

        private static bool HasModel(string dir, string prefix, string marker)
        {
            if (!Directory.Exists(dir)) return false;
            return Directory.GetFiles(dir, "*.onnx", SearchOption.TopDirectoryOnly).Any(p =>
            {
                string name = Path.GetFileName(p);
                return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                       (marker == null || name.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0);
            });
        }

        /// <summary>ファイル不足時に表示する案内文。</summary>
        public static string BuildMissingFilesMessage(IEnumerable<string> missingFiles, string directory)
        {
            var sb = new StringBuilder();
            sb.AppendLine("文字を読み取るためのファイル（NDLOCR-Lite のモデル）が見つかりません。");
            sb.AppendLine();
            sb.AppendLine("不足しているファイル：");
            foreach (string name in missingFiles)
            {
                sb.AppendLine("  ・" + name);
            }

            sb.AppendLine();
            sb.AppendLine("置き場所：" + directory);
            sb.AppendLine();
            sb.Append("配布用の ZIP を解凍したときに、model フォルダーと config フォルダーが " +
                      "このプログラムと同じフォルダーにあるか確認してください。ZIP の中身はすべて一緒に解凍してください。");
            return sb.ToString();
        }

        /// <summary>診断用：モデルと設定のファイル一覧。</summary>
        public static IReadOnlyList<string> ListModelFiles(string directory)
        {
            var files = new List<string>();
            foreach (string sub in new[] { "model", "config" })
            {
                string dir = Path.Combine(directory, sub);
                if (!Directory.Exists(dir)) continue;
                files.AddRange(Directory.GetFiles(dir, "*.onnx", SearchOption.TopDirectoryOnly));
                files.AddRange(Directory.GetFiles(dir, "*.yaml", SearchOption.TopDirectoryOnly));
            }
            files.Sort(StringComparer.OrdinalIgnoreCase);
            return files;
        }

        /// <summary>モデルを読み込む。失敗時は OcrEngineException。</summary>
        public void Initialize()
        {
            lock (_sync)
            {
                ThrowIfDisposed();
                if (_engine != null) return;

                if (!Environment.Is64BitProcess)
                {
                    throw new OcrEngineException(OcrErrorKind.NotX64Process,
                        "このプログラムは64ビットで動かす必要があります。64ビット版のWindowsで実行してください。");
                }

                IReadOnlyList<string> missing = FindMissingFiles(_baseDirectory);
                if (missing.Count > 0)
                {
                    throw new OcrEngineException(OcrErrorKind.RequiredFilesMissing, BuildMissingFilesMessage(missing, _baseDirectory));
                }

                try
                {
                    _engine = NdlOcrEngine.Load(ModelDirectory, ConfigDirectory);
                }
                catch (Exception ex) when (ex is FileNotFoundException || ex is InvalidOperationException || ex is InvalidDataException)
                {
                    throw new OcrEngineException(OcrErrorKind.ModelLoadFailed, "モデルを読み込めませんでした。" + Environment.NewLine + ex.Message, ex);
                }
                catch (Exception ex) when (ex is DllNotFoundException || ex is BadImageFormatException || ex is TypeInitializationException || ex is EntryPointNotFoundException)
                {
                    throw new OcrEngineException(OcrErrorKind.InitializationFailed,
                        "OCRの部品（ONNX Runtime）を読み込めませんでした。ZIP の中身をすべて同じフォルダーに解凍したか確認してください。" +
                        Environment.NewLine + ex.Message, ex);
                }
                catch (Exception ex) when (!(ex is OcrEngineException))
                {
                    throw new OcrEngineException(OcrErrorKind.ModelLoadFailed, "モデルを読み込めませんでした。" + Environment.NewLine + ex.Message, ex);
                }
            }
        }

        /// <summary>画像ファイル（PNG / JPEG / BMP / TIFF など）を認識する。</summary>
        public OcrImageResult RecognizeFile(string imagePath)
        {
            if (string.IsNullOrWhiteSpace(imagePath))
            {
                throw new ArgumentException("画像ファイルが指定されていません。", nameof(imagePath));
            }

            Bitmap bitmap;
            try
            {
                // ファイルを開いたままにしないよう、いったんメモリに読み込む
                byte[] bytes = File.ReadAllBytes(imagePath);
                using (var ms = new MemoryStream(bytes))
                using (var loaded = new Bitmap(ms))
                {
                    bitmap = new Bitmap(loaded);
                }
            }
            catch (Exception ex) when (
                ex is IOException
                || ex is UnauthorizedAccessException
                || ex is ArgumentException
                || ex is NotSupportedException
                || ex is OutOfMemoryException
                || ex is ExternalException)
            {
                throw new OcrEngineException(OcrErrorKind.ImageLoadFailed, "画像を読み込めませんでした：" + imagePath, ex);
            }

            using (bitmap)
            {
                return Recognize(bitmap);
            }
        }

        /// <summary>メモリ上の画像を認識する。透明な部分は白として扱う。</summary>
        public OcrImageResult Recognize(Bitmap source) => Recognize(source, null);

        /// <summary>メモリ上の画像を認識する。options で追加の処理（向きの補正など）を指定できる。</summary>
        public OcrImageResult Recognize(Bitmap source, RecognizeOptions options)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));

            int width = source.Width;
            int height = source.Height;
            RgbImage rgb;
            using (var flat = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(flat))
                {
                    g.Clear(Color.White);
                    g.CompositingMode = CompositingMode.SourceOver;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    // 元画像のDPIによる拡大縮小を防ぐため、ピクセル単位で等倍描画する
                    g.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, width, height, GraphicsUnit.Pixel);
                }
                rgb = RgbImage.FromBitmap(flat);
            }
            return Run(rgb, options);
        }

        /// <summary>BGRA（1画素4バイト、上の行から順）の画素データを認識する（PDFのページ画像用）。</summary>
        public OcrImageResult Recognize(PageImage image) => Recognize(image, null);

        /// <summary>BGRA の画素データを認識する。options で追加の処理（向きの補正など）を指定できる。</summary>
        public OcrImageResult Recognize(PageImage image, RecognizeOptions options)
        {
            if (image == null) throw new ArgumentNullException(nameof(image));

            var rgb = new RgbImage(image.Width, image.Height);
            byte[] src = image.Pixels;
            byte[] dst = rgb.Data;
            for (int y = 0; y < image.Height; y++)
            {
                int s = y * image.Stride;
                int d = y * image.Width * 3;
                for (int x = 0; x < image.Width; x++)
                {
                    dst[d] = src[s + 2];     // R
                    dst[d + 1] = src[s + 1]; // G
                    dst[d + 2] = src[s];     // B
                    s += 4;
                    d += 3;
                }
            }
            return Run(rgb, options);
        }

        private OcrImageResult Run(RgbImage image, RecognizeOptions options)
        {
            options = options ?? RecognizeOptions.None;
            var ndlOptions = new NdlRecognizeOptions
            {
                RescanEmptyFigures = options.RescanEmptyFigures,
                AutoRotate = options.AutoRotate,
                Rotation = options.Rotation,
            };
            NdlPageResult page;
            var started = DateTime.UtcNow;
            lock (_sync)
            {
                ThrowIfDisposed();
                if (_engine == null)
                {
                    throw new OcrEngineException(OcrErrorKind.NotInitialized, "OCRの準備ができていません。");
                }

                try
                {
                    page = _engine.Recognize(image, ndlOptions);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    throw new OcrEngineException(OcrErrorKind.RecognitionFailed, "文字の読み取り中にエラーが発生しました：" + ex.Message, ex);
                }
            }

            var lines = new List<OcrLineInfo>(page.Lines.Count);
            foreach (NdlLineResult l in page.Lines)
            {
                lines.Add(ToLineInfo(l));
            }
            bool turned = page.Rotation == 90 || page.Rotation == 270;
            return new OcrImageResult(turned ? image.Height : image.Width, turned ? image.Width : image.Height, lines, DateTime.UtcNow - started)
            {
                Rotation = page.Rotation,
                OrientationNote = page.OrientationNote,
                RescannedRegions = page.RescannedRegions.ToArray(),
            };
        }

        /// <summary>NDLOCR-Lite の1行を、このプログラム共通の形に変換する。</summary>
        private static OcrLineInfo ToLineInfo(NdlLineResult l)
        {
            float x0 = l.X, y0 = l.Y, x1 = l.X + l.Width, y1 = l.Y + l.Height;
            bool vertical = l.IsVertical;
            OcrQuad box = MakeQuad(x0, y0, x1, y1, vertical);

            var words = new List<OcrWordInfo>();
            IReadOnlyList<RecognizedChar> chars = l.Recognition?.Chars ?? new List<RecognizedChar>();
            int n = chars.Count;
            for (int i = 0; i < n; i++)
            {
                // 文字ごとの位置はモデルから得られないので、行の枠を文字数で等分した目安を使う
                OcrQuad cb;
                if (vertical)
                {
                    float top = y0 + (y1 - y0) * i / n;
                    float bottom = y0 + (y1 - y0) * (i + 1) / n;
                    cb = MakeQuad(x0, top, x1, bottom, true);
                }
                else
                {
                    float left = x0 + (x1 - x0) * i / n;
                    float right = x0 + (x1 - x0) * (i + 1) / n;
                    cb = MakeQuad(left, y0, right, y1, false);
                }
                RecognizedChar c = chars[i];
                words.Add(new OcrWordInfo(c.Text, cb, c.Confidence, c.SecondText, c.SecondConfidence));
            }

            return new OcrLineInfo(l.Text, box, words, l.BlockIndex, l.TypeName,
                l.Recognition?.EndConfidence ?? 1f, vertical);
        }

        /// <summary>
        /// 四隅を、文字の進む向きに合わせた順（1=行頭の上、2=行末の上、3=行末の下、4=行頭の下）で作る。
        /// 縦書きは文字が下へ進むので、右上 → 右下 → 左下 → 左上 の順になる。
        /// </summary>
        private static OcrQuad MakeQuad(float x0, float y0, float x1, float y1, bool vertical)
        {
            return vertical
                ? new OcrQuad(x1, y0, x1, y1, x0, y1, x0, y0)
                : new OcrQuad(x0, y0, x1, y0, x1, y1, x0, y1);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(OcrEngine));
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _engine?.Dispose();
                _engine = null;
            }
        }
    }
}
