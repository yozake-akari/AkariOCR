using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using OcrApp.Ocr;

namespace OcrApp.Forms
{
    /// <summary>
    /// ページ全体のOCR結果から、項目の文字を取り出して表の形にする。
    ///
    /// ・枠で指定した項目：単語（NDLOCR-Lite では1文字ずつ）の中心が枠の中にあれば採用する。
    ///   OCRは表の1行を横につながった1行として返しがちなので、行単位ではなく文字単位で振り分ける。
    /// ・見出しで指定した項目：見出しの文字をOCR結果から探し、同じ行の続き・右・下の文字を取り出す。
    /// ・帳票：項目ごとの文字を1つのセルにし、1ページを1行にする。
    /// ・一覧表：各枠を表の「列」とみなし、高さのそろった単語を同じ行として、表の1行を1行にする。
    /// ・確信度が低い文字を含む項目には「要確認」の印と説明を付ける。
    /// </summary>
    public static class FormExtractor
    {
        /// <summary>確認が必要とみなす確信度の境目（設定画面の「要確認の基準」）。</summary>
        private static float ReviewThreshold => ConfidencePolicy.Threshold;

        /// <summary>
        /// チェックボックスとみなす暗い画素の割合。枠の内側（周りの線を除く）で、
        /// この値以上なら「印あり」。境目の前後は「要確認」にする。
        /// </summary>
        private const double CheckedRatio = 0.06;
        private const double UncertainLow = 0.03;
        private const double UncertainHigh = 0.10;

        [ThreadStatic]
        private static HashSet<string> _stopHeadings;

        /// <summary>見つけた行が、ほかの項目の見出しそのものか（そうなら、この項目の値は空欄とみなす）。</summary>
        private static bool IsOtherHeading(List<Word> line, HeadingMatch own)
        {
            if (_stopHeadings == null || line == null) return false;
            string text = NormalizeHeading(string.Concat(line.Select(w => w.Text)));
            string ownText = NormalizeHeading(string.Concat(own.LineWords.Skip(own.Start).Take(own.End - own.Start).Select(w => w.Text)));
            return text.Length > 0 && text != ownText && _stopHeadings.Contains(text);
        }

        /// <summary>単語の並びが、ほかの項目の見出しで始まっているか。</summary>
        private static bool StartsWithOtherHeading(List<Word> words, HeadingMatch own)
        {
            if (_stopHeadings == null || words.Count == 0) return false;
            string ownText = NormalizeHeading(string.Concat(own.LineWords.Skip(own.Start).Take(own.End - own.Start).Select(w => w.Text)));
            string text = NormalizeHeading(string.Concat(words.Select(w => w.Text)));
            return _stopHeadings.Any(h => h.Length >= 2 && h != ownText && text.StartsWith(h, StringComparison.Ordinal));
        }

        /// <summary>
        /// 値の途中から、ほかの項目の見出しが始まっていれば、そこで切る（「12,500円口数3口」→「12,500円」）。
        /// 1行に「年会費」「口数」のように複数の見出しと値が並んでいる帳票のため。
        /// </summary>
        private static List<Word> CutAtOtherHeading(List<Word> words, HeadingMatch own)
        {
            if (_stopHeadings == null || words.Count == 0) return words;
            string ownText = NormalizeHeading(string.Concat(own.LineWords.Skip(own.Start).Take(own.End - own.Start).Select(w => w.Text)));
            for (int i = 1; i < words.Count; i++)
            {
                string tail = NormalizeHeading(string.Concat(words.Skip(i).Select(w => w.Text)));
                foreach (string h in _stopHeadings)
                {
                    if (h.Length >= 2 && h != ownText && tail.StartsWith(h, StringComparison.Ordinal))
                    {
                        return words.GetRange(0, i);
                    }
                }
            }
            return words;
        }

        /// <summary>帳票：1ページ分を1行にする。raster はチェックボックスの判定に使う（なければ判定できない）。</summary>
        public static FieldResult[] ExtractPerPage(OcrImageResult page, IReadOnlyList<FormField> fields, PageRaster raster = null)
        {
            return ExtractPerPage(page, fields, raster, out _);
        }

        /// <summary>帳票：1ページ分を1行にする。見出しの位置からページのずれを求め、枠の項目も同じだけずらして読む。</summary>
        public static FieldResult[] ExtractPerPage(OcrImageResult page, IReadOnlyList<FormField> fields, PageRaster raster, out PageAlignment alignment)
        {
            alignment = Align(page, fields);
            fields = ShiftFields(fields, alignment, page);
            List<Word> words = CollectWords(page);
            var row = new FieldResult[fields.Count];

            // ほかの項目の見出し：値が空欄のとき、隣や下の見出しを値として拾わないようにする
            _stopHeadings = new HashSet<string>(fields.Where(f => f.UsesHeading).Select(f => NormalizeHeading(f.Heading)).Where(h => h.Length > 0));
            try
            {
                for (int c = 0; c < fields.Count; c++)
                {
                    row[c] = ExtractField(page, words, fields[c], raster);
                }
            }
            finally
            {
                _stopHeadings = null;
            }

            return row;
        }

        /// <summary>1つの項目を読み取る（帳票の読み取りと、読み上げプレビューで使う）。</summary>
        public static FieldResult ExtractField(OcrImageResult page, FormField field, PageRaster raster = null)
        {
            return ExtractField(page, CollectWords(page), field, raster);
        }

