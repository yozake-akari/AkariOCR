using System;
using System.Collections.Generic;
using System.Drawing;

namespace OcrApp.Forms
{
    /// <summary>抜き出し方。</summary>
    public enum FormMode
    {
        /// <summary>帳票：1ページを結果の1行にする。項目ごとの枠の中の文字が1つのセルになる。</summary>
        PerPage,

        /// <summary>一覧表：表の1行を結果の1行にする。項目ごとの枠は表の「列」の範囲を表す。</summary>
        Table,
    }

    /// <summary>項目の種類。種類に合わせて文字を整え、形が合わなければ「要確認」にする。</summary>
    public enum FieldKind
    {
        /// <summary>文字：読み取った文字をそのまま使う。</summary>
        Text,

        /// <summary>数字：全角を半角にし、O→0 などの読み違いを直し、桁区切りのカンマを取る。</summary>
        Number,

        /// <summary>日付：西暦の「yyyy/MM/dd」に整える（和暦も西暦にする）。</summary>
        Date,

        /// <summary>郵便番号：「123-4567」に整える。</summary>
        PostalCode,

        /// <summary>電話番号：半角にし、桁数を確かめる。</summary>
        Phone,

        /// <summary>メールアドレス：半角にし、形を確かめる。</summary>
        Email,

        /// <summary>チェックボックス：枠の中が塗られているか（印があるか）を「はい／いいえ」で返す。枠で指定したときだけ使える。</summary>
        Checkbox,
    }

    /// <summary>項目の場所の決め方。</summary>
    public enum FieldLocate
    {
        /// <summary>枠：ページ上の決まった範囲（左・上・右・下の割合）の文字を読む。</summary>
        Area,

        /// <summary>見出しの右：見出しの文字を探し、その右にある文字を読む。</summary>
        HeadingRight,

        /// <summary>見出しの下：見出しの文字を探し、その下にある文字を読む。</summary>
        HeadingBelow,

        /// <summary>見出しの近く：同じ行の続き → 右 → 下 の順に探す。</summary>
        HeadingAuto,
    }

    /// <summary>
    /// 読み取る項目。
    /// 枠で指定するときは、位置をページ全体に対する割合（0～1）で持つ。
    /// こうしておくと、解像度やページの大きさが少し違っても同じ枠が使える。
    /// 見出しで指定するときは、見出しの文字と方向を持つので、帳票の位置が多少ずれても読める。
    /// 見本のページで見出しが見つかった位置も覚えておき、同じ文字が複数あるときは元の位置に近いほうを使う。
    /// </summary>
    public sealed class FormField
    {
        public string Name { get; set; } = string.Empty;
        public double Left { get; set; }
        public double Top { get; set; }
        public double Right { get; set; }
        public double Bottom { get; set; }
        public FieldKind Kind { get; set; } = FieldKind.Text;

        /// <summary>場所の決め方（初期値：枠）。以前のテンプレートは枠として読み込まれる。</summary>
        public FieldLocate Locate { get; set; } = FieldLocate.Area;

        /// <summary>見出しで指定するときの、見出しの文字（例：「氏名」）。</summary>
        public string Heading { get; set; } = string.Empty;

        /// <summary>必須の項目か（空欄なら「要確認」にする）。</summary>
        public bool Required { get; set; }

        /// <summary>見本のページで見出しが見つかった位置（中心、ページに対する割合）。分からなければ -1。</summary>
        public double HeadingX { get; set; } = -1;

        /// <summary>見本のページで見出しが見つかった位置（中心、ページに対する割合）。分からなければ -1。</summary>
        public double HeadingY { get; set; } = -1;

        public bool HasHeadingPosition => HeadingX >= 0 && HeadingY >= 0;

        public bool HasArea => Right - Left > 0.001 && Bottom - Top > 0.001;

        public bool UsesHeading => Locate != FieldLocate.Area;

        /// <summary>読み取りに使える設定になっているか。</summary>
        public bool IsUsable => UsesHeading ? !string.IsNullOrWhiteSpace(Heading) : HasArea;

        public FormField Clone()
        {
            return new FormField
            {
                Name = Name, Left = Left, Top = Top, Right = Right, Bottom = Bottom, Kind = Kind,
                Locate = Locate, Heading = Heading, Required = Required, HeadingX = HeadingX, HeadingY = HeadingY,
            };
        }

        /// <summary>左右・上下が逆なら入れ替え、0～1 の範囲に収める。</summary>
        public void Normalize()
        {
            double l = Clamp(Math.Min(Left, Right));
            double r = Clamp(Math.Max(Left, Right));
            double t = Clamp(Math.Min(Top, Bottom));
            double b = Clamp(Math.Max(Top, Bottom));
            Left = l;
            Right = r;
            Top = t;
            Bottom = b;
        }

