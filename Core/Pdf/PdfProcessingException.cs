using System;

namespace OcrApp.Pdf
{
    /// <summary>PDFの読み込み・画像化・書き込みに関するエラーの種類。</summary>
    public enum PdfErrorKind
    {
        FileNotFound,
        FileLocked,
        AccessDenied,
        PasswordProtected,
        InvalidPdf,
        PageRenderFailed,
        StructureReadFailed,
        OutputAccessDenied,
        OutputLocked,
        DiskFull,
        WriteFailed,
    }

    /// <summary>PDF処理のエラー。Message は利用者向けの日本語説明。</summary>
    public sealed class PdfProcessingException : Exception
    {
        public PdfProcessingException(PdfErrorKind kind, string message, Exception innerException = null)
            : base(message, innerException)
        {
            Kind = kind;
        }

        public PdfErrorKind Kind { get; }
    }
}
