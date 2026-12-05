using System;
using System.Drawing;
using System.Windows.Forms;

namespace QuickNote
{
    /// <summary>
    /// 桌面悬浮胶囊。NOACTIVATE 窗口，点击它不会抢走用户当前焦点。
    /// 支持悬停放大、拖动换位置、贴左右边缘自动缩进（手机悬浮球式）、主屏右下角定位。
    /// 右侧总数徽章同时是列表入口：鼠标悬停即展开列表（OpenListRequested）。
    /// </summary>
    internal sealed class CapsuleForm : Form
    {
        private const int WM_DPICHANGED = 0x02E0;
        private const int BaseWidth = 198;
        private const int BaseHeight = 42;
        private const int PeekWidth = 32;      // 左右缩进后露在屏幕内的宽度
        private const int PeekHeight = 8;      // 顶部缩进后露在屏幕内的高度（只露一小条）
        private const int DockThreshold = 46;  // 松手时距边缘多少像素内吸附
        private const int DockCooldownMs = 650;// 吸附后短时间内不因悬停弹出
        private const int DeployHoldMs = 1500; // 打开列表时强制展开的保持时间
        private const int BadgeHoverDelayMs = 180; // 悬停徽章多久后展开列表（防掠过误触）
        private const int BadgeSuppressMs = 700;   // 点击/拖动后徽章悬停的抑制时长

        private enum DockSide { None, Left, Right, Top }

        public event EventHandler ToggleRequested;
        /// <summary>鼠标悬停到右侧总数徽章时触发（进入边沿触发一次）：主程序据此展开列表。</summary>
        public event EventHandler OpenListRequested;

        private readonly DataManager _data;
        private readonly AppConfig _config;
        private readonly Timer _anim;
        private readonly Font _font;
        private readonly Font _smallFont;  // 窄屏 / 高 DPI 下计数文字的缩小兜底
        private readonly Font _badgeFont;

        private int _todoCount;
        private int _ideaCount;
        private bool _hover;
        private double _hoverT;
        private bool _pressed;
        private bool _dragged;
        private Point _dragStart;
        private Point _locationStart;

        private DockSide _dock = DockSide.None;
        private DockSide _dockBeforePress = DockSide.None;
        private Point _outLocation;       // 贴边状态下"完全展开"时的位置
        private double _dockOut = 1.0;    // 1=完全展开，0=缩进
        private bool _dockHover;          // 按固定热区判断，不用窗口 Enter/Leave（防动画抖动）
        private int _dockHoverLostAt;
        private int _dockReadyAt;
        private int _forceDeployUntil;
        private bool _badgeHover;         // 本次悬停是否已触发展开（防重复）
        private int _badgeEnterAt;        // 光标进入徽章热区的时刻
        private int _badgeSuppressUntil;  // 点击/拖动后徽章悬停抑制截止时刻

        public CapsuleForm(DataManager data, AppConfig config)
        {
            _data = data;
            _config = config;
            _font = Theme.MakeFont(9.5f);
            _smallFont = Theme.MakeFont(8f);
            _badgeFont = Theme.MakeFont(9f, FontStyle.Bold);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Theme.Backdrop;
            Opacity = 0.94;
            Size = new Size(BaseWidth, BaseHeight);
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            _anim = new Timer();
            _anim.Interval = 16;
            _anim.Tick += OnAnimTick;
            _anim.Start();

            RefreshCount();
            Theme.ApplyRoundedRegion(this, BaseHeight / 2f);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = Theme.AddDropShadow(base.CreateParams);
                cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Win7 Aero 下尝试 DWM 毛玻璃；Win10/11 已移除该效果，统一走
            // Opacity + 圆角 Region 的降级方案（见方案书第十节）。
            Version v = Environment.OSVersion.Version;
            if (v.Major == 6 && v.Minor == 1)
            {
                NativeMethods.TryEnableBlurBehind(Handle);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DPICHANGED)
            {
                Theme.ApplyRoundedRegion(this, Height / 2f);
                Reposition();
                Invalidate();
            }
            base.WndProc(ref m);
        }

