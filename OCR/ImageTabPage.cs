using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using OcrApp.Layout;
using OcrApp.Ocr;

namespace OcrApp
{
    /// <summary>
    /// 「画像の文字を読む」タブ。
    /// ブラウザーでコピーした画像や、Alt + PrintScreen で写したウィンドウを Ctrl + V で読み取る。
    /// 読み取り結果は画面内の「読み取り結果」欄に表示する（ファイルは作らない）。
    /// 読み終わっても自動で読み上げを始めたりカーソルを動かしたりはせず、
    /// 短いお知らせだけを読み上げる。結果欄へは Alt + K キーで移動する。
    /// </summary>
    public sealed class ImageTabPage : UserControl
    {
        private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" };

        private readonly MainForm _main;
        private readonly Button _pasteButton;
        private readonly Button _fileButton;
        private readonly Label _statusLabel;
        private readonly TextBox _resultBox;
        private readonly Button _copyButton;
        private readonly Button _saveButton;
        private bool _setupProblem;

        public ImageTabPage(MainForm main)
        {
            _main = main;
            AutoScroll = true;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int tab = 0;

            var intro = new Label
            {
                Text = "コピーした画像の文字を読み取ります。"
                     + "ブラウザーなどで画像をコピーしてから、Ctrl + V キーを押すか、「クリップボードの画像を読む」を押してください。"
                     + "いま開いているウィンドウの文字を読むには、そのウィンドウで Alt + PrintScreen キーを押してから、ここで同じ操作をします。",
                AutoSize = true,
                MaximumSize = new Size(UiFont.S(680), 0),
                Margin = new Padding(3, 3, 3, 10),
            };
            AddRow(layout, intro, ref tab, SizeType.AutoSize);

            var readButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            _pasteButton = new Button
            {
                Text = "クリップボードの画像を読む(&V)",
                AutoSize = true,
                AccessibleName = "クリップボードの画像を読む",
                AccessibleDescription = "コピーした画像の文字を読み取ります。このタブでは Ctrl + V キーでも同じ操作ができます。",
            };
            _pasteButton.Click += (s, e) => ReadClipboard();
            _fileButton = new Button
            {
                Text = "画像ファイルを選ぶ(&O)...",
                AutoSize = true,
                AccessibleName = "画像ファイルを選ぶ",
                AccessibleDescription = "PNG や JPEG などの画像ファイルを選んで、文字を読み取ります。",
            };
            _fileButton.Click += (s, e) => SelectFile();
            readButtons.Controls.Add(_pasteButton);
            readButtons.Controls.Add(_fileButton);
            _pasteButton.TabIndex = 0;
            _fileButton.TabIndex = 1;
            AddRow(layout, readButtons, ref tab, SizeType.AutoSize);

            _statusLabel = new Label
            {
                Text = "まだ読み取っていません。",
                AutoSize = true,
                MaximumSize = new Size(UiFont.S(680), 0),
                Margin = new Padding(3, 8, 3, 8),
            };
            AddRow(layout, _statusLabel, ref tab, SizeType.AutoSize);

            var resultLabel = new Label { Text = "読み取り結果(&K)", AutoSize = true };
            AddRow(layout, resultLabel, ref tab, SizeType.AutoSize);

            _resultBox = new TextBox
            {
                ReadOnly = true,
                Multiline = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = true,
                Dock = DockStyle.Fill,
                AccessibleName = "読み取り結果",
                AccessibleDescription = "上下の矢印キーで1行ずつ読めます。文章のまとまりの間は空行で区切っています。",
            };
            AddRow(layout, _resultBox, ref tab, SizeType.Percent);

            var resultButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            _copyButton = new Button
            {
                Text = "結果をコピー(&E)",
                AutoSize = true,
                AccessibleName = "結果をコピー",
                AccessibleDescription = "読み取り結果の文章をクリップボードにコピーします。",
            };
            _copyButton.Click += (s, e) => CopyResult();
            _saveButton = new Button
            {
                Text = "結果をテキストファイルに保存(&W)...",
                AutoSize = true,
                AccessibleName = "結果をテキストファイルに保存",
                AccessibleDescription = "読み取り結果を、メモ帳で読めるテキストファイルとして保存します。",
            };
            _saveButton.Click += (s, e) => SaveResult();
            resultButtons.Controls.Add(_copyButton);
            resultButtons.Controls.Add(_saveButton);
            _copyButton.TabIndex = 0;
            _saveButton.TabIndex = 1;
            AddRow(layout, resultButtons, ref tab, SizeType.AutoSize);

            Controls.Add(layout);
            UpdateState();
        }

        public static bool IsImageFile(string path)
        {
            return ImageExtensions.Contains(Path.GetExtension(path ?? string.Empty).ToLowerInvariant());
        }

