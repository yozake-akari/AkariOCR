using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace OcrApp
{
    /// <summary>
    /// 見出しのラベルに付けたアクセスキー（「読み取り結果(&K)」の Alt + K など）を確実に効かせる。
    ///
    /// Windows フォームの標準の仕組みでは、ラベルのアクセスキーを押すと「タブ順でラベルの次の部品」へ移る。
    /// ただ、タブの中にパネルを重ねた画面では、次の部品がうまく見つからず、何も起きないことがある。
    /// そこで、キーが押されたときに、見えているラベルの中から同じアクセスキーのものを探し、
    /// ラベルの Tag に入れた部品（なければ、同じ親の中でタブ順が次の部品）へ移動する。
    /// </summary>
    internal static class AccessKeys
    {
        /// <summary>Alt + 文字のキーなら、対応するラベルの部品へ移動して true を返す。</summary>
        public static bool Handle(Control root, Keys keyData)
        {
            if ((keyData & Keys.Modifiers) != Keys.Alt) return false;
            Keys key = keyData & Keys.KeyCode;
            char ch;
            if (key >= Keys.A && key <= Keys.Z) ch = (char)('A' + (key - Keys.A));
            else if (key >= Keys.D0 && key <= Keys.D9) ch = (char)('0' + (key - Keys.D0));
            else return false;

            foreach (Label label in Labels(root))
            {
                if (!label.Visible || !label.UseMnemonic || Mnemonic(label.Text) != ch) continue;
                Control target = label.Tag as Control ?? NextControl(label);
                if (target == null || !target.Visible || !target.Enabled) continue;
                if (target.CanSelect)
                {
                    target.Focus();
                    return true;
                }
                if (target.SelectNextControl(null, true, true, true, false))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>文字列のアクセスキー（&amp; の次の文字。大文字）。なければ '\0'。</summary>
        private static char Mnemonic(string text)
        {
            if (string.IsNullOrEmpty(text)) return '\0';
            for (int i = 0; i < text.Length - 1; i++)
            {
                if (text[i] != '&') continue;
                if (text[i + 1] == '&') { i++; continue; }
                return char.ToUpperInvariant(text[i + 1]);
            }
            return '\0';
        }

        /// <summary>同じ親の中で、タブ順がラベルの次にある部品。</summary>
        private static Control NextControl(Label label)
        {
            Control parent = label.Parent;
            if (parent == null) return null;
            return parent.Controls.Cast<Control>()
                .Where(c => c != label && !(c is Label) && c.TabIndex > label.TabIndex && c.Visible)
                .OrderBy(c => c.TabIndex)
                .FirstOrDefault();
        }

        private static IEnumerable<Label> Labels(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is Label label) yield return label;
                foreach (Label inner in Labels(c)) yield return inner;
            }
        }
    }
}