        public void RefreshCount()
        {
            int todo = _data.CountUndoneTodo();
            int idea = _data.CountIdea();
            if (todo != _todoCount || idea != _ideaCount)
            {
                _todoCount = todo;
                _ideaCount = idea;
                Invalidate();
            }
        }

        /// <summary>
        /// 启动时恢复上次拖放的位置（含贴边状态）；没有有效记忆（首次运行、
        /// 或保存的坐标已不在任何屏幕内）则回退主屏右下角。
        /// </summary>
        public void RestoreOrReposition()
        {
            if (_config.CapsuleSaved &&
                IsOnAnyScreen(_config.CapsuleLeft, _config.CapsuleTop))
            {
                ResetInteractionState();
                _outLocation = new Point(_config.CapsuleLeft, _config.CapsuleTop);
                Location = _outLocation;
                // TryDockAt 会按保存的坐标重新判断贴边，缩进状态一并还原。
                TryDockAt(_outLocation);
                return;
            }
            Reposition();
        }

        /// <summary>托盘「重置胶囊位置」：回主屏右下角，并清除位置记忆。</summary>
        public void ResetToDefault()
        {
            Reposition();
            _config.CapsuleSaved = false;
            _config.Save();
        }

        /// <summary>拖动 / 吸附结束后保存当前展开位置，下次启动原样恢复。</summary>
        private void SaveLocation()
        {
            _config.CapsuleSaved = true;
            _config.CapsuleLeft = _outLocation.X;
            _config.CapsuleTop = _outLocation.Y;
            _config.Save();
        }

        private static bool IsOnAnyScreen(int x, int y)
        {
            Rectangle r = new Rectangle(x, y, BaseWidth, BaseHeight);
            Screen[] screens = Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                if (screens[i].WorkingArea.IntersectsWith(r)) return true;
            }
            return false;
        }

        /// <summary>主屏工作区右下角。使用 WorkingArea，副屏在左侧时 X 可为负，不写死坐标。</summary>
        public void Reposition()
        {
            ResetInteractionState();
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            int margin = _config.CapsuleMargin;
            int x = area.Right - Width - margin;
            int y = area.Bottom - Height - margin;
            _outLocation = new Point(x, y);
            Location = _outLocation;
        }

        /// <summary>复位交互状态（悬停 / 吸附 / 徽章计时器），定位类方法共用。</summary>
        private void ResetInteractionState()
        {
            _dock = DockSide.None;
            _dockBeforePress = DockSide.None;
            _dockOut = 1.0;
            _hover = false;
            _dockHover = false;
            _dockHoverLostAt = 0;
            _forceDeployUntil = 0;
            _badgeHover = false;
            _badgeEnterAt = 0;
            // 复位后胶囊可能正好落在光标下，短暂抑制，避免凭空弹出列表。
            _badgeSuppressUntil = Environment.TickCount + BadgeSuppressMs;
        }

        /// <summary>列表要从胶囊旁展开；若胶囊正贴边缩进，先临时滑出完整胶囊。</summary>
        public void EnsureDeployed()
        {
            if (_dock == DockSide.None) return;
            _dockOut = 1.0;
            _forceDeployUntil = Environment.TickCount + DeployHoldMs;
            ApplyDock();
        }

        private Point TuckedLocation(DockSide side, Point outLoc, Rectangle area)
        {
            if (side == DockSide.Left) return new Point(area.Left - (Width - PeekWidth), outLoc.Y);
            if (side == DockSide.Top) return new Point(outLoc.X, area.Top - (Height - PeekHeight));
            return new Point(area.Right - PeekWidth, outLoc.Y);
        }

