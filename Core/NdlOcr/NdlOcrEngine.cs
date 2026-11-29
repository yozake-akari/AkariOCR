// NDLOCR-Lite の OCR 処理（レイアウト認識 → 行の切り出し → 文字数別のモデルで認識）。
// NDLOCR-Lite の src/ocr.py（get_detector、get_recognizer、process_cascade）を C# に移植したもの。
// 元のプログラム：国立国会図書館 NDLOCR-Lite（CC BY 4.0）https://github.com/ndl-lab/ndlocr-lite
// 変更点：C# への書き換え。行の文字認識は、Python 版と同じく複数の行を同時に処理する。
// 追加の機能（公式にはない。NdlRecognizeOptions で指定したときだけ動く。指定しなければ公式と同じ）：
//   ・行のない図版の読み直し：図版・表と判断され、中に行が1つもない領域を切り出して、もう一度レイアウト認識にかける
//   ・ページの向きの補正：文字の確信度が低いとき、ページを回して読み直し、一番よく読めた向きを使う
//
// このクラスは手元のフォルダーにあるモデルを読むだけで、通信やファイルの書き込み・削除は行わない。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.ML.OnnxRuntime;
using OcrApp.NdlOcr.ReadingOrder;

namespace OcrApp.NdlOcr
{
    public sealed class NdlPageResult
    {
        public List<NdlDetection> Detections { get; } = new List<NdlDetection>();
        public List<NdlLineResult> Lines { get; } = new List<NdlLineResult>();

        /// <summary>読み順を付けたあとのページの構造（確認用）。</summary>
        public XElement PageXml { get; set; }

        public TimeSpan DetectTime { get; set; }
        public TimeSpan OrderTime { get; set; }
        public TimeSpan RecognizeTime { get; set; }

        /// <summary>読み取りに使った向き（元の画像を時計回りに何度回したか：0・90・180・270）。座標は回したあとの画像のもの。</summary>
        public int Rotation { get; set; }

        /// <summary>読み直した図版の領域（確認用）。</summary>
        public List<string> RescannedRegions { get; } = new List<string>();

        /// <summary>向きを試した記録（確認用）。例：「0度 0.42、180度 0.97」。</summary>
        public string OrientationNote { get; set; } = string.Empty;

        /// <summary>文字の確信度の平均（文字がなければ 0）。</summary>
        public double MeanConfidence
        {
            get
            {
                double sum = 0;
                int n = 0;
                foreach (NdlLineResult l in Lines)
                {
                    if (l.Recognition == null) continue;
                    foreach (RecognizedChar c in l.Recognition.Chars)
                    {
                        sum += c.Confidence;
                        n++;
                    }
                }
                return n == 0 ? 0 : sum / n;
            }
        }

        /// <summary>読み取った文字の数。</summary>
        public int CharCount => Lines.Sum(l => l.Recognition?.Chars.Count ?? 0);

        /// <summary>縦長の行にある文字の割合（0〜1）。</summary>
        public double VerticalRatio
        {
            get
            {
                int all = CharCount;
                if (all == 0) return 0;
                int v = Lines.Where(l => l.IsVertical).Sum(l => l.Recognition?.Chars.Count ?? 0);
                return (double)v / all;
            }
        }
    }

    /// <summary>公式にはない追加の処理の指定。既定ではどれも行わない（公式と同じ結果になる）。</summary>
    public sealed class NdlRecognizeOptions
    {
        /// <summary>図版・表と判断され、中に行が1つもない領域を切り出して読み直す（帳票の空欄の多い表のため）。</summary>
        public bool RescanEmptyFigures { get; set; }

        /// <summary>文字の確信度が低いとき、ページを回して読み直し、一番よく読めた向きを使う。</summary>
        public bool AutoRotate { get; set; }

        /// <summary>この向き（時計回りの度数）に回してから読む。0 以外なら AutoRotate は使わない。</summary>
        public int Rotation { get; set; }
    }

    public sealed class NdlOcrEngine : IDisposable
    {
        public const string DetectorPrefix = "deim-";
        public const string RecognizerPrefix = "parseq-";

