using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OcrApp.Forms;
using OcrApp.Ocr;
using OcrApp.Pdf;

namespace OcrApp
{
    /// <summary>
    /// 「帳票から抜き出す」タブ（実行用の画面）。
    /// 帳票や一覧表から、テンプレートで決めた項目の文字を読み取り、Excel に貼れる形やCSVで取り出す。
    ///
    /// この画面には、ファイルとテンプレートを選んで実行するための操作だけを置く。
    /// テンプレート（読み取る項目の設定）は、別の画面（TemplateEditorForm）で作る・編集する。
    /// こうすることで、Tab キーで回る部品を少なくしている。
    /// </summary>
    public sealed class FormTabPage : UserControl
    {
        private static readonly string[] OrderNames = { "ファイル名順", "更新日時の古い順", "更新日時の新しい順" };

        private readonly MainForm _main;
        private readonly Button _selectButton;
        private readonly Button _folderButton;
        private readonly TextBox _selectedBox;
        private readonly ComboBox _orderCombo;
        private readonly ListBox _fileList;
        private readonly ComboBox _templateCombo;
        private readonly Button _newTemplateButton;
        private readonly Button _editTemplateButton;
        private readonly Button _deleteTemplateButton;
        private readonly Button _startButton;
        private readonly Button _cancelButton;
        private readonly Label _statusLabel;
        private readonly DataGridView _resultGrid;
        private readonly Button _copyButton;
        private readonly Button _saveCsvButton;

        private readonly List<string> _files = new List<string>();
        private readonly Button _reviewButton;
        private List<string> _lastHeader = new List<string>();
        private List<ResultRow> _lastRows = new List<ResultRow>();
        private CancellationTokenSource _cancellation;
        private bool _setupProblem;
        private bool _loadingTemplates;

        public FormTabPage(MainForm main)
        {
            _main = main;

            var top = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int tab = 0;

            var intro = new Label
            {
                Text = "帳票や一覧表から、テンプレートで決めた項目の文字を読み取り、Excel に貼り付けたりCSVで保存したりします。"
                     + "読み取る項目は、テンプレートの編集画面で決めます。",
                AutoSize = true,
                MaximumSize = new Size(UiFont.S(700), 0),
                Margin = new Padding(3, 3, 3, 8),
            };
            AddRow(top, intro, ref tab);

            _selectButton = new Button
            {
                Text = "PDF・画像を選ぶ(&O)...",
                AutoSize = true,
                AccessibleName = "PDF・画像を選ぶ",
                AccessibleDescription = "読み取るPDFや画像を選びます。複数選べます。",
            };
            _selectButton.Click += (s, e) => SelectFiles();
            _folderButton = new Button
            {
                Text = "フォルダーごと選ぶ(&F)...",
                AutoSize = true,
                AccessibleName = "フォルダーごと選ぶ",
                AccessibleDescription = "フォルダーを選ぶと、その中のPDFと画像をすべて読み取ります。中のフォルダーの中までは読みません。",
            };
            _folderButton.Click += (s, e) => SelectFolder();
            var selectButtons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            selectButtons.Controls.Add(_selectButton);
            selectButtons.Controls.Add(_folderButton);
            _selectButton.TabIndex = 0;
            _folderButton.TabIndex = 1;
            AddRow(top, selectButtons, ref tab);

            _selectedBox = new TextBox { ReadOnly = true, Text = "まだ選んでいません", Dock = DockStyle.Fill, AccessibleName = "選んだファイル" };
            AddRow(top, _selectedBox, ref tab);

            AddRow(top, new Label { Text = "処理する順番(&J)", AutoSize = true, Margin = new Padding(3, 6, 3, 0) }, ref tab);
            _orderCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = UiFont.S(260),
                AccessibleName = "処理する順番",
                AccessibleDescription = "結果の行は、この順番で並びます。ファイル名順では、数字は数の大きさで並べます（2 は 10 より前）。",
            };
            _orderCombo.Items.AddRange(OrderNames.Cast<object>().ToArray());
            _orderCombo.SelectedIndex = Math.Max(0, Math.Min(OrderNames.Length - 1, _main.Settings.FormFileOrder));
            _orderCombo.SelectedIndexChanged += (s, e) =>
            {
                _main.Settings.FormFileOrder = _orderCombo.SelectedIndex;
                SetFiles(_files.ToList(), announce: false);
            };
            AddRow(top, _orderCombo, ref tab);