        public void ShowSetupProblem(string message)
        {
            _setupProblem = true;
            _statusLabel.Text = "OCRの準備ができていないため、読み取りできません。";
            _resultBox.Text = message.Replace("\n", Environment.NewLine);
            UpdateState();
        }

        public void UpdateState()
        {
            bool enabled = !_main.IsBusy && !_setupProblem;
            _pasteButton.Enabled = enabled;
            _fileButton.Enabled = enabled;
        }

        /// <summary>クリップボードの画像を読み取る（Ctrl + V キーからも呼ばれる）。</summary>
        public async void ReadClipboard()
        {
            if (_main.IsBusy || _setupProblem)
            {
                Announce(_main.IsBusy ? "ほかの読み取りの途中です。終わってからお試しください。" : _statusLabel.Text);
                return;
            }

            Bitmap bitmap;
            string fileFromClipboard;
            try
            {
                bitmap = GetClipboardImage(out fileFromClipboard);
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                Announce("クリップボードを読めませんでした。少し待ってから、もう一度お試しください。");
                return;
            }

            if (bitmap == null && fileFromClipboard == null)
            {
                Announce("クリップボードに画像がありません。"
                       + "ブラウザーなどで画像をコピーするか、Alt + PrintScreen キーでウィンドウを写してから、もう一度お試しください。");
                return;
            }

            if (fileFromClipboard != null)
            {
                await RecognizeFileAsync(fileFromClipboard);
            }
            else
            {
                await RecognizeBitmapAsync(bitmap, "コピーした画像");
            }
        }

        /// <summary>画像ファイルを読み取る（ドラッグ＆ドロップからも呼ばれる）。</summary>
        public async void ReadFile(string path)
        {
            if (_main.IsBusy || _setupProblem)
            {
                return;
            }

            await RecognizeFileAsync(path);
        }

        // ---------------- 内部の処理 ----------------