        private static FieldResult ExtractField(OcrImageResult page, List<Word> words, FormField field, PageRaster raster)
        {
            if (field.Kind == FieldKind.Checkbox)
            {
                if (field.UsesHeading)
                {
                    return new FieldResult(string.Empty, true, "チェックボックスは「枠」で指定してください");
                }

                return ReadCheckbox(raster, ToPixels(field, page));
            }

            return Validate(field, ExtractTextField(page, words, field));
        }

        /// <summary>種類と必須の設定に合わせて確かめ、合わなければ要確認にする。</summary>
        private static FieldResult Validate(FormField field, FieldResult result)
        {
            string issue = FieldValidator.Check(result.Text, field.Kind, field.Required);
            return issue == null ? result : result.WithIssue(issue);
        }

        private static RectangleF ToPixels(FormField field, OcrImageResult page) =>
            RectangleF.FromLTRB(
                (float)(field.Left * page.ImageWidth), (float)(field.Top * page.ImageHeight),
                (float)(field.Right * page.ImageWidth), (float)(field.Bottom * page.ImageHeight));

        /// <summary>
        /// チェックボックスの判定。
        /// 枠の少し外側まで含めて四角の線（長くまっすぐ続く暗い線）を探し、その内側の暗い画素の割合で決める。
        /// こうすると、用紙が少しずれたり傾いたりして、四角の線が枠の内側に入り込んでも「印あり」と間違えにくい。
        /// 四角の線が見つからなければ、枠の上下左右15%ずつ内側を見る。
        /// </summary>
        private static FieldResult ReadCheckbox(PageRaster raster, RectangleF area)
        {
            if (raster == null)
            {
                return new FieldResult(string.Empty, true, "チェックボックスを判定できませんでした", area);
            }

            Rectangle inner;
            RectangleF shown = area;
            Rectangle? box = FindBox(raster, area);
            if (box.HasValue)
            {
                Rectangle b = box.Value;
                int px = Math.Max(2, (int)(b.Width * 0.15)), py = Math.Max(2, (int)(b.Height * 0.15));
                inner = Rectangle.FromLTRB(b.Left + px, b.Top + py, b.Right - px, b.Bottom - py);
                shown = b;
            }
            else
            {
                float mx = area.Width * 0.15f, my = area.Height * 0.15f;
                inner = Rectangle.Round(RectangleF.FromLTRB(area.Left + mx, area.Top + my, area.Right - mx, area.Bottom - my));
            }

            double ratio = raster.DarkRatio(inner);
            bool isChecked = ratio >= CheckedRatio;
            string text = isChecked ? "はい" : "いいえ";
            if (ratio >= UncertainLow && ratio < UncertainHigh)
            {
                return new FieldResult(text, true, $"印があるかはっきりしません（塗られている割合 {ratio * 100:0}%）", shown);
            }

            return new FieldResult(text, false, string.Empty, shown);
        }

        /// <summary>
        /// 枠の周り（四方に枠の大きさの60%ずつ広げた範囲）で、チェックボックスの四角を探す。
        /// 横にいちばん長く続く暗い線（四角の上か下の辺）の両端を四角の左右、
        /// 縦にいちばん長く続く暗い線（左か右の辺）の両端を四角の上下とみなす。
        /// 文字や✓の印には長くまっすぐな線がないので、四角の辺を選びやすい。
        /// 枠が四角から少しずれていても、四角の全体が広げた範囲に入っていれば見つかる。
        /// </summary>
        private static Rectangle? FindBox(PageRaster raster, RectangleF area)
        {
            int x0 = Math.Max(0, (int)Math.Floor(area.Left - area.Width * 0.6));
            int x1 = Math.Min(raster.Width, (int)Math.Ceiling(area.Right + area.Width * 0.6));
            int y0 = Math.Max(0, (int)Math.Floor(area.Top - area.Height * 0.6));
            int y1 = Math.Min(raster.Height, (int)Math.Ceiling(area.Bottom + area.Height * 0.6));
            if (x1 - x0 < 6 || y1 - y0 < 6) return null;

            int bestH = 0, hStart = 0, hEnd = 0;
            for (int y = y0; y < y1; y++)
            {
                int run = 0;
                for (int x = x0; x < x1; x++)
                {
                    run = raster.IsDark(x, y) ? run + 1 : 0;
                    if (run > bestH)
                    {
                        bestH = run;
                        hEnd = x;
                        hStart = x - run + 1;
                    }
                }
            }

            int bestV = 0, vStart = 0, vEnd = 0;
            for (int x = x0; x < x1; x++)
            {
                int run = 0;
                for (int y = y0; y < y1; y++)
                {
                    run = raster.IsDark(x, y) ? run + 1 : 0;
                    if (run > bestV)
                    {
                        bestV = run;
                        vEnd = y;
                        vStart = y - run + 1;
                    }
                }
            }

            // 四角として大きさが妥当か（枠の大きさの35%から1.6倍まで、縦横の比が極端でない）
            if (bestH < area.Width * 0.35 || bestV < area.Height * 0.35 || bestH > area.Width * 1.6 || bestV > area.Height * 1.6
                || bestH > bestV * 2 || bestV > bestH * 2)
            {
                return null;
            }
            return Rectangle.FromLTRB(hStart, vStart, hEnd + 1, vEnd + 1);
        }

        private static FieldResult ExtractTextField(OcrImageResult page, List<Word> words, FormField field)
        {
            if (field.UsesHeading)
            {
                return ExtractByHeading(page, field, field.Locate, out _);
            }

            List<Word> inside = WordsInside(words, field, page.ImageWidth, page.ImageHeight);
            var ordered = GroupIntoLines(inside).ToList();
            string text = string.Join(" ", ordered.Select(JoinLine));
            // 位置は枠そのもの（文字がなくても、確認画面で枠の中を見せられるように）
            RectangleF area = ToPixels(field, page);
            return MakeResult(Clean(text, field.Kind), ordered.SelectMany(l => l.OrderBy(w => w.Bounds.Left)).ToList(), string.Empty, area);
        }

