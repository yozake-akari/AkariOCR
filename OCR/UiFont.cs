using System;
using System.Drawing;
using System.Windows.Forms;

namespace OcrApp
{
    /// <summary>
    /// 画面の文字の大きさ。設定画面で「標準」「大きい」から選ぶ。
    /// 初期設定の「標準」は、Windows の標準（9ポイント）より少し大きい11ポイント。
    /// （さらに大きくしたい人は、Windows の拡大鏡や表示スケールと組み合わせて使う想定）
    /// 文字の大きさに合わせて、ウィンドウの大きさや文章の折り返し幅も同じ割合で大きくする。
    /// </summary>
    internal static class UiFont
    {
        public static readonly string[] LevelNames = { "標準", "大きい" };
        private static readonly float[] Points = { 11f, 14f };
        public const int DefaultLevel = 0;

        private static int _level = DefaultLevel;

        public static int Level
        {
            get => _level;
            set => _level = Math.Max(0, Math.Min(Points.Length - 1, value));
        }

        /// <summary>今の文字の大きさ（ポイント）。</summary>
        public static float SizeInPoints => Points[_level];

        /// <summary>Windows の標準の文字（9ポイント）に対する倍率。</summary>
        public static float Scale => Points[_level] / 9f;

        public static Font Normal => new Font(SystemFonts.MessageBoxFont.FontFamily, SizeInPoints);

        public static Font Bold => new Font(SystemFonts.MessageBoxFont.FontFamily, SizeInPoints, FontStyle.Bold);

        /// <summary>標準の文字の大きさで決めた長さ（ピクセル）を、今の文字の大きさに合わせて伸ばす。</summary>
        public static int S(int pixels) => (int)Math.Round(pixels * Scale);

        public static Size S(int width, int height) => new Size(S(width), S(height));

        /// <summary>
        /// 説明の文章（折り返し幅を決めたラベル）を、ウィンドウの幅に合わせて折り返すようにする（メイン画面用）。
        /// 画面の左右いっぱいに置いたラベルが対象。左右に分かれた画面（テンプレートの編集など）には使わない。
        /// ウィンドウの大きさを変えたときや、文字を大きくしたときに、文章がウィンドウの端からはみ出さない。
        /// 折り返し幅は「ウィンドウの内側の幅 − ラベルの左端の位置 − 余白」。狭すぎるときは 200 ピクセル。
        /// </summary>
        public static void EnableAutoWrap(Form form)
        {
            void Update()
            {
                if (form.WindowState == FormWindowState.Minimized) return;
                form.SuspendLayout();
                foreach (Label label in WrapLabels(form))
                {
                    int left = form.PointToClient(label.Parent.PointToScreen(label.Location)).X;
                    int width = Math.Max(200, form.ClientSize.Width - left - label.Margin.Right - S(24));
                    if (label.MaximumSize.Width != width)
                    {
                        label.MaximumSize = new Size(width, 0);
                    }
                }
                form.ResumeLayout(true);
            }

            form.Shown += (s, e) => Update();
            form.ResizeEnd += (s, e) => Update();
            form.SizeChanged += (s, e) => { if (form.Visible) Update(); };
            form.FontChanged += (s, e) => { if (form.Visible) Update(); };
        }

        /// <summary>
        /// 画面の中の選択欄（ComboBox）の下に余白を取る。
        /// 選択欄は文字が大きいと背が高くなり、すぐ下の部品に重なって見えることがあるため。
        /// </summary>
        public static void PadComboBoxes(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is ComboBox && c.Margin.Bottom < S(6))
                {
                    c.Margin = new Padding(c.Margin.Left, c.Margin.Top, c.Margin.Right, S(6));
                }
                PadComboBoxes(c);
            }
        }

        private static System.Collections.Generic.IEnumerable<Label> WrapLabels(Control root)
        {
            foreach (Control c in root.Controls)
            {
                if (c is Label label && label.AutoSize && label.MaximumSize.Width > 0)
                {
                    yield return label;
                }
                foreach (Label inner in WrapLabels(c))
                {
                    yield return inner;
                }
            }
        }

        /// <summary>
        /// 文字の大きさを変えたとき、画面の中の折り返し幅（MaximumSize）を同じ割合で変える。
        /// 文字そのものは、フォームの Font を変えれば、個別に Font を決めていない部品にも自動で反映される。
        /// </summary>
        public static void RescaleWrapWidths(Control root, float ratio)
        {
            foreach (Control c in root.Controls)
            {
                if (c.MaximumSize.Width > 0)
                {
                    c.MaximumSize = new Size((int)Math.Round(c.MaximumSize.Width * ratio), c.MaximumSize.Height);
                }
                RescaleWrapWidths(c, ratio);
            }
        }
    }
}
