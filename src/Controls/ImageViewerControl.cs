using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace AppManager.Controls
{
    /// <summary>
    /// 应用内图片查看器：双击照片后替换列表区域展示大图（窗口其余部分不变）。
    /// 外观与视频播放器统一：浅色底 + 顶部仅「返回」+ 黑色圆角画布 + 深色悬浮工具条 +
    /// 底部平铺信息栏（文件名 + 当前/总数），与侧边栏底栏一致；
    /// 滚轮以光标为中心缩放、拖拽平移、双击在「适应窗口/实际大小」间切换；
    /// 底部按钮或 ←/→ 切换上一张/下一张，Esc/返回按钮退出。
    /// </summary>
    public class ImageViewerControl : Control
    {
        /// <summary>请求退出查看器（Esc / 返回按钮），由主窗体恢复列表。</summary>
        public event Action CloseRequested;
        /// <summary>右键当前资源：路径 + 屏幕坐标，由主窗体构建资源菜单。</summary>
        public event Action<string, Point> ResourceContextRequested;

        // 浏览状态
        private List<string> paths = new List<string>();
        private int index;
        private Image image;            // 当前大图；切换/退出必须 Dispose，否则文件句柄不释放
        private bool loadFailed;        // 当前图片解码失败（展示占位文案）
        private bool pdfMode;
        private int pdfPage, pdfPages;
        private bool CanNavigate
        {
            get { return (paths.Count > 1 || pdfPages > 1) && (!pdfMode || pdfPages > 0 || loadFailed); }
        }
        private string failureText = "无法加载此文件，请使用外部查看器打开";
        private readonly PreviewLoader<Image> loader;
        private readonly RoundButton externalButton;
        private readonly System.Windows.Forms.Timer zoomTimer;
        private readonly System.Windows.Forms.Timer pdfLoadTimer;

        // 缩放/平移：DisplayScale = fitScale * zoomFactor，zoomFactor=1 表示「适应窗口」
        private float fitScale = 1F;
        private float zoomFactor = 1F;
        private PointF pan;
        private bool panning;
        private int wheelRemainder;    // 高精度滚轮余量累积（delta 不足一档时不丢缩放）
        private Point panStart;
        private PointF panOrigin;
        private bool zooming;          // 连续缩放期间用低质量插值，停手后再补一次高质量绘制

        /// <summary>当前浏览的文件；无内容时为 null。</summary>
        public string CurrentPath
        {
            get { return paths.Count > 0 && index >= 0 && index < paths.Count ? paths[index] : null; }
        }

        // 界面按钮悬停/按下态：-1 无；0 上一张 1 缩小 2 比例 3 放大 4 下一张 5 返回
        private int hover = -1;
        private int press = -1;

        // 界面按钮几何：OnPaint 布局后缓存，命中测试与绘制共用
        private Rectangle backRect;
        private Rectangle canvasRect;
        private Rectangle infoBarRect;
        private Rectangle pillRect;
        private Rectangle prevRect, zoomOutRect, zoomLabelRect, zoomInRect, nextRect;

        private static readonly Color Bg = Theme.Background;                    // 与主界面一致的浅色底
        private static readonly Color CanvasBg = Color.FromArgb(20, 20, 22);   // 画布内部黑底
        private static readonly Color TextWhite = Color.White;
        private static readonly Color TextDim = Color.FromArgb(160, 255, 255, 255);
        private int TopBarH { get { return Dpi(44); } }
        private int PillBtnW { get { return Dpi(44); } }
        private int PillH { get { return Dpi(40); } }
        private int ChromePad { get { return Dpi(16); } }       // 画布与内容区之间的留白
        private int CardGap { get { return Dpi(12); } }         // 画布 / 工具条 / 信息栏之间的间距
        private int InfoBarH { get { return Dpi(44); } }        // 底部信息栏高度（与侧边栏底栏一致）
        private int CanvasRadius { get { return Dpi(14); } }    // 画布圆角

        private int Dpi(int value)
        {
            return DpiHelper.Scale(value, DpiHelper.ForControl(this));
        }

        public ImageViewerControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Bg;
            Cursor = Cursors.Default;
            TabStop = true;
            Visible = false;
            loader = new PreviewLoader<Image>(this);
            zoomTimer = new System.Windows.Forms.Timer { Interval = 180 };
            zoomTimer.Tick += delegate { zoomTimer.Stop(); zooming = false; Invalidate(); };
            // 首页未取得页数时禁止盲目跨文件；排队和打开也计入等待时间，超时后允许手动切换。
            pdfLoadTimer = new System.Windows.Forms.Timer { Interval = PdfPreview.TimeoutMilliseconds };
            pdfLoadTimer.Tick += delegate
            {
                pdfLoadTimer.Stop();
                loader.Clear();
                loadFailed = true;
                failureText = PdfPreview.TimeoutMessage;
                Invalidate();
            };
            externalButton = new RoundButton { Text = "外部打开", Accent = false };
            externalButton.Click += delegate
            {
                if (paths.Count > 0 && !Launcher.OpenWith(paths[index]))
                    MessageDialog.Show(this, "无法启动 Windows 打开方式选择器。", "外部打开", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            Controls.Add(externalButton);
        }

        /// <summary>当前图片展示倍率（相对实际像素）。</summary>
        private float DisplayScale { get { return fitScale * zoomFactor; } }

        /// <summary>图片画布区：顶栏以下、工具条以上的全部空间（黑色圆角卡片）。</summary>
        private Rectangle ImageArea
        {
            get
            {
                int bottom = Height - InfoBarH - CardGap - PillH - CardGap;
                return new Rectangle(ChromePad, TopBarH, Math.Max(0, Width - ChromePad * 2),
                    Math.Max(0, bottom - TopBarH));
            }
        }

        /// <summary>打开一组图片并定位到指定下标；外部负责显隐切换。</summary>
        public void Open(List<string> imagePaths, int startIndex)
        {
            paths = imagePaths == null ? new List<string>() : new List<string>(imagePaths);
            if (paths.Count == 0) { ClosePreview(); RequestClose(); return; }
            index = Math.Min(Math.Max(startIndex, 0), paths.Count - 1);
            Visible = true;
            Focus();
            LoadCurrent();
        }

        /// <summary>请求关闭：统一走事件，由主窗体恢复列表布局。</summary>
        private void RequestClose()
        {
            Action h = CloseRequested;
            if (h != null) h();
        }

        private void RequestResourceContext(Point screen)
        {
            string path = CurrentPath;
            if (path == null) return;
            Action<string, Point> handler = ResourceContextRequested;
            if (handler != null) handler(path, screen);
        }

        // ===== 图片加载 =====

        private void LoadCurrent()
        {
            pdfPage = 0;
            pdfPages = 0;
            zoomFactor = 1F;
            LoadPage();
        }

        private void LoadPage()
        {
            pdfLoadTimer.Stop();
            loader.Clear();
            ReleaseImage();
            loadFailed = false;
            string path = paths[index];
            pdfMode = MediaRules.IsPdf(path);
            int page = pdfPage;
            int totalPages = 0;
            pan = PointF.Empty;
            panning = false;
            zooming = false;
            zoomTimer.Stop();
            press = hover = -1;
            Capture = false;
            wheelRemainder = 0;
            Cursor = Cursors.Default;
            RecomputeFit();
            Invalidate();
            if (pdfMode && pdfPages == 0) pdfLoadTimer.Start();
            loader.Load(delegate(CancellationToken cancellation)
            {
                if (MediaRules.IsPdf(path)) return PdfPreview.Render(path, page, 2400, cancellation, out totalPages);
                return WicImageDecoder.Load(path, 3200, cancellation);
            }, delegate(Image decoded, Exception error)
            {
                pdfLoadTimer.Stop();
                loadFailed = decoded == null;
                failureText = error == null ? "无法加载此文件，请使用外部查看器打开"
                    : error is TimeoutException ? error.Message : error.Message + "\n可使用外部查看器打开";
                image = decoded;
                if (pdfMode) pdfPages = totalPages;
                RecomputeFit();
                // 同一 PDF 翻页沿用相对倍率，新页从顶部居中开始阅读；矮于画布时仍居中。
                if (pdfMode && image != null) pan.Y = Math.Max(0, (image.Height * DisplayScale - ImageArea.Height) / 2F);
                ClampPan();
                Invalidate();
            });
        }

        public void ClosePreview()
        {
            pdfLoadTimer.Stop();
            loader.Clear();
            ReleaseImage();
            paths.Clear();
            pdfPage = pdfPages = 0;
            press = hover = -1;
            panning = false;
            zooming = false;
            zoomTimer.Stop();
            Capture = false;
            Cursor = Cursors.Default;
            Visible = false;
        }

        private void ReleaseImage()
        {
            if (image != null) { image.Dispose(); image = null; }
        }

        // ===== 缩放与平移 =====

        /// <summary>按控件尺寸重算「适应窗口」基准倍率。</summary>
        private void RecomputeFit()
        {
            if (image == null) { fitScale = 1F; return; }
            Rectangle area = ImageArea;
            if (area.Width <= 0 || area.Height <= 0) { fitScale = 1F; return; }
            fitScale = Math.Min(area.Width / (float)image.Width, area.Height / (float)image.Height);
        }

        /// <summary>平移钳制：图片小于视口时保持居中，大于视口时不拖出空白超过半屏。</summary>
        private void ClampPan()
        {
            if (image == null) { pan = PointF.Empty; return; }
            Rectangle area = ImageArea;
            float w = image.Width * DisplayScale;
            float h = image.Height * DisplayScale;
            float limitX = Math.Max(0, (w - area.Width) / 2F);
            float limitY = Math.Max(0, (h - area.Height) / 2F);
            pan.X = Clamp(pan.X, -limitX, limitX);
            pan.Y = Clamp(pan.Y, -limitY, limitY);
        }

        private static float Clamp(float v, float min, float max)
        {
            return v < min ? min : (v > max ? max : v);
        }

        /// <summary>图片在控件上的目标绘制矩形（居中 + 平移偏移）。</summary>
        private RectangleF ImageDestRect()
        {
            Rectangle area = ImageArea;
            float s = DisplayScale;
            float w = image.Width * s;
            float h = image.Height * s;
            float x = area.X + (area.Width - w) / 2F + pan.X;
            float y = area.Y + (area.Height - h) / 2F + pan.Y;
            return new RectangleF(x, y, w, h);
        }

        /// <summary>滚轮缩放：以光标为不动点推拉图片。</summary>
        private void ZoomAt(Point pt, int steps)
        {
            if (image == null || loadFailed) return;
            float oldS = DisplayScale;
            Rectangle area = ImageArea;
            // 必须先取旧倍率下的绘制矩形：更新 zoomFactor 后 ImageDestRect 已是新倍率，锚点会算错
            RectangleF oldRect = ImageDestRect();
            zoomFactor = Clamp(zoomFactor * (float)Math.Pow(1.15, steps), 0.05F, 40F);
            float newS = DisplayScale;
            if (Math.Abs(newS - oldS) < 0.0001F) return;
            // 光标处图像坐标在新倍率下保持不动
            float ix = (pt.X - oldRect.X) / oldS;
            float iy = (pt.Y - oldRect.Y) / oldS;
            pan.X = pt.X - (area.X + (area.Width - image.Width * newS) / 2F) - ix * newS;
            pan.Y = pt.Y - (area.Y + (area.Height - image.Height * newS) / 2F) - iy * newS;
            ClampPan();
            zooming = true;
            zoomTimer.Stop();
            zoomTimer.Start();
            Invalidate();
        }

        /// <summary>键盘/按钮缩放：以视口中心为不动点。</summary>
        private void ZoomCenter(int steps)
        {
            Rectangle area = ImageArea;
            ZoomAt(new Point(area.X + area.Width / 2, area.Y + area.Height / 2), steps);
        }

        /// <summary>双击/比例按钮：在「适应窗口」与「实际大小」间切换。</summary>
        private void ToggleFit()
        {
            if (image == null || loadFailed) return;
            if (zoomFactor > 1.01F || zoomFactor < 0.99F)
            {
                zoomFactor = 1F;
                pan = PointF.Empty;
            }
            else if (fitScale > 0.0001F)
            {
                zoomFactor = 1F / fitScale;   // 100% 实际像素
            }
            ClampPan();
            Invalidate();
        }

        // ===== 切换 =====

        private void Prev()
        {
            if (!CanNavigate) return;
            if (pdfMode && pdfPages > 1 && (pdfPage > 0 || paths.Count == 1))
            {
                pdfPage = (pdfPage - 1 + pdfPages) % pdfPages;
                LoadPage(); return;
            }
            if (paths.Count < 2) return;
            index = (index - 1 + paths.Count) % paths.Count;
            LoadCurrent();
        }

        private void Next()
        {
            if (!CanNavigate) return;
            if (pdfMode && pdfPages > 1 && (pdfPage + 1 < pdfPages || paths.Count == 1))
            {
                pdfPage = (pdfPage + 1) % pdfPages;
                LoadPage(); return;
            }
            if (paths.Count < 2) return;
            index = (index + 1) % paths.Count;
            LoadCurrent();
        }

        // ===== 命中测试 =====

        /// <summary>界面按钮命中：0 上一张 1 缩小 2 比例 3 放大 4 下一张 5 返回，未命中 -1。</summary>
        private int HitButton(Point p)
        {
            if (backRect.Contains(p)) return 5;
            if (CanNavigate && prevRect.Contains(p)) return 0;
            if (zoomOutRect.Contains(p)) return 1;
            if (zoomLabelRect.Contains(p)) return 2;
            if (zoomInRect.Contains(p)) return 3;
            if (CanNavigate && nextRect.Contains(p)) return 4;
            return -1;
        }

        private void RunButton(int btn)
        {
            switch (btn)
            {
                case 0: Prev(); break;
                case 1: ZoomCenter(-1); break;
                case 2: ToggleFit(); break;
                case 3: ZoomCenter(1); break;
                case 4: Next(); break;
                case 5: RequestClose(); break;
            }
        }

        // ===== 交互 =====

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button == MouseButtons.Right)
            {
                RequestResourceContext(PointToScreen(e.Location));
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            int btn = HitButton(e.Location);
            // 捕获鼠标：拖出控件外松开也能正常结束平移/按下态
            Capture = true;
            if (btn >= 0) { press = btn; Invalidate(); return; }
            if (image != null && !loadFailed && ImageArea.Contains(e.Location))
            {
                panning = true;
                panStart = e.Location;
                panOrigin = pan;
                Cursor = Cursors.SizeAll;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (panning)
            {
                pan.X = panOrigin.X + (e.X - panStart.X);
                pan.Y = panOrigin.Y + (e.Y - panStart.Y);
                ClampPan();
                Invalidate();
                return;
            }
            int h = HitButton(e.Location);
            if (h != hover) { hover = h; Invalidate(); }
            Cursor = Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int btn = press;
            press = -1;
            Capture = false;
            if (e.Button == MouseButtons.Left && btn >= 0)
            {
                Invalidate();
                if (HitButton(e.Location) == btn) RunButton(btn);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture || (press < 0 && !panning)) return;
            press = -1;
            panning = false;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover >= 0) { hover = -1; Invalidate(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            // 高精度触摸板/滚轮单次 delta 可能不足一档：累积余量，凑满一档再缩放
            wheelRemainder += e.Delta;
            int unit = SystemInformation.MouseWheelScrollDelta;
            int steps = wheelRemainder / unit;
            if (steps != 0)
            {
                wheelRemainder -= steps * unit;
                ZoomAt(e.Location, steps);
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (!ImageArea.Contains(e.Location) || HitButton(e.Location) >= 0) return;
            ToggleFit();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Escape: RequestClose(); return true;
                case Keys.Left: Prev(); return true;
                case Keys.Right: Next(); return true;
                case Keys.Add:
                case Keys.Oemplus: ZoomCenter(1); return true;
                case Keys.Subtract:
                case Keys.OemMinus: ZoomCenter(-1); return true;
                case Keys.D0:
                case Keys.NumPad0: ToggleFit(); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            RecomputeFit();
            ClampPan();
            if (externalButton != null)
                externalButton.Bounds = new Rectangle(Math.Max(0, Width - Dpi(112)), Dpi(6), Dpi(96), Dpi(30));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseImage();
                loader.Dispose();
                pdfLoadTimer.Dispose();
                zoomTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        // ===== 绘制 =====

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Bg);

            LayoutChrome();
            DrawCanvas(g);
            DrawTopBar(g);
            DrawPill(g);
            DrawInfoBar(g);
        }

        private void LayoutChrome()
        {
            // 顶栏：仅左侧返回（文件名/序号在底部信息栏）
            backRect = new Rectangle(ChromePad, Dpi(6), Dpi(76), Dpi(30));

            // 底部信息栏：平铺底栏，高度与侧边栏「新建」底栏一致
            int infoTop = Height - InfoBarH;
            infoBarRect = new Rectangle(0, infoTop, Width, InfoBarH);

            // 底部居中悬浮工具条：上一张/缩小/比例/放大/下一张
            int pillW = PillBtnW * 5;
            pillRect = new Rectangle((Width - pillW) / 2, infoTop - CardGap - PillH, pillW, PillH);
            prevRect = new Rectangle(pillRect.X, pillRect.Y, PillBtnW, PillH);
            zoomOutRect = new Rectangle(prevRect.Right, pillRect.Y, PillBtnW, PillH);
            zoomLabelRect = new Rectangle(zoomOutRect.Right, pillRect.Y, PillBtnW, PillH);
            zoomInRect = new Rectangle(zoomLabelRect.Right, pillRect.Y, PillBtnW, PillH);
            nextRect = new Rectangle(zoomInRect.Right, pillRect.Y, PillBtnW, PillH);

            // 画布区与底部卡片共用同一留白间距
            canvasRect = ImageArea;
        }

        /// <summary>画布：黑色圆角卡片 + 柔和投影，图片按圆角裁切绘制；加载失败时居中显示占位文案。</summary>
        private void DrawCanvas(Graphics g)
        {
            if (canvasRect.Width <= 0 || canvasRect.Height <= 0) return;
            Draw.DrawShadow(g, canvasRect, CanvasRadius, 0.6f);
            using (GraphicsPath path = Draw.RoundedPath(canvasRect, CanvasRadius))
            {
                using (SolidBrush b = new SolidBrush(CanvasBg))
                    g.FillPath(b, path);
                if (image == null)
                {
                    using (SolidBrush b = new SolidBrush(TextDim))
                        Draw.DrawStringCenter(g, loadFailed ? failureText : "正在加载…", Theme.BodyFont, b, canvasRect);
                    return;
                }
                GraphicsState st = g.Save();
                g.SetClip(path);
                // 拖动过程中降到双线性插值，大图平移每帧不再做高质量三次采样
                g.InterpolationMode = panning || zooming ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(image, ImageDestRect());
                g.Restore(st);
                // SetClip 的硬裁剪没有抗锯齿；补一圈同色细边，盖住图片四角的阶梯状明暗毛边。
                using (Pen edge = new Pen(CanvasBg, Math.Max(1F, Dpi(1)))) g.DrawPath(edge, path);
            }
            g.InterpolationMode = InterpolationMode.Default;
            g.PixelOffsetMode = PixelOffsetMode.Default;
        }

        private void DrawTopBar(Graphics g)
        {
            // 返回：与设置页、添加页同款的带框按钮
            Draw.DrawBackButton(g, backRect, hover == 5, press == 5, DpiHelper.ForControl(this));
        }

        /// <summary>底部信息栏：平铺底栏 + 顶部分隔线，左侧文件名、右侧当前/总数，与侧边栏底栏同风格。</summary>
        private void DrawInfoBar(Graphics g)
        {
            if (infoBarRect.Width <= 0 || infoBarRect.Height <= 0) return;
            using (Pen p = new Pen(Theme.Separator, 1))
                g.DrawLine(p, Dpi(12), infoBarRect.Y, infoBarRect.Width - Dpi(12), infoBarRect.Y);

            int pad = ChromePad;
            int countW = pdfMode ? Dpi(180) : Dpi(80);
            Rectangle countR = new Rectangle(infoBarRect.Right - pad - countW, infoBarRect.Y,
                countW, infoBarRect.Height);
            Rectangle nameR = new Rectangle(infoBarRect.X + pad, infoBarRect.Y,
                Math.Max(0, countR.Left - Dpi(12) - (infoBarRect.X + pad)), infoBarRect.Height);

            string name = paths.Count > 0 && index < paths.Count ? Path.GetFileName(paths[index]) : string.Empty;
            TextRenderer.DrawText(g, name, Theme.BodyFont, nameR, Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            string count = (index + 1) + " / " + paths.Count;
            if (pdfMode && pdfPages > 0) count = "第 " + (pdfPage + 1) + " / " + pdfPages + " 页 · " + count;
            TextRenderer.DrawText(g, count, Theme.CaptionFont, countR, Theme.TextSecondary,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        private void DrawPill(Graphics g)
        {
            // 深色悬浮底：浅色背景上保持工具按钮的对比度，投影拉开层次
            Draw.DrawShadow(g, pillRect, PillH / 2, 0.8f);
            using (SolidBrush b = new SolidBrush(Theme.TooltipBg))
                Draw.FillRoundedRect(g, b, pillRect, PillH / 2);

            DrawPillBtn(g, prevRect, 0, !CanNavigate);
            DrawPillBtn(g, zoomOutRect, 1, false);
            DrawZoomLabel(g);
            DrawPillBtn(g, zoomInRect, 3, false);
            DrawPillBtn(g, nextRect, 4, !CanNavigate);
        }

        /// <summary>悬浮条图标按钮：chevron 前后切换、± 缩放；single 时前后切换弱化。</summary>
        private void DrawPillBtn(Graphics g, Rectangle r, int id, bool dim)
        {
            DrawPillButtonBg(g, id, r);
            Color c = dim ? Color.FromArgb(90, 255, 255, 255) : TextWhite;
            GraphicsState state = g.Save();
            g.TranslateTransform(r.X + r.Width / 2F, r.Y + r.Height / 2F);
            float scale = DpiHelper.ForControl(this) / 96F;
            g.ScaleTransform(scale, scale);
            const float cx = 0, cy = 0;
            using (Pen pen = new Pen(c, 1.8F))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                switch (id)
                {
                    case 0:   // ‹
                        g.DrawLine(pen, cx + 3, cy - 6, cx - 3, cy);
                        g.DrawLine(pen, cx - 3, cy, cx + 3, cy + 6);
                        break;
                    case 1:   // −
                        g.DrawLine(pen, cx - 5, cy, cx + 5, cy);
                        break;
                    case 3:   // ＋
                        g.DrawLine(pen, cx - 5, cy, cx + 5, cy);
                        g.DrawLine(pen, cx, cy - 5, cx, cy + 5);
                        break;
                    case 4:   // ›
                        g.DrawLine(pen, cx - 3, cy - 6, cx + 3, cy);
                        g.DrawLine(pen, cx + 3, cy, cx - 3, cy + 6);
                        break;
                }
            }
            g.Restore(state);
        }

        /// <summary>当前缩放比例文本，点击在「适应窗口/实际大小」间切换。</summary>
        private void DrawZoomLabel(Graphics g)
        {
            DrawPillButtonBg(g, 2, zoomLabelRect);
            string text = Math.Round(DisplayScale * 100F) + "%";
            TextRenderer.DrawText(g, text, Theme.CaptionFont, zoomLabelRect, TextWhite,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        /// <summary>浅色顶栏按钮悬停/按下底色：叠加黑色透明度，无描边（与侧边栏悬停一致）。</summary>
        private void DrawButtonBg(Graphics g, int id, Rectangle r)
        {
            if (press != id && hover != id) return;
            Color fill = press == id ? Color.FromArgb(26, 0, 0, 0) : Color.FromArgb(12, 0, 0, 0);
            using (SolidBrush b = new SolidBrush(fill))
                Draw.FillRoundedRect(g, b, r, 6);
        }

        /// <summary>深色悬浮条按钮悬停/按下底色：叠加白色透明度，无描边。</summary>
        private void DrawPillButtonBg(Graphics g, int id, Rectangle r)
        {
            if (press != id && hover != id) return;
            Color fill = press == id ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(34, 255, 255, 255);
            using (SolidBrush b = new SolidBrush(fill))
                Draw.FillRoundedRect(g, b, r, Dpi(10));
        }
    }
}