        private static double Clamp(double v) => Math.Max(0, Math.Min(1, v));
    }

    /// <summary>名前を付けて保存する、抜き出しの設定一式。</summary>
    public sealed class FormTemplate
    {
        public string Name { get; set; } = string.Empty;
        public FormMode Mode { get; set; } = FormMode.PerPage;

        /// <summary>結果の先頭に「ファイル」「ページ」の列を付けるか。</summary>
        public bool IncludeSource { get; set; } = true;

        public List<FormField> Fields { get; set; } = new List<FormField>();

        /// <summary>見本のページが縦書き中心だったか（向きの確認に使う。横書きの帳票なら false）。</summary>
        public bool SampleVertical { get; set; }
    }

    /// <summary>
    /// ページ全体のずれ。見出しの位置を見本と比べて求め、枠の項目も同じだけずらして読む。
    /// </summary>
    public sealed class PageAlignment
    {
        public static readonly PageAlignment None = new PageAlignment();

        /// <summary>見本と比べたずれ（ピクセル。右・下が正）。</summary>
        public float Dx { get; set; }
        public float Dy { get; set; }

        /// <summary>見本と比べた傾き（ラジアン。時計回りが正）。CenterX・CenterY を中心に回す。</summary>
        public double Angle { get; set; }
        public float CenterX { get; set; }
        public float CenterY { get; set; }

        /// <summary>見本のページ上の点（ピクセル）を、このページ上の点に移す。</summary>
        public PointF Map(PointF p)
        {
            if (Angle == 0)
            {
                return new PointF(p.X + Dx, p.Y + Dy);
            }

            double cos = Math.Cos(Angle), sin = Math.Sin(Angle);
            double x = p.X - CenterX, y = p.Y - CenterY;
            return new PointF(
                (float)(x * cos - y * sin + CenterX + Dx),
                (float)(x * sin + y * cos + CenterY + Dy));
        }

        /// <summary>位置を覚えている見出しの数。</summary>
        public int Total { get; set; }

        /// <summary>そのうち、同じずれで見つかった見出しの数。</summary>
        public int Matched { get; set; }

        /// <summary>見出しの見つかり具合（0〜1）。位置を覚えている見出しがなければ -1。</summary>
        public double Quality => Total == 0 ? -1 : (double)Matched / Total;
    }

    /// <summary>確信度が低かった1文字と、その候補。</summary>
    public sealed class SuspectChar
    {
        public SuspectChar(string text, string candidate, int ordinal)
        {
            Text = text ?? string.Empty;
            Candidate = candidate ?? string.Empty;
            Ordinal = ordinal;
        }

        /// <summary>読み取った文字。</summary>
        public string Text { get; }

        /// <summary>2番目に可能性が高かった文字（ない場合は空）。</summary>
        public string Candidate { get; }

        /// <summary>同じ文字のうち何番目か（0から）。候補に置き換えるときの位置の目安。</summary>
        public int Ordinal { get; }
    }

    /// <summary>1つの項目の読み取り結果。</summary>
    public sealed class FieldResult
    {
        public static readonly FieldResult Empty = new FieldResult(string.Empty, false, string.Empty);

        public FieldResult(string text, bool needsReview, string note)
            : this(text, needsReview, note, RectangleF.Empty, null)
        {
        }

        public FieldResult(string text, bool needsReview, string note, RectangleF bounds, IReadOnlyList<SuspectChar> suspects = null)
        {
            Text = text ?? string.Empty;
            NeedsReview = needsReview;
            Note = note ?? string.Empty;
            Bounds = bounds;
            Suspects = suspects ?? new List<SuspectChar>();
        }

        /// <summary>確信度が低かった文字と候補（確認・修正画面の「候補を使う」で使う）。</summary>
        public IReadOnlyList<SuspectChar> Suspects { get; }

        /// <summary>要確認の印と説明を足した結果を作る。</summary>
        public FieldResult WithIssue(string issue)
        {
            string note = Note.Length > 0 ? Note + "。" + issue : issue;
            return new FieldResult(Text, true, note, Bounds, Suspects);
        }

        /// <summary>文字を差し替えた結果を作る。</summary>
        public FieldResult WithText(string text) => new FieldResult(text, NeedsReview, Note, Bounds, Suspects);

        public string Text { get; }

        /// <summary>確信度が低い文字を含むなど、確認したほうがよいか。</summary>
        public bool NeedsReview { get; }

        /// <summary>確認が必要な理由や、見出しが見つからなかったことなどの説明。</summary>
        public string Note { get; }

        /// <summary>ページ画像上の位置（ピクセル）。確認画面で元の画像を切り抜いて見せるのに使う。分からなければ空。</summary>
        public RectangleF Bounds { get; }
    }
}
