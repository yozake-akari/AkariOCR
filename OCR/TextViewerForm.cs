using System;
using System.Drawing;
using System.Windows.Forms;

namespace OcrApp
{
    /// <summary>
    /// 長めの文章（キー操作の一覧など）を見せる画面。
    /// 標準のメッセージボックスと違い、設定の文字の大きさで表示し、矢印キーで1行ずつ読める。Esc キーか Enter キーで閉じる。
    /// </summary>
    internal sealed class TextViewerForm : Form
    {
        public static void Show(IWin32Window owner, string title, string text)
        {
            using (var form = new TextViewerForm(title, text))
            {
                form.ShowDialog(owner);
            }
        }

        private TextViewerForm(string title, string text)
        {
            Text = title;
            Font = UiFont.Normal;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            KeyPreview = true;
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(UiFont.S(760), (int)(work.Width * 0.9)), Math.Min(UiFont.S(600), (int)(work.Height * 0.9)));

            var box = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = true,
                Dock = DockStyle.Fill,
                Text = text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
                BackColor = SystemColors.Window,
                AccessibleName = title,
                AccessibleDescription = "上下の矢印キーで1行ずつ読めます。Esc キーで閉じます。",
                TabIndex = 0,
            };
            var close = new Button { Text = "閉じる", AutoSize = true, DialogResult = DialogResult.OK, Anchor = AnchorStyles.Right, TabIndex = 1 };
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
            bottom.Controls.Add(close);
            Controls.Add(box);
            Controls.Add(bottom);
            AcceptButton = close;
            CancelButton = close;
            Shown += (s, e) =>
            {
                box.SelectionStart = 0;
                box.SelectionLength = 0;
                box.Focus();
            };
        }
    }
}
