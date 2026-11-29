using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OcrApp.Common
{
    /// <summary>
    /// エクスプローラーの「名前順」に近い並べ方で比べる。
    /// 数字の部分は数の大きさで比べるので、「2.pdf」は「10.pdf」より前になる。
    /// 全角数字も数字として扱う。大文字・小文字、全角・半角の違いは無視する。
    /// </summary>
    public sealed class NaturalFileComparer : IComparer<string>
    {
        public static readonly NaturalFileComparer Instance = new NaturalFileComparer();

        private static readonly CompareInfo Japanese = CultureInfo.GetCultureInfo("ja-JP").CompareInfo;
        private const CompareOptions TextOptions = CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;

        public int Compare(string x, string y)
        {
            string a = Path.GetFileName(x ?? string.Empty);
            string b = Path.GetFileName(y ?? string.Empty);
            int i = 0;
            int j = 0;

            while (i < a.Length && j < b.Length)
            {
                if (IsDigit(a[i]) && IsDigit(b[j]))
                {
                    string numA = ReadNumber(a, ref i);
                    string numB = ReadNumber(b, ref j);
                    int byNumber = CompareNumbers(numA, numB);
                    if (byNumber != 0)
                    {
                        return byNumber;
                    }
                }
                else
                {
                    int startA = i;
                    int startB = j;
                    while (i < a.Length && !IsDigit(a[i])) i++;
                    while (j < b.Length && !IsDigit(b[j])) j++;
                    int byText = Japanese.Compare(a.Substring(startA, i - startA), b.Substring(startB, j - startB), TextOptions);
                    if (byText != 0)
                    {
                        return byText;
                    }
                }
            }

            int byLength = (a.Length - i).CompareTo(b.Length - j);
            return byLength != 0 ? byLength : string.CompareOrdinal(x, y);
        }

        private static bool IsDigit(char c) => (c >= '0' && c <= '9') || (c >= '０' && c <= '９');

        private static string ReadNumber(string s, ref int index)
        {
            int start = index;
            while (index < s.Length && IsDigit(s[index]))
            {
                index++;
            }

            // 全角数字を半角にし、先頭の 0 を取る
            var chars = new char[index - start];
            for (int k = 0; k < chars.Length; k++)
            {
                char c = s[start + k];
                chars[k] = c >= '０' && c <= '９' ? (char)('0' + (c - '０')) : c;
            }

            string number = new string(chars).TrimStart('0');
            return number.Length == 0 ? "0" : number;
        }

        private static int CompareNumbers(string a, string b)
        {
            int byLength = a.Length.CompareTo(b.Length);
            return byLength != 0 ? byLength : string.CompareOrdinal(a, b);
        }
    }
}
