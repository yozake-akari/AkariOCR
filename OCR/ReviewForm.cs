using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OcrApp.Forms;
using OcrApp.Pdf;

namespace OcrApp
{
    /// <summary>
    /// 確認・修正画面。
    /// 抜き出した結果のうち、読み間違いの可能性がある項目を1つずつ順に表示し、
    /// 元の画像の該当部分の拡大と並べて、確かめたり直したりする。
    ///
    /// ・スクリーンリーダー：一覧と入力欄だけで操作でき、項目を移るたびに「何行目のどの項目か、読み取った文字、理由」を読み上げる
    /// ・弱視：元の画像の該当部分を大きく表示する（Ctrl + プラス／マイナスで拡大率を変えられる）
    ///
    /// 結果の文字を直すだけで、ファイルには何も書かない（ファイルへの保存は元の画面のコピー・CSVで行う）。
    /// </summary>
    public sealed class ReviewForm : Form
    {
        private readonly MainForm _main;
        private readonly List<ResultRow> _rows;
        private readonly CheckBox _onlyReviewCheck;
        private readonly ListBox _itemList;
        private readonly PictureBox _picture;
        private readonly TextBox _readBox;
        private readonly TextBox _noteBox;
        private readonly TextBox _editBox;
        private readonly Button _confirmButton;
        private readonly Button _candidateButton;
        private readonly Label _countLabel;

        private List<(int Row, int Field)> _items = new List<(int Row, int Field)>();
        private string _cachedKey;
        private Bitmap _cachedPage;
        private int _loadVersion;
        private float _zoom = 1f;
        private int _suspectIndex;
        private string _warnedText;

        private ReviewForm(MainForm main, List<ResultRow> rows)
        {
            _main = main;
            _rows = rows;

            Text = "確認・修正";
            Font = UiFont.Normal;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Rectangle work = Screen.FromControl(main).WorkingArea;
            Size = new Size(Math.Min(UiFont.S(1100), (int)(work.Width * 0.95)), Math.Min(UiFont.S(760), (int)(work.Height * 0.95)));
            MinimumSize = new Size(Math.Min(UiFont.S(700), work.Width), Math.Min(UiFont.S(480), work.Height));

            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(6) };
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int tab = 0;

            var intro = new Label
            {
                Text = "読み間違いの可能性がある項目を、1つずつ確かめて直します。"
                     + "直した文字の欄で Enter キーを押すと確定して次の項目へ進みます。",
                AutoSize = true,
                MaximumSize = new Size(UiFont.S(420), 0),
            };
            AddRow(left, intro, ref tab, SizeType.AutoSize);

            _onlyReviewCheck = new CheckBox
            {
                Text = "要確認の項目だけを表示する(&V)",
                AutoSize = true,
                Checked = true,
                AccessibleDescription = "オフにすると、すべての項目を表示します。",
            };
            _onlyReviewCheck.CheckedChanged += (s, e) => RebuildList(keepCurrent: true);
            AddRow(left, _onlyReviewCheck, ref tab, SizeType.AutoSize);

            AddRow(left, new Label { Text = "項目(&L)", AutoSize = true, Margin = new Padding(3, 6, 3, 0) }, ref tab, SizeType.AutoSize);
            _itemList = new ListBox
            {
                Dock = DockStyle.Fill,
                IntegralHeight = false,
                HorizontalScrollbar = true,
                AccessibleName = "確認する項目",
                AccessibleDescription = "上下の矢印キーで項目を選びます。",
            };
            _itemList.SelectedIndexChanged += (s, e) => ShowCurrent(speak: false);
            AddRow(left, _itemList, ref tab, SizeType.Percent);

            AddRow(left, new Label { Text = "読み取った文字", AutoSize = true, Margin = new Padding(3, 6, 3, 0) }, ref tab, SizeType.AutoSize);
            _readBox = new TextBox { ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = "読み取った文字" };
            AddRow(left, _readBox, ref tab, SizeType.AutoSize);