        /// <summary>
        /// 読み上げプレビュー用の説明文。例：「氏名（氏名の右）：山田太郎」。
        /// 見出しが指定の方向に見つからないときは、ほかの方向の候補も伝える。
        /// </summary>
        public static string DescribeForPreview(OcrImageResult page, FormField field) => DescribeForPreview(page, field, true, null);

        /// <summary>読み上げプレビュー用の説明文。includeName が false なら項目名を付けない（一覧で名前が読まれる場合）。</summary>
        public static string DescribeForPreview(OcrImageResult page, FormField field, bool includeName, PageRaster raster = null)
        {
            string name = includeName ? (string.IsNullOrEmpty(field.Name) ? "項目" : field.Name) : "読み取れる文字";
            if (!field.IsUsable)
            {
                return field.UsesHeading ? $"{name}：見出しの文字がまだありません。" : $"{name}：範囲がまだありません。";
            }

            FieldResult r;
            string where = string.Empty;
            if (field.UsesHeading && field.Kind != FieldKind.Checkbox)
            {
                r = Validate(field, ExtractByHeading(page, field, field.Locate, out where));
                if (r.Text.Length == 0 && field.Locate != FieldLocate.HeadingAuto)
                {
                    FieldResult other = ExtractByHeading(page, field, FieldLocate.HeadingAuto, out string otherWhere);
                    if (other.Text.Length > 0)
                    {
                        return $"{name}：{DirectionName(field.Locate)}には見つかりません。{otherWhere}には「{other.Text}」があります。";
                    }
                }
            }
            else
            {
                r = ExtractField(page, field, raster);
            }

            string value = r.Text.Length > 0 ? r.Text : "文字がありません";
            string place = where.Length > 0 ? $"（{where}）" : string.Empty;
            string review = r.NeedsReview && r.Note.Length > 0 ? "。要確認：" + r.Note : string.Empty;
            return $"{name}{place}：{value}{review}";
        }

        public static string DirectionName(FieldLocate locate)
        {
            switch (locate)
            {
                case FieldLocate.HeadingRight: return "見出しの右";
                case FieldLocate.HeadingBelow: return "見出しの下";
                case FieldLocate.HeadingAuto: return "見出しの近く";
                default: return "枠";
            }
        }

        /// <summary>一覧表：表の1行ごとに1行にする。見出しで指定した項目は、一覧表では空欄になる。</summary>
        public static List<FieldResult[]> ExtractTable(OcrImageResult page, IReadOnlyList<FormField> fields, PageRaster raster = null)
        {
            List<Word> words = CollectWords(page);

            // 各単語がどの列に入るか
            var assigned = new List<(Word Word, int Column)>();
            for (int c = 0; c < fields.Count; c++)
            {
                if (fields[c].UsesHeading || fields[c].Kind == FieldKind.Checkbox)
                {
                    continue;
                }

                foreach (Word w in WordsInside(words, fields[c], page.ImageWidth, page.ImageHeight))
                {
                    assigned.Add((w, c));
                }
            }

            var rows = new List<FieldResult[]>();
            if (assigned.Count == 0)
            {
                return rows;
            }

            // 高さのそろった単語を同じ行にまとめる
            double unit = Median(assigned.Select(a => (double)a.Word.Bounds.Height));
            var bands = new List<List<(Word Word, int Column)>>();
            var bandCenters = new List<double>();

            foreach (var item in assigned.OrderBy(a => a.Word.CenterY))
            {
                int band = -1;
                for (int b = bands.Count - 1; b >= 0; b--)
                {
                    if (Math.Abs(item.Word.CenterY - bandCenters[b]) <= unit * 0.5)
                    {
                        band = b;
                        break;
                    }
                }

                if (band < 0)
                {
                    bands.Add(new List<(Word Word, int Column)>());
                    bandCenters.Add(item.Word.CenterY);
                    band = bands.Count - 1;
                }

                bands[band].Add(item);
            }

            foreach (var band in bands)
            {
                var row = new FieldResult[fields.Count];
                float bandTop = band.Min(i => i.Word.Bounds.Top);
                float bandBottom = band.Max(i => i.Word.Bounds.Bottom);
                for (int c = 0; c < fields.Count; c++)
                {
                    if (fields[c].Kind == FieldKind.Checkbox)
                    {
                        // チェックボックスの列：列の左右の範囲 × この行の高さ
                        RectangleF column = ToPixels(fields[c], page);
                        row[c] = fields[c].UsesHeading
                            ? new FieldResult(string.Empty, true, "チェックボックスは「枠」で指定してください")
                            : ReadCheckbox(raster, RectangleF.FromLTRB(column.Left, bandTop, column.Right, bandBottom));
                        continue;
                    }

                    List<Word> cellWords = band.Where(i => i.Column == c).Select(i => i.Word).ToList();
                    row[c] = Validate(fields[c], MakeResult(Clean(JoinLine(cellWords), fields[c].Kind), cellWords.OrderBy(w => w.Bounds.Left).ToList(), string.Empty));
                }

                if (row.Where((cell, c) => fields[c].Kind != FieldKind.Checkbox).Any(cell => cell.Text.Length > 0))
                {
                    rows.Add(row);
                }
            }

            return rows;
        }

        // ------------------------------------------------------------