        private void SelectFile()
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "読み取る画像ファイルを選んでください",
                Filter = "画像ファイル (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff",
                CheckFileExists = true,
            })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    ReadFile(dialog.FileName);
                }
            }
        }

        private async Task RecognizeFileAsync(string path)
        {
            Bitmap bitmap;
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                using (var stream = new MemoryStream(bytes))
                using (Image image = Image.FromStream(stream))
                {
                    bitmap = new Bitmap(image);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is OutOfMemoryException)
            {
                Announce($"画像ファイルを開けませんでした。{Path.GetFileName(path)}");
                return;
            }

            await RecognizeBitmapAsync(bitmap, Path.GetFileName(path));
        }

        private async Task RecognizeBitmapAsync(Bitmap bitmap, string sourceName)
        {
            OcrEngine engine;
            try
            {
                engine = await _main.GetEngineAsync();
            }
            catch (OcrEngineException ex)
            {
                bitmap.Dispose();
                _resultBox.Text = ("OCRを準備できませんでした。" + Environment.NewLine + ex.Message).Replace("\n", Environment.NewLine);
                Announce("OCRを準備できませんでした。内容は読み取り結果の欄に表示しています。");
                return;
            }

            _main.SetBusy(true);
            Announce("読み取っています。");

            try
            {
                OcrImageResult result = await Task.Run(() =>
                {
                    using (bitmap)
                    {
                        return engine.Recognize(bitmap, new RecognizeOptions { AutoRotate = _main.Settings.AutoRotate });
                    }
                });

                string text = BuildText(result, out int reviewCount);
                int lineCount = result.Lines.Count;

                _resultBox.Text = text;
                _resultBox.SelectionStart = 0;
                _resultBox.SelectionLength = 0;

                if (lineCount == 0)
                {
                    Announce($"{sourceName}から文字は見つかりませんでした。");
                }
                else
                {
                    string review = reviewCount > 0 ? $"確認が必要かもしれない文字が{reviewCount}か所あり、結果の最後に一覧があります。" : "";
                    Announce($"読み取りが終わりました。{lineCount}行あります。{review}Alt + K キーで結果に移動できます。");
                }
            }
            catch (OcrEngineException ex)
            {
                Announce("読み取りに失敗しました。" + ex.Message);
            }
            finally
            {
                _main.SetBusy(false);
            }
        }

        /// <summary>
        /// 読み順に並べ、文章のまとまりの間に空行を入れる。
        /// 確信度が低い文字があれば、最後に「確認が必要かもしれない文字」の一覧を付ける。
        /// </summary>
        private static string BuildText(OcrImageResult result, out int reviewCount)
        {
            var sb = new StringBuilder();
            var review = new StringBuilder();
            reviewCount = 0;
            int previousBlock = -1;
            int lineNumber = 0;
            foreach (OrderedLine line in ReadingOrder.FromEngine(result.Lines))
            {
                if (previousBlock >= 0 && line.BlockIndex != previousBlock)
                {
                    sb.AppendLine();
                }

                sb.AppendLine(line.Line.Text);
                previousBlock = line.BlockIndex;
                lineNumber++;

                var words = line.Line.Words;
                for (int i = 0; i < words.Count; i++)
                {
                    OcrWordInfo w = words[i];
                    if (!w.NeedsReview(ConfidencePolicy.Threshold)) continue;
                    reviewCount++;
                    string candidate = string.IsNullOrEmpty(w.SecondText) ? ""
                        : w.SecondText == OcrApp.NdlOcr.RecognizedChar.EndCandidate ? "（余分な文字かもしれません）"
                        : $"（ほかの候補「{w.SecondText}」）";
                    review.AppendLine($"{lineNumber}行目の{i + 1}文字目「{w.Text}」{candidate}：{Context(words, i)}");
                }
                if (line.Line.EndConfidence < ConfidencePolicy.Threshold)
                {
                    reviewCount++;
                    review.AppendLine($"{lineNumber}行目の終わり（文字の抜けや余分があるかもしれません）");
                }
            }

            string text = sb.ToString().TrimEnd();
            if (reviewCount > 0)
            {
                text += Environment.NewLine + Environment.NewLine
                     + "【確認が必要かもしれない文字】" + Environment.NewLine
                     + review.ToString().TrimEnd();
            }
            return text;
        }

        /// <summary>前後2文字ずつを含めた短い抜粋（どこの文字か分かるように）。</summary>
        private static string Context(IReadOnlyList<OcrWordInfo> words, int index)
        {
            var sb = new StringBuilder();
            for (int i = Math.Max(0, index - 2); i <= Math.Min(words.Count - 1, index + 2); i++)
            {
                sb.Append(words[i].Text);
            }
            return sb.ToString();
        }

        /// <summary>
        /// クリップボードから画像を取り出す。
        /// ブラウザーの「画像をコピー」（PNG 形式やビットマップ形式）と、
        /// エクスプローラーでコピーした画像ファイルに対応する。
        /// </summary>
        private static Bitmap GetClipboardImage(out string file)
        {
            file = null;

            // PNG 形式があれば優先する（透明部分を正しく扱える）
            if (Clipboard.ContainsData("PNG") && Clipboard.GetData("PNG") is MemoryStream png)
            {
                try
                {
                    using (png)
                    using (Image image = Image.FromStream(png))
                    {
                        return new Bitmap(image);
                    }
                }
                catch (ArgumentException)
                {
                    // 読めなければ次の形式を試す
                }
            }

            if (Clipboard.ContainsImage())
            {
                using (Image image = Clipboard.GetImage())
                {
                    if (image != null)
                    {
                        return new Bitmap(image);
                    }
                }
            }

            if (Clipboard.ContainsFileDropList())
            {
                StringCollection files = Clipboard.GetFileDropList();
                file = files.Cast<string>().FirstOrDefault(IsImageFile);
            }

            return null;
        }

        private void CopyResult()
        {
            if (_resultBox.TextLength == 0)
            {
                Announce("コピーする結果がありません。");
                return;
            }

            try
            {
                Clipboard.SetText(_resultBox.Text);
                Announce("読み取り結果をコピーしました。");
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                Announce("コピーできませんでした。もう一度お試しください。");
            }
        }

        private void SaveResult()
        {
            if (_resultBox.TextLength == 0)
            {
                Announce("保存する結果がありません。");
                return;
            }

            using (var dialog = new SaveFileDialog
            {
                Title = "読み取り結果の保存先",
                Filter = "テキストファイル (*.txt)|*.txt",
                FileName = "読み取り結果.txt",
                OverwritePrompt = true,
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    File.WriteAllText(dialog.FileName, _resultBox.Text, new UTF8Encoding(true));
                    Announce($"「{Path.GetFileName(dialog.FileName)}」に保存しました。");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Announce("保存できませんでした。" + ex.Message);
                }
            }
        }

        /// <summary>画面の状況欄に表示し、スクリーンリーダーにも読み上げてもらう。</summary>
        private void Announce(string message)
        {
            _statusLabel.Text = message;

            // 通知はフォーカスを受け取れる部品から出すほうが確実に読み上げられる
            Announcer.Announce(_resultBox, message);
        }

        private static void AddRow(TableLayoutPanel layout, Control control, ref int tabIndex, SizeType sizeType)
        {
            control.TabIndex = tabIndex++;
            layout.RowStyles.Add(sizeType == SizeType.Percent ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(control);
        }
    }
}