            AddRow(left, new Label { Text = "要確認の理由(&N)", AutoSize = true, Margin = new Padding(3, 6, 3, 0) }, ref tab, SizeType.AutoSize);
            _noteBox = new TextBox
            {
                ReadOnly = true,
                Multiline = true,
                Height = UiFont.S(50),
                Dock = DockStyle.Fill,
                ScrollBars = ScrollBars.Vertical,
                AccessibleName = "要確認の理由",
            };
            AddRow(left, _noteBox, ref tab, SizeType.AutoSize);

            AddRow(left, new Label { Text = "直した文字(&E)", AutoSize = true, Margin = new Padding(3, 6, 3, 0) }, ref tab, SizeType.AutoSize);
            _editBox = new TextBox
            {
                Dock = DockStyle.Fill,
                AccessibleName = "直した文字",
                AccessibleDescription = "正しい文字に直して Enter キーを押すと、確定して次の項目へ進みます。読み取った文字のままでよければ、そのまま Enter キーを押します。",
            };
            AddRow(left, _editBox, ref tab, SizeType.AutoSize);

            var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
            _confirmButton = new Button { Text = "確定して次へ(&O)", AutoSize = true, AccessibleName = "確定して次へ" };
            _confirmButton.Click += (s, e) => ConfirmAndNext();
            var prevButton = new Button { Text = "前へ(&P)", AutoSize = true, AccessibleName = "前の項目へ" };
            prevButton.Click += (s, e) => MoveBy(-1, speak: true);
            var nextButton = new Button { Text = "確定せずに次へ(&X)", AutoSize = true, AccessibleName = "確定せずに次の項目へ" };
            nextButton.Click += (s, e) => MoveBy(1, speak: true);
            var closeButton = new Button { Text = "閉じる", AutoSize = true, DialogResult = DialogResult.Cancel, AccessibleDescription = "確定した内容は結果に反映されています。Esc キーでも閉じられます。" };
            _candidateButton = new Button
            {
                Text = "候補を使う(&C)",
                AutoSize = true,
                AccessibleName = "候補を使う",
                AccessibleDescription = "確信度が低い文字を、2番目の候補の文字に置き換えます。もう一度押すと、次の確信度が低い文字を置き換えます。置き換えたら Enter キーで確定します。",
            };
            _candidateButton.Click += (s, e) => UseCandidate();
            int bt = 0;
            foreach (Button b in new[] { _confirmButton, _candidateButton, prevButton, nextButton, closeButton })
            {
                b.TabIndex = bt++;
                buttons.Controls.Add(b);
            }
            AddRow(left, buttons, ref tab, SizeType.AutoSize);

            _countLabel = new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
            AddRow(left, _countLabel, ref tab, SizeType.AutoSize);

            AcceptButton = _confirmButton;
            CancelButton = closeButton;

