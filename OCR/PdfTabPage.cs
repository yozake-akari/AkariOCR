using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OcrApp.Diagnostics;
using OcrApp.Ocr;
using OcrApp.Pdf;
using OcrApp.Processing;

namespace OcrApp
{
    /// <summary>
    /// 「PDFを読めるようにする」タブ。
    /// キーボードだけで操作でき、スクリーンリーダーで各部品の名前と状態が読み上げられるようにする。
    /// Tab キーでの移動順は、画面の上から下の順。
    /// </summary>
    public sealed class PdfTabPage : UserControl
    {
        private readonly MainForm _main;

        private readonly Button _selectButton;
        private readonly TextBox _selectedBox;
        private readonly Button _startButton;
        private readonly Button _cancelButton;
        private readonly ProgressBar _progressBar;
        private readonly TextBox _statusBox;
        private readonly Button _openFolderButton;
        private readonly Button _copyButton;
        private readonly Button _diagnosticsButton;

        private readonly List<string> _files = new List<string>();
        private readonly StringBuilder _diagnostics = new StringBuilder();
        private CancellationTokenSource _cancellation;
        private string _lastOutputPath;
        private int _lastAnnouncedQuarter;
        private bool _setupProblem;

        public PdfTabPage(MainForm main)
        {
            _main = main;
            AutoScroll = true;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int tab = 0;

            var intro = new Label
            {
                Text = "画像だけのPDFに文字を付けて、検索と読み上げができるPDFを作ります。"
                     + "元のPDFは変更せず、同じフォルダーに「元の名前_OCR.pdf」という名前で保存します。"
                     + "読み取りの精度やテキストファイルの保存は、設定（Alt + T）で変えられます。",
                AutoSize = true,
                MaximumSize = new Size(UiFont.S(680), 0),
                Margin = new Padding(3, 3, 3, 10),
            };
            AddRow(layout, intro, ref tab);

            _selectButton = new Button
            {
                Text = "PDFを選ぶ(&O)...",
                AutoSize = true,
                AccessibleName = "PDFを選ぶ",
                AccessibleDescription = "読み取るPDFファイルを選びます。複数のファイルを選ぶこともできます。フォルダーの中のPDFをすべて選ぶには、ファイルの一覧で Ctrl + A キーを押します。",
            };
            _selectButton.Click += (s, e) => SelectFiles();
            AddRow(layout, _selectButton, ref tab);

            _selectedBox = new TextBox
            {
                ReadOnly = true,
                Text = "まだ選んでいません",
                Dock = DockStyle.Fill,
                AccessibleName = "選んだPDF",
                Margin = new Padding(3, 3, 3, 10),
            };
            AddRow(layout, _selectedBox, ref tab);

            var runButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            _startButton = new Button
            {
                Text = "読み取りを開始(&S)",
                AutoSize = true,
                AccessibleName = "読み取りを開始",
                AccessibleDescription = "選んだPDFの読み取りを始めます。",
            };
            _startButton.Click += async (s, e) => await StartAsync();
            _cancelButton = new Button
            {
                Text = "中止(&C)",
                AutoSize = true,
                Enabled = false,
                AccessibleName = "読み取りを中止",
                AccessibleDescription = "読み取りの途中で止めます。今のページが終わったところで止まります。",
            };
            _cancelButton.Click += (s, e) => Cancel();
            runButtons.Controls.Add(_startButton);
            runButtons.Controls.Add(_cancelButton);
            _startButton.TabIndex = 0;
            _cancelButton.TabIndex = 1;
            AddRow(layout, runButtons, ref tab);

            _progressBar = new ProgressBar
            {
                Dock = DockStyle.Fill,
                Minimum = 0,
                Maximum = 100,
                Height = UiFont.S(20),
                AccessibleName = "読み取りの進み具合",
            };
            AddRow(layout, _progressBar, ref tab);

            var statusLabel = new Label { Text = "処理の状況(&K)", AutoSize = true, Margin = new Padding(3, 10, 3, 0) };
            AddRow(layout, statusLabel, ref tab);

            _statusBox = new TextBox
            {
                ReadOnly = true,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                Height = UiFont.S(160),
                AccessibleName = "処理の状況",
                AccessibleDescription = "読み取りの状況や結果、エラーの内容が表示されます。",
            };
            AddRow(layout, _statusBox, ref tab);

            var afterButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            _openFolderButton = new Button
            {
                Text = "保存先のフォルダーを開く(&F)",
                AutoSize = true,
                Enabled = false,
                AccessibleName = "保存先のフォルダーを開く",
                AccessibleDescription = "最後に保存したファイルがあるフォルダーを開き、そのファイルを選んだ状態にします。",
            };
            _openFolderButton.Click += (s, e) => OpenOutputFolder();
            _copyButton = new Button
            {
                Text = "状況をコピー(&E)",
                AutoSize = true,
                AccessibleName = "状況をコピー",
                AccessibleDescription = "処理の状況と診断情報をクリップボードにコピーします。問い合わせのときに貼り付けて使います。",
            };
            _copyButton.Click += (s, e) => CopyStatus();
            _diagnosticsButton = new Button
            {
                Text = "診断情報を表示(&D)",
                AutoSize = true,
                AccessibleName = "診断情報を表示",
                AccessibleDescription = "パソコンの環境やモデルのファイルの情報を、処理の状況に表示します。",
            };
            _diagnosticsButton.Click += (s, e) => ShowDiagnostics();
            afterButtons.Controls.Add(_openFolderButton);
            afterButtons.Controls.Add(_copyButton);
            afterButtons.Controls.Add(_diagnosticsButton);
            _openFolderButton.TabIndex = 0;
            _copyButton.TabIndex = 1;
            _diagnosticsButton.TabIndex = 2;
            AddRow(layout, afterButtons, ref tab);

            Controls.Add(layout);
            AppendStatus("PDFを選んでから、「読み取りを開始」を押してください。");
            UpdateState();
        }

