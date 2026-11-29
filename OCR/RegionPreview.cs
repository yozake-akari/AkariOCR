using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using OcrApp.Forms;

namespace OcrApp
{
    /// <summary>
    /// 帳票のプレビュー。ページ画像の上に項目の枠を表示し、マウスのドラッグで新しい枠を描ける。
    /// キーボードでは、項目の一覧の数値を直接入力して枠を指定する（このプレビューは Tab キーで止まらない）。
    /// 弱視の方向けに拡大表示ができ、拡大中は選んでいる項目が中央に来るように表示する。
    /// </summary>
    public sealed class RegionPreview : Control
    {
        private static readonly Color[] Palette =
        {
            Color.FromArgb(220, 30, 30),
            Color.FromArgb(30, 100, 220),
            Color.FromArgb(20, 150, 60),
            Color.FromArgb(200, 120, 0),
            Color.FromArgb(150, 40, 180),
            Color.FromArgb(0, 150, 160),
        };

        private Bitmap _image;
        private IReadOnlyList<FormField> _fields = Array.Empty<FormField>();
        private int _selectedIndex = -1;
        private Point? _dragStart;
        private Rectangle _dragRectangle;
        private int _zoomIndex;
        private int _panX;
        private int _panY;
        private Point? _panStart;
        private Point _panAtStart;

        /// <summary>拡大率（％）の段階。</summary>
        private static readonly int[] ZoomLevels = { 100, 150, 200, 300, 400, 600, 800 };

        public RegionPreview()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            TabStop = false;
            BackColor = SystemColors.ControlDark;
            AccessibleName = "1ページ目のプレビュー";
            AccessibleDescription = "マウスでドラッグすると、読み取る範囲の枠を描けます。キーボードでは、項目の位置を数値で入力します。"
                + "Ctrl + プラス キーで拡大、Ctrl + マイナス キーで縮小、Ctrl + 0 キーで全体表示です。"
                + "拡大中は、マウスのホイール（Shift キーを押しながらで左右）、右ボタンのドラッグ、Ctrl + Shift + 矢印キーで表示位置を動かせます。";
            AccessibleRole = AccessibleRole.Graphic;
        }

        /// <summary>枠が描かれたとき（ページに対する割合 0～1）。</summary>
        public event EventHandler<RectangleF> RegionDrawn;

        /// <summary>ドラッグせずにクリックされたとき（ページに対する割合 0～1）。枠の選択に使う。</summary>
        public event EventHandler<PointF> RegionClicked;

        public string Message { get; set; } = "PDFまたは画像を選ぶと、ここに1ページ目が表示されます。";

        public void SetImage(Bitmap image)
        {
            _image?.Dispose();
            _image = image;
            Invalidate();
        }

        /// <summary>今の拡大率（％）。</summary>
        public int ZoomPercent => ZoomLevels[_zoomIndex];

        /// <summary>拡大率を1段階変える（+1 で拡大、-1 で縮小、0 で全体表示）。変えた後の拡大率を返す。</summary>
        public int ChangeZoom(int step)
        {
            _zoomIndex = step == 0 ? 0 : Math.Max(0, Math.Min(ZoomLevels.Length - 1, _zoomIndex + step));
            _panX = 0;
            _panY = 0;
            Invalidate();
            return ZoomPercent;
        }

        /// <summary>拡大中の表示位置を動かす（画面のピクセル数。正の値で右・下の部分が見えるようになる）。</summary>
        public void Pan(int dx, int dy)
        {
            if (ZoomPercent == 100 || _image == null)
            {
                return;
            }

            _panX -= dx;
            _panY -= dy;
            ClampPan();
            Invalidate();
        }

        /// <summary>表示領域の大きさに合わせた、1回のキー操作で動かす量。</summary>
        public int PanStep => Math.Max(20, Math.Min(Width, Height) / 4);