        private sealed class Word
        {
            public string Text;
            public RectangleF Bounds;
            public float Confidence = 1f;
            public string SecondText = string.Empty;
            public bool IsLineEnd;
            public float LineEndConfidence = 1f;
            public double CenterX => Bounds.Left + Bounds.Width / 2.0;
            public double CenterY => Bounds.Top + Bounds.Height / 2.0;
        }

        /// <summary>すべての単語を集める。単語の情報がない行は、行全体を1つの単語として扱う。</summary>
        private static List<Word> CollectWords(OcrImageResult page)
        {
            var words = new List<Word>();
            foreach (OcrLineInfo line in page.Lines)
            {
                words.AddRange(LineWords(line));
            }

            return words;
        }

        private static List<Word> LineWords(OcrLineInfo line)
        {
            var words = new List<Word>();
            if (line.Words.Count > 0)
            {
                for (int i = 0; i < line.Words.Count; i++)
                {
                    OcrWordInfo w = line.Words[i];
                    words.Add(new Word
                    {
                        Text = w.Text,
                        Bounds = w.Box.GetBounds(),
                        Confidence = w.Confidence,
                        SecondText = w.SecondText,
                        IsLineEnd = i == line.Words.Count - 1,
                        LineEndConfidence = line.EndConfidence,
                    });
                }
            }
            else
            {
                words.Add(new Word { Text = line.Text, Bounds = line.Box.GetBounds(), IsLineEnd = true, LineEndConfidence = line.EndConfidence });
            }

            return words;
        }

        /// <summary>結果を作り、確信度が低い文字があれば「要確認」と説明を付ける。</summary>
        private static FieldResult MakeResult(string text, List<Word> words, string notePrefix, RectangleF? area = null)
        {
            RectangleF bounds = area ?? (words.Count > 0 ? Union(words) : RectangleF.Empty);
            var notes = new List<string>();
            var suspects = new List<SuspectChar>();
            var seen = new Dictionary<string, int>();
            foreach (Word w in words)
            {
                seen.TryGetValue(w.Text, out int ordinal);
                seen[w.Text] = ordinal + 1;
                if (ConfidencePolicy.NeedsReview(w.Text, w.Confidence, w.SecondText, ReviewThreshold))
                {
                    notes.Add(string.IsNullOrEmpty(w.SecondText) ? $"「{w.Text}」"
                        : w.SecondText == OcrApp.NdlOcr.RecognizedChar.EndCandidate ? $"「{w.Text}」（余分な文字かもしれません）"
                        : $"「{w.Text}」（候補「{w.SecondText}」）");
                    suspects.Add(new SuspectChar(w.Text, w.SecondText, ordinal));
                }

                if (w.IsLineEnd && w.LineEndConfidence < ReviewThreshold)
                {
                    notes.Add("行の終わりに文字の抜けや余分があるかもしれません");
                }
            }

            string note = notePrefix;
            if (notes.Count > 0)
            {
                note = (note.Length > 0 ? note + "。" : string.Empty) + string.Join("、", notes);
            }

            return new FieldResult(text, notes.Count > 0, note, bounds, suspects);
        }

        // ---------------- 見出しで指定した項目 ----------------

        private const string Separators = "：:・ 　=＝→";

        /// <summary>見出しの比較用に整える（全角・半角をそろえ、空白と末尾の区切り記号を除く）。</summary>
        private static string NormalizeHeading(string text)
        {
            string s = (text ?? string.Empty).Normalize(NormalizationForm.FormKC);
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (!char.IsWhiteSpace(c)) sb.Append(c);
            }
            return sb.ToString().TrimEnd(':', '=', '・', '→');
        }

        private sealed class HeadingMatch
        {
            public int LineIndex;
            public int Start;   // 行の単語のうち、見出しの最初の位置
            public int End;     // 見出しの次の位置
            public double Score;
            public List<Word> LineWords;
            public RectangleF Bounds;
            public double Share;  // 見出しの文字が行全体に占める割合

            /// <summary>
            /// 位置合わせに使う見出しの基準点。
            /// 文字ごとの位置は行を文字数で等分した目安なので、値の長さで変わってしまう。
            /// そこで、見出しが行の先頭にあれば、モデルが返した行の端（横書きなら左端、縦書きなら上端）を使う。
            /// もう一方の向きは行の中央。
            /// </summary>
            public PointF Anchor;
        }

        /// <summary>1行の中で見出しに一番よく合う部分（合わなければ null）。</summary>
        private static HeadingMatch MatchInLine(List<Word> lw, int lineIndex, List<string> keyChars, double minScore)
        {
            var chars = new List<string>();
            var owner = new List<int>();
            for (int wi = 0; wi < lw.Count; wi++)
            {
                string n = NormalizeHeading(lw[wi].Text);
                foreach (char c in n)
                {
                    chars.Add(c.ToString());
                    owner.Add(wi);
                }
            }
            if (chars.Count == 0) return null;

            HeadingMatch best = null;
            for (int len = Math.Max(1, keyChars.Count - 1); len <= keyChars.Count + 1; len++)
            {
                for (int s = 0; s + len <= chars.Count; s++)
                {
                    int dist = Levenshtein(keyChars, chars.GetRange(s, len));
                    double score = 1.0 - (double)dist / Math.Max(keyChars.Count, len);
                    if (score < minScore) continue;
                    if (best == null || score > best.Score + 1e-9)
                    {
                        int startWord = owner[s];
                        int endWord = owner[s + len - 1] + 1;
                        RectangleF hb = Union(lw.GetRange(startWord, endWord - startWord));
                        RectangleF lb = Union(lw);
                        bool vertical = lb.Height > lb.Width;
                        PointF anchor = vertical
                            ? new PointF(lb.Left + lb.Width / 2, startWord == 0 ? lb.Top : hb.Top)
                            : new PointF(startWord == 0 ? lb.Left : hb.Left, lb.Top + lb.Height / 2);
                        best = new HeadingMatch
                        {
                            LineIndex = lineIndex,
                            Start = startWord,
                            End = endWord,
                            Score = score,
                            LineWords = lw,
                            Bounds = hb,
                            Share = (double)keyChars.Count / chars.Count,
                            Anchor = anchor,
                        };
                    }
                }
            }
            return best;
        }

