using System.Drawing;
using System.Windows.Forms;

namespace OcrApp
{
    /// <summary>1行の文字を入力してもらう小さな画面（テンプレート名の入力などに使う）。</summary>
    public sealed class InputDialog : Form
    {
        private readonly TextBox _textBox;

        private InputDialog(string title, string prompt, string initialValue)
        {
            Text = title;
            Font = UiFont.Normal;
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Padding = new Padding(12), Dock = DockStyle.Fill };
            var label = new Label { Text = prompt, AutoSize = true, MaximumSize = new Size(UiFont.S(420), 0) };
            _textBox = new TextBox { Text = initialValue ?? string.Empty, Width = UiFont.S(400), AccessibleName = prompt };
            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
            var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel };
            var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);

            label.TabIndex = 0;
            _textBox.TabIndex = 1;
            buttons.TabIndex = 2;
            ok.TabIndex = 0;
            cancel.TabIndex = 1;

            layout.Controls.Add(label);
            layout.Controls.Add(_textBox);
            layout.Controls.Add(buttons);
            Controls.Add(layout);

            AcceptButton = ok;
            CancelButton = cancel;
        }

        /// <summary>入力された文字を返す。キャンセルされたら null。</summary>
        public static string Ask(IWin32Window owner, string title, string prompt, string initialValue)
        {
            using (var dialog = new InputDialog(title, prompt, initialValue))
            {
                return dialog.ShowDialog(owner) == DialogResult.OK ? dialog._textBox.Text.Trim() : null;
            }
        }
    }
}
