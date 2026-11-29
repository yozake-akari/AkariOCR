using System.IO;
using System.Text;

namespace OcrApp.Common
{
    /// <summary>出力ファイル名の決定と、既存ファイルを上書きしない書き込み。</summary>
    public static class OutputPaths
    {
        /// <summary>
        /// 「名前.拡張子」が既にあれば「名前_2.拡張子」「名前_3.拡張子」…と空いている名前を返す。
        /// </summary>
        public static string GetUniquePath(string directory, string baseName, string extension)
        {
            string path = Path.Combine(directory, baseName + extension);
            for (int i = 2; File.Exists(path); i++)
            {
                path = Path.Combine(directory, $"{baseName}_{i}{extension}");
            }

            return path;
        }

        /// <summary>新しいファイルとして書き込む。同名ファイルがあれば例外になり、上書きはしない。</summary>
        public static void WriteNewTextFile(string path, string text)
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(true)))
            {
                writer.Write(text);
            }
        }
    }
}