            _fileList = new ListBox
            {
                Dock = DockStyle.Fill,
                Height = UiFont.S(80),
                HorizontalScrollbar = true,
                AccessibleName = "処理するファイルの一覧（処理する順番）",
                AccessibleDescription = "上から順に処理します。上下の矢印キーで確認できます。",
            };
            AddRow(top, _fileList, ref tab);

            AddRow(top, new Label { Text = "テンプレート(&P)", AutoSize = true, Margin = new Padding(3, 10, 3, 0) }, ref tab);
            _templateCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = UiFont.S(360),
                AccessibleName = "テンプレート",
                AccessibleDescription = "読み取る項目を決めたテンプレートを選びます。",
            };
            _templateCombo.SelectedIndexChanged += (s, e) => UpdateState();
            AddRow(top, _templateCombo, ref tab);

            var templateButtons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            _newTemplateButton = new Button
            {
                Text = "テンプレートを作る(&N)...",
                AutoSize = true,
                AccessibleName = "テンプレートを作る",
                AccessibleDescription = "新しいテンプレートの編集画面を開きます。選んだファイルの1つ目が見本になります。",
            };
            _newTemplateButton.Click += (s, e) => OpenEditor(null);
            _editTemplateButton = new Button
            {
                Text = "テンプレートを編集(&M)...",
                AutoSize = true,
                AccessibleName = "テンプレートを編集",
                AccessibleDescription = "選んでいるテンプレートの編集画面を開きます。",
            };
            _editTemplateButton.Click += (s, e) => OpenEditor(SelectedTemplate);
            _deleteTemplateButton = new Button
            {
                Text = "テンプレートを削除(&D)",
                AutoSize = true,
                AccessibleName = "テンプレートを削除",
                AccessibleDescription = "選んでいるテンプレートを一覧から消します。PDFや画像のファイルは消えません。",
            };
            _deleteTemplateButton.Click += (s, e) => DeleteTemplate();
            templateButtons.Controls.Add(_newTemplateButton);
            templateButtons.Controls.Add(_editTemplateButton);
            templateButtons.Controls.Add(_deleteTemplateButton);
            _newTemplateButton.TabIndex = 0;
            _editTemplateButton.TabIndex = 1;
            _deleteTemplateButton.TabIndex = 2;
            AddRow(top, templateButtons, ref tab);

            var runButtons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
            _startButton = new Button
            {
                Text = "抜き出しを開始(&S)",
                AutoSize = true,
                AccessibleName = "抜き出しを開始",
                AccessibleDescription = "選んだすべてのファイル・ページから、テンプレートの項目の文字を読み取ります。",
            };
            _startButton.Click += async (s, e) => await StartAsync();
            _cancelButton = new Button
            {
                Text = "中止(&C)",
                AutoSize = true,
                Enabled = false,
                AccessibleName = "抜き出しを中止",
            };
            _cancelButton.Click += (s, e) => Cancel();
            runButtons.Controls.Add(_startButton);
            runButtons.Controls.Add(_cancelButton);
            _startButton.TabIndex = 0;
            _cancelButton.TabIndex = 1;
            AddRow(top, runButtons, ref tab);

            _statusLabel = new Label { Text = string.Empty, AutoSize = true, MaximumSize = new Size(UiFont.S(700), 0), Margin = new Padding(3, 6, 3, 3) };
            AddRow(top, _statusLabel, ref tab);

