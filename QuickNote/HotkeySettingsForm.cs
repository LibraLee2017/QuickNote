using System;
using System.Drawing;
using System.Windows.Forms;

namespace QuickNote
{
    /// <summary>
    /// 热键设置窗口：托盘菜单「修改热键…」打开。列出全部 8 组热键，
    /// 点「修改」后直接按下新组合键捕获（单键 / 组合键均可），Enter 确认、
    /// Esc 取消；确认前先用临时热键 ID 试注册，被占用则不保存并提示。
    /// 保存即写回 config.json 并回调主程序重新注册，无需重启。
    /// </summary>
    internal sealed class HotkeySettingsForm : Form
    {
        private const int TempTestHotKeyId = 0x5180; // 试注册用的临时 ID
        private const int HeaderHeight = 52;
        private const int RowHeight = 40;
        private const int FooterHeight = 64;

        private sealed class HotkeyRow
        {
            public string Label;                // 界面显示名
            public Func<HotKeySetting> Get;     // 读当前值
            public Action<HotKeySetting> Set;   // 写新值
        }

        private readonly AppConfig _config;
        private readonly Action _onChanged;
        private readonly Font _titleFont;
        private readonly Font _textFont;
        private readonly Font _smallFont;
        private readonly HotkeyRow[] _rows;
        private readonly Rectangle _closeButton;
        private readonly Rectangle _resetButton;

        private string _hoverHit = string.Empty;
        private int _captureIndex = -1;       // 正在修改的行下标；-1 表示无
        private HotKeySetting _captured;      // 已捕获待确认的新组合
        private string _status = string.Empty;
        private bool _statusWarning;

        public HotkeySettingsForm(AppConfig config, Action onChanged)
        {
            _config = config;
            _onChanged = onChanged;
            _titleFont = Theme.MakeFont(12f, FontStyle.Bold);
            _textFont = Theme.MakeFont(10f);
            _smallFont = Theme.MakeFont(9f);

            _rows = new HotkeyRow[]
            {
                new HotkeyRow { Label = "快速记录（主键）", Get = delegate() { return _config.HotKey; }, Set = delegate(HotKeySetting v) { _config.HotKey = v; } },
                new HotkeyRow { Label = "快速记录（备用）", Get = delegate() { return _config.HotKeyFallback; }, Set = delegate(HotKeySetting v) { _config.HotKeyFallback = v; } },
                new HotkeyRow { Label = "打开 / 收起列表（主键）", Get = delegate() { return _config.HotKeyList; }, Set = delegate(HotKeySetting v) { _config.HotKeyList = v; } },
                new HotkeyRow { Label = "打开 / 收起列表（备用）", Get = delegate() { return _config.HotKeyListFallback; }, Set = delegate(HotKeySetting v) { _config.HotKeyListFallback = v; } },
                new HotkeyRow { Label = "快速截图", Get = delegate() { return _config.HotKeySnip; }, Set = delegate(HotKeySetting v) { _config.HotKeySnip = v; } },
                new HotkeyRow { Label = "贴图", Get = delegate() { return _config.HotKeyPin; }, Set = delegate(HotKeySetting v) { _config.HotKeyPin = v; } },
                new HotkeyRow { Label = "快速记录 · 第二快捷键", Get = delegate() { return _config.HotKeySecond; }, Set = delegate(HotKeySetting v) { _config.HotKeySecond = v; } },
                new HotkeyRow { Label = "打开列表 · 第二快捷键", Get = delegate() { return _config.HotKeyListSecond; }, Set = delegate(HotKeySetting v) { _config.HotKeyListSecond = v; } }
            };

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Theme.Backdrop;
            Size = new Size(470, HeaderHeight + RowHeight * _rows.Length + FooterHeight + 16);
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            // 居中于光标所在屏幕。
            Screen screen = Screen.FromPoint(Cursor.Position);
            Rectangle area = screen.WorkingArea;
            Location = new Point(area.Left + (area.Width - Width) / 2,
                area.Top + (area.Height - Height) / 2);

            _closeButton = new Rectangle(Width - 34, 13, 22, 24);
            _resetButton = new Rectangle(14, Height - FooterHeight + 8, 76, 26);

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

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            Focus();
        }

        private Rectangle RowBounds(int i)
        {
            return new Rectangle(0, HeaderHeight + i * RowHeight, Width, RowHeight);
        }

        private Rectangle EditChip(int i)
        {
            Rectangle row = RowBounds(i);
            return new Rectangle(Width - 78, row.Y + 8, 60, 24);
        }