        /// <summary>見出しに合う行をすべて探す（1行につき1つ）。2文字以下の見出しは完全一致のみ、それより長ければ1文字程度の読み違いまで許す。</summary>
        private static List<HeadingMatch> FindHeadingCandidates(OcrImageResult page, string heading)
        {
            var list = new List<HeadingMatch>();
            string key = NormalizeHeading(heading);
            if (key.Length == 0) return list;
            double minScore = key.Length <= 2 ? 1.0 : key.Length == 3 ? 0.66 : 0.75;
            var keyChars = key.Select(c => c.ToString()).ToList();
            for (int li = 0; li < page.Lines.Count; li++)
            {
                HeadingMatch m = MatchInLine(LineWords(page.Lines[li]), li, keyChars, minScore);
                if (m != null) list.Add(m);
            }
            return list;
        }

        /// <summary>
        /// 見出しを探す。
        /// 見本で見つかった位置を覚えていれば、その近くの行を選ぶ（備考欄の文章などに同じ言葉があっても引っかからない）。
        /// 位置が分からなければ、よく合う行を選び、同じ点数なら見出しが行の大部分を占める行（見出しだけの行）、さらに読み順で先の行を選ぶ。
        /// </summary>
        private static HeadingMatch FindHeading(OcrImageResult page, FormField field)
        {
            List<HeadingMatch> candidates = FindHeadingCandidates(page, field.Heading);
            if (candidates.Count == 0) return null;

            if (field.HasHeadingPosition)
            {
                double ex = field.HeadingX * page.ImageWidth, ey = field.HeadingY * page.ImageHeight;
                double allowed = Math.Max(page.ImageWidth, page.ImageHeight) * NearHeadingLimit;
                HeadingMatch best = null;
                double bestCost = double.MaxValue;
                foreach (HeadingMatch m in candidates)
                {
                    double cx = m.Anchor.X, cy = m.Anchor.Y;
                    double d = Math.Sqrt((cx - ex) * (cx - ex) + (cy - ey) * (cy - ey));
                    if (d > allowed) continue;
                    double cost = d / allowed + (1 - m.Score) * 2;
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        best = m;
                    }
                }
                return best;
            }