            // ---- 下：結果 ----
            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var resultLabel = new Label { Text = "抜き出した結果。セルを選んで直せます(&K)", AutoSize = true };
            _resultGrid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false, // 確認・修正画面と行の対応を保つため、行の削除はExcelで行う
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
                StandardTab = true,
                AccessibleName = "抜き出した結果",
                AccessibleDescription = "矢印キーでセルを移動します。F2 キーでセルの内容を直せます。Tab キーで次の部品へ移ります。",
            };
            var resultButtons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            _copyButton = new Button
            {
                Text = "Excel用にコピー(&E)",
                AutoSize = true,
                AccessibleName = "Excel用にコピー",
                AccessibleDescription = "結果をタブ区切りでコピーします。Excel のセルを選んで Ctrl + V キーを押すと、列に分かれて貼り付けられます。",
            };
            _copyButton.Click += (s, e) => CopyForExcel();
            _saveCsvButton = new Button
            {
                Text = "CSVで保存(&W)...",
                AutoSize = true,
                AccessibleName = "CSVで保存",
                AccessibleDescription = "結果をCSVファイルとして保存します。Excel で文字化けしない形式で保存します。",
            };
            _saveCsvButton.Click += (s, e) => SaveCsv();
            _reviewButton = new Button
            {
                Text = "確認・修正(&R)...",
                AutoSize = true,
                AccessibleName = "確認・修正",
                AccessibleDescription = "読み間違いの可能性がある項目を1つずつ、元の画像の拡大と一緒に確かめて直す画面を開きます。",
            };
            _reviewButton.Click += (s, e) => OpenReview();
            resultButtons.Controls.Add(_reviewButton);
            resultButtons.Controls.Add(_copyButton);
            resultButtons.Controls.Add(_saveCsvButton);
            _reviewButton.TabIndex = 0;
            _copyButton.TabIndex = 1;
            _saveCsvButton.TabIndex = 2;

            resultLabel.TabIndex = 0;
            _resultGrid.TabIndex = 1;
            resultButtons.TabIndex = 2;
            bottom.Controls.Add(resultLabel, 0, 0);
            bottom.Controls.Add(_resultGrid, 0, 1);
            bottom.Controls.Add(resultButtons, 0, 2);

            var outer = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, TabStop = false };
            outer.Panel1.Controls.Add(top);
            outer.Panel2.Controls.Add(bottom);
            Controls.Add(outer);

            Load += (s, e) =>
            {
                try
                {
                    outer.SplitterDistance = Math.Max(200, (int)(outer.Height * 0.55));
                }
                catch (ArgumentException)
                {
                    // 画面が小さすぎる場合は既定の位置のままにする
                }
            };

            RefreshTemplateList(null);
            UpdateState();
        }

        // ---------------- 外から呼ばれる操作 ----------------

        public void ShowSetupProblem(string message)
        {
            _setupProblem = true;
            _statusLabel.Text = "OCRの準備ができていないため、読み取りできません。";
            UpdateState();
        }

        public void UpdateState()
        {
            bool busy = _main.IsBusy;
            bool hasTemplate = SelectedTemplate != null;
            _selectButton.Enabled = !busy;
            _folderButton.Enabled = !busy;
            _orderCombo.Enabled = !busy;
            _templateCombo.Enabled = !busy;
            _newTemplateButton.Enabled = !busy;
            _editTemplateButton.Enabled = !busy && hasTemplate;
            _deleteTemplateButton.Enabled = !busy && hasTemplate;
            _startButton.Enabled = !busy && !_setupProblem;
            _cancelButton.Enabled = _cancellation != null && !_cancellation.IsCancellationRequested;
            _reviewButton.Enabled = !busy && _lastRows.Count > 0;
        }

        public void Cancel()
        {
            if (_cancellation != null && !_cancellation.IsCancellationRequested)
            {
                _cancellation.Cancel();
                Announce("中止しています。今のページが終わりしだい止まります。");
                UpdateState();
            }
        }

        public void SetFiles(IEnumerable<string> files) => SetFiles(files, announce: true);

        private void SetFiles(IEnumerable<string> files, bool announce)
        {
            List<string> sorted = SortFiles(files.Distinct(StringComparer.OrdinalIgnoreCase));
            _files.Clear();
            _files.AddRange(sorted);

            _fileList.BeginUpdate();
            _fileList.Items.Clear();
            for (int i = 0; i < _files.Count; i++)
            {
                _fileList.Items.Add($"{i + 1}. {Path.GetFileName(_files[i])}");
            }

            _fileList.EndUpdate();

            _selectedBox.Text = _files.Count == 0 ? "まだ選んでいません"
                : _files.Count == 1 ? Path.GetFileName(_files[0])
                : $"{_files.Count}件（{Path.GetFileName(_files[0])} ほか）";

            if (announce)
            {
                Announce(_files.Count == 0 ? "読み取れるファイルがありませんでした。" : $"{_selectedBox.Text}を選びました。{OrderNames[_orderCombo.SelectedIndex]}で処理します。");
            }
        }

        private List<string> SortFiles(IEnumerable<string> files)
        {
            switch (_orderCombo.SelectedIndex)
            {
                case 1:
                    return files.OrderBy(SafeLastWriteTime).ThenBy(f => f, Common.NaturalFileComparer.Instance).ToList();
                case 2:
                    return files.OrderByDescending(SafeLastWriteTime).ThenBy(f => f, Common.NaturalFileComparer.Instance).ToList();
                default:
                    return files.OrderBy(f => f, Common.NaturalFileComparer.Instance).ToList();
            }
        }

        private static DateTime SafeLastWriteTime(string path)
        {
            try
            {
                return File.GetLastWriteTime(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                return DateTime.MinValue;
            }
        }

        private void SelectFolder()
        {
            using (var dialog = new FolderBrowserDialog
            {
                Description = "読み取るPDFや画像が入っているフォルダーを選んでください。",
                ShowNewFolderButton = false,
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    // 読み取り専用で一覧を取得するだけ（中のフォルダーは見ない）
                    IEnumerable<string> files = Directory.EnumerateFiles(dialog.SelectedPath)
                        .Where(f => FormSample.SupportedExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()));
                    SetFiles(files);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Announce("フォルダーの中身を読めませんでした。" + ex.Message);
                }
            }
        }

        private void SelectFiles()
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "読み取るPDFまたは画像を選んでください",
                Filter = FormSample.FileFilter,
                Multiselect = true,
                CheckFileExists = true,
            })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    SetFiles(dialog.FileNames);
                }
            }
        }

        // ---------------- テンプレート ----------------

        private FormTemplate SelectedTemplate
        {
            get
            {
                string name = _templateCombo.SelectedItem as string;
                return _main.Settings.FormTemplates.FirstOrDefault(t => t.Name == name);
            }
        }

        private void RefreshTemplateList(string selectName)
        {
            _loadingTemplates = true;
            try
            {
                _templateCombo.Items.Clear();
                foreach (FormTemplate t in _main.Settings.FormTemplates)
                {
                    _templateCombo.Items.Add(t.Name);
                }

                if (_templateCombo.Items.Count > 0)
                {
                    int index = selectName == null ? 0 : Math.Max(0, _templateCombo.Items.IndexOf(selectName));
                    _templateCombo.SelectedIndex = index;
                }
            }
            finally
            {
                _loadingTemplates = false;
            }

            _templateCombo.AccessibleDescription = _templateCombo.Items.Count == 0
                ? "テンプレートはまだありません。テンプレートを作るボタンで作ってください。"
                : "読み取る項目を決めたテンプレートを選びます。";
            UpdateState();
        }

        /// <summary>テンプレートの編集画面を開く（template が null なら新しく作る）。</summary>
        private void OpenEditor(FormTemplate template)
        {
            if (_main.IsBusy || _loadingTemplates)
            {
                return;
            }

            string saved = TemplateEditorForm.Edit(_main, template, _files.FirstOrDefault());
            if (saved != null)
            {
                RefreshTemplateList(saved);
                Announce($"テンプレート「{saved}」を保存しました。");
            }
        }

        private void DeleteTemplate()
        {
            FormTemplate template = SelectedTemplate;
            if (template == null)
            {
                Announce("削除するテンプレートを選んでください。");
                return;
            }

            DialogResult answer = MessageBox.Show(this, $"テンプレート「{template.Name}」を一覧から削除しますか？\nPDFや画像のファイルは削除されません。", "テンプレートの削除",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes)
            {
                return;
            }

            _main.Settings.FormTemplates.Remove(template);
            _main.Settings.Save();
            RefreshTemplateList(null);
            Announce($"テンプレート「{template.Name}」を削除しました。");
        }

        // ---------------- 抜き出し ----------------

        private async Task StartAsync()
        {
            if (_main.IsBusy)
            {
                return;
            }

            FormTemplate template = SelectedTemplate;
            if (_files.Count == 0)
            {
                Announce("先にPDFや画像を選んでください。Alt + O キーで選べます。");
                return;
            }

            if (template == null)
            {
                Announce("テンプレートがありません。Alt + N キーでテンプレートを作ってください。");
                return;
            }

            List<FormField> fields = template.Fields.Where(f => f.IsUsable).ToList();
            if (fields.Count == 0)
            {
                Announce("このテンプレートには、読み取れる項目がありません。Alt + M キーで編集してください。");
                return;
            }

            OcrEngine engine;
            try
            {
                engine = await _main.GetEngineAsync();
            }
            catch (OcrEngineException ex)
            {
                Announce("OCRを準備できませんでした。" + ex.Message);
                return;
            }

            FormMode mode = template.Mode;
            bool includeSource = template.IncludeSource;
            List<string> files = _files.ToList();

            var header = new List<string>();
            if (includeSource)
            {
                header.Add("ファイル");
                header.Add("ページ");
            }

            header.AddRange(fields.Select(f => f.Name));
            bool headingInTable = mode == FormMode.Table && fields.Any(f => f.UsesHeading);
            bool needsRaster = fields.Any(f => f.Kind == FieldKind.Checkbox);
            bool sampleVertical = template.SampleVertical;

            _cancellation = new CancellationTokenSource();
            CancellationToken token = _cancellation.Token;
            _main.SetBusy(true);
            Announce("抜き出しを始めました。");

            var progress = new Progress<string>(message =>
            {
                _statusLabel.Text = message;
            });

            var rows = new List<ResultRow>();
            var errors = new List<string>();
            bool canceled = false;

            try
            {
                await Task.Run(async () =>
                {
                    foreach (string file in files)
                    {
                        string name = Path.GetFileName(file);
                        try
                        {
                            if (FormSample.IsPdf(file))
                            {
                                byte[] bytes = PdfSourceFile.Read(file);
                                using (PdfPageRenderer renderer = await PdfPageRenderer.OpenAsync(bytes))
                                {
                                    for (int p = 1; p <= renderer.PageCount; p++)
                                    {
                                        token.ThrowIfCancellationRequested();
                                        ((IProgress<string>)progress).Report($"{name} の {p} / {renderer.PageCount} ページを読み取っています。");
                                        RenderedPdfPage page = await renderer.RenderPageAsync(p, FormSample.OcrDpi, token);
                                        OcrImageResult ocr = FormPageReader.Read(o => engine.Recognize(page.Image, o), fields, sampleVertical, true);
                                        PageRaster raster = needsRaster ? PageRaster.FromPageImage(page.Image).Rotate(ocr.Rotation) : null;
                                        AddRows(rows, ocr, raster, fields, mode, includeSource, file, p);
                                        GC.Collect();
                                    }
                                }
                            }
                            else
                            {
                                token.ThrowIfCancellationRequested();
                                ((IProgress<string>)progress).Report($"{name} を読み取っています。");
                                using (Bitmap bitmap = FormSample.LoadImageFile(file))
                                {
                                    OcrImageResult ocr = FormPageReader.Read(o => engine.Recognize(bitmap, o), fields, sampleVertical, true);
                                    PageRaster raster = needsRaster ? PageRaster.FromBitmap(bitmap).Rotate(ocr.Rotation) : null;
                                    AddRows(rows, ocr, raster, fields, mode, includeSource, file, 1);
                                }
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex) when (ex is PdfProcessingException || ex is OcrEngineException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
                        {
                            errors.Add($"{name}：{ex.Message}");
                        }
                    }
                }, token);
            }
            catch (OperationCanceledException)
            {
                canceled = true;
            }
            finally
            {
                _cancellation.Dispose();
                _cancellation = null;
                _main.SetBusy(false);
            }

            int reviewRows = ShowResult(header, rows);
            UpdateState(); // 結果ができてから、ボタン（確認・修正など）を使えるようにする

            string message = canceled
                ? $"中止しました。それまでに読み取った {rows.Count} 行を表示しています。"
                : $"抜き出しが終わりました。{rows.Count} 行です。Alt + K キーで結果に移動できます。";
            if (reviewRows > 0)
            {
                message += $" 確認が必要かもしれない項目を含む行が {reviewRows} 行あります。Alt + R キーの確認・修正画面で、1つずつ確かめて直せます。";
            }

            if (headingInTable)
            {
                message += " 一覧表では、見出しで指定した項目は読み取れないため空欄になっています。";
            }
            if (errors.Count > 0)
            {
                message += $" 読み取れなかったファイルが {errors.Count} 件あります。" + string.Join(" ", errors);
            }

            Announce(message);
        }

        private static void AddRows(List<ResultRow> rows, OcrImageResult ocr, PageRaster raster, List<FormField> fields, FormMode mode, bool includeSource, string filePath, int pageNumber)
        {
            IEnumerable<FieldResult[]> extracted = mode == FormMode.PerPage
                ? new[] { FormExtractor.ExtractPerPage(ocr, fields, raster) }
                : (IEnumerable<FieldResult[]>)FormExtractor.ExtractTable(ocr, fields, raster);

            string[] names = fields.Select(f => f.Name).ToArray();
            foreach (FieldResult[] results in extracted)
            {
                string[] cells = results.Select(r => r.Text).ToArray();
                bool[] review = results.Select(r => r.NeedsReview).ToArray();
                if (includeSource)
                {
                    cells = new[] { Path.GetFileName(filePath), pageNumber.ToString(CultureInfo.InvariantCulture) }.Concat(cells).ToArray();
                    review = new[] { false, false }.Concat(review).ToArray();
                }

                rows.Add(new ResultRow
                {
                    FilePath = filePath,
                    Page = pageNumber,
                    SourceColumns = includeSource ? 2 : 0,
                    Cells = cells,
                    Results = results,
                    FieldNames = names,
                    Fields = fields.ToArray(),
                    Rotation = ocr.Rotation,
                    Review = review,
                });
            }
        }

        /// <summary>
        /// 結果を表に表示する。確認が必要な項目があれば、最後に「要確認」の列を付け、そのセルの背景に色を付ける。
        /// 要確認の項目を含む行の数を返す。
        /// </summary>
        private int ShowResult(List<string> header, List<ResultRow> rows)
        {
            _lastHeader = header;
            _lastRows = rows;
            _resultGrid.Columns.Clear();
            foreach (string h in header)
            {
                _resultGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = h, SortMode = DataGridViewColumnSortMode.NotSortable });
            }

            int reviewRows = rows.Count(r => r.HasReview);
            bool reviewColumn = reviewRows > 0 || rows.Any(r => r.Results.Any(x => x.NeedsReview));
            if (reviewColumn)
            {
                _resultGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "要確認", SortMode = DataGridViewColumnSortMode.NotSortable });
            }

            Color reviewBack = SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(255, 235, 140);
            Color reviewFore = SystemInformation.HighContrast ? SystemColors.HighlightText : Color.Black;
            foreach (ResultRow row in rows)
            {
                object[] values = reviewColumn
                    ? row.Cells.Cast<object>().Concat(new object[] { row.ReviewNote }).ToArray()
                    : row.Cells.Cast<object>().ToArray();
                int index = _resultGrid.Rows.Add(values);
                for (int c = 0; c < row.Review.Length; c++)
                {
                    if (row.Review[c])
                    {
                        DataGridViewCell cell = _resultGrid.Rows[index].Cells[c];
                        cell.Style.BackColor = reviewBack;
                        cell.Style.ForeColor = reviewFore;
                        cell.ToolTipText = "確認が必要かもしれません";
                    }
                }
            }

            return reviewRows;
        }

        private List<string> ResultHeader() =>
            _resultGrid.Columns.Cast<DataGridViewColumn>().Select(c => c.HeaderText).ToList();

        private List<string[]> ResultRows()
        {
            _resultGrid.EndEdit();
            return _resultGrid.Rows.Cast<DataGridViewRow>()
                .Where(r => !r.IsNewRow)
                .Select(r => r.Cells.Cast<DataGridViewCell>().Select(c => Convert.ToString(c.Value) ?? string.Empty).ToArray())
                .ToList();
        }

        private void CopyForExcel()
        {
            if (_resultGrid.Columns.Count == 0)
            {
                Announce("コピーする結果がありません。");
                return;
            }

            try
            {
                Clipboard.SetText(TableText.ToTsv(ResultHeader(), ResultRows()));
                Announce("結果をコピーしました。Excel のセルを選んで Ctrl + V キーで貼り付けられます。");
            }
            catch (ExternalException)
            {
                Announce("コピーできませんでした。もう一度お試しください。");
            }
        }

        private void SaveCsv()
        {
            if (_resultGrid.Columns.Count == 0)
            {
                Announce("保存する結果がありません。");
                return;
            }

            using (var dialog = new SaveFileDialog
            {
                Title = "CSVの保存先",
                Filter = "CSVファイル (*.csv)|*.csv",
                FileName = "抜き出し結果.csv",
                OverwritePrompt = true,
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    // BOM 付き UTF-8：Excel で開いても文字化けしない
                    File.WriteAllText(dialog.FileName, TableText.ToCsv(ResultHeader(), ResultRows()), new UTF8Encoding(true));
                    Announce($"「{Path.GetFileName(dialog.FileName)}」に保存しました。");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Announce("保存できませんでした。" + ex.Message);
                }
            }
        }

        /// <summary>確認・修正画面を開く。表で直した内容も引き継ぎ、閉じたら表を作り直す。</summary>
        private void OpenReview()
        {
            if (_lastRows.Count == 0)
            {
                Announce("確認する結果がありません。先に抜き出しをしてください。");
                return;
            }

            // 表で直した文字を結果に取り込む（要確認の列は除く）
            _resultGrid.EndEdit();
            for (int r = 0; r < _lastRows.Count && r < _resultGrid.Rows.Count; r++)
            {
                ResultRow row = _lastRows[r];
                for (int c = 0; c < row.Cells.Length && c < _resultGrid.Columns.Count; c++)
                {
                    row.Cells[c] = Convert.ToString(_resultGrid.Rows[r].Cells[c].Value) ?? string.Empty;
                }
            }

            ReviewForm.Open(this, _main, _lastRows);
            int remaining = ShowResult(_lastHeader, _lastRows);
            Announce(remaining > 0
                ? $"確認・修正を閉じました。まだ要確認の項目を含む行が {remaining} 行あります。"
                : "確認・修正を閉じました。要確認の項目はすべて確定しました。");
        }

        private void Announce(string message)
        {
            _statusLabel.Text = message;
            Announcer.Announce(_selectedBox, message);
        }

        private static void AddRow(TableLayoutPanel layout, Control control, ref int tabIndex)
        {
            control.TabIndex = tabIndex++;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(control);
        }
    }
}
