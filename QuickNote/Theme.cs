using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace QuickNote
{
    /// <summary>
    /// 配色、字体与 GDI+ 绘制辅助。方案书 4.1 的 Catppuccin 色板。
    /// Win10/11 上 DWM BlurBehind 已不产生模糊，故统一采用
    /// 「Opacity 半透明 + 圆角 Region + 细边框高光」的降级毛玻璃方案。
    /// </summary>
    internal static class Theme
    {
        public static readonly Color Backdrop = Color.FromArgb(30, 30, 46);
        public static readonly Color BackdropSoft = Color.FromArgb(24, 24, 37);
        public static readonly Color Text = Color.FromArgb(205, 214, 244);
        public static readonly Color Muted = Color.FromArgb(147, 153, 178);
        public static readonly Color Primary = Color.FromArgb(137, 180, 250);
        public static readonly Color Done = Color.FromArgb(166, 227, 161);
        public static readonly Color Undo = Color.FromArgb(243, 139, 168);
        public static readonly Color Idea = Color.FromArgb(203, 166, 247);
        public static readonly Color TagBack = Color.FromArgb(49, 50, 68);
        public static readonly Color Divider = Color.FromArgb(45, 45, 66);

        private static string _familyName;

        public static string FamilyName
        {
            get
            {
                if (_familyName == null)
                {
                    string[] prefer = { "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI", "Microsoft Sans Serif" };
                    string found = null;
                    foreach (string candidate in prefer)
                    {
                        foreach (FontFamily family in FontFamily.Families)
                        {
                            if (string.Equals(family.Name, candidate, StringComparison.OrdinalIgnoreCase))
                            {
                                found = candidate;
                                break;
                            }
                        }
                        if (found != null) break;
                    }
                    _familyName = found ?? "Microsoft Sans Serif";
                }
                return _familyName;
            }
        }

        public static Font MakeFont(float size)
        {
            return MakeFont(size, FontStyle.Regular);
        }

        public static Font MakeFont(float size, FontStyle style)
        {
            return new Font(FamilyName, size, style, GraphicsUnit.Point);
        }

        public static GraphicsPath RoundedRect(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = radius * 2f;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;
            if (d <= 0f)
            {
                path.AddRectangle(rect);
                path.CloseFigure();
                return path;
            }
            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        public static void ApplyRoundedRegion(Form form, float radius)
        {
            using (GraphicsPath path = RoundedRect(new RectangleF(0, 0, form.Width, form.Height), radius))
            {
                Region old = form.Region;
                form.Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        public static void PrepareGraphics(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        }

        public static void FillRound(Graphics g, RectangleF rect, float radius, Color fill)
        {
            using (GraphicsPath path = RoundedRect(rect, radius))
            using (SolidBrush brush = new SolidBrush(fill))
            {
                g.FillPath(brush, path);
            }
        }

        public static void OutlineRound(Graphics g, RectangleF rect, float radius, Color line, float width)
        {
            using (GraphicsPath path = RoundedRect(rect, radius))
            using (Pen pen = new Pen(line, width))
            {
                g.DrawPath(pen, path);
            }
        }

        public static void DrawText(Graphics g, string text, Font font, Color color, RectangleF rect,
            StringAlignment horizontal, StringAlignment vertical, bool ellipsis)
        {
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = horizontal;
                sf.LineAlignment = vertical;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                sf.Trimming = ellipsis ? StringTrimming.EllipsisCharacter : StringTrimming.None;
                using (SolidBrush brush = new SolidBrush(color))
                {
                    g.DrawString(text ?? string.Empty, font, brush, rect, sf);
                }
            }
        }

        public static void DrawText(Graphics g, string text, Font font, Color color, float x, float y)
        {
            using (SolidBrush brush = new SolidBrush(color))
            {
                g.DrawString(text ?? string.Empty, font, brush, x, y);
            }
        }

        public static Color WithAlpha(Color color, int alpha)
        {
            if (alpha < 0) alpha = 0;
            if (alpha > 255) alpha = 255;
            return Color.FromArgb(alpha, color.R, color.G, color.B);
        }

        public static double EaseOutCubic(double t)
        {
            if (t <= 0) return 0;
            if (t >= 1) return 1;
            double u = 1.0 - t;
            return 1.0 - u * u * u;
        }

        public static float Lerp(float from, float to, double t)
        {
            return from + (to - from) * (float)t;
        }

        /// <summary>托盘 / 窗口图标：深色圆角底 + 蓝色胶囊 + 白色高光点。</summary>
        public static Icon CreateAppIcon()
        {
            Bitmap bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                PrepareGraphics(g);
                g.Clear(Color.Transparent);
                FillRound(g, new RectangleF(1, 1, 30, 30), 9f, Backdrop);
                OutlineRound(g, new RectangleF(1, 1, 30, 30), 9f, WithAlpha(Primary, 170), 1f);
                FillRound(g, new RectangleF(6, 12, 20, 9), 4.5f, Primary);
                using (SolidBrush dot = new SolidBrush(Color.White))
                {
                    g.FillEllipse(dot, 9, 15, 3, 3);
                }
                FillRound(g, new RectangleF(14, 15, 8, 3), 1.5f, WithAlpha(Color.White, 190));
            }
            IntPtr handle = bmp.GetHicon();
            bmp.Dispose();
            return Icon.FromHandle(handle);
        }

        /// <summary>无边框窗体的投影（配合 Region 使用）。</summary>
        public static CreateParams AddDropShadow(CreateParams cp)
        {
            cp.ClassStyle |= NativeMethods.CS_DROPSHADOW;
            return cp;
        }
    }
}