        private string HitTest(Point p)
        {
            if (_closeButton.Contains(p)) return "close";
            if (_resetButton.Contains(p)) return "reset";
            for (int i = 0; i < _rows.Length; i++)
            {
                if (EditChip(i).Contains(p)) return "edit|" + i;
                Rectangle row = RowBounds(i);
                if (row.Contains(p)) return "row|" + i;
            }
            return string.Empty;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            string hit = HitTest(e.Location);
            if (hit != _hoverHit)
            {
                _hoverHit = hit;
                Cursor = hit.StartsWith("edit|", StringComparison.Ordinal) ||
                         hit == "close" || hit == "reset"
                    ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                string hit = HitTest(e.Location);
                if (hit == "close")
                {
                    Close();
                    return;
                }
                if (hit == "reset")
                {
                    ResetAllDefaults();
                    return;
                }
                if (hit.StartsWith("edit|", StringComparison.Ordinal))
                {
                    BeginCapture(int.Parse(hit.Substring(5)));
                    return;
                }
            }
            base.OnMouseClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_captureIndex < 0)
            {
                if (e.KeyCode == Keys.Escape) Close();
                e.Handled = true;
                base.OnKeyDown(e);
                return;
            }

            // ---- 捕获模式 ----
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Escape)
            {
                EndCapture();
                _status = "已取消，保持原组合";
                Invalidate();
                return;
            }
            if (e.KeyCode == Keys.Enter && _captured != null)
            {
                TryApplyCaptured();
                return;
            }
            if (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.ShiftKey ||
                e.KeyCode == Keys.Menu || e.KeyCode == Keys.LWin || e.KeyCode == Keys.RWin)
            {
                return; // 只按修饰键不算组合
            }

