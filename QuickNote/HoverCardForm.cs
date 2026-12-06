using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace QuickNote
{
    /// <summary>
    /// 长文本悬停卡片。自绘、置顶、不激活、鼠标穿透的一张小窗体，
    /// 取代系统 ToolTip——后者在 WS_EX_TOOLWINDOW + ShowWithoutActivation
    /// 的面板上既不可靠又会截获鼠标事件（见 1.9.6~1.9.7 的反复返工）。
    /// 卡片固定在面板正上方、水平跟随鼠标，不遮挡任何列表行。
    /// </summary>
    internal sealed class HoverCardForm : Form
    {
        private const int CardPadding = 10;
        private const int LineGap = 2;
        private const int MaxTextWidth = 360;
        private const int MinCardWidth = 90;
        private const int GapToPanel = 8;

        private readonly Font _font;
        private List<string> _lines = new List<string>();
        // 用 SetWindowPos 显示时 WinForms 的 Visible 不会翻 true，自己维护显示态。
        private bool _shown;
        public bool IsCardShown { get { return _shown; } }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // 不进 Alt-Tab / 任务栏、不抢焦点、鼠标事件穿透到下层窗口。
                cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW |
                              NativeMethods.WS_EX_NOACTIVATE |
                              NativeMethods.WS_EX_TRANSPARENT;
                return cp;
            }
        }

        public HoverCardForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = Theme.Backdrop;
            Opacity = 0.97;
            DoubleBuffered = true;
            _font = Theme.MakeFont(10.5f);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            // 构造时预建句柄：面板尚未显示，此刻创建/激活本卡片不会触发面板 Deactivate。
            // 若拖到 ShowFor 里首次创建，CreateHandle 会同步抢焦点并令面板误收起。
            CreateHandle();
        }

        /// <summary>
        /// 显示文本：自动换行、按内容定尺寸，然后放到面板正上方。
        /// mouseScreen 只决定水平位置，垂直永远贴在面板上边缘之上。
        /// </summary>
        public void ShowFor(string text, Rectangle panelBounds, Point mouseScreen)
        {
            if (string.IsNullOrEmpty(text))
            {
                HideCard();
                return;
            }

            int lineHeight = _font.Height + LineGap;
            int maxWidth = MaxTextWidth - CardPadding * 2;
            using (Bitmap probe = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(probe))
            {
                _lines = HoverCardLayout.Wrap(text, maxWidth,
                    delegate(string s) { return g.MeasureString(s, _font).Width; });
                float widest = 0f;
                foreach (string line in _lines)
                {
                    float w = g.MeasureString(line, _font).Width;
                    if (w > widest) widest = w;
                }
                int needW = Math.Max(MinCardWidth, (int)Math.Ceiling(widest) + CardPadding * 2);
                if (needW > MaxTextWidth) needW = MaxTextWidth;
                int needH = _lines.Count * lineHeight + CardPadding * 2;
                Place(needW, needH, panelBounds, mouseScreen);
            }
            Theme.ApplyRoundedRegion(this, 8f);
            // 句柄已在构造时创建，此处不再 CreateHandle，避免同步抢焦点。
            // 先置位再显示，宿主面板的 Deactivate 守卫据此识别"假失焦"。
            _shown = true;
            const uint flags = NativeMethods.SWP_NOACTIVATE |
                               NativeMethods.SWP_SHOWWINDOW |
                               NativeMethods.SWP_NOZORDER;
            NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST,
                Left, Top, Width, Height, flags);
            Invalidate();
        }

        private void Place(int width, int height, Rectangle panelBounds, Point mouseScreen)
        {
            Rectangle work = Screen.FromRectangle(panelBounds).WorkingArea;
            int x = mouseScreen.X - width / 2;
            if (x < work.Left + 8) x = work.Left + 8;
            if (x + width > work.Right - 8) x = work.Right - width - 8;

            int y = panelBounds.Top - height - GapToPanel;
            // 屏幕顶上放不下时退到面板下方；这种情况很少，但保证卡片始终可见。
            if (y < work.Top + 8) y = panelBounds.Bottom + GapToPanel;
            if (y + height > work.Bottom - 8) y = Math.Max(work.Top + 8, work.Bottom - height - 8);

            SetBounds(x, y, width, height);
        }

        public void HideCard()
        {
            if (!_shown) return;
            NativeMethods.ShowWindow(Handle, 0); // SW_HIDE，不走 Form.Hide 的焦点逻辑
            _shown = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.PrepareGraphics(g);
            // 卡片浮在面板正上方：背景比面板亮一档、边框改主题蓝，
            // 让"这是悬停提示"一眼可辨，不再和面板深色糊成一片。
            g.Clear(Theme.TagBack);
            Theme.OutlineRound(g, new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f),
                8f, Theme.WithAlpha(Theme.Primary, 150), 1f);
            int lineHeight = _font.Height + LineGap;
            for (int i = 0; i < _lines.Count; i++)
            {
                Theme.DrawText(g, _lines[i], _font, Theme.Text,
                    (float)CardPadding, (float)(CardPadding + i * lineHeight));
            }
            base.OnPaint(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _font != null) _font.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 悬停卡片的断行算法。measure 按实际字体注入，便于在冒烟测试中用
    /// 确定性度量（如「每字符 10px」）验证，而不依赖 GDI+ 上下文。
    /// </summary>
    internal static class HoverCardLayout
    {
        public static List<string> Wrap(string text, float maxWidth, Func<string, float> measure)
        {
            List<string> result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;
            if (maxWidth <= 0)
            {
                result.Add(text);
                return result;
            }

            string[] paragraphs = text.Replace("\r\n", "\n").Split('\n');
            foreach (string paragraph in paragraphs)
            {
                if (paragraph.Length == 0)
                {
                    result.Add(string.Empty);
                    continue;
                }
                string current = string.Empty;
                for (int i = 0; i < paragraph.Length; i++)
                {
                    string candidate = current + paragraph[i];
                    if (current.Length > 0 && measure(candidate) > maxWidth)
                    {
                        result.Add(current);
                        current = paragraph[i].ToString();
                    }
                    else
                    {
                        current = candidate;
                    }
                }
                result.Add(current);
            }
            return result;
        }
    }
}