        private readonly SessionOptions _detOptions;
        private readonly SessionOptions _recOptions;
        private DeimDetector _detector;
        private ParseqRecognizer _rec30;
        private ParseqRecognizer _rec50;
        private ParseqRecognizer _rec100;

        public string[] ClassNames { get; private set; }
        public List<string> CharList { get; private set; }
        public string DetectorPath { get; private set; }
        public string Recognizer30Path { get; private set; }
        public string Recognizer50Path { get; private set; }
        public string Recognizer100Path { get; private set; }

        public DeimDetector Detector => _detector;
        public ParseqRecognizer Recognizer30 => _rec30;
        public ParseqRecognizer Recognizer50 => _rec50;
        public ParseqRecognizer Recognizer100 => _rec100;

        private NdlOcrEngine()
        {
            // CPU で実行。設定は Python 版（deim.py・parseq.py）と同じ
            _detOptions = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
            _recOptions = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                IntraOpNumThreads = 1, // 1行は1スレッドで読み、複数の行を同時に読む
                InterOpNumThreads = 1,
            };
        }

        /// <summary>
        /// model フォルダーと config フォルダーからモデルと設定を読み込む。
        /// 足りないファイルがあれば、何が足りないかを書いた FileNotFoundException を投げる。
        /// </summary>
        public static NdlOcrEngine Load(string modelDir, string configDir)
        {
            var missing = new List<string>();
            string classPath = Path.Combine(configDir, "ndl.yaml");
            string charPath = Path.Combine(configDir, "NDLmoji.yaml");
            if (!File.Exists(classPath)) missing.Add(@"config\ndl.yaml");
            if (!File.Exists(charPath)) missing.Add(@"config\NDLmoji.yaml");

            string det = FindModel(modelDir, DetectorPrefix, null, missing, "レイアウト認識モデル（deim-…onnx）");
            string r30 = FindModel(modelDir, RecognizerPrefix, "-30-", missing, "30文字用の文字認識モデル（parseq-…-30-…onnx）");
            string r50 = FindModel(modelDir, RecognizerPrefix, "-50-", missing, "50文字用の文字認識モデル（parseq-…-50-…onnx）");
            string r100 = FindModel(modelDir, RecognizerPrefix, "-100-", missing, "100文字用の文字認識モデル（parseq-…-100-…onnx）");

            if (missing.Count > 0)
            {
                throw new FileNotFoundException(
                    "次のファイルが見つかりません。\r\n" + string.Join("\r\n", missing.Select(m => "・" + m)) +
                    $"\r\n\r\nモデルの場所：{modelDir}\r\n設定の場所：{configDir}");
            }

            var engine = new NdlOcrEngine();
            try
            {
                engine.ClassNames = NdlConfig.ReadClassNames(classPath);
                engine.CharList = NdlConfig.ReadCharList(charPath);
                engine.DetectorPath = det;
                engine.Recognizer30Path = r30;
                engine.Recognizer50Path = r50;
                engine.Recognizer100Path = r100;
                engine._detector = new DeimDetector(det, engine.ClassNames, engine._detOptions);
                engine._rec30 = new ParseqRecognizer(r30, engine.CharList, engine._recOptions);
                engine._rec50 = new ParseqRecognizer(r50, engine.CharList, engine._recOptions);
                engine._rec100 = new ParseqRecognizer(r100, engine.CharList, engine._recOptions);
                return engine;
            }
            catch
            {
                engine.Dispose();
                throw;
            }
        }

        private static string FindModel(string dir, string prefix, string marker, List<string> missing, string description)
        {
            if (!Directory.Exists(dir))
            {
                missing.Add(description);
                return null;
            }
            var candidates = Directory.GetFiles(dir, "*.onnx", SearchOption.TopDirectoryOnly)
                .Where(p =>
                {
                    string name = Path.GetFileName(p);
                    return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                           (marker == null || name.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0);
                })
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (candidates.Count == 0)
            {
                missing.Add(description);
                return null;
            }
            if (candidates.Count > 1)
            {
                throw new InvalidOperationException(
                    $"{description} が複数あります。1つだけ残してください。\r\n" +
                    string.Join("\r\n", candidates.Select(c => "・" + Path.GetFileName(c))));
            }
            return candidates[0];
        }

