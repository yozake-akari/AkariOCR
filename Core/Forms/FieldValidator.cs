using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OcrApp.Forms
{
    /// <summary>
    /// 項目の種類に合わせて文字を整え、形が合わないときは理由を返す（入力チェック）。
    /// 整えた結果は読み取り結果として使い、確認・修正画面で直した文字の確認にも使う。
    /// </summary>
    public static class FieldValidator
    {
        /// <summary>種類に合わせて文字を整える。</summary>
        public static string Normalize(string text, FieldKind kind)
        {
            text = (text ?? string.Empty).Trim();
            switch (kind)
            {
                case FieldKind.Number:
                    return RemoveUnit(FormExtractor.NormalizeNumber(text));
                case FieldKind.Date:
                    return TryParseDate(text, out DateTime d) ? d.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) : text;
                case FieldKind.PostalCode:
                    {
                        string digits = DigitsOf(FormExtractor.NormalizeNumber(text.Replace("〒", string.Empty)));
                        return digits.Length == 7 ? digits.Substring(0, 3) + "-" + digits.Substring(3) : text.Normalize(NormalizationForm.FormKC);
                    }
                case FieldKind.Phone:
                    return RemoveSpaces(text.Normalize(NormalizationForm.FormKC)).Replace('ー', '-').Replace('−', '-').Replace('―', '-').Replace('‐', '-');
                case FieldKind.Email:
                    return RemoveSpaces(text.Normalize(NormalizationForm.FormKC));
                default:
                    return text;
            }
        }

        /// <summary>形が合っているか確かめる。合っていなければ理由、合っていれば null。</summary>
        public static string Check(string text, FieldKind kind, bool required)
        {
            text = text ?? string.Empty;
            if (text.Length == 0)
            {
                return required ? "必須の項目が空欄です" : null;
            }

            switch (kind)
            {
                case FieldKind.Number:
                    return Regex.IsMatch(text, @"^[-+]?\d+(\.\d+)?$") ? null : "数字として読めません";
                case FieldKind.Date:
                    return TryParseDate(text, out _) ? null : "日付として読めません";
                case FieldKind.PostalCode:
                    return Regex.IsMatch(text, @"^\d{3}-\d{4}$") ? null : "郵便番号の形（7けた）になっていません";
                case FieldKind.Phone:
                    {
                        if (!Regex.IsMatch(text, @"^[\d\-()+]+$")) return "電話番号に数字以外の文字があります";
                        int n = DigitsOf(text).Length;
                        return n >= 10 && n <= 11 ? null : $"電話番号の桁数が{n}けたです（通常は10〜11けた）";
                    }
                case FieldKind.Email:
                    return Regex.IsMatch(text, @"^[^@\s]+@[^@\s]+\.[^@\s]+$") ? null : "メールアドレスの形になっていません";
                default:
                    return null;
            }
        }

        /// <summary>数字の後ろの単位（円、口、個、人、% など）を取る。「12500円」→「12500」。単位以外が残るならそのまま。</summary>
        private static string RemoveUnit(string s)
        {
            Match m = Regex.Match(s ?? string.Empty, @"^([-+]?\d+(?:\.\d+)?)(?:円|口|個|件|人|名|枚|本|冊|台|回|歳|才|点|%|円也)$");
            return m.Success ? m.Groups[1].Value : s;
        }

        private static string DigitsOf(string s) => new string(s.Where(c => c >= '0' && c <= '9').ToArray());

        private static string RemoveSpaces(string s) => new string(s.Where(c => !char.IsWhiteSpace(c)).ToArray());

        /// <summary>
        /// 日付を読む。次の書き方に対応する。
        /// 2024/4/1、2024-04-01、2024.4.1、2024年4月1日、令和6年4月1日、令和元年5月1日、R6.4.1、H31/4/30 など。
        /// </summary>
        public static bool TryParseDate(string text, out DateTime date)
        {
            date = default(DateTime);
            string s = RemoveSpaces((text ?? string.Empty).Normalize(NormalizationForm.FormKC));
            if (s.Length == 0) return false;
            s = s.Replace("元年", "1年");
            // 曜日の部分（「(月)」など）は無視する
            s = Regex.Replace(s, @"[(（][月火水木金土日][)）]", string.Empty);

            Match m = Regex.Match(s, @"^(?<era>令和|平成|昭和|大正|[RHSTrhst])?(?<y>\d{1,4})[年/\-.](?<m>\d{1,2})[月/\-.](?<d>\d{1,2})日?$");
            if (!m.Success) return false;

            int year = int.Parse(m.Groups["y"].Value, CultureInfo.InvariantCulture);
            int month = int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture);
            int day = int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture);
            string era = m.Groups["era"].Value.ToUpperInvariant();
            switch (era)
            {
                case "令和": case "R": year += 2018; break;
                case "平成": case "H": year += 1988; break;
                case "昭和": case "S": year += 1925; break;
                case "大正": case "T": year += 1911; break;
                default:
                    if (year < 100) return false; // 2けたの西暦は、どの世紀か分からないので読まない
                    break;
            }

            if (year < 1868 || year > 2200 || month < 1 || month > 12) return false;
            if (day < 1 || day > DateTime.DaysInMonth(year, month)) return false;
            date = new DateTime(year, month, day);
            return true;
        }
    }
}
