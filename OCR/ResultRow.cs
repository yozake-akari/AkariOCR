using System.Collections.Generic;
using System.Linq;
using OcrApp.Forms;

namespace OcrApp
{
    /// <summary>
    /// 帳票の抜き出し結果の1行。
    /// 表に表示するセルの文字のほか、確認・修正画面で使う情報（元のファイル、ページ、項目ごとの位置と要確認の理由）を持つ。
    /// </summary>
    internal sealed class ResultRow
    {
        /// <summary>元のファイル（フルパス）。</summary>
        public string FilePath;

        /// <summary>ページ番号（1から）。画像ファイルは1。</summary>
        public int Page;

        /// <summary>先頭の「ファイル」「ページ」の列の数（付けないときは0）。</summary>
        public int SourceColumns;

        /// <summary>表のセルの文字（先頭の列を含む）。確認・修正画面や表で直すと変わる。</summary>
        public string[] Cells;

        /// <summary>項目ごとの読み取り結果（先頭の列を含まない）。</summary>
        public FieldResult[] Results;

        /// <summary>項目名（先頭の列を含まない）。</summary>
        public string[] FieldNames;

        /// <summary>項目の設定（種類や必須。確認・修正画面で直した文字を確かめるのに使う）。</summary>
        public FormField[] Fields;

        /// <summary>ページを何度回して読んだか（確認・修正画面で元の画像を同じ向きにして見せるため）。</summary>
        public int Rotation;

        /// <summary>セルごとの「要確認」の印（先頭の列を含む）。確認・修正画面で確定すると外れる。</summary>
        public bool[] Review;

        /// <summary>「要確認」の列に表示する説明。</summary>
        public string ReviewNote => string.Join("／", Enumerable.Range(0, Results.Length)
            .Where(i => Review[SourceColumns + i])
            .Select(i => Results[i].Note.Length > 0 ? $"{FieldNames[i]}：{Results[i].Note}" : FieldNames[i]));

        public bool HasReview => Review.Any(r => r);

        /// <summary>項目 i の今の文字。</summary>
        public string Value(int field) => Cells[SourceColumns + field];

        /// <summary>項目 i を確定する（文字を直し、要確認の印を外す）。</summary>
        public void Confirm(int field, string text)
        {
            Cells[SourceColumns + field] = text ?? string.Empty;
            Review[SourceColumns + field] = false;
        }

        public static IEnumerable<(int Row, int Field)> ReviewItems(IReadOnlyList<ResultRow> rows, bool onlyReview)
        {
            for (int r = 0; r < rows.Count; r++)
            {
                for (int f = 0; f < rows[r].Results.Length; f++)
                {
                    if (!onlyReview || rows[r].Review[rows[r].SourceColumns + f])
                    {
                        yield return (r, f);
                    }
                }
            }
        }
    }
}
