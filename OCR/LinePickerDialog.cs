using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using OcrApp.Ocr;

namespace OcrApp
{
    /// <summary>
    /// プレビューのページで見つかった行の一覧から、見出しにする行を選ぶ画面。
    /// 見出しらしい行（短い、末尾が「：」など）を上に、それ以外を読む順番で下に並べる。
    /// 文字を入力して絞り込むこともできる。
    /// </summary>
    public sealed class LinePickerDialog : Form
    {
        private static readonly string[] CommonHeadings =
        {
            "氏名", "名前", "フリガナ", "ふりがな", "住所", "所在地", "電話", "電話番号", "生年月日", "年齢", "性別",
            "日付", "年月日", "期間", "金額", "合計", "小計", "税", "数量", "単価", "件名", "品名", "番号", "コード",
            "会社名", "所属", "部署", "担当", "役職", "メール", "備考", "摘要", "郵便番号", "申請日", "提出日",
        };

        private readonly List<string> _all;
        private readonly TextBox _filterBox;
        private readonly ListBox _list;

        private LinePickerDialog(IReadOnlyList<OcrLineInfo> lines)
        {
            Text = "見出しにする行を選ぶ";
            Font = UiFont.Normal;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Size = UiFont.S(520, 480);
            MinimumSize = UiFont.S(360, 300);

            _all = OrderCandidates(lines);

            var layout = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(10) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var intro = new Label
            {
                Text = "プレビューのページで見つかった行です。見出しらしい行を先に並べています。"
                     + "上下の矢印キーで選び、Enter キーで決定します。",
                AutoSize = true,
                MaximumSize = new Size(UiFont.S(480), 0),
            };
            var filterLabel = new Label { Text = "文字で絞り込む(&F)", AutoSize = true, Margin = new Padding(3, 8, 3, 0) };
            _filterBox = new TextBox
            {
                Dock = DockStyle.Fill,
                AccessibleName = "文字で絞り込む",
                AccessibleDescription = "入力した文字を含む行だけを一覧に表示します。",
            };
            _filterBox.TextChanged += (s, e) => ApplyFilter();
            _filterBox.KeyDown += (s, e) =>
            {
                // 絞り込みの欄から下矢印キーで一覧へ移る
                if (e.KeyCode == Keys.Down && _list.Items.Count > 0)
                {
                    _list.Focus();
                    if (_list.SelectedIndex < 0) _list.SelectedIndex = 0;
                    e.Handled = true;
                }
            };

            _list = new ListBox
            {
                Dock = DockStyle.Fill,
                IntegralHeight = false,
                HorizontalScrollbar = true,
                AccessibleName = "見つかった行",
            };
            _list.DoubleClick += (s, e) => { if (_list.SelectedIndex >= 0) DialogResult = DialogResult.OK; };

            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
            var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel };
            var ok = new Button { Text = "見出しにする", AutoSize = true, DialogResult = DialogResult.OK };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);

            intro.TabIndex = 0;
            filterLabel.TabIndex = 1;
            _filterBox.TabIndex = 2;
            _list.TabIndex = 3;
            buttons.TabIndex = 4;
            ok.TabIndex = 0;
            cancel.TabIndex = 1;

            layout.Controls.Add(intro);
            layout.Controls.Add(filterLabel);
            layout.Controls.Add(_filterBox);
            layout.Controls.Add(_list);
            layout.Controls.Add(buttons);
            Controls.Add(layout);

            AcceptButton = ok;
            CancelButton = cancel;
            ApplyFilter();
            Shown += (s, e) =>
            {
                _list.Focus();
                if (_list.Items.Count > 0) _list.SelectedIndex = 0;
            };
        }

        /// <summary>選んだ行から作った見出しの文字を返す。キャンセルされたら null。</summary>
        public static string Pick(IWin32Window owner, IReadOnlyList<OcrLineInfo> lines)
        {
            using (var dialog = new LinePickerDialog(lines))
            {
                if (dialog.ShowDialog(owner) != DialogResult.OK || dialog._list.SelectedItem == null)
                {
                    return null;
                }

                return ToHeading((string)dialog._list.SelectedItem);
            }
        }

        /// <summary>行の文字から見出しの部分を取り出す（「氏名：山田太郎」なら「氏名」）。</summary>
        public static string ToHeading(string line)
        {
            string text = (line ?? string.Empty).Trim();
            int sep = text.IndexOfAny(new[] { '：', ':' });
            if (sep > 0) text = text.Substring(0, sep);
            return text.Trim();
        }

        private void ApplyFilter()
        {
            string filter = _filterBox.Text.Trim().Normalize(NormalizationForm.FormKC);
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (string line in _all)
            {
                if (filter.Length == 0 || line.Normalize(NormalizationForm.FormKC).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _list.Items.Add(line);
                }
            }
            _list.EndUpdate();
            _list.AccessibleDescription = $"{_list.Items.Count}行あります。";
        }

        /// <summary>見出しらしい行を先に、それ以外を読む順番で並べる（重複は1つにまとめる）。</summary>
        private static List<string> OrderCandidates(IReadOnlyList<OcrLineInfo> lines)
        {
            var texts = lines.Select(l => l.Text.Trim()).Where(t => t.Length > 0).Distinct().ToList();
            var likely = texts.Where(IsHeadingLike).ToList();
            return likely.Concat(texts.Where(t => !likely.Contains(t))).ToList();
        }

        private static bool IsHeadingLike(string text)
        {
            string head = ToHeading(text);
            if (head.Length == 0) return false;
            if (text.Contains("：") || text.Contains(":")) return head.Length <= 12;
            if (text.EndsWith("欄", StringComparison.Ordinal)) return true;
            string n = head.Normalize(NormalizationForm.FormKC).Replace(" ", string.Empty);
            if (CommonHeadings.Any(h => n.Contains(h)) && n.Length <= 10) return true;
            return false;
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
