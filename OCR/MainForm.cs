using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using OcrApp.Ocr;

namespace OcrApp
{
    /// <summary>
    /// メイン画面。タブで機能を切り替える。
    ///   1. PDFを読めるようにする（画像のPDFに検索・読み上げ用の文字を付ける）
    ///   2. 画像の文字を読む（クリップボードの画像や画像ファイルを読み取る）
    /// OCRエンジンは画面全体で1つだけ用意し、各タブで共有する。
    /// </summary>
    public sealed class MainForm : Form
    {
        private const string BaseTitle = "AkariOCR";

        private readonly TabControl _tabs;
        private readonly TabPage _pdfTab;
        private readonly TabPage _imageTab;
        private readonly TabPage _formTab;
        private readonly PdfTabPage _pdfPage;
        private readonly ImageTabPage _imagePage;
        private readonly FormTabPage _formPage;
        private readonly Button _settingsButton;

        private Task<OcrEngine> _engineTask;
        private bool _busy;
        private bool _closeAfterCancel;

        public MainForm()
        {
            Settings = AppSettings.Load();
            ConfidencePolicy.Threshold = ConfidencePolicy.ThresholdForLevel(Settings.ReviewLevel);
            UiFont.Level = Settings.FontLevel;

            Text = BaseTitle;
            Font = UiFont.Normal;
            AutoScaleMode = AutoScaleMode.Font;
            MinimumSize = MinimumWindowSize();
            ApplyWindowPlacement();
            AllowDrop = true;
            AccessibleName = "AkariOCR";
            AccessibleDescription = "画像のPDFに文字を付けて読み上げられるようにしたり、画像の文字を読み取ったりします。";

            _pdfPage = new PdfTabPage(this) { Dock = DockStyle.Fill };
            _imagePage = new ImageTabPage(this) { Dock = DockStyle.Fill };
            _formPage = new FormTabPage(this) { Dock = DockStyle.Fill };

            _pdfTab = new TabPage("PDFを読めるようにする") { UseVisualStyleBackColor = true, Padding = new Padding(8) };
            _pdfTab.AccessibleDescription = "画像だけのPDFに文字を付けて、検索と読み上げができるPDFを作ります。";
            _pdfTab.Controls.Add(_pdfPage);

            _imageTab = new TabPage("画像の文字を読む") { UseVisualStyleBackColor = true, Padding = new Padding(8) };
            _imageTab.AccessibleDescription = "コピーした画像や画像ファイルの文字を読み取ります。";
            _imageTab.Controls.Add(_imagePage);

            _formTab = new TabPage("帳票から抜き出す") { UseVisualStyleBackColor = true, Padding = new Padding(8) };
            _formTab.AccessibleDescription = "帳票や一覧表の決まった範囲の文字を読み取り、Excel に貼れる形で取り出します。";
            _formTab.Controls.Add(_formPage);

            _tabs = new TabControl { Dock = DockStyle.Fill };
            _tabs.AccessibleName = "機能の切り替え";
            _tabs.AccessibleDescription = "Ctrl + Tab キーで機能を切り替えます。";
            _tabs.TabPages.Add(_pdfTab);
            _tabs.TabPages.Add(_imageTab);
            _tabs.TabPages.Add(_formTab);

            _settingsButton = new Button
            {
                Text = "設定(&T)...",
                AutoSize = true,
                Font = UiFont.Bold,
                AccessibleName = "設定",
                AccessibleDescription = "読み取りの精度、テキストファイルの保存、要確認の基準などを変えます。",
            };
            _settingsButton.Click += (s, e) =>
            {
                int oldLevel = UiFont.Level;
                if (SettingsDialog.Open(this, Settings))
                {
                    if (Settings.FontLevel != oldLevel)
                    {
                        ApplyFontLevel(oldLevel);
                    }
                    Announcer.Announce(_settingsButton, "設定を保存しました。");
                }
            };
            var helpButton = new Button
            {
                Text = "キー操作の一覧 (F1)",
                AutoSize = true,
                AccessibleName = "キー操作の一覧",
                AccessibleDescription = "今の画面で使えるキー操作の一覧を表示します。F1 キーでも表示できます。",
            };
            helpButton.Click += (s, e) => ShowKeyHelp();

            // 設定とヘルプは、どの画面でも見つけやすいよう、ウィンドウの一番上に置く。
            // Tab キーでは、各画面の部品のあとに来る（起動直後のフォーカスは画面の最初の部品）。
            var topBar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(4, 4, 4, 0) };
            topBar.Controls.Add(_settingsButton);
            topBar.Controls.Add(helpButton);
            _settingsButton.TabIndex = 0;
            helpButton.TabIndex = 1;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.Controls.Add(topBar, 0, 0);
            root.Controls.Add(_tabs, 0, 1);
            _tabs.TabIndex = 0;
            topBar.TabIndex = 1;
            Controls.Add(root);

