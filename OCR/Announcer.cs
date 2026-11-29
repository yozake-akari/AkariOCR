using System;
using System.Windows.Forms;
using System.Windows.Forms.Automation;

namespace OcrApp
{
    /// <summary>
    /// カーソル（フォーカス）を動かさずに、スクリーンリーダーへ短いお知らせを読み上げてもらう。
    /// .NET Framework 4.8 の UI オートメーション通知を使う（ナレーター・NVDA が対応）。
    /// </summary>
    internal static class Announcer
    {
        public static void Announce(Control source, string message)
        {
            if (source == null || string.IsNullOrEmpty(message) || source.IsDisposed)
            {
                return;
            }

            try
            {
                source.AccessibilityObject.RaiseAutomationNotification(
                    AutomationNotificationKind.Other,
                    AutomationNotificationProcessing.ImportantMostRecent,
                    message);
            }
            catch (Exception)
            {
                // 古い環境などで通知できなくても、画面上の表示は残るので問題ない
            }
        }
    }
}