        private void ApplyDock()
        {
            if (_dock == DockSide.None) return;
            Rectangle area = Screen.FromRectangle(new Rectangle(_outLocation, Size)).WorkingArea;
            Point tucked = TuckedLocation(_dock, _outLocation, area);
            double t = 1.0 - _dockOut;
            int x = _outLocation.X + (int)Math.Round((tucked.X - _outLocation.X) * t);
            int y = _outLocation.Y + (int)Math.Round((tucked.Y - _outLocation.Y) * t);
            Location = new Point(x, y);
        }

        /// <summary>
        /// 固定的展开热区：完整胶囊位置向屏内/边缘外各扩一圈。
        /// 窗口正在滑动时，只要光标仍在这个固定区域内就持续保持展开，
        /// 不再用窗口边界触发 Enter/Leave，避免"弹出→离开→缩回→进入"的死循环。
        /// </summary>
        private Rectangle GetDockHotArea()
        {
            Rectangle area = Screen.FromRectangle(new Rectangle(_outLocation, Size)).WorkingArea;
            Rectangle full = new Rectangle(_outLocation, Size);
            if (_dock == DockSide.Left)
            {
                int left = area.Left - 14;
                int right = full.Right + 16;
                return new Rectangle(left, full.Top - 10, right - left, full.Height + 20);
            }
            if (_dock == DockSide.Top)
            {
                int top = area.Top - 14;
                int bottom = full.Bottom + 16;
                return new Rectangle(full.Left - 12, top, full.Width + 24, bottom - top);
            }
            int leftEdge = full.Left - 16;
            int rightEdge = area.Right + 14;
            return new Rectangle(leftEdge, full.Top - 10, rightEdge - leftEdge, full.Height + 20);
        }

        private void DockTo(DockSide side, Point location)
        {
            Rectangle area = Screen.FromRectangle(new Rectangle(location, Size)).WorkingArea;
            Point outLoc = location;
            int inset = Math.Min(_config.CapsuleMargin, 18);
            if (side == DockSide.Left) outLoc.X = area.Left + inset;
            else if (side == DockSide.Right) outLoc.X = area.Right - Width - inset;
            else outLoc.Y = area.Top + inset;
            if (side == DockSide.Top)
                outLoc.X = Math.Max(area.Left + 6, Math.Min(outLoc.X, area.Right - Width - 6));
            else
                outLoc.Y = Math.Max(area.Top + 6, Math.Min(outLoc.Y, area.Bottom - Height - 6));
            _outLocation = outLoc;
            _dock = side;
            _dockOut = 0.0;
            _hover = false;
            _dockHover = false;
            _dockHoverLostAt = 0;
            _dockReadyAt = Environment.TickCount + DockCooldownMs;
            ApplyDock();
            Invalidate();
        }

        private void TryDockAt(Point location)
        {
            Rectangle area = Screen.FromRectangle(new Rectangle(location, Size)).WorkingArea;
            int dl = Math.Abs(location.X - area.Left);
            int dr = Math.Abs(area.Right - (location.X + Width));
            int dt = Math.Abs(location.Y - area.Top);
            DockSide side = DockSide.None;
            int nearest = Math.Min(dl, Math.Min(dr, dt));
            if (nearest <= DockThreshold)
            {
                if (nearest == dt) side = DockSide.Top;
                else if (nearest == dl) side = DockSide.Left;
                else side = DockSide.Right;
            }

            if (side == DockSide.None)
            {
                _dock = DockSide.None;
                _dockOut = 1.0;
                _outLocation = location;
            }
            else
            {
                DockTo(side, location);
            }
        }