        /// <summary>向きを試すきっかけにする、文字の確信度の平均。</summary>
        private const double OrientationCheckBelow = 0.75;

        /// <summary>向きを変えるのは、確信度の平均がこれ以上よくなったときだけ。</summary>
        private const double OrientationMargin = 0.10;

        /// <summary>1ページ分の画像を読む。行は読む順番に並ぶ（公式と同じ処理）。</summary>
        public NdlPageResult Recognize(RgbImage image) => Recognize(image, null);

        /// <summary>1ページ分の画像を読む。options で、公式にはない追加の処理を指定できる。</summary>
        public NdlPageResult Recognize(RgbImage image, NdlRecognizeOptions options)
        {
            bool rescan = options?.RescanEmptyFigures == true;
            int fixedRotation = ((options?.Rotation ?? 0) % 360 + 360) % 360;
            if (fixedRotation != 0)
            {
                NdlPageResult r = RecognizeCore(image.RotateBy(fixedRotation), rescan);
                r.Rotation = fixedRotation;
                return r;
            }

            NdlPageResult first = RecognizeCore(image, rescan);
            if (options?.AutoRotate != true)
            {
                return first;
            }

            double score0 = first.MeanConfidence;
            if (first.CharCount < 8 || score0 >= OrientationCheckBelow)
            {
                return first;
            }

            // 縦長の行が多いときは横に倒れている可能性が高いので 90・270 度から、そうでなければ逆さまの 180 度から試す
            int[] order = first.VerticalRatio > 0.5 ? new[] { 90, 270, 180 } : new[] { 180, 90, 270 };
            NdlPageResult best = first;
            double bestScore = score0;
            var note = new List<string> { $"0度 {score0:0.00}" };
            foreach (int rotation in order)
            {
                NdlPageResult r = RecognizeCore(image.RotateBy(rotation), rescan);
                r.Rotation = rotation;
                double s = r.MeanConfidence;
                note.Add($"{rotation}度 {s:0.00}");
                if (r.CharCount >= 8 && s > bestScore)
                {
                    best = r;
                    bestScore = s;
                }
                if (best != first && bestScore >= 0.9 && bestScore >= score0 + OrientationMargin)
                {
                    break; // 十分よく読める向きが見つかった
                }
            }

            if (bestScore < score0 + OrientationMargin)
            {
                best = first; // わずかな差なら、元の向きのまま
            }
            best.OrientationNote = string.Join("、", note);
            return best;
        }

        private static readonly string[] FigureClasses = { "block_fig", "block_chart", "block_table" };

