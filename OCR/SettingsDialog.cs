using System.Drawing;
using System.Windows.Forms;
using OcrApp.Ocr;

namespace OcrApp
{
    /// <summary>
    /// 設定画面。どの機能にも共通する設定をまとめる。
    /// メイン画面には実行のための操作だけを置き、Tab キーで回る部品を少なくするため。
    /// 「OK」で保存し、「キャンセル」では何も変えない。
    /// </summary>
    public sealed class SettingsDialog : Form
    {
        private static readonly string[] ReviewLevelNames =
        {
            "厳しめ（少しでも自信のない文字を知らせる）",
            "標準",
            "ゆるめ（かなり自信のない文字だけを知らせる）",
        };

        private readonly AppSettings _settings;
        private readonly CheckBox _highAccuracy;
        private readonly CheckBox _autoRotate;
        private readonly CheckBox _saveText;
        private readonly CheckBox _saveDaisy;
        private readonly CheckBox _addText;
        private readonly ComboBox _reviewLevel;
        private readonly ComboBox _fontLevel;
        private readonly CheckBox _speakPreview;

        private SettingsDialog(AppSettings settings)
        {
            _settings = settings;
            Text = "設定";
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
            int tab = 0;

            // ---- 表示 ----
            layout.Controls.Add(Heading("表示", ref tab));
            layout.Controls.Add(new Label { Text = "文字の大きさ(&Z)", AutoSize = true, Margin = new Padding(3, 8, 3, 0), TabIndex = tab++ });
            _fontLevel = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = UiFont.S(300),
                AccessibleName = "文字の大きさ",
                AccessibleDescription = "画面の文字の大きさです。変えると、ウィンドウの大きさも文字に合わせて変わります。",
                TabIndex = tab++,
            };
            // 選択欄は文字が大きいほど背が高くなるので、下の注意書きと重ならないよう余白を取る
            _fontLevel.Margin = new Padding(3, 3, 3, UiFont.S(8));
            _fontLevel.Items.AddRange(UiFont.LevelNames);
            _fontLevel.SelectedIndex = System.Math.Max(0, System.Math.Min(UiFont.LevelNames.Length - 1, settings.FontLevel));
            layout.Controls.Add(_fontLevel);
            layout.Controls.Add(Note("すぐに変わります。一部の欄の幅は、次に起動したときから変わります。", indent: false));

            // ---- 読み取り ----
            layout.Controls.Add(Heading("読み取り", ref tab));
            _highAccuracy = new CheckBox
            {
                Text = "高い精度で読み取る(&H)",
                AutoSize = true,
                Checked = settings.HighAccuracy,
                AccessibleDescription = "PDFを 300dpi で画像にしてから読み取ります。読み間違いが減りますが、時間とメモリを多く使います。"
                    + "オフにすると 150dpi で読み取ります。動きが遅いパソコンではオフにしてください。帳票の抜き出しは常に高い精度で読み取ります。",
                TabIndex = tab++,
            };
            layout.Controls.Add(_highAccuracy);
            layout.Controls.Add(Note("オンにすると読み間違いが減りますが、時間とメモリを多く使います。動きが遅いときはオフにしてください。"));
            _autoRotate = new CheckBox
            {
                Text = "ページの向きを自動で直す(&O)",
                AutoSize = true,
                Checked = settings.AutoRotate,
                AccessibleDescription = "横向きや逆さまのページを見つけて、正しい向きで読み直します。"
                    + "うまく読めないページは向きを変えて何回か読み直すので、画質の悪いページでは時間がかかることがあります。",
                TabIndex = tab++,
            };
            layout.Controls.Add(_autoRotate);
            layout.Controls.Add(Note("うまく読めないページは向きを変えて読み直すので、画質の悪い書類では時間がかかることがあります。"));

            layout.Controls.Add(new Label { Text = "要確認の基準(&R)", AutoSize = true, Margin = new Padding(3, 8, 3, 0), TabIndex = tab++ });
            _reviewLevel = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = UiFont.S(380),
                AccessibleName = "要確認の基準",
                AccessibleDescription = "読み間違いの可能性がある文字を、どのくらい知らせるかを選びます。厳しめにすると知らせる文字が増えます。",
                TabIndex = tab++,
            };
            _reviewLevel.Margin = new Padding(3, 3, 3, UiFont.S(8));
            _reviewLevel.Items.AddRange(ReviewLevelNames);
            _reviewLevel.SelectedIndex = System.Math.Max(0, System.Math.Min(2, settings.ReviewLevel));
            layout.Controls.Add(_reviewLevel);

