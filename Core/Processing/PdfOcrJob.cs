using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OcrApp.Common;
using OcrApp.Diagnostics;
using OcrApp.Layout;
using OcrApp.Ocr;
using OcrApp.Output;
using OcrApp.Pdf;

namespace OcrApp.Processing
{
    /// <summary>PDF処理の設定。</summary>
    public sealed class PdfOcrOptions
    {
        /// <summary>画像化の解像度。初期値は NDLOCR-Lite と同じ 150 dpi（高精度なら 300 dpi）。</summary>
        public int Dpi { get; set; } = 150;

        /// <summary>互換のために残している設定。読み順は常に NDLOCR-Lite の方法で決める。</summary>
        public bool AnalyzeLayout { get; set; } = true;

        /// <summary>本文テキスト（～_OCR.txt）も保存するか。</summary>
        public bool SaveText { get; set; } = true;

        /// <summary>1ページ目の読み順確認画像（～_p1_order.png）を保存するか。開発・確認用。</summary>
        public bool SaveReadingOrderImage { get; set; }

        /// <summary>既に文字があるページにも OCR 文字を追加するか（初期値：追加しない）。</summary>
        public bool ForceOcrOnPagesWithText { get; set; }

        /// <summary>読み上げ用のタグを付けるか（初期値：付ける）。</summary>
        public bool CreateTags { get; set; } = true;

        /// <summary>本文を DAISY（テキストのみの DAISY 2.02）でも保存するか（初期値：保存しない）。</summary>
        public bool SaveDaisy { get; set; }

        /// <summary>文字の確信度が低いページを回して読み直し、向きを直すか（初期値：直す）。</summary>
        public bool AutoRotate { get; set; } = true;
    }

    /// <summary>進捗の通知内容。</summary>
    public sealed class PdfOcrProgress
    {
        public PdfOcrProgress(int pageNumber, int pageCount, string message)
        {
            PageNumber = pageNumber;
            PageCount = pageCount;
            Message = message;
        }

        /// <summary>処理中のページ番号（1から）。準備中や保存中は 0。</summary>
        public int PageNumber { get; }
        public int PageCount { get; }
        public string Message { get; }
    }

    /// <summary>処理結果。</summary>
    public sealed class PdfOcrResult
    {
        public string OutputPdfPath { get; internal set; }
        public string OutputTextPath { get; internal set; }

        /// <summary>DAISY のフォルダー（保存しなかったときは null）。</summary>
        public string OutputDaisyPath { get; internal set; }
        public string ReadingOrderImagePath { get; internal set; }
        public int PageCount { get; internal set; }
        public IReadOnlyList<int> FailedPages { get; internal set; } = Array.Empty<int>();
        public IReadOnlyList<int> SkippedPagesWithText { get; internal set; } = Array.Empty<int>();
        public bool Tagged { get; internal set; }

        /// <summary>確信度が低く、確認したほうがよい文字を含む行の数。</summary>
        public int ReviewLineCount { get; internal set; }

        /// <summary>すべてのページに既に文字があり、PDFを作らなかった場合 true。</summary>
        public bool AllPagesHaveText { get; internal set; }

        /// <summary>タグを付けなかった理由（付けた場合は null）。</summary>
        public string TagSkippedReason { get; internal set; }
        public TimeSpan Elapsed { get; internal set; }
    }

    /// <summary>
    /// 1つのPDFを「画像化 → OCR → 読み順の決定 → 検索可能PDFの保存」まで処理する。
    /// 画面（コンソール / Windows Forms）から独立させ、どちらからも使えるようにしている。
    ///
    /// ・元PDFは読み取るだけで変更しない。
    /// ・出力は「名前_OCR.pdf」。同名があれば「_OCR_2」…とし、上書きしない。
    /// ・保存中は「名前_OCR.processing.pdf」に書き、完成後に名前を変える。
    ///   失敗時は、この作業用ファイル（自分で作ったもの）だけを削除する。
    /// ・一時ファイルは作らない（ページ画像はメモリ上で処理する）。
    /// ・診断ログ（log コールバック）には文書の本文を含めない。
    /// </summary>
    public sealed class PdfOcrJob
    {
        private readonly OcrEngine _engine;
        private readonly Action<string> _log;

