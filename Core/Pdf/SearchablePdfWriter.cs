using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Linq;
using OcrApp.Layout;
using OcrApp.Ocr;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace OcrApp.Pdf
{
    /// <summary>1ページ分の、PDFへ書き込むOCR結果。</summary>
    public sealed class PageOcrLayer
    {
        public PageOcrLayer(
            int pageNumber,
            int imageWidth,
            int imageHeight,
            IReadOnlyList<OrderedLine> lines,
            double expectedDisplayWidthPt = 0,
            double expectedDisplayHeightPt = 0)
        {
            PageNumber = pageNumber;
            ImageWidth = imageWidth;
            ImageHeight = imageHeight;
            Lines = lines ?? Array.Empty<OrderedLine>();
            ExpectedDisplayWidthPt = expectedDisplayWidthPt;
            ExpectedDisplayHeightPt = expectedDisplayHeightPt;
        }

        /// <summary>画像化したときの表示上の幅（ポイント）。照合用。0 なら照合しない。</summary>
        public double ExpectedDisplayWidthPt { get; }

        /// <summary>画像化したときの表示上の高さ（ポイント）。照合用。</summary>
        public double ExpectedDisplayHeightPt { get; }

        /// <summary>1から始まるページ番号。</summary>
        public int PageNumber { get; }

        /// <summary>OCRした画像の幅（ピクセル）。表示向き。</summary>
        public int ImageWidth { get; }

        /// <summary>OCRした画像の高さ（ピクセル）。表示向き。</summary>
        public int ImageHeight { get; }

        /// <summary>読み順に並んだOCR行（ブロック番号付き）。</summary>
        public IReadOnlyList<OrderedLine> Lines { get; }

        /// <summary>OCRで見つかった文字・数字の数（既存の文字との比較用）。</summary>
        public int RecognizedCharacterCount =>
            Lines.Sum(l => (l.Line.Text ?? string.Empty).Count(char.IsLetterOrDigit));
    }

    /// <summary>書き込みの設定。</summary>
    public sealed class SearchablePdfWriterOptions
    {
        /// <summary>文書タイトル。</summary>
        public string Title { get; set; }

        /// <summary>既に文字があるページにも、OCR文字を追加するか（初期値：追加しない）。</summary>
        public bool ForceOcrOnPagesWithText { get; set; }

        /// <summary>読み上げ用のタグ（Document / P）を付けるか（初期値：付ける）。</summary>
        public bool CreateTags { get; set; } = true;
    }

    /// <summary>書き込み結果（診断用）。</summary>
    public sealed class SearchablePdfReport
    {
        public int PageCount { get; internal set; }
        public int WrittenLineCount { get; internal set; }

        /// <summary>ページ寸法が画像化時と一致しなかったページ数。0 であるべき。</summary>
        public int GeometryMismatchCount { get; internal set; }

        /// <summary>既に文字があったため、OCR文字を追加しなかったページ。</summary>
        public List<int> SkippedPagesWithText { get; } = new List<int>();

        /// <summary>以前のOCR（不可視文字）が入っていたページ。</summary>
        public List<int> PagesWithPreviousOcr { get; } = new List<int>();

        /// <summary>OCR文字を追加するページが1つもなく、ファイルを保存しなかったか。</summary>
        public bool NothingToWrite { get; internal set; }

        /// <summary>読み上げ用のタグを付けたか。</summary>
        public bool Tagged { get; internal set; }

        /// <summary>タグを付けなかった場合の理由。</summary>
        public string TagSkippedReason { get; internal set; }
        public List<string> PageNotes { get; } = new List<string>();
    }

    /// <summary>
    /// 元PDFの各ページに、OCR文字を不可視文字として重ねたPDFを作る。
    /// 元ページの描画内容には手を加えず、末尾に文字の層を追加するだけ。
    /// 使用ライブラリ：PDFsharp 6.2.4（MITライセンス。6.5以降はライセンスが異なるので更新しないこと）
    /// </summary>
    public static class SearchablePdfWriter
    {
        private const string FontResourceBaseName = "/OcrText";
        private const string DocumentLanguage = "ja-JP";
        private const int ErrorDiskFullHResult = unchecked((int)0x80070070);
        private const int ErrorHandleDiskFullHResult = unchecked((int)0x80070027);
        private const int ErrorSharingViolationHResult = unchecked((int)0x80070020);

        /// <summary>
        /// sourcePdf に OCR 文字を重ね、outputPath へ新規ファイルとして保存する。
        /// outputPath に同名ファイルがある場合は上書きせずエラーになる。
        /// </summary>
        public static SearchablePdfReport Write(
            byte[] sourcePdf,
            IReadOnlyList<PageOcrLayer> layers,
            string outputPath,
            SearchablePdfWriterOptions options)
        {
            options = options ?? new SearchablePdfWriterOptions();
            if (sourcePdf == null) throw new ArgumentNullException(nameof(sourcePdf));
            if (layers == null) throw new ArgumentNullException(nameof(layers));
            if (string.IsNullOrEmpty(outputPath)) throw new ArgumentNullException(nameof(outputPath));

            var report = new SearchablePdfReport();

            using (var input = new MemoryStream(sourcePdf, false))
            {
                PdfDocument document;
                try
                {
                    document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
                }
                catch (Exception ex)
                {
                    throw new PdfProcessingException(
                        PdfErrorKind.StructureReadFailed,
                        "PDFの内部構造を読み込めなかったため、文字を書き込めませんでした。"
                        + "暗号化や印刷制限がかかったPDF、または特殊な形式のPDFの可能性があります。",
                        ex);
                }

                using (document)
                {
                    report.PageCount = document.PageCount;
                    document.Options.CompressContentStreams = true;

                    // ---- 1回目：各ページを調べ、OCR文字を追加するか決める ----
                    var plans = new List<PagePlan>();
                    foreach (PageOcrLayer layer in layers)
                    {
                        if (layer.PageNumber < 1 || layer.PageNumber > document.PageCount)
                        {
                            report.PageNotes.Add($"{layer.PageNumber}ページ目がPDF内に見つからないため、文字を書き込みませんでした。");
                            continue;
                        }

                        PdfPage page = document.Pages[layer.PageNumber - 1];
                        ExistingTextInfo existing = ExistingTextAnalyzer.Analyze(page);
                        bool hasText = HasExistingText(existing, layer.RecognizedCharacterCount);

                        if (existing.Error != null)
                        {
                            report.PageNotes.Add($"{layer.PageNumber}ページ：既存の文字を調べられませんでした（{existing.Error}）。文字なしとして扱います。");
                        }

                        if (existing.InvisibleGlyphs > 0 && hasText)
                        {
                            report.PagesWithPreviousOcr.Add(layer.PageNumber);
                        }

                        if (hasText)
                        {
                            report.PageNotes.Add(
                                $"{layer.PageNumber}ページ：既に文字があります（見える文字 約{existing.VisibleGlyphs}、不可視の文字 約{existing.InvisibleGlyphs}、OCR {layer.RecognizedCharacterCount}）");
                        }

                        if (hasText && !options.ForceOcrOnPagesWithText)
                        {
                            report.SkippedPagesWithText.Add(layer.PageNumber);
                            continue;
                        }

                        plans.Add(new PagePlan(layer, page));
                    }

                    // 追加する文字が1ページもなければ、出力しない
                    if (plans.Count == 0)
                    {
                        report.NothingToWrite = true;
                        return report;
                    }

                    // ---- タグを付けるか決める ----
                    PdfDictionary catalog = document.Internals.Catalog;
                    bool tagged = options.CreateTags;
                    if (tagged && catalog.Elements.ContainsKey("/StructTreeRoot"))
                    {
                        tagged = false;
                        report.TagSkippedReason = "元のPDFに既にタグが付いているため、タグは追加しませんでした。";
                    }
                    else if (tagged && report.SkippedPagesWithText.Count > 0)
                    {
                        // 既存の文字はタグに含められないため、タグを付けると読み上げで飛ばされてしまう
                        tagged = false;
                        report.TagSkippedReason = "既に文字があるページを含むため、タグは追加しませんでした（元の文字が読み上げで飛ばされないようにするため）。";
                    }
                    else if (tagged && layers.Count < document.PageCount)
                    {
                        tagged = false;
                        report.TagSkippedReason = "処理できなかったページがあるため、タグは追加しませんでした。";
                    }

                    // ---- 2回目：OCR文字を書き込む ----
                    PdfDictionary font = CreateGlyphlessFont(document);
                    var taggedPages = new List<TaggedPage>();

                    foreach (PagePlan plan in plans)
                    {
                        PageOcrLayer layer = plan.Layer;
                        PdfPage page = plan.Page;
                        PageGeometry geometry = ReadGeometry(page);
                        string fontName = AddFontResource(document, page, font);

                        string content = OcrTextLayer.Build(
                            layer.Lines, layer.ImageWidth, layer.ImageHeight, geometry, fontName, tagged,
                            out int written, out int markedCount);

                        report.PageNotes.Add($"{layer.PageNumber}ページ：{geometry}　書き込んだ行 {written}　段落 {markedCount}");

                        // 画像化に使った寸法（Windows.Data.Pdf）と食い違っていれば、文字位置がずれるので警告する
                        if (layer.ExpectedDisplayWidthPt > 0
                            && (Math.Abs(geometry.DisplayWidth - layer.ExpectedDisplayWidthPt) > 2
                                || Math.Abs(geometry.DisplayHeight - layer.ExpectedDisplayHeightPt) > 2))
                        {
                            report.PageNotes.Add(
                                $"警告：{layer.PageNumber}ページの寸法が画像化時（{layer.ExpectedDisplayWidthPt:0.#} × {layer.ExpectedDisplayHeightPt:0.#} pt）と一致しません。文字の位置がずれている可能性があります。");
                            report.GeometryMismatchCount++;
                        }

                        // タグ付きの場合は、文字のないページも元の描画を「装飾（Artifact）」として囲む
                        AppendTextLayer(page, content, tagged);
                        report.WrittenLineCount += written;

                        if (tagged)
                        {
                            taggedPages.Add(new TaggedPage(page, markedCount));
                        }
                    }

                    if (tagged)
                    {
                        StructureTreeBuilder.Build(document, catalog, taggedPages);
                        report.Tagged = true;
                    }

                    string title = options.Title;
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        document.Info.Title = title;

                        // ビューアーのタイトルバーに、ファイル名ではなく文書タイトルを表示させる
                        // （PDFsharp の ViewerPreferences プロパティは既存PDFで例外になるため、辞書を直接操作する）
                        SetDisplayDocTitle(document);
                    }

                    // 文書の言語（スクリーンリーダーが読み上げに使う言語）
                    document.Language = DocumentLanguage;

                    SaveAsNewFile(document, outputPath);
                }
            }

            return report;
        }

        // ------------------------------------------------------------
        // フォント
        // ------------------------------------------------------------

        private static PdfDictionary CreateGlyphlessFont(PdfDocument document)
        {
            byte[] trueType = GlyphlessFont.CreateTrueType();

            var fontFile = new PdfDictionary(document);
            fontFile.CreateStream(trueType);
            fontFile.Elements.SetInteger("/Length1", trueType.Length);
            document.Internals.AddObject(fontFile);

            var descriptor = new PdfDictionary(document);
            descriptor.Elements.SetName("/Type", "/FontDescriptor");
            descriptor.Elements.SetName("/FontName", GlyphlessFont.BaseFontName);
            descriptor.Elements.SetInteger("/Flags", 4);
            descriptor.Elements["/FontBBox"] = new PdfArray(
                document,
                new PdfInteger(0),
                new PdfInteger(0),
                new PdfInteger(GlyphlessFont.UnitsPerEm),
                new PdfInteger(GlyphlessFont.UnitsPerEm));
            descriptor.Elements.SetInteger("/ItalicAngle", 0);
            descriptor.Elements.SetInteger("/Ascent", GlyphlessFont.UnitsPerEm);
            descriptor.Elements.SetInteger("/Descent", 0);
            descriptor.Elements.SetInteger("/CapHeight", GlyphlessFont.UnitsPerEm);
            descriptor.Elements.SetInteger("/StemV", 80);
            descriptor.Elements.SetReference("/FontFile2", fontFile);
            document.Internals.AddObject(descriptor);

            var cidToGidMap = new PdfDictionary(document);
            cidToGidMap.CreateStream(ZlibCompress(GlyphlessFont.CreateCidToGidMap()));
            cidToGidMap.Elements.SetName("/Filter", "/FlateDecode");
            document.Internals.AddObject(cidToGidMap);

            var toUnicode = new PdfDictionary(document);
            toUnicode.CreateStream(GlyphlessFont.CreateToUnicodeCMap());
            document.Internals.AddObject(toUnicode);

            var systemInfo = new PdfDictionary(document);
            systemInfo.Elements.SetString("/Registry", "Adobe");
            systemInfo.Elements.SetString("/Ordering", "Identity");
            systemInfo.Elements.SetInteger("/Supplement", 0);

            var cidFont = new PdfDictionary(document);
            cidFont.Elements.SetName("/Type", "/Font");
            cidFont.Elements.SetName("/Subtype", "/CIDFontType2");
            cidFont.Elements.SetName("/BaseFont", GlyphlessFont.BaseFontName);
            cidFont.Elements["/CIDSystemInfo"] = systemInfo;
            cidFont.Elements.SetReference("/FontDescriptor", descriptor);
            cidFont.Elements.SetInteger("/DW", GlyphlessFont.UnitsPerEm);
            cidFont.Elements.SetReference("/CIDToGIDMap", cidToGidMap);
            document.Internals.AddObject(cidFont);

            var descendants = new PdfArray(document);
            descendants.Elements.Add(cidFont.Reference);

            var type0 = new PdfDictionary(document);
            type0.Elements.SetName("/Type", "/Font");
            type0.Elements.SetName("/Subtype", "/Type0");
            type0.Elements.SetName("/BaseFont", GlyphlessFont.BaseFontName);
            type0.Elements.SetName("/Encoding", "/Identity-H");
            type0.Elements["/DescendantFonts"] = descendants;
            type0.Elements.SetReference("/ToUnicode", toUnicode);
            document.Internals.AddObject(type0);

            return type0;
        }

        /// <summary>ページのリソースにフォントを登録し、使う名前（先頭の / なし）を返す。</summary>
        private static string AddFontResource(PdfDocument document, PdfPage page, PdfDictionary font)
        {
            PdfResources resources = page.Resources;
            PdfDictionary fonts = Resolve(resources.Elements["/Font"]);
            if (fonts == null)
            {
                fonts = new PdfDictionary(document);
                resources.Elements["/Font"] = fonts;
            }

            string name = FontResourceBaseName;
            for (int i = 1; ; i++)
            {
                PdfItem existing = fonts.Elements[name];
                if (existing == null)
                {
                    fonts.Elements.SetReference(name, font);
                    break;
                }

                // 複数ページで共有されたリソースに、既に登録済みの場合はそのまま使う
                if (ReferenceEquals(Resolve(existing), font))
                {
                    break;
                }

                name = FontResourceBaseName + i;
            }

            return name.Substring(1);
        }

        /// <summary>文書カタログの /ViewerPreferences に /DisplayDocTitle true を設定する。</summary>
        private static void SetDisplayDocTitle(PdfDocument document)
        {
            PdfDictionary catalog = document.Internals.Catalog;

            PdfDictionary preferences = Resolve(catalog.Elements["/ViewerPreferences"]);
            if (preferences == null)
            {
                preferences = new PdfDictionary(document);
                catalog.Elements["/ViewerPreferences"] = preferences;
            }

            preferences.Elements.SetBoolean("/DisplayDocTitle", true);
        }

        // ------------------------------------------------------------
        // ページ
        // ------------------------------------------------------------

        private static PageGeometry ReadGeometry(PdfPage page)
        {
            double[] media = ReadBox(page, "/MediaBox") ?? new double[] { 0, 0, 595.28, 841.89 };
            double[] crop = ReadBox(page, "/CropBox") ?? media;

            // CropBox は MediaBox の範囲に切り詰める
            double left = Math.Max(crop[0], media[0]);
            double bottom = Math.Max(crop[1], media[1]);
            double right = Math.Min(crop[2], media[2]);
            double top = Math.Min(crop[3], media[3]);
            if (right - left < 1 || top - bottom < 1)
            {
                left = media[0];
                bottom = media[1];
                right = media[2];
                top = media[3];
            }

            int rotation = page.Elements.GetInteger("/Rotate");
            return new PageGeometry(left, bottom, right, top, rotation);
        }

        /// <summary>[左, 下, 右, 上] を返す。存在しなければ null。</summary>
        private static double[] ReadBox(PdfPage page, string key)
        {
            PdfItem boxItem = page.Elements[key];
            if (boxItem is PdfReference boxReference)
            {
                boxItem = boxReference.Value;
            }

            // PDFsharp は MediaBox などを読み込み時に PdfRectangle 型へ変換していることがある
            if (boxItem is PdfRectangle rectangle)
            {
                return new[]
                {
                    Math.Min(rectangle.X1, rectangle.X2),
                    Math.Min(rectangle.Y1, rectangle.Y2),
                    Math.Max(rectangle.X1, rectangle.X2),
                    Math.Max(rectangle.Y1, rectangle.Y2),
                };
            }

            PdfArray array = ResolveArray(boxItem);
            if (array == null || array.Elements.Count != 4)
            {
                return null;
            }

            var values = new double[4];
            for (int i = 0; i < 4; i++)
            {
                PdfItem item = array.Elements[i];
                if (item is PdfReference reference)
                {
                    item = reference.Value;
                }

                switch (item)
                {
                    case PdfInteger integer:
                        values[i] = integer.Value;
                        break;
                    case PdfReal real:
                        values[i] = real.Value;
                        break;
                    default:
                        return null;
                }
            }

            return new[]
            {
                Math.Min(values[0], values[2]),
                Math.Min(values[1], values[3]),
                Math.Max(values[0], values[2]),
                Math.Max(values[1], values[3]),
            };
        }

        /// <summary>
        /// 元の描画内容を q … Q で囲み、その後ろに不可視文字の層を追加する。
        /// （元の内容が座標変換などを元に戻さずに終わっていても、文字の位置がずれないようにする）
        /// </summary>
        private static void AppendTextLayer(PdfPage page, string content, bool markOriginalAsArtifact)
        {
            // タグ付きの場合、元の描画（スキャン画像）は読み上げ対象外の「装飾」として囲む
            PdfContent before = page.Contents.PrependContent();
            SetStream(before, Encoding.ASCII.GetBytes(markOriginalAsArtifact ? "/Artifact BMC\nq\n" : "q\n"));

            PdfContent after = page.Contents.AppendContent();
            SetStream(after, Encoding.ASCII.GetBytes((markOriginalAsArtifact ? "Q\nEMC\n" : "Q\n") + content));
        }

        /// <summary>
        /// 既に文字があるか：元の文字数が、OCRで見つかった文字数の30%以上（最低5文字）なら「あり」。
        /// ページ番号やハンコの日付程度の少ない文字は「なし」とみなし、OCR文字を追加する。
        /// </summary>
        private static bool HasExistingText(ExistingTextInfo existing, int recognizedCharacters)
        {
            const int MinimumGlyphs = 5;
            const double Ratio = 0.3;
            return existing.TotalGlyphs >= Math.Max(MinimumGlyphs, recognizedCharacters * Ratio);
        }

        private sealed class PagePlan
        {
            public PagePlan(PageOcrLayer layer, PdfPage page)
            {
                Layer = layer;
                Page = page;
            }

            public PageOcrLayer Layer { get; }
            public PdfPage Page { get; }
        }

        private static void SetStream(PdfDictionary dictionary, byte[] data)
        {
            if (dictionary.Stream == null)
            {
                dictionary.CreateStream(data);
            }
            else
            {
                dictionary.Stream.Value = data;
            }
        }

        // ------------------------------------------------------------
        // 保存
        // ------------------------------------------------------------

        private static void SaveAsNewFile(PdfDocument document, string outputPath)
        {
            try
            {
                // CreateNew：同名ファイルがあれば例外になり、上書きしない
                using (var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    document.Save(output);
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new PdfProcessingException(PdfErrorKind.OutputAccessDenied, "出力先のフォルダーに書き込む権限がありません。", ex);
            }
            catch (IOException ex) when (ex.HResult == ErrorDiskFullHResult || ex.HResult == ErrorHandleDiskFullHResult)
            {
                throw new PdfProcessingException(PdfErrorKind.DiskFull, "ディスクの空き容量が不足しているため、PDFを保存できませんでした。", ex);
            }
            catch (IOException ex) when (ex.HResult == ErrorSharingViolationHResult)
            {
                throw new PdfProcessingException(PdfErrorKind.OutputLocked, "出力先のファイルが別のアプリで開かれているため、保存できませんでした。", ex);
            }
            catch (IOException ex)
            {
                throw new PdfProcessingException(PdfErrorKind.WriteFailed, "PDFを保存できませんでした：" + ex.Message, ex);
            }
        }

        // ------------------------------------------------------------
        // 補助
        // ------------------------------------------------------------

        private static PdfDictionary Resolve(PdfItem item)
        {
            if (item is PdfReference reference)
            {
                return reference.Value as PdfDictionary;
            }

            return item as PdfDictionary;
        }

        private static PdfArray ResolveArray(PdfItem item)
        {
            if (item is PdfReference reference)
            {
                return reference.Value as PdfArray;
            }

            return item as PdfArray;
        }

        /// <summary>zlib 形式（PDF の FlateDecode）で圧縮する。</summary>
        private static byte[] ZlibCompress(byte[] data)
        {
            using (var output = new MemoryStream())
            {
                output.WriteByte(0x78);
                output.WriteByte(0x9C);
                using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, true))
                {
                    deflate.Write(data, 0, data.Length);
                }

                uint a = 1, b = 0;
                foreach (byte d in data)
                {
                    a = (a + d) % 65521;
                    b = (b + a) % 65521;
                }

                uint adler = (b << 16) | a;
                output.WriteByte((byte)(adler >> 24));
                output.WriteByte((byte)(adler >> 16));
                output.WriteByte((byte)(adler >> 8));
                output.WriteByte((byte)adler);
                return output.ToArray();
            }
        }
    }
}
