using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;

namespace OcrApp.Output
{
    /// <summary>DAISY に書き出す1ページ分の本文（段落の並び）。</summary>
    public sealed class DaisyPage
    {
        public DaisyPage(int number, IReadOnlyList<string> paragraphs, string note = null)
        {
            Number = number;
            Paragraphs = paragraphs ?? Array.Empty<string>();
            Note = note;
        }

        /// <summary>PDFのページ番号（1から）。</summary>
        public int Number { get; }

        /// <summary>段落ごとの本文。</summary>
        public IReadOnlyList<string> Paragraphs { get; }

        /// <summary>読み取れなかったページなどの説明（なければ null）。</summary>
        public string Note { get; }
    }

    /// <summary>
    /// テキストだけの DAISY 2.02 図書（音声なし、本文あり：ncc:multimediaType = textNcc）を書き出す。
    ///
    /// 作るファイル（指定したフォルダーの中に新しく作る。既にあるファイルは上書きしない）：
    ///   ncc.html     … 目次（書名と、ページ番号の一覧）。DAISY の再生ソフトはこれを開く
    ///   content.html … 本文（XHTML 1.0）。ページの区切りと段落
    ///   content.smil … 目次・本文の対応（音声はないので text だけ）
    ///
    /// 仕様：DAISY 2.02 Specification（DAISY Consortium, 2001）
    ///   ・NCC の body の最初は class="title" の h1。ページは class="page-normal" の span
    ///   ・NCC の各要素は id を持ち、SMIL の par を指すリンクを含む
    ///   ・SMIL は main の seq（dur 付き）の下に par。各 par は text を1つ持つ。最初の text は見出しを指す
    /// ファイルを作る以外のこと（削除や通信）はしない。
    /// </summary>
    public static class DaisyWriter
    {
        private const string SmilName = "content.smil";
        private const string ContentName = "content.html";

