using System;
using System.Collections.Generic;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace OcrApp.Pdf
{
    /// <summary>ページに元から入っている文字の量。</summary>
    public sealed class ExistingTextInfo
    {
        /// <summary>画面に描かれる文字の数（およそ）。</summary>
        public int VisibleGlyphs { get; internal set; }

        /// <summary>不可視文字（Text Rendering Mode 3 / 7）の数（およそ）。以前のOCRの可能性が高い。</summary>
        public int InvisibleGlyphs { get; internal set; }

        public int TotalGlyphs => VisibleGlyphs + InvisibleGlyphs;

        /// <summary>解析できなかった場合の理由（解析できれば null）。</summary>
        public string Error { get; internal set; }
    }

    /// <summary>
    /// ページの描画命令を読み、元から入っている文字の数を数える。
    /// 文字の内容は取り出さず、「何文字分の描画命令があるか」と「不可視かどうか」だけを調べる。
    ///
    /// ・Tj / TJ / ' / " の文字列のバイト数から文字数を見積もる（2バイト文字のフォントは2で割る）
    /// ・Tr（文字の描画方法）が 3 または 7 の間の文字は「不可視」として数える
    /// ・フォームXObject（ページ内の部品）の中も、5段階まで調べる
    /// </summary>
    public static class ExistingTextAnalyzer
    {
        private const int MaxFormDepth = 5;

        public static ExistingTextInfo Analyze(PdfPage page)
        {
            var info = new ExistingTextInfo();
            try
            {
                byte[] content = ReadPageContent(page);
                var scanner = new Scanner(info);
                scanner.Run(content, page.Resources, 0, 0);
            }
            catch (Exception ex)
            {
                // 解析できない場合は「文字なし」として扱い、OCR文字を追加する側に倒す
                info.Error = ex.GetType().Name + "：" + ex.Message;
            }

            return info;
        }

        private static byte[] ReadPageContent(PdfPage page)
        {
            var bytes = new List<byte>();
            foreach (PdfItem item in page.Contents.Elements)
            {
                PdfDictionary stream = Resolve(item);
                if (stream?.Stream == null)
                {
                    continue;
                }

                bytes.AddRange(stream.Stream.UnfilteredValue);
                bytes.Add((byte)'\n');
            }

            return bytes.ToArray();
        }

        private static PdfDictionary Resolve(PdfItem item)
        {
            if (item is PdfReference reference)
            {
                return reference.Value as PdfDictionary;
            }

            return item as PdfDictionary;
        }

        // ------------------------------------------------------------

        private enum TokenKind
        {
            Number,
            Name,
            String,
            Array,
            Other,
        }

        private sealed class Token
        {
            public TokenKind Kind;
            public double Number;
            public string Name;
            public int ByteLength;
            public List<Token> Items;
        }

        private sealed class Scanner
        {
            private readonly ExistingTextInfo _info;

            public Scanner(ExistingTextInfo info)
            {
                _info = info;
            }

            public void Run(byte[] data, PdfDictionary resources, int depth, int initialRenderMode)
            {
                var operands = new List<Token>();
                var renderModeStack = new Stack<int>();
                int renderMode = initialRenderMode;
                int bytesPerGlyph = 1;
                int pos = 0;

                while (true)
                {
                    Token token = NextToken(data, ref pos, out string op);
                    if (token == null && op == null)
                    {
                        break;
                    }

                    if (token != null)
                    {
                        operands.Add(token);
                        continue;
                    }

                    switch (op)
                    {
                        case "q":
                            renderModeStack.Push(renderMode);
                            break;
                        case "Q":
                            if (renderModeStack.Count > 0)
                            {
                                renderMode = renderModeStack.Pop();
                            }

                            break;
                        case "Tr":
                            if (operands.Count >= 1 && operands[operands.Count - 1].Kind == TokenKind.Number)
                            {
                                renderMode = (int)operands[operands.Count - 1].Number;
                            }

                            break;
                        case "Tf":
                            if (operands.Count >= 2 && operands[operands.Count - 2].Kind == TokenKind.Name)
                            {
                                bytesPerGlyph = IsTwoByteFont(resources, operands[operands.Count - 2].Name) ? 2 : 1;
                            }

                            break;
                        case "Tj":
                        case "'":
                        case "\"":
                            if (operands.Count >= 1 && operands[operands.Count - 1].Kind == TokenKind.String)
                            {
                                AddGlyphs(operands[operands.Count - 1].ByteLength / bytesPerGlyph, renderMode);
                            }

                            break;
                        case "TJ":
                            if (operands.Count >= 1 && operands[operands.Count - 1].Kind == TokenKind.Array)
                            {
                                int total = 0;
                                foreach (Token item in operands[operands.Count - 1].Items)
                                {
                                    if (item.Kind == TokenKind.String)
                                    {
                                        total += item.ByteLength;
                                    }
                                }

                                AddGlyphs(total / bytesPerGlyph, renderMode);
                            }

                            break;
                        case "Do":
                            if (depth < MaxFormDepth && operands.Count >= 1 && operands[operands.Count - 1].Kind == TokenKind.Name)
                            {
                                RunForm(resources, operands[operands.Count - 1].Name, depth, renderMode);
                            }

                            break;
                        case "BI":
                            SkipInlineImage(data, ref pos);
                            break;
                    }

                    operands.Clear();
                }
            }

            private void AddGlyphs(int count, int renderMode)
            {
                if (count <= 0)
                {
                    return;
                }

                if (renderMode == 3 || renderMode == 7)
                {
                    _info.InvisibleGlyphs += count;
                }
                else
                {
                    _info.VisibleGlyphs += count;
                }
            }

            private void RunForm(PdfDictionary resources, string name, int depth, int renderMode)
            {
                PdfDictionary xobjects = Resolve(resources?.Elements["/XObject"]);
                PdfDictionary form = Resolve(xobjects?.Elements["/" + name]);
                if (form?.Stream == null || form.Elements.GetName("/Subtype") != "/Form")
                {
                    return;
                }

                PdfDictionary formResources = Resolve(form.Elements["/Resources"]) ?? resources;
                Run(form.Stream.UnfilteredValue, formResources, depth + 1, renderMode);
            }

            private static bool IsTwoByteFont(PdfDictionary resources, string name)
            {
                PdfDictionary fonts = Resolve(resources?.Elements["/Font"]);
                PdfDictionary font = Resolve(fonts?.Elements["/" + name]);
                return font != null && font.Elements.GetName("/Subtype") == "/Type0";
            }
        }

        // ------------------------------------------------------------
        // 字句解析（PDFの描画命令の最小限の読み取り）
        // ------------------------------------------------------------

        private static bool IsWhite(byte b) => b == 0 || b == 9 || b == 10 || b == 12 || b == 13 || b == 32;

        private static bool IsDelimiter(byte b) =>
            b == '(' || b == ')' || b == '<' || b == '>' || b == '[' || b == ']' || b == '{' || b == '}' || b == '/' || b == '%';

        /// <summary>次の値を返す。命令（演算子）の場合は null を返して op に名前を入れる。終端では両方 null。</summary>
        private static Token NextToken(byte[] d, ref int pos, out string op)
        {
            op = null;
            while (true)
            {
                while (pos < d.Length && IsWhite(d[pos]))
                {
                    pos++;
                }

                if (pos >= d.Length)
                {
                    return null;
                }

                if (d[pos] == '%')
                {
                    while (pos < d.Length && d[pos] != 10 && d[pos] != 13)
                    {
                        pos++;
                    }

                    continue;
                }

                break;
            }

            byte c = d[pos];

            if (c == '(')
            {
                return new Token { Kind = TokenKind.String, ByteLength = ReadLiteralString(d, ref pos) };
            }

            if (c == '<')
            {
                if (pos + 1 < d.Length && d[pos + 1] == '<')
                {
                    pos += 2;     // 辞書の開始。中身はそのまま値として読み進める
                    return new Token { Kind = TokenKind.Other };
                }

                return new Token { Kind = TokenKind.String, ByteLength = ReadHexString(d, ref pos) };
            }

            if (c == '>')
            {
                pos += (pos + 1 < d.Length && d[pos + 1] == '>') ? 2 : 1;
                return new Token { Kind = TokenKind.Other };
            }

            if (c == '[')
            {
                pos++;
                var items = new List<Token>();
                while (true)
                {
                    while (pos < d.Length && IsWhite(d[pos]))
                    {
                        pos++;
                    }

                    if (pos >= d.Length)
                    {
                        break;
                    }

                    if (d[pos] == ']')
                    {
                        pos++;
                        break;
                    }

                    Token item = NextToken(d, ref pos, out string innerOp);
                    if (item != null)
                    {
                        items.Add(item);
                    }
                    else if (innerOp == null)
                    {
                        break;
                    }
                }

                return new Token { Kind = TokenKind.Array, Items = items };
            }

            if (c == ']' || c == '{' || c == '}' || c == ')')
            {
                pos++;
                return new Token { Kind = TokenKind.Other };
            }

            if (c == '/')
            {
                pos++;
                int start = pos;
                while (pos < d.Length && !IsWhite(d[pos]) && !IsDelimiter(d[pos]))
                {
                    pos++;
                }

                return new Token { Kind = TokenKind.Name, Name = Encoding.ASCII.GetString(d, start, pos - start) };
            }

            // 数値・キーワード・命令
            int wordStart = pos;
            while (pos < d.Length && !IsWhite(d[pos]) && !IsDelimiter(d[pos]))
            {
                pos++;
            }

            if (pos == wordStart)
            {
                pos++;
                return new Token { Kind = TokenKind.Other };
            }

            string word = Encoding.ASCII.GetString(d, wordStart, pos - wordStart);
            if (double.TryParse(word, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double number))
            {
                return new Token { Kind = TokenKind.Number, Number = number };
            }

            if (word == "true" || word == "false" || word == "null")
            {
                return new Token { Kind = TokenKind.Other };
            }

            op = word;
            return null;
        }

        /// <summary>( … ) の文字列を読み、中身のバイト数を返す。</summary>
        private static int ReadLiteralString(byte[] d, ref int pos)
        {
            pos++; // (
            int depth = 1;
            int length = 0;
            while (pos < d.Length && depth > 0)
            {
                byte b = d[pos++];
                if (b == '\\')
                {
                    if (pos >= d.Length)
                    {
                        break;
                    }

                    byte e = d[pos];
                    if (e >= '0' && e <= '7')
                    {
                        int digits = 0;
                        while (digits < 3 && pos < d.Length && d[pos] >= '0' && d[pos] <= '7')
                        {
                            pos++;
                            digits++;
                        }

                        length++;
                    }
                    else if (e == 13 || e == 10)
                    {
                        // 行末の \ は改行を無視する
                        pos++;
                        if (e == 13 && pos < d.Length && d[pos] == 10)
                        {
                            pos++;
                        }
                    }
                    else
                    {
                        pos++;
                        length++;
                    }
                }
                else if (b == '(')
                {
                    depth++;
                    length++;
                }
                else if (b == ')')
                {
                    depth--;
                    if (depth > 0)
                    {
                        length++;
                    }
                }
                else
                {
                    length++;
                }
            }

            return length;
        }

        /// <summary>&lt; … &gt; の16進文字列を読み、中身のバイト数を返す。</summary>
        private static int ReadHexString(byte[] d, ref int pos)
        {
            pos++; // <
            int digits = 0;
            while (pos < d.Length && d[pos] != '>')
            {
                byte b = d[pos++];
                if ((b >= '0' && b <= '9') || (b >= 'a' && b <= 'f') || (b >= 'A' && b <= 'F'))
                {
                    digits++;
                }
            }

            if (pos < d.Length)
            {
                pos++; // >
            }

            return (digits + 1) / 2;
        }

        /// <summary>BI … ID （画像データ） EI を読み飛ばす。</summary>
        private static void SkipInlineImage(byte[] d, ref int pos)
        {
            // ID を探す
            while (pos + 1 < d.Length)
            {
                if (d[pos] == 'I' && d[pos + 1] == 'D' && (pos == 0 || IsWhite(d[pos - 1]))
                    && (pos + 2 >= d.Length || IsWhite(d[pos + 2])))
                {
                    pos += 3;
                    break;
                }

                pos++;
            }

            // 空白 + EI + 空白（または終端）を探す
            while (pos + 2 < d.Length)
            {
                if (IsWhite(d[pos]) && d[pos + 1] == 'E' && d[pos + 2] == 'I'
                    && (pos + 3 >= d.Length || IsWhite(d[pos + 3])))
                {
                    pos += 3;
                    return;
                }

                pos++;
            }

            pos = d.Length;
        }
    }
}
