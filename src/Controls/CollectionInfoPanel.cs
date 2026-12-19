using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows.Forms;
using AppManager;

namespace AppManager.Controls
{
    /// <summary>
    /// 集合信息页：选中集合后替换列表区域展示，包含封面、名称、简介、数量与「进入 / 编辑」按钮。
    /// 单击集合停在此页，点「进入」或双击集合（侧边栏）后切换为集合内容网格；
    /// 点「编辑」或新建集合时在本页切换为编辑页（位置/名称/简介/封面，见 CollectionInfoPanel.Edit.cs），
    /// 封面可从集合内图片选择，也支持粘贴剪贴板图片或从文件选择，不弹对话框。
    /// </summary>
    public partial class CollectionInfoPanel : Control
    {
        private string parent = string.Empty;
        private string name = string.Empty;
        private string description = string.Empty;
        private string coverPath = string.Empty;
        private int count;
        private int childFolderCount;
        private Bitmap cover;               // 大封面位图，所有权归本控件
        private float coverFocusX = 0.5F;   // 当前封面的取景焦点（0~1，居中为 0.5）
        private float coverFocusY = 0.5F;
        private Bitmap editPreview;         // 编辑态封面预览（集合内图片/文件选择的整图，可拖动取景）
        private bool editPreviewCleared;    // 预览为空时按占位绘制（表示「恢复自动且无可用封面」）
        private Bitmap editPasted;          // 粘贴的剪贴板图片（保存时交由主窗体落盘）
        private bool editing;
        private string editCoverPath = string.Empty;
        private float editFocusX = 0.5F;    // 编辑态取景焦点（拖动调整，保存后持久化）
        private float editFocusY = 0.5F;

        // 封面拖动取景
        private bool coverDragging;
        private Point coverDragStart;
        private float coverDragFocusX;
        private float coverDragFocusY;

        // 集合内图片缩略图（编辑态分页选择；按原下标异步加载）
        private readonly List<string> memberPaths = new List<string>();
        private readonly Dictionary<int, Bitmap> memberThumbs = new Dictionary<int, Bitmap>();
        private bool thumbLoading;
        private volatile int thumbGen;
        private volatile int thumbFinishedGen = -1;   // 最后一个后台线程结束时写入本代编号，不依赖回界面线程的通知送达

        /// <summary>当前这一代缩略图仍在加载：结束通知因句柄不在而丢失时，不会一直显示“加载中”、也不会挡住下次加载。</summary>
        private bool ThumbsLoading { get { return thumbLoading && thumbFinishedGen != thumbGen; } }
        private int thumbPage;
        private int thumbHover = -1;
        private int thumbPress = -1;

        // 编辑态输入控件（按需创建，隐藏时不占位）
        private Panel namePanel;
        private Panel descPanel;
        private TextBox nameBox;
        private TextBox descBox;
        private TextBox editFocusTarget;
        private int editFocusSelectionStart;
        private int editFocusSelectionLength;

        // 布局缓存：命中测试与绘制共用
        private Rectangle coverRect;
        private Rectangle btnEnterRect;
        private Rectangle btnEditRect;
        private Rectangle btnPrevPageRect;
        private Rectangle btnNextPageRect;
        private Rectangle nameDisplayRect;
        private Rectangle descDisplayRect;
        private Rectangle metaDisplayRect;
        // 编辑页：集合内图片选择区
        private bool pickerVisible;
        private int pickerCaptionY;
        private int thumbsY;
        private int thumbStartX;
        private int thumbAreaWidth;
        private int thumbCols;
        private int thumbRows;
        private int thumbPerPage;
        // 1 进入 2 编辑 3 从文件 4 恢复自动 5 保存/创建 6 取消 7 创建并继续 8 粘贴 9 位置 10 上页 11 下页 12 返回
        private int hoverBtn = -1;
        private int pressBtn = -1;
        private bool layoutDirty = true;     // 布局缓存失效标记：仅在尺寸/状态变化时重算
        private int layoutDpi;
        private readonly PreviewLoader<Bitmap> coverLoader;
        private bool coverPending;   // 仅用户换图时拦截提交，初次预览不影响保存

        private int BtnH { get { return Dpi(36); } }
        internal const int DisplayCoverWidth = 560;   // 200% 下的展示上限，取景与缓存均为 8:5
        private int ThumbSize { get { return Dpi(Height < Dpi(480) ? 56 : 72); } }
        private int ThumbGap { get { return Dpi(10); } }
        private const int MaxMemberThumbs = 60;
        private const int CoverSourceMax = 1200;   // 编辑态取景原图的长边上限（足够大图预览，控制内存占用）

        private int Dpi(int value)
        {
            return DpiHelper.Scale(value, DpiHelper.ForControl(this));
        }

        /// <summary>点击「进入」：由主窗体切换到集合内容。</summary>
        public event Action EnterRequested;
        /// <summary>展示态点「编辑」：由主窗体带上集合所在位置后进入编辑页。</summary>
        public event Action EditRequested;
        /// <summary>编辑页点「保存 / 创建」：整页内容交给主窗体校验并落盘。</summary>
        public event Action<CollectionEditDraft> EditSaveRequested;
        /// <summary>点「从文件选择…」：由主窗体选择图片并回传路径。</summary>
        public event Action CoverPickRequested;
        /// <summary>点「恢复自动」：由主窗体按成员缩略图重新生成预览。</summary>
        public event Action CoverAutoRequested;

        public CollectionInfoPanel()
        {
            coverLoader = new PreviewLoader<Bitmap>(this);
            HandleDestroyed += delegate
            {
                if (coverPending && !Disposing && !IsDisposed) ShowEditNotice("封面读取中断，请重新选择。", true);
                coverPending = false;
            };
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Background;
            Visible = false;
        }

        /// <summary>是否处于页内编辑态（主窗体据此跳过后台刷新覆盖表单）。</summary>
        public bool IsEditing { get { return editing; } }