            HotKeySetting setting = new HotKeySetting();
            setting.Ctrl = e.Control;
            setting.Alt = e.Alt;
            setting.Shift = e.Shift;
            setting.Win = (e.Modifiers & Keys.LWin) != Keys.None ||
                          (e.Modifiers & Keys.RWin) != Keys.None;
            setting.Key = e.KeyCode.ToString();
            _captured = setting;
            _status = string.Empty;
            Invalidate();
        }

        private void BeginCapture(int index)
        {
            _captureIndex = index;
            _captured = null;
            _status = "请按下新的组合键…（Enter 确认，Esc 取消）";
            _statusWarning = false;
            Focus();
            Invalidate();
        }

        private void EndCapture()
        {
            _captureIndex = -1;
            _captured = null;
        }

        private void TryApplyCaptured()
        {
            HotkeyRow row = _rows[_captureIndex];
            HotKeySetting current = row.Get();
            HotKeySetting next = _captured;
            int index = _captureIndex;

            if (next == null) return;
            if (current != null && next.SameAs(current))
            {
                _status = "与当前组合相同，未修改";
                _statusWarning = false;
                EndCapture();
                Invalidate();
                return;
            }

            // 与其他行冲突（含主键 / 备用键之间的重复）。
            for (int i = 0; i < _rows.Length; i++)
            {
                if (i == index) continue;
                HotKeySetting other = _rows[i].Get();
                if (other != null && next.SameAs(other))
                {
                    _status = "与「" + _rows[i].Label + "」相同，请先修改那一项";
                    _statusWarning = true;
                    Invalidate();
                    return;
                }
            }

            // 试注册：占用则不保存。
            using (HotKeyManager test = new HotKeyManager(Handle, TempTestHotKeyId))
            {
                if (!test.TryRegister(next))
                {
                    _status = next.Display() + " 已被其他程序占用，未保存";
                    _statusWarning = true;
                    Invalidate();
                    return;
                }
                test.Unregister();
            }

            row.Set(next);
            _config.Save();
            if (_onChanged != null) _onChanged();

            _status = row.Label + " 已改为 " + next.Display();
            _statusWarning = false;
            EndCapture();
            Invalidate();
        }

        private void ResetAllDefaults()
        {
            _config.HotKey = HotKeySetting.Default();
            _config.HotKeyFallback = HotKeySetting.Fallback();
            _config.HotKeyList = HotKeySetting.ListDefault();
            _config.HotKeyListFallback = HotKeySetting.ListFallback();
            _config.HotKeySnip = HotKeySetting.SnipDefault();
            _config.HotKeySnipFallback = HotKeySetting.SnipFallback();
            _config.HotKeySecond = HotKeySetting.SecondDefault();
            _config.HotKeyListSecond = HotKeySetting.ListSecondDefault();
            _config.Save();
            if (_onChanged != null) _onChanged();
            _status = "已恢复默认热键";
            _statusWarning = false;
            EndCapture();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.PrepareGraphics(g);
            g.Clear(Theme.Backdrop);

            RectangleF outer = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Theme.OutlineRound(g, outer, 12f, Color.FromArgb(100, 255, 255, 255), 1f);

            // ---- 标题 ----
            Theme.DrawText(g, "热键设置", _titleFont, Theme.Text, 16f, 12f);
            Theme.DrawText(g, AppInfo.Title, _smallFont, Theme.Muted, 16f, 32f);
            Color closeColor = _hoverHit == "close" ? Theme.Undo : Theme.Muted;
            using (Pen cross = new Pen(closeColor, 1.6f))
            {
                float cx = _closeButton.Left + _closeButton.Width / 2f;
                float cy = _closeButton.Top + _closeButton.Height / 2f;
                g.DrawLine(cross, cx - 5f, cy - 5f, cx + 5f, cy + 5f);
                g.DrawLine(cross, cx + 5f, cy + 5f, cx - 5f, cy - 5f);
                g.DrawLine(cross, cx + 5f, cy - 5f, cx - 5f, cy + 5f);
            }
            using (Pen line = new Pen(Theme.Divider, 1f))
            {
                g.DrawLine(line, 14f, HeaderHeight - 6f, Width - 14f, HeaderHeight - 6f);
            }

            // ---- 各行 ----
            for (int i = 0; i < _rows.Length; i++)
            {
                Rectangle row = RowBounds(i);
                if (i > 0)
                {
                    using (Pen line = new Pen(Theme.Divider, 1f))
                    {
                        g.DrawLine(line, 16f, row.Y, Width - 16f, row.Y);
                    }
                }

                bool editing = _captureIndex == i;
                bool rowHover = _hoverHit.StartsWith("row|", StringComparison.Ordinal) &&
                                _hoverHit.EndsWith("|" + i, StringComparison.Ordinal);
                if (editing || rowHover)
                {
                    Theme.FillRound(g, new RectangleF(6f, row.Y + 2f, Width - 12f, row.Height - 4f),
                        8f, Theme.WithAlpha(Theme.TagBack, editing ? 230 : 150));
                }

                Theme.DrawText(g, _rows[i].Label, _textFont, Theme.Text, 20f, row.Y + 11f);

                HotKeySetting current = _rows[i].Get();
                string currentText = current == null ? "未设置" : current.Display();
                RectangleF keyRect = new RectangleF(230f, row.Y + 8f, Width - 320f, 24f);
                Theme.FillRound(g, keyRect, 5f, Theme.WithAlpha(Theme.TagBack, 200));
                Theme.DrawText(g, currentText, _smallFont, Theme.Muted, keyRect,
                    StringAlignment.Center, StringAlignment.Center, true);

                string chipLabel = editing ? "按键中" : "修改";
                Color chipColor = editing ? Theme.Undo : Theme.Primary;
                DrawChip(g, EditChip(i), chipLabel, chipColor, _hoverHit == "edit|" + i, false);
            }

            // ---- 底部 ----
            using (Pen line = new Pen(Theme.Divider, 1f))
            {
                g.DrawLine(line, 14f, Height - FooterHeight + 2f, Width - 14f, Height - FooterHeight + 2f);
            }
            DrawChip(g, _resetButton, "恢复默认", Theme.Muted, _hoverHit == "reset", false);

            string hint = _captureIndex >= 0
                ? (_captured == null
                    ? "按下任意键作为新组合；Esc 取消"
                    : "新组合：" + _captured.Display() + "   Enter 确认 / Esc 取消")
                : "点「修改」后直接按新组合键；保存立即生效，无需重启";
            Theme.DrawText(g, hint, _smallFont, Theme.Muted,
                new RectangleF(104f, Height - FooterHeight + 10f, Width - 118f, 24f),
                StringAlignment.Near, StringAlignment.Center, true);

            if (_status.Length > 0)
            {
                Theme.DrawText(g, _status, _smallFont, _statusWarning ? Theme.Undo : Theme.Primary,
                    new RectangleF(14f, Height - FooterHeight + 36f, Width - 28f, 22f),
                    StringAlignment.Near, StringAlignment.Center, true);
            }
        }

        private static void DrawChip(Graphics g, Rectangle r, string label, Color color,
            bool hovered, bool filled)
        {
            RectangleF rect = new RectangleF(r.X, r.Y, r.Width, r.Height);
            Color back = filled ? color : Theme.WithAlpha(color, hovered ? 70 : 36);
            Theme.FillRound(g, rect, r.Height / 2f, back);
            Theme.OutlineRound(g, rect, r.Height / 2f, Theme.WithAlpha(color, hovered ? 220 : 140), 1f);
            Theme.DrawText(g, label, Theme.MakeFont(9f),
                filled ? Theme.BackdropSoft : color, rect,
                StringAlignment.Center, StringAlignment.Center, false);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // 点到别处即关闭；正在捕获的组合直接作废。
            Close();
        }
    }
}
