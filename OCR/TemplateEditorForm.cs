using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using OcrApp.Forms;
using OcrApp.Ocr;
using OcrApp.Pdf;

namespace OcrApp
{
    /// <summary>
    /// 帳票のテンプレートの編集画面。
    ///
    /// ・左：テンプレートの名前と読み取り方、項目の一覧、選んだ項目の設定欄、読み取れる文字
    /// ・右：見本のページのプレビュー（マウスで枠を描ける。拡大・スクロールできる）
    ///
    /// 項目の設定は表のセルではなく、普通の入力欄と選択欄で行う（スクリーンリーダーで扱いやすくするため）。
    /// 見本のページは裏で読み取っておき、項目を選んだり変えたりするたびに、読み取れる文字を表示・読み上げる。
    /// 保存するまで、設定ファイルには何も書かない。
    /// </summary>
    public sealed class TemplateEditorForm : Form
    {
        private static readonly string[] LocateNames = { "枠", "見出しの右", "見出しの下", "見出しの近く（同じ行の続き、右、下の順に探す）" };
        /// <summary>種類の表示名（FieldKind の順）。</summary>
        private static readonly string[] KindNames =
        {
            "文字", "数字", "日付", "郵便番号", "電話番号", "メールアドレス", "チェックボックス（枠の中に印があるか）",
        };

        private readonly MainForm _main;
        private readonly string _originalName;
        private readonly List<FormField> _fields;

        private readonly TextBox _nameBox;
        private readonly RadioButton _perPageRadio;
        private readonly RadioButton _tableRadio;
        private readonly CheckBox _includeSourceCheck;
        private readonly Button _sampleButton;
        private readonly TextBox _sampleBox;
        private readonly ListBox _fieldList;
        private readonly Button _addButton;
        private readonly Button _deleteButton;
        private readonly Button _upButton;
        private readonly Button _downButton;
        private readonly GroupBox _detailGroup;
        private readonly TextBox _fieldNameBox;
        private readonly ComboBox _locateCombo;
        private readonly TextBox _headingBox;
        private readonly Button _pickButton;
        private readonly NumericUpDown _leftBox;
        private readonly NumericUpDown _topBox;
        private readonly NumericUpDown _rightBox;
        private readonly NumericUpDown _bottomBox;
        private readonly ComboBox _kindCombo;
        private readonly CheckBox _requiredCheck;
        private readonly TextBox _resultBox;
        private readonly Button _saveButton;
        private readonly RegionPreview _preview;

        private string _sampleFile;
        private OcrImageResult _sampleOcr;
        private Forms.PageRaster _sampleRaster;
        private int _sampleVersion;
        private readonly bool _originalSampleVertical;
        private bool _updating;
        private bool _modified;
        private string _lastSpoken;

        private TemplateEditorForm(MainForm main, FormTemplate template, string sampleFile)
        {
            _main = main;
            _originalName = template?.Name;
            _originalSampleVertical = template?.SampleVertical ?? false;
            _fields = template?.Fields.Select(f => f.Clone()).ToList() ?? new List<FormField>();
            _sampleFile = sampleFile;

            Text = template == null ? "テンプレートを作る" : $"テンプレートを編集：{template.Name}";
            Font = UiFont.Normal;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Rectangle work = Screen.FromControl(main).WorkingArea;
            Size = new Size(Math.Min(UiFont.S(1200), (int)(work.Width * 0.95)), Math.Min(UiFont.S(820), (int)(work.Height * 0.95)));
            MinimumSize = new Size(Math.Min(UiFont.S(760), work.Width), Math.Min(UiFont.S(520), work.Height));
            KeyPreview = false;

            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, Padding = new Padding(4) };
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int tab = 0;

            // ---- テンプレート全体 ----
            AddRow(left, new Label { Text = "テンプレートの名前(&N)", AutoSize = true }, ref tab);
            _nameBox = new TextBox { Dock = DockStyle.Fill, Text = template?.Name ?? string.Empty, AccessibleName = "テンプレートの名前" };
            _nameBox.TextChanged += (s, e) => _modified = true;
            AddRow(left, _nameBox, ref tab);