        public PdfOcrJob(OcrEngine engine, Action<string> log)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _log = log ?? (_ => { });
        }

        public async Task<PdfOcrResult> RunAsync(
            string pdfPath,
            PdfOcrOptions options,
            IProgress<PdfOcrProgress> progress,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(pdfPath)) throw new ArgumentException("PDFが指定されていません。", nameof(pdfPath));
            options = options ?? new PdfOcrOptions();

            Stopwatch total = Stopwatch.StartNew();
            var result = new PdfOcrResult();
            string fullPath = Path.GetFullPath(pdfPath);
            string directory = Path.GetDirectoryName(fullPath);
            string baseName = Path.GetFileNameWithoutExtension(fullPath);

            Report(progress, 0, 0, "PDFを読み込んでいます");
            byte[] sourceBytes = PdfSourceFile.Read(fullPath);

            var layers = new List<PageOcrLayer>();
            var text = new StringBuilder();
            var daisyPages = new List<DaisyPage>();
            var failedPages = new List<int>();

            PdfPageRenderer renderer = await PdfPageRenderer.OpenAsync(sourceBytes);
            using (renderer)
            {
                int pageCount = renderer.PageCount;
                result.PageCount = pageCount;
                _log($"ページ数：{pageCount}　解像度：{options.Dpi} dpi");

                for (int pageNumber = 1; pageNumber <= pageCount; pageNumber++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Report(progress, pageNumber, pageCount, $"{pageNumber} / {pageCount} ページを処理しています");

                    try
                    {
                        RenderedPdfPage page = await renderer.RenderPageAsync(pageNumber, options.Dpi, cancellationToken);
                        OcrImageResult upright = _engine.Recognize(page.Image, new RecognizeOptions { AutoRotate = options.AutoRotate });
                        if (upright.OrientationNote.Length > 0)
                        {
                            _log($"{pageNumber}ページ：向きを確認　{upright.OrientationNote}　→ {(upright.Rotation == 0 ? "そのまま" : upright.Rotation + "度回して読みました")}");
                        }

                        // 文字の層は元のページに重ねるので、座標を回す前の向きに戻す
                        OcrImageResult ocr = upright.ToOriginalOrientation();

                        IReadOnlyList<OrderedLine> ordered = ReadingOrder.FromEngine(ocr.Lines);
                        int reviewLines = ocr.Lines.Count(l => l.NeedsReview(ConfidencePolicy.Threshold));
                        result.ReviewLineCount += reviewLines;

                        layers.Add(new PageOcrLayer(
                            pageNumber,
                            ocr.ImageWidth,
                            ocr.ImageHeight,
                            ordered,
                            page.Info.WidthPt,
                            page.Info.HeightPt));

                        AppendPageText(text, pageNumber, ordered);
                        daisyPages.Add(new DaisyPage(pageNumber, ToParagraphs(ordered)));

                        int blockCount = ordered.Count == 0 ? 0 : ordered.Max(o => o.BlockIndex) + 1;
                        _log(
                            $"{pageNumber}ページ：用紙 {page.Info.WidthPt:0.#} × {page.Info.HeightPt:0.#} pt　回転 {page.Info.RotationDegrees}°"
                            + $"　画像 {page.Image.Width} × {page.Image.Height}（{page.EffectiveDpi:0} dpi）"
                            + $"　画像化 {page.Elapsed.TotalMilliseconds:0} ms　OCR {ocr.Elapsed.TotalMilliseconds:0} ms"
                            + $"　{ocr.Lines.Count} 行 / {blockCount} ブロック　要確認 {reviewLines} 行　メモリ {MemoryText()}");

                        if (pageNumber == 1 && options.SaveReadingOrderImage)
                        {
                            result.ReadingOrderImagePath = SaveReadingOrderImage(directory, baseName, page, ordered);
                        }
                    }
                    catch (PdfProcessingException ex)
                    {
                        failedPages.Add(pageNumber);
                        _log($"{pageNumber}ページ：画像化に失敗　{ex.Message}　{Detail(ex)}");
                        text.AppendLine($"===== {pageNumber} ページ（画像化に失敗）=====").AppendLine();
                        daisyPages.Add(new DaisyPage(pageNumber, null, "（このページは画像にできなかったため、読み取れませんでした）"));
                    }
                    catch (OcrEngineException ex) when (ex.Kind == OcrErrorKind.RecognitionFailed)
                    {
                        failedPages.Add(pageNumber);
                        _log($"{pageNumber}ページ：文字認識に失敗　{ex.Message}");
                        text.AppendLine($"===== {pageNumber} ページ（文字認識に失敗）=====").AppendLine();
                        daisyPages.Add(new DaisyPage(pageNumber, null, "（このページは文字を読み取れませんでした）"));
                    }

                    // ページ画像は数十～百MB以上になるため、次のページの前に確実に解放する
                    GC.Collect();
                }
            }