        private void OnAnimTick(object sender, EventArgs e)
        {
            int now = Environment.TickCount;
            if (_dock != DockSide.None)
            {
                // 只看固定热区，不看移动中的窗口边界；离开热区再保持 140ms，消除临界抖动。
                bool inHotArea = GetDockHotArea().Contains(Cursor.Position);
                if (inHotArea)
                {
                    _dockHover = true;
                    _dockHoverLostAt = 0;
                }
                else if (_dockHover)
                {
                    if (_dockHoverLostAt == 0) _dockHoverLostAt = now;
                    else if (now - _dockHoverLostAt >= 140) _dockHover = false;
                }
                else
                {
                    _dockHoverLostAt = 0;
                }
                _hover = _dockHover;
            }

            double hoverTarget = _hover ? 1.0 : 0.0;
            if (Math.Abs(_hoverT - hoverTarget) < 0.005) _hoverT = hoverTarget;
            else _hoverT += (hoverTarget - _hoverT) * 0.25;

            int grow = (int)(6 * _hoverT);
            Size newSize = new Size(BaseWidth + grow, BaseHeight + grow);
            if (Size != newSize)
            {
                Size = newSize;
                Theme.ApplyRoundedRegion(this, Height / 2f);
            }

            if (_dock != DockSide.None)
            {
                bool canHover = now >= _dockReadyAt;
                bool forced = now < _forceDeployUntil;
                double outTarget = (forced || _pressed || (canHover && _dockHover)) ? 1.0 : 0.0;
                if (Math.Abs(_dockOut - outTarget) < 0.005) _dockOut = outTarget;
                else _dockOut += (outTarget - _dockOut) * 0.25;
                ApplyDock();
            }
            else if (_dockOut != 1.0)
            {
                _dockOut = 1.0;
            }

            Opacity = 0.90 + 0.08 * _hoverT;
            CheckBadgeHover(now);
            Invalidate();
        }

        /// <summary>右侧总数徽章的绘制矩形；绘制与悬停判定共用，避免两处硬编码漂移。</summary>
        internal static RectangleF BadgeBounds(int width, int height)
        {
            return new RectangleF(width - 42f, 9f, 30f, height - 18f);
        }

        /// <summary>
        /// 屏幕坐标是否落在徽章热区。外扩 6/8px 容差，抵消悬停放大时窗口尺寸变化，
        /// 也不会把左侧「待办 N · 灵感 M」文字区误当作热区（两者间隔约 40px）。
        /// </summary>
        internal static bool IsBadgeHot(Point cursor, Point location, int width, int height)
        {
            RectangleF badge = BadgeBounds(width, height);
            badge.Inflate(6f, 8f);
            return badge.Contains(cursor.X - location.X, cursor.Y - location.Y);
        }