            Shown += OnShown;
            FormClosing += OnFormClosing;
            UiFont.EnableAutoWrap(this);
            UiFont.PadComboBoxes(this);
            FormClosed += OnFormClosed;
            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;
        }

        public AppSettings Settings { get; }

        public bool IsBusy => _busy;

        /// <summary>OCRエンジンを使える状態にして返す。失敗時は OcrEngineException。</summary>
        public Task<OcrEngine> GetEngineAsync()
        {
            if (_engineTask == null || _engineTask.IsFaulted)
            {
                string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
                _engineTask = Task.Run(() =>
                {
                    var engine = new OcrEngine(baseDirectory);
                    try
                    {
                        engine.Initialize();
                        return engine;
                    }
                    catch
                    {
                        engine.Dispose();
                        throw;
                    }
                });
            }

            return _engineTask;
        }

        /// <summary>処理中は、ほかの読み取り操作をできないようにする。</summary>
        public void SetBusy(bool busy)
        {
            _busy = busy;
            _pdfPage.UpdateState();
            _imagePage.UpdateState();
            _formPage.UpdateState();
            _settingsButton.Enabled = !busy;
            if (!busy)
            {
                SetProgressTitle(null);
                if (_closeAfterCancel)
                {
                    BeginInvoke(new Action(Close));
                }
            }
        }

        /// <summary>タイトルバーに進み具合を表示する（タスクバーからも確認できる）。</summary>
        public void SetProgressTitle(int? percent)
        {
            Text = percent.HasValue ? $"{BaseTitle} - {percent.Value}%" : BaseTitle;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F1)
            {
                ShowKeyHelp();
                return true;
            }

