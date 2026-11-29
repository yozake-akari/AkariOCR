using System;

namespace OcrApp.Ocr
{
    /// <summary>OCRエンジン関連エラーの種類。画面に出す説明文の切り替えに使う。</summary>
    public enum OcrErrorKind
    {
        RequiredFilesMissing,
        NotX64Process,
        InitializationFailed,
        ModelLoadFailed,
        NotInitialized,
        ImageLoadFailed,
        RecognitionFailed,
    }

    /// <summary>OCRエンジン関連のエラー。Message は利用者向けの日本語説明。</summary>
    public sealed class OcrEngineException : Exception
    {
        public OcrEngineException(OcrErrorKind kind, string message, Exception innerException = null)
            : base(message, innerException)
        {
            Kind = kind;
        }

        public OcrErrorKind Kind { get; }
    }
}