            var modeGroup = new GroupBox { Text = "読み取り方", AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(6) };
            var modePanel = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, Dock = DockStyle.Fill };
            _perPageRadio = new RadioButton
            {
                Text = "帳票：1枚に1件（申込書・アンケートなど）(&1)",
                AutoSize = true,
                Checked = template == null || template.Mode == FormMode.PerPage,
                AccessibleDescription = "申込書やアンケートなど、1枚に1件分が書かれた書類向けです。1ページが結果の1行になります。",
            };
            _tableRadio = new RadioButton
            {
                Text = "一覧表：1枚に何件も（名簿・明細書など）(&2)",
                AutoSize = true,
                Checked = template != null && template.Mode == FormMode.Table,
                AccessibleDescription = "名簿や明細書など、1枚の表に何件も並んだ書類向けです。項目ごとの枠を表の列の範囲とみなし、表の1行が結果の1行になります。見出しによる指定は使えません。",
            };
            _perPageRadio.CheckedChanged += (s, e) => _modified = true;
            modePanel.Controls.Add(_perPageRadio);
            modePanel.Controls.Add(_tableRadio);
            modeGroup.Controls.Add(modePanel);
            AddRow(left, modeGroup, ref tab);

            _includeSourceCheck = new CheckBox
            {
                Text = "結果にファイル名とページ番号の列を付ける(&G)",
                AutoSize = true,
                Checked = template?.IncludeSource ?? true,
                AccessibleDescription = "どのファイルの何ページ目から読み取ったかを、結果の先頭の2列に入れます。",
            };
            _includeSourceCheck.CheckedChanged += (s, e) => _modified = true;
            AddRow(left, _includeSourceCheck, ref tab);

            _sampleButton = new Button
            {
                Text = "見本のファイルを選ぶ(&O)...",
                AutoSize = true,
                AccessibleName = "見本のファイルを選ぶ",
                AccessibleDescription = "項目を設定するときに使う見本のPDFや画像を選びます。1ページ目をプレビューに表示し、読み取っておきます。",
            };
            _sampleButton.Click += (s, e) => ChooseSample();
            AddRow(left, _sampleButton, ref tab);
            _sampleBox = new TextBox { ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = "見本のファイル", Text = "まだ選んでいません" };
            AddRow(left, _sampleBox, ref tab);

            // ---- 項目の一覧 ----
            AddRow(left, new Label { Text = "項目の一覧(&L)", AutoSize = true, Margin = new Padding(3, 10, 3, 0) }, ref tab);
            _fieldList = new ListBox
            {
                Dock = DockStyle.Fill,
                Height = UiFont.S(130),
                IntegralHeight = false,
                HorizontalScrollbar = true,
                AccessibleName = "項目の一覧",
                AccessibleDescription = "上下の矢印キーで項目を選びます。選んだ項目の設定は、下の「選んだ項目の設定」で変えられます。結果の列はこの順番になります。",
            };
            _fieldList.SelectedIndexChanged += (s, e) => ShowSelectedField(speak: true);
            AddRow(left, _fieldList, ref tab);

            var listButtons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            _addButton = MakeButton("項目を追加(&A)", "新しい項目を一覧の最後に追加します。", (s, e) => AddField());
            _deleteButton = MakeButton("項目を削除(&D)", "選んでいる項目を一覧から消します。", (s, e) => DeleteField());
            _upButton = MakeButton("上へ(&U)", "選んでいる項目を1つ上へ移します。結果の列の順番が変わります。", (s, e) => MoveField(-1));
            _downButton = MakeButton("下へ(&J)", "選んでいる項目を1つ下へ移します。結果の列の順番が変わります。", (s, e) => MoveField(1));
            int bt = 0;
            foreach (Button b in new[] { _addButton, _deleteButton, _upButton, _downButton })
            {
                b.TabIndex = bt++;
                listButtons.Controls.Add(b);
            }
            AddRow(left, listButtons, ref tab);

            // ---- 選んだ項目の設定 ----
            _detailGroup = new GroupBox { Text = "選んだ項目の設定", AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(6) };
            var detail = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
            detail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int dt = 0;

            AddRow(detail, new Label { Text = "項目の名前(&M)", AutoSize = true }, ref dt);
            _fieldNameBox = new TextBox { Dock = DockStyle.Fill, AccessibleName = "項目の名前", AccessibleDescription = "結果の列の見出しになります。" };
            _fieldNameBox.TextChanged += (s, e) => OnDetailChanged(speak: false);
            AddRow(detail, _fieldNameBox, ref dt);