            return candidates
                .OrderByDescending(m => Math.Round(m.Score, 6))
                .ThenByDescending(m => m.Share >= 0.5 ? 1 : 0)
                .ThenBy(m => m.LineIndex)
                .First();
        }

        /// <summary>見出しを、覚えている位置からどこまで離れていても使うか（ページの長いほうの辺に対する割合）。</summary>
        private const double NearHeadingLimit = 0.15;

        /// <summary>見本のページで見出しを探し、その中心の位置（ページに対する割合）を返す。見つからなければ null。</summary>
        public static PointF? LocateHeading(OcrImageResult page, string heading)
        {
            if (page == null || page.ImageWidth <= 0 || page.ImageHeight <= 0) return null;
            HeadingMatch m = FindHeading(page, new FormField { Heading = heading });
            if (m == null) return null;
            return new PointF(m.Anchor.X / page.ImageWidth, m.Anchor.Y / page.ImageHeight);
        }

        /// <summary>
        /// ページ全体のずれを求める。位置を覚えている見出しを探し、見本の位置との差が一番多くの見出しでそろうずれを使う。
        /// </summary>
        public static PageAlignment Align(OcrImageResult page, IReadOnlyList<FormField> fields)
        {
            var anchors = fields
                .Where(f => f.UsesHeading && f.HasHeadingPosition && NormalizeHeading(f.Heading).Length > 0)
                .GroupBy(f => NormalizeHeading(f.Heading))
                .Select(g => g.First())
                .ToList();
            if (anchors.Count == 0) return PageAlignment.None;

            double maxSide = Math.Max(page.ImageWidth, page.ImageHeight);
            double tolerance = maxSide * 0.025;
            var offsets = new List<List<PointF>>();
            foreach (FormField f in anchors)
            {
                double ex = f.HeadingX * page.ImageWidth, ey = f.HeadingY * page.ImageHeight;
                offsets.Add(FindHeadingCandidates(page, f.Heading)
                    .Select(m => new PointF((float)(m.Anchor.X - ex), (float)(m.Anchor.Y - ey)))
                    .ToList());
            }

            PointF bestOffset = PointF.Empty;
            int bestSupport = 0;
            double bestLength = double.MaxValue;
            foreach (PointF o in offsets.SelectMany(x => x))
            {
                int support = offsets.Count(list => list.Any(p => Distance(p, o) <= tolerance));
                double length = Math.Sqrt(o.X * o.X + o.Y * o.Y);
                if (support > bestSupport || (support == bestSupport && length < bestLength))
                {
                    bestSupport = support;
                    bestOffset = o;
                    bestLength = length;
                }
            }

            if (bestSupport == 0)
            {
                return new PageAlignment { Total = anchors.Count };
            }

            // そろった見出しの組（見本の位置、このページの位置）
            var pairs = new List<(PointF Expected, PointF Found)>();
            for (int i = 0; i < anchors.Count; i++)
            {
                if (!offsets[i].Any(q => Distance(q, bestOffset) <= tolerance)) continue;
                PointF o = offsets[i].OrderBy(q => Distance(q, bestOffset)).First();
                var e = new PointF((float)(anchors[i].HeadingX * page.ImageWidth), (float)(anchors[i].HeadingY * page.ImageHeight));
                pairs.Add((e, new PointF(e.X + o.X, e.Y + o.Y)));
            }

            // ずれの中央値で、外れた見出し（右寄せの行など、値の長さで位置が変わるもの）を除く
            var median = new PointF(
                (float)MedianOf(pairs.Select(p => (double)(p.Found.X - p.Expected.X))),
                (float)MedianOf(pairs.Select(p => (double)(p.Found.Y - p.Expected.Y))));
            double tight = maxSide * 0.012;
            List<(PointF Expected, PointF Found)> inliers = pairs
                .Where(p => Distance(new PointF(p.Found.X - p.Expected.X, p.Found.Y - p.Expected.Y), median) <= tight)
                .ToList();
            if (inliers.Count == 0) inliers = pairs;

            // 見出しが1つしかそろわないのに大きくずれている場合は、別の場所の同じ言葉の可能性があるので使わない
            if (bestSupport == 1 && anchors.Count >= 2 && Math.Sqrt(median.X * median.X + median.Y * median.Y) > maxSide * 0.05)
            {
                return new PageAlignment { Total = anchors.Count, Matched = 1 };
            }

            var result = new PageAlignment
            {
                Dx = (float)inliers.Average(p => p.Found.X - p.Expected.X),
                Dy = (float)inliers.Average(p => p.Found.Y - p.Expected.Y),
                Total = anchors.Count,
                Matched = bestSupport,
            };

            // 3つ以上の見出しがそろい、十分に離れていれば、傾き（回転）も求める（最小二乗）
            if (inliers.Count >= 3)
            {
                double cex = inliers.Average(p => p.Expected.X), cey = inliers.Average(p => p.Expected.Y);
                double cfx = inliers.Average(p => p.Found.X), cfy = inliers.Average(p => p.Found.Y);
                double spread = inliers.Max(p => Math.Sqrt((p.Expected.X - cex) * (p.Expected.X - cex) + (p.Expected.Y - cey) * (p.Expected.Y - cey)));
                if (spread >= maxSide * 0.1)
                {
                    double cross = 0, dot = 0;
                    foreach (var p in inliers)
                    {
                        double ex = p.Expected.X - cex, ey = p.Expected.Y - cey;
                        double fx = p.Found.X - cfx, fy = p.Found.Y - cfy;
                        cross += ex * fy - ey * fx;
                        dot += ex * fx + ey * fy;
                    }
                    double angle = Math.Atan2(cross, dot);
                    if (Math.Abs(angle) <= MaxSkew)
                    {
                        result.Angle = angle;
                        result.CenterX = (float)cex;
                        result.CenterY = (float)cey;
                        result.Dx = (float)(cfx - cex);
                        result.Dy = (float)(cfy - cey);
                    }
                }
            }
            return result;
        }

        /// <summary>傾きとして認める最大の角度（約3度）。これより大きければ傾きは使わない。</summary>
        private const double MaxSkew = 3 * Math.PI / 180;

        private static double Distance(PointF a, PointF b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        /// <summary>ページのずれに合わせて、枠と見出しの位置をずらした項目を作る。</summary>
        public static List<FormField> ShiftFields(IReadOnlyList<FormField> fields, PageAlignment alignment, OcrImageResult page)
        {
            if (alignment == null || (alignment.Dx == 0 && alignment.Dy == 0 && alignment.Angle == 0) || page.ImageWidth <= 0 || page.ImageHeight <= 0)
            {
                return fields.ToList();
            }

            double w = page.ImageWidth, h = page.ImageHeight;
            var shifted = new List<FormField>(fields.Count);
            foreach (FormField f in fields)
            {
                FormField c = f.Clone();
                if (c.HasArea)
                {
                    // 枠の中心を動かし、大きさはそのまま
                    PointF center = alignment.Map(new PointF((float)((c.Left + c.Right) / 2 * w), (float)((c.Top + c.Bottom) / 2 * h)));
                    double hw = (c.Right - c.Left) / 2, hh = (c.Bottom - c.Top) / 2;
                    c.Left = center.X / w - hw; c.Right = center.X / w + hw;
                    c.Top = center.Y / h - hh; c.Bottom = center.Y / h + hh;
                }
                if (c.HasHeadingPosition)
                {
                    PointF p = alignment.Map(new PointF((float)(c.HeadingX * w), (float)(c.HeadingY * h)));
                    c.HeadingX = p.X / w;
                    c.HeadingY = p.Y / h;
                }
                shifted.Add(c);
            }
            return shifted;
        }

        /// <summary>見出しで指定した項目を読む。where には「見出しの右」などの場所の説明が入る。</summary>
        private static FieldResult ExtractByHeading(OcrImageResult page, FormField field, FieldLocate direction, out string where)
        {
            where = string.Empty;
            HeadingMatch m = FindHeading(page, field);
            if (m == null)
            {
                string why = field.HasHeadingPosition && FindHeadingCandidates(page, field.Heading).Count > 0
                    ? $"見出し「{field.Heading}」が、見本と同じあたりに見つかりません（ほかの場所に同じ言葉があります）"
                    : $"見出し「{field.Heading}」が見つかりません";
                return new FieldResult(string.Empty, true, why);
            }

            RectangleF hb = m.Bounds;
            double h = Math.Max(1, hb.Height);

            // 1. 同じ行の続き（「氏名：山田太郎」のように、見出しと値が1行になっている場合）
            if (direction == FieldLocate.HeadingAuto || direction == FieldLocate.HeadingRight)
            {
                int start = m.End;
                while (start < m.LineWords.Count && Separators.IndexOf(m.LineWords[start].Text.Normalize(NormalizationForm.FormKC)) >= 0)
                {
                    start++;
                }
                List<Word> rest = start < m.LineWords.Count ? m.LineWords.GetRange(start, m.LineWords.Count - start) : null;
                if (rest != null && StartsWithOtherHeading(rest, m))
                {
                    rest = null; // 見出しのすぐ後ろが別の項目の見出し：この項目は空欄
                }
                if (rest != null)
                {
                    rest = CutAtOtherHeading(rest, m);
                    where = "見出しと同じ行";
                    return MakeResult(Clean(JoinLine(rest), field.Kind), rest, string.Empty);
                }
            }

            // 2. 右の行
            if (direction == FieldLocate.HeadingAuto || direction == FieldLocate.HeadingRight)
            {
                List<Word> right = FindLineRight(page, m, hb, h, direction == FieldLocate.HeadingAuto ? h * 15 : double.MaxValue);
                if (IsOtherHeading(right, m)) right = null;
                if (right != null)
                {
                    right = CutAtOtherHeading(right, m);
                    if (right.Count == 0) right = null;
                }
                if (right != null)
                {
                    where = "見出しの右";
                    return MakeResult(Clean(JoinLine(right), field.Kind), right, string.Empty);
                }
            }

            // 3. 下の行
            if (direction == FieldLocate.HeadingAuto || direction == FieldLocate.HeadingBelow)
            {
                List<Word> below = FindLineBelow(page, m, hb, h);
                if (IsOtherHeading(below, m)) below = null;
                if (below != null)
                {
                    where = "見出しの下";
                    return MakeResult(Clean(JoinLine(below), field.Kind), below, string.Empty);
                }
            }

            return new FieldResult(string.Empty, true, $"見出し「{field.Heading}」の{DirectionName(direction).Replace("見出しの", string.Empty)}に文字が見つかりません", hb);
        }

        /// <summary>見出しと高さが重なり、見出しより右にある行のうち、一番近いもの。</summary>
        private static List<Word> FindLineRight(OcrImageResult page, HeadingMatch m, RectangleF hb, double h, double maxDistance)
        {
            List<Word> best = null;
            double bestDistance = double.MaxValue;
            for (int li = 0; li < page.Lines.Count; li++)
            {
                if (li == m.LineIndex) continue;
                RectangleF lb = page.Lines[li].Box.GetBounds();
                double overlap = Math.Min(lb.Bottom, hb.Bottom) - Math.Max(lb.Top, hb.Top);
                if (overlap < Math.Min(lb.Height, hb.Height) * 0.5) continue;
                if (lb.Left < hb.Right - h * 0.2) continue;
                double distance = lb.Left - hb.Right;
                if (distance > maxDistance) continue;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = LineWords(page.Lines[li]);
                }
            }
            return best;
        }

        /// <summary>見出しより下にあり、左右の位置が見出しと重なる（近い）行のうち、一番近いもの。</summary>
        private static List<Word> FindLineBelow(OcrImageResult page, HeadingMatch m, RectangleF hb, double h)
        {
            List<Word> best = null;
            double bestDistance = double.MaxValue;
            double bestOffset = double.MaxValue;
            for (int li = 0; li < page.Lines.Count; li++)
            {
                if (li == m.LineIndex) continue;
                RectangleF lb = page.Lines[li].Box.GetBounds();
                if (lb.Top < hb.Bottom - h * 0.2) continue;
                double distance = lb.Top - hb.Bottom;
                if (distance > h * 6) continue;
                bool overlaps = Math.Min(lb.Right, hb.Right) - Math.Max(lb.Left, hb.Left) > 0;
                bool nearLeft = Math.Abs(lb.Left - hb.Left) <= h * 2;
                if (!overlaps && !nearLeft) continue;
                double offset = Math.Abs(lb.Left - hb.Left);
                if (distance < bestDistance - 1e-6 || (Math.Abs(distance - bestDistance) <= 1e-6 && offset < bestOffset))
                {
                    bestDistance = distance;
                    bestOffset = offset;
                    best = LineWords(page.Lines[li]);
                }
            }
            return best;
        }

        private static RectangleF Union(List<Word> words)
        {
            RectangleF r = words[0].Bounds;
            foreach (Word w in words) r = RectangleF.Union(r, w.Bounds);
            return r;
        }

        private static int Levenshtein(IReadOnlyList<string> a, IReadOnlyList<string> b)
        {
            var d = new int[a.Count + 1, b.Count + 1];
            for (int i = 0; i <= a.Count; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Count; j++) d[0, j] = j;
            for (int i = 1; i <= a.Count; i++)
            {
                for (int j = 1; j <= b.Count; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                }
            }
            return d[a.Count, b.Count];
        }

        // ---------------- 枠で指定した項目 ----------------

        private static List<Word> WordsInside(List<Word> words, FormField field, int imageWidth, int imageHeight)
        {
            double left = field.Left * imageWidth;
            double right = field.Right * imageWidth;
            double top = field.Top * imageHeight;
            double bottom = field.Bottom * imageHeight;
            return words
                .Where(w => w.CenterX >= left && w.CenterX <= right && w.CenterY >= top && w.CenterY <= bottom)
                .ToList();
        }

        /// <summary>単語を行に分ける（上から下）。</summary>
        private static List<List<Word>> GroupIntoLines(List<Word> words)
        {
            var lines = new List<List<Word>>();
            if (words.Count == 0)
            {
                return lines;
            }

            double unit = Median(words.Select(w => (double)w.Bounds.Height));
            var centers = new List<double>();
            foreach (Word w in words.OrderBy(w => w.CenterY))
            {
                int index = -1;
                for (int i = lines.Count - 1; i >= 0; i--)
                {
                    if (Math.Abs(w.CenterY - centers[i]) <= unit * 0.5)
                    {
                        index = i;
                        break;
                    }
                }

                if (index < 0)
                {
                    lines.Add(new List<Word>());
                    centers.Add(w.CenterY);
                    index = lines.Count - 1;
                }

                lines[index].Add(w);
            }

            return lines;
        }

        /// <summary>
        /// 1行分の単語を左から順につなぐ。
        /// 英数字どうしの間に十分な隙間があるときだけ空白を入れる（日本語の文字の間には入れない）。
        /// </summary>
        private static string JoinLine(List<Word> words)
        {
            var sb = new StringBuilder();
            Word previous = null;
            foreach (Word w in words.OrderBy(w => w.Bounds.Left))
            {
                if (previous != null)
                {
                    double gap = w.Bounds.Left - previous.Bounds.Right;
                    double height = Math.Max(1, Math.Min(previous.Bounds.Height, w.Bounds.Height));
                    if (gap > height * 0.25 && EndsWithAsciiAlphanumeric(previous.Text) && StartsWithAsciiAlphanumeric(w.Text))
                    {
                        sb.Append(' ');
                    }
                }

                sb.Append(w.Text);
                previous = w;
            }

            return sb.ToString();
        }

        private static bool EndsWithAsciiAlphanumeric(string s) => s.Length > 0 && IsAsciiAlphanumeric(s[s.Length - 1]);

        private static bool StartsWithAsciiAlphanumeric(string s) => s.Length > 0 && IsAsciiAlphanumeric(s[0]);

        private static bool IsAsciiAlphanumeric(char c) => (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

        private static string Clean(string text, FieldKind kind)
        {
            text = (text ?? string.Empty).Trim();
            return kind == FieldKind.Checkbox ? text : FieldValidator.Normalize(text, kind);
        }

        /// <summary>
        /// 数字の項目を整える。
        /// 全角→半角、数字に見える英字（O, o, I, l, |）→数字、桁区切りのカンマと空白を除く。
        /// 数字の割合が少ない（文字が多い）ときは、英字の置き換えをしない。
        /// </summary>
        public static string NormalizeNumber(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            string s = text.Normalize(NormalizationForm.FormKC);
            int digits = s.Count(char.IsDigit);
            int letters = s.Count(c => char.IsLetter(c));
            bool mostlyDigits = digits > 0 && digits >= letters;

            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == ',' || c == ' ' || c == '　' || c == '、')
                {
                    continue;
                }

                if (mostlyDigits)
                {
                    if (c == 'O' || c == 'o' || c == '〇')
                    {
                        c = '0';
                    }
                    else if (c == 'I' || c == 'l' || c == '|')
                    {
                        c = '1';
                    }
                    else if ((c == 'ー' || c == '−' || c == '―' || c == '‐') && sb.Length == 0)
                    {
                        c = '-';
                    }
                }

                sb.Append(c);
            }

            return sb.ToString();
        }

        /// <summary>中央値（値がなければ 0）。</summary>
        private static double MedianOf(IEnumerable<double> values)
        {
            List<double> list = values.OrderBy(v => v).ToList();
            if (list.Count == 0) return 0;
            int n = list.Count;
            return n % 2 == 1 ? list[n / 2] : (list[n / 2 - 1] + list[n / 2]) / 2;
        }

        private static double Median(IEnumerable<double> values)
        {
            List<double> list = values.OrderBy(v => v).ToList();
            if (list.Count == 0)
            {
                return 1;
            }

            return Math.Max(1, list[list.Count / 2]);
        }
    }

    /// <summary>表をテキストにする（Excel への貼り付け用のタブ区切り、保存用の CSV）。</summary>
    public static class TableText
    {
        /// <summary>タブ区切り（Excel のセルに Ctrl + V で貼れる形）。</summary>
        public static string ToTsv(IReadOnlyList<string> header, IEnumerable<string[]> rows)
        {
            return Join(header, rows, '\t');
        }

        /// <summary>CSV（カンマ区切り）。</summary>
        public static string ToCsv(IReadOnlyList<string> header, IEnumerable<string[]> rows)
        {
            return Join(header, rows, ',');
        }

        private static string Join(IReadOnlyList<string> header, IEnumerable<string[]> rows, char separator)
        {
            var sb = new StringBuilder();
            if (header != null && header.Count > 0)
            {
                AppendRow(sb, header, separator);
            }

            foreach (string[] row in rows)
            {
                AppendRow(sb, row, separator);
            }

            return sb.ToString();
        }

        private static void AppendRow(StringBuilder sb, IReadOnlyList<string> cells, char separator)
        {
            for (int i = 0; i < cells.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(separator);
                }

                sb.Append(Quote(cells[i] ?? string.Empty, separator));
            }

            sb.Append("\r\n");
        }

        /// <summary>区切り文字・改行・ダブルクォートを含むセルは "…" で囲む。</summary>
        private static string Quote(string value, char separator)
        {
            bool needs = value.IndexOf(separator) >= 0 || value.IndexOf('"') >= 0 || value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0;
            return needs ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
        }
    }
}
