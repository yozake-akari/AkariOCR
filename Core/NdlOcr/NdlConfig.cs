// NDLOCR-Lite の設定ファイル（config\ndl.yaml と config\NDLmoji.yaml）を読む。
// YAML 用のライブラリは使わず、この2ファイルの書き方に必要な分だけを読み取る。
// ファイルは読むだけで、書き換えない。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace OcrApp.NdlOcr
{
    public static class NdlConfig
    {
        /// <summary>
        /// ndl.yaml の names（0: text_block、1: line_main …）を読む。
        /// 戻り値の添字がクラス番号。
        /// </summary>
        public static string[] ReadClassNames(string path)
        {
            var map = new SortedDictionary<int, string>();
            bool inNames = false;
            foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = StripComment(raw);
                if (line.Trim().Length == 0) continue;

                bool indented = line.StartsWith(" ") || line.StartsWith("\t");
                if (!indented)
                {
                    inNames = line.Trim() == "names:";
                    continue;
                }
                if (!inNames) continue;

                string t = line.Trim();
                int colon = t.IndexOf(':');
                if (colon <= 0) continue;
                if (!int.TryParse(t.Substring(0, colon).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)) continue;
                string name = Unquote(t.Substring(colon + 1).Trim());
                map[index] = name;
            }

            if (map.Count == 0) throw new InvalidDataException($"{Path.GetFileName(path)} にクラス名（names）が見つかりません。");
            int max = 0;
            foreach (int k in map.Keys) max = Math.Max(max, k);
            var result = new string[max + 1];
            for (int i = 0; i <= max; i++) result[i] = map.TryGetValue(i, out string n) ? n : "";
            return result;
        }

        /// <summary>
        /// NDLmoji.yaml の model: → charset_train: の文字列を読み、1文字ずつのリストにする。
        /// Python の list(文字列) と同じく、サロゲートペアは1文字として扱う。
        /// </summary>
        public static List<string> ReadCharList(string path, string key = "charset_train")
        {
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].TrimStart();
                if (!t.StartsWith(key + ":", StringComparison.Ordinal)) continue;

                string rest = t.Substring(key.Length + 1).TrimStart();
                string value;
                if (rest.StartsWith("\"", StringComparison.Ordinal))
                {
                    value = ReadDoubleQuoted(lines, i, rest);
                }
                else if (rest.StartsWith("'", StringComparison.Ordinal))
                {
                    value = ReadSingleQuoted(lines, i, rest);
                }
                else
                {
                    value = rest;
                }
                return SplitCodePoints(value);
            }
            throw new InvalidDataException($"{Path.GetFileName(path)} に {key} が見つかりません。");
        }

        private static List<string> SplitCodePoints(string s)
        {
            var list = new List<string>(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    list.Add(s.Substring(i, 2));
                    i++;
                }
                else
                {
                    list.Add(s[i].ToString());
                }
            }
            return list;
        }

        /// <summary>YAML のダブルクォート文字列を読む（エスケープと、複数行にまたがる場合の折り返しに対応）。</summary>
        private static string ReadDoubleQuoted(string[] lines, int lineIndex, string firstRest)
        {
            var sb = new StringBuilder();
            string current = firstRest.Substring(1); // 先頭の " を除く
            int li = lineIndex;
            bool pendingFold = false;

            while (true)
            {
                int i = 0;
                if (pendingFold)
                {
                    current = current.TrimStart(' ', '\t');
                    if (current.Length == 0)
                    {
                        // 空行は改行1つになる
                        sb.Append('\n');
                        li++;
                        if (li >= lines.Length) throw new InvalidDataException("文字一覧の文字列が閉じられていません。");
                        current = lines[li];
                        continue;
                    }
                    sb.Append(' ');
                    pendingFold = false;
                }

                bool escapedLineBreak = false;
                while (i < current.Length)
                {
                    char c = current[i];
                    if (c == '"')
                    {
                        return sb.ToString();
                    }
                    if (c == '\\')
                    {
                        if (i + 1 >= current.Length)
                        {
                            escapedLineBreak = true; // 行末の \ は改行を無視する
                            break;
                        }
                        char e = current[i + 1];
                        i += 2;
                        switch (e)
                        {
                            case '0': sb.Append('\0'); break;
                            case 'a': sb.Append('\a'); break;
                            case 'b': sb.Append('\b'); break;
                            case 't': case '\t': sb.Append('\t'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'v': sb.Append('\v'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'r': sb.Append('\r'); break;
                            case 'e': sb.Append((char)0x001B); break;
                            case ' ': sb.Append(' '); break;
                            case '"': sb.Append('"'); break;
                            case '/': sb.Append('/'); break;
                            case '\\': sb.Append('\\'); break;
                            case 'N': sb.Append((char)0x0085); break;
                            case '_': sb.Append((char)0x00A0); break;
                            case 'L': sb.Append((char)0x2028); break;
                            case 'P': sb.Append((char)0x2029); break;
                            case 'x': sb.Append(ParseHex(current, ref i, 2)); break;
                            case 'u': sb.Append(ParseHex(current, ref i, 4)); break;
                            case 'U': sb.Append(ParseHex(current, ref i, 8)); break;
                            default:
                                throw new InvalidDataException($"文字一覧に読めないエスケープ \\{e} があります。");
                        }
                        continue;
                    }
                    sb.Append(c);
                    i++;
                }

                // 行が終わったのに " で閉じていない → 次の行に続く
                li++;
                if (li >= lines.Length) throw new InvalidDataException("文字一覧の文字列が閉じられていません。");
                if (!escapedLineBreak)
                {
                    // 行末の空白は捨て、改行は空白1つに折りたたむ
                    int trimmed = sb.Length;
                    while (trimmed > 0 && (sb[trimmed - 1] == ' ' || sb[trimmed - 1] == '\t')) trimmed--;
                    sb.Length = trimmed;
                    pendingFold = true;
                    current = lines[li];
                }
                else
                {
                    current = lines[li].TrimStart(' ', '\t');
                }
            }
        }

        private static string ParseHex(string s, ref int i, int digits)
        {
            if (i + digits > s.Length) throw new InvalidDataException("文字一覧の \\x・\\u・\\U の桁が足りません。");
            int code = int.Parse(s.Substring(i, digits), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            i += digits;
            return char.ConvertFromUtf32(code);
        }

        private static string ReadSingleQuoted(string[] lines, int lineIndex, string firstRest)
        {
            // シングルクォートでは '' が ' を表す。この形式は今の NDLmoji.yaml では使われていないが念のため対応
            var sb = new StringBuilder();
            string current = firstRest.Substring(1);
            int li = lineIndex;
            while (true)
            {
                for (int i = 0; i < current.Length; i++)
                {
                    if (current[i] == '\'')
                    {
                        if (i + 1 < current.Length && current[i + 1] == '\'') { sb.Append('\''); i++; continue; }
                        return sb.ToString();
                    }
                    sb.Append(current[i]);
                }
                li++;
                if (li >= lines.Length) throw new InvalidDataException("文字一覧の文字列が閉じられていません。");
                sb.Append(' ');
                current = lines[li].TrimStart(' ', '\t');
            }
        }

        private static string StripComment(string line)
        {
            // ndl.yaml 用の簡易版：クォートの外の # 以降を除く
            bool inSingle = false, inDouble = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '\'' && !inDouble) inSingle = !inSingle;
                else if (c == '"' && !inSingle) inDouble = !inDouble;
                else if (c == '#' && !inSingle && !inDouble && (i == 0 || line[i - 1] == ' ' || line[i - 1] == '\t'))
                {
                    return line.Substring(0, i);
                }
            }
            return line;
        }

        private static string Unquote(string s)
        {
            if (s.Length >= 2 && ((s[0] == '"' && s[s.Length - 1] == '"') || (s[0] == '\'' && s[s.Length - 1] == '\'')))
            {
                return s.Substring(1, s.Length - 2);
            }
            return s;
        }
    }
}