            AddRow(detail, new Label { Text = "場所の決め方(&K)", AutoSize = true, Margin = new Padding(3, 6, 3, 0) }, ref dt);
            _locateCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Fill,
                AccessibleName = "場所の決め方",
                AccessibleDescription = "枠：ページ上の決まった範囲の文字を読みます。見出しの右・下・近く：「氏名」などの見出しの文字を探し、その右や下の文字を読みます。上下の矢印キーで選びます。",
            };
            _locateCombo.Items.AddRange(LocateNames.Cast<object>().ToArray());
            _locateCombo.SelectedIndexChanged += (s, e) => OnDetailChanged(speak: true);
            AddRow(detail, _locateCombo, ref dt);

            AddRow(detail, new Label { Text = "見出しの文字(&H)", AutoSize = true, Margin = new Padding(3, 6, 3, 0) }, ref dt);
            _headingBox = new TextBox
            {
                Dock = DockStyle.Fill,
                AccessibleName = "見出しの文字",
                AccessibleDescription = "場所の決め方が見出しのときに使います。例：氏名。1文字程度の読み間違いがあっても見つけます。",
            };
            _headingBox.TextChanged += (s, e) => OnDetailChanged(speak: false);
            _headingBox.Validated += (s, e) => SpeakResult(force: false);
            AddRow(detail, _headingBox, ref dt);

            _pickButton = MakeButton("見つかった行から見出しを選ぶ(&F)...",
                "見本のページで見つかった行の一覧から、見出しにする行を選びます。項目を選んでいなければ、新しい項目を作ります。",
                (s, e) => PickHeading());
            AddRow(detail, _pickButton, ref dt);

            AddRow(detail, new Label { Text = "位置（ページに対する %）。場所の決め方が「枠」のときに使います", AutoSize = true, MaximumSize = new Size(UiFont.S(420), 0), Margin = new Padding(3, 8, 3, 0) }, ref dt);
            var posPanel = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            _leftBox = MakePercentBox("左");
            _topBox = MakePercentBox("上");
            _rightBox = MakePercentBox("右");
            _bottomBox = MakePercentBox("下");
            int pt = 0;
            foreach (var pair in new[] { ("左", _leftBox), ("上", _topBox), ("右", _rightBox), ("下", _bottomBox) })
            {
                var label = new Label { Text = pair.Item1, AutoSize = true, Margin = new Padding(6, 6, 2, 0), TabIndex = pt++ };
                pair.Item2.TabIndex = pt++;
                posPanel.Controls.Add(label);
                posPanel.Controls.Add(pair.Item2);
            }
            AddRow(detail, posPanel, ref dt);

            AddRow(detail, new Label { Text = "種類(&I)", AutoSize = true, Margin = new Padding(3, 6, 3, 0) }, ref dt);
            _kindCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = UiFont.S(300),
                AccessibleName = "種類",
                AccessibleDescription = "種類に合わせて文字を整え、形が合わなければ要確認にします。"
                    + "数字：半角にし、O を 0 などに直し、カンマを取ります。日付：西暦の年/月/日にします（和暦も西暦にします）。"
                    + "郵便番号：123-4567 の形にします。電話番号とメールアドレス：半角にして形を確かめます。"
                    + "チェックボックス：枠の中に印があれば「はい」、なければ「いいえ」にします。枠はチェックボックスだけを囲んでください。",
            };
            _kindCombo.Items.AddRange(KindNames.Cast<object>().ToArray());
            _kindCombo.SelectedIndexChanged += (s, e) => OnDetailChanged(speak: true);
            AddRow(detail, _kindCombo, ref dt);

            _requiredCheck = new CheckBox
            {
                Text = "必須の項目にする(&Q)",
                AutoSize = true,
                AccessibleDescription = "オンにすると、空欄のときに要確認にします。",
            };
            _requiredCheck.CheckedChanged += (s, e) => OnDetailChanged(speak: true);
            AddRow(detail, _requiredCheck, ref dt);

            _detailGroup.Controls.Add(detail);
            AddRow(left, _detailGroup, ref tab);

            AddRow(left, new Label { Text = "読み取れる文字(&R)", AutoSize = true, Margin = new Padding(3, 8, 3, 0) }, ref tab);
            _resultBox = new TextBox
            {
                ReadOnly = true,
                Multiline = true,
                Height = UiFont.S(60),
                Dock = DockStyle.Fill,
                ScrollBars = ScrollBars.Vertical,
                AccessibleName = "読み取れる文字",
                AccessibleDescription = "選んだ項目で、見本のページから読み取れる文字です。",
            };
            AddRow(left, _resultBox, ref tab);

            var closeButtons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
            _saveButton = new Button { Text = "保存して閉じる(&S)", AutoSize = true, AccessibleName = "保存して閉じる" };
            _saveButton.Click += (s, e) => SaveAndClose();
            var cancelButton = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel, AccessibleDescription = "保存せずに閉じます。Esc キーでも閉じられます。" };
            _saveButton.TabIndex = 0;
            cancelButton.TabIndex = 1;
            closeButtons.Controls.Add(_saveButton);
            closeButtons.Controls.Add(cancelButton);
            AddRow(left, closeButtons, ref tab);
            CancelButton = cancelButton;

            // ---- 右：プレビュー ----
            _preview = new RegionPreview { Dock = DockStyle.Fill };
            _preview.RegionDrawn += OnRegionDrawn;
            _preview.RegionClicked += OnRegionClicked;

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, TabStop = false };
            split.Panel1.Controls.Add(left);
            split.Panel2.Controls.Add(_preview);
            Controls.Add(split);

            Load += (s, e) =>
            {
                UiFont.PadComboBoxes(this);
                try
                {
                    split.SplitterDistance = Math.Max(380, (int)(split.Width * 0.42));
                }
                catch (ArgumentException)
                {
                    // 画面が小さすぎる場合は既定の位置のまま
                }
            };
            Shown += async (s, e) =>
            {
                RefreshList(_fields.Count > 0 ? 0 : -1);
                _modified = false;
                if (!string.IsNullOrEmpty(_sampleFile))
                {
                    await LoadSampleAsync(_sampleFile);
                }
                else
                {
                    Announce("見本のファイルを選ぶと、プレビューに表示して読み取ります。Alt + O キーで選べます。");
                }
            };
            FormClosing += OnFormClosing;
        }

        /// <summary>保存したテンプレートの名前。保存しなかったら null。</summary>
        public string SavedName { get; private set; }

        /// <summary>編集画面を開く。保存したらテンプレートの名前、保存しなかったら null を返す。</summary>
        public static string Edit(MainForm owner, FormTemplate template, string sampleFile)
        {
            using (var form = new TemplateEditorForm(owner, template, sampleFile))
            {
                form.ShowDialog(owner);
                return form.SavedName;
            }
        }

        // ---------------- 見本 ----------------

        private void ChooseSample()
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "見本のPDFまたは画像を選んでください",
                Filter = FormSample.FileFilter,
                CheckFileExists = true,
            })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    _ = LoadSampleAsync(dialog.FileName);
                }
            }
        }

        private async Task LoadSampleAsync(string file)
        {
            int version = ++_sampleVersion;
            _sampleFile = file;
            _sampleOcr = null;
            _sampleRaster = null;
            _sampleBox.Text = Path.GetFileName(file) + "（読み取り中）";
            _preview.SetImage(null);
            _preview.Message = "プレビューを準備しています…";
            _preview.Invalidate();

            try
            {
                Bitmap bitmap = await FormSample.LoadPreviewAsync(file);
                if (version != _sampleVersion)
                {
                    bitmap.Dispose();
                    return;
                }

                _preview.SetImage(bitmap);
                UpdatePreviewFields();

                OcrEngine engine = await _main.GetEngineAsync();
                var (ocr, raster) = await FormSample.RecognizeFirstPageAsync(engine, file, _fields.Select(f => f.Clone()).ToList(), _originalSampleVertical);
                if (version != _sampleVersion)
                {
                    return;
                }

                string turned = string.Empty;
                if (ocr.Rotation != 0)
                {
                    // 向きを直して読んだので、プレビューも同じ向きにする
                    Bitmap rotated = (Bitmap)bitmap.Clone();
                    rotated.RotateFlip(FormSample.ToRotateFlip(ocr.Rotation));
                    _preview.SetImage(rotated);
                    UpdatePreviewFields();
                    turned = $"ページが傾いていたので、{ocr.Rotation}度回して読みました。";
                }

                _sampleOcr = ocr;
                _sampleRaster = raster;
                _sampleBox.Text = Path.GetFileName(file);
                foreach (FormField f in _fields)
                {
                    if (f.UsesHeading) UpdateHeadingPosition(f);
                }
                ShowResultText();
                Announce($"見本のページを読み取りました。{turned}{ocr.Lines.Count}行あります。項目を選ぶと、読み取れる文字を確かめられます。");
            }
            catch (Exception ex) when (ex is PdfProcessingException || ex is OcrEngineException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is OutOfMemoryException)
            {
                if (version == _sampleVersion)
                {
                    _sampleBox.Text = Path.GetFileName(file) + "（読み取れませんでした）";
                    _preview.Message = "プレビューを表示できませんでした。" + ex.Message;
                    _preview.Invalidate();
                    Announce("見本のファイルを読み取れませんでした。" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 見本のページで見出しを探し、その位置を覚える。帳票を読むときは、この位置の近くの見出しを使い、
        /// 位置の差からページ全体のずれも求める。見本がなければ何もしない。
        /// </summary>
        private void UpdateHeadingPosition(FormField f)
        {
            if (_sampleOcr == null || f == null)
            {
                return;
            }

            PointF? p = string.IsNullOrWhiteSpace(f.Heading) ? null : FormExtractor.LocateHeading(_sampleOcr, f.Heading);
            f.HeadingX = p?.X ?? -1;
            f.HeadingY = p?.Y ?? -1;
        }

        // ---------------- 項目の一覧 ----------------

        private int SelectedIndex => _fieldList.SelectedIndex;

        private FormField SelectedField => SelectedIndex >= 0 && SelectedIndex < _fields.Count ? _fields[SelectedIndex] : null;

        private static string Describe(FormField f)
        {
            string name = string.IsNullOrEmpty(f.Name) ? "名前なし" : f.Name;
            switch (f.Locate)
            {
                case FieldLocate.HeadingRight: return $"{name}（見出し「{f.Heading}」の右）";
                case FieldLocate.HeadingBelow: return $"{name}（見出し「{f.Heading}」の下）";
                case FieldLocate.HeadingAuto: return $"{name}（見出し「{f.Heading}」の近く）";
                default: return f.HasArea ? $"{name}（枠）" : $"{name}（枠：まだ範囲がありません）";
            }
        }

        private void RefreshList(int select)
        {
            _updating = true;
            try
            {
                _fieldList.BeginUpdate();
                _fieldList.Items.Clear();
                foreach (FormField f in _fields)
                {
                    _fieldList.Items.Add(Describe(f));
                }
                _fieldList.EndUpdate();
                _fieldList.SelectedIndex = select >= 0 && select < _fields.Count ? select : -1;
            }
            finally
            {
                _updating = false;
            }

            ShowSelectedField(speak: false);
        }

        /// <summary>一覧で選んだ項目の設定を、設定欄に表示する。</summary>
        private void ShowSelectedField(bool speak)
        {
            if (_updating)
            {
                return;
            }

            FormField f = SelectedField;
            _updating = true;
            try
            {
                _detailGroup.Enabled = f != null;
                _deleteButton.Enabled = f != null;
                _upButton.Enabled = f != null && SelectedIndex > 0;
                _downButton.Enabled = f != null && SelectedIndex < _fields.Count - 1;
                if (f != null)
                {
                    _fieldNameBox.Text = f.Name;
                    _locateCombo.SelectedIndex = (int)f.Locate;
                    _headingBox.Text = f.Heading;
                    _leftBox.Value = ToPercent(f.Left);
                    _topBox.Value = ToPercent(f.Top);
                    _rightBox.Value = ToPercent(f.Right);
                    _bottomBox.Value = ToPercent(f.Bottom);
                    _kindCombo.SelectedIndex = Math.Max(0, Math.Min(KindNames.Length - 1, (int)f.Kind));
                    _requiredCheck.Checked = f.Required;
                }
                else
                {
                    _fieldNameBox.Text = string.Empty;
                    _headingBox.Text = string.Empty;
                }
                UpdateEnabledDetails();
            }
            finally
            {
                _updating = false;
            }

            UpdatePreviewFields();
            ShowResultText();
            if (speak)
            {
                SpeakResult(force: true);
            }
        }

        /// <summary>場所の決め方に合わせて、使う欄だけを有効にする。</summary>
        private void UpdateEnabledDetails()
        {
            bool heading = _locateCombo.SelectedIndex > 0;
            _headingBox.Enabled = heading;
            _leftBox.Enabled = !heading;
            _topBox.Enabled = !heading;
            _rightBox.Enabled = !heading;
            _bottomBox.Enabled = !heading;
        }

        /// <summary>設定欄が変わったら、項目に反映する。</summary>
        private void OnDetailChanged(bool speak)
        {
            if (_updating)
            {
                return;
            }

            FormField f = SelectedField;
            if (f == null)
            {
                return;
            }

            f.Name = _fieldNameBox.Text.Trim();
            f.Locate = (FieldLocate)Math.Max(0, _locateCombo.SelectedIndex);
            string heading = _headingBox.Text.Trim();
            if (heading != f.Heading)
            {
                f.Heading = heading;
                UpdateHeadingPosition(f);
            }
            f.Left = (double)_leftBox.Value / 100.0;
            f.Top = (double)_topBox.Value / 100.0;
            f.Right = (double)_rightBox.Value / 100.0;
            f.Bottom = (double)_bottomBox.Value / 100.0;
            f.Kind = (FieldKind)Math.Max(0, _kindCombo.SelectedIndex);
            f.Required = _requiredCheck.Checked;
            _modified = true;

            _updating = true;
            try
            {
                _fieldList.Items[SelectedIndex] = Describe(f);
                UpdateEnabledDetails();
            }
            finally
            {
                _updating = false;
            }

            UpdatePreviewFields();
            ShowResultText();
            if (speak)
            {
                SpeakResult(force: false);
            }
        }

        private void AddField()
        {
            var field = new FormField { Name = $"項目{_fields.Count + 1}", Locate = FieldLocate.Area };
            _fields.Add(field);
            _modified = true;
            RefreshList(_fields.Count - 1);
            Announce($"「{field.Name}」を追加しました。プレビューで枠を描くか、場所の決め方で見出しを選んでください。");
        }

        private void DeleteField()
        {
            FormField f = SelectedField;
            if (f == null)
            {
                Announce("削除する項目を、項目の一覧で選んでください。");
                return;
            }

            int index = SelectedIndex;
            _fields.RemoveAt(index);
            _modified = true;
            RefreshList(Math.Min(index, _fields.Count - 1));
            Announce($"「{f.Name}」を削除しました。");
            _fieldList.Focus();
        }

        private void MoveField(int delta)
        {
            int index = SelectedIndex;
            int target = index + delta;
            if (index < 0 || target < 0 || target >= _fields.Count)
            {
                return;
            }

            FormField f = _fields[index];
            _fields.RemoveAt(index);
            _fields.Insert(target, f);
            _modified = true;
            RefreshList(target);
            Announce($"「{f.Name}」を{target + 1}番目に移しました。");
        }

        // ---------------- 見出し ----------------

        private void PickHeading()
        {
            if (_sampleOcr == null)
            {
                Announce(string.IsNullOrEmpty(_sampleFile)
                    ? "先に見本のファイルを選んでください。Alt + O キーで選べます。"
                    : "見本のページをまだ読み取っています。少し待ってからもう一度押してください。");
                return;
            }

            if (_sampleOcr.Lines.Count == 0)
            {
                Announce("見本のページから文字が見つかりませんでした。");
                return;
            }

            string heading = LinePickerDialog.Pick(this, _sampleOcr.Lines);
            if (string.IsNullOrEmpty(heading))
            {
                return;
            }

            int selected = SelectedIndex;
            FormField f = selected >= 0 && selected < _fields.Count ? _fields[selected] : null;
            if (f == null)
            {
                f = new FormField { Name = heading, Locate = FieldLocate.HeadingAuto, Heading = heading };
                UpdateHeadingPosition(f);
                _fields.Add(f);
                _modified = true;
                RefreshList(_fields.Count - 1);
            }
            else
            {
                f.Heading = heading;
                UpdateHeadingPosition(f);
                if (f.Locate == FieldLocate.Area)
                {
                    f.Locate = FieldLocate.HeadingAuto;
                }
                _modified = true;
                RefreshList(selected);
            }

            // 設定欄の「見出しの文字」にも確実に反映する（古い文字が残って、あとで項目に書き戻されないように）
            _updating = true;
            try
            {
                _headingBox.Text = f.Heading;
            }
            finally
            {
                _updating = false;
            }

            _lastSpoken = null;
            Announce($"見出しを「{heading}」にしました。" + PreviewText());
            _locateCombo.Focus();
        }

        // ---------------- プレビュー ----------------

        private void UpdatePreviewFields()
        {
            _preview.SetFields(_fields.ToList(), SelectedIndex);
        }

        private void OnRegionDrawn(object sender, RectangleF ratio)
        {
            FormField f = SelectedField;
            if (f == null || f.UsesHeading)
            {
                f = new FormField { Name = $"項目{_fields.Count + 1}", Locate = FieldLocate.Area };
                _fields.Add(f);
            }

            f.Left = ratio.Left;
            f.Top = ratio.Top;
            f.Right = ratio.Right;
            f.Bottom = ratio.Bottom;
            _modified = true;
            RefreshList(_fields.IndexOf(f));
            _lastSpoken = null;
            Announce($"「{f.Name}」の範囲を設定しました。" + PreviewText());
        }

        private void OnRegionClicked(object sender, PointF point)
        {
            for (int i = _fields.Count - 1; i >= 0; i--)
            {
                FormField f = _fields[i];
                if (!f.UsesHeading && f.HasArea && point.X >= f.Left && point.X <= f.Right && point.Y >= f.Top && point.Y <= f.Bottom)
                {
                    _fieldList.SelectedIndex = i;
                    return;
                }
            }
        }

        /// <summary>選んだ項目で読み取れる文字を「読み取れる文字」の欄に表示する。</summary>
        private void ShowResultText()
        {
            _resultBox.Text = PreviewText();
        }

        private string PreviewText()
        {
            FormField f = SelectedField;
            if (f == null)
            {
                return string.Empty;
            }

            if (_sampleOcr == null)
            {
                return string.IsNullOrEmpty(_sampleFile) ? "見本のファイルを選ぶと表示されます。" : "見本のページを読み取っています…";
            }

            return FormExtractor.DescribeForPreview(_sampleOcr, f, false, _sampleRaster);
        }

        /// <summary>読み取れる文字を読み上げる（設定でオフなら読み上げない。同じ内容は繰り返さない）。</summary>
        private void SpeakResult(bool force)
        {
            if (!_main.Settings.SpeakPreview || _sampleOcr == null || SelectedField == null)
            {
                return;
            }

            string text = PreviewText();
            if (!force && text == _lastSpoken)
            {
                return;
            }

            _lastSpoken = text;
            Announcer.Announce(_resultBox, text);
        }

        // ---------------- キー操作 ----------------

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (AccessKeys.Handle(this, keyData))
            {
                return true;
            }

            int step = int.MinValue;
            switch (keyData)
            {
                case Keys.Control | Keys.Oemplus:
                case Keys.Control | Keys.Shift | Keys.Oemplus:
                case Keys.Control | Keys.Add:
                    step = 1;
                    break;
                case Keys.Control | Keys.OemMinus:
                case Keys.Control | Keys.Subtract:
                    step = -1;
                    break;
                case Keys.Control | Keys.D0:
                case Keys.Control | Keys.NumPad0:
                    step = 0;
                    break;
                case Keys.Control | Keys.Shift | Keys.Left:
                    _preview.Pan(-_preview.PanStep, 0);
                    return true;
                case Keys.Control | Keys.Shift | Keys.Right:
                    _preview.Pan(_preview.PanStep, 0);
                    return true;
                case Keys.Control | Keys.Shift | Keys.Up:
                    _preview.Pan(0, -_preview.PanStep);
                    return true;
                case Keys.Control | Keys.Shift | Keys.Down:
                    _preview.Pan(0, _preview.PanStep);
                    return true;
            }

            if (step != int.MinValue)
            {
                int percent = _preview.ChangeZoom(step);
                Announce(percent == 100 ? "プレビューを全体表示にしました。" : $"プレビューを{percent}パーセントに拡大しました。");
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ---------------- 保存 ----------------

        private void SaveAndClose()
        {
            string name = _nameBox.Text.Trim();
            if (name.Length == 0)
            {
                Announce("テンプレートの名前を入力してください。");
                _nameBox.Focus();
                return;
            }

            if (_fields.Count == 0)
            {
                Announce("項目がありません。Alt + A キーで項目を追加してください。");
                return;
            }

            // 一覧表では見出しの項目が読めないので、気付かずに保存しないよう確かめる
            if (_tableRadio.Checked && _fields.Any(f => f.UsesHeading))
            {
                DialogResult mode = MessageBox.Show(this,
                    "読み取り方が「一覧表：1枚に何件も」になっています。\n"
                    + "この読み取り方では、見出しで指定した項目は読み取れず、空欄になります。\n\n"
                    + "「帳票：1枚に1件」に変えて保存しますか？\n"
                    + "はい：帳票に変えて保存　いいえ：一覧表のまま保存　キャンセル：保存しない",
                    "読み取り方の確認", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1);
                if (mode == DialogResult.Cancel)
                {
                    return;
                }
                if (mode == DialogResult.Yes)
                {
                    _perPageRadio.Checked = true;
                }
            }

            List<FormTemplate> templates = _main.Settings.FormTemplates;
            FormTemplate existing = templates.FirstOrDefault(t => t.Name == name);
            if (existing != null && name != _originalName)
            {
                DialogResult answer = MessageBox.Show(this, $"「{name}」というテンプレートは既にあります。上書きしますか？", "テンプレートの上書き",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes)
                {
                    return;
                }
            }

            var fields = _fields.Select(f => f.Clone()).ToList();
            for (int i = 0; i < fields.Count; i++)
            {
                if (!fields[i].UsesHeading) fields[i].Normalize();
                if (string.IsNullOrWhiteSpace(fields[i].Name)) fields[i].Name = $"項目{i + 1}";
            }

            var template = new FormTemplate
            {
                Name = name,
                Mode = _tableRadio.Checked ? FormMode.Table : FormMode.PerPage,
                IncludeSource = _includeSourceCheck.Checked,
                Fields = fields,
                SampleVertical = _sampleOcr != null ? _sampleOcr.VerticalRatio > 0.5 : _originalSampleVertical,
            };

            // 名前を変えた場合は、元の名前のものを置き換える
            int index = templates.FindIndex(t => t.Name == (_originalName ?? name));
            templates.RemoveAll(t => t.Name == name || (_originalName != null && t.Name == _originalName));
            if (index >= 0 && index <= templates.Count)
            {
                templates.Insert(index, template);
            }
            else
            {
                templates.Add(template);
            }

            _main.Settings.Save();
            SavedName = name;
            _modified = false;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (DialogResult == DialogResult.OK || !_modified)
            {
                return;
            }

            DialogResult answer = MessageBox.Show(this, "変更を保存せずに閉じますか？", "テンプレートの編集",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes)
            {
                e.Cancel = true;
                DialogResult = DialogResult.None;
            }
        }

        // ---------------- 小道具 ----------------

        private NumericUpDown MakePercentBox(string name)
        {
            var box = new NumericUpDown
            {
                Minimum = 0,
                Maximum = 100,
                DecimalPlaces = 1,
                Increment = 1,
                Width = UiFont.S(70),
                ImeMode = ImeMode.Disable,
                AccessibleName = name + "（%）",
                AccessibleDescription = "上下の矢印キーで1%ずつ変わります。変えるたびに、読み取れる文字が変わります。",
            };
            box.ValueChanged += (s, e) => OnDetailChanged(speak: true);
            return box;
        }

        private static decimal ToPercent(double ratio)
        {
            decimal v = (decimal)Math.Round(ratio * 100, 1);
            return Math.Max(0, Math.Min(100, v));
        }

        private static Button MakeButton(string text, string description, EventHandler click)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = true,
                AccessibleName = text.Replace("(&", "（").Split('（')[0].Replace("...", string.Empty),
                AccessibleDescription = description,
            };
            b.Click += click;
            return b;
        }

        private void Announce(string message)
        {
            Announcer.Announce(_fieldList, message);
        }

        private static void AddRow(TableLayoutPanel layout, Control control, ref int tabIndex)
        {
            control.TabIndex = tabIndex++;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(control);
        }
    }
}
