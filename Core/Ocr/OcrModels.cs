using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;

namespace OcrApp.Ocr
{
    /// <summary>
    /// 文字領域の四隅の座標（画像のピクセル座標。左上原点、Yは下向き）。
    /// 点の順序は文字の進む向きに合わせる：1=行頭の上, 2=行末の上, 3=行末の下, 4=行頭の下（横書きなら左上・右上・右下・左下）。
    /// </summary>
    public sealed class OcrQuad
    {
        public OcrQuad(float x1, float y1, float x2, float y2, float x3, float y3, float x4, float y4)
        {
            X1 = x1; Y1 = y1;
            X2 = x2; Y2 = y2;
            X3 = x3; Y3 = y3;
            X4 = x4; Y4 = y4;
        }

        public float X1 { get; }
        public float Y1 { get; }
        public float X2 { get; }
        public float Y2 { get; }
        public float X3 { get; }
        public float Y3 { get; }
        public float X4 { get; }
        public float Y4 { get; }

        /// <summary>四隅を囲む外接矩形。</summary>
        public RectangleF GetBounds()
        {
            float left = Math.Min(Math.Min(X1, X2), Math.Min(X3, X4));
            float right = Math.Max(Math.Max(X1, X2), Math.Max(X3, X4));
            float top = Math.Min(Math.Min(Y1, Y2), Math.Min(Y3, Y4));
            float bottom = Math.Max(Math.Max(Y1, Y2), Math.Max(Y3, Y4));
            return RectangleF.FromLTRB(left, top, right, bottom);
        }

        public float CenterY => (Y1 + Y2 + Y3 + Y4) / 4f;