            result.FailedPages = failedPages;
            if (layers.Count == 0)
            {
                throw new PdfProcessingException(
                    PdfErrorKind.PageRenderFailed,
                    "すべてのページで処理に失敗したため、PDFを作成できませんでした。");
            }

            cancellationToken.ThrowIfCancellationRequested();

            // ---- 検索可能PDFの保存 ----
            Report(progress, 0, result.PageCount, "PDFを保存しています");
            string finalPath = OutputPaths.GetUniquePath(directory, baseName + "_OCR", ".pdf");
            string processingPath = OutputPaths.GetUniquePath(
                directory, Path.GetFileNameWithoutExtension(finalPath) + ".processing", ".pdf");

            Stopwatch writeTime = Stopwatch.StartNew();
            try
            {
                var writerOptions = new SearchablePdfWriterOptions
                {
                    Title = baseName,
                    ForceOcrOnPagesWithText = options.ForceOcrOnPagesWithText,
                    CreateTags = options.CreateTags,
                };

                SearchablePdfReport report = SearchablePdfWriter.Write(sourceBytes, layers, processingPath, writerOptions);
                if (report.NothingToWrite)
                {
                    // ファイルは作られていない
                    _log("すべてのページに既に文字があるため、新しいPDFは作りませんでした。");
                    result.SkippedPagesWithText = report.SkippedPagesWithText;
                    result.AllPagesHaveText = true;
                    total.Stop();
                    result.Elapsed = total.Elapsed;
                    Report(progress, 0, result.PageCount, "完了しました");
                    return result;
                }

                File.Move(processingPath, finalPath);

                foreach (string note in report.PageNotes.Where(n => n.StartsWith("警告", StringComparison.Ordinal) || n.Contains("既")))
                {
                    _log(note);
                }

                if (report.SkippedPagesWithText.Count > 0)
                {
                    _log($"既に文字があるため、OCR文字を追加しなかったページ：{string.Join(", ", report.SkippedPagesWithText)}");
                }

                if (report.PagesWithPreviousOcr.Count > 0)
                {
                    _log($"以前のOCR（不可視文字）が入っていたページ：{string.Join(", ", report.PagesWithPreviousOcr)}");
                }

                _log(report.Tagged ? "読み上げ用のタグ：付けました（Document / P）" : "読み上げ用のタグ：付けていません　" + (report.TagSkippedReason ?? "（設定で無効）"));
                result.SkippedPagesWithText = report.SkippedPagesWithText;
                result.Tagged = report.Tagged;
                result.TagSkippedReason = report.TagSkippedReason;

                _log($"PDFの保存：成功（{writeTime.ElapsedMilliseconds} ms、{report.WrittenLineCount} 行）"
                    + (report.GeometryMismatchCount > 0 ? $"　※寸法の不一致 {report.GeometryMismatchCount} ページ" : string.Empty));
                result.OutputPdfPath = finalPath;
            }
            catch (Exception ex)
            {
                DeleteOwnProcessingFile(processingPath);
                if (ex is PdfProcessingException)
                {
                    throw;
                }

                throw new PdfProcessingException(PdfErrorKind.WriteFailed, "PDFを保存できませんでした：" + ex.Message, ex);
            }

            // ---- 本文テキストの保存 ----
            if (options.SaveText)
            {
                try
                {
                    string textPath = OutputPaths.GetUniquePath(directory, Path.GetFileNameWithoutExtension(finalPath), ".txt");
                    OutputPaths.WriteNewTextFile(textPath, text.ToString());
                    result.OutputTextPath = textPath;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // PDFは保存できているので、テキストの失敗は警告にとどめる
                    _log("本文テキストを保存できませんでした：" + ex.Message);
                }
            }