        /// <summary>DAISY 図書を書き出す。folder は新しく作る（既にあれば「_2」などを付けた名前にする）。作ったフォルダーを返す。</summary>
        public static string Write(string parentDirectory, string folderBaseName, string title, IReadOnlyList<DaisyPage> pages)
        {
            string folder = Path.Combine(parentDirectory, folderBaseName);
            for (int i = 2; Directory.Exists(folder) || File.Exists(folder); i++)
            {
                folder = Path.Combine(parentDirectory, $"{folderBaseName}_{i}");
            }
            Directory.CreateDirectory(folder);

            string identifier = "AkariOCR-" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            string date = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            // 本文・SMIL・目次を同時に組み立てる（id は3つのファイルで対応させる）
            var content = new StringBuilder();
            var smil = new StringBuilder();
            var ncc = new StringBuilder();
            int parCount = 0;

            string AddPar(string contentId)
            {
                parCount++;
                string parId = "par" + parCount.ToString(CultureInfo.InvariantCulture);
                smil.Append("      <par endsync=\"last\" id=\"").Append(parId).Append("\">\n")
                    .Append("        <text src=\"").Append(ContentName).Append('#').Append(contentId)
                    .Append("\" id=\"txt").Append(parCount.ToString(CultureInfo.InvariantCulture)).Append("\" />\n")
                    .Append("      </par>\n");
                return parId;
            }

            // 書名（NCC の最初は h1 class="title"、SMIL の最初の text も見出しを指す）
            content.Append("<h1 id=\"title\">").Append(Escape(title)).Append("</h1>\n");
            string titlePar = AddPar("title");
            ncc.Append("<h1 class=\"title\" id=\"ncc_title\"><a href=\"").Append(SmilName).Append('#').Append(titlePar).Append("\">")
               .Append(Escape(title)).Append("</a></h1>\n");
            int tocItems = 1;

            int paragraphNo = 0;
            foreach (DaisyPage page in pages)
            {
                string pageNumber = page.Number.ToString(CultureInfo.InvariantCulture);
                string pageId = "page" + pageNumber;
                content.Append("<p><span class=\"page-normal\" id=\"").Append(pageId).Append("\">").Append(pageNumber).Append("</span></p>\n");
                string pagePar = AddPar(pageId);
                ncc.Append("<span class=\"page-normal\" id=\"ncc_").Append(pageId).Append("\"><a href=\"").Append(SmilName).Append('#').Append(pagePar).Append("\">")
                   .Append(pageNumber).Append("</a></span>\n");
                tocItems++;

                var paragraphs = new List<string>(page.Paragraphs.Where(p => !string.IsNullOrWhiteSpace(p)));
                if (!string.IsNullOrEmpty(page.Note))
                {
                    paragraphs.Insert(0, page.Note);
                }

                foreach (string paragraph in paragraphs)
                {
                    paragraphNo++;
                    string id = "p" + paragraphNo.ToString(CultureInfo.InvariantCulture);
                    content.Append("<p id=\"").Append(id).Append("\">").Append(Escape(paragraph)).Append("</p>\n");
                    AddPar(id);
                }
            }

            var sb = new StringBuilder();

            // ---- content.html ----
            sb.Append(XhtmlHeader(title))
              .Append("<meta name=\"dc:identifier\" content=\"").Append(identifier).Append("\" />\n")
              .Append("</head>\n<body>\n")
              .Append(content)
              .Append("</body>\n</html>\n");
            WriteNew(Path.Combine(folder, ContentName), sb.ToString());

            // ---- content.smil ----
            sb.Clear();
            sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n")
              .Append("<!DOCTYPE smil PUBLIC \"-//W3C//DTD SMIL 1.0//EN\" \"http://www.w3.org/TR/REC-SMIL/SMIL10.dtd\">\n")
              .Append("<smil>\n  <head>\n")
              .Append("    <meta name=\"dc:format\" content=\"Daisy 2.02\" />\n")
              .Append("    <meta name=\"dc:identifier\" content=\"").Append(identifier).Append("\" />\n")
              .Append("    <meta name=\"dc:title\" content=\"").Append(Escape(title)).Append("\" />\n")
              .Append("    <meta name=\"ncc:generator\" content=\"AkariOCR\" />\n")
              .Append("    <meta name=\"ncc:timeInThisSmil\" content=\"00:00:00\" />\n")
              .Append("    <meta name=\"ncc:totalElapsedTime\" content=\"00:00:00\" />\n")
              .Append("    <layout>\n      <region id=\"txtView\" />\n    </layout>\n")
              .Append("  </head>\n  <body>\n    <seq dur=\"0.000s\">\n")
              .Append(smil)
              .Append("    </seq>\n  </body>\n</smil>\n");
            WriteNew(Path.Combine(folder, SmilName), sb.ToString());

            // ---- ncc.html ----
            int pageCount = pages.Count;
            sb.Clear();
            sb.Append(XhtmlHeader(title))
              .Append(Meta("dc:date", date))
              .Append(Meta("dc:format", "Daisy 2.02"))
              .Append(Meta("dc:identifier", identifier))
              .Append(Meta("dc:language", "ja"))
              .Append(Meta("dc:publisher", "不明"))
              .Append(Meta("dc:title", title))
              .Append(Meta("ncc:charset", "utf-8"))
              .Append(Meta("ncc:generator", "AkariOCR"))
              .Append(Meta("ncc:multimediaType", "textNcc"))
              .Append(Meta("ncc:pageFront", "0"))
              .Append(Meta("ncc:pageNormal", pageCount.ToString(CultureInfo.InvariantCulture)))
              .Append(Meta("ncc:pageSpecial", "0"))
              .Append(Meta("ncc:tocItems", tocItems.ToString(CultureInfo.InvariantCulture)))
              .Append(Meta("ncc:totalTime", "00:00:00"))
              .Append(Meta("ncc:files", "3"))
              .Append("</head>\n<body>\n")
              .Append(ncc)
              .Append("</body>\n</html>\n");
            WriteNew(Path.Combine(folder, "ncc.html"), sb.ToString());

            return folder;
        }

        /// <summary>行を段落にまとめるときのつなぎ方：日本語どうしはそのまま、英数字どうしは空白を入れる。</summary>
        public static string JoinLines(IEnumerable<string> lines)
        {
            var sb = new StringBuilder();
            foreach (string line in lines)
            {
                string s = (line ?? string.Empty).Trim();
                if (s.Length == 0) continue;
                if (sb.Length > 0 && IsAsciiWordChar(sb[sb.Length - 1]) && IsAsciiWordChar(s[0]))
                {
                    sb.Append(' ');
                }
                sb.Append(s);
            }
            return sb.ToString();
        }

        private static bool IsAsciiWordChar(char c) => c < 128 && char.IsLetterOrDigit(c);

        private static string XhtmlHeader(string title)
        {
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
                + "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Transitional//EN\" \"http://www.w3.org/TR/xhtml1/DTD/xhtml1-transitional.dtd\">\n"
                + "<html xmlns=\"http://www.w3.org/1999/xhtml\" xml:lang=\"ja\" lang=\"ja\">\n<head>\n"
                + "<meta http-equiv=\"Content-type\" content=\"text/html; charset=utf-8\" />\n"
                + "<title>" + Escape(title) + "</title>\n";
        }

        private static string Meta(string name, string value)
        {
            return "<meta name=\"" + name + "\" content=\"" + Escape(value) + "\" />\n";
        }

        private static string Escape(string s) => SecurityElement.Escape(s ?? string.Empty) ?? string.Empty;

        /// <summary>新しいファイルとして書く（同じ名前があれば例外。上書きしない）。BOM なしの UTF-8。</summary>
        private static void WriteNew(string path, string text)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(text.Replace("\n", "\r\n"));
            }
        }
    }
}