        /// <summary>编辑态下焦点是否在名称/简介输入框（用于区分 Ctrl+V 粘贴文字与粘贴封面）。</summary>
        public bool IsTextInputFocused
        {
            get
            {
                return editing
                    && ((nameBox != null && nameBox.Focused) || (descBox != null && descBox.Focused));
            }
        }

        /// <summary>注入集合信息；旧封面与成员缩略图由本控件释放。</summary>
        public void SetInfo(string parentCategory, string collectionName, string desc, int itemCount,
            string collectionCoverPath, float focusX, float focusY, Bitmap coverBmp, List<string> memberImages)
        {
            SetInfo(parentCategory, collectionName, desc, itemCount, 0, collectionCoverPath,
                focusX, focusY, coverBmp, memberImages);
        }

        /// <summary>注入集合信息、直接成员数与直接子集合数；旧封面与成员缩略图由本控件释放。</summary>
        public void SetInfo(string parentCategory, string collectionName, string desc, int itemCount,
            int childFolders, string collectionCoverPath, float focusX, float focusY, Bitmap coverBmp,
            List<string> memberImages)
        {
            EndEdit();
            if (cover != null) { cover.Dispose(); cover = null; }
            thumbGen++;              // 使在途加载结果失效
            thumbLoading = false;
            DisposeMemberThumbs();
            parent = parentCategory ?? string.Empty;
            name = collectionName ?? string.Empty;
            description = desc ?? string.Empty;
            coverPath = collectionCoverPath ?? string.Empty;
            coverFocusX = ClampFocus(focusX);
            coverFocusY = ClampFocus(focusY);
            count = itemCount;
            childFolderCount = Math.Max(0, childFolders);
            cover = coverBmp;
            memberPaths.Clear();
            if (memberImages != null)
            {
                for (int i = 0; i < memberImages.Count && i < MaxMemberThumbs; i++)
                    if (!string.IsNullOrEmpty(memberImages[i])) memberPaths.Add(memberImages[i]);
            }
            thumbPage = 0;
            layoutDirty = true;
            Invalidate();
        }

        /// <summary>清空信息并释放封面与缩略图。</summary>
        public void Clear()
        {
            EndEdit();
            if (cover != null) { cover.Dispose(); cover = null; }
            thumbGen++;
            thumbLoading = false;
            DisposeMemberThumbs();
            parent = string.Empty;
            name = string.Empty;
            description = string.Empty;
            coverPath = string.Empty;
            count = 0;
            childFolderCount = 0;
            memberPaths.Clear();
            layoutDirty = true;
        }

        // ===== 页内编辑 =====

        /// <summary>退出编辑页（编辑或新建）并丢弃未保存的内容、封面预览和粘贴图片。</summary>
        public void EndEdit()
        {
            editing = false;
            ResetEditorState();
            editCoverPath = string.Empty;
            coverLoader.Clear();
            coverPending = false;
            DisposeEditPreview();
            if (editPasted != null) { editPasted.Dispose(); editPasted = null; }
            editFocusX = 0.5F;
            editFocusY = 0.5F;
            editFocusTarget = null;
            editFocusSelectionStart = 0;
            editFocusSelectionLength = 0;
            coverDragging = false;
            layoutDirty = true;
            if (namePanel != null) namePanel.Visible = false;
            if (descPanel != null) descPanel.Visible = false;
            if (thumbLoading)
            {
                thumbGen++;          // 取消在途加载（已解码的缩略图保留，下次编辑直接复用）
                thumbLoading = false;
            }
            thumbPage = 0;
            thumbHover = -1;
            thumbPress = -1;
            hoverBtn = -1;
            pressBtn = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }

        /// <summary>
        /// 设置编辑态封面（集合内图片或从文件选择）：取景焦点回到居中，
        /// 整图在后台载入（到位前保留当前预览），避免点击缩略图时 UI 线程同步解码大图卡顿。
        /// coverPath 为空表示「恢复自动」。
        /// </summary>
        public void SetEditCoverPath(string coverPath, string imagePath)
        {
            if (!editing) return;
            if (string.IsNullOrEmpty(imagePath)) ReplaceCoverPreview(null, string.Empty);
            else StartPreviewLoad(imagePath, coverPath ?? string.Empty);
        }

        /// <summary>用户换图成功时才更新路径与焦点。初次进入编辑页时只加载原图，保留已有取景。</summary>
        private void StartPreviewLoad(string path, string candidate = null)
        {
            coverPending = candidate != null;
            if (coverPending) ShowEditNotice("正在读取封面，请稍候。", false);
            coverLoader.Load(token => Icons.LoadCoverSource(path, CoverSourceMax), delegate(Bitmap bmp, Exception error)
            {
                coverPending = false;
                if (error != null) Paths.LogError(error);
                if (bmp == null)
                {
                    if (candidate != null) ShowEditNotice("图片无法读取，已保留原封面，请重新选择。", true);
                    return;
                }
                if (candidate != null) ReplaceCoverPreview(bmp, candidate);
                else
                {
                    DisposeEditPreview();
                    editPreview = bmp;
                    Invalidate();
                }
            });
        }

        /// <summary>设置编辑态封面预览位图（无可用图片成员时的版式化封面）；所有权移交本控件。</summary>
        public void SetEditCoverBitmap(string coverPath, Bitmap bmp)
        {
            if (!editing)
            {
                if (bmp != null) bmp.Dispose();
                return;
            }
            ReplaceCoverPreview(bmp, coverPath);
        }

