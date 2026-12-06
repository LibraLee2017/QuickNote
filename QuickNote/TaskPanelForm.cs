using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace QuickNote
{
    /// <summary>
    /// 胶囊上方弹出的任务面板。全 GDI+ 自绘：清单 / 仓库两个视图、
    /// 勾选划线动画、5 秒撤销、灵感归档与升级、滚轮滚动。
    /// </summary>
    internal sealed class TaskPanelForm : Form
    {
        private const int HeaderHeight = 50;
        private const int SearchHeight = 40;
        private const int RowHeight = 58;
        private const int FooterHeight = 30;
        private const int PanelWidth = 366;
        private const int MaxPanelHeight = 520;

        public event EventHandler CloseRequested;

        private sealed class Row
        {
            public NoteItem Item;
            public Rectangle Bounds;
            public Dictionary<string, Rectangle> Actions = new Dictionary<string, Rectangle>();
        }

        private readonly DataManager _data;
        private readonly AppConfig _config;
        private readonly Timer _tick;
        private readonly TextBox _search;
        private readonly List<Row> _rows = new List<Row>();
        private readonly Font _titleFont;
        private readonly Font _subFont;
        private readonly Font _textFont;
        private readonly Font _smallFont;
        private readonly Font _tagFont;

        private List<NoteItem> _items = new List<NoteItem>();
        private bool _archiveView;
        private string _filter = string.Empty;
        private string _hoverHit = string.Empty;
        private int _scroll;
        private int _contentHeight;
        private double _openT = 1.0;
        private bool _needPaint;
        private Rectangle _listRect;
        private Rectangle _viewButton;
        private Rectangle _closeButton;
        private Rectangle _pinButton;   // 右上角图钉：固定后不自动收起
        private bool _pinned;
        private readonly HoverCardForm _card;   // 自绘悬停卡片，取代不可靠的系统 ToolTip
        private string _tipText;        // 当前悬停目标文本（null = 无提示）
        private int _tipHoverTicks;     // 悬停计时，16ms/tick
        private bool _tipShown;         // 卡片是否已弹出
        private Point _tipPoint;        // 鼠标客户区坐标（用于卡片水平跟随）
        private const int TipDelayTicks = 22;      // ≈350ms 后弹出
        private Point _baseLocation;
        private bool _dragging;           // 图钉固定后，拖动标题栏移动面板
        private bool _suppressClick;      // 拖动刚结束：吞掉随之而来的 Click，避免误触按钮
        private bool _userMoved;          // 用户拖动过：关闭再打开时保留该位置，不再跟随胶囊
        private Point _dragOrigin;        // 拖动起点（屏幕坐标）
        private Point _dragPanelOrigin;   // 拖动起点的面板 Location
        private TextBox _editBox;    // 双击条目后浮出的行内编辑框
        private string _editingId;
        private int _selectedIndex = -1; // 键盘导航当前行，-1 表示未选中

        public TaskPanelForm(DataManager data, AppConfig config)
        {
            _data = data;
            _config = config;
            _titleFont = Theme.MakeFont(12f, FontStyle.Bold);
            _subFont = Theme.MakeFont(9f);
            _textFont = Theme.MakeFont(10.5f);
            _smallFont = Theme.MakeFont(8.5f);
            _tagFont = Theme.MakeFont(8.5f);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Theme.Backdrop;
            Size = new Size(PanelWidth, 420);
            Opacity = 0.97;
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            _search = new TextBox();
            _search.Location = new Point(14, HeaderHeight + 4);
            _search.Size = new Size(PanelWidth - 28, 28);
            _search.BorderStyle = BorderStyle.None;
            _search.BackColor = Theme.TagBack;
            _search.ForeColor = Theme.Text;
            _search.Font = Theme.MakeFont(10f);
            _search.Visible = false;
            _search.TextChanged += delegate(object s, EventArgs e)
            {
                // 纯空格 / 前后空白不作为过滤词：键盘操作时空格可能误入搜索框，
                // 若不过滤掉就会把全部条目隐藏，看起来像"清单和仓库都空了"。
                _filter = (_search.Text ?? string.Empty).Trim();
                RefreshData();
            };
            _search.MouseWheel += delegate(object s, MouseEventArgs e) { HandleWheel(e); };
            Controls.Add(_search);

            _tick = new Timer();
            _tick.Interval = 16;
            _tick.Tick += OnTick;

            // 长文本悬停提示：自绘卡片窗体，完全自己控制位置与状态。
            _card = new HoverCardForm();

            RefreshData();
            Theme.ApplyRoundedRegion(this, 12f);
        }

        /// <summary>图钉状态：固定后 MainForm 不因失焦 / 悬停移开自动收起本面板。</summary>
        public bool Pinned { get { return _pinned; } }

        /// <summary>
        /// 悬停卡片的屏幕矩形（未显示时为 Rectangle.Empty）。MainForm 的悬停巡检
        /// 据此把卡片区域也视为"仍在面板上"，避免光标移到卡片上时面板被误收起。
        /// </summary>
        public Rectangle HoverCardBounds
        {
            get
            {
                if (_card == null || !_card.IsCardShown) return Rectangle.Empty;
                return _card.Bounds;
            }
        }

        /// <summary>
        /// 显示时不抢焦点：悬停徽章展开的是"预览"，不能打断用户正在进行的输入。
        /// 点击胶囊 / 列表热键打开时，由 MainForm 显式 Activate。
        /// </summary>
        protected override bool ShowWithoutActivation
        {
            get { return true; }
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

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02E0) // WM_DPICHANGED
            {
                Theme.ApplyRoundedRegion(this, 12f);
                Invalidate();
            }
            base.WndProc(ref m);
        }

        /// <summary>根据胶囊位置把面板放到其上方，自动适配工作区高度（含负坐标多屏）。</summary>
        public void PositionRelativeTo(Form capsule)
        {
            Rectangle area = Screen.FromRectangle(capsule.Bounds).WorkingArea;
            int x = Math.Min(capsule.Right - PanelWidth, area.Right - PanelWidth - 12);
            if (x < area.Left + 12) x = area.Left + 12;
            int y;
            // 胶囊贴屏幕上边缘时上方没有空间，改为向下方展开面板。
            if (capsule.Top - area.Top < 260)
            {
                y = capsule.Bottom + 10;
                int height = Math.Min(MaxPanelHeight, Math.Max(240, area.Bottom - y - 12));
                Size = new Size(PanelWidth, height);
                if (y + height > area.Bottom - 8) y = Math.Max(area.Top + 8, area.Bottom - height - 8);
            }
            else
            {
                int available = capsule.Top - area.Top - 14;
                int height = Math.Min(MaxPanelHeight, Math.Max(240, available));
                Size = new Size(PanelWidth, height);
                y = capsule.Top - height - 10;
                if (y < area.Top + 8) y = area.Top + 8;
            }
            // 用户手动拖过面板就保留该位置，关闭再打开不再跳回胶囊上方。
            if (!_userMoved)
            {
                _baseLocation = new Point(x, y);
                Location = _baseLocation;
            }
            Theme.ApplyRoundedRegion(this, 12f);
            LayoutRows();
            _needPaint = true;
        }

        public void BeginOpen()
        {
            _openT = 0;
            Opacity = 0;
            Location = new Point(_baseLocation.X, _baseLocation.Y + 10);
            _scroll = 0;
            _tick.Start();
            if (_archiveView) _search.Focus();
        }

        public void SetView(bool archive)
        {
            _archiveView = archive;
            // 清单和仓库都提供搜索（v1.8.0 起不再只限仓库视图）。
            _search.Visible = true;
            _filter = (_search.Text ?? string.Empty).Trim();
            _scroll = 0;
            RefreshData();
        }

        public void RefreshData()
        {
            CancelEdit(); // 列表即将重排，行内编辑框位置会失效，先取消
            // 勾选/删除会让数据即时变化，尽量按 id 保持选中行，避免焦点跳回首行。
            string selectedId = null;
            if (_selectedIndex >= 0 && _selectedIndex < _rows.Count)
                selectedId = _rows[_selectedIndex].Item.Id;

            List<NoteItem> source = _archiveView ? _data.GetHistory() : _data.GetActive();
            if (!string.IsNullOrEmpty(_filter))
            {
                string f = _filter;
                source = source.FindAll(delegate(NoteItem n)
                {
                    return n.Text != null &&
                           n.Text.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0;
                });
            }
            _items = source;
            LayoutRows();

            _selectedIndex = -1;
            if (selectedId != null)
            {
                for (int i = 0; i < _rows.Count; i++)
                {
                    if (_rows[i].Item.Id == selectedId) { _selectedIndex = i; break; }
                }
            }
            _needPaint = true;
        }

        private void LayoutRows()
        {
            _rows.Clear();
            // 两个视图都有搜索框，行区起点一致。
            int top = HeaderHeight + SearchHeight + 4;
            int y = top;
            int right = PanelWidth - 14;

            foreach (NoteItem item in _items)
            {
                Row row = new Row();
                row.Item = item;
                row.Bounds = new Rectangle(0, y, PanelWidth, RowHeight);

                if (!_archiveView)
                {
                    if (item.IsTodo)
                    {
                        row.Actions["check"] = new Rectangle(16, y + 18, 22, 22);
                    }
                    if (item.IsIdea)
                    {
                        row.Actions["archive"] = new Rectangle(right - 44, y + 17, 40, 24);
                        row.Actions["promote"] = new Rectangle(right - 90, y + 17, 40, 24);
                    }
                    else if (item.PendingUndo)
                    {
                        row.Actions["undo"] = new Rectangle(right - 72, y + 16, 68, 26);
                    }
                }
                else
                {
                    row.Actions["restore"] = new Rectangle(right - 44, y + 17, 40, 24);
                    row.Actions["delete"] = new Rectangle(right - 78, y + 17, 30, 24);
                }

                _rows.Add(row);
                y += RowHeight;
            }

            _contentHeight = y - top + 10;
            _listRect = new Rectangle(0, top, PanelWidth, Math.Max(60, Height - top - FooterHeight));
            // 视图切换 | 图钉 | 关闭，从右往左排布
            _viewButton = new Rectangle(PanelWidth - 118, 13, 52, 24);
            _pinButton = new Rectangle(PanelWidth - 58, 13, 18, 24);
            _closeButton = new Rectangle(PanelWidth - 34, 13, 22, 24);
            ClampScroll();
        }

        private void ClampScroll()
        {
            int max = Math.Max(0, _contentHeight - _listRect.Height);
            if (_scroll < 0) _scroll = 0;
            if (_scroll > max) _scroll = max;
        }

        private void OnTick(object sender, EventArgs e)
        {
            bool dirty = false;
            if (_openT < 1.0)
            {
                _openT += 0.055;
                if (_openT > 1.0) _openT = 1.0;
                double k = Theme.EaseOutCubic(_openT);
                Opacity = 0.97 * k;
                Location = new Point(_baseLocation.X, _baseLocation.Y + (int)(10.0 * (1.0 - k)));
                dirty = true;
            }
            foreach (NoteItem item in _items)
            {
                if (!item.PendingUndo) continue;
                if (item.CheckProgress < 1f)
                {
                    item.CheckProgress = Math.Min(1f, item.CheckProgress + 0.08f);
                }
                if (item.FadeProgress < 1f)
                {
                    item.FadeProgress = Math.Min(1f, item.FadeProgress + 0.05f);
                }
                dirty = true; // 撤销倒计时需要持续刷新
            }
            TickTooltip();
            if (dirty || _needPaint)
            {
                Invalidate();
                _needPaint = false;
            }
        }

        private void HandleWheel(MouseEventArgs e)
        {
            if (_editBox != null) CancelEdit(); // 滚动会让行内编辑框错位，先取消
            _scroll -= e.Delta / 3;
            ClampScroll();
            _needPaint = true;
            // 光标下的行变了，tooltip 内容随之刷新
            UpdateTooltip(HitTest(PointToClient(Cursor.Position)));
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            HandleWheel(e);
            base.OnMouseWheel(e);
        }

        /// <summary>图钉固定后，按住标题栏空白处即可拖动面板到任意位置。</summary>
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _pinned &&
                e.Location.Y >= 0 && e.Location.Y < HeaderHeight &&
                !_closeButton.Contains(e.Location) && !_pinButton.Contains(e.Location) &&
                !_viewButton.Contains(e.Location))
            {
                _dragging = true;
                _suppressClick = false;
                _dragOrigin = Cursor.Position;
                _dragPanelOrigin = Location;
                Capture = true;
                HideTooltip();
                Cursor = Cursors.SizeAll;
                return;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging)
            {
                Point cur = Cursor.Position;
                Location = new Point(_dragPanelOrigin.X + cur.X - _dragOrigin.X,
                                     _dragPanelOrigin.Y + cur.Y - _dragOrigin.Y);
                _baseLocation = Location; // 拖动后的位置成为下次展开动画的基准
                if (Math.Abs(cur.X - _dragOrigin.X) + Math.Abs(cur.Y - _dragOrigin.Y) > 3)
                {
                    _suppressClick = true; // 真的移动过才吞 Click，原地点击仍可操作按钮
                    _userMoved = true;     // 记住自定义位置，下次展开不再跟随胶囊
                }
                return;
            }
            string hit = HitTest(e.Location);
            if (hit != _hoverHit)
            {
                _hoverHit = hit;
                _needPaint = true;
            }
            Cursor = (hit.Length > 0 && !hit.StartsWith("row|", StringComparison.Ordinal))
                ? Cursors.Hand : Cursors.Default;
            UpdateTooltip(hit);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                Cursor = Cursors.Default;
                return;
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            UpdateTooltip(null);
            base.OnMouseLeave(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            // 面板收起时独立卡片不会随之隐藏，显式收掉，避免"关了列表还挂着提示"。
            if (!Visible) HideTooltip();
            base.OnVisibleChanged(e);
        }

        /// <summary>
        /// 悬浮提示：行内文本被省略号截断（或多行只显示第一行）时显示完整内容；
        /// 图钉按钮提示固定语义。系统 ToolTip 在本面板上不可靠（1.9.6/1.9.7 返工），
        /// 现改由自绘卡片承载：这里只记下悬停文本与鼠标位置，由 OnTick 计时弹出。
        /// </summary>
        private void UpdateTooltip(string hit)
        {
            string text = null;
            if (hit == "pin")
            {
                text = _pinned ? "已固定 · 可拖动标题栏移动面板，点击取消固定"
                               : "固定面板 · 打开期间不自动收起";
            }
            else if (hit != null && hit.StartsWith("row|", StringComparison.Ordinal))
            {
                string id = hit.Substring(4);
                foreach (Row row in _rows)
                {
                    if (row.Item.Id == id)
                    {
                        if (IsRowTextTruncated(row.Item)) text = row.Item.Text;
                        break;
                    }
                }
            }
            if (text == _tipText)
            {
                // 同一目标内移动：只更新候选坐标（尚未弹出时 tooltip 会跟到新位置），
                // 已弹出则保持在首次弹出的位置，避免 Hide/Show 造成闪烁。
                if (!_tipShown) _tipPoint = PointToClient(Cursor.Position);
                return;
            }
            HideTooltip();
            _tipText = text;
            _tipHoverTicks = 0;
            _tipPoint = PointToClient(Cursor.Position);
        }

        /// <summary>立即隐藏提示并复位弹出状态。</summary>
        private void HideTooltip()
        {
            if (_card != null) _card.HideCard();
            _tipShown = false;
        }

        /// <summary>由 16ms 的 OnTick 驱动：悬停满 350ms 后弹出自绘卡片。</summary>
        private void TickTooltip()
        {
            if (string.IsNullOrEmpty(_tipText))
            {
                if (_tipShown) HideTooltip();
                return;
            }
            if (_tipShown)
            {
                // 卡片固定在面板正上方、鼠标水平跟随；持续刷新位置以便鼠标横向移动时跟随。
                _card.ShowFor(_tipText, Bounds, PointToScreen(_tipPoint));
                return;
            }
            _tipHoverTicks++;
            if (_tipHoverTicks >= TipDelayTicks)
            {
                try
                {
                    _card.ShowFor(_tipText, Bounds, PointToScreen(_tipPoint));
                    _tipShown = true;
                }
                catch (Exception)
                {
                    // 极端情况下卡片句柄异常，忽略，不影响面板本身。
                }
            }
        }

        /// <summary>主文本是否被行内省略号截断，或多行文本在单行区域内显示不全。</summary>
        private bool IsRowTextTruncated(NoteItem item)
        {
            string text = item.Text;
            if (string.IsNullOrEmpty(text)) return false;
            if (text.IndexOf('\n') >= 0) return true; // 单行行高只放得下第一行
            float avail = PanelWidth - 50f - GetRowTextReserve(item);
            // 度量方式必须与 DrawRow 的实际绘制完全一致：那里 Theme.DrawText 用的是
            // 默认 StringFormat（含 GDI+ 字距 padding + EllipsisCharacter）。此前用
            // GenericTypographic 量得偏窄，像"很长的普通条目…"这类临界长度的文本
            // 会被误判为未截断——画面上明明有省略号，却不弹悬停卡片（v2.0.0 修复）。
            using (Graphics g = CreateGraphics())
            using (StringFormat sf = new StringFormat())
            {
                sf.FormatFlags = StringFormatFlags.NoWrap;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                SizeF size = g.MeasureString(text, _textFont, int.MaxValue, sf);
                return size.Width > avail;
            }
        }

        /// <summary>行内主文本右侧预留宽度，与 DrawRow 保持一致。</summary>
        private int GetRowTextReserve(NoteItem item)
        {
            if (!_archiveView && item.IsIdea) return 100;
            if (!_archiveView && item.PendingUndo) return 82;
            if (_archiveView) return 94;
            return 24;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                EventHandler handler = CloseRequested;
                if (handler != null) handler(this, EventArgs.Empty);
                return;
            }
            base.OnKeyDown(e);
        }

        /// <summary>
        /// 面板展开后的键盘操作：↑↓ 切换条目并滚动跟随，Space 勾选/取消完成，
        /// Delete 删除当前条目。搜索框或行内编辑框聚焦时让出 Space/Delete，
        /// 保证仍可正常输入空格与删除字符。
        /// </summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            bool inEditor = _editBox != null && _editBox.Focused;
            bool inSearch = _search != null && _search.Focused;

            if (key == Keys.Up || key == Keys.Down)
            {
                if (inEditor) return base.ProcessCmdKey(ref msg, keyData);
                if (_rows.Count > 0)
                {
                    if (inSearch) YieldFocusFromSearch();
                    int next = _selectedIndex < 0
                        ? (key == Keys.Up ? _rows.Count - 1 : 0)
                        : _selectedIndex + (key == Keys.Up ? -1 : 1);
                    if (next < 0) next = 0;
                    if (next >= _rows.Count) next = _rows.Count - 1;
                    _selectedIndex = next;
                    EnsureRowVisible(next);
                    _needPaint = true;
                }
                return true;
            }

            if (key == Keys.Space || key == Keys.Delete)
            {
                // 搜索框有真实文字时让出空格/删除键（仍可输入）；仅有一个误入的空格
                // 时视为无内容，交还焦点并当作列表操作，避免"按空格却输入空格"。
                if (inSearch && !string.IsNullOrEmpty(_search.Text.Trim()))
                    return base.ProcessCmdKey(ref msg, keyData);
                if (inSearch) YieldFocusFromSearch();
                if (inEditor || _selectedIndex < 0 ||
                    _selectedIndex >= _rows.Count)
                    return base.ProcessCmdKey(ref msg, keyData);

                string id = _rows[_selectedIndex].Item.Id;
                if (key == Keys.Space)
                {
                    if (_archiveView) ApplyAction("restore", id);
                    else
                    {
                        NoteItem sel = _data.Find(id);
                        if (sel != null && sel.IsIdea) ApplyAction("archive", id);
                        else ApplyAction("check", id);
                    }
                }
                else
                {
                    if (_archiveView) ApplyAction("delete", id);
                    else _data.DeleteActive(id);
                }
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>
        /// 把焦点从搜索框交还给窗体：ToolWindow + ShowWithoutActivation 下
        /// 单纯 Focus() 不生效，必须先清 ActiveControl 再 Focus，否则空格会
        /// 被 TextBox 吞掉并成为过滤词。
        /// </summary>
        private void YieldFocusFromSearch()
        {
            ActiveControl = null;
            Focus();
        }

        private void EnsureRowVisible(int index)
        {
            if (index < 0 || index >= _rows.Count) return;
            Rectangle b = _rows[index].Bounds;
            if (b.Top - _scroll < _listRect.Top)
                _scroll = b.Top - _listRect.Top;
            else if (b.Bottom - _scroll > _listRect.Bottom)
                _scroll = b.Bottom - _listRect.Bottom;
            ClampScroll();
        }

        private string HitTest(Point p)
        {
            if (_closeButton.Contains(p)) return "close";
            if (_pinButton.Contains(p)) return "pin";
            if (_viewButton.Contains(p)) return "view";
            if (!_listRect.Contains(p)) return string.Empty;

            Point content = new Point(p.X, p.Y + _scroll);
            foreach (Row row in _rows)
            {
                if (!row.Bounds.Contains(content)) continue;
                foreach (KeyValuePair<string, Rectangle> action in row.Actions)
                {
                    if (action.Value.Contains(content)) return action.Key + "|" + row.Item.Id;
                }
                return "row|" + row.Item.Id;
            }
            return string.Empty;
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (_suppressClick)
            {
                _suppressClick = false;
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                string hit = HitTest(e.Location);
                if (hit == "close")
                {
                    EventHandler handler = CloseRequested;
                    if (handler != null) handler(this, EventArgs.Empty);
                    return;
                }
                if (hit == "view")
                {
                    SetView(!_archiveView);
                    if (_archiveView) _search.Focus();
                    return;
                }
                if (hit == "pin")
                {
                    _pinned = !_pinned;
                    if (!_pinned) _userMoved = false; // 解除固定：下次展开重新跟随胶囊
                    UpdateTooltip(hit);
                    _needPaint = true;
                    return;
                }
                if (!hit.StartsWith("row|", StringComparison.Ordinal) && hit.Length > 0)
                {
                    string[] parts = hit.Split('|');
                    if (parts.Length == 2) ApplyAction(parts[0], parts[1]);
                }
            }
            base.OnMouseClick(e);
        }

        private void ApplyAction(string action, string id)
        {
            switch (action)
            {
                case "check":
                    {
                        // 再点一次勾选框即取消完成，不必刻意找「撤销」按钮。
                        NoteItem clicked = _data.Find(id);
                        if (clicked != null && clicked.PendingUndo) _data.UndoComplete(id);
                        else _data.BeginComplete(id);
                    }
                    break;
                case "undo": _data.UndoComplete(id); break;
                case "promote": _data.PromoteIdea(id); break;
                case "archive": _data.ArchiveIdea(id); break;
                case "restore": _data.RestoreFromHistory(id); break;
                case "delete": _data.DeleteForever(id); break;
            }
            _needPaint = true;
        }

        /// <summary>双击条目 → 行内编辑。Enter 保存，Esc / 点击别处取消。</summary>
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                string hit = HitTest(e.Location);
                if (hit.StartsWith("row|", StringComparison.Ordinal))
                {
                    BeginEdit(hit.Substring(4));
                    return;
                }
            }
            base.OnMouseDoubleClick(e);
        }

        private void BeginEdit(string id)
        {
            CancelEdit();
            NoteItem item = _data.Find(id);
            if (item == null) return;

            // 找到该条目所在行（考虑滚动偏移），把编辑框浮在文字位置上。
            Point content = new Point(0, 0);
            Row target = null;
            foreach (Row row in _rows)
            {
                if (row.Item.Id == id)
                {
                    target = row;
                    break;
                }
            }
            if (target == null) return;
            int screenY = target.Bounds.Y - _scroll;
            if (screenY < _listRect.Top || screenY + target.Bounds.Height > _listRect.Bottom) return;

            _editingId = id;
            _editBox = new TextBox();
            _editBox.Location = new Point(18, screenY + 14);
            _editBox.Size = new Size(Width - 128, 28);
            _editBox.BorderStyle = BorderStyle.FixedSingle;
            _editBox.BackColor = Theme.TagBack;
            _editBox.ForeColor = Theme.Text;
            _editBox.Font = _textFont;
            _editBox.Text = item.Text;
            _editBox.KeyDown += delegate(object s, KeyEventArgs ev)
            {
                if (ev.KeyCode == Keys.Enter)
                {
                    ev.SuppressKeyPress = true;
                    CommitEdit();
                }
                else if (ev.KeyCode == Keys.Escape)
                {
                    ev.SuppressKeyPress = true;
                    CancelEdit();
                }
            };
            _editBox.LostFocus += delegate(object s, EventArgs ev) { CancelEdit(); };
            Controls.Add(_editBox);
            _editBox.BringToFront();
            _editBox.Focus();
            _editBox.Select(_editBox.TextLength, 0);
        }

        private void CommitEdit()
        {
            if (_editBox == null) return;
            string id = _editingId;
            string text = _editBox.Text;
            TeardownEditBox();
            if (!string.IsNullOrEmpty(id)) _data.Rename(id, text);
            RefreshData();
        }

        private void CancelEdit()
        {
            if (_editBox == null) return;
            TeardownEditBox();
            _needPaint = true;
        }

        private void TeardownEditBox()
        {
            // 先清空字段再销毁局部引用：Dispose 处于焦点的编辑框会同步触发
            // LostFocus -> CancelEdit 重入本方法，若后清字段会被重入置 null，
            // 外层继续 Dispose 时抛 NullReferenceException（v1.8.1 修复）。
            TextBox box = _editBox;
            _editBox = null;
            _editingId = null;
            if (box == null || box.IsDisposed) return;
            Controls.Remove(box);
            box.Dispose();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.PrepareGraphics(g);
            g.Clear(Theme.Backdrop);

            RectangleF outer = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Theme.OutlineRound(g, outer, 12f, Color.FromArgb(100, 255, 255, 255), 1f);

            // ---- 标题栏 ----
            Theme.DrawText(g, "QuickNote", _titleFont, Theme.Text, 16f, 10f);
            string subtitle = _archiveView
                ? "历史记录 " + _rows.Count + " 条"
                : "未完成 " + _data.CountUndoneTodo() + "   ·   灵感 " + _data.CountIdea();
            Theme.DrawText(g, subtitle, _subFont, Theme.Muted, 16f, 30f);

            string viewLabel = _archiveView ? "清单" : "仓库";
            DrawChip(g, _viewButton, viewLabel, Theme.Primary, _hoverHit == "view", false);
            Color closeColor = _hoverHit == "close" ? Theme.Undo : Theme.Muted;
            using (Pen cross = new Pen(closeColor, 1.6f))
            {
                float cx = _closeButton.Left + _closeButton.Width / 2f;
                float cy = _closeButton.Top + _closeButton.Height / 2f;
                g.DrawLine(cross, cx - 5f, cy - 5f, cx + 5f, cy + 5f);
                g.DrawLine(cross, cx + 5f, cy - 5f, cx - 5f, cy + 5f);
            }

            // ---- 图钉按钮 ----
            bool pinHover = _hoverHit == "pin";
            if (_pinned || pinHover)
            {
                Theme.FillRound(g, new RectangleF(_pinButton.X, _pinButton.Y,
                    _pinButton.Width, _pinButton.Height), 6f,
                    _pinned ? Theme.WithAlpha(Theme.Primary, 45)
                            : Theme.WithAlpha(Theme.TagBack, 235));
            }
            Color pinColor = _pinned ? Theme.Primary : Theme.Muted;
            float pcx = _pinButton.Left + _pinButton.Width / 2f;
            float pcy = _pinButton.Top + _pinButton.Height / 2f - 1f;
            using (SolidBrush head = new SolidBrush(pinColor))
            {
                g.FillEllipse(head, pcx - 4f, pcy - 8f, 8f, 8f);          // 针帽
            }
            using (Pen needle = new Pen(pinColor, 1.5f))
            {
                g.DrawLine(needle, pcx, pcy, pcx, pcy + 8f);               // 针杆
                g.DrawLine(needle, pcx - 3f, pcy, pcx + 3f, pcy);          // 针肩
            }

            using (Pen line = new Pen(Theme.Divider, 1f))
            {
                g.DrawLine(line, 14f, HeaderHeight - 0.5f, Width - 14f, HeaderHeight - 0.5f);
            }

            if (_search.Visible)
            {
                using (Pen line = new Pen(Theme.Divider, 1f))
                {
                    g.DrawLine(line, 14f, HeaderHeight + SearchHeight - 4f,
                        Width - 14f, HeaderHeight + SearchHeight - 4f);
                }
            }

            // ---- 列表 ----
            if (_rows.Count == 0)
            {
                string empty;
                if (!string.IsNullOrEmpty(_filter)) empty = "没有匹配的记录";
                else if (_archiveView) empty = "仓库还是空的";
                else empty = "暂无待办 · 按 " + _config.HotKey.Display() + " 记一条";
                Theme.DrawText(g, empty, _textFont, Theme.Muted,
                    new RectangleF(20f, _listRect.Top + 30f, Width - 40f, 30f),
                    StringAlignment.Center, StringAlignment.Center, true);
            }
            else
            {
                g.SetClip(_listRect);
                g.TranslateTransform(0, -_scroll);
                string selectedId = _selectedIndex >= 0 && _selectedIndex < _rows.Count
                    ? _rows[_selectedIndex].Item.Id : null;
                foreach (Row row in _rows)
                {
                    if (row.Bounds.Bottom - _scroll < _listRect.Top) continue;
                    if (row.Bounds.Top - _scroll > _listRect.Bottom) continue;
                    DrawRow(g, row, row.Item.Id == selectedId);
                }
                g.ResetTransform();
                g.ResetClip();
            }

            // ---- 滚动条 ----
            if (_contentHeight > _listRect.Height)
            {
                float ratio = (float)_listRect.Height / _contentHeight;
                int barHeight = Math.Max(24, (int)(_listRect.Height * ratio));
                int track = _listRect.Height - barHeight;
                int maxScroll = Math.Max(1, _contentHeight - _listRect.Height);
                int barY = _listRect.Top + (int)(track * ((float)_scroll / maxScroll));
                Theme.FillRound(g, new RectangleF(Width - 7f, barY, 3f, barHeight), 1.5f,
                    Theme.WithAlpha(Theme.Primary, 150));
            }

            // ---- 底部提示 ----
            using (Pen line = new Pen(Theme.Divider, 1f))
            {
                g.DrawLine(line, 14f, Height - FooterHeight + 2f, Width - 14f, Height - FooterHeight + 2f);
            }
            string hint = _archiveView
                ? "↑↓ 选择  Space 恢复  Del 删除  ·  双击编辑"
                : "↑↓ 选择  Space 勾选  Del 删除  ·  勾选后 " + _config.UndoSeconds + " 秒可撤销";
            Theme.DrawText(g, hint, _smallFont, Theme.WithAlpha(Theme.Muted, 210),
                new RectangleF(14f, Height - FooterHeight + 4f, Width - 28f, FooterHeight - 6f),
                StringAlignment.Center, StringAlignment.Center, true);
        }

        private void DrawRow(Graphics g, Row row, bool selected)
        {
            NoteItem item = row.Item;
            Rectangle b = row.Bounds;
            bool hovered = _hoverHit.EndsWith("|" + item.Id, StringComparison.Ordinal);

            if (selected)
            {
                Theme.FillRound(g, new RectangleF(6f, b.Y + 2f, Width - 12f, b.Height - 4f), 8f,
                    Theme.WithAlpha(Theme.Primary, 38));
                using (SolidBrush bar = new SolidBrush(Theme.Primary))
                {
                    g.FillRectangle(bar, 7f, b.Y + 6f, 2.5f, b.Height - 12f);
                }
            }
            else if (hovered)
            {
                Theme.FillRound(g, new RectangleF(6f, b.Y + 2f, Width - 12f, b.Height - 4f), 8f,
                    Theme.WithAlpha(Theme.TagBack, 170));
            }
            using (Pen line = new Pen(Theme.Divider, 1f))
            {
                g.DrawLine(line, 18f, b.Bottom - 1f, Width - 18f, b.Bottom - 1f);
            }

            bool isCheckHover = _hoverHit == "check|" + item.Id;
            if (_archiveView)
            {
                using (SolidBrush dot = new SolidBrush(item.IsIdea ? Theme.Idea : Theme.Done))
                {
                    g.FillEllipse(dot, 22f, b.Y + 24f, 10f, 10f);
                }
            }
            else if (item.IsIdea)
            {
                using (SolidBrush dot = new SolidBrush(Theme.Idea))
                {
                    g.FillEllipse(dot, 22f, b.Y + 24f, 10f, 10f);
                }
            }
            else if (item.PendingUndo)
            {
                DrawCheck(g, row.Actions["check"], item.CheckProgress, true);
            }
            else
            {
                if (isCheckHover)
                {
                    using (SolidBrush soft = new SolidBrush(Theme.WithAlpha(Theme.Primary, 55)))
                    {
                        g.FillEllipse(soft, row.Actions["check"]);
                    }
                }
                using (Pen pen = new Pen(Theme.WithAlpha(Theme.Primary, 210), 1.6f))
                {
                    g.DrawEllipse(pen, row.Actions["check"]);
                }
            }

            // 主文本
            int reserve = GetRowTextReserve(item);

            Color textColor = item.PendingUndo
                ? Theme.WithAlpha(Theme.Text, (int)(255 - 110 * item.FadeProgress))
                : Theme.Text;
            Font rowFont = _textFont;
            bool tempFont = false;
            if (item.PendingUndo)
            {
                rowFont = Theme.MakeFont(10.5f, FontStyle.Strikeout);
                tempFont = true;
            }
            try
            {
                Theme.DrawText(g, item.Text, rowFont, textColor,
                    new RectangleF(50f, b.Y + 8f, Width - 50f - reserve, 22f),
                    StringAlignment.Near, StringAlignment.Center, true);
            }
            finally
            {
                if (tempFont) rowFont.Dispose();
            }

            // 标签 + 来源 / 时间
            string tag;
            Color tagColor;
            if (_archiveView)
            {
                tag = item.IsIdea ? "已归档" : "已完成";
                tagColor = item.IsIdea ? Theme.Idea : Theme.Done;
            }
            else
            {
                tag = item.IsIdea ? "灵感" : (item.PendingUndo ? "待确认" : "待办");
                tagColor = item.IsIdea ? Theme.Idea : (item.PendingUndo ? Theme.Done : Theme.Primary);
            }
            RectangleF tagRect = new RectangleF(50f, b.Y + 33f, 46f, 17f);
            Theme.FillRound(g, tagRect, 5f, Theme.WithAlpha(Theme.TagBack, 235));
            Theme.DrawText(g, tag, _tagFont, tagColor, tagRect,
                StringAlignment.Center, StringAlignment.Center, false);

            string detail = string.Empty;
            Color detailColor = Theme.WithAlpha(Theme.Muted, 200);
            DateTime due;
            if (!_archiveView && !string.IsNullOrEmpty(item.DueAt) &&
                TimeExpressionParser.TryParseStored(item.DueAt, out due))
            {
                // 口语化时间识别出的截止时刻置顶显示，过期用红色提醒。
                detail = "截止 " + TimeExpressionParser.FormatDue(item.DueAt);
                detailColor = due < DateTime.Now ? Theme.Undo : Theme.Primary;
            }
            else if (_archiveView)
            {
                string when = item.IsIdea ? item.ArchivedAt : item.CompletedAt;
                detail = "完成/归档于 " + (when ?? string.Empty);
            }
            else
            {
                // v1.8.2 起清单不再显示"来自：窗口"，只显示创建时间
                detail = item.CreatedAt ?? string.Empty;
            }
            Theme.DrawText(g, detail, _smallFont, detailColor,
                new RectangleF(102f, b.Y + 33f, Width - 102f - reserve, 17f),
                StringAlignment.Near, StringAlignment.Center, true);

            // 行内操作按钮
            foreach (KeyValuePair<string, Rectangle> action in row.Actions)
            {
                if (action.Key == "check") continue;
                string label;
                Color accent;
                switch (action.Key)
                {
                    case "undo":
                        int left = Math.Max(0, (int)Math.Ceiling(_config.UndoSeconds -
                            (DateTime.Now - item.UndoStartedAt).TotalSeconds));
                        label = "撤销 " + left + "s";
                        accent = Theme.Undo;
                        break;
                    case "promote": label = "升级"; accent = Theme.Primary; break;
                    case "archive": label = "归档"; accent = Theme.Idea; break;
                    case "restore": label = "恢复"; accent = Theme.Done; break;
                    case "delete": label = "×"; accent = Theme.Undo; break;
                    default: continue;
                }
                DrawChip(g, action.Value, label, accent,
                    _hoverHit == action.Key + "|" + item.Id, action.Key == "undo");
            }
        }

        private void DrawCheck(Graphics g, Rectangle r, float progress, bool filled)
        {
            Theme.FillRound(g, new RectangleF(r.X, r.Y, r.Width, r.Height), r.Height / 2f,
                Color.FromArgb((int)(60 + 195 * progress), Theme.Done.R, Theme.Done.G, Theme.Done.B));
            if (progress < 0.35f) return;
            float k = Math.Min(1f, (progress - 0.35f) / 0.65f);
            using (Pen pen = new Pen(Color.FromArgb((int)(255 * k), 30, 30, 46), 2.2f))
            {
                float x = r.X + r.Width * 0.26f;
                float y = r.Y + r.Height * 0.52f;
                g.DrawLines(pen, new PointF[]
                {
                    new PointF(x, y),
                    new PointF(x + r.Width * 0.16f * k, y + r.Height * 0.18f * k),
                    new PointF(x + r.Width * 0.48f * k, y - r.Height * 0.24f * k)
                });
            }
        }

        private void DrawChip(Graphics g, Rectangle r, string text, Color accent, bool hover, bool filled)
        {
            RectangleF rf = new RectangleF(r.X, r.Y, r.Width, r.Height);
            Color fill = filled
                ? Theme.WithAlpha(accent, hover ? 90 : 60)
                : (hover ? Theme.WithAlpha(accent, 55) : Theme.WithAlpha(Theme.TagBack, 235));
            Theme.FillRound(g, rf, 6f, fill);
            Theme.OutlineRound(g, rf, 6f, Theme.WithAlpha(accent, hover ? 170 : 90), 1f);
            Theme.DrawText(g, text, _tagFont, accent, rf,
                StringAlignment.Center, StringAlignment.Center, false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_tick != null) _tick.Dispose();
                if (_card != null) _card.Dispose();
                if (_titleFont != null) _titleFont.Dispose();
                if (_subFont != null) _subFont.Dispose();
                if (_textFont != null) _textFont.Dispose();
                if (_smallFont != null) _smallFont.Dispose();
                if (_tagFont != null) _tagFont.Dispose();
                if (_search != null && _search.Font != null) _search.Font.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
