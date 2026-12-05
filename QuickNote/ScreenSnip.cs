using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace QuickNote
{
    /// <summary>
    /// Snipaste 风格的两个轻量动作：
    /// 1) 快速截图：框选区域 → 复制进剪贴板 + 存 PNG；
    /// 2) 贴图：把剪贴板图片钉在屏幕上置顶显示，可拖动、滚轮缩放、右键菜单。
    /// </summary>
    internal sealed class ScreenSnip
    {
        private readonly string _folder;

        public ScreenSnip()
        {
            _folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "QuickNote", "Screenshots");
        }

        /// <summary>本次截图是否已成功复制进剪贴板。</summary>
        public bool LastCopiedToClipboard { get; private set; }

        /// <summary>截图已保存的路径；取消时为 null。</summary>
        public string LastSavedPath { get; private set; }

        public void Snip()
        {
            LastCopiedToClipboard = false;
            LastSavedPath = null;
            Rectangle region;
            if (!ScrollCapture.SelectRegion(out region)) return;

            using (Bitmap image = ScrollCapture.GrabRegion(region))
            {
                if (image == null) return;
                try
                {
                    Clipboard.SetImage(image);
                    LastCopiedToClipboard = true;
                }
                catch (Exception) { }

                try
                {
                    if (!Directory.Exists(_folder)) Directory.CreateDirectory(_folder);
                    string path = Path.Combine(_folder,
                        "截图_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                    image.Save(path, ImageFormat.Png);
                    LastSavedPath = path;
                }
                catch (Exception) { }
            }
        }

        /// <summary>把剪贴板里的图片贴到屏幕上；返回是否成功。</summary>
        public static bool Pin(out string message)
        {
            message = null;
            Image source;
            try
            {
                source = Clipboard.GetImage();
            }
            catch (Exception)
            {
                source = null;
            }
            if (source == null)
            {
                message = "剪贴板里没有图片，请先截图或复制一张图片";
                return false;
            }

            try
            {
                PinnedImageForm form = new PinnedImageForm(new Bitmap(source));
                form.Show();
                return true;
            }
            catch (Exception ex)
            {
                message = "贴图失败：" + ex.Message;
                return false;
            }
        }
    }

    /// <summary>钉在屏幕上的图片窗口：无边框置顶、可拖动、滚轮缩放、右键菜单。</summary>
    internal sealed class PinnedImageForm : Form
    {
        private readonly Image _image;
        private double _zoom = 1.0;
        private bool _dragging;
        private Point _dragStart;
        private Point _locationStart;
        private static int _cascade;

        public PinnedImageForm(Image image)
        {
            _image = image;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Theme.Backdrop;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            int w = Math.Max(80, Math.Min(image.Width, (int)(area.Width * 0.8)));
            int h = Math.Max(60, Math.Min(image.Height, (int)(area.Height * 0.8)));
            if (image.Width > 0 && image.Height > 0)
            {
                double fit = Math.Min((double)w / image.Width, (double)h / image.Height);
                if (fit < 1.0) _zoom = fit;
            }
            ClientSize = new Size(
                Math.Max(80, (int)Math.Round(image.Width * _zoom)),
                Math.Max(60, (int)Math.Round(image.Height * _zoom)));
            int offset = (_cascade++ % 8) * 24;
            int x = Math.Max(area.Left + 8,
                Math.Min(area.Right - Width - 8, area.Left + (area.Width - Width) / 2 + offset));
            int y = Math.Max(area.Top + 8,
                Math.Min(area.Bottom - Height - 8, area.Top + 40 + offset));
            Location = new Point(x, y);
            Theme.ApplyRoundedRegion(this, 6f);

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("关闭贴图", null, delegate(object s, EventArgs e) { Close(); });
            ToolStripMenuItem pinItem = new ToolStripMenuItem("取消置顶");
            pinItem.Click += delegate(object s, EventArgs e)
            {
                TopMost = !TopMost;
                pinItem.Text = TopMost ? "取消置顶" : "重新置顶";
            };
            menu.Items.Add(pinItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("放大", null, delegate(object s, EventArgs e) { Zoom(1.2); });
            menu.Items.Add("缩小", null, delegate(object s, EventArgs e) { Zoom(1.0 / 1.2); });
            menu.Items.Add("实际大小", null, delegate(object s, EventArgs e)
            {
                _zoom = 1.0;
                ApplyZoom();
            });
            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem opacity = new ToolStripMenuItem("不透明度");
            AddOpacityItem(opacity, "100%", 1.0);
            AddOpacityItem(opacity, "75%", 0.75);
            AddOpacityItem(opacity, "50%", 0.5);
            menu.Items.Add(opacity);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("复制图片", null, delegate(object s, EventArgs e)
            {
                try { Clipboard.SetImage(_image); }
                catch (Exception) { }
            });
            menu.Items.Add("另存为...", null, delegate(object s, EventArgs e)
            {
                SaveFileDialog dialog = new SaveFileDialog();
                dialog.Filter = "PNG 图片 (*.png)|*.png";
                dialog.FileName = "贴图_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png";
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    try { _image.Save(dialog.FileName, ImageFormat.Png); }
                    catch (Exception ex)
                    {
                        MessageBox.Show("保存失败：" + ex.Message, "QuickNote");
                    }
                }
            });
            ContextMenuStrip = menu;
        }

        /// <summary>贴图不抢当前窗口焦点（复制文字、继续输入都不被打断）。</summary>
        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        private void AddOpacityItem(ToolStripMenuItem parent, string label, double value)
        {
            parent.DropDownItems.Add(label, null, delegate(object s, EventArgs e) { Opacity = value; });
        }

        private void Zoom(double factor)
        {
            double next = _zoom * factor;
            if (next < 0.2 || next > 5.0) return;
            _zoom = next;
            ApplyZoom();
        }

        private void ApplyZoom()
        {
            Rectangle area = Screen.FromRectangle(Bounds).WorkingArea;
            int w = Math.Max(80, Math.Min((int)Math.Round(_image.Width * _zoom), area.Width - 16));
            int h = Math.Max(60, Math.Min((int)Math.Round(_image.Height * _zoom), area.Height - 16));
            ClientSize = new Size(w, h);
            Theme.ApplyRoundedRegion(this, 6f);
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _dragStart = Cursor.Position;
                _locationStart = Location;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging)
            {
                Point now = Cursor.Position;
                Location = new Point(_locationStart.X + now.X - _dragStart.X,
                    _locationStart.Y + now.Y - _dragStart.Y);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) _dragging = false;
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Zoom(e.Delta > 0 ? 1.1 : 1.0 / 1.1);
            base.OnMouseWheel(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.PrepareGraphics(g);
            g.Clear(Theme.Backdrop);
            using (TextureBrush brush = new TextureBrush(_image, WrapMode.Clamp))
            {
                brush.ResetTransform();
                brush.ScaleTransform((float)Width / _image.Width, (float)Height / _image.Height);
                g.FillRectangle(brush, ClientRectangle);
            }
            using (Pen border = new Pen(Theme.WithAlpha(Theme.Text, 90), 1f))
            {
                g.DrawRectangle(border, 0.5f, 0.5f, Width - 1, Height - 1);
            }
            base.OnPaint(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _image != null) _image.Dispose();
            base.Dispose(disposing);
        }
    }
}