        public void SetFields(IReadOnlyList<FormField> fields, int selectedIndex)
        {
            _fields = fields ?? Array.Empty<FormField>();
            if (selectedIndex != _selectedIndex)
            {
                // 別の項目を選んだら、その項目が中央に来るように表示位置を戻す
                _panX = 0;
                _panY = 0;
            }

            _selectedIndex = selectedIndex;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _image?.Dispose();
            }

            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);

            if (_image == null)
            {
                TextRenderer.DrawText(g, Message, Font, ClientRectangle, SystemColors.HighlightText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }

            Rectangle area = ImageArea();
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(_image, area);

            for (int i = 0; i < _fields.Count; i++)
            {
                FormField field = _fields[i];
                if (field.UsesHeading || !field.HasArea)
                {
                    continue;
                }

                bool selected = i == _selectedIndex;
                Color color = SystemInformation.HighContrast
                    ? (selected ? SystemColors.Highlight : SystemColors.WindowText)
                    : Palette[i % Palette.Length];
                RectangleF r = ToScreen(field, area);
                using (var pen = new Pen(color, selected ? 6 : 3))
                using (var fill = new SolidBrush(Color.FromArgb(40, color)))
                using (var labelBack = new SolidBrush(Color.FromArgb(220, Color.White)))
                using (var labelText = new SolidBrush(color))
                {
                    g.FillRectangle(fill, r);
                    g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);

                    string label = string.IsNullOrEmpty(field.Name) ? $"項目{i + 1}" : field.Name;
                    SizeF size = g.MeasureString(label, Font);
                    var labelRect = new RectangleF(r.X, Math.Max(area.Top, r.Y - size.Height), size.Width, size.Height);
                    g.FillRectangle(labelBack, labelRect);
                    g.DrawString(label, Font, labelText, labelRect.Location);
                }
            }

            if (_dragStart.HasValue)
            {
                using (var pen = new Pen(Color.Black, 2) { DashStyle = DashStyle.Dash })
                {
                    g.DrawRectangle(pen, _dragRectangle);
                }
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int amount = e.Delta / 120 * Math.Max(20, Height / 8);
            if ((ModifierKeys & Keys.Shift) == Keys.Shift)
            {
                Pan(-amount, 0);
            }
            else
            {
                Pan(0, -amount);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right && ZoomPercent != 100)
            {
                _panStart = e.Location;
                _panAtStart = new Point(_panX, _panY);
                Capture = true;
                return;
            }

            if (_image != null && e.Button == MouseButtons.Left && ImageArea().Contains(e.Location))
            {
                _dragStart = e.Location;
                _dragRectangle = new Rectangle(e.Location, Size.Empty);
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_panStart.HasValue)
            {
                _panX = _panAtStart.X + (e.X - _panStart.Value.X);
                _panY = _panAtStart.Y + (e.Y - _panStart.Value.Y);
                ClampPan();
                Invalidate();
                return;
            }

            if (_dragStart.HasValue)
            {
                Point s = _dragStart.Value;
                _dragRectangle = Rectangle.FromLTRB(
                    Math.Min(s.X, e.X), Math.Min(s.Y, e.Y), Math.Max(s.X, e.X), Math.Max(s.Y, e.Y));
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_panStart.HasValue)
            {
                _panStart = null;
                Capture = false;
                return;
            }

            if (!_dragStart.HasValue)
            {
                return;
            }

            _dragStart = null;
            Capture = false;
            Invalidate();

            Rectangle area = ImageArea();
            if (_dragRectangle.Width < 5 || _dragRectangle.Height < 5)
            {
                // ドラッグではなくクリック：その位置の枠を選ぶ
                if (area.Width > 0 && area.Height > 0)
                {
                    RegionClicked?.Invoke(this, new PointF(
                        (e.X - area.Left) / (float)area.Width,
                        (e.Y - area.Top) / (float)area.Height));
                }

                return;
            }

            Rectangle r = Rectangle.Intersect(_dragRectangle, area);
            if (r.Width <= 0 || r.Height <= 0)
            {
                return;
            }

            var ratio = RectangleF.FromLTRB(
                (r.Left - area.Left) / (float)area.Width,
                (r.Top - area.Top) / (float)area.Height,
                (r.Right - area.Left) / (float)area.Width,
                (r.Bottom - area.Top) / (float)area.Height);
            RegionDrawn?.Invoke(this, ratio);
        }

        /// <summary>
        /// 画像を置く位置。全体表示では縦横比を保って表示領域いっぱいに置く。
        /// 拡大中は、選んでいる項目（なければページの中央）が表示領域の中央に来るように置く。
        /// </summary>
        private Rectangle ImageArea()
        {
            if (_image == null || Width <= 0 || Height <= 0)
            {
                return Rectangle.Empty;
            }

            double scale = Math.Min((double)Width / _image.Width, (double)Height / _image.Height) * ZoomPercent / 100.0;
            int w = Math.Max(1, (int)(_image.Width * scale));
            int h = Math.Max(1, (int)(_image.Height * scale));
            if (ZoomPercent == 100)
            {
                return new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
            }

            double fx = 0.5, fy = 0.5;
            if (_selectedIndex >= 0 && _selectedIndex < _fields.Count && _fields[_selectedIndex].HasArea && !_fields[_selectedIndex].UsesHeading)
            {
                FormField f = _fields[_selectedIndex];
                fx = (f.Left + f.Right) / 2;
                fy = (f.Top + f.Bottom) / 2;
            }

            int x = (int)(Width / 2.0 - fx * w) + _panX;
            int y = (int)(Height / 2.0 - fy * h) + _panY;
            // 画像が表示領域より大きいときは、端に余白ができないようにする
            x = w > Width ? Math.Max(Width - w, Math.Min(0, x)) : (Width - w) / 2;
            y = h > Height ? Math.Max(Height - h, Math.Min(0, y)) : (Height - h) / 2;
            return new Rectangle(x, y, w, h);
        }

        /// <summary>表示位置のずらし量を、画像の端を越えない範囲に収める。</summary>
        private void ClampPan()
        {
            int savedX = _panX, savedY = _panY;
            _panX = 0;
            _panY = 0;
            Rectangle centered = ImageArea();
            _panX = savedX;
            _panY = savedY;
            Rectangle moved = ImageArea();
            _panX = moved.X - centered.X;
            _panY = moved.Y - centered.Y;
        }

        private static RectangleF ToScreen(FormField field, Rectangle area)
        {
            return RectangleF.FromLTRB(
                (float)(area.Left + field.Left * area.Width),
                (float)(area.Top + field.Top * area.Height),
                (float)(area.Left + field.Right * area.Width),
                (float)(area.Top + field.Bottom * area.Height));
        }
    }
}
