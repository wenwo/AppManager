using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AppManager.Controls
{
    /// <summary>
    /// 应用内文本查看器：用于 txt、配置、代码和常见标记文本资源（文档与证件共用）。
    /// 文本视图可直接编辑并按原编码保存；Markdown 文件额外提供渲染预览，可与文本视图切换。
    /// </summary>
    public class TextViewerControl : Control
    {
        public event Action CloseRequested;
        /// <summary>右键查看器空白/栏位：路径 + 屏幕坐标。正文内保留原生文本菜单。</summary>
        public event Action<string, Point> ResourceContextRequested;

        private readonly RichTextBox textBox;
        private readonly RichTextBox markdownBox;
        private readonly PreviewLoader<TextPreview> loader;
        private readonly RoundButton externalButton;
        private readonly RoundButton saveButton;
        private readonly Font textFont;
        private readonly System.Windows.Forms.Timer renderTimer;
        private readonly PreviewLoader<string> renderer;
        private readonly List<string> paths = new List<string>();
        private int index;
        private Rectangle backRect;
        private Rectangle prevRect;
        private Rectangle nextRect;
        private Rectangle infoBarRect;
        private Rectangle markdownTabRect;
        private Rectangle plainTabRect;
        private enum Button { None, Back, Previous, Next, Markdown, Plain }
        private Button hovered, pressed;
        private bool loadFailed;
        private bool loading;
        private string failureText = "无法读取此文本";
        private bool truncated;
        private string readOnlyReason;   // 非空则只读（截断、编码无法无损写回），并在信息栏提示原因
        private TextPreview current;       // 当前文件的读取结果：编码与修改时间用于保存
        private string savedText;          // 最近一次读取/保存的内容（换行统一为 \n）
        private string newline = "\r\n";   // 文件原有换行风格，保存时还原
        private bool markdownFile;
        private bool showMarkdown = true;  // Markdown 默认渲染预览；切换结果在本次运行内沿用
        private bool dirty;
        private bool syncing;              // 程序写入文本框时不视为用户编辑
        private bool editorLoaded;         // 文本框按需填充：Markdown 预览期间不加载，切到文本视图时再填入
        private int editVersion;
        private int renderedVersion = -1;
        private int renderedWidth;
        private int renderedTwips;
        private readonly HashSet<int> detachedCopies = new HashSet<int>();
        internal bool ResolvingEdits { get; private set; }
        internal string LastSaveIdentity { get; private set; }

        /// <summary>当前浏览的文件；无内容时为 null。</summary>
        public string CurrentPath
        {
            get { return paths.Count > 0 && index >= 0 && index < paths.Count ? paths[index] : null; }
        }

        private int Dpi(int value)
        {
            return DpiHelper.Scale(value, DpiHelper.ForControl(this));
        }

        private int TopBarH { get { return Dpi(44); } }
        private int InfoBarH { get { return Dpi(44); } }
        private int ChromePad { get { return Dpi(16); } }
        private int CardGap { get { return Dpi(12); } }
        private int PillH { get { return Dpi(40); } }
        private int PillBtnW { get { return Dpi(44); } }
        private bool MarkdownVisible { get { return markdownFile && showMarkdown; } }

        private Rectangle TextArea
        {
            get
            {
                int bottom = Height - InfoBarH - CardGap - PillH - CardGap;
                return new Rectangle(ChromePad, TopBarH, Math.Max(0, Width - ChromePad * 2),
                    Math.Max(0, bottom - TopBarH));
            }
        }

        public TextViewerControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Background;
            TabStop = true;
            Visible = false;
            loader = new PreviewLoader<TextPreview>(this);
            renderer = new PreviewLoader<string>(this);
            externalButton = new RoundButton { Text = "外部打开", Accent = false };
            externalButton.Click += delegate
            {
                if (!ConfirmLeave("打开外部程序前，是否保存对「{0}」的修改？", false) || CurrentPath == null) return;
                if (!Launcher.OpenWith(CurrentPath))
                    MessageDialog.Show(this, "无法启动 Windows 打开方式选择器。", "外部打开", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            Controls.Add(externalButton);
            saveButton = new RoundButton { Text = "保存", Accent = true, Visible = false };
            saveButton.Click += delegate { Save(); };
            Controls.Add(saveButton);

            textBox = new RichTextBox();
            textBox.ReadOnly = true;
            textBox.Multiline = true;
            textBox.BorderStyle = BorderStyle.None;
            textBox.DetectUrls = false;
            textBox.WordWrap = false;
            textBox.AcceptsTab = true;
            textBox.ScrollBars = RichTextBoxScrollBars.Both;
            textBox.BackColor = Theme.Card;
            textBox.ForeColor = Theme.TextPrimary;
            // 正文用等宽字体：代码、日志、按空格对齐的表格要能对齐列（编辑器同理）。英文优先 Consolas，比系统默认的 Courier New 清楚
            textFont = new Font(Theme.InstalledFamilies.Contains("Consolas") ? "Consolas" : FontFamily.GenericMonospace.Name, 10F, FontStyle.Regular);
            textBox.Font = textFont;
            textBox.Visible = false;
            textBox.TextChanged += delegate { OnTextEdited(); };
            Controls.Add(textBox);

            markdownBox = new MarkdownRichTextBox();
            markdownBox.ReadOnly = true;
            markdownBox.Multiline = true;
            markdownBox.BorderStyle = BorderStyle.None;
            markdownBox.DetectUrls = false;
            markdownBox.WordWrap = true;
            markdownBox.ScrollBars = RichTextBoxScrollBars.Vertical;
            markdownBox.BackColor = Color.White;
            markdownBox.Visible = false;
            Controls.Add(markdownBox);

            // 窗口拖拽缩放时合并重排：表格/代码块列宽随可用宽度重新渲染
            renderTimer = new System.Windows.Forms.Timer { Interval = 200 };
            renderTimer.Tick += delegate { renderTimer.Stop(); RenderMarkdown(true); };
        }

        public void Open(List<string> textPaths, int startIndex)
        {
            if (ResolvingEdits) return;
            ResolvePendingEdits();
            paths.Clear();
            detachedCopies.Clear();
            if (textPaths != null) paths.AddRange(textPaths);
            if (paths.Count == 0) { ClosePreview(); RequestClose(); return; }
            index = Math.Min(Math.Max(startIndex, 0), paths.Count - 1);
            Visible = true;
            LoadCurrent();
        }

        private void RequestClose()
        {
            Action handler = CloseRequested;
            if (handler != null) handler();
        }

        private void RequestResourceContext(Point screen)
        {
            string path = CurrentPath;
            if (path == null || detachedCopies.Contains(index)) return;
            Action<string, Point> handler = ResourceContextRequested;
            if (handler != null) handler(path, screen);
        }

        private void LoadCurrent()
        {
            Focus();   // 显式打开或切换文档时取得焦点，异步完成后尊重用户后续的焦点选择。
            loader.Clear();
            renderTimer.Stop();
            renderer.Clear();
            ResetButtons();
            loadFailed = false;
            LastSaveIdentity = null;
            loading = true;
            truncated = false;
            readOnlyReason = null;
            current = null;
            failureText = "无法读取此文本";
            textBox.Visible = false;
            markdownBox.Visible = false;
            SetEditorText(string.Empty);
            editorLoaded = false;
            markdownBox.Clear();
            editVersion++;
            renderedVersion = -1;
            string path = paths[index];
            markdownFile = MediaRules.IsMarkdown(path);
            LayoutTextBox();
            loader.Load(delegate(System.Threading.CancellationToken cancellation)
            {
                return TextPreview.Read(path, cancellation);
            }, delegate(TextPreview preview, Exception error)
            {
                loading = false;
                if (error != null)
                {
                    failureText = "无法读取此文本：" + error.Message;
                    loadFailed = true;
                }
                else
                {
                    current = preview;
                    truncated = preview.Truncated;
                    readOnlyReason = preview.ReadOnlyReason;
                    newline = DetectNewline(preview.Content);
                    savedText = NormalizeNewlines(preview.Content);
                    ShowCurrentView();
                }
                Invalidate();
            });
            Invalidate();
        }

        public void ClosePreview()
        {
            if (ResolvingEdits) return;
            ResolvePendingEdits();
            loader.Clear();
            renderTimer.Stop();
            renderer.Clear();
            ResetButtons();
            SetEditorText(string.Empty);
            editorLoaded = false;
            textBox.Visible = false;
            markdownBox.Clear();
            markdownBox.Visible = false;
            loading = false;
            current = null;
            savedText = null;
            LastSaveIdentity = null;
            paths.Clear();
            detachedCopies.Clear();
            Visible = false;
        }

        // ===== 视图切换 =====

        private void SetMarkdownView(bool markdown)
        {
            if (!markdownFile || showMarkdown == markdown || current == null) return;
            renderTimer.Stop();
            renderer.Clear();
            loading = false;
            showMarkdown = markdown;
            ShowCurrentView();
            Invalidate();
        }

        private void ShowCurrentView()
        {
            if (current == null) return;
            bool focusBody = Focused || textBox.Focused || markdownBox.Focused;
            LayoutTextBox();
            if (MarkdownVisible) RenderMarkdown(false);
            else if (!editorLoaded)
            {
                SetEditorText(savedText);
                // RichEdit 会把行分隔符、对象占位符等转成其他字符，字节往返检查无法发现这种变化。
                if (readOnlyReason == null && NormalizeNewlines(textBox.Text) != savedText)
                    readOnlyReason = "只读 · 编辑器无法保留部分字符，请外部编辑";
                // 截断内容保存会丢失后半部分；编码无法无损写回的内容保存会改坏原字节：都只读
                textBox.ReadOnly = truncated || readOnlyReason != null;
                editorLoaded = true;
            }
            textBox.Visible = !MarkdownVisible;
            markdownBox.Visible = MarkdownVisible && !loading;
            if (!focusBody) return;
            if (loading) Focus();
            else if (MarkdownVisible) markdownBox.Focus();
            else textBox.Focus();
        }

        /// <summary>按文本框中的最新内容渲染；未编辑且宽度未变时复用上次结果。</summary>
        private void RenderMarkdown(bool keepScroll)
        {
            if (!MarkdownVisible || current == null) return;
            int width = MarkdownWidth();
            int twips = MarkdownTwips(width);
            if (renderedVersion == editVersion && width == renderedWidth && twips == renderedTwips)
            {
                renderer.Clear();   // 已恢复原宽度，尚未回写的中间布局也应作废
                return;
            }
            int version = editVersion;
            string text = EditorText();
            loading = renderedVersion != version;
            // 首次打开、编辑后切换和窗口重排共用同一条可取消队列，只发布最新版本。
            renderer.Load(delegate(CancellationToken token) { return MarkdownRtf.Render(text, twips, token); },
                delegate(string rtf, Exception error)
                {
                    if (!MarkdownVisible || current == null || version != editVersion) return;
                    if (twips != MarkdownTwips(MarkdownWidth())) { RenderMarkdown(keepScroll); return; }
                    bool opening = loading;
                    loading = false;
                    int firstChar = keepScroll && !opening && markdownBox.TextLength > 0
                        ? markdownBox.GetCharIndexFromPosition(new Point(1, 1)) : 0;
                    if (error == null)
                    {
                        try { markdownBox.Rtf = rtf; }
                        catch (ArgumentException ex) { error = ex; }
                    }
                    if (error != null)
                    {
                        Paths.LogError(error);
                        renderedVersion = -1;
                        SetMarkdownView(false);
                        MessageDialog.Show(this, "无法生成 Markdown 预览，已切换到文本。可再次点击 Markdown 重试。",
                            "文档预览", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    renderedVersion = version;
                    renderedWidth = width;
                    renderedTwips = twips;
                    markdownBox.Visible = true;
                    if (opening && Focused) markdownBox.Focus();
                    markdownBox.Select(0, 0);
                    if (firstChar > 0)
                    {
                        int line = markdownBox.GetLineFromCharIndex(Math.Min(firstChar, markdownBox.TextLength));
                        SendMessage(markdownBox.Handle, EM_LINESCROLL, IntPtr.Zero, (IntPtr)line);
                    }
                    Invalidate();
                });
        }

        private int MarkdownWidth()
        {
            // 固定预留一次滚动条宽度，避免预览装入后滚动条显隐引起反复重排。
            return Math.Max(Dpi(160), markdownBox.Width - SystemInformation.VerticalScrollBarWidth - Dpi(8));
        }

        private int MarkdownTwips(int width)
        {
            return width * 1440 / Math.Max(96, DpiHelper.ForControl(this));
        }

        // ===== 编辑与保存 =====

        private void SetEditorText(string text)
        {
            syncing = true;
            try
            {
                textBox.Text = text;
                textBox.ClearUndo();
            }
            finally { syncing = false; }
            dirty = false;
            saveButton.Visible = false;
        }

        /// <summary>编辑器当前内容，换行统一为 LF；文本框尚未填充时即为已保存内容。</summary>
        private string EditorText()
        {
            return editorLoaded && !textBox.ReadOnly ? NormalizeNewlines(textBox.Text) : savedText;
        }

        private void OnTextEdited()
        {
            if (syncing || !editorLoaded || current == null || textBox.ReadOnly) return;
            editVersion++;
            // 撤销到保存点时恢复干净状态；长度不同时无需取出全文逐字比较。
            bool changed = textBox.TextLength != savedText.Length || EditorText() != savedText;
            if (dirty == changed) return;
            dirty = changed;
            saveButton.Visible = dirty;
            LayoutTextBox();
            Invalidate();
        }

        private bool HasUnsavedChanges()
        {
            return dirty && current != null && paths.Count > 0 && EditorText() != savedText;
        }

        /// <summary>Ctrl+S / 保存按钮：按读取时的编码与换行写回原文件。</summary>
        private bool Save()
        {
            if (ResolvingEdits) return false;
            ResolvingEdits = true;
            try { return SaveCurrent(); }
            finally { ResolvingEdits = false; }
        }

        private bool SaveCurrent()
        {
            LastSaveIdentity = null;
            if (!HasUnsavedChanges())
            {
                MarkClean();
                return true;
            }
            TextPreview document = current;
            int version = editVersion;
            string path = CurrentPath;
            string text = EditorText();
            try
            {
                if (document.MixedNewlines && MessageDialog.Show(this, "「" + Path.GetFileName(path) + "」混用了多种换行符，保存后会统一为 "
                        + (newline == "\r\n" ? "CRLF" : newline == "\n" ? "LF" : "CR") + "。是否继续？",
                        "保存", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return false;
                Encoding encoding = document.Encoding;
                TextPreview.FileVersion expected = document.Version;
                string target = path;
                while (!IsDisposed && current == document && editVersion == version && CurrentPath == path)
                {
                    TextPreview.FileVersion saved;
                    try { saved = WriteDocument(target, text, newline, encoding, expected); }
                    catch (TextPreview.ChangedException changed)
                    {
                        expected = changed.Actual;
                        if (expected == null)
                        {
                            target = PathPickerDialog.Pick(new PathPickerOptions
                            {
                                Title = "另存为", Mode = PathPickerMode.SaveFile, ConfirmText = "保存",
                                Hint = "原文件已被删除或移走，选一个位置另存。之后的编辑将写入新文件。",
                                InitialFolder = Path.GetDirectoryName(target), FileName = Path.GetFileName(target)
                            });
                            if (target == null) return false;
                        }
                        else if (MessageDialog.Show(this, "「" + Path.GetFileName(target) + "」已存在或已在外部被修改，是否覆盖此版本？",
                            "保存", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
                        continue;
                    }
                    catch (EncoderFallbackException)
                    {
                        if (encoding.CodePage == Encoding.UTF8.CodePage) throw;
                        if (MessageDialog.Show(this, "部分字符无法用原编码（" + encoding.EncodingName + "）保存，是否改用 UTF-8 保存？",
                                "保存", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
                        encoding = new UTF8Encoding(false);
                        continue;
                    }
                    if (saved == null || IsDisposed || current != document || CurrentPath != path) return false;
                    document.Encoding = encoding;
                    document.Version = saved;
                    document.MixedNewlines = false;
                    savedText = text;
                    if (target != path)
                    {
                        // 另存副本不会自动加入资源库，拒绝把旧条目的右键菜单用于新目标。
                        paths[index] = target;
                        detachedCopies.Add(index);
                        bool isMarkdown = MediaRules.IsMarkdown(target);
                        if (isMarkdown != markdownFile)
                        {
                            renderTimer.Stop();
                            renderer.Clear();
                            loading = false;
                            markdownFile = isMarkdown;
                            ShowCurrentView();
                        }
                    }
                    else LastSaveIdentity = saved.Identity;
                    if (version != editVersion) return false;
                    MarkClean();
                    return true;
                }
                return false;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException
                    || ex is NotSupportedException || ex is System.Security.SecurityException || ex is System.ComponentModel.Win32Exception)) throw;
                MessageDialog.Show(this, "保存失败：" + ex.Message, "保存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        // 保留关闭/改名前必须得到保存结果的调用约定。磁盘工作由后台执行，慢盘时显示可取消的等待窗口。
        private TextPreview.FileVersion WriteDocument(string target, string text, string lineEnd, Encoding encoding, TextPreview.FileVersion expected)
        {
            TextPreview.FileVersion result = null;
            Exception failure = null;
            using (CancellationTokenSource cancel = new CancellationTokenSource())
            using (LocalScanProgressDialog wait = new LocalScanProgressDialog("保存文档", "正在保存…", Path.GetFileName(target), cancel))
            using (System.Windows.Forms.Timer delay = new System.Windows.Forms.Timer { Interval = 250 })
            {
                wait.Opacity = 0;
                wait.CancelingText = "正在等待本次写入安全结束…";
                delay.Tick += delegate { delay.Stop(); wait.Opacity = 1; };
                CancellationToken token = cancel.Token;
                wait.Shown += delegate
                {
                    delay.Start();
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        try { result = TextPreview.WriteChecked(target, text.Replace("\n", lineEnd), encoding, expected, token); }
                        catch (Exception ex) { failure = ex; }
                        finally { wait.Finish(); }
                    });
                };
                wait.ShowDialog(FindForm());
                if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                return result;
            }
        }

        internal void MarkClean()
        {
            dirty = false;
            saveButton.Visible = false;
            LayoutTextBox();
            Invalidate();
        }

        /// <summary>离开当前文件前处理未保存的修改；返回 false 表示用户选择取消。</summary>
        public bool ConfirmLeave(bool discardOnNo = true)
        {
            return ConfirmLeave("是否保存对「{0}」的修改？", discardOnNo);
        }

        /// <summary>
        /// discardOnNo：真正离开当前文件时，选“否”即放弃修改（清除已修改标记），之后的关闭流程不再重复询问；
        /// 仅打开外部程序等不离开的场景传 false，保留编辑内容。
        /// </summary>
        private bool ConfirmLeave(string format, bool discardOnNo)
        {
            if (ResolvingEdits) return false;
            LastSaveIdentity = null;
            if (!HasUnsavedChanges()) return true;
            ResolvingEdits = true;
            try
            {
                DialogResult result = MessageDialog.Show(this, string.Format(format, Path.GetFileName(CurrentPath)), "文本",
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (result == DialogResult.Yes) return SaveCurrent();
                if (result != DialogResult.No) return false;
                if (discardOnNo) MarkClean();
                return true;
            }
            finally { ResolvingEdits = false; }
        }

        /// <summary>
        /// 外部强制关闭（切换分类、进入设置等）无法取消：先问是否保存；保存失败时让用户选择重试或明确放弃，
        /// 绝不在保存失败后静默丢弃修改。
        /// </summary>
        private void ResolvePendingEdits()
        {
            if (!HasUnsavedChanges()) return;
            ResolvingEdits = true;
            try
            {
                if (MessageDialog.Show(this, "是否保存对「" + Path.GetFileName(CurrentPath) + "」的修改？", "文本",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                // 强制离开无法取消，Esc 或关闭弹窗不能代替用户明确放弃修改。
                while (!IsDisposed && !SaveCurrent())
                {
                    using (MessageForm prompt = new MessageForm("修改没有保存", "请重试保存，或放弃本次修改。",
                        new[] { "重试", "放弃修改" }, new[] { DialogResult.Retry, DialogResult.No },
                        0, DialogResult.None, MessageBoxIcon.Warning, 1))
                    {
                        ConfirmDialog.ShowModal(prompt, FindForm());
                        if (prompt.Result != DialogResult.Retry) break;
                    }
                }
            }
            finally { ResolvingEdits = false; dirty = false; }
        }

        private static string NormalizeNewlines(string text)
        {
            return (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        }

        private static string DetectNewline(string text)
        {
            if (string.IsNullOrEmpty(text)) return "\r\n";
            int lf = text.IndexOf('\n');
            int cr = text.IndexOf('\r');
            if (cr >= 0 && (lf < 0 || cr < lf)) return cr + 1 < text.Length && text[cr + 1] == '\n' ? "\r\n" : "\r";
            return lf >= 0 ? "\n" : "\r\n";
        }

        // ===== 布局与绘制 =====

        private void LayoutTextBox()
        {
            if (textBox == null) return;
            int buttonY = Dpi(6), buttonH = Dpi(30);
            externalButton.Bounds = new Rectangle(Math.Max(0, Width - Dpi(112)), buttonY, Dpi(96), buttonH);
            int right = externalButton.Left - Dpi(8);
            if (markdownFile && current != null)
            {
                plainTabRect = new Rectangle(right - Dpi(60), buttonY, Dpi(60), buttonH);
                markdownTabRect = new Rectangle(plainTabRect.X - Dpi(92), buttonY, Dpi(92), buttonH);
                right = markdownTabRect.Left - Dpi(8);
            }
            else markdownTabRect = plainTabRect = Rectangle.Empty;
            saveButton.Bounds = new Rectangle(Math.Max(0, right - Dpi(72)), buttonY, Dpi(72), buttonH);
            Rectangle area = TextArea;
            // 编辑框缩在白色圆角卡片里：左、上留出阅读边距，右、下只留一点，让滚动条贴着卡片边
            textBox.Bounds = new Rectangle(area.X + Dpi(14), area.Y + Dpi(10),
                Math.Max(0, area.Width - Dpi(14) - Dpi(4)), Math.Max(0, area.Height - Dpi(10) - Dpi(6)));
            // Markdown 预览留出阅读边距，背景由 DrawCanvas 补白
            markdownBox.Bounds = new Rectangle(area.X + Dpi(20), area.Y + Dpi(12),
                Math.Max(0, area.Width - Dpi(24)), Math.Max(0, area.Height - Dpi(16)));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutTextBox();
            if (MarkdownVisible && current != null) { renderTimer.Stop(); renderTimer.Start(); }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Background);
            LayoutChrome();
            DrawCanvas(g);
            DrawTopBar(g);
            DrawPill(g);
            DrawInfoBar(g);
        }

        private void LayoutChrome()
        {
            backRect = new Rectangle(ChromePad, Dpi(6), Dpi(76), Dpi(30));
            int infoTop = Height - InfoBarH;
            infoBarRect = new Rectangle(0, infoTop, Width, InfoBarH);
            int pillW = PillBtnW * 2;
            int pillTop = infoTop - CardGap - PillH;
            prevRect = new Rectangle((Width - pillW) / 2, pillTop, PillBtnW, PillH);
            nextRect = new Rectangle(prevRect.Right, pillTop, PillBtnW, PillH);
            LayoutTextBox();
        }

        private void DrawCanvas(Graphics g)
        {
            Rectangle area = TextArea;
            if (area.Width <= 0 || area.Height <= 0) return;
            // 白色圆角卡片 + 细描边：与图片查看器的画布、各页面里的卡片同一种边框；编辑框和预览都缩在里面
            using (SolidBrush fill = new SolidBrush(Theme.Card)) Draw.FillRoundedRect(g, fill, area, Dpi(Theme.RadiusCard));
            using (Pen p = new Pen(Theme.ControlBorder, 1))
                Draw.DrawRoundedRect(g, p, new Rectangle(area.X, area.Y, area.Width - 1, area.Height - 1), Dpi(Theme.RadiusCard));
            if (loadFailed)
            {
                using (SolidBrush b = new SolidBrush(Theme.TextSecondary))
                    Draw.DrawStringCenter(g, failureText, Theme.BodyFont, b, area);
            }
            else if (loading)
            {
                using (SolidBrush b = new SolidBrush(Theme.TextSecondary))
                    Draw.DrawStringCenter(g, "正在加载…", Theme.BodyFont, b, area);
            }
        }

        private void DrawTopBar(Graphics g)
        {
            Draw.DrawBackButton(g, backRect, hovered == Button.Back, pressed == Button.Back, DpiHelper.ForControl(this));
            DrawViewSwitch(g);
        }

        /// <summary>Markdown / 文本 分段切换：样式与侧栏「软件 | 资源」一致。</summary>
        private void DrawViewSwitch(Graphics g)
        {
            if (markdownTabRect.IsEmpty) return;
            System.Drawing.Drawing2D.SmoothingMode mode = g.SmoothingMode;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Rectangle seg = Rectangle.Union(markdownTabRect, plainTabRect);
            using (SolidBrush bg = new SolidBrush(Theme.SegmentBg)) Draw.FillRoundedRect(g, bg, seg, Dpi(Theme.RadiusCard));
            Rectangle active = showMarkdown ? markdownTabRect : plainTabRect;
            active.Inflate(-Dpi(2), -Dpi(2));
            using (SolidBrush b = new SolidBrush(Color.White)) Draw.FillRoundedRect(g, b, active, Dpi(Theme.RadiusControl));
            g.SmoothingMode = mode;
            TextRenderer.DrawText(g, "Markdown", Theme.ButtonFont, markdownTabRect,
                showMarkdown ? Theme.AccentText : Theme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, "文本", Theme.ButtonFont, plainTabRect,
                showMarkdown ? Theme.TextSecondary : Theme.AccentText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        private void DrawPill(Graphics g)
        {
            Rectangle pill = new Rectangle(prevRect.X, prevRect.Y, prevRect.Width + nextRect.Width, PillH);
            Draw.DrawShadow(g, pill, PillH / 2, 0.8f);
            using (SolidBrush b = new SolidBrush(Theme.TooltipBg))
                Draw.FillRoundedRect(g, b, pill, PillH / 2);
            DrawButtonBackground(g, prevRect, Button.Previous);
            DrawButtonBackground(g, nextRect, Button.Next);
            DrawChevron(g, prevRect, true);
            DrawChevron(g, nextRect, false);
        }

        private void DrawChevron(Graphics g, Rectangle r, bool left)
        {
            using (Pen p = new Pen(paths.Count < 2 ? Color.FromArgb(90, 255, 255, 255) : Color.White, 1.8F))
            {
                p.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                float cx = r.X + r.Width / 2F;
                float cy = r.Y + r.Height / 2F;
                if (left)
                {
                    g.DrawLine(p, cx + Dpi(3), cy - Dpi(6), cx - Dpi(3), cy);
                    g.DrawLine(p, cx - Dpi(3), cy, cx + Dpi(3), cy + Dpi(6));
                }
                else
                {
                    g.DrawLine(p, cx - Dpi(3), cy - Dpi(6), cx + Dpi(3), cy);
                    g.DrawLine(p, cx + Dpi(3), cy, cx - Dpi(3), cy + Dpi(6));
                }
            }
        }

        private void DrawButtonBackground(Graphics g, Rectangle r, Button button)
        {
            if (hovered != button && pressed != button) return;
            r.Inflate(-Dpi(3), -Dpi(3));
            using (SolidBrush b = new SolidBrush(Color.FromArgb(pressed == button ? 60 : 34, Color.White)))
                Draw.FillRoundedRect(g, b, r, r.Height / 2);
        }

        private void DrawInfoBar(Graphics g)
        {
            using (Pen p = new Pen(Theme.Separator, 1))
                g.DrawLine(p, Dpi(12), infoBarRect.Y, infoBarRect.Right - Dpi(12), infoBarRect.Y);
            int pad = Dpi(16);
            int countW = Dpi(80);
            Rectangle countR = new Rectangle(infoBarRect.Right - pad - countW, infoBarRect.Y, countW, infoBarRect.Height);
            Rectangle nameR = new Rectangle(infoBarRect.X + pad, infoBarRect.Y,
                Math.Max(0, countR.Left - Dpi(12) - (infoBarRect.X + pad)), infoBarRect.Height);
            string name = paths.Count > 0 && index < paths.Count ? Path.GetFileName(paths[index]) : string.Empty;
            string status = dirty ? "已修改 · Ctrl+S 保存" : readOnlyReason;
            if (!string.IsNullOrEmpty(status))
            {
                int gap = Dpi(10), inset = Dpi(9);
                int width = Math.Min(Math.Max(0, nameR.Width - Dpi(80)),
                    TextRenderer.MeasureText(g, status, Theme.CaptionFont).Width + 2 * inset);
                Rectangle badge = new Rectangle(nameR.Right - width, nameR.Y + (nameR.Height - Dpi(24)) / 2, width, Dpi(24));
                nameR.Width = Math.Max(0, nameR.Width - width - gap);
                if (width > 2 * inset)
                {
                    using (SolidBrush fill = new SolidBrush(dirty ? Theme.SelectionBg : Theme.WarningBg))
                        Draw.FillRoundedRect(g, fill, badge, Dpi(Theme.RadiusControl));
                    badge.Inflate(-inset, 0);
                    TextRenderer.DrawText(g, status, Theme.CaptionFont, badge, dirty ? Theme.AccentText : Color.FromArgb(169, 84, 0),
                        TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                }
            }
            TextRenderer.DrawText(g, name, Theme.BodyFont, nameR, Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, (index + 1) + " / " + paths.Count, Theme.CaptionFont, countR, Theme.TextSecondary,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        // ===== 交互 =====

        private Button HitButton(Point point)
        {
            if (backRect.Contains(point)) return Button.Back;
            if (paths.Count > 1 && prevRect.Contains(point)) return Button.Previous;
            if (paths.Count > 1 && nextRect.Contains(point)) return Button.Next;
            if (markdownTabRect.Contains(point)) return Button.Markdown;
            if (plainTabRect.Contains(point)) return Button.Plain;
            return Button.None;
        }

        private void ResetButtons()
        {
            pressed = hovered = Button.None;
            Capture = false;
            Cursor = Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                ResetButtons();
                RequestResourceContext(PointToScreen(e.Location));
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            pressed = HitButton(e.Location);
            if (pressed != Button.None) { Capture = true; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || pressed == Button.None) return;
            Button button = pressed;
            pressed = Button.None;
            Capture = false;
            Invalidate();
            if (HitButton(e.Location) != button) return;
            switch (button)
            {
                case Button.Back: if (ConfirmLeave()) RequestClose(); break;
                case Button.Previous: Step(-1); break;
                case Button.Next: Step(1); break;
                case Button.Markdown: SetMarkdownView(true); break;
                case Button.Plain: SetMarkdownView(false); break;
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && pressed != Button.None) { pressed = Button.None; Invalidate(); }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Button hit = HitButton(e.Location);
            if (hovered == hit) return;
            hovered = hit;
            Cursor = hit == Button.None ? Cursors.Default : Cursors.Hand;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hovered != Button.None) { hovered = Button.None; Cursor = Cursors.Default; Invalidate(); }
        }

        private void Step(int delta)
        {
            if (paths.Count < 2 || !ConfirmLeave()) return;
            index = (index + delta + paths.Count) % paths.Count;
            LoadCurrent();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { if (ConfirmLeave()) RequestClose(); return true; }
            if (keyData == (Keys.Alt | Keys.Left)) { Step(-1); return true; }
            if (keyData == (Keys.Alt | Keys.Right)) { Step(1); return true; }
            if (keyData == (Keys.Control | Keys.S)) { if (current != null) Save(); return true; }
            // 编辑时只粘贴纯文本：RichEdit 默认会粘入图片/格式，保存时会变成占位字符
            if ((keyData == (Keys.Control | Keys.V) || keyData == (Keys.Shift | Keys.Insert)) && textBox.Focused)
            {
                try
                {
                    if (!textBox.ReadOnly && Clipboard.ContainsText()) textBox.SelectedText = Clipboard.GetText();
                }
                catch (ExternalException) { }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                loader.Dispose();
                renderer.Dispose();
                renderTimer.Dispose();
                if (textBox != null) textBox.Dispose();
                if (markdownBox != null) markdownBox.Dispose();
                textFont.Dispose();
            }
            base.Dispose(disposing);
        }

        private const int EM_LINESCROLL = 0x00B6;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// Markdown 预览框：优先使用 RichEdit 4.1+（msftedit.dll）以正确显示表格与单元格底色，缺失时退回默认 RichEdit；
        /// 只读预览不显示插入光标。
        /// </summary>
        private sealed class MarkdownRichTextBox : RichTextBox
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr LoadLibraryW(string path);

            [DllImport("user32.dll")]
            private static extern bool HideCaret(IntPtr hWnd);

            private static readonly bool modern =
                LoadLibraryW(Path.Combine(Environment.SystemDirectory, "msftedit.dll")) != IntPtr.Zero;

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    if (modern) cp.ClassName = "RICHEDIT50W";
                    return cp;
                }
            }

            protected override void OnGotFocus(EventArgs e)
            {
                base.OnGotFocus(e);
                HideCaret(Handle);
            }

            protected override void OnSelectionChanged(EventArgs e)
            {
                base.OnSelectionChanged(e);
                if (Focused) HideCaret(Handle);
            }
        }
    }
}