        /// <summary>
        /// 鼠标停在右侧总数徽章上就展开列表。用定时器轮询光标位置而不是 OnMouseMove：
        /// 胶囊有悬停放大 / 贴边滑动动画，窗口边界每帧都在变，MouseEnter/Leave 会来回抖动。
        /// 仅在胶囊完整展开、未按下、且不在点击抑制期内才响应；停留 180ms 后于进入边沿
        /// 触发一次，光标离开再进入才会重新触发。
        /// </summary>
        private void CheckBadgeHover(int now)
        {
            bool eligible = Visible && !_pressed && _dockOut >= 0.95;
            bool hot = eligible && IsBadgeHot(Cursor.Position, Location, Width, Height);

            if (now < _badgeSuppressUntil)
            {
                // 抑制期内不触发；光标若仍在徽章上就保持"已进入"状态，这样抑制结束后
                // 不会凭空展开一次（例如点徽标收起列表后又被立刻重新打开）。
                _badgeHover = hot;
                _badgeEnterAt = 0;
                return;
            }
            if (!hot)
            {
                _badgeHover = false;
                _badgeEnterAt = 0;
                return;
            }
            if (_badgeHover) return;                 // 已展开过，等光标离开再重新计时
            if (_badgeEnterAt == 0)                 // 刚进入，开始计时防掠过误触
            {
                _badgeEnterAt = now;
                return;
            }
            if (now - _badgeEnterAt < BadgeHoverDelayMs) return;

            _badgeHover = true;
            EventHandler handler = OpenListRequested;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (_dock == DockSide.None) _hover = true;
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_dock == DockSide.None) _hover = false;
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _pressed = true;
                _dragged = false;
                _dockBeforePress = _dock;
                if (_dock != DockSide.None)
                {
                    // 从缩进状态按下：先完整滑出，再按普通拖动处理。
                    Location = _outLocation;
                    _dockOut = 1.0;
                    _dock = DockSide.None;
                }
                _dragStart = Cursor.Position;
                _locationStart = Location;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_pressed)
            {
                Point now = Cursor.Position;
                int dx = now.X - _dragStart.X;
                int dy = now.Y - _dragStart.Y;
                if (Math.Abs(dx) > 3 || Math.Abs(dy) > 3)
                {
                    _dragged = true;
                    Location = new Point(_locationStart.X + dx, _locationStart.Y + dy);
                }
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_pressed && e.Button == MouseButtons.Left)
            {
                _pressed = false;
                // 点击 / 拖动刚结束时不响应徽章悬停，避免收起列表后又被立刻展开。
                _badgeSuppressUntil = Environment.TickCount + BadgeSuppressMs;
                _badgeEnterAt = 0;
                if (_dragged)
                {
                    TryDockAt(Location);
                    // 拖完就把位置记下来，重启后回到原地（贴边状态一并恢复）。
                    SaveLocation();
                }
                else
                {
                    if (_dockBeforePress != DockSide.None) DockTo(_dockBeforePress, Location);
                    EventHandler handler = ToggleRequested;
                    if (handler != null) handler(this, EventArgs.Empty);
                }
                _dockBeforePress = DockSide.None;
            }
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.PrepareGraphics(g);
            g.Clear(Color.Transparent);

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            float radius = Height / 2f;
            Theme.FillRound(g, rect, radius, Color.FromArgb(217, 30, 30, 46));
            int borderAlpha = (int)(80 + 90 * _hoverT);
            Theme.OutlineRound(g, rect, radius, Color.FromArgb(borderAlpha, 255, 255, 255), 1f);

            // 左侧状态点
            float cy = Height / 2f;
            using (SolidBrush dot = new SolidBrush(_todoCount > 0 ? Theme.Primary : Theme.Muted))
            {
                g.FillEllipse(dot, 14f, cy - 4f, 8f, 8f);
            }
            using (Pen halo = new Pen(Theme.WithAlpha(Theme.Primary, (int)(70 + 100 * _hoverT)), 1f))
            {
                g.DrawEllipse(halo, 12f, cy - 6f, 12f, 12f);
            }

            // 紧凑间距 + 尽量宽的绘制区，避免高 DPI 下「灵感 N」被省略号截断。
            string label = "待办 " + _todoCount + " · 灵感 " + _ideaCount;
            RectangleF textRect = new RectangleF(30f, 0f, Width - 76f, Height);
            Font font = _font;
            if (MeasureTextWidth(g, label, font) > textRect.Width)
                font = _smallFont;
            Theme.DrawText(g, label, font, Theme.Text, textRect,
                StringAlignment.Near, StringAlignment.Center, true);

            // 右侧未完成数量徽章（同时是"悬停展开列表"的热区）
            RectangleF badge = BadgeBounds(Width, Height);
            float badgeRadius = (Height - 18f) / 2f;
            Theme.FillRound(g, badge, badgeRadius,
                Theme.WithAlpha(Theme.Primary, _badgeHover ? 255 : 225));
            if (_badgeHover)
            {
                Theme.OutlineRound(g, badge, badgeRadius,
                    Theme.WithAlpha(Color.White, 170), 1f);
            }
            Theme.DrawText(g, _todoCount.ToString(), _badgeFont, Theme.BackdropSoft, badge,
                StringAlignment.Center, StringAlignment.Center, false);
        }

        private static float MeasureTextWidth(Graphics g, string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
            {
                sf.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
                return g.MeasureString(text, font, int.MaxValue, sf).Width;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_anim != null) _anim.Dispose();
                if (_font != null) _font.Dispose();
                if (_smallFont != null) _smallFont.Dispose();
                if (_badgeFont != null) _badgeFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