        public override string ToString()
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "({0:0.#},{1:0.#}) ({2:0.#},{3:0.#}) ({4:0.#},{5:0.#}) ({6:0.#},{7:0.#})",
                X1, Y1, X2, Y2, X3, Y3, X4, Y4);
        }
    }

    /// <summary>
    /// OCR結果の単語。NDLOCR-Lite では1文字ずつで、位置は行の枠を文字数で等分した目安。
    /// </summary>
    public sealed class OcrWordInfo
    {
        public OcrWordInfo(string text, OcrQuad box, float confidence = 1f, string secondText = "", float secondConfidence = 0f)
        {
            Text = text ?? string.Empty;
            Box = box ?? throw new ArgumentNullException(nameof(box));
            Confidence = confidence;
            SecondText = secondText ?? string.Empty;
            SecondConfidence = secondConfidence;
        }

        public string Text { get; }
        public OcrQuad Box { get; }

        /// <summary>この文字を選んだ確率（0〜1）。</summary>
        public float Confidence { get; }

        /// <summary>2番目に可能性が高かった文字。</summary>
        public string SecondText { get; }

        public float SecondConfidence { get; }

        /// <summary>確認したほうがよい文字か（確信度が低く、2番目の候補が全角・半角の違いだけではない）。</summary>
        public bool NeedsReview(float threshold) => ConfidencePolicy.NeedsReview(Text, Confidence, SecondText, threshold);
    }

    /// <summary>OCR結果の1行。</summary>
    public sealed class OcrLineInfo
    {
        public OcrLineInfo(string text, OcrQuad box, IReadOnlyList<OcrWordInfo> words,
            int blockIndex = -1, string lineType = "", float endConfidence = 1f, bool isVertical = false)
        {
            Text = text ?? string.Empty;
            Box = box ?? throw new ArgumentNullException(nameof(box));
            Words = words ?? Array.Empty<OcrWordInfo>();
            BlockIndex = blockIndex;
            LineType = lineType ?? string.Empty;
            EndConfidence = endConfidence;
            IsVertical = isVertical;
        }

        public string Text { get; }
        public OcrQuad Box { get; }
        public IReadOnlyList<OcrWordInfo> Words { get; }

        /// <summary>同じ文章のまとまり（文字ブロック）の番号。読み上げ用PDFの段落になる。</summary>
        public int BlockIndex { get; }

        /// <summary>行の種類（本文、キャプション、割注、頭注、広告文字、タイトル本文）。</summary>
        public string LineType { get; }

        /// <summary>「ここで行が終わり」と判断した確率。低いと文字の抜けや余分の可能性がある。</summary>
        public float EndConfidence { get; }

        public bool IsVertical { get; }

        /// <summary>行の確信度：すべての文字と「終わり」のうち、一番低い値。</summary>
        public float Confidence
        {
            get
            {
                float min = EndConfidence;
                foreach (OcrWordInfo w in Words) if (w.Confidence < min) min = w.Confidence;
                return min;
            }
        }

        /// <summary>確認したほうがよい文字を含むか。</summary>
        public bool NeedsReview(float threshold)
        {
            if (EndConfidence < threshold) return true;
            foreach (OcrWordInfo w in Words) if (w.NeedsReview(threshold)) return true;
            return false;
        }
    }

    /// <summary>画像1枚分のOCR結果。</summary>
    public sealed class OcrImageResult
    {
        public OcrImageResult(int imageWidth, int imageHeight, IReadOnlyList<OcrLineInfo> lines, TimeSpan elapsed)
        {
            ImageWidth = imageWidth;
            ImageHeight = imageHeight;
            Lines = lines ?? Array.Empty<OcrLineInfo>();
            Elapsed = elapsed;
        }

        public int ImageWidth { get; }
        public int ImageHeight { get; }
        public IReadOnlyList<OcrLineInfo> Lines { get; }
        public TimeSpan Elapsed { get; }

        /// <summary>
        /// 読み取りに使った向き：元の画像を時計回りに何度回したか（0・90・180・270）。
        /// 座標と ImageWidth・ImageHeight は、回したあとの（正しい向きの）画像のもの。
        /// </summary>
        public int Rotation { get; set; }

        /// <summary>向きを試した記録（確認用）。試していなければ空。</summary>
        public string OrientationNote { get; set; } = string.Empty;

        /// <summary>読み直した図版の領域（確認用）。</summary>
        public IReadOnlyList<string> RescannedRegions { get; set; } = Array.Empty<string>();

        /// <summary>文字の確信度の平均（文字がなければ 0）。</summary>
        public double MeanConfidence
        {
            get
            {
                double sum = 0;
                int n = 0;
                foreach (OcrLineInfo l in Lines)
                {
                    foreach (OcrWordInfo w in l.Words)
                    {
                        sum += w.Confidence;
                        n++;
                    }
                }
                return n == 0 ? 0 : sum / n;
            }
        }

        /// <summary>縦長の行にある文字の割合（0〜1）。</summary>
        public double VerticalRatio
        {
            get
            {
                int all = 0, vertical = 0;
                foreach (OcrLineInfo l in Lines)
                {
                    all += l.Words.Count;
                    if (l.IsVertical) vertical += l.Words.Count;
                }
                return all == 0 ? 0 : (double)vertical / all;
            }
        }

        /// <summary>
        /// 回して読んだ結果の座標を、元の画像（回す前）の座標に戻した結果を作る。
        /// 四隅の順番（文字の進む向き）はそのまま保つので、PDFの文字の層は元のページの上で正しい向きになる。
        /// </summary>
        public OcrImageResult ToOriginalOrientation()
        {
            if (Rotation == 0) return this;
            int w = ImageWidth, h = ImageHeight; // 回したあとの大きさ
            int ow = Rotation == 180 ? w : h;
            int oh = Rotation == 180 ? h : w;

            void Map(float u, float v, out float x, out float y)
            {
                switch (Rotation)
                {
                    case 90: x = v; y = w - u; break;          // 時計回りに90度回した画像から戻す
                    case 180: x = w - u; y = h - v; break;
                    default: x = h - v; y = u; break;          // 270度
                }
            }

            OcrQuad MapQuad(OcrQuad q)
            {
                Map(q.X1, q.Y1, out float x1, out float y1);
                Map(q.X2, q.Y2, out float x2, out float y2);
                Map(q.X3, q.Y3, out float x3, out float y3);
                Map(q.X4, q.Y4, out float x4, out float y4);
                return new OcrQuad(x1, y1, x2, y2, x3, y3, x4, y4);
            }

            var lines = new List<OcrLineInfo>(Lines.Count);
            foreach (OcrLineInfo l in Lines)
            {
                var words = new List<OcrWordInfo>(l.Words.Count);
                foreach (OcrWordInfo wd in l.Words)
                {
                    words.Add(new OcrWordInfo(wd.Text, MapQuad(wd.Box), wd.Confidence, wd.SecondText, wd.SecondConfidence));
                }
                lines.Add(new OcrLineInfo(l.Text, MapQuad(l.Box), words, l.BlockIndex, l.LineType, l.EndConfidence, l.IsVertical));
            }

            return new OcrImageResult(ow, oh, lines, Elapsed)
            {
                Rotation = 0,
                OrientationNote = OrientationNote,
                RescannedRegions = RescannedRegions,
            };
        }
    }

    /// <summary>読み取りのときの、公式の NDLOCR-Lite にはない追加の処理。</summary>
    public sealed class RecognizeOptions
    {
        /// <summary>何もしない（公式と同じ）。</summary>
        public static readonly RecognizeOptions None = new RecognizeOptions();

        /// <summary>図版・表と判断されて中が読まれなかった領域を、切り出して読み直す（帳票用）。</summary>
        public bool RescanEmptyFigures { get; set; }

        /// <summary>文字の確信度が低いとき、ページを回して読み直し、一番よく読めた向きを使う。</summary>
        public bool AutoRotate { get; set; }

        /// <summary>この向き（時計回りの度数）に回してから読む。0 以外なら AutoRotate は使わない。</summary>
        public int Rotation { get; set; }
    }

    /// <summary>「確認したほうがよい文字」の判定。</summary>
    public static class ConfidencePolicy
    {
        /// <summary>初期設定の境目。これより確信度が低い文字を「要確認」にする（実際の帳票で調整する仮の値）。</summary>
        public const float DefaultThreshold = 0.8f;

        /// <summary>今使っている境目。設定画面の「要確認の基準」で変わる。</summary>
        public static float Threshold { get; set; } = DefaultThreshold;

        /// <summary>設定画面の「要確認の基準」（0：厳しめ、1：標準、2：ゆるめ）に対応する境目。</summary>
        public static float ThresholdForLevel(int level)
        {
            switch (level)
            {
                case 0: return 0.9f;
                case 2: return 0.6f;
                default: return DefaultThreshold;
            }
        }

        public static bool NeedsReview(string text, float confidence, string secondText, float threshold)
        {
            if (confidence >= threshold) return false;
            // 2番目の候補が全角・半角などの違いだけ（「～」と「~」、「：」と「:」）なら、意味は変わらないので確認不要
            if (!string.IsNullOrEmpty(secondText) && SameAfterNormalize(text, secondText)) return false;
            return true;
        }

        private static bool SameAfterNormalize(string a, string b)
        {
            try
            {
                return string.Equals(a.Normalize(NormalizationForm.FormKC), b.Normalize(NormalizationForm.FormKC), StringComparison.Ordinal);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }
}