        /// <summary>
        /// 図版・表と判断され、中に行が1つもない領域を切り出して、もう一度レイアウト認識にかける。
        /// 見つかった行（と文字ブロック）を元のページの位置に戻して加え、その領域の図版の印は取り除く。
        /// 切り出しで見つからなければ、領域を4つ（重ねて）に分けて試す。
        /// </summary>
        private List<NdlDetection> RescanEmptyFigures(RgbImage image, List<NdlDetection> detections, List<string> log)
        {
            List<NdlDetection> lines = detections.Where(d => d.IsLine).ToList();
            bool HasLineInside(NdlDetection f) => lines.Any(l =>
            {
                double cx = (l.X0 + l.X1) / 2.0, cy = (l.Y0 + l.Y1) / 2.0;
                return cx >= f.X0 && cx <= f.X1 && cy >= f.Y0 && cy <= f.Y1;
            });

            double pageArea = (double)image.Width * image.Height;
            var regions = detections
                .Where(d => Array.IndexOf(FigureClasses, d.ClassName) >= 0 && d.Width > 0 && d.Height > 0)
                .Where(d => (double)d.Width * d.Height >= pageArea * 0.02)
                .Where(d => !HasLineInside(d))
                .OrderByDescending(d => (double)d.Width * d.Height)
                .ToList();

            var done = new List<NdlDetection>();
            var added = new List<NdlDetection>();
            var removed = new HashSet<NdlDetection>();
            foreach (NdlDetection region in regions)
            {
                if (done.Any(r => CoverRatio(region, r) >= 0.8)) continue; // ほぼ同じ領域は1回だけ
                done.Add(region);

                int mx = Math.Max(4, region.Width / 50), my = Math.Max(4, region.Height / 50);
                int x0 = Math.Max(0, region.X0 - mx), y0 = Math.Max(0, region.Y0 - my);
                int x1 = Math.Min(image.Width, region.X1 + mx), y1 = Math.Min(image.Height, region.Y1 + my);

                List<NdlDetection> found = DetectIn(image, x0, y0, x1, y1);
                string how = "切り出し";
                if (!found.Any(d => d.IsLine))
                {
                    // 4つに分けて試す（境目の行を切らないよう、20% 重ねる）
                    found = new List<NdlDetection>();
                    int w = x1 - x0, h = y1 - y0;
                    int tw = (int)(w * 0.6), th = (int)(h * 0.6);
                    foreach (int tx in new[] { x0, x1 - tw })
                    {
                        foreach (int ty in new[] { y0, y1 - th })
                        {
                            found.AddRange(DetectIn(image, tx, ty, tx + tw, ty + th).Where(d => d.IsLine));
                        }
                    }
                    found = RemoveDuplicateLines(found);
                    how = "4分割";
                }

                // 領域の中に中心がある行・文字ブロックだけを使う
                List<NdlDetection> inside = found.Where(d => d.IsLine || d.ClassName == "text_block").Where(d =>
                {
                    double cx = (d.X0 + d.X1) / 2.0, cy = (d.Y0 + d.Y1) / 2.0;
                    return cx >= x0 && cx <= x1 && cy >= y0 && cy <= y1;
                }).ToList();
                int lineCount = inside.Count(d => d.IsLine);
                log.Add($"({region.X0},{region.Y0})-({region.X1},{region.Y1}) {region.ClassName}：{how}で {lineCount} 行");
                if (lineCount == 0) continue;

                added.AddRange(inside);
                foreach (NdlDetection f in detections)
                {
                    if (Array.IndexOf(FigureClasses, f.ClassName) >= 0 && CoverRatio(f, region) >= 0.8 && CoverRatio(region, f) >= 0.8)
                    {
                        removed.Add(f);
                    }
                }
            }

            if (added.Count == 0) return detections;
            var result = detections.Where(d => !removed.Contains(d)).ToList();
            result.AddRange(added);
            return result;
        }

        /// <summary>画像の一部を切り出してレイアウト認識にかけ、座標をページの位置に戻す。</summary>
        private List<NdlDetection> DetectIn(RgbImage image, int x0, int y0, int x1, int y1)
        {
            RgbImage crop = image.Crop(x0, y0, x1, y1);
            if (crop == null) return new List<NdlDetection>();
            List<NdlDetection> found = _detector.Detect(crop);
            foreach (NdlDetection d in found)
            {
                d.X0 += x0; d.X1 += x0;
                d.Y0 += y0; d.Y1 += y0;
            }
            return found;
        }

        /// <summary>分けて読んだときに重複した行を、信頼度の高いほうだけ残す。</summary>
        private static List<NdlDetection> RemoveDuplicateLines(List<NdlDetection> lines)
        {
            var kept = new List<NdlDetection>();
            foreach (NdlDetection d in lines.OrderByDescending(x => x.Confidence))
            {
                if (kept.Any(k => k.ClassName == d.ClassName && Math.Max(CoverRatio(d, k), CoverRatio(k, d)) >= 0.6)) continue;
                kept.Add(d);
            }
            return kept;
        }

        /// <summary>a のうち、b と重なる部分の割合。</summary>
        private static double CoverRatio(NdlDetection a, NdlDetection b)
        {
            double w = Math.Min(a.X1, b.X1) - Math.Max(a.X0, b.X0);
            double h = Math.Min(a.Y1, b.Y1) - Math.Max(a.Y0, b.Y0);
            if (w <= 0 || h <= 0) return 0;
            double area = (double)a.Width * a.Height;
            return area <= 0 ? 0 : w * h / area;
        }