        // ---------------- 外から呼ばれる操作 ----------------

        public void SetFiles(IEnumerable<string> files)
        {
            // 処理する順番は、エクスプローラーの名前順と同じにする（2 は 10 より前）
            _files.Clear();
            _files.AddRange(files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, Common.NaturalFileComparer.Instance));

            if (_files.Count == 0)
            {
                _selectedBox.Text = "まだ選んでいません";
            }
            else if (_files.Count == 1)
            {
                _selectedBox.Text = Path.GetFileName(_files[0]);
            }
            else
            {
                _selectedBox.Text = $"{_files.Count}件（{Path.GetFileName(_files[0])} ほか）";
            }

            string message = _files.Count == 0
                ? "PDFは選ばれていません。"
                : $"{_selectedBox.Text}を選びました。「読み取りを開始」を押すと始まります。";
            AppendStatus(message);
            Announcer.Announce(_statusBox, message);
            UpdateState();
        }

        public void Cancel()
        {
            if (_cancellation != null && !_cancellation.IsCancellationRequested)
            {
                _cancellation.Cancel();
                _cancelButton.Enabled = false;
                const string message = "中止しています。今のページが終わりしだい止まります。";
                AppendStatus(message);
                Announcer.Announce(_statusBox, message);
            }
        }

        public void ShowSetupProblem(string message)
        {
            _setupProblem = true;
            _statusBox.Text = message.Replace("\n", Environment.NewLine);
            UpdateState();
        }

        public void UpdateState()
        {
            bool busy = _main.IsBusy;
            bool running = _cancellation != null;
            _selectButton.Enabled = !busy;
            // PDFを選ぶ前でも押せるようにしておく（無効なボタンは Tab キーで飛ばされ、存在に気づきにくいため）
            _startButton.Enabled = !busy && !_setupProblem;
            _cancelButton.Enabled = running && !_cancellation.IsCancellationRequested;
            _openFolderButton.Enabled = _lastOutputPath != null;
        }

        // ---------------- 内部の処理 ----------------