            // ---- PDF ----
            layout.Controls.Add(Heading("PDFを読めるようにする", ref tab));
            _saveText = new CheckBox
            {
                Text = "本文をテキストファイルでも保存する(&T)",
                AutoSize = true,
                Checked = settings.SaveText,
                AccessibleDescription = "読み取った本文を「元の名前_OCR.txt」としても保存します。メモ帳で読めます。",
                TabIndex = tab++,
            };
            layout.Controls.Add(_saveText);
            _saveDaisy = new CheckBox
            {
                Text = "本文を DAISY でも保存する(&Y)",
                AutoSize = true,
                Checked = settings.SaveDaisy,
                AccessibleDescription = "読み取った本文を、DAISY の再生ソフトや読書機で読める形（テキストだけの DAISY 2.02）でも保存します。"
                    + "「元の名前_OCR_DAISY」というフォルダーを作り、その中の ncc.html を再生ソフトで開きます。ページ番号で移動できます。",
                TabIndex = tab++,
            };
            layout.Controls.Add(_saveDaisy);
            layout.Controls.Add(Note("「元の名前_OCR_DAISY」フォルダーができます。再生ソフトで中の ncc.html を開いてください。"));
            _addText = new CheckBox
            {
                Text = "既に文字があるページにも文字を追加する(&A)",
                AutoSize = true,
                Checked = settings.AddTextToPagesWithText,
                AccessibleDescription = "通常はオフにします。オフのときは、パソコンで作られたPDFなど、既に文字が入っているページには文字を追加しません。",
                TabIndex = tab++,
            };
            layout.Controls.Add(_addText);

            // ---- 帳票 ----
            layout.Controls.Add(Heading("帳票から抜き出す", ref tab));
            _speakPreview = new CheckBox
            {
                Text = "テンプレートの編集で、項目の読み取り結果を読み上げる(&P)",
                AutoSize = true,
                Checked = settings.SpeakPreview,
                AccessibleDescription = "項目を選んだり変えたりしたときに、その項目で読み取れる文字を読み上げます。"
                    + "オフにしても、「読み取れる文字」の欄でいつでも確認できます。",
                TabIndex = tab++,
            };
            layout.Controls.Add(_speakPreview);

            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0), TabIndex = tab++ };
            var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel };
            var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            ok.TabIndex = 0;
            cancel.TabIndex = 1;
            layout.Controls.Add(buttons);

            Controls.Add(layout);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        /// <summary>
        /// チェックボックスの下に置く、目で見る人向けの短い説明。
        /// 同じ内容はチェックボックスの説明（AccessibleDescription）にもあり、スクリーンリーダーではそちらが読まれる。
        /// Tab キーで止まらないよう、TabStop は付けない（Label は止まらない）。
        /// </summary>
        private static Label Note(string text, bool indent = true)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(UiFont.S(440), 0),
                Margin = new Padding(indent ? UiFont.S(20) : 3, UiFont.S(2), 3, UiFont.S(6)),
                ForeColor = SystemColors.GrayText,
            };
        }

        private static Label Heading(string text, ref int tab)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Font = UiFont.Bold,
                Margin = new Padding(3, 12, 3, 4),
                TabIndex = tab++,
            };
        }

        /// <summary>設定画面を開く。OK で閉じたら設定を保存して true を返す。</summary>
        public static bool Open(IWin32Window owner, AppSettings settings)
        {
            using (var dialog = new SettingsDialog(settings))
            {
                if (dialog.ShowDialog(owner) != DialogResult.OK)
                {
                    return false;
                }

                settings.HighAccuracy = dialog._highAccuracy.Checked;
                settings.AutoRotate = dialog._autoRotate.Checked;
                settings.SaveText = dialog._saveText.Checked;
                settings.SaveDaisy = dialog._saveDaisy.Checked;
                settings.AddTextToPagesWithText = dialog._addText.Checked;
                settings.ReviewLevel = dialog._reviewLevel.SelectedIndex;
                settings.FontLevel = dialog._fontLevel.SelectedIndex;
                settings.SpeakPreview = dialog._speakPreview.Checked;
                settings.Save();
                ConfidencePolicy.Threshold = ConfidencePolicy.ThresholdForLevel(settings.ReviewLevel);
                return true;
            }
        }

        /// <summary>見出しのラベルのアクセスキーを確実に効かせる。</summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (AccessKeys.Handle(this, keyData))
            {
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