            // ---- DAISY の保存 ----
            if (options.SaveDaisy)
            {
                try
                {
                    string title = Path.GetFileNameWithoutExtension(fullPath);
                    result.OutputDaisyPath = DaisyWriter.Write(directory, Path.GetFileNameWithoutExtension(finalPath) + "_DAISY", title, daisyPages);
                    _log("DAISY：" + result.OutputDaisyPath);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // PDFは保存できているので、DAISY の失敗は警告にとどめる
                    _log("DAISY を保存できませんでした：" + ex.Message);
                }
            }

            total.Stop();
            result.Elapsed = total.Elapsed;
            Report(progress, 0, result.PageCount, "完了しました");
            return result;
        }

        /// <summary>読み順に並んだ行を、文章のまとまり（ブロック）ごとの段落にする。まとまりのない行は1行で1段落。</summary>
        private static List<string> ToParagraphs(IReadOnlyList<OrderedLine> ordered)
        {
            var paragraphs = new List<string>();
            var current = new List<string>();
            int previous = int.MinValue;
            foreach (OrderedLine line in ordered)
            {
                if (current.Count > 0 && (line.BlockIndex < 0 || line.BlockIndex != previous))
                {
                    paragraphs.Add(DaisyWriter.JoinLines(current));
                    current.Clear();
                }
                current.Add(line.Line.Text);
                previous = line.BlockIndex;
            }
            if (current.Count > 0)
            {
                paragraphs.Add(DaisyWriter.JoinLines(current));
            }
            return paragraphs;
        }

        private static void AppendPageText(StringBuilder text, int pageNumber, IReadOnlyList<OrderedLine> ordered)
        {
            text.AppendLine($"===== {pageNumber} ページ =====");
            int previousBlock = -1;
            foreach (OrderedLine line in ordered)
            {
                // 文章のまとまりの区切りに空行を入れる
                if (previousBlock >= 0 && line.BlockIndex != previousBlock)
                {
                    text.AppendLine();
                }

                text.AppendLine(line.Line.Text);
                previousBlock = line.BlockIndex;
            }

            text.AppendLine();
        }

        private string SaveReadingOrderImage(string directory, string baseName, RenderedPdfPage page, IReadOnlyList<OrderedLine> ordered)
        {
            try
            {
                string path = OutputPaths.GetUniquePath(directory, baseName + "_p1_order", ".png");
                ReadingOrderOverlay.DrawAndSave(page.Image, ordered, path);
                _log("読み順の確認画像：" + path);
                return path;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Runtime.InteropServices.ExternalException || ex is ArgumentException)
            {
                _log("読み順の確認画像を保存できませんでした：" + ex.Message);
                return null;
            }
        }

        /// <summary>自分が作った作業用ファイル（～.processing.pdf）だけを削除する。</summary>
        private void DeleteOwnProcessingFile(string processingPath)
        {
            try
            {
                if (processingPath.EndsWith(".processing.pdf", StringComparison.OrdinalIgnoreCase) && File.Exists(processingPath))
                {
                    File.Delete(processingPath);
                    _log("作業用のファイルを削除しました：" + Path.GetFileName(processingPath));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _log("作業用のファイルを削除できませんでした：" + processingPath);
            }
        }

        private static void Report(IProgress<PdfOcrProgress> progress, int page, int count, string message)
        {
            progress?.Report(new PdfOcrProgress(page, count, message));
        }

        private static string Detail(Exception ex)
        {
            return ex.InnerException == null
                ? string.Empty
                : $"（{ex.InnerException.GetType().Name} 0x{ex.InnerException.HResult:X8}：{ex.InnerException.Message}）";
        }

        private static string MemoryText()
        {
            using (Process process = Process.GetCurrentProcess())
            {
                long privateMb = process.PrivateMemorySize64 / (1024 * 1024);
                long managedMb = GC.GetTotalMemory(false) / (1024 * 1024);
                return $"{privateMb} MB（.NET {managedMb} MB）";
            }
        }
    }
}
