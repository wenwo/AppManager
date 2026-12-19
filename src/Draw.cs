using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace AppManager
{
    public enum UiIconKind
    {
        Add,
        Organize,
        Back,
        Search,
        List,
        PanelLeftClose,
        PanelLeftOpen
    }

    /// <summary>
    /// 自绘工具集：圆角矩形、柔和阴影、文本渲染等 GDI+ 原语。
    /// 集中提供绘制函数，保证全站 UI 风格一致。
    /// </summary>
    internal static class Draw
    {
        /// <summary>
        /// 在 rect 的中心画一个线条图标。图标的大小和线宽按 dpi 换算（设计尺寸约 14～16 像素见方），
        /// 与 rect 的大小无关：rect 只用来定位，所以同一个图标放在大小不同的按钮里看起来一样大，
        /// 显示缩放变大时图标跟着文字一起变大（以前写死像素，125% 以上图标比字小一圈）。
        /// </summary>
        public static void DrawIcon(Graphics g, UiIconKind kind, Rectangle rect, Color color, int dpi)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Math.Max(96, dpi) / 96F;
            using (Pen pen = new Pen(color, 1.8F * s))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                float cx = rect.X + rect.Width / 2F;
                float cy = rect.Y + rect.Height / 2F;
                switch (kind)
                {
                    case UiIconKind.Add:
                        g.DrawLine(pen, cx - 5F * s, cy, cx + 5F * s, cy);
                        g.DrawLine(pen, cx, cy - 5F * s, cx, cy + 5F * s);
                        break;
                    case UiIconKind.Organize:
                        g.DrawRectangle(pen, cx - 7F * s, cy - 7F * s, 5F * s, 5F * s);
                        g.DrawRectangle(pen, cx + 2F * s, cy - 7F * s, 5F * s, 5F * s);
                        g.DrawRectangle(pen, cx - 7F * s, cy + 2F * s, 5F * s, 5F * s);
                        g.DrawRectangle(pen, cx + 2F * s, cy + 2F * s, 5F * s, 5F * s);
                        break;
                    case UiIconKind.Back:
                        g.DrawLine(pen, cx + 3F * s, cy - 5F * s, cx - 3F * s, cy);
                        g.DrawLine(pen, cx - 3F * s, cy, cx + 3F * s, cy + 5F * s);
                        break;
                    case UiIconKind.Search:
                        g.DrawEllipse(pen, cx - 6F * s, cy - 6F * s, 10F * s, 10F * s);
                        g.DrawLine(pen, cx + 3F * s, cy + 3F * s, cx + 7F * s, cy + 7F * s);
                        break;
                    case UiIconKind.List:
                        for (int row = -1; row <= 1; row++)
                        {
                            float y = cy + row * 5F * s;
                            g.DrawLine(pen, cx - 6F * s, y, cx - 5F * s, y);
                            g.DrawLine(pen, cx - 1F * s, y, cx + 6F * s, y);
                        }
                        break;
                    case UiIconKind.PanelLeftClose:
                    case UiIconKind.PanelLeftOpen:
                        RectangleF panel = new RectangleF(cx - 7F * s, cy - 8F * s, 14F * s, 16F * s);
                        float corner = 3F * s;
                        using (GraphicsPath outline = new GraphicsPath())
                        {
                            outline.AddArc(panel.X, panel.Y, corner * 2, corner * 2, 180, 90);
                            outline.AddArc(panel.Right - corner * 2, panel.Y, corner * 2, corner * 2, 270, 90);
                            outline.AddArc(panel.Right - corner * 2, panel.Bottom - corner * 2, corner * 2, corner * 2, 0, 90);
                            outline.AddArc(panel.X, panel.Bottom - corner * 2, corner * 2, corner * 2, 90, 90);
                            outline.CloseFigure();
                            g.DrawPath(pen, outline);
                        }
                        g.DrawLine(pen, panel.X + 4F * s, panel.Y + 4F * s, panel.X + 4F * s, panel.Bottom - 4F * s);
                        break;
                }
            }
        }

        private static readonly object glyphLock = new object();
        private static readonly Dictionary<string, GraphicsPath> glyphPaths = new Dictionary<string, GraphicsPath>(StringComparer.Ordinal);
        private static FontFamily glyphFamily;

        /// <summary>
        /// 在 box 内居中绘制系统图标字体（Segoe Fluent Icons / MDL2）里的一个字形：墨迹等比缩放到 box 的短边，
        /// 不受字体行盒留白影响。字形路径按单位尺寸缓存；系统没有图标字体或字形为空时不绘制。
        /// </summary>
        public static void DrawGlyph(Graphics g, string glyph, RectangleF box, Color color)
        {
            GraphicsPath unit = GlyphPath(glyph);
            float size = Math.Min(box.Width, box.Height);
            if (unit == null || size <= 0F) return;
            GraphicsState state = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform(box.X + box.Width / 2F, box.Y + box.Height / 2F);
                g.ScaleTransform(size, size);
                using (SolidBrush brush = new SolidBrush(color)) g.FillPath(brush, unit);
            }
            finally { g.Restore(state); }
        }

        /// <summary>取字形的单位路径（墨迹中心在原点、长边为 1）；缓存有界，取不到时返回 null。</summary>
        private static GraphicsPath GlyphPath(string glyph)
        {
            if (string.IsNullOrEmpty(glyph)) return null;
            lock (glyphLock)
            {
                GraphicsPath path;
                if (glyphPaths.TryGetValue(glyph, out path)) return path;
                if (glyphFamily == null)
                {
                    foreach (string candidate in new string[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
                    {
                        if (!Theme.InstalledFamilies.Contains(candidate)) continue;
                        glyphFamily = new FontFamily(candidate);
                        break;
                    }
                }
                if (glyphFamily != null)
                {
                    path = new GraphicsPath();
                    using (StringFormat format = new StringFormat(StringFormat.GenericTypographic))
                        path.AddString(glyph, glyphFamily, (int)FontStyle.Regular, 100F, PointF.Empty, format);
                    RectangleF ink = path.GetBounds();
                    float extent = Math.Max(ink.Width, ink.Height);
                    if (extent > 0F)
                    {
                        using (Matrix normalize = new Matrix())
                        {
                            normalize.Scale(1F / extent, 1F / extent);
                            normalize.Translate(-(ink.X + ink.Width / 2F), -(ink.Y + ink.Height / 2F));
                            path.Transform(normalize);
                        }
                    }
                    else
                    {
                        path.Dispose();
                        path = null;
                    }
                }
                if (glyphPaths.Count > 64)
                {
                    foreach (GraphicsPath cached in glyphPaths.Values) if (cached != null) cached.Dispose();
                    glyphPaths.Clear();
                }
                glyphPaths[glyph] = path;
                return path;
            }
        }

        // 共享 StringFormat（绘制参数固定，仅用于绘制调用；避免每行每帧重复创建/泄漏）
        private static readonly StringFormat FmtCenter = MakeFormat(StringAlignment.Center);
        private static readonly StringFormat FmtLeft = MakeFormat(StringAlignment.Near);
        private static readonly StringFormat FmtRight = MakeFormat(StringAlignment.Far);

        private static StringFormat MakeFormat(StringAlignment align)
        {
            StringFormat sf = new StringFormat();
            sf.Alignment = align;
            sf.LineAlignment = StringAlignment.Center;
            sf.Trimming = StringTrimming.EllipsisCharacter;
            sf.FormatFlags = StringFormatFlags.NoWrap;
            return sf;
        }
        /// <summary>
        /// 构造圆角矩形路径；半径自动夹到短边一半，防止越界。宽度或高度不足 2 像素时
        /// 无法形成圆角，回退为直角矩形，避免 AddArc 收到 0 尺寸。
        /// </summary>
        public static GraphicsPath RoundedPath(Rectangle rect, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            if (rect.Width <= 0 || rect.Height <= 0) return p;
            int limit = Math.Min(rect.Width, rect.Height) / 2;
            if (radius > limit) radius = limit;
            if (radius < 1)
            {
                p.AddRectangle(rect);
                return p;
            }
            int d = radius * 2;
            p.AddArc(rect.X, rect.Y, d, d, 180, 90);
            p.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            p.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            p.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>填充圆角矩形。</summary>
        public static void FillRoundedRect(Graphics g, Brush brush, Rectangle rect, int radius)
        {
            using (GraphicsPath p = RoundedPath(rect, radius))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(brush, p);
            }
        }

        /// <summary>描边圆角矩形。</summary>
        public static void DrawRoundedRect(Graphics g, Pen pen, Rectangle rect, int radius)
        {
            using (GraphicsPath p = RoundedPath(rect, radius))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawPath(pen, p);
            }
        }

        /// <summary>
        /// 画装着多行的白卡片（浅阴影 + 圆角白底），与设置页的卡片一致。清单很长时卡片远高于视口：
        /// 只画视口（viewTop ~ viewBottom，与 card 同一坐标系）附近的一段，被截掉的一端圆角落在视口外。
        /// </summary>
        public static void DrawListCard(Graphics g, Rectangle card, int radius, int viewTop, int viewBottom)
        {
            int margin = radius + DpiHelper.Scale(8, (int)g.DpiY);
            int top = Math.Max(card.Top, viewTop - margin), bottom = Math.Min(card.Bottom, viewBottom + margin);
            if (bottom <= top || card.Width <= 0) return;
            Rectangle part = new Rectangle(card.X, top, card.Width, bottom - top);
            DrawShadow(g, part, radius, 0.18f);
            using (SolidBrush fill = new SolidBrush(Theme.Card)) FillRoundedRect(g, fill, part, radius);
        }

        /// <summary>分类、集合及设置目录共用的当前项标记。</summary>
        public static void DrawRailMarker(Graphics g, Rectangle row, int dpi)
        {
            int height = DpiHelper.Scale(18, dpi), width = DpiHelper.Scale(3, dpi);
            Rectangle bar = new Rectangle(row.X + DpiHelper.Scale(2, dpi), row.Y + (row.Height - height) / 2, width, height);
            using (SolidBrush accent = new SolidBrush(Theme.Accent))
                FillRoundedRect(g, accent, bar, width / 2);
        }

        /// <summary>
        /// 导航栏（分类栏 / 集合栏 / 设置页目录）右缘的边界处理：在 rail 右缘内侧画 1px 结构线。
        /// elevated 为 true（这一侧直接邻接内容区）时用最强的边界线，并再画一条由边界向内渐隐的短投影，
        /// 表达「内容面高于导航面」；elevated 为 false（两个导航栏相邻）时只画较弱的分隔线，不画投影。
        /// 线宽与投影宽度按 dpi 换算；调用方应在导航底色之后、条目之前调用。
        /// </summary>
        public static void DrawRailEdge(Graphics g, Rectangle rail, int dpi, bool elevated)
        {
            if (rail.Width <= 0 || rail.Height <= 0) return;
            int lineW = Math.Max(1, DpiHelper.Scale(1, dpi));
            int lineX = rail.Right - lineW;
            if (lineX < rail.X) return;
            // 1px 结构线必须关掉抗锯齿：开着时 GDI+ 会把整像素宽的矩形按半覆盖合成，线被冲淡成一半强度
            GraphicsState state = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.None;
                using (SolidBrush line = new SolidBrush(elevated ? Theme.NavEdge : Theme.NavDivider))
                    g.FillRectangle(line, lineX, rail.Top, lineW, rail.Height);
                if (!elevated) return;
                int shadowW = DpiHelper.Scale(Theme.NavShadowWidth, dpi);
                if (shadowW <= 0) return;
                Rectangle strip = new Rectangle(lineX - shadowW, rail.Top, shadowW, rail.Height);
                if (strip.Width <= 0 || strip.X < rail.X) return;
                using (LinearGradientBrush shade = new LinearGradientBrush(strip,
                    Color.FromArgb(0, Theme.NavShadow), Theme.NavShadow, LinearGradientMode.Horizontal))
                    g.FillRectangle(shade, strip);
            }
            finally { g.Restore(state); }
        }

        /// <summary>卡片内一行的轮廓：卡片的第一行上边两角、最后一行下边两角跟随卡片圆角，其余为直角。</summary>
        public static GraphicsPath RowPath(Rectangle row, int radius, bool roundTop, bool roundBottom)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            if (d < 2 || row.Width < d || row.Height < d)
            {
                if (row.Width > 0 && row.Height > 0) p.AddRectangle(row);
                return p;
            }
            if (roundTop)
            {
                p.AddArc(row.X, row.Y, d, d, 180, 90);
                p.AddArc(row.Right - d, row.Y, d, d, 270, 90);
            }
            else p.AddLine(row.X, row.Y, row.Right, row.Y);
            if (roundBottom)
            {
                p.AddArc(row.Right - d, row.Bottom - d, d, d, 0, 90);
                p.AddArc(row.X, row.Bottom - d, d, d, 90, 90);
            }
            else p.AddLine(row.Right, row.Bottom, row.X, row.Bottom);
            p.CloseFigure();
            return p;
        }

        /// <summary>两色线性混合：amount 为 b 所占比例（0~1）。</summary>
        public static Color Mix(Color a, Color b, float amount)
        {
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * amount),
                (int)Math.Round(a.G + (b.G - a.G) * amount),
                (int)Math.Round(a.B + (b.B - a.B) * amount));
        }

        /// <summary>
        /// 自绘勾选框：未勾选是白底描边，勾选后是强调色实底加白色对勾；停用时整体变浅。
        /// r 为已按 DPI 换算好的方框，dpi 用来换算圆角和线宽。
        /// </summary>
        public static void DrawCheckBox(Graphics g, Rectangle r, bool isChecked, bool enabled, int dpi)
        {
            int radius = DpiHelper.Scale(4, dpi);
            if (!isChecked)
            {
                using (SolidBrush fill = new SolidBrush(enabled ? Theme.Card : Theme.SearchBg)) FillRoundedRect(g, fill, r, radius);
                using (Pen border = new Pen(Theme.ControlBorder, Math.Max(1F, DpiHelper.Scale(3, dpi) / 2F)))
                    DrawRoundedRect(g, border, new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), radius);
                return;
            }
            using (SolidBrush fill = new SolidBrush(enabled ? Theme.Accent : Theme.AccentDisabled)) FillRoundedRect(g, fill, r, radius);
            using (Pen mark = new Pen(Color.White, Math.Max(1.6F, DpiHelper.Scale(2, dpi))))
            {
                mark.StartCap = LineCap.Round;
                mark.EndCap = LineCap.Round;
                mark.LineJoin = LineJoin.Round;
                float w = r.Width, h = r.Height;
                g.DrawLines(mark, new PointF[]
                {
                    new PointF(r.X + w * 0.26F, r.Y + h * 0.52F),
                    new PointF(r.X + w * 0.44F, r.Y + h * 0.70F),
                    new PointF(r.X + w * 0.76F, r.Y + h * 0.34F)
                });
            }
        }

        /// <summary>
        /// 自绘单选圆点：未选中是白底描边的圆，选中后是强调色实底加白色圆心；停用时整体变浅。
        /// </summary>
        public static void DrawRadio(Graphics g, Rectangle r, bool isChecked, bool enabled, int dpi)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle circle = new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1);
            if (!isChecked)
            {
                using (SolidBrush fill = new SolidBrush(enabled ? Theme.Card : Theme.SearchBg)) g.FillEllipse(fill, circle);
                using (Pen border = new Pen(Theme.ControlBorder, Math.Max(1F, DpiHelper.Scale(3, dpi) / 2F))) g.DrawEllipse(border, circle);
                return;
            }
            using (SolidBrush fill = new SolidBrush(enabled ? Theme.Accent : Theme.AccentDisabled)) g.FillEllipse(fill, circle);
            float dot = r.Width * 0.38F;
            using (SolidBrush center = new SolidBrush(Color.White))
                g.FillEllipse(center, r.X + (r.Width - 1 - dot) / 2F, r.Y + (r.Height - 1 - dot) / 2F, dot, dot);
        }

        /// <summary>
        /// 自绘的「返回」按钮：白底描边的圆角框 + 左箭头 + 文字，和设置页、添加页用的 RoundButton 返回键同一个样子。
        /// 查看器、播放器、集合编辑页这些自己画顶栏的地方共用，避免各画各的（有的带框、有的只是文字）。
        /// </summary>
        public static void DrawBackButton(Graphics g, Rectangle r, bool hot, bool pressed, int dpi)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            int radius = DpiHelper.Scale(Theme.RadiusControl, dpi);
            Color fill = pressed ? Theme.SegmentBg : (hot ? Theme.CardHover : Theme.Card);
            using (SolidBrush b = new SolidBrush(fill)) FillRoundedRect(g, b, r, radius);
            using (Pen p = new Pen(hot ? Mix(Theme.ControlBorder, Theme.Accent, 0.2F) : Theme.ControlBorder, 1F))
                DrawRoundedRect(g, p, new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), radius);
            int iconSize = Math.Min(DpiHelper.Scale(18, dpi), Math.Max(8, r.Height - 8));
            Rectangle icon = new Rectangle(r.X + DpiHelper.Scale(8, dpi), r.Y + (r.Height - iconSize) / 2, iconSize, iconSize);
            DrawIcon(g, UiIconKind.Back, icon, Theme.TextPrimary, dpi);
            using (SolidBrush tb = new SolidBrush(Theme.TextPrimary))
                DrawStringLeft(g, "返回", Theme.ButtonFont, tb,
                    new Rectangle(icon.Right + DpiHelper.Scale(4, dpi), r.Y, Math.Max(0, r.Right - icon.Right - DpiHelper.Scale(6, dpi)), r.Height));
        }

        /// <summary>
        /// 统一的空状态：居中的浅色图标块 + 一行标题 + 若干行说明，说清「这里是空的」和「接下来可以做什么」。
        /// 主列表、布局备份、操作记录、导入记录、桌面备份清单共用。glyph 是系统图标字体里的字形，取不到时只是不画图标；
        /// 区域太矮放不下图标块时，退回只画一行标题。
        /// </summary>
        public static void DrawEmptyState(Graphics g, Rectangle area, string glyph, string title, string[] lines, int dpi)
        {
            if (area.Width <= 0 || area.Height <= 0) return;
            int count = lines == null ? 0 : lines.Length;
            int tile = DpiHelper.Scale(56, dpi), titleH = DpiHelper.Scale(26, dpi), lineH = DpiHelper.Scale(20, dpi);
            int blockH = tile + DpiHelper.Scale(16, dpi) + titleH + (count > 0 ? DpiHelper.Scale(8, dpi) + count * lineH : 0);
            if (area.Height < blockH + DpiHelper.Scale(16, dpi))
            {
                using (SolidBrush plain = new SolidBrush(Theme.TextSecondary))
                    DrawStringCenter(g, title, Theme.BodyFont, plain, area);
                return;
            }
            int y = area.Y + Math.Max(DpiHelper.Scale(8, dpi), (area.Height - blockH) / 2 - DpiHelper.Scale(10, dpi));
            Rectangle tileRect = new Rectangle(area.X + (area.Width - tile) / 2, y, tile, tile);
            using (SolidBrush tb = new SolidBrush(Mix(Theme.Accent, Theme.Background, 0.87f)))
                FillRoundedRect(g, tb, tileRect, DpiHelper.Scale(14, dpi));
            int inset = DpiHelper.Scale(15, dpi);
            DrawGlyph(g, glyph, Rectangle.Inflate(tileRect, -inset, -inset), Theme.Accent);
            y += tile + DpiHelper.Scale(16, dpi);
            using (SolidBrush titleBrush = new SolidBrush(Theme.TextPrimary))
                DrawStringCenter(g, title, Theme.FontOf(11F, FontStyle.Bold), titleBrush, new Rectangle(area.X, y, area.Width, titleH));
            if (count == 0) return;
            y += titleH + DpiHelper.Scale(8, dpi);
            using (SolidBrush text = new SolidBrush(Theme.TextSecondary))
            {
                foreach (string line in lines)
                {
                    DrawStringCenter(g, line, Theme.CaptionFont, text, new Rectangle(area.X, y, area.Width, lineH));
                    y += lineH;
                }
            }
        }

        /// <summary>绘制柔和阴影（多层半透明圆角，由外向内加深）。</summary>
        public static void DrawShadow(Graphics g, Rectangle rect, int radius)
        {
            DrawShadow(g, rect, radius, 1f);
        }

        /// <summary>绘制柔和阴影；strength 为整体强度系数（0~1），iOS 质感用低强度。
        /// 画刷按强度静态缓存、路径按尺寸静态缓存（网格卡片尺寸固定，命中率高），
        /// 避免每张卡片每帧创建 5 组 Brush/Path。</summary>
        public static void DrawShadow(Graphics g, Rectangle rect, int radius, float strength, int dpi = 0)
        {
            if (rect.Width <= 0 || rect.Height <= 0) return;
            if (dpi <= 0) dpi = (int)g.DpiY;
            const int layers = 5;
            SolidBrush[] brushes = ShadowBrushes(strength);
            for (int i = layers; i > 0; i--)
            {
                int off = Math.Max(1, DpiHelper.Scale(i, dpi));
                Rectangle r = Rectangle.Inflate(rect, off, off);
                if (r.Width <= 0 || r.Height <= 0) continue;
                SolidBrush b = brushes[i - 1];
                if (b == null) continue;
                GraphicsPath p = ShadowPath(r.Width, r.Height, radius + off);
                g.TranslateTransform(r.X, r.Y);
                g.SmoothingMode = SmoothingMode.AntiAlias;   // 与原实现一致：AA 状态留给后续绘制
                g.FillPath(b, p);
                g.TranslateTransform(-r.X, -r.Y);
            }
        }

        private static readonly object shadowLock = new object();
        private static readonly Dictionary<int, SolidBrush[]> shadowBrushes = new Dictionary<int, SolidBrush[]>();
        private static readonly Dictionary<string, GraphicsPath> shadowPaths = new Dictionary<string, GraphicsPath>(StringComparer.Ordinal);

        /// <summary>按强度取 5 层阴影画刷（强度量化为百分比做键）；alpha 为 0 的层为 null（调用方跳过）。</summary>
        private static SolidBrush[] ShadowBrushes(float strength)
        {
            int key = (int)Math.Round(strength * 100);
            lock (shadowLock)
            {
                SolidBrush[] arr;
                if (shadowBrushes.TryGetValue(key, out arr)) return arr;
                arr = new SolidBrush[5];
                for (int i = 5; i > 0; i--)
                {
                    // 四舍五入而非直接截断：普通卡片的低强度阴影也能保留最外层，不再退化成几圈 1 alpha 色带。
                    int alpha = (int)Math.Round((3 + (5 - i) * 2) * (key / 100f));
                    if (alpha > 0) arr[i - 1] = new SolidBrush(Color.FromArgb(alpha, 31, 41, 55));
                }
                shadowBrushes[key] = arr;
                return arr;
            }
        }

        /// <summary>按尺寸取原点圆角路径（调用方平移到目标位置）；缓存有界，超限时清空重建。</summary>
        private static GraphicsPath ShadowPath(int w, int h, int radius)
        {
            string key = w + "x" + h + "r" + radius;
            lock (shadowLock)
            {
                GraphicsPath p;
                if (shadowPaths.TryGetValue(key, out p)) return p;
                if (shadowPaths.Count > 64)
                {
                    foreach (GraphicsPath cached in shadowPaths.Values) cached.Dispose();
                    shadowPaths.Clear();
                }
                p = RoundedPath(new Rectangle(0, 0, w, h), radius);
                shadowPaths[key] = p;
                return p;
            }
        }

        /// <summary>居中绘制文本（带省略号截断，单行）。</summary>
        public static void DrawStringCenter(Graphics g, string text, Font font, Brush brush, Rectangle rect)
        {
            if (string.IsNullOrEmpty(text)) return;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.DrawString(text, font, brush, InkCenteredRect(g, text, font, rect), FmtCenter);
        }

        /// <summary>左对齐垂直居中绘制文本（带省略号）。</summary>
        public static void DrawStringLeft(Graphics g, string text, Font font, Brush brush, Rectangle rect)
        {
            if (string.IsNullOrEmpty(text)) return;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.DrawString(text, font, brush, InkCenteredRect(g, text, font, rect), FmtLeft);
        }

        /// <summary>右对齐垂直居中绘制文本。</summary>
        public static void DrawStringRight(Graphics g, string text, Font font, Brush brush, Rectangle rect)
        {
            if (string.IsNullOrEmpty(text)) return;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.DrawString(text, font, brush, InkCenteredRect(g, text, font, rect), FmtRight);
        }

        // ===== 文本墨迹垂直居中 =====
        // GDI+ 的 LineAlignment=Center 居中的是字体「行盒」（ascent+descent+linegap），不是字形墨迹。
        // 微软雅黑 UI 的 descent 偏大，中文墨迹因此比 rect 中心高 0.5~1.5px；而自绘图标
        // （DrawIcon / DrawGlyph / CategoryIcons）都按几何中心绘制，于是同一行里文字比图标高出一截。
        // 这里按「整串墨迹的上下并集」求出偏移，把墨迹中心移到 rect 中心，使文字与图标共用同一基准。

        /// <summary>单个字符的墨迹上下沿（相对 rect 中心的像素偏移，向上为负）。</summary>
        private struct GlyphInk
        {
            public float Top;
            public float Bottom;
        }

        private static readonly object inkLock = new object();
        // 按 (字体, DPI) 分组：字体以磅为单位，实际像素尺寸随 DPI 变化，偏移必须按 DPI 分别测量
        private static readonly Dictionary<string, Dictionary<char, GlyphInk>> inkCache =
            new Dictionary<string, Dictionary<char, GlyphInk>>(StringComparer.Ordinal);

        /// <summary>
        /// 行盒不足 rect 高度 1.15 倍时不做墨迹居中：这类 rect 会裁掉行盒，GDI+ 的基线位置
        /// 与正常情况不同，实测此时按墨迹偏移反而比原行为更偏（96~192 DPI 全字体实测无回归）。
        /// </summary>
        private const float InkCenterMinRatio = 1.15F;

        /// <summary>把 rect 竖直平移到「文本墨迹中心 == rect 中心」的位置；不满足前置条件时原样返回。</summary>
        private static RectangleF InkCenteredRect(Graphics g, string text, Font font, Rectangle rect)
        {
            if (rect.Height <= 0) return rect;
            float dpi = g.DpiY;
            if (rect.Height < font.GetHeight(dpi) * InkCenterMinRatio) return rect;
            float offset = InkOffset(font, text, dpi);
            if (offset == 0F) return rect;
            return new RectangleF(rect.X, rect.Y + offset, rect.Width, rect.Height);
        }

        /// <summary>整串文本墨迹并集的中心到 rect 中心的偏差（向上为负）；无墨迹时返回 0。</summary>
        private static float InkOffset(Font font, string text, float dpi)
        {
            float top = float.MaxValue, bottom = float.MinValue;
            // 同一串文字只取一次字体缓存，避免每个字符都构造键和进出锁。
            string key = font.Name + "|" + font.SizeInPoints.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "|" + font.Style + "|" + dpi.ToString(System.Globalization.CultureInfo.InvariantCulture);
            lock (inkLock)
            {
                Dictionary<char, GlyphInk> perFont;
                if (!inkCache.TryGetValue(key, out perFont))
                {
                    if (inkCache.Count > 64) inkCache.Clear();
                    perFont = new Dictionary<char, GlyphInk>();
                    inkCache[key] = perFont;
                }
                foreach (char c in text)
                {
                    if (c <= ' ') continue;
                    GlyphInk ink;
                    if (!perFont.TryGetValue(c, out ink))
                    {
                        if (perFont.Count > 4096) perFont.Clear();
                        ink = MeasureGlyphInk(font, c, dpi);
                        perFont[c] = ink;
                    }
                    if (ink.Bottom <= ink.Top) continue;
                    if (ink.Top < top) top = ink.Top;
                    if (ink.Bottom > bottom) bottom = ink.Bottom;
                }
            }
            return top == float.MaxValue ? 0F : -(top + bottom) / 2F;
        }

        /// <summary>
        /// 实测单个字符的墨迹上下沿：用与实际绘制相同的 StringFormat 画到离屏位图上再扫描像素。
        /// 高度取 3 倍行高并强制为偶数：行盒顶边落在整像素还是半像素会让墨迹行号差半格，
        /// 参考高度与实际行高同奇偶才不会引入 0.5px 偏差。扫描只读蓝通道（黑字白底，亮度足够判断）。
        /// </summary>
        private static GlyphInk MeasureGlyphInk(Font font, char c, float dpi)
        {
            // 偶数高度：rect 中心落在整像素上，与界面里常见的偶数行高同奇偶
            int height = 2 * (int)Math.Ceiling(font.GetHeight(dpi) * 1.5F);
            const int width = 64;
            GlyphInk result = new GlyphInk();
            if (height <= 0) return result;
            using (Bitmap probe = new Bitmap(width, height))
            {
                probe.SetResolution(dpi, dpi);
                using (Graphics pg = Graphics.FromImage(probe))
                {
                    pg.Clear(Color.White);
                    pg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                    using (SolidBrush black = new SolidBrush(Color.Black))
                        pg.DrawString(c.ToString(), font, black, new Rectangle(0, 0, width, height), FmtLeft);
                }
                BitmapData data = probe.LockBits(new Rectangle(0, 0, width, height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int stride = data.Stride;
                    byte[] buffer = new byte[stride * height];
                    Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
                    int top = int.MaxValue, bottom = int.MinValue;
                    for (int y = 0; y < height; y++)
                    {
                        int row = y * stride;
                        for (int x = 0; x < width; x++)
                        {
                            if (buffer[row + x * 4] > 127) continue;   // 蓝通道：白底为 255
                            if (y < top) top = y;
                            if (y > bottom) bottom = y;
                            break;   // 该行已确认有墨迹，继续找下一行
                        }
                    }
                    if (bottom >= top)
                    {
                        result.Top = top - height / 2F;
                        result.Bottom = bottom + 1 - height / 2F;
                    }
                }
                finally { probe.UnlockBits(data); }
            }
            return result;
        }
    }
}
