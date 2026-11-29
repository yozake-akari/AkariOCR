using System;
using System.IO;

namespace OcrApp.Pdf
{
    /// <summary>元PDFを読み取り専用でメモリへ読み込む。元ファイルは変更しない。</summary>
    public static class PdfSourceFile
    {
        private const int ErrorSharingViolationHResult = unchecked((int)0x80070020);
        private const int ErrorLockViolationHResult = unchecked((int)0x80070021);

        public static byte[] Read(string pdfPath)
        {
            try
            {
                // 他のアプリで開かれていても読めるよう、共有モードを広くする
                using (var fs = new FileStream(pdfPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var ms = new MemoryStream((int)Math.Min(fs.Length, int.MaxValue)))
                {
                    fs.CopyTo(ms);
                    return ms.ToArray();
                }
            }
            catch (FileNotFoundException ex)
            {
                throw new PdfProcessingException(PdfErrorKind.FileNotFound, "PDFファイルが見つかりません：" + pdfPath, ex);
            }
            catch (DirectoryNotFoundException ex)
            {
                throw new PdfProcessingException(PdfErrorKind.FileNotFound, "PDFファイルのフォルダーが見つかりません：" + pdfPath, ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new PdfProcessingException(PdfErrorKind.AccessDenied, "PDFファイルを読む権限がありません：" + pdfPath, ex);
            }
            catch (IOException ex) when (ex.HResult == ErrorSharingViolationHResult || ex.HResult == ErrorLockViolationHResult)
            {
                throw new PdfProcessingException(
                    PdfErrorKind.FileLocked,
                    "PDFファイルが別のアプリで使用中のため読めません。そのアプリを閉じてから、もう一度お試しください。",
                    ex);
            }
        }
    }
}