        private NdlPageResult RecognizeCore(RgbImage image, bool rescanEmptyFigures)
        {
            var result = new NdlPageResult();
            var sw = Stopwatch.StartNew();
            List<NdlDetection> detections = _detector.Detect(image);
            if (rescanEmptyFigures)
            {
                detections = RescanEmptyFigures(image, detections, result.RescannedRegions);
            }
            result.Detections.AddRange(detections);
            result.DetectTime = sw.Elapsed;

            // 行・ブロックの構造を作り、読み順を付ける（ocr.py の convert_to_xml_string3 → eval_xml）
            sw.Restart();
            XElement page = LayoutXmlBuilder.Build(result.Detections, ClassNames, image.Width, image.Height);
            NdlReadingOrder.Apply(page);
            result.OrderTime = sw.Elapsed;

            sw.Restart();
            var lineElements = page.Descendants("LINE").ToList();
            var jobs = new List<(RgbImage crop, double count)>();
            foreach (var e in lineElements)
            {
                int x = LineSorter.AttrInt(e, "X");
                int y = LineSorter.AttrInt(e, "Y");
                int w = LineSorter.AttrInt(e, "WIDTH");
                int h = LineSorter.AttrInt(e, "HEIGHT");
                // 文字数の区分がない行（行のない文字ブロックから作った行）は100文字用で読む
                double count = LineSorter.AttrDouble(e, "PRED_CHAR_CNT", 100.0);
                jobs.Add((image.Crop(x, y, x + w, y + h), count));
            }

            if (lineElements.Count == 0 && result.Detections.Count > 0)
            {
                // 行が1つも作られなかったときは、見つかった領域をそのまま行として読む（ocr.py と同じ）
                foreach (var d in result.Detections)
                {
                    int w = d.X1 - d.X0;
                    int h = d.Y1 - d.Y0;
                    if (w <= 0 || h <= 0) continue;
                    var e = new XElement("LINE",
                        new XAttribute("TYPE", "本文"),
                        new XAttribute("X", d.X0.ToString(CultureInfo.InvariantCulture)),
                        new XAttribute("Y", d.Y0.ToString(CultureInfo.InvariantCulture)),
                        new XAttribute("WIDTH", w.ToString(CultureInfo.InvariantCulture)),
                        new XAttribute("HEIGHT", h.ToString(CultureInfo.InvariantCulture)),
                        new XAttribute("CONF", d.Confidence.ToString("0.000", CultureInfo.InvariantCulture)),
                        new XAttribute("PRED_CHAR_CNT", d.PredCharCount.ToString("0.000", CultureInfo.InvariantCulture)));
                    page.Add(e);
                    lineElements.Add(e);
                    jobs.Add((image.Crop(d.X0, d.Y0, d.X1, d.Y1), d.PredCharCount));
                }
            }

            RecognizeCascade(jobs, out RecognizedText[] texts, out string[] used);

            // 文章のまとまりの番号：行の親が文字ブロック・ブロックならその親ごと、それ以外は行ごと
            var blockIds = new Dictionary<XElement, int>();
            int BlockOf(XElement line)
            {
                XElement key = line.Parent != null && (line.Parent.Name == "TEXTBLOCK" || line.Parent.Name == "BLOCK") ? line.Parent : line;
                if (!blockIds.TryGetValue(key, out int id))
                {
                    id = blockIds.Count;
                    blockIds[key] = id;
                }
                return id;
            }

            for (int i = 0; i < lineElements.Count; i++)
            {
                var e = lineElements[i];
                e.SetAttributeValue("STRING", texts[i].Text);
                result.Lines.Add(new NdlLineResult
                {
                    X = LineSorter.AttrInt(e, "X"),
                    Y = LineSorter.AttrInt(e, "Y"),
                    Width = LineSorter.AttrInt(e, "WIDTH"),
                    Height = LineSorter.AttrInt(e, "HEIGHT"),
                    TypeName = (string)e.Attribute("TYPE") ?? "",
                    BlockIndex = BlockOf(e),
                    LayoutConfidence = LineSorter.AttrDouble(e, "CONF", -1),
                    PredCharCount = LineSorter.AttrDouble(e, "PRED_CHAR_CNT", 100.0),
                    Text = texts[i].Text,
                    Recognition = texts[i],
                    ModelUsed = used[i],
                });
            }
            result.RecognizeTime = sw.Elapsed;
            result.PageXml = page;
            return result;
        }

