using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;

namespace OcrApp
{
    /// <summary>
    /// 画面の設定（チェックボックスの状態など）を次回の起動時まで覚えておく。
    /// 保存先：%LOCALAPPDATA%\AkariOCR\settings.xml（ユーザーごとのフォルダー。管理者権限は不要）
    /// 試作版の保存先（%LOCALAPPDATA%\OcrApp\settings.xml）に設定があれば、初回だけそれを読み込む（読むだけで、消したり変えたりはしない）。
    /// このファイルへの書き込み（上書き）以外のファイル操作はしない。
    /// </summary>
    public sealed class AppSettings
    {
        /// <summary>既に文字があるページにも文字を追加する。</summary>
        public bool AddTextToPagesWithText { get; set; }

        /// <summary>高い精度（300dpi）で読み取る。</summary>
        public bool HighAccuracy { get; set; } = true;

        /// <summary>本文をテキストファイルでも保存する。</summary>
        public bool SaveText { get; set; }

        /// <summary>本文を DAISY でも保存する。</summary>
        public bool SaveDaisy { get; set; }

        /// <summary>要確認の基準（0：厳しめ、1：標準、2：ゆるめ）。</summary>
        public int ReviewLevel { get; set; } = 1;

        /// <summary>帳票のテンプレートの編集画面で、項目の読み取り結果を読み上げる。</summary>
        public bool SpeakPreview { get; set; } = true;

        /// <summary>文字の確信度が低いページを回して読み直し、向きを直す。</summary>
        public bool AutoRotate { get; set; } = true;

        /// <summary>帳票タブのファイルの並び順（0：ファイル名順、1：更新日時の古い順、2：更新日時の新しい順）。</summary>
        public int FormFileOrder { get; set; }

        /// <summary>画面の文字の大きさ（0：標準、1：大きい）。</summary>
        public int FontLevel { get; set; } = UiFont.DefaultLevel;

        /// <summary>保存したウィンドウの大きさが、どの文字の大きさのときのものか（-1 なら不明。違えば大きさを決め直す）。</summary>
        public int WindowFontLevel { get; set; } = -1;

        /// <summary>前回終了時のウィンドウの位置と大きさ（0 なら未設定）。</summary>
        public int WindowX { get; set; }
        public int WindowY { get; set; }
        public int WindowWidth { get; set; }
        public int WindowHeight { get; set; }
        public bool WindowMaximized { get; set; }

        /// <summary>帳票の読み取りのテンプレート。</summary>
        public List<Forms.FormTemplate> FormTemplates { get; set; } = new List<Forms.FormTemplate>();

        public static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AkariOCR",
            "settings.xml");

        /// <summary>試作版（名前を決める前）の設定の保存先。読むだけ。</summary>
        private static string OldFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OcrApp",
            "settings.xml");

        public static AppSettings Load()
        {
            try
            {
                string path = File.Exists(FilePath) ? FilePath : OldFilePath;
                if (File.Exists(path))
                {
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        return (AppSettings)new XmlSerializer(typeof(AppSettings)).Deserialize(stream);
                    }
                }
            }
            catch (Exception)
            {
                // 壊れている・読めない場合は初期設定で起動する
            }

            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                using (var stream = new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    new XmlSerializer(typeof(AppSettings)).Serialize(stream, this);
                }
            }
            catch (Exception)
            {
                // 保存できなくても、プログラムの動作には影響しない
            }
        }
    }
}