        /// <summary>统一替换编辑态封面预览：清掉旧预览/粘贴图，取景焦点重置为居中。</summary>
        private void ReplaceCoverPreview(Bitmap bmp, string coverPath)
        {
            coverLoader.Clear();
            coverPending = false;
            notice = null;
            if (editPasted != null) { editPasted.Dispose(); editPasted = null; }
            DisposeEditPreview();
            editPreview = bmp;
            editPreviewCleared = bmp == null;
            editCoverPath = coverPath ?? string.Empty;
            editFocusX = 0.5F;
            editFocusY = 0.5F;
            Invalidate();
        }

        /// <summary>
        /// 粘贴剪贴板内容作为封面：优先取图片位图，其次取剪贴板中的图片文件路径。
        /// 图片位图在保存时由主窗体写入受管封面目录。
        /// </summary>
        public void PasteCover()
        {
            if (!editing) return;
            try
            {
                if (Clipboard.ContainsImage())
                {
                    using (Image img = Clipboard.GetImage())
                    {
                        if (img != null)
                        {
                            SetPastedCover(new Bitmap(img));   // 复制一份，剪贴板对象随 using 释放
                            return;
                        }
                    }
                }
                string path = ClipboardImagePath();
                if (!string.IsNullOrEmpty(path))
                {
                    SelectCoverPath(path);
                    return;
                }
                MessageDialog.Show(FindForm(), "剪贴板中没有可用的图片。\r\n可复制图片文件或图片内容后再试。",
                    "粘贴封面", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch
            {
                MessageDialog.Show(FindForm(), "读取剪贴板失败，请稍后重试。", "粘贴封面",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static string ClipboardImagePath()
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    StringCollection files = Clipboard.GetFileDropList();
                    for (int i = 0; i < files.Count; i++)
                    {
                        string p = files[i];
                        if (!string.IsNullOrEmpty(p) && MediaRules.IsImage(p) && System.IO.File.Exists(p))
                            return p;
                    }
                }
                if (Clipboard.ContainsText())
                {
                    string t = (Clipboard.GetText() ?? string.Empty).Trim().Trim('"');
                    if (t.Length > 0 && MediaRules.IsImage(t) && System.IO.File.Exists(t)) return t;
                }
            }
            catch { }
            return null;
        }

        /// <summary>采纳粘贴的位图：限制长边尺寸，避免超大截图长期占用内存与磁盘。</summary>
        private void SetPastedCover(Bitmap bmp)
        {
            Bitmap normalized = NormalizePasted(bmp);
            ReplaceCoverPreview(null, string.Empty);
            editPasted = normalized;
            editPreviewCleared = false;
        }

        /// <summary>把粘贴图片的长边限制在 1600 像素内（缩放失败时保留原图）。</summary>
        private static Bitmap NormalizePasted(Bitmap src)
        {
            if (src == null) return null;
            try
            {
                const int max = 1600;
                int w = src.Width, h = src.Height;
                if (w <= max && h <= max) return src;
                double scale = (double)max / Math.Max(w, h);
                int dw = Math.Max(1, (int)Math.Round(w * scale));
                int dh = Math.Max(1, (int)Math.Round(h * scale));
                Bitmap dst = new Bitmap(dw, dh, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(dst))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(0, 0, dw, dh));
                }
                src.Dispose();
                return dst;
            }
            catch { return src; }
        }

        private void DisposeEditPreview()
        {
            if (editPreview != null) { editPreview.Dispose(); editPreview = null; }
            editPreviewCleared = false;
        }

        private void DisposeMemberThumbs()
        {
            foreach (Bitmap b in memberThumbs.Values)
                if (b != null) b.Dispose();
            memberThumbs.Clear();
        }