            // Ctrl + Tab（Ctrl + PageDown）で次のタブ、Ctrl + Shift + Tab（Ctrl + PageUp）で前のタブ。
            // タブの中にいるときはタブ自身が処理するので、ここでは上の「設定」「キー操作の一覧」ボタンにいるときだけ扱う。
            if (!_tabs.ContainsFocus && _tabs.Enabled && _tabs.TabCount > 0)
            {
                int step = 0;
                if (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.PageDown)) step = 1;
                else if (keyData == (Keys.Control | Keys.Shift | Keys.Tab) || keyData == (Keys.Control | Keys.PageUp)) step = -1;
                if (step != 0)
                {
                    _tabs.SelectedIndex = (_tabs.SelectedIndex + step + _tabs.TabCount) % _tabs.TabCount;
                    _tabs.Focus(); // タブの名前が読み上げられるよう、タブの見出しへ移る
                    return true;
                }
            }

            // 見出しのラベルのアクセスキー（Alt + K で結果へ移動など）。見えている画面（今のタブ）のラベルだけが対象
            if (AccessKeys.Handle(this, keyData))
            {
                return true;
            }

            // 「画像の文字を読む」タブでは、どこにいても Ctrl + V で貼り付けて読み取る
            if (keyData == (Keys.Control | Keys.V) && _tabs.SelectedTab == _imageTab)
            {
                if (!(ActiveControl is TextBoxBase box) || box.ReadOnly)
                {
                    _imagePage.ReadClipboard();
                    return true;
                }
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>
        /// 起動時のウィンドウの位置と大きさ。
        /// 前回の位置が今の画面内に収まればそれを使う。なければ、画面の作業領域の9割を上限に、横1000・縦760程度で中央に開く。
        /// （ノートPCの小さな画面でもはみ出さないようにする）
        /// </summary>
        private void ApplyWindowPlacement()
        {
            if (Settings.WindowFontLevel == UiFont.Level && Settings.WindowWidth >= MinimumSize.Width && Settings.WindowHeight >= MinimumSize.Height)
            {
                var saved = new Rectangle(Settings.WindowX, Settings.WindowY, Settings.WindowWidth, Settings.WindowHeight);
                bool visible = Screen.AllScreens.Any(screen =>
                {
                    Rectangle overlap = Rectangle.Intersect(screen.WorkingArea, saved);
                    return overlap.Width >= 200 && overlap.Height >= 100;
                });

                if (visible)
                {
                    StartPosition = FormStartPosition.Manual;
                    Bounds = saved;
                    if (Settings.WindowMaximized)
                    {
                        WindowState = FormWindowState.Maximized;
                    }

                    return;
                }
            }

            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            Size = DefaultWindowSize(work);
            StartPosition = FormStartPosition.CenterScreen;
        }

        /// <summary>
        /// 文字の大きさに合わせた、ウィンドウの初めの大きさ。
        /// 標準の文字で横1000・縦800を基準に、文字の大きさと同じ割合で大きくする（画面の作業領域の9割まで）。
        /// </summary>
        private Size DefaultWindowSize(Rectangle work)
        {
            return new Size(
                Math.Max(Math.Min(MinimumSize.Width, work.Width), Math.Min(UiFont.S(1000), (int)(work.Width * 0.9))),
                Math.Max(Math.Min(MinimumSize.Height, work.Height), Math.Min(UiFont.S(800), (int)(work.Height * 0.9))));
        }

        /// <summary>ウィンドウの最小の大きさ（文字の大きさに合わせる。画面の作業領域より大きくはしない）。</summary>
        private static Size MinimumWindowSize()
        {
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            return new Size(Math.Min(UiFont.S(640), work.Width), Math.Min(UiFont.S(520), work.Height));
        }

        /// <summary>設定で文字の大きさを変えたとき：画面の文字と折り返し幅を変え、ウィンドウの大きさも合わせ直す。</summary>
        private void ApplyFontLevel(int oldLevel)
        {
            UiFont.Level = Settings.FontLevel; // 説明文の折り返し幅は、フォントの変更を受けて自動で合わせ直す

            SuspendLayout();
            Font = UiFont.Normal;
            _settingsButton.Font = UiFont.Bold;
            MinimumSize = MinimumWindowSize();
            if (WindowState == FormWindowState.Normal)
            {
                Rectangle work = Screen.FromControl(this).WorkingArea;
                Size size = DefaultWindowSize(work);
                Bounds = new Rectangle(
                    work.Left + (work.Width - size.Width) / 2,
                    work.Top + (work.Height - size.Height) / 2,
                    size.Width,
                    size.Height);
            }
            ResumeLayout(true);
        }

        /// <summary>F1 キー：今のタブのキー操作の一覧を表示する（標準のメッセージボックスなので読み上げられる）。</summary>
        private void ShowKeyHelp()
        {
            const string common =
                "【3つのタブで共通のキー】\n"
                + "Alt + O：ファイルを選ぶ　　Alt + S：開始　　Alt + C：中止\n"
                + "Alt + K：結果（処理の状況）へ移動　　Alt + E：コピー　　Alt + W：保存\n\n"
                + "【全体】\n"
                + "Ctrl + Tab：次のタブへ　　Ctrl + Shift + Tab：前のタブへ\n"
                + "Tab：次の部品へ　　Shift + Tab：前の部品へ\n"
                + "Enter または Space：ボタンを押す、チェックを切り替える\n"
                + "Alt + T：設定（精度、テキストの保存、要確認の基準など）\n"
                + "F1：この一覧を表示\n\n";

            string page;
            if (_tabs.SelectedTab == _pdfTab)
            {
                page = "【PDFを読めるようにする】\n"
                    + "Alt + O：PDFを選ぶ\n"
                    + "Alt + S：読み取りを開始\n"
                    + "Alt + C：中止\n"
                    + "Alt + K：処理の状況へ移動\n"
                    + "Alt + F：保存先のフォルダーを開く\n"
                    + "Alt + E：状況をコピー\n"
                    + "Alt + D：診断情報を表示";
            }
            else if (_tabs.SelectedTab == _imageTab)
            {
                page = "【画像の文字を読む】\n"
                    + "Ctrl + V または Alt + V：クリップボードの画像を読む\n"
                    + "Alt + O：画像ファイルを選ぶ\n"
                    + "Alt + K：読み取り結果へ移動（上下の矢印キーで1行ずつ読めます）\n"
                    + "Alt + E：結果をコピー\n"
                    + "Alt + W：結果をテキストファイルに保存\n\n"
                    + "ウィンドウの文字を読むには、そのウィンドウで Alt + PrintScreen を押してから、このタブで Ctrl + V を押します。";
            }
            else
            {
                page = "【帳票から抜き出す】\n"
                    + "Alt + O：PDF・画像を選ぶ　　Alt + F：フォルダーごと選ぶ\n"
                    + "Alt + J：処理する順番を選ぶ\n"
                    + "Alt + P：テンプレートを選ぶ\n"
                    + "Alt + N：テンプレートを作る　　Alt + M：テンプレートを編集　　Alt + D：テンプレートを削除\n"
                    + "Alt + S：抜き出しを開始　　Alt + C：中止\n"
                    + "Alt + K：結果へ移動\n"
                    + "Alt + R：確認・修正画面を開く\n"
                    + "Alt + E：Excel用にコピー　　Alt + W：CSVで保存\n\n"
                    + "【確認・修正画面】\n"
                    + "Alt + L：項目の一覧　　Alt + E：直した文字　　Alt + N：要確認の理由\n"
                    + "Enter：確定して次へ　　Alt + P：前へ　　Alt + X：確定せずに次へ\n"
                    + "Alt + C：確信度が低い文字を2番目の候補に置き換える（押すたびに次の文字）\n"
                    + "Alt + V：要確認の項目だけを表示する／すべて表示する\n"
                    + "Ctrl + プラス／マイナス：元の画像の拡大・縮小　　Esc：閉じる\n\n"
                    + "【テンプレートの編集画面】\n"
                    + "Alt + L：項目の一覧　　Alt + A：項目を追加　　Alt + D：項目を削除\n"
                    + "Alt + M：項目の名前　　Alt + K：場所の決め方　　Alt + H：見出しの文字\n"
                    + "Alt + F：見つかった行から見出しを選ぶ　　Alt + R：読み取れる文字\n"
                    + "Alt + I：項目の種類（文字、数字、日付、郵便番号、電話番号、メール、チェックボックス）　　Alt + Q：必須\n"
                    + "Ctrl + プラス／マイナス：プレビューの拡大・縮小　　Ctrl + 0：全体表示\n"
                    + "Ctrl + Shift + 矢印キー：拡大したプレビューの表示位置を動かす\n"
                    + "Alt + S：保存して閉じる　　Esc：保存せずに閉じる";
            }

            TextViewerForm.Show(this, "キー操作の一覧", common + page);
        }

        private void OnShown(object sender, EventArgs e)
        {
            string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            var missing = OcrEngine.FindMissingFiles(baseDirectory);
            if (missing.Count > 0)
            {
                string message = OcrEngine.BuildMissingFilesMessage(missing, baseDirectory);
                _pdfPage.ShowSetupProblem(message);
                _imagePage.ShowSetupProblem(message);
                _formPage.ShowSetupProblem(message);
                MessageBox.Show(this, message, "AkariOCR - 準備が必要です", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 起動直後に裏で OCRエンジン（モデル）を準備しておく（失敗しても、使うときに改めて知らせる）
            GetEngineAsync().ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_busy)
            {
                return;
            }

            DialogResult answer = MessageBox.Show(
                this,
                "読み取りの途中です。中止して終了しますか？\n元のファイルは変更されません。",
                "AkariOCR - 終了の確認",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2);

            e.Cancel = true;
            if (answer == DialogResult.Yes)
            {
                _closeAfterCancel = true;
                _pdfPage.Cancel();
                _formPage.Cancel();
            }
        }

        private void OnFormClosed(object sender, FormClosedEventArgs e)
        {
            // 次回も同じ位置・大きさで開く
            Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            Settings.WindowX = bounds.X;
            Settings.WindowY = bounds.Y;
            Settings.WindowWidth = bounds.Width;
            Settings.WindowHeight = bounds.Height;
            Settings.WindowMaximized = WindowState == FormWindowState.Maximized;
            Settings.WindowFontLevel = UiFont.Level;
            Settings.Save();
            if (_engineTask != null && _engineTask.Status == TaskStatus.RanToCompletion)
            {
                _engineTask.Result.Dispose();
            }
        }

        // ---------------- ドラッグ＆ドロップ（補助機能） ----------------

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = !_busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        private void OnDragDrop(object sender, DragEventArgs e)
        {
            if (_busy || !(e.Data.GetData(DataFormats.FileDrop) is string[] files) || files.Length == 0)
            {
                return;
            }

            if (_tabs.SelectedTab == _formTab)
            {
                _formPage.SetFiles(files.Where(f => string.Equals(Path.GetExtension(f), ".pdf", StringComparison.OrdinalIgnoreCase) || ImageTabPage.IsImageFile(f)));
                return;
            }

            string[] pdfs = files.Where(f => string.Equals(Path.GetExtension(f), ".pdf", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (pdfs.Length > 0)
            {
                _tabs.SelectedTab = _pdfTab;
                _pdfPage.SetFiles(pdfs);
                return;
            }

            string image = files.FirstOrDefault(ImageTabPage.IsImageFile);
            if (image != null)
            {
                _tabs.SelectedTab = _imageTab;
                _imagePage.ReadFile(image);
            }
        }
    }
}
