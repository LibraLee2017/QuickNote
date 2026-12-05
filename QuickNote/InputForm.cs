using System;
using System.Drawing;
using System.Windows.Forms;

namespace QuickNote
{
    /// <summary>
    /// 全局热键唤出的无边框输入框。Enter 保存、Shift+Enter 换行、Esc 取消，
    /// Tab 切换待办/灵感，关闭后把焦点还给原窗口。
    /// 支持口语化时间（如"今天下午3点交报表"），实时预览并自动置顶。
    /// </summary>
    internal sealed class InputForm : Form
    {
        public event Action<string, string, string, string> NoteSubmitted;

        private readonly AppConfig _config;
        private readonly TextBox _box;
        private readonly Timer _anim;
        private readonly Font _tipFont;
        private readonly Font _smallFont;
        private readonly Font _boxFont;

        private IntPtr _prevHwnd;
        private string _sourceWindow;
        private string _currentType = "todo";
        private Point _target;
        private double _t;
        private bool _closing;

        public InputForm(AppConfig config)
        {
            _config = config;
            _tipFont = Theme.MakeFont(9.5f);
            _smallFont = Theme.MakeFont(9f);
            _boxFont = Theme.MakeFont(15f);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Theme.Backdrop;
            Size = new Size(560, 178);
            Opacity = 0.97;
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            _box = new TextBox();
            _box.Location = new Point(24, 54);
            _box.Size = new Size(Width - 48, 72);
            _box.BorderStyle = BorderStyle.None;
            _box.BackColor = Theme.Backdrop;
            _box.ForeColor = Theme.Text;
            _box.Font = _boxFont;
            // 多行模式：Shift+Enter 换行、Enter 提交（见 ProcessCmdKey）。
            _box.Multiline = true;
            _box.ScrollBars = ScrollBars.Vertical;
            _box.MaxLength = 500;
            _box.TabStop = true;
            _box.TextChanged += delegate(object s, EventArgs e) { Invalidate(); };
            Controls.Add(_box);

            _anim = new Timer();
            _anim.Interval = 16;
            _anim.Tick += OnAnimTick;

            Theme.ApplyRoundedRegion(this, 12f);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = Theme.AddDropShadow(base.CreateParams);
                cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        /// <summary>唤起输入框。previous 为打断前的前台窗口句柄。</summary>
        public void BeginCapture(IntPtr previous, string sourceWindow)
        {
            _prevHwnd = previous;
            _sourceWindow = sourceWindow ?? string.Empty;
            _box.Text = string.Empty;
            _currentType = "todo";
            _closing = false;
            _t = 0;

            PositionAtCenter();
            Location = new Point(_target.X, _target.Y - 26);
            Opacity = 0;
            Show();
            Activate();
            _box.Focus();
            _anim.Start();
            Invalidate();
        }

        private void PositionAtCenter()
        {
            Screen screen = Screen.FromPoint(Cursor.Position);
            Rectangle area = screen.WorkingArea;
            int x = area.Left + (area.Width - Width) / 2;
            int y = area.Top + (area.Height - Height) / 2 - 40;
            _target = new Point(x, y);
        }

        private void OnAnimTick(object sender, EventArgs e)
        {
            _t += 0.06;
            if (_t >= 1.0)
            {
                _t = 1.0;
                _anim.Stop();
            }
            double k = Theme.EaseOutCubic(_t);
            Opacity = 0.97 * k;
            Location = new Point(_target.X, _target.Y - (int)(26.0 * (1.0 - k)));
        }

        /// <summary>
        /// 必须抢在 TextBox 的 Tab 导航之前处理：OnKeyDown + KeyPreview 在
        /// 文本框有焦点时会被焦点切换抢先吞掉，导致按 Tab 看不到类型变化。
        /// ProcessCmdKey 在消息链最前端，返回 true 即彻底拦下该按键。
        /// </summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Return)
            {
                // Shift+Enter 交给 TextBox 插入换行，其余 Enter 一律提交。
                if ((keyData & Keys.Shift) == Keys.None)
                {
                    Finish(true);
                    return true;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }
            if (key == Keys.Escape)
            {
                Finish(false);
                return true;
            }
            if (key == Keys.Tab)
            {
                // 一次按键切换类型，不必再敲 #idea 前缀。
                _currentType = (_currentType == "idea") ? "todo" : "idea";
                Invalidate();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // 点到别处：视作取消，并安静归还焦点。
            if (Visible && !_closing) Finish(false);
        }

        private void Finish(bool save)
        {
            if (_closing) return;
            _closing = true;
            _anim.Stop();

            string raw = _box.Text.Trim();
            Hide();

            if (save && raw.Length > 0)
            {
                string type;
                string text = ParseText(raw, out type);
                string dueAt = null;
                string cleaned;
                DateTime due;
                // 时间短语从正文中剥离，正文留给待办内容；正文被清空则保留原文。
                if (TimeExpressionParser.TryParse(text, out cleaned, out due))
                {
                    text = cleaned;
                    dueAt = TimeExpressionParser.ToStored(due);
                }
                if (text.Length > 0)
                {
                    Action<string, string, string, string> handler = NoteSubmitted;
                    if (handler != null) handler(text, type, _sourceWindow, dueAt);
                }
            }

            NativeMethods.RestoreForeground(_prevHwnd);
        }

        /// <summary>
        /// Tab 选择的当前类型为基础；文本前缀优先级更高，兼容老习惯。
        /// "!xxx" 是灵感的最快捷写法（一个字符）。
        /// </summary>
        private string ParseText(string raw, out string type)
        {
            type = _currentType;
            string[] ideaPrefixes = { "!", "#idea", "#灵感" };
            string[] todoPrefixes = { "#todo", "#待办" };
            foreach (string p in ideaPrefixes)
            {
                if (raw.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                {
                    type = "idea";
                    return raw.Substring(p.Length).Trim();
                }
            }
            foreach (string p in todoPrefixes)
            {
                if (raw.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                {
                    type = "todo";
                    return raw.Substring(p.Length).Trim();
                }
            }
            return raw;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.PrepareGraphics(g);

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Theme.FillRound(g, rect, 12f, Color.FromArgb(232, 30, 30, 46));
            Theme.OutlineRound(g, rect, 12f, Color.FromArgb(110, 255, 255, 255), 1f);

            Color typeColor = _currentType == "idea" ? Theme.Idea : Theme.Primary;
            using (SolidBrush accent = new SolidBrush(typeColor))
            {
                g.FillRectangle(accent, 24f, 18f, 3f, 12f);
            }
            RectangleF typeRect = new RectangleF(34f, 16f, 46f, 18f);
            Theme.FillRound(g, typeRect, 5f, Theme.WithAlpha(Theme.TagBack, 235));
            Theme.DrawText(g, _currentType == "idea" ? "灵感" : "待办", _smallFont,
                typeColor, typeRect, StringAlignment.Center, StringAlignment.Center, false);
            Theme.DrawText(g, "随手记下这一刻", _tipFont, Theme.Text, 88f, 16f);

            // 顶部右侧：识别到时间时实时展示，未识别时显示输入提示。
            string cleanPreview;
            DateTime parsedDue;
            bool hasTime = TimeExpressionParser.TryParse(_box.Text, out cleanPreview, out parsedDue);
            string topHint = hasTime
                ? "识别到 " + TimeExpressionParser.FormatDue(TimeExpressionParser.ToStored(parsedDue))
                : "Tab 切换类型    ! 灵感前缀";
            Theme.DrawText(g, topHint, _smallFont,
                hasTime ? Theme.Primary : Theme.Muted,
                new RectangleF(Width - 230f, 16f, 206f, 18f),
                StringAlignment.Far, StringAlignment.Center, true);

            using (Pen underline = new Pen(Theme.WithAlpha(typeColor, 190), 1.5f))
            {
                g.DrawLine(underline, 24f, 132f, Width - 24f, 132f);
            }

            // 底部两段的宽度依赖字体实际渲染尺寸；笔记本高 DPI 下 9pt 字会被放大，
            // 旧版固定 x=340 分栏导致提示文字与"来自：xxx"互相压盖。改为测量后排版：
            // 一行放得下就左右分栏，放不下则各占一行，且都带省略号兜底。
            const float left = 24f;
            float right = Width - 24f;
            float avail = right - left;
            string hint = "Enter 保存     Shift+Enter 换行     Esc 取消     Tab 换类型";
            string from = (_config.ShowSourceWindow && !string.IsNullOrEmpty(_sourceWindow))
                ? "来自：" + _sourceWindow : string.Empty;
            float hintW = MeasureText(g, hint, _smallFont);
            float fromW = string.IsNullOrEmpty(from) ? 0f : MeasureText(g, from, _smallFont);
            const float gap = 12f;
            if (fromW <= 0 || hintW + gap + fromW <= avail)
            {
                Theme.DrawText(g, hint, _smallFont, Theme.Muted,
                    new RectangleF(left, 144f, avail - (fromW > 0 ? fromW + gap : 0f), 20f),
                    StringAlignment.Near, StringAlignment.Center, true);
                if (fromW > 0)
                    Theme.DrawText(g, from, _smallFont, Theme.WithAlpha(Theme.Muted, 210),
                        new RectangleF(right - fromW, 144f, fromW, 20f),
                        StringAlignment.Far, StringAlignment.Center, true);
            }
            else
            {
                Theme.DrawText(g, hint, _smallFont, Theme.Muted,
                    new RectangleF(left, 139f, avail, 18f),
                    StringAlignment.Near, StringAlignment.Center, true);
                Theme.DrawText(g, from, _smallFont, Theme.WithAlpha(Theme.Muted, 210),
                    new RectangleF(left, 157f, avail, 18f),
                    StringAlignment.Near, StringAlignment.Center, true);
            }
        }

        /// <summary>按实际字体测量单行文本宽度，用于底部提示的动态分栏。</summary>
        private static float MeasureText(Graphics g, string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                sf.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
                return g.MeasureString(text, font, int.MaxValue, sf).Width;
            }
        }

        public void ForceClose()
        {
            _closing = true;
            _anim.Stop();
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_anim != null) _anim.Dispose();
                if (_tipFont != null) _tipFont.Dispose();
                if (_smallFont != null) _smallFont.Dispose();
                if (_boxFont != null) _boxFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