        /// <summary>
        /// 异步并行加载集合内图片缩略图：优先保证首页可见，解码完成一张立即局部刷新一张，
        /// 避免阻塞 UI 线程与整页重绘造成的卡顿；结果按原下标写入字典，过期/取消的结果自动释放。
        /// </summary>
        private void StartThumbLoad()
        {
            if (ThumbsLoading || memberPaths.Count == 0) return;
            int total = Math.Min(memberPaths.Count, MaxMemberThumbs);
            // 已加载过的下标直接跳过（重复进入编辑页不重复解码）
            bool[] done = new bool[total];
            int missing = 0;
            for (int i = 0; i < total; i++)
            {
                done[i] = memberThumbs.ContainsKey(i);
                if (!done[i]) missing++;
            }
            if (missing == 0) return;

            int gen = ++thumbGen;
            int thumbPixels = Dpi(72);   // 同一份缩略图也要供窗口放大后的常规布局使用
            List<string> paths = new List<string>(memberPaths);
            thumbLoading = true;
            Invalidate();

            int cursor = -1;
            int active = Math.Min(3, Math.Max(1, Environment.ProcessorCount / 2));
            int workers = active;
            int queued = 0;
            try
            {
                for (int w = 0; w < workers; w++)
                {
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try
                        {
                            while (true)
                            {
                                int idx = Interlocked.Increment(ref cursor);
                                if (idx >= total || gen != thumbGen) break;
                                if (done[idx]) continue;
                                Bitmap b = null;
                                try { b = Icons.LoadCoverThumb(paths[idx], thumbPixels, thumbPixels); }
                                catch { }
                                if (gen != thumbGen) { if (b != null) b.Dispose(); break; }
                                if (b != null) PostThumbLoaded(gen, idx, b);
                            }
                        }
                        finally
                        {
                            if (Interlocked.Decrement(ref active) == 0) { thumbFinishedGen = gen; PostThumbLoadDone(gen); }
                        }
                    });
                    queued++;
                }
            }
            catch
            {
                // 线程池拒绝排队时，未启动的 worker 不会执行 finally：预扣计数，避免一直显示“加载中”
                if (queued < workers && Interlocked.Add(ref active, -(workers - queued)) == 0)
                { thumbFinishedGen = gen; PostThumbLoadDone(gen); }
            }
        }

        /// <summary>单张缩略图就绪：只重绘该缩略图所在区域（不在当前页则留待翻页时绘制）。</summary>
        private void PostThumbLoaded(int gen, int index, Bitmap bmp)
        {
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (IsDisposed || Disposing || gen != thumbGen) { bmp.Dispose(); return; }
                    Bitmap old;
                    if (memberThumbs.TryGetValue(index, out old) && old != null) old.Dispose();
                    memberThumbs[index] = bmp;
                    Rectangle r = ThumbRectFor(index);
                    if (r.Width > 0 && r.Height > 0) Invalidate(r);
                });
            }
            catch { bmp.Dispose(); }
        }

        /// <summary>全部加载完成：结束「加载中」提示。</summary>
        private void PostThumbLoadDone(int gen)
        {
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (IsDisposed || Disposing || gen != thumbGen) return;
                    thumbLoading = false;
                    Invalidate();
                });
            }
            catch { }
        }

        private void EnsureEditFields()
        {
            if (namePanel != null) return;
            namePanel = MakeFieldPanel(delegate { return NameFieldInvalid; });
            nameBox = new TextBox();
            nameBox.BorderStyle = BorderStyle.None;
            nameBox.Font = Theme.BodyFont;
            nameBox.ForeColor = Theme.TextPrimary;
            nameBox.BackColor = Theme.SearchBg;
            nameBox.AccessibleName = "集合名称";
            nameBox.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                Submit(e.Control);   // Enter 保存 / 创建；Ctrl+Enter 创建后接着建下一个
            };
            nameBox.GotFocus += delegate { nameBox.BackColor = Color.White; namePanel.Invalidate(); };
            nameBox.Leave += delegate { RememberEditSelection(nameBox); };
            nameBox.LostFocus += delegate { nameBox.BackColor = Theme.SearchBg; namePanel.Invalidate(); };
            nameBox.TextChanged += delegate { if (editing) OnDraftChanged(); };   // 边输入边校验
            namePanel.Controls.Add(nameBox);

            descPanel = MakeFieldPanel(null);
            descBox = new TextBox();
            descBox.Multiline = true;
            descBox.BorderStyle = BorderStyle.None;
            InputDialog.ScrollBarsWhenNeeded(descBox);
            descBox.Font = Theme.BodyFont;
            descBox.ForeColor = Theme.TextPrimary;
            descBox.BackColor = Theme.SearchBg;
            descBox.AccessibleName = "集合简介";
            descBox.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter || !e.Control) return;   // 简介里 Enter 是换行
                e.SuppressKeyPress = true;
                Submit(true);
            };
            descBox.GotFocus += delegate { descBox.BackColor = Color.White; descPanel.Invalidate(); };
            descBox.Leave += delegate { RememberEditSelection(descBox); };
            descBox.LostFocus += delegate { descBox.BackColor = Theme.SearchBg; descPanel.Invalidate(); };
            descPanel.Controls.Add(descBox);

            namePanel.Visible = false;
            descPanel.Visible = false;
            namePanel.TabIndex = 0;
            descPanel.TabIndex = 1;
            Controls.Add(namePanel);
            Controls.Add(descPanel);
        }

        /// <summary>iOS 风格输入框底（放在白色卡片上）：圆角灰底，聚焦时白底 + 强调色描边；内容有问题时描红边。</summary>
        private static Panel MakeFieldPanel(Func<bool> invalid)
        {
            Panel p = new Panel();
            p.BackColor = Theme.Card;
            // 普通 Panel 改尺寸时只重画新露出的一条，圆角框会留下旧宽度的断口（全屏切换时明显）
            p.Resize += delegate { p.Invalidate(); };
            p.Paint += delegate(object s, PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, p.Width - 1, p.Height - 1);
                bool focused = p.Controls.Count > 0 && p.Controls[0].Focused;
                bool bad = invalid != null && invalid();
                using (SolidBrush b = new SolidBrush(focused ? Color.White : Theme.SearchBg))
                    Draw.FillRoundedRect(g, b, r, DpiHelper.Scale(Theme.RadiusControl, DpiHelper.ForControl(p)));
                if (focused || bad)
                {
                    using (Pen pen = new Pen(bad ? Theme.DangerText : Theme.Accent, 1.5F))
                        Draw.DrawRoundedRect(g, pen, r, DpiHelper.Scale(Theme.RadiusControl, DpiHelper.ForControl(p)));
                }
            };
            return p;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                coverPending = false;
                coverLoader.Dispose();
                thumbGen++;          // 使在途加载结果失效
                if (cover != null) { cover.Dispose(); cover = null; }
                DisposeEditPreview();
                if (editPasted != null) { editPasted.Dispose(); editPasted = null; }
                DisposeMemberThumbs();
            }
            base.Dispose(disposing);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible && editing) EndEdit();
        }

        // ===== 布局 =====

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            layoutDirty = true;   // 仅标记失效，几何在下次绘制/命中测试时重算
        }

        /// <summary>布局按需计算：仅在尺寸/状态变化后重算，避免每次重绘都重复计算并触发子控件重排。</summary>
        private void EnsureLayout()
        {
            int dpi = DpiHelper.ForControl(this);
            if (!layoutDirty && layoutDpi == dpi) return;
            layoutDpi = dpi;
            layoutDirty = false;
            LayoutChrome();
        }

        /// <summary>
        /// 按当前模式计算几何：展示态左列封面、右列名称/简介，各自在列内居中，按钮行横向中心对齐封面中心；
        /// 编辑页的几何见 LayoutEditor。绘制与命中测试共用。
        /// </summary>
        private void LayoutChrome()
        {
            if (editing)
            {
                LayoutEditor();
                return;
            }
            int avail = Math.Min(Dpi(760), Math.Max(Dpi(400), Width - Dpi(96)));
            avail = Math.Min(avail, Math.Max(0, Width - Dpi(24)));
            int gx = (Width - avail) / 2;
            int leftW = avail / 2;
            // 先留出操作行和阴影，再按剩余宽高等比缩小封面，避免二次裁掉用户选好的取景。
            int availableH = Math.Max(0, Height - BtnH - 2 * Dpi(6));
            int gapY = Math.Min(Dpi(24), Math.Max(Dpi(8), availableH - Dpi(124)));
            int rowLimit = Math.Max(0, availableH - gapY);
            int coverW = Math.Min(Math.Min(Dpi(280), DisplayCoverWidth), Math.Max(0, leftW - Dpi(32)));
            coverW = Math.Min(coverW, rowLimit * 8 / 5);
            int coverX = gx + (leftW - coverW) / 2;
            int inset = Math.Min(Dpi(24), Math.Max(0, (avail - leftW - Dpi(150)) / 2));
            int textColumnX = gx + leftW + inset;
            int textColumnW = avail - leftW - inset * 2;
            pickerVisible = false;
            coverDragging = false;

            int dCoverH = (int)Math.Round(coverW * 5.0 / 8.0);
            int textH = Math.Min(rowLimit, Dpi(124));
            int displayRowH = Math.Max(dCoverH, textH);
            int dTotal = displayRowH + gapY + BtnH;
            int dy = Math.Max(0, (Height - dTotal) / 2);
            coverRect = new Rectangle(coverX, dy + (displayRowH - dCoverH) / 2, coverW, dCoverH);

            int textY = dy + (displayRowH - textH) / 2;
            int nameH = Math.Min(textH, Dpi(30));
            int metaH = textH >= nameH + Dpi(26) ? Dpi(20) : 0;
            int metaY = textY + textH - metaH;
            int descY = Math.Min(metaY, textY + Dpi(38));
            nameDisplayRect = new Rectangle(textColumnX, textY, textColumnW, nameH);
            descDisplayRect = new Rectangle(textColumnX, descY, textColumnW, Math.Max(0, metaY - descY - Dpi(6)));
            metaDisplayRect = new Rectangle(textColumnX, metaY, textColumnW, metaH);

            int gap = Dpi(10), padding = Dpi(8);
            int btnW = Math.Min(Dpi(104) + gap + Dpi(88), Math.Max(gap, Width - 2 * padding));
            int enterW = Math.Min(Dpi(104), (btnW - gap + Dpi(16)) / 2);
            int bx = Math.Max(padding, Math.Min(coverRect.X + (coverRect.Width - btnW) / 2, Width - padding - btnW));
            int btnY2 = Math.Max(0, Math.Min(Height - BtnH, dy + displayRowH + gapY));
            btnEnterRect = new Rectangle(bx, btnY2, enterW, BtnH);
            btnEditRect = new Rectangle(btnEnterRect.Right + gap, btnY2, Math.Max(0, btnW - gap - enterW), BtnH);
        }

        // ===== 集合图片分页选择 =====

        /// <summary>总页数（无图片时按 1 页处理，便于布局稳定）。</summary>
        private int ThumbPageCount()
        {
            if (memberPaths.Count == 0 || thumbPerPage <= 0) return 1;
            return (memberPaths.Count + thumbPerPage - 1) / thumbPerPage;
        }

        /// <summary>翻页：越界自动夹紧，翻页后清空缩略图悬停。</summary>
        private void ChangeThumbPage(int delta)
        {
            int pages = ThumbPageCount();
            int p = thumbPage + delta;
            if (p < 0) p = 0;
            if (p > pages - 1) p = pages - 1;
            if (p == thumbPage) return;
            thumbPage = p;
            thumbHover = -1;
            Invalidate();
        }

        /// <summary>选择集合内某张图片作为封面。</summary>
        private void SelectMemberCover(int index)
        {
            if (index < 0 || index >= memberPaths.Count) return;
            SelectCoverPath(memberPaths[index]);
        }

        private void SelectCoverPath(string path)
        {
            SetEditCoverPath(path, path);
        }

        // ===== 绘制 =====

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Background);
            if (name.Length == 0 && !editing) return;

            EnsureLayout();
            if (editing)
            {
                PaintEditor(g);
                return;
            }

            if (coverRect.Width > 0 && coverRect.Height > 0)
            using (GraphicsPath cp = Draw.RoundedPath(coverRect, Dpi(Theme.RadiusCard)))
            {
                Draw.DrawShadow(g, coverRect, Dpi(Theme.RadiusCard), 0.25f, layoutDpi);
                using (SolidBrush bg = new SolidBrush(Theme.Card))
                    g.FillPath(bg, cp);
                GraphicsState st = g.Save();
                g.SetClip(cp, CombineMode.Intersect);
                if (cover != null) DrawCoverFilled(g, cover, coverRect);
                else PaintCoverPlaceholder(g, coverRect);
                g.Restore(st);
            }

            // 封面在左、文字在右，两侧各自在列内居中
            if (nameDisplayRect.Height > 0)
            using (SolidBrush nb = new SolidBrush(Theme.TextPrimary))
                Draw.DrawStringCenter(g, name, Theme.PageTitleFont, nb, nameDisplayRect);

            string desc = description.Length == 0 ? "暂无简介" : description;
            if (descDisplayRect.Height >= Dpi(20))
                TextRenderer.DrawText(g, desc, Theme.BodyFont, descDisplayRect, Theme.TextSecondary,
                    TextFormatFlags.WordBreak | TextFormatFlags.HorizontalCenter | TextFormatFlags.Top
                    | TextFormatFlags.EndEllipsis);

            string meta = (parent.Length == 0 ? string.Empty : parent + " · ") + count + " 项资源 · "
                + childFolderCount + " 个子集合";
            if (metaDisplayRect.Height > 0)
            using (SolidBrush sb = new SolidBrush(Theme.TextSecondary))
                Draw.DrawStringCenter(g, meta, Theme.CaptionFont, sb, metaDisplayRect);

            DrawButton(g, btnEnterRect, "进入", true, 1, true);
            DrawButton(g, btnEditRect, "编辑", false, 2, true);
        }

        /// <summary>集合图片分页选择：标题 + 翻页 + 多行缩略图（只在有可选图片时由编辑页绘制）。</summary>
        private void PaintMemberPicker(Graphics g)
        {
            int perPage = thumbPerPage;
            int pages = ThumbPageCount();
            bool pageLoading = ThumbsLoading && CurrentPageMissing();
            int captionWidth = pages > 1 ? btnPrevPageRect.Left - thumbStartX : thumbAreaWidth;
            string caption = captionWidth < Dpi(68) ? "图片" : (creating ? "待添加图片" : "集合图片");
            if (pageLoading && captionWidth >= Dpi(140)) caption += " · 加载中…";
            PaintCaption(g, caption, new Rectangle(thumbStartX, pickerCaptionY, captionWidth, Dpi(20)));
            if (pages > 1)
            {
                PaintPageArrow(g, btnPrevPageRect, false, thumbPage > 0);
                PaintPageArrow(g, btnNextPageRect, true, thumbPage < pages - 1);
                using (SolidBrush pb = new SolidBrush(Theme.TextSecondary))
                    Draw.DrawStringCenter(g, (thumbPage + 1) + "/" + pages, Theme.CaptionFont, pb,
                        new Rectangle(btnPrevPageRect.Right, pickerCaptionY,
                            btnNextPageRect.Left - btnPrevPageRect.Right, btnPrevPageRect.Height));
            }

            int start = thumbPage * perPage;
            for (int i = 0; i < perPage; i++)
            {
                int idx = start + i;
                if (idx >= memberPaths.Count) break;
                Rectangle r = ThumbRectFor(idx);
                if (r.Width <= 0 || r.Height <= 0) continue;
                using (GraphicsPath cp = Draw.RoundedPath(r, Dpi(Theme.RadiusControl)))
                {
                    using (SolidBrush bg = new SolidBrush(Theme.SearchBg))
                        g.FillPath(bg, cp);
                    GraphicsState ts = g.Save();
                    g.SetClip(cp);
                    Bitmap thumb;
                    if (memberThumbs.TryGetValue(idx, out thumb) && thumb != null)
                        g.DrawImage(thumb, r);
                    else
                    {
                        // 缩略图仍在异步加载或解码失败：浅灰占位，不阻塞界面
                        using (SolidBrush ph = new SolidBrush(Theme.ChipBg))
                            g.FillRectangle(ph, r);
                    }
                    g.Restore(ts);

                    if (IsSelectedThumb(idx))
                    {
                        using (Pen pen = new Pen(Theme.Accent, Dpi(24) / 10F))
                            g.DrawPath(pen, cp);
                    }
                    else if (idx == thumbHover)
                    {
                        using (Pen pen = new Pen(Theme.Separator, 1F))
                            g.DrawPath(pen, cp);
                    }
                }
                if (IsSelectedThumb(idx)) PaintThumbBadge(g, r);
            }
        }

        /// <summary>翻页箭头：左右朝向的小箭头，禁用时弱化。</summary>
        private static void PaintPageArrow(Graphics g, Rectangle r, bool right, bool enabled)
        {
            if (r.Width <= 0) return;
            Color c = enabled ? Theme.Accent : Theme.Separator;
            float cx = r.X + r.Width / 2F, cy = r.Y + r.Height / 2F;
            using (Pen p = new Pen(c, 1.8F))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                if (right)
                {
                    g.DrawLine(p, cx - 3, cy - 5, cx + 2, cy);
                    g.DrawLine(p, cx + 2, cy, cx - 3, cy + 5);
                }
                else
                {
                    g.DrawLine(p, cx + 3, cy - 5, cx - 2, cy);
                    g.DrawLine(p, cx - 2, cy, cx + 3, cy + 5);
                }
            }
        }

        private bool IsSelectedThumb(int index)
        {
            return editPasted == null
                && !string.IsNullOrEmpty(editCoverPath)
                && index >= 0 && index < memberPaths.Count
                && string.Equals(editCoverPath, memberPaths[index], StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>选中缩略图的蓝色对勾角标（iOS 选择态）。</summary>
        private void PaintThumbBadge(Graphics g, Rectangle r)
        {
            Rectangle bd = new Rectangle(r.Right - Dpi(12), r.Y + Dpi(3), Dpi(15), Dpi(15));
            using (SolidBrush b = new SolidBrush(Theme.Accent))
                g.FillEllipse(b, bd);
            float u = bd.Width / 15F;
            using (Pen p = new Pen(Color.White, 1.6F * u))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                int cy = bd.Y + bd.Height / 2;
                g.DrawLine(p, bd.X + 3.5F * u, cy + 0.5F * u, bd.X + 6.5F * u, cy + 3.5F * u);
                g.DrawLine(p, bd.X + 6.5F * u, cy + 3.5F * u, bd.X + 11F * u, cy - 2.5F * u);
            }
        }

        private static void PaintCaption(Graphics g, string text, Rectangle r)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (SolidBrush b = new SolidBrush(Theme.TextPrimary))
                Draw.DrawStringLeft(g, text, Theme.ButtonFont, b, r);
        }

        /// <summary>统一按钮绘制：主按钮强调色实底，次按钮白底细描边 + 正文文字；停用时主按钮变浅、次按钮变灰。</summary>
        private void DrawButton(Graphics g, Rectangle r, string text, bool primary, int id, bool enabled)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            Color fill;
            if (!enabled) fill = Theme.SegmentBg;
            else if (primary)
            {
                fill = pressBtn == id ? Theme.AccentPressed
                    : (hoverBtn == id ? Theme.AccentHover : Theme.Accent);
            }
            else
            {
                fill = pressBtn == id ? Theme.SegmentBg
                    : (hoverBtn == id ? Theme.CardHover : Theme.Card);
            }
            using (SolidBrush b = new SolidBrush(fill))
                Draw.FillRoundedRect(g, b, r, Dpi(Theme.RadiusControl));
            if (!primary)
            {
                using (Pen p = new Pen(Theme.ControlBorder, 1F))
                    Draw.DrawRoundedRect(g, p, r, Dpi(Theme.RadiusControl));
            }
            Color tc = primary ? (enabled ? Color.White : Theme.TextSecondary)
                : (enabled ? Theme.TextPrimary : Theme.TextTertiary);
            using (SolidBrush tb = new SolidBrush(tc))
                Draw.DrawStringCenter(g, text, Theme.ButtonFont, tb, r);
        }

        /// <summary>等比裁剪填满封面（居中裁剪，类似 CSS cover）。</summary>
        private static void DrawCoverFilled(Graphics g, Bitmap bmp, Rectangle dest)
        {
            int bw = bmp.Width, bh = bmp.Height;
            if (bw <= 0 || bh <= 0) return;
            Rectangle src;
            if ((double)bw / bh > (double)dest.Width / dest.Height)
            {
                int w = (int)(bh * dest.Width / (double)dest.Height);
                src = new Rectangle((bw - w) / 2, 0, w, bh);
            }
            else
            {
                int h = (int)(bw * dest.Height / (double)dest.Width);
                src = new Rectangle(0, (bh - h) / 2, bw, h);
            }
            g.DrawImage(bmp, dest, src, GraphicsUnit.Pixel);
        }

        /// <summary>按取景焦点绘制整图（拖拽平移取景）：等比放大到填满目标区域，再按焦点偏移裁剪。</summary>
        private void DrawCoverFocus(Graphics g, Bitmap bmp, Rectangle dest)
        {
            if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0) return;
            double scale = Math.Max((double)dest.Width / bmp.Width, (double)dest.Height / bmp.Height);
            int dw = Math.Max(dest.Width, (int)Math.Round(bmp.Width * scale));
            int dh = Math.Max(dest.Height, (int)Math.Round(bmp.Height * scale));
            int ox = dw - dest.Width;
            int oy = dh - dest.Height;
            int x = dest.X - (int)Math.Round(ox * ClampFocus(editFocusX));
            int y = dest.Y - (int)Math.Round(oy * ClampFocus(editFocusY));
            g.DrawImage(bmp, new Rectangle(x, y, dw, dh));
        }

        /// <summary>取景焦点夹紧到 0~1（NaN 回退居中）。</summary>
        private static float ClampFocus(float v)
        {
            if (float.IsNaN(v)) return 0.5F;
            if (v < 0F) return 0F;
            if (v > 1F) return 1F;
            return v;
        }

        /// <summary>无封面占位：浅灰底 + 简约风景图形（按封面区尺寸版式化）。</summary>
        private void PaintCoverPlaceholder(Graphics g, Rectangle r)
        {
            using (SolidBrush bg = new SolidBrush(Theme.ChipBg))
                g.FillRectangle(bg, r);
            using (Pen p = new Pen(Theme.TextTertiary, Dpi(18) / 10F))
            {
                int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
                g.DrawEllipse(p, cx - Dpi(16), cy - Dpi(18), Dpi(10), Dpi(10));
                using (GraphicsPath m = new GraphicsPath())
                {
                    m.AddLine(cx - Dpi(34), cy + Dpi(22), cx - Dpi(10), cy - Dpi(8));
                    m.AddLine(cx - Dpi(10), cy - Dpi(8), cx + Dpi(2), cy + Dpi(6));
                    m.AddLine(cx + Dpi(2), cy + Dpi(6), cx + Dpi(10), cy - Dpi(6));
                    m.AddLine(cx + Dpi(10), cy - Dpi(6), cx + Dpi(34), cy + Dpi(22));
                    g.DrawPath(p, m);
                }
            }
        }

        // ===== 交互 =====

        /// <summary>命中按钮编号（见 hoverBtn 的编号说明）；编辑页的按钮由 HitEditButton 判断。</summary>
        private int HitButton(Point p)
        {
            if (editing) return HitEditButton(p);
            if (btnEnterRect.Contains(p)) return 1;
            if (btnEditRect.Contains(p)) return 2;
            return -1;
        }

        /// <summary>当前页是否还有未就绪的缩略图（用于「加载中」提示，避免已可用的页面一直提示加载）。</summary>
        private bool CurrentPageMissing()
        {
            if (memberPaths.Count == 0 || thumbPerPage <= 0) return false;
            int start2 = thumbPage * thumbPerPage;
            int end = Math.Min(start2 + thumbPerPage, memberPaths.Count);
            for (int i = start2; i < end; i++)
                if (!memberThumbs.ContainsKey(i)) return true;
            return false;
        }

        /// <summary>当前页内缩略图下标对应的绘制矩形；不在当前页返回 Empty。</summary>
        private Rectangle ThumbRectFor(int index)
        {
            if (!pickerVisible || thumbPerPage <= 0 || thumbCols <= 0) return Rectangle.Empty;
            int i = index - thumbPage * thumbPerPage;
            if (i < 0 || i >= thumbPerPage) return Rectangle.Empty;
            return new Rectangle(thumbStartX + (i % thumbCols) * (ThumbSize + thumbGapX),
                thumbsY + (i / thumbCols) * (ThumbSize + ThumbGap), ThumbSize, ThumbSize);
        }

        /// <summary>按坐标命中当前页的缩略图下标（多行多列）；未命中返回 -1。</summary>
        private int ThumbIndexAt(Point p)
        {
            if (!editing || !pickerVisible || memberPaths.Count == 0 || thumbCols <= 0) return -1;
            if (p.Y < thumbsY) return -1;
            int dy = p.Y - thumbsY;
            int row = dy / (ThumbSize + ThumbGap);
            if (row < 0 || row >= thumbRows) return -1;
            if (dy - row * (ThumbSize + ThumbGap) >= ThumbSize) return -1;
            int x = p.X - thumbStartX;
            if (x < 0) return -1;
            int col = x / (ThumbSize + thumbGapX);
            if (col < 0 || col >= thumbCols) return -1;
            if (x - col * (ThumbSize + thumbGapX) >= ThumbSize) return -1;
            int idx = thumbPage * thumbPerPage + row * thumbCols + col;
            return idx < memberPaths.Count ? idx : -1;
        }

        /// <summary>编辑态可拖动取景的整图（粘贴图优先，其次所选/自动封面原图）。</summary>
        private Bitmap CoverPreviewSource
        {
            get { return editPasted != null ? editPasted : editPreview; }
        }

        /// <summary>当前预览图相对封面区的可移动余量（0 表示该方向无可拖空间）。</summary>
        private Point CoverOverflow()
        {
            Bitmap bmp = CoverPreviewSource;
            if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0
                || coverRect.Width <= 0 || coverRect.Height <= 0) return Point.Empty;
            double scale = Math.Max((double)coverRect.Width / bmp.Width, (double)coverRect.Height / bmp.Height);
            return new Point(
                Math.Max(0, (int)Math.Round(bmp.Width * scale) - coverRect.Width),
                Math.Max(0, (int)Math.Round(bmp.Height * scale) - coverRect.Height));
        }

        /// <summary>是否可拖动封面取景：编辑态有整图且至少一个方向存在可移动余量。</summary>
        private bool CanPanCover
        {
            get
            {
                if (!editing || coverPending) return false;
                Point ov = CoverOverflow();
                return ov.X > 0 || ov.Y > 0;
            }
        }

        /// <summary>拖动封面调整取景：按像素位移换算焦点（向右拖显示左侧内容）。</summary>
        private void PanCover(Point p)
        {
            if (CoverPreviewSource == null) { coverDragging = false; return; }
            Point ov = CoverOverflow();
            float fx = coverDragFocusX;
            float fy = coverDragFocusY;
            if (ov.X > 0) fx = coverDragFocusX - (float)(p.X - coverDragStart.X) / ov.X;
            if (ov.Y > 0) fy = coverDragFocusY - (float)(p.Y - coverDragStart.Y) / ov.Y;
            editFocusX = ClampFocus(fx);
            editFocusY = ClampFocus(fy);
            Invalidate(coverRect);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            EnsureLayout();
            if (coverDragging)
            {
                PanCover(e.Location);
                return;
            }
            int id = HitButton(e.Location);
            int thumb = id < 0 ? ThumbIndexAt(e.Location) : -1;
            if (id != hoverBtn || thumb != thumbHover)
            {
                hoverBtn = id;
                thumbHover = thumb;
                Invalidate();
            }
            if (CanPanCover && coverRect.Contains(e.Location)) Cursor = Cursors.SizeAll;
            else Cursor = id >= 0 || thumb >= 0 ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (coverDragging) return;
            if (hoverBtn == -1 && pressBtn == -1 && thumbHover == -1) return;
            hoverBtn = -1;
            pressBtn = -1;
            thumbHover = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            EnsureLayout();
            if (e.Button != MouseButtons.Left) return;
            if (CanPanCover && coverRect.Contains(e.Location))
            {
                coverDragging = true;
                coverDragStart = e.Location;
                coverDragFocusX = editFocusX;
                coverDragFocusY = editFocusY;
                Capture = true;
                Cursor = Cursors.SizeAll;
                return;
            }
            int thumb = ThumbIndexAt(e.Location);
            if (thumb >= 0)
            {
                thumbPress = thumb;
                Invalidate();
                return;
            }
            int id = HitButton(e.Location);
            if (id < 0) return;
            pressBtn = id;
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture || (!coverDragging && pressBtn < 0 && thumbPress < 0)) return;
            coverDragging = false;
            pressBtn = thumbPress = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            EnsureLayout();
            if (coverDragging)
            {
                coverDragging = false;
                Capture = false;
                Cursor = Cursors.Default;
                Invalidate();
                return;
            }
            if (thumbPress >= 0)
            {
                int pressed = thumbPress;
                thumbPress = -1;
                Invalidate();
                if (ThumbIndexAt(e.Location) == pressed) SelectMemberCover(pressed);
                return;
            }
            if (pressBtn < 0) return;
            int id = pressBtn;
            pressBtn = -1;
            Invalidate();
            if (HitButton(e.Location) != id) return;
            switch (id)
            {
                case 1: EnterContents(); break;
                case 2: RequestEdit(); break;
                case 3: PickCoverFile(); break;
                case 4: AutoCover(); break;
                case 5: Submit(false); break;
                case 6: CancelEdit(); break;
                case 7: Submit(true); break;
                case 8: PasteCover(); break;
                case 9: PickLocation(); break;
                case 10: ChangeThumbPage(-1); break;
                case 11: ChangeThumbPage(1); break;
                case 12: CancelEdit(); break;
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (editing || e.Button != MouseButtons.Left) return;
            if (HitButton(e.Location) >= 0) return;   // 按钮单击已处理，忽略第二击
            EnterContents();                           // 双击信息页其它区域同样进入集合
        }

        /// <summary>请求进入集合内容（命名避开 Control.Enter 事件，防止隐藏基类成员）。</summary>
        private void EnterContents()
        {
            Action h = EnterRequested;
            if (h != null) h();
        }

        private void PickCoverFile()
        {
            CaptureEditFocus();
            Action h = CoverPickRequested;
            if (h != null) h();
        }

        private void AutoCover()
        {
            if (creating)
            {
                ReplaceCoverPreview(null, string.Empty);   // 新建时还没有成员：回到占位封面
                return;
            }
            Action h = CoverAutoRequested;
            if (h != null) h();
        }
    }
}
