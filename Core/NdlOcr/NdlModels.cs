// NDLOCR-Lite 移植部分で使うデータの型。

using System;
using System.Collections.Generic;
using System.Linq;

namespace OcrApp.NdlOcr
{
    /// <summary>レイアウト認識（DEIM）が見つけた1つの領域。座標は元画像のピクセル。</summary>
    public sealed class NdlDetection
    {
        public int ClassIndex { get; set; }
        public string ClassName { get; set; }
        public float Confidence { get; set; }
        public int X0 { get; set; }
        public int Y0 { get; set; }
        public int X1 { get; set; }
        public int Y1 { get; set; }

        /// <summary>
        /// 行の文字数の目安（モデルが予測する区分）。3なら30文字用、2なら50文字用、それ以外は100文字用のモデルで読む。
        /// 出力にこの値がないモデルでは100。
        /// </summary>
        public float PredCharCount { get; set; }

        /// <summary>Markdown の書式の予測（見出し・箇条書きなど）。この出力がないモデルでは0。</summary>
        public float PredMarkdown { get; set; }

        public int Width => X1 - X0;
        public int Height => Y1 - Y0;
        public bool IsLine => ClassName != null && ClassName.StartsWith("line_", StringComparison.Ordinal);

        public override string ToString() =>
            $"{ClassName}({ClassIndex}) conf={Confidence:0.000} box=({X0},{Y0})-({X1},{Y1}) cnt={PredCharCount}";
    }

    /// <summary>1行の認識結果。並び順は読む順番。座標は元画像のピクセル。</summary>
    public sealed class NdlLineResult
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }

        /// <summary>行の種類（本文、キャプション、割注、頭注、広告文字、タイトル本文）。</summary>
        public string TypeName { get; set; }

        /// <summary>
        /// 同じ文章のまとまり（文字ブロック・表・広告）の番号。0から順に、読む順番で付く。
        /// どのまとまりにも入らない行は、その行だけで1つの番号になる。
        /// </summary>
        public int BlockIndex { get; set; }

        /// <summary>レイアウト認識の信頼度（行がそこにある自信）。行のない文字ブロックから作った行では -1。</summary>
        public double LayoutConfidence { get; set; }

        public double PredCharCount { get; set; }
        public string Text { get; set; }

        /// <summary>文字ごとの確信度など（本家にはない、こちらで追加した情報）。</summary>
        public RecognizedText Recognition { get; set; }

        /// <summary>行の文字の確信度（一番低い文字の値。文字がなければ「終わり」の確信度）。0〜1。</summary>
        public float TextConfidence => Recognition?.MinConfidence ?? 0f;

        /// <summary>最終的に使ったモデル（30、50、100、100分割）。確認用。</summary>
        public string ModelUsed { get; set; }

        public bool IsVertical => Height > Width;
    }

    /// <summary>認識した1文字と、その確信度。</summary>
    public sealed class RecognizedChar
    {
        /// <summary>2番目の候補が「ここで行が終わる」だったときの表示。候補に置き換えるときは、その文字から後ろを消す。</summary>
        public const string EndCandidate = "（終わり）";

        public RecognizedChar(string text, float confidence, string secondText, float secondConfidence)
        {
            Text = text;
            Confidence = confidence;
            SecondText = secondText;
            SecondConfidence = secondConfidence;
        }

        public string Text { get; }

        /// <summary>この文字を選んだ確率（0〜1）。</summary>
        public float Confidence { get; }

        /// <summary>2番目に可能性が高かった文字（確認画面で候補として示す用）。</summary>
        public string SecondText { get; }

        public float SecondConfidence { get; }
    }

    /// <summary>1行の認識結果（文字と確信度）。</summary>
    public sealed class RecognizedText
    {
        public static readonly RecognizedText Empty = new RecognizedText(new List<RecognizedChar>(), 1f);

        public RecognizedText(IReadOnlyList<RecognizedChar> chars, float endConfidence)
        {
            Chars = chars;
            EndConfidence = endConfidence;
            Text = string.Concat(chars.Select(c => c.Text));
        }

        public string Text { get; }
        public IReadOnlyList<RecognizedChar> Chars { get; }

        /// <summary>「ここで終わり」と判断した確率。低いときは文字の抜けや余分の可能性がある。</summary>
        public float EndConfidence { get; }

        /// <summary>行の確信度：すべての文字と「終わり」のうち、一番低い値。</summary>
        public float MinConfidence => Chars.Count == 0 ? EndConfidence : Math.Min(EndConfidence, Chars.Min(c => c.Confidence));

        /// <summary>左右に分けて読んだ行をつなぐ。</summary>
        public static RecognizedText Concat(RecognizedText a, RecognizedText b) =>
            new RecognizedText(a.Chars.Concat(b.Chars).ToList(), Math.Min(a.EndConfidence, b.EndConfidence));
    }
}