            // ---- 右：元の画像の該当部分 ----
            _picture = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = SystemColors.ControlDark,
                AccessibleName = "元の画像の該当部分",
                AccessibleRole = AccessibleRole.Graphic,
                TabStop = false,
            };

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, TabStop = false };
            split.Panel1.Controls.Add(left);
            split.Panel2.Controls.Add(_picture);
            Controls.Add(split);

            Load += (s, e) =>
            {
                UiFont.PadComboBoxes(this);
                try
                {
                    split.SplitterDistance = Math.Max(360, (int)(split.Width * 0.4));
                }
                catch (ArgumentException)
                {
                    // 画面が小さすぎる場合は既定の位置のまま
                }
            };
            Shown += (s, e) =>
            {
                RebuildList(keepCurrent: false);
                if (_items.Count == 0)
                {
                    Announce("要確認の項目はありません。すべての項目を見るには Alt + V キーでチェックを外してください。");
                    _onlyReviewCheck.Focus();
                }
                else
                {
                    _editBox.Focus();
                    _editBox.SelectAll();
                    ShowCurrent(speak: true);
                }
            };
        }

        /// <summary>確認・修正画面を開く。直した内容は rows に反映される。</summary>
        internal static void Open(IWin32Window owner, MainForm main, List<ResultRow> rows)
        {
            using (var form = new ReviewForm(main, rows))
            {
                form.ShowDialog(owner);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _cachedPage?.Dispose();
                _picture.Image?.Dispose();
            }

            base.Dispose(disposing);
        }

        // ---------------- 一覧 ----------------

        private void RebuildList(bool keepCurrent)
        {
            (int Row, int Field)? current = keepCurrent && _itemList.SelectedIndex >= 0 && _itemList.SelectedIndex < _items.Count
                ? _items[_itemList.SelectedIndex]
                : ((int, int)?)null;

            _items = ResultRow.ReviewItems(_rows, _onlyReviewCheck.Checked).ToList();
            _itemList.BeginUpdate();
            _itemList.Items.Clear();
            foreach (var item in _items)
            {
                _itemList.Items.Add(Describe(item));
            }
            _itemList.EndUpdate();

            int index = current.HasValue ? _items.IndexOf(current.Value) : -1;
            if (index < 0 && _items.Count > 0) index = 0;
            _itemList.SelectedIndex = index;
            UpdateCount();
        }

        private string Describe((int Row, int Field) item)
        {
            ResultRow row = _rows[item.Row];
            string mark = row.Review[row.SourceColumns + item.Field] ? "【要確認】" : string.Empty;
            string value = row.Value(item.Field);
            return $"{item.Row + 1}行目 {row.FieldNames[item.Field]}：{(value.Length > 0 ? value : "（空欄）")} {mark}".TrimEnd();
        }

        private void UpdateCount()
        {
            int remaining = ResultRow.ReviewItems(_rows, true).Count();
            _countLabel.Text = $"残りの要確認：{remaining}件";
        }

        // ---------------- 表示 ----------------

        private void ShowCurrent(bool speak)
        {
            int index = _itemList.SelectedIndex;
            if (index < 0 || index >= _items.Count)
            {
                _readBox.Text = string.Empty;
                _noteBox.Text = string.Empty;
                _editBox.Text = string.Empty;
                return;
            }

            var (r, f) = _items[index];
            ResultRow row = _rows[r];
            FieldResult result = row.Results[f];
            string value = row.Value(f);
            _suspectIndex = 0;
            _warnedText = null;
            _candidateButton.Enabled = result.Suspects.Any(x => x.Candidate.Length > 0);
            _readBox.Text = result.Text;
            _noteBox.Text = result.NeedsReview ? result.Note : "（要確認の理由はありません）";
            _editBox.Text = value;
            _editBox.SelectAll();

            if (speak)
            {
                string reason = row.Review[row.SourceColumns + f] && result.Note.Length > 0 ? "。理由：" + result.Note : string.Empty;
                Announce($"{r + 1}行目、{row.FieldNames[f]}。{(value.Length > 0 ? value : "空欄")}{reason}");
            }

            _ = ShowPictureAsync(row, result);
        }

        /// <summary>元のページを画像にし（同じページなら使い回す）、項目の部分を切り抜いて表示する。</summary>
        private async Task ShowPictureAsync(ResultRow row, FieldResult result)
        {
            int version = ++_loadVersion;
            string key = row.FilePath + "#" + row.Page + "#" + row.Rotation;
            try
            {
                if (_cachedKey != key)
                {
                    Bitmap page = await Task.Run(async () =>
                    {
                        if (FormSample.IsPdf(row.FilePath))
                        {
                            byte[] bytes = PdfSourceFile.Read(row.FilePath);
                            using (PdfPageRenderer renderer = await PdfPageRenderer.OpenAsync(bytes))
                            {
                                RenderedPdfPage p = await renderer.RenderPageAsync(row.Page, FormSample.OcrDpi, CancellationToken.None);
                                Bitmap pdfPage = FormSample.ToBitmap(p.Image);
                                pdfPage.RotateFlip(FormSample.ToRotateFlip(row.Rotation));
                                return pdfPage;
                            }
                        }

                        Bitmap imagePage = FormSample.LoadImageFile(row.FilePath);
                        imagePage.RotateFlip(FormSample.ToRotateFlip(row.Rotation));
                        return imagePage;
                    });

                    if (version != _loadVersion)
                    {
                        page.Dispose();
                        return;
                    }

                    _cachedPage?.Dispose();
                    _cachedPage = page;
                    _cachedKey = key;
                }

                if (version != _loadVersion || _cachedPage == null)
                {
                    return;
                }

                Bitmap crop = Crop(_cachedPage, result.Bounds, _zoom);
                Image old = _picture.Image;
                _picture.Image = crop;
                old?.Dispose();
                _picture.AccessibleDescription = $"{Path.GetFileName(row.FilePath)} の {row.Page} ページ目";
            }
            catch (Exception ex) when (ex is PdfProcessingException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is OutOfMemoryException)
            {
                if (version == _loadVersion)
                {
                    Image old = _picture.Image;
                    _picture.Image = null;
                    old?.Dispose();
                    _picture.AccessibleDescription = "元の画像を表示できませんでした。" + ex.Message;
                }
            }
        }

        /// <summary>項目の位置のまわりを少し広めに切り抜き、項目の位置に枠を描く。zoom が大きいほど狭く切り抜く（＝大きく見える）。</summary>
        private static Bitmap Crop(Bitmap page, RectangleF bounds, float zoom)
        {
            Rectangle area;
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                area = new Rectangle(0, 0, page.Width, page.Height);
            }
            else
            {
                float h = Math.Max(bounds.Height, 20);
                float marginX = Math.Max(h * 3, bounds.Width * 0.3f) / zoom;
                float marginY = h * 2 / zoom;
                area = Rectangle.Round(RectangleF.FromLTRB(bounds.Left - marginX, bounds.Top - marginY, bounds.Right + marginX, bounds.Bottom + marginY));
                area.Intersect(new Rectangle(0, 0, page.Width, page.Height));
                if (area.Width <= 0 || area.Height <= 0)
                {
                    area = new Rectangle(0, 0, page.Width, page.Height);
                }
            }

            var result = new Bitmap(area.Width, area.Height);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(page, new Rectangle(0, 0, area.Width, area.Height), area, GraphicsUnit.Pixel);
                if (bounds.Width > 0 && bounds.Height > 0)
                {
                    Color color = SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(230, 40, 40);
                    using (var pen = new Pen(color, Math.Max(3, area.Height / 80f)))
                    {
                        g.DrawRectangle(pen, bounds.Left - area.Left, bounds.Top - area.Top, bounds.Width, bounds.Height);
                    }
                }
            }

            return result;
        }

        // ---------------- 操作 ----------------

        private void ConfirmAndNext()
        {
            int index = _itemList.SelectedIndex;
            if (index < 0 || index >= _items.Count)
            {
                return;
            }

            var (r, f) = _items[index];
            ResultRow row = _rows[r];
            string text = _editBox.Text.Trim();

            // 種類に合わせて整え、形が合わなければ一度だけ知らせる（もう一度 Enter でそのまま確定）
            FormField field = row.Fields[f];
            string issue;
            if (field.Kind == FieldKind.Checkbox)
            {
                issue = text.Length == 0 || text == "はい" || text == "いいえ" ? null : "チェックボックスは「はい」か「いいえ」で入力してください";
            }
            else
            {
                text = FieldValidator.Normalize(text, field.Kind);
                issue = FieldValidator.Check(text, field.Kind, field.Required);
            }

            if (issue != null && _warnedText != text)
            {
                _warnedText = text;
                _editBox.Text = text;
                _editBox.SelectAll();
                Announce($"{issue}。このままでよければ、もう一度 Enter キーを押してください。");
                return;
            }

            row.Confirm(f, text);
            string done = $"{row.FieldNames[f]}を「{(text.Length > 0 ? text : "空欄")}」で確定しました。";

            if (_onlyReviewCheck.Checked)
            {
                // 確定した項目は一覧から消え、同じ位置に次の項目が来る
                _items.RemoveAt(index);
                _itemList.Items.RemoveAt(index);
                UpdateCount();
                if (_items.Count == 0)
                {
                    Announce(done + "要確認の項目はすべて確定しました。Esc キーで閉じられます。");
                    ShowCurrent(speak: false);
                    return;
                }

                _itemList.SelectedIndex = Math.Min(index, _items.Count - 1);
            }
            else
            {
                _itemList.Items[index] = Describe(_items[index]);
                UpdateCount();
                if (index + 1 < _items.Count) _itemList.SelectedIndex = index + 1;
            }

            _editBox.Focus();
            int current = _itemList.SelectedIndex;
            var next = _items[current];
            ResultRow nextRow = _rows[next.Row];
            FieldResult nextResult = nextRow.Results[next.Field];
            string reason = nextRow.Review[nextRow.SourceColumns + next.Field] && nextResult.Note.Length > 0 ? "。理由：" + nextResult.Note : string.Empty;
            string value = nextRow.Value(next.Field);
            Announce($"{done}次は{next.Row + 1}行目、{nextRow.FieldNames[next.Field]}。{(value.Length > 0 ? value : "空欄")}{reason}");
        }

        /// <summary>確信度が低い文字を、2番目の候補に置き換える（押すたびに次の文字へ）。</summary>
        private void UseCandidate()
        {
            int index = _itemList.SelectedIndex;
            if (index < 0 || index >= _items.Count)
            {
                return;
            }

            var (r, f) = _items[index];
            ResultRow row = _rows[r];
            List<SuspectChar> suspects = row.Results[f].Suspects.Where(x => x.Candidate.Length > 0).ToList();
            if (suspects.Count == 0)
            {
                Announce("この項目には、置き換えられる候補がありません。");
                return;
            }

            SuspectChar s = suspects[_suspectIndex % suspects.Count];
            _suspectIndex++;

            string text = _editBox.Text;
            int pos = NthIndexOf(text, s.Text, s.Ordinal);
            if (pos < 0) pos = text.IndexOf(s.Text, StringComparison.Ordinal);
            if (pos < 0)
            {
                Announce($"「{s.Text}」が見つかりませんでした。直した文字の欄で直接直してください。");
                _editBox.Focus();
                return;
            }

            bool cutEnd = s.Candidate == OcrApp.NdlOcr.RecognizedChar.EndCandidate;
            text = cutEnd
                ? text.Substring(0, pos)   // 候補が「ここで終わり」なら、その文字から後ろを消す
                : text.Substring(0, pos) + s.Candidate + text.Substring(pos + s.Text.Length);
            FormField field = row.Fields[f];
            if (field.Kind != FieldKind.Checkbox)
            {
                text = FieldValidator.Normalize(text, field.Kind);
            }

            _editBox.Text = text;
            _editBox.Focus();
            _editBox.SelectAll();
            _warnedText = null;
            string more = suspects.Count > 1 ? "もう一度押すと、次の文字を置き換えます。" : string.Empty;
            string done = cutEnd ? $"余分な文字かもしれない「{s.Text}」から後ろを消しました。" : $"「{s.Text}」を「{s.Candidate}」にしました。";
            Announce($"{done}{text}。Enter キーで確定します。{more}");
        }

        private static int NthIndexOf(string text, string value, int n)
        {
            int pos = -1;
            for (int i = 0; i <= n; i++)
            {
                pos = text.IndexOf(value, pos + 1, StringComparison.Ordinal);
                if (pos < 0) return -1;
            }
            return pos;
        }

        private void MoveBy(int delta, bool speak)
        {
            if (_items.Count == 0)
            {
                return;
            }

            int index = Math.Max(0, Math.Min(_items.Count - 1, _itemList.SelectedIndex + delta));
            _itemList.SelectedIndex = index;
            _editBox.Focus();
            ShowCurrent(speak);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (AccessKeys.Handle(this, keyData))
            {
                return true;
            }

            switch (keyData)
            {
                case Keys.Control | Keys.Oemplus:
                case Keys.Control | Keys.Shift | Keys.Oemplus:
                case Keys.Control | Keys.Add:
                    ChangeZoom(1.5f);
                    return true;
                case Keys.Control | Keys.OemMinus:
                case Keys.Control | Keys.Subtract:
                    ChangeZoom(1 / 1.5f);
                    return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ChangeZoom(float factor)
        {
            _zoom = Math.Max(0.25f, Math.Min(6f, _zoom * factor));
            int index = _itemList.SelectedIndex;
            if (index >= 0 && index < _items.Count)
            {
                var (r, f) = _items[index];
                _ = ShowPictureAsync(_rows[r], _rows[r].Results[f]);
            }
        }

        private void Announce(string message)
        {
            Announcer.Announce(_editBox, message);
        }

        private static void AddRow(TableLayoutPanel layout, Control control, ref int tabIndex, SizeType sizeType)
        {
            control.TabIndex = tabIndex++;
            layout.RowStyles.Add(sizeType == SizeType.Percent ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(control);
        }
    }
}