        private void SelectFiles()
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "読み取るPDFを選んでください",
                Filter = "PDFファイル (*.pdf)|*.pdf",
                Multiselect = true,
                CheckFileExists = true,
            })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    SetFiles(dialog.FileNames);
                    _startButton.Focus();
                }
            }
        }

        private async Task StartAsync()
        {
            if (_main.IsBusy)
            {
                return;
            }

            if (_files.Count == 0)
            {
                const string message = "先にPDFを選んでください。Alt + O キーで選べます。";
                AppendStatus(message);
                Announcer.Announce(_statusBox, message);
                return;
            }

            OcrEngine engine;
            try
            {
                engine = await _main.GetEngineAsync();
            }
            catch (OcrEngineException ex)
            {
                ReportEngineProblem(ex);
                return;
            }

            List<string> files = _files.ToList();
            var options = new PdfOcrOptions
            {
                Dpi = _main.Settings.HighAccuracy ? 300 : 150,
                AnalyzeLayout = true,
                SaveText = _main.Settings.SaveText,
                SaveDaisy = _main.Settings.SaveDaisy,
                ForceOcrOnPagesWithText = _main.Settings.AddTextToPagesWithText,
                CreateTags = true,
                SaveReadingOrderImage = false,
                AutoRotate = _main.Settings.AutoRotate,
            };

            _cancellation = new CancellationTokenSource();
            CancellationToken token = _cancellation.Token;
            _main.SetBusy(true);
            _progressBar.Value = 0;
            _lastAnnouncedQuarter = 0;
            _statusBox.Clear();
            _diagnostics.Clear();
            _diagnostics.AppendLine(EnvironmentInfo.Collect(AppDomain.CurrentDomain.BaseDirectory));

            string startMessage = files.Count == 1
                ? "読み取りを始めました。"
                : $"{files.Count}件のPDFの読み取りを始めました。";
            AppendStatus(startMessage);
            Announcer.Announce(_statusBox, startMessage);

            int succeeded = 0;
            int failed = 0;
            bool canceled = false;

            try
            {
                for (int i = 0; i < files.Count; i++)
                {
                    string file = files[i];
                    string name = Path.GetFileName(file);
                    string prefix = files.Count > 1 ? $"{i + 1}件目（{name}）：" : string.Empty;
                    _diagnostics.AppendLine().AppendLine("PDF：" + name);

                    int fileIndex = i;
                    var progress = new Progress<PdfOcrProgress>(p => OnProgress(fileIndex, files.Count, p));
                    var job = new PdfOcrJob(engine, line => AppendDiagnosticFromAnyThread(line));

                    try
                    {
                        PdfOcrResult result = await Task.Run(() => job.RunAsync(file, options, progress, token));
                        succeeded++;
                        ReportResult(prefix, name, result);
                    }
                    catch (OperationCanceledException)
                    {
                        canceled = true;
                        break;
                    }
                    catch (PdfProcessingException ex)
                    {
                        failed++;
                        ReportFailure(prefix, name, ex.Message, ex);
                    }
                    catch (OcrEngineException ex)
                    {
                        failed++;
                        ReportFailure(prefix, name, ex.Message, ex);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        failed++;
                        ReportFailure(prefix, name, "ファイルの読み書きに失敗しました：" + ex.Message, ex);
                    }
                }
            }
            finally
            {
                _cancellation.Dispose();
                _cancellation = null;
                _main.SetBusy(false);
            }

            string finalMessage;
            if (canceled)
            {
                finalMessage = "読み取りを中止しました。元のPDFは変更していません。";
            }
            else if (failed == 0)
            {
                _progressBar.Value = 100;
                finalMessage = files.Count == 1 ? "完了しました。" : $"すべて完了しました。{succeeded}件を処理しました。";
            }
            else
            {
                finalMessage = $"終わりました。成功 {succeeded}件、失敗 {failed}件です。失敗の内容は処理の状況に表示しています。";
            }

            AppendStatus(finalMessage);
            Announcer.Announce(_statusBox, finalMessage);
            UpdateState();
        }

        private void OnProgress(int fileIndex, int fileCount, PdfOcrProgress p)
        {
            double fileFraction = 0;
            if (p.PageCount > 0 && p.PageNumber > 0)
            {
                fileFraction = (p.PageNumber - 1) / (double)p.PageCount;
            }

            int percent = (int)Math.Round((fileIndex + fileFraction) * 100.0 / fileCount);
            percent = Math.Max(0, Math.Min(100, percent));
            _progressBar.Value = percent;
            _main.SetProgressTitle(percent);

            // 読み上げは 25% ごとの節目だけにする
            int quarter = percent / 25;
            if (quarter > _lastAnnouncedQuarter && quarter < 4)
            {
                _lastAnnouncedQuarter = quarter;
                Announcer.Announce(_statusBox, $"{quarter * 25}パーセント");
            }
        }

        private void ReportResult(string prefix, string name, PdfOcrResult result)
        {
            if (result.AllPagesHaveText)
            {
                AppendStatus($"{prefix}{name} は、すべてのページに既に文字があるため、新しいPDFは作りませんでした。このPDFはそのまま検索や読み上げができる可能性があります。");
                return;
            }

            _lastOutputPath = result.OutputPdfPath;
            var sb = new StringBuilder();
            sb.Append($"{prefix}完了しました。「{Path.GetFileName(result.OutputPdfPath)}」として保存しました。");
            sb.Append($"（{result.PageCount}ページ、{result.Elapsed.TotalSeconds:0}秒）");

            if (result.OutputDaisyPath != null)
            {
                sb.Append($"DAISY は「{Path.GetFileName(result.OutputDaisyPath)}」フォルダーに保存しました。");
            }

            if (result.OutputTextPath != null)
            {
                sb.Append($"本文は「{Path.GetFileName(result.OutputTextPath)}」にも保存しました。");
            }

            if (result.SkippedPagesWithText.Count > 0)
            {
                sb.Append($"既に文字があった {string.Join("、", result.SkippedPagesWithText)} ページには、文字を追加していません。");
            }

            if (result.ReviewLineCount > 0)
            {
                sb.Append($"確信度が低く、確認したほうがよい文字を含む行が {result.ReviewLineCount} 行あります。");
            }

            if (result.FailedPages.Count > 0)
            {
                sb.Append($"{string.Join("、", result.FailedPages)} ページは読み取れませんでした。");
            }

            if (!result.Tagged && result.TagSkippedReason != null)
            {
                sb.Append("読み上げ用の構造情報は付けていません。" + result.TagSkippedReason);
            }

            AppendStatus(sb.ToString());
        }

        private void ReportFailure(string prefix, string name, string message, Exception ex)
        {
            AppendStatus($"{prefix}{name} を処理できませんでした。{message}");
            _diagnostics.AppendLine("--- エラーの詳細 ---").AppendLine(ex.ToString());
        }

        private void ReportEngineProblem(OcrEngineException ex)
        {
            string message = "OCRを準備できませんでした。" + Environment.NewLine + ex.Message.Replace("\n", Environment.NewLine);
            _statusBox.Text = message;
            _diagnostics.AppendLine(ex.ToString());
            Announcer.Announce(_statusBox, "OCRを準備できませんでした。内容は処理の状況に表示しています。");
            _statusBox.Focus();
        }

        private void OpenOutputFolder()
        {
            if (_lastOutputPath == null || !File.Exists(_lastOutputPath))
            {
                AppendStatus("保存したファイルが見つかりません。");
                return;
            }

            // エクスプローラーで保存先フォルダーを開き、保存したファイルを選んだ状態にする
            // （このプログラムが外部のプログラムを起動するのは、この1か所だけ）
            Process.Start("explorer.exe", $"/select,\"{_lastOutputPath}\"");
        }

        private void CopyStatus()
        {
            string text = "【処理の状況】" + Environment.NewLine + _statusBox.Text
                + Environment.NewLine + Environment.NewLine
                + "【診断情報】" + Environment.NewLine + (_diagnostics.Length > 0
                    ? _diagnostics.ToString()
                    : EnvironmentInfo.Collect(AppDomain.CurrentDomain.BaseDirectory));
            try
            {
                Clipboard.SetText(text);
                Announcer.Announce(_statusBox, "処理の状況をコピーしました。");
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                Announcer.Announce(_statusBox, "コピーできませんでした。もう一度お試しください。");
            }
        }

        private void ShowDiagnostics()
        {
            AppendStatus("【診断情報】" + Environment.NewLine + EnvironmentInfo.Collect(AppDomain.CurrentDomain.BaseDirectory));
            Announcer.Announce(_statusBox, "診断情報を処理の状況に表示しました。");
        }

        private void AppendStatus(string message)
        {
            if (_statusBox.TextLength > 0)
            {
                _statusBox.AppendText(Environment.NewLine);
            }

            _statusBox.AppendText(message.Replace("\n", Environment.NewLine));
        }

        /// <summary>処理中の詳しい記録（本文は含まない）。画面には出さず、「状況をコピー」で取り出せる。</summary>
        private void AppendDiagnosticFromAnyThread(string line)
        {
            if (IsDisposed)
            {
                return;
            }

            BeginInvoke(new Action(() => _diagnostics.AppendLine(line)));
        }

        private static void AddRow(TableLayoutPanel layout, Control control, ref int tabIndex)
        {
            control.TabIndex = tabIndex++;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(control);
        }
    }
}