        /// <summary>
        /// ocr.py の process_cascade の再現。
        /// 文字数の区分が3なら30文字用、2なら50文字用、それ以外は100文字用のモデルで読み、
        /// 結果が長すぎたら一段大きいモデルで読み直す。
        /// </summary>
        private void RecognizeCascade(List<(RgbImage crop, double count)> jobs, out RecognizedText[] texts, out string[] used)
        {
            int n = jobs.Count;
            texts = new RecognizedText[n];
            used = new string[n];

            var queue30 = new List<int>();
            var queue50 = new List<int>();
            var queue100 = new List<int>();
            for (int i = 0; i < n; i++)
            {
                // Python は float の等号で比べている
                if (jobs[i].count == 3.0) queue30.Add(i);
                else if (jobs[i].count == 2.0) queue50.Add(i);
                else queue100.Add(i);
            }

            // 各段階の行は、複数のスレッドで同時に読む（結果は行ごとに決まるので、順番は変わらない）
            var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount) };
            RecognizedText[] Run(ParseqRecognizer rec, List<int> queue)
            {
                var r = new RecognizedText[queue.Count];
                Parallel.For(0, queue.Count, options, k => r[k] = rec.ReadDetailed(jobs[queue[k]].crop));
                return r;
            }

            RecognizedText[] r30 = Run(_rec30, queue30);
            for (int k = 0; k < queue30.Count; k++)
            {
                int i = queue30[k];
                if (CountChars(r30[k].Text) >= 25) queue50.Add(i);
                else { texts[i] = r30[k]; used[i] = "30"; }
            }

            RecognizedText[] r50 = Run(_rec50, queue50);
            for (int k = 0; k < queue50.Count; k++)
            {
                int i = queue50[k];
                if (CountChars(r50[k].Text) >= 45) queue100.Add(i);
                else { texts[i] = r50[k]; used[i] = "50"; }
            }

            RecognizedText[] r100 = Run(_rec100, queue100);
            var splitJobs = new List<(int index, RgbImage left, RgbImage right)>();
            for (int k = 0; k < queue100.Count; k++)
            {
                int i = queue100[k];
                RgbImage crop = jobs[i].crop;
                if (crop != null && CountChars(r100[k].Text) >= 98 && crop.Height < crop.Width)
                {
                    // 長すぎる横長の行は、左右半分に分けて読み直してつなげる
                    int half = crop.Width / 2;
                    splitJobs.Add((i, crop.Crop(0, 0, half, crop.Height), crop.Crop(half, 0, crop.Width, crop.Height)));
                }
                else
                {
                    texts[i] = r100[k];
                    used[i] = "100";
                }
            }
            var splitTexts = new RecognizedText[splitJobs.Count * 2];
            Parallel.For(0, splitTexts.Length, options, k =>
            {
                var job = splitJobs[k / 2];
                splitTexts[k] = _rec100.ReadDetailed(k % 2 == 0 ? job.left : job.right);
            });
            for (int k = 0; k < splitJobs.Count; k++)
            {
                texts[splitJobs[k].index] = RecognizedText.Concat(splitTexts[k * 2], splitTexts[k * 2 + 1]);
                used[splitJobs[k].index] = "100分割";
            }

            for (int i = 0; i < n; i++)
            {
                if (texts[i] == null) texts[i] = RecognizedText.Empty;
                if (used[i] == null) used[i] = "";
            }
        }

        /// <summary>Python の len() と同じく、サロゲートペアを1文字と数える。</summary>
        private static int CountChars(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int n = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
                n++;
            }
            return n;
        }

        public void Dispose()
        {
            _detector?.Dispose();
            _rec30?.Dispose();
            _rec50?.Dispose();
            _rec100?.Dispose();
            _detOptions?.Dispose();
            _recOptions?.Dispose();
        }
    }
}
