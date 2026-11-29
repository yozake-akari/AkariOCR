using System;
using System.Threading;
using System.Windows.Forms;

namespace OcrApp
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 想定外のエラーでも、内容を読み上げ・コピーできる標準のメッセージボックスで知らせる
            Application.ThreadException += (sender, e) => ShowUnexpectedError(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (sender, e) => ShowUnexpectedError(e.ExceptionObject as Exception);

            Application.Run(new MainForm());
        }

        private static void ShowUnexpectedError(Exception ex)
        {
            MessageBox.Show(
                "想定外のエラーが発生しました。\n"
                + "このメッセージは Ctrl + C キーでコピーできます。\n\n"
                + (ex?.ToString() ?? "（詳細不明）"),
                "AkariOCR - エラー",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }
}
