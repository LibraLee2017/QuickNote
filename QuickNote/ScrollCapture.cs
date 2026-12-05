using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace QuickNote
{
    /// <summary>
    /// 微信式滚动截图：框选区域 → 浮出操作条 → 点「滚动截图」→
    /// 程序定时向下滚动并抓帧，到底自动收尾拼成长图（也支持用户自己滚鼠标）。
    /// 遮罩用 TransparencyKey 挖空选区并加 WS_EX_TRANSPARENT，鼠标事件直接穿透到目标窗口；
    /// 低级鼠标钩子只负责「发现滚轮动了」，绝不模拟滚动、不改动用户页面。
    /// </summary>
    internal sealed class ScrollCapture : IDisposable
    {
        private readonly AppConfig _config;
        private readonly string _folder;
        private Rectangle _lastSelection;
        private bool _disposed;

        public ScrollCapture(AppConfig config)
        {
            _config = config;
            _folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "QuickNote", "Screenshots");
        }

        /// <summary>刚保存的长图完整路径；取消或未抓到内容时为 null。</summary>
        public string LastSavedPath { get; private set; }

        /// <summary>本次截图是否已成功复制进剪贴板。</summary>
        public bool LastCopiedToClipboard { get; private set; }

        public void Run()
        {
            if (_disposed) return;
            try
            {
                while (true)
                {
                    Rectangle region;
                    using (SelectionForm selection = new SelectionForm(_lastSelection))
                    {
                        if (selection.ShowDialog() != DialogResult.OK) return;
                        region = selection.Selection;
                    }
                    if (region.Width < 40 || region.Height < 40) return;
                    _lastSelection = region;

                    using (Session session = new Session(region, _folder))
                    {
                        DialogResult result = session.ShowDialog();
                        if (!string.IsNullOrEmpty(session.LastSavedPath))
                        {
                            LastSavedPath = session.LastSavedPath;
                            LastCopiedToClipboard = session.LastCopiedToClipboard;
                        }
                        if (result == DialogResult.Retry) continue;
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("滚动截图失败：" + ex.Message, "QuickNote",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>供快速截图复用同一套「屏幕原样显示、任意位置起框」的交互。</summary>
        public static bool SelectRegion(out Rectangle region)
        {
            using (SelectionForm selection = new SelectionForm(Rectangle.Empty))
            {
                if (selection.ShowDialog() == DialogResult.OK)
                {
                    region = selection.Selection;
                    return region.Width >= 40 && region.Height >= 40;
                }
            }
            region = Rectangle.Empty;
            return false;
        }

        /// <summary>抓取屏幕指定区域（供快速截图复用）。</summary>
        public static Bitmap GrabRegion(Rectangle region)
        {
            return CaptureRegion(region);
        }

        private static Bitmap CaptureRegion(Rectangle region)
        {
            try
            {
                Bitmap bmp = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(region.Left, region.Top, 0, 0, region.Size,
                        CopyPixelOperation.SourceCopy);
                }
                return bmp;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // —— 亚像素滚动支持 ——
        // Excel/网页经常按"半行"像素滚动（实测 Excel 每次 61px、行高约 20px）。
        // 此时整行像素哈希全部失配，旧算法误判为"无重叠"，把整屏内容直接贴到
        // 长图下方 → 同一段内容重复多遍。改用每行的墨迹分布签名 + 上下 1 行抖动，
        // 在任意像素位移下都能找回真实重叠。
        private const int SigBuckets = 16;
        private const int MinShiftSupport = 15;
        private const int MinOverlapForShift = 12;
        // 实测真实 Excel 半行滚动的最佳位移重合度约 0.96；留余量到 0.92，
        // 容忍数字变化、选中态闪烁等动态像素，同时仍远高于周期网格的伪匹配。
        private const double ShiftMatchThreshold = 0.92;

        /// <summary>每行的墨迹分布：横向 16 桶的非背景像素数（排除白底和浅灰网格线）。</summary>
        private static int[][] RowSignatures(Bitmap bmp)
        {
            int[][] rows = new int[bmp.Height][];
            Rectangle rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                byte[] line = new byte[stride];
                for (int y = 0; y < bmp.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * stride), line, 0, stride);
                    int[] buckets = new int[SigBuckets];
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        int p = x * 4;
                        // 深色文字、蓝色数字、黄色高亮的蓝通道都算"墨迹"；
                        // 白色 (255,255,255) 与浅灰网格线 (223,227,232) 不算。
                        if (line[p] < 190 || line[p + 1] < 190 || line[p + 2] < 190)
                            buckets[x * SigBuckets / bmp.Width]++;
                    }
                    rows[y] = buckets;
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return rows;
        }

        /// <summary>
        /// previous 向下移动 shift 像素后与 current 的重合度。
        /// 允许 ±1 行抖动：亚像素滚动会把一行文字拆到两行，整行哈希无法匹配。
        /// 空白行不参与评分——它们和任何行都"相似"，会稀释判据。
        /// </summary>
        private static double SignatureScore(int[][] previous, int[][] current, int shift, out int support)
        {
            int rows = Math.Min(previous.Length, current.Length);
            int matched = 0;
            support = 0;
            for (int y = 0; y + shift < rows; y++)
            {
                int[] a = previous[y + shift];
                int ink = 0;
                for (int k = 0; k < SigBuckets; k++) ink += a[k];
                if (ink < 3) continue;
                support++;
                bool ok = false;
                for (int dy = -1; dy <= 1 && !ok; dy++)
                {
                    int yy = y + dy;
                    if (yy < 0 || yy + shift >= rows) continue;
                    int[] b = current[yy];
                    int diff = 0;
                    for (int k = 0; k < SigBuckets; k++) diff += Math.Abs(a[k] - b[k]);
                    if (diff <= 8) ok = true;
                }
                if (ok) matched++;
            }
            return support < MinShiftSupport ? 0 : (double)matched / support;
        }

        /// <summary>找 current 相对 previous 向下滚动的像素位移；找不到可靠重叠返回 -1。</summary>
        private static int FindShift(int[][] previous, int[][] current, out double score)
        {
            score = 0;
            int rows = Math.Min(previous.Length, current.Length);
            int bestShift = -1;
            double bestScore = 0;
            int support;
            for (int shift = 1; shift <= rows - MinOverlapForShift; shift++)
            {
                double s = SignatureScore(previous, current, shift, out support);
                // 并列取更大位移：相邻 1px 的位移通常同样高分，取较大者才不会
                // 把新内容算进重叠区。0.95 阈值在真实 Excel 图上实测可清晰区分。
                if (s >= ShiftMatchThreshold &&
                    (s > bestScore + 0.001 || (s >= bestScore - 0.001 && shift > bestShift)))
                {
                    bestScore = s;
                    bestShift = shift;
                }
            }
            score = bestScore;
            return bestShift;
        }

        /// <summary>
        /// 找相邻两帧的垂直重叠行数。先按整行哈希算（快且严格），再用墨迹签名
        /// 兜底亚像素滚动；两者取更可信（重叠更大）的结果。
        /// </summary>
        private static int FindOverlap(Bitmap previous, Bitmap current, bool upward)
        {
            int hashOverlap = FindOverlapCore(RowHashes(previous), RowHashes(current), upward);
            int[][] ps = RowSignatures(previous);
            int[][] cs = RowSignatures(current);
            double score;
            int shift = upward ? FindShift(cs, ps, out score) : FindShift(ps, cs, out score);
            int sigOverlap = (shift > 0 && score >= ShiftMatchThreshold)
                ? Math.Min(ps.Length, cs.Length) - shift : 0;
            return Math.Max(hashOverlap, sigOverlap);
        }

        /// <summary>逐行计算像素哈希（LockBits 整行读，量化到 4bit 容忍抗锯齿）。</summary>
        private static ulong[] RowHashes(Bitmap bmp)
        {
            ulong[] hashes = new ulong[bmp.Height];
            Rectangle rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                byte[] line = new byte[stride];
                int step = Math.Max(1, bmp.Width / 96); // 每行最多取 96 点，足够区分文字行
                for (int y = 0; y < bmp.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * stride), line, 0, stride);
                    ulong h = 14695981039346656037UL; // FNV-1a offset basis
                    for (int x = 0; x < bmp.Width; x += step)
                    {
                        int p = x * 4;
                        int q = ((line[p + 2] >> 4) << 8) |
                                ((line[p + 1] >> 4) << 4) |
                                 (line[p] >> 4);
                        h = (h ^ (ulong)q) * 1099511628211UL;
                    }
                    hashes[y] = h;
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return hashes;
        }

        private static int FindOverlapCore(ulong[] previousRows, ulong[] currentRows, bool upward)
        {
            int rows = Math.Min(previousRows.Length, currentRows.Length);
            if (rows == 0) return 0;

            // 到底后两帧是同一画面 → 整帧重叠。允许少量行不同，容忍光标闪烁、
            // 时间等动态像素；这里用逐行严格哈希，不会因为"白底"而误判。
            if (RowsSameFrame(previousRows, currentRows)) return rows;

            // 留 2 行余量，滚动很慢时也能精确算出位移，不把缓慢滚动当成到底。
            int max = rows - 2;
            if (max < 12) return 0;
            for (int k = max; k >= 12; k--)
            {
                int matched = 0;
                int threshold = (int)(k * 0.95);
                for (int i = 0; i < k; i++)
                {
                    int previousRow = upward ? i : rows - k + i;
                    int currentRow = upward ? rows - k + i : i;
                    if (previousRows[previousRow] == currentRows[currentRow]) matched++;
                    else if (matched + (k - i - 1) < threshold) break;
                }
                if (matched >= threshold) return k;
            }
            return 0;
        }

        /// <summary>两帧行哈希是否为同一画面（允许 2% 动态像素行不同）。</summary>
        private static bool RowsSameFrame(ulong[] a, ulong[] b)
        {
            int rows = Math.Min(a.Length, b.Length);
            if (rows == 0) return false;
            int diff = 0;
            for (int y = 0; y < rows; y++)
            {
                if (a[y] != b[y]) diff++;
            }
            return diff <= Math.Max(2, rows / 50);
        }

        /// <summary>按每帧的绝对 y 偏移拼接，支持向下/向上滚动和无重叠跳帧。</summary>
        private static Bitmap Stitch(List<Bitmap> frames, List<int> offsets)
        {
            int width = frames[0].Width;
            int minY = offsets[0];
            int maxY = offsets[0] + frames[0].Height;
            for (int i = 1; i < frames.Count; i++)
            {
                minY = Math.Min(minY, offsets[i]);
                maxY = Math.Max(maxY, offsets[i] + frames[i].Height);
            }

            Bitmap result = new Bitmap(width, Math.Max(1, maxY - minY), PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.Clear(Color.Transparent);
                for (int i = 0; i < frames.Count; i++)
                {
                    g.DrawImage(frames[i],
                        new Rectangle(0, offsets[i] - minY, frames[i].Width, frames[i].Height));
                }
            }
            return result;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
        }

        /// <summary>
        /// 第一步：全屏透明框选层。带颜色键的透明层在透明区域不接收鼠标，
        /// 所以改用低级鼠标钩子在任意位置按下左键开始框选；Esc 取消。
        /// </summary>
        private sealed class SelectionForm : Form
        {
            private const int WH_MOUSE_LL = 14;
            private const int WM_MOUSEMOVE = 0x0200;
            private const int WM_LBUTTONDOWN = 0x0201;
            private const int WM_LBUTTONUP = 0x0202;
            private const int WM_LBUTTONDBLCLK = 0x0203;

            [StructLayout(LayoutKind.Sequential)]
            private struct MsllHookStruct
            {
                public NativeMethods.POINT pt;
                public int mouseData;
                public int flags;
                public int time;
                public IntPtr dwExtraInfo;
            }

            private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

            [DllImport("user32.dll", SetLastError = true)]
            private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn,
                IntPtr hMod, uint dwThreadId);

            [DllImport("user32.dll")]
            private static extern bool UnhookWindowsHookEx(IntPtr hhk);

            [DllImport("user32.dll")]
            private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode,
                IntPtr wParam, IntPtr lParam);

            [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
            private static extern IntPtr GetModuleHandle(string lpModuleName);

            private readonly Font _hintFont;
            private readonly LowLevelMouseProc _hookProc;
            private Timer _watch;
            private IntPtr _hook;
            private Point _start;
            private Point _current;
            private bool _dragging;
            private bool _hasSelection;
            private DialogResult _pending = DialogResult.None;

            public SelectionForm(Rectangle initial)
            {
                _hintFont = Theme.MakeFont(13f);
                _hookProc = new LowLevelMouseProc(MouseHookProc);
                Rectangle virtualScreen = SystemInformation.VirtualScreen;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(virtualScreen.Left, virtualScreen.Top);
                Size = virtualScreen.Size;
                TopMost = true;
                ShowInTaskbar = false;
                BackColor = Color.Magenta;
                TransparencyKey = Color.Magenta;
                Cursor = Cursors.Cross;
                KeyPreview = true;
                DoubleBuffered = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                         ControlStyles.OptimizedDoubleBuffer, true);

                if (!initial.IsEmpty && initial.Width >= 40 && initial.Height >= 40)
                {
                    _start = new Point(initial.Left, initial.Top);
                    _current = new Point(initial.Right, initial.Bottom);
                    _hasSelection = true;
                }
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE;
                    return cp;
                }
            }

            public Rectangle Selection { get; private set; }

            protected override void OnShown(EventArgs e)
            {
                base.OnShown(e);
                _hook = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, GetModuleHandle(null), 0);
                _watch = new Timer();
                _watch.Interval = 60;
                _watch.Tick += OnWatchTick;
                _watch.Start();
            }

            private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
            {
                if (nCode >= 0 && _pending == DialogResult.None)
                {
                    int message = (int)wParam;
                    if (message != WM_MOUSEMOVE && message != WM_LBUTTONDOWN &&
                        message != WM_LBUTTONUP && message != WM_LBUTTONDBLCLK)
                    {
                        return CallNextHookEx(_hook, nCode, wParam, lParam);
                    }
                    MsllHookStruct info = (MsllHookStruct)Marshal.PtrToStructure(
                        lParam, typeof(MsllHookStruct));
                    Point point = new Point(info.pt.X, info.pt.Y);
                    if (message == WM_LBUTTONDOWN)
                    {
                        // 任意位置按下左键都从该点开始，不再依赖提示框。
                        _start = point;
                        _current = point;
                        _dragging = true;
                        _hasSelection = false;
                        Invalidate();
                        return new IntPtr(1);
                    }
                    if (message == WM_MOUSEMOVE && _dragging)
                    {
                        _current = point;
                        Invalidate();
                    }
                    else if (message == WM_LBUTTONUP && _dragging)
                    {
                        _dragging = false;
                        Selection = Rectangle.FromLTRB(
                            Math.Min(_start.X, point.X), Math.Min(_start.Y, point.Y),
                            Math.Max(_start.X, point.X), Math.Max(_start.Y, point.Y));
                        _hasSelection = Selection.Width >= 40 && Selection.Height >= 40;
                        _pending = _hasSelection ? DialogResult.OK : DialogResult.Cancel;
                        return new IntPtr(1);
                    }
                    else if (message == WM_LBUTTONDBLCLK)
                    {
                        return new IntPtr(1);
                    }
                }
                return CallNextHookEx(_hook, nCode, wParam, lParam);
            }

            private void OnWatchTick(object sender, EventArgs e)
            {
                if (NativeMethods.IsEscapePressed())
                {
                    _pending = DialogResult.Cancel;
                }
                if (_dragging)
                {
                    _current = Cursor.Position;
                    Invalidate();
                }
                if (_pending != DialogResult.None)
                {
                    DialogResult pending = _pending;
                    _pending = DialogResult.None;
                    DialogResult = pending;
                    Close();
                }
            }

            protected override void OnFormClosed(FormClosedEventArgs e)
            {
                if (_watch != null)
                {
                    _watch.Stop();
                    _watch.Dispose();
                    _watch = null;
                }
                if (_hook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_hook);
                    _hook = IntPtr.Zero;
                }
                base.OnFormClosed(e);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    _start = Cursor.Position;
                    _current = _start;
                    _dragging = true;
                    _hasSelection = false;
                    Invalidate();
                }
                base.OnMouseDown(e);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (_dragging)
                {
                    _current = Cursor.Position;
                    Invalidate();
                }
                base.OnMouseMove(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (_dragging && e.Button == MouseButtons.Left)
                {
                    _dragging = false;
                    Selection = Rectangle.FromLTRB(
                        Math.Min(_start.X, _current.X), Math.Min(_start.Y, _current.Y),
                        Math.Max(_start.X, _current.X), Math.Max(_start.Y, _current.Y));
                    _hasSelection = Selection.Width >= 40 && Selection.Height >= 40;
                    if (_hasSelection)
                    {
                        DialogResult = DialogResult.OK;
                        Close();
                    }
                    return;
                }
                base.OnMouseUp(e);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                    return;
                }
                if (e.KeyCode == Keys.Return && _hasSelection)
                {
                    Selection = Rectangle.FromLTRB(
                        Math.Min(_start.X, _current.X), Math.Min(_start.Y, _current.Y),
                        Math.Max(_start.X, _current.X), Math.Max(_start.Y, _current.Y));
                    DialogResult = DialogResult.OK;
                    Close();
                    return;
                }
                base.OnKeyDown(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Theme.PrepareGraphics(g);
                // 全透明底：原样显示屏幕，只画一个框（TransparencyKey 吃掉 Magenta）。
                g.Clear(Color.Magenta);

                if (_hasSelection || _dragging)
                {
                    Point a = PointToClient(_start);
                    Point b = PointToClient(_current);
                    Rectangle selected = Rectangle.FromLTRB(
                        Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
                    using (Pen border = new Pen(Color.FromArgb(240, 255, 255, 255), 1.5f))
                    {
                        g.DrawRectangle(border, selected);
                    }
                    int corner = Math.Min(12, Math.Min(selected.Width, selected.Height) / 3);
                    using (Pen accent = new Pen(Color.FromArgb(255, 137, 180, 250), 2.5f))
                    {
                        g.DrawLine(accent, selected.Left, selected.Top, selected.Left + corner, selected.Top);
                        g.DrawLine(accent, selected.Left, selected.Top, selected.Left, selected.Top + corner);
                        g.DrawLine(accent, selected.Right, selected.Top, selected.Right - corner, selected.Top);
                        g.DrawLine(accent, selected.Right, selected.Top, selected.Right, selected.Top + corner);
                        g.DrawLine(accent, selected.Left, selected.Bottom, selected.Left + corner, selected.Bottom);
                        g.DrawLine(accent, selected.Left, selected.Bottom, selected.Left, selected.Bottom - corner);
                        g.DrawLine(accent, selected.Right, selected.Bottom, selected.Right - corner, selected.Bottom);
                        g.DrawLine(accent, selected.Right, selected.Bottom, selected.Right, selected.Bottom - corner);
                    }
                }

                Rectangle hintRect = new Rectangle(20, 20, Math.Min(700, Width - 40), 34);
                Theme.FillRound(g, hintRect, 8f, Color.FromArgb(225, 30, 30, 46));
                Theme.DrawText(g, "拖拽框选区域 · 松手后点「滚动截图」自动滚屏 · Esc 取消",
                    _hintFont, Color.White, hintRect, StringAlignment.Center, StringAlignment.Center, false);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _hintFont != null) _hintFont.Dispose();
                base.Dispose(disposing);
            }
        }

        /// <summary>第二步：常驻操作条。取消 / 保存 / 重新框选 / 滚动截图（完成后变「完成滚动」）。</summary>
        private sealed class ToolBar : Form
        {
            private static readonly string[] Actions = { "cancel", "save", "copy", "retry", "scroll" };
            private readonly string[] _labels = { "取消", "保存", "复制", "重新框选", "滚动截图" };
            private readonly Rectangle[] _buttons = new Rectangle[5];
            private readonly Font _font;
            private readonly Font _smallFont;
            private int _hover = -1;
            private bool _scrollMode;
            private int _count;
            private bool _limit;
            private string _hint = "框选完成 · 点「滚动截图」自动滚屏并拼接 · Esc 取消";

            public event Action<string> ButtonClicked;

            public ToolBar()
            {
                _font = Theme.MakeFont(10f);
                _smallFont = Theme.MakeFont(9f);
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
                ShowInTaskbar = false;
                BackColor = Theme.Backdrop;
                Size = new Size(488, 78);
                DoubleBuffered = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                         ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                Theme.ApplyRoundedRegion(this, 12f);

                int[] widths = { 64, 64, 64, 100, 112 };
                int gap = 8;
                int total = gap * (widths.Length - 1);
                for (int i = 0; i < widths.Length; i++) total += widths[i];
                int x = (Width - total) / 2;
                for (int i = 0; i < widths.Length; i++)
                {
                    _buttons[i] = new Rectangle(x, 38, widths[i], 30);
                    x += widths[i] + gap;
                }
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= NativeMethods.WS_EX_NOACTIVATE;
                    return cp;
                }
            }

            public void SetState(bool scrollMode, int count, bool limit)
            {
                _scrollMode = scrollMode;
                _count = count;
                _limit = limit;
                _labels[4] = scrollMode ? "完成滚动" : "滚动截图";
                if (limit) _hint = "已达最大长度 · 点「保存」生成长图";
                else if (scrollMode) _hint = "自动滚动中 · 已抓 " + count + " 屏 · 双击左键/Esc 结束";
                else _hint = "框选完成 · 点「滚动截图」自动滚屏并拼接 · Esc 取消";
                Invalidate();
            }

            public void SetHint(string text)
            {
                _hint = text;
                Invalidate();
            }

            private int HitTest(Point p)
            {
                for (int i = 0; i < _buttons.Length; i++)
                {
                    if (_buttons[i].Contains(p)) return i;
                }
                return -1;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                int hit = HitTest(e.Location);
                if (hit != _hover)
                {
                    _hover = hit;
                    Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
                    Invalidate();
                }
                base.OnMouseMove(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                if (_hover != -1)
                {
                    _hover = -1;
                    Cursor = Cursors.Default;
                    Invalidate();
                }
                base.OnMouseLeave(e);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    int hit = HitTest(e.Location);
                    if (hit >= 0)
                    {
                        Action<string> handler = ButtonClicked;
                        if (handler != null) handler(Actions[hit]);
                    }
                }
                base.OnMouseDown(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Theme.PrepareGraphics(g);
                RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
                Theme.FillRound(g, rect, 12f, Color.FromArgb(238, 30, 30, 46));
                Theme.OutlineRound(g, rect, 12f, Color.FromArgb(120, 255, 255, 255), 1f);

                Theme.DrawText(g, _hint, _smallFont, _scrollMode ? Theme.Idea : Theme.Text,
                    new RectangleF(12f, 7f, Width - 24f, 24f),
                    StringAlignment.Center, StringAlignment.Center, true);

                for (int i = 0; i < _buttons.Length; i++)
                {
                    Color baseColor = i == 4 ? (_scrollMode ? Theme.Idea : Theme.Primary) : Theme.TagBack;
                    Theme.FillRound(g, _buttons[i], 7f,
                        i == _hover ? Theme.WithAlpha(baseColor, 255) : Theme.WithAlpha(baseColor, 215));
                    Color textColor = i == 4 ? Theme.BackdropSoft : Theme.Text;
                    Theme.DrawText(g, _labels[i], _font, textColor, _buttons[i],
                        StringAlignment.Center, StringAlignment.Center, false);
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    if (_font != null) _font.Dispose();
                    if (_smallFont != null) _smallFont.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        /// <summary>只画选区边框的全透明遮罩；鼠标完全穿透，不抢焦点。</summary>
        private sealed class DisplayOverlay : Form
        {
            private readonly Rectangle _region;

            public DisplayOverlay(Rectangle region)
            {
                _region = region;
                Rectangle virtualScreen = SystemInformation.VirtualScreen;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(virtualScreen.Left, virtualScreen.Top);
                Size = virtualScreen.Size;
                TopMost = true;
                ShowInTaskbar = false;
                BackColor = Color.Magenta;
                TransparencyKey = Color.Magenta;
                DoubleBuffered = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                         ControlStyles.OptimizedDoubleBuffer, true);
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE;
                    return cp;
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Theme.PrepareGraphics(g);
                // 和微信电脑版一致：屏幕原样显示，只保留选区边框。
                g.Clear(Color.Magenta);

                Rectangle sel = new Rectangle(_region.Left - Left, _region.Top - Top,
                    _region.Width, _region.Height);
                using (Pen border = new Pen(Color.FromArgb(240, 255, 255, 255), 1.5f))
                {
                    g.DrawRectangle(border, sel);
                }
                int corner = Math.Min(12, Math.Min(sel.Width, sel.Height) / 3);
                using (Pen accent = new Pen(Color.FromArgb(255, 137, 180, 250), 2.5f))
                {
                    g.DrawLine(accent, sel.Left, sel.Top, sel.Left + corner, sel.Top);
                    g.DrawLine(accent, sel.Left, sel.Top, sel.Left, sel.Top + corner);
                    g.DrawLine(accent, sel.Right, sel.Top, sel.Right - corner, sel.Top);
                    g.DrawLine(accent, sel.Right, sel.Top, sel.Right, sel.Top + corner);
                    g.DrawLine(accent, sel.Left, sel.Bottom, sel.Left + corner, sel.Bottom);
                    g.DrawLine(accent, sel.Left, sel.Bottom, sel.Left, sel.Bottom - corner);
                    g.DrawLine(accent, sel.Right, sel.Bottom, sel.Right - corner, sel.Bottom);
                    g.DrawLine(accent, sel.Right, sel.Bottom, sel.Right, sel.Bottom - corner);
                }
            }

        }

        /// <summary>持有遮罩与操作条；用低级鼠标钩子监听用户自己的滚轮动作。</summary>
        private sealed class Session : Form
        {
            private const int WH_MOUSE_LL = 14;
            private const int WM_MOUSEWHEEL = 0x020A;
            private const int WM_LBUTTONDOWN = 0x0201;
            private const int WM_LBUTTONUP = 0x0202;
            private const int WM_LBUTTONDBLCLK = 0x0203;
            private const int MaxFrames = 60;
            private const int MaxStitchedHeight = 30000;
            private const int WheelSettleMs = 320;
            private const int DoubleClickMs = 350;
            private const int AutoScrollDelayMs = 500;
            private const int BottomStableFrames = 3;
            private const int MaxNoOverlap = 5;

            [StructLayout(LayoutKind.Sequential)]
            private struct MsllHookStruct
            {
                public NativeMethods.POINT pt;
                public int mouseData;
                public int flags;
                public int time;
                public IntPtr dwExtraInfo;
            }

            private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

            [DllImport("user32.dll", SetLastError = true)]
            private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn,
                IntPtr hMod, uint dwThreadId);

            [DllImport("user32.dll")]
            private static extern bool UnhookWindowsHookEx(IntPtr hhk);

            [DllImport("user32.dll")]
            private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode,
                IntPtr wParam, IntPtr lParam);

            [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
            private static extern IntPtr GetModuleHandle(string lpModuleName);

            [DllImport("user32.dll")]
            private static extern IntPtr WindowFromPoint(NativeMethods.POINT point);

            [DllImport("user32.dll")]
            private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

            private readonly Rectangle _region;
            private readonly string _folder;
            private readonly List<Bitmap> _frames = new List<Bitmap>();
            private readonly List<int> _offsets = new List<int>();
            // 每帧的行哈希缓存，用于全局去重：页面回滚/跳动时会重新经过已截过的
            // 区域，只有和"所有历史帧"比对才能发现，避免把看过的又贴一遍。
            private readonly List<ulong[]> _frameHashes = new List<ulong[]>();
            // 墨迹签名缓存：Excel/网页常按半行像素滚动，整行哈希会全部失配，
            // 必须靠签名找回真实位移，避免把同一屏重复贴到长图里。
            private readonly List<int[][]> _frameSignatures = new List<int[][]>();
            private readonly LowLevelMouseProc _hookProc;

            private Timer _watch;
            private IntPtr _hook;
            private DisplayOverlay _overlay;
            private ToolBar _toolbar;
            private bool _capturing;
            private bool _wheelPending;
            private bool _limit;
            private bool _finishPending;
            private bool _autoMode;             // true=自动滚屏模式，抓帧由定时器驱动
            private int _notches = 1;           // 自动滚动格数，按实际位移动态调整
            private int _lastWheelAt;
            private int _lastMouseDownAt;
            private int _stitchedHeight;
            private int _nextAutoScrollAt;
            private int _autoCaptureAt;
            private int _stableCount;
            private int _noOverlapCount;        // 连续无重叠次数（跳帧保护）
            private bool _bottomProbe;          // 疑似到底：正在大幅滚动确认中
            private Point _scrollPoint;
            private IntPtr _targetWindow;

            public Session(Rectangle region, string folder)
            {
                _region = region;
                _folder = folder;
                _hookProc = new LowLevelMouseProc(MouseHookProc);
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(-32000, -32000);
                Size = new Size(1, 1);
                ShowInTaskbar = false;
                TopMost = true;
            }

            public string LastSavedPath { get; private set; }

            /// <summary>长图是否已成功复制进剪贴板。</summary>
            public bool LastCopiedToClipboard { get; private set; }

            protected override void OnShown(EventArgs e)
            {
                base.OnShown(e);
                _overlay = new DisplayOverlay(_region);
                _overlay.Show(this);

                _toolbar = new ToolBar();
                _toolbar.ButtonClicked += OnButtonClicked;
                PositionToolbar();
                _toolbar.Show(this);
                _toolbar.SetState(false, 0, false);

                _hook = SetWindowsHookEx(WH_MOUSE_LL, _hookProc, GetModuleHandle(null), 0);
                if (_hook == IntPtr.Zero)
                {
                    _toolbar.SetHint("滚轮监听不可用：请先截一屏，或改用其他热键");
                }

                _watch = new Timer();
                _watch.Interval = 80;
                _watch.Tick += OnWatchTick;
                _watch.Start();

                // 把焦点还给被截的窗口，保证滚轮能正常滚它。
                try
                {
                    NativeMethods.POINT p = new NativeMethods.POINT();
                    p.X = _region.Left + _region.Width / 2;
                    p.Y = _region.Top + Math.Min(_region.Height / 2, 80);
                    _scrollPoint = new Point(p.X, p.Y);

                    // 浮层是全屏 TopMost，WindowFromPoint 可能返回浮层自己，
                    // 焦点就会被"还"给浮层、滚轮滚了个空窗口 → 只截到一屏。
                    // 先临时隐藏浮层，拿到真实目标窗口后再恢复。
                    bool overlayVisible = _overlay.Visible;
                    bool toolbarVisible = _toolbar.Visible;
                    if (overlayVisible) _overlay.Hide();
                    if (toolbarVisible) _toolbar.Hide();
                    IntPtr root;
                    try
                    {
                        root = GetAncestor(WindowFromPoint(p), 2);
                    }
                    finally
                    {
                        if (overlayVisible) _overlay.Show();
                        if (toolbarVisible) _toolbar.Show();
                    }
                    _targetWindow = root;
                    if (root != IntPtr.Zero && root != Handle)
                    {
                        NativeMethods.RestoreForeground(root);
                    }
                }
                catch (Exception) { }
            }

            private void PositionToolbar()
            {
                Screen screen = Screen.FromRectangle(_region);
                Rectangle work = screen.WorkingArea;
                int x = _region.Left + (_region.Width - _toolbar.Width) / 2;
                x = Math.Max(work.Left + 10, Math.Min(x, work.Right - _toolbar.Width - 10));
                int y = _region.Bottom + 12;
                if (y + _toolbar.Height > work.Bottom) y = _region.Top - _toolbar.Height - 12;
                if (y < work.Top + 10) y = Math.Max(work.Top + 10, work.Bottom - _toolbar.Height - 10);
                _toolbar.Location = new Point(x, y);
            }

            private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
            {
                if (nCode >= 0 && _capturing)
                {
                    int message = (int)wParam;
                    bool isLeftClick = message == WM_LBUTTONDOWN ||
                        message == WM_LBUTTONUP || message == WM_LBUTTONDBLCLK;
                    if (message == WM_MOUSEWHEEL || isLeftClick)
                    {
                        MsllHookStruct info = (MsllHookStruct)Marshal.PtrToStructure(
                            lParam, typeof(MsllHookStruct));
                        Point point = new Point(info.pt.X, info.pt.Y);
                        bool onToolbar = _toolbar != null && _toolbar.Visible &&
                            _toolbar.Bounds.Contains(point);
                        bool inRegion = !onToolbar && _region.Contains(point);
                        if (inRegion)
                        {
                            // 自动滚屏模式下抓帧由定时器驱动，不依赖钩子是否捕获到
                            // 自己注入的滚轮事件（DPI / 焦点差异会漏抓 → 只截一屏）。
                            if (message == WM_MOUSEWHEEL && !_limit && !_autoMode)
                            {
                                _lastWheelAt = Environment.TickCount;
                                _wheelPending = true;
                            }
                            else if (message == WM_LBUTTONDOWN)
                            {
                                // 双击左键结束滚动（不依赖目标窗口是否开了 CS_DBLCLKS）。
                                int now = Environment.TickCount;
                                if (_lastMouseDownAt != 0 && now - _lastMouseDownAt <= DoubleClickMs)
                                {
                                    _finishPending = true;
                                    _lastMouseDownAt = 0;
                                }
                                else
                                {
                                    _lastMouseDownAt = now;
                                }
                            }
                            else if (message == WM_LBUTTONDBLCLK)
                            {
                                _finishPending = true;
                            }
                            if (isLeftClick)
                            {
                                // 滚动期间吞掉选区内的左键，避免误触目标窗口里的链接/按钮。
                                return new IntPtr(1);
                            }
                        }
                    }
                }
                return CallNextHookEx(_hook, nCode, wParam, lParam);
            }

            private void OnWatchTick(object sender, EventArgs e)
            {
                int now = Environment.TickCount;
                if (NativeMethods.IsEscapePressed())
                {
                    DialogResult = DialogResult.Cancel;
                    return;
                }
                if (_finishPending)
                {
                    _finishPending = false;
                    FinishScrolling();
                    return;
                }
                if (_capturing && !_limit)
                {
                    if (_autoMode)
                    {
                        // 自动滚屏：滚动 → 等页面稳定 → 抓帧，整套由定时器驱动，
                        // 不依赖钩子是否捕获到"自己注入的滚轮事件"。
                        if (_autoCaptureAt > 0)
                        {
                            if (now >= _autoCaptureAt)
                            {
                                _autoCaptureAt = 0;
                                CaptureFrame();
                            }
                        }
                        else if (now >= _nextAutoScrollAt)
                        {
                            _nextAutoScrollAt = now + AutoScrollDelayMs;
                            // 只在目标窗口确实失去前台时才抢回焦点。此前每滚一次
                            // 都 RestoreForeground（内部 AttachThreadInput + 模拟按键），
                            // 用户点工具栏/别处时焦点被反复抢走，同样像"鼠标失控"。
                            if (_targetWindow != IntPtr.Zero &&
                                _targetWindow != NativeMethods.GetForegroundWindow())
                            {
                                NativeMethods.RestoreForeground(_targetWindow);
                            }
                            NativeMethods.ScrollDownAt(_scrollPoint, _notches, _region);
                            _autoCaptureAt = now + WheelSettleMs;
                        }
                    }
                    else if (_wheelPending && now - _lastWheelAt >= WheelSettleMs)
                    {
                        // 手动滚动模式：用户自己滚，停稳后抓一帧。
                        _wheelPending = false;
                        CaptureFrame();
                    }
                }
            }

            /// <summary>结束滚动并保存；双击左键和点「完成滚动」走同一条路径。</summary>
            private void FinishScrolling()
            {
                _capturing = false;
                _wheelPending = false;
                _nextAutoScrollAt = 0;
                _autoCaptureAt = 0;
                _stableCount = 0;
                _noOverlapCount = 0;
                _bottomProbe = false;
                _lastMouseDownAt = 0;
                if (_frames.Count > 0) SaveAndClose(false);
                else _toolbar.SetState(false, 0, false);
            }

            private void OnButtonClicked(string action)
            {
                switch (action)
                {
                    case "cancel":
                        DialogResult = DialogResult.Cancel;
                        break;
                    case "retry":
                        DialogResult = DialogResult.Retry;
                        break;
                    case "save":
                        if (_capturing)
                        {
                            _capturing = false;
                            _wheelPending = false;
                        }
                        SaveAndClose(false);
                        break;
                    case "copy":
                        if (_capturing)
                        {
                            _capturing = false;
                            _wheelPending = false;
                        }
                        SaveAndClose(true);
                        break;
                    case "scroll":
                        if (_capturing)
                        {
                            FinishScrolling();
                        }
                        else
                        {
                            _capturing = true;
                            _autoMode = true;
                            _wheelPending = false;
                            _finishPending = false;
                            _lastMouseDownAt = 0;
                            _stableCount = 0;
                            _noOverlapCount = 0;
                            _bottomProbe = false;
                            _notches = 1;
                            _autoCaptureAt = 0;
                            _nextAutoScrollAt = Environment.TickCount + 500;
                            _toolbar.SetState(true, _frames.Count, false);
                            CaptureFrame();
                        }
                        break;
                }
            }

            /// <summary>抓帧前临时隐藏浮层，避免把操作条/选区边框拍进长图。</summary>
            private Bitmap CaptureCleanRegion()
            {
                bool overlayVisible = _overlay != null && _overlay.Visible;
                bool toolbarVisible = _toolbar != null && _toolbar.Visible;
                if (toolbarVisible) _toolbar.Hide();
                if (overlayVisible) _overlay.Hide();
                try
                {
                    return CaptureRegion(_region);
                }
                finally
                {
                    if (toolbarVisible) _toolbar.Show();
                    if (overlayVisible) _overlay.Show();
                }
            }

            private void CaptureFrame()
            {
                Bitmap frame = CaptureCleanRegion();
                if (frame == null) return;

                if (_frames.Count == 0)
                {
                    _frames.Add(frame);
                    _frameHashes.Add(RowHashes(frame));
                    _frameSignatures.Add(RowSignatures(frame));
                    _offsets.Add(0);
                    _stitchedHeight = frame.Height;
                }
                else
                {
                    // 全局去重：若新画面与"任意历史帧"几乎相同，说明页面回滚/跳动
                    // 到了已经截过的区域（典型表现：长图里 v1.6.3/v1.6.2 各出现两次）。
                    // 和最后一帧相同=到底；和更早的帧相同=滚回头了，都应丢弃，
                    // 绝不能按"无重叠"盲目贴一屏，否则内容重复。
                    ulong[] frameHash = RowHashes(frame);
                    int duplicateOf = FindDuplicateFrame(frameHash);
                    if (duplicateOf >= 0)
                    {
                        frame.Dispose();
                        _stableCount++;
                        if (_stableCount >= BottomStableFrames)
                        {
                            _toolbar.SetHint("检测到页面回滚/重复 · 正在拼接长图");
                            FinishScrolling();
                        }
                        else
                        {
                            _toolbar.SetHint("画面重复 · 已跳过");
                        }
                        return;
                    }

                    Bitmap previous = _frames[_frames.Count - 1];
                    int[][] prevSig = _frameSignatures[_frameSignatures.Count - 1];
                    int[][] frameSig = RowSignatures(frame);

                    // 整行哈希：严格、快，但亚像素滚动会全部失配。
                    int down = FindOverlapCore(_frameHashes[_frameHashes.Count - 1], frameHash, false);
                    int up = down >= 12 ? 0 : FindOverlapCore(_frameHashes[_frameHashes.Count - 1], frameHash, true);

                    // 墨迹签名兜底：按像素找真实位移，容忍半行滚动与 ±1 行拆分。
                    // 只在哈希结果偏小（<30% 帧高）时才采用，避免签名周期性误配。
                    int minReliable = Math.Max(12, frame.Height / 3);
                    if (down < minReliable && up < minReliable)
                    {
                        double score;
                        int shift = FindShift(prevSig, frameSig, out score);
                        if (shift > 0 && score >= ShiftMatchThreshold)
                            down = Math.Min(prevSig.Length, frameSig.Length) - shift;
                        else
                        {
                            shift = FindShift(frameSig, prevSig, out score);
                            if (shift > 0 && score >= ShiftMatchThreshold)
                                up = Math.Min(prevSig.Length, frameSig.Length) - shift;
                        }
                    }

                    if (down >= frame.Height - 6 || up >= frame.Height - 6)
                    {
                        // 画面几乎没动。绝不立即收尾：浏览器平滑滚动、懒加载、
                        // 一次滚轮没滚动等都会造成"暂时没动"。先用大幅滚动探测，
                        // 确认真的滚不动了才到底——这是"没截全"的最后一道保险。
                        frame.Dispose();
                        _stableCount++;
                        _noOverlapCount = 0;
                        if (_stableCount >= BottomStableFrames && _frames.Count > 1)
                        {
                            if (!_bottomProbe)
                            {
                                // 第一次疑似到底：切换大步长再滚几格确认。
                                _bottomProbe = true;
                                _stableCount = 0;
                                _notches = Math.Max(_notches, 8);
                                _nextAutoScrollAt = Environment.TickCount;
                                _autoCaptureAt = 0;
                                _toolbar.SetHint("疑似到底 · 大幅滚动确认中");
                            }
                            else
                            {
                                // 大幅滚动后画面仍不动 → 确实到底。
                                _toolbar.SetHint("已滚到底 · 正在拼接长图");
                                FinishScrolling();
                            }
                        }
                        else
                        {
                            if (_autoMode && !_bottomProbe && _notches < 6) _notches++;
                            _toolbar.SetHint("画面未变化 · 继续自动滚动中");
                        }
                        return;
                    }
                    // 画面确实在动 → 清掉疑似到底状态，恢复正常步长。
                    _stableCount = 0;
                    if (_bottomProbe)
                    {
                        _bottomProbe = false;
                        _toolbar.SetHint("还有内容 · 继续滚动截图中");
                    }

                    int offset;
                    if (down >= 12)
                    {
                        // 向下滚：新帧接在上一帧下方，重叠部分不重复。
                        offset = _offsets[_offsets.Count - 1] + previous.Height - down;
                        AdjustSpeed(previous.Height - down, previous.Height);
                        _noOverlapCount = 0;
                    }
                    else if (up >= 12)
                    {
                        // 向上滚：新帧放到上一帧上方。
                        offset = _offsets[_offsets.Count - 1] - (frame.Height - up);
                        _noOverlapCount = 0;
                    }
                    else
                    {
                        // 完全找不到重叠：多半是这一格滚得太快、超过了选区高度
                        // 造成跳帧，并不是到底。先减速，并把这一帧按"滚动了一屏"
                        // 估算偏移接上，宁可略有错位也不要把内容整段漏掉。
                        _noOverlapCount++;
                        if (_autoMode && _notches > 1) _notches--;
                        if (_noOverlapCount >= MaxNoOverlap && _frames.Count > 1)
                        {
                            frame.Dispose();
                            if (!_bottomProbe)
                            {
                                _bottomProbe = true;
                                _noOverlapCount = 0;
                                _notches = Math.Max(_notches, 8);
                                _nextAutoScrollAt = Environment.TickCount;
                                _toolbar.SetHint("疑似到底 · 大幅滚动确认中");
                                return;
                            }
                            _toolbar.SetHint("画面持续无重叠 · 正在拼接长图");
                            FinishScrolling();
                            return;
                        }
                        offset = _offsets[_offsets.Count - 1] + frame.Height;
                        _toolbar.SetHint("滚动较快 · 已自动减速，避免漏截");
                    }

                    _frames.Add(frame);
                    _frameHashes.Add(frameHash);
                    _frameSignatures.Add(frameSig);
                    _offsets.Add(offset);
                    int minY = 0;
                    int maxY = 0;
                    for (int i = 0; i < _frames.Count; i++)
                    {
                        minY = Math.Min(minY, _offsets[i]);
                        maxY = Math.Max(maxY, _offsets[i] + _frames[i].Height);
                    }
                    _stitchedHeight = maxY - minY;
                }

                _toolbar.SetState(_capturing, _frames.Count, false);
                if (_frames.Count >= MaxFrames || _stitchedHeight >= MaxStitchedHeight)
                {
                    _limit = true;
                    _toolbar.SetHint("已达长度上限 · 正在拼接长图");
                    FinishScrolling();
                }
            }

            /// <summary>
            /// 检查新帧是否与任意历史帧重复（整帧行哈希高度重合）。
            /// 返回历史帧索引；不重复返回 -1。用于拦截页面回滚/跳动导致的
            /// "同一段内容被贴两遍"——只和最后一帧比是不够的。
            /// </summary>
            private int FindDuplicateFrame(ulong[] hash)
            {
                for (int i = 0; i < _frameHashes.Count; i++)
                {
                    if (HashesSameFrame(_frameHashes[i], hash)) return i;
                }
                return -1;
            }

            /// <summary>两帧是否为同一画面（整帧行哈希，允许 2% 动态像素行）。</summary>
            private static bool HashesSameFrame(ulong[] a, ulong[] b)
            {
                return RowsSameFrame(a, b);
            }

            /// <summary>
            /// 按实际滚动位移动态调整每格数：不同程序/系统一格滚动的像素差异很大，
            /// 固定格数会滚太快（跳帧漏截）或太慢（迟迟滚不完）。目标是每帧位移
            /// 落在选区高度的 25%~60%，兼顾拼接精度与效率。
            /// </summary>
            private void AdjustSpeed(int delta, int height)
            {
                if (!_autoMode || _bottomProbe || height <= 0 || delta <= 0) return;
                double ratio = (double)delta / height;
                if (ratio < 0.25 && _notches < 6) _notches++;
                else if (ratio > 0.60 && _notches > 1) _notches--;
            }

            /// <summary>
            /// 拼接长图：总是先复制到剪贴板（可直接 Ctrl+V 粘贴），再存 PNG 文件。
            /// 不再自动打开截图目录——重复弹窗打断操作；需要时点托盘气泡里的路径。
            /// </summary>
            private void SaveAndClose(bool copyOnly)
            {
                try
                {
                    if (_frames.Count == 0)
                    {
                        Bitmap single = CaptureCleanRegion();
                        if (single != null)
                        {
                            _frames.Add(single);
                            _frameHashes.Add(RowHashes(single));
                            _frameSignatures.Add(RowSignatures(single));
                            _offsets.Add(0);
                        }
                    }
                    if (_frames.Count == 0)
                    {
                        DialogResult = DialogResult.Cancel;
                        return;
                    }

                    if (!Directory.Exists(_folder)) Directory.CreateDirectory(_folder);
                    string file = "滚动截图_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png";
                    string path = Path.Combine(_folder, file);
                    bool copied = false;
                    using (Bitmap stitched = Stitch(_frames, _offsets))
                    {
                        stitched.Save(path, ImageFormat.Png);
                        try
                        {
                            Clipboard.SetImage(stitched);
                            copied = true;
                        }
                        catch (Exception) { }
                    }
                    LastSavedPath = path;
                    LastCopiedToClipboard = copied;
                    DialogResult = DialogResult.OK;
                    if (!copied)
                    {
                        MessageBox.Show("复制到剪贴板失败（可能被其他程序占用），图片仍已保存到：" + path,
                            "QuickNote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("保存截图失败：" + ex.Message, "QuickNote",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    DialogResult = DialogResult.Cancel;
                }
            }

            protected override void OnFormClosed(FormClosedEventArgs e)
            {
                if (_watch != null)
                {
                    _watch.Stop();
                    _watch.Dispose();
                    _watch = null;
                }
                if (_hook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_hook);
                    _hook = IntPtr.Zero;
                }
                if (_overlay != null)
                {
                    _overlay.Close();
                    _overlay.Dispose();
                    _overlay = null;
                }
                if (_toolbar != null)
                {
                    _toolbar.Close();
                    _toolbar.Dispose();
                    _toolbar = null;
                }
                foreach (Bitmap bmp in _frames) bmp.Dispose();
                _frames.Clear();
                base.OnFormClosed(e);
            }
        }
    }
}
