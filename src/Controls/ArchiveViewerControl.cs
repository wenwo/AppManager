using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using CancellationToken = System.Threading.CancellationToken;

namespace AppManager.Controls
{
    /// <summary>
    /// 应用内压缩包查看器：只读列出压缩包内的文件夹与文件（不解压）。
    /// 双击或回车进入文件夹，退格 / Alt+↑ / 鼠标后退键返回上一级；顶部路径可点击跳转；点列头排序。
    /// </summary>
    public class ArchiveViewerControl : Control
    {
        public event Action CloseRequested;
        /// <summary>右键当前压缩包资源：路径 + 屏幕坐标，由主窗体构建资源菜单。</summary>
        public event Action<string, Point> ResourceContextRequested;

        private const int MaxIconTypes = 512;      // 扩展名种类过多（构造的压缩包）时其余共用通用图标
        private const int MaxTypeNames = 256;      // 每种扩展名查一次系统类型名（约 0.6 ms）；超出后用「XXX 文件」
        private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

        private readonly ListView list;
        private readonly ImageList icons;
        private readonly ImageList rowSpacer;   // 不放图片，只用它的高度撑开行高；图标由 DrawRowCell 从 icons 里画
        private readonly PreviewLoader<ArchivePreview> loader;
        private readonly PreviewLoader<int[]> typeSorter;
        private readonly RoundButton externalButton;
        private readonly Timer hintTimer;
        private readonly List<string> paths = new List<string>();
        private readonly List<ArchiveEntryInfo> rows = new List<ArchiveEntryInfo>();   // null 为「上一级」行
        private readonly List<Crumb> crumbs = new List<Crumb>();
        private readonly Dictionary<string, int> iconIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> typeNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private int index;
        private ArchivePreview current;
        private ArchiveEntryInfo folder;
        private bool loading, loadFailed;
        private string failureText;
        private string hint;
        private int sortColumn;
        private bool sortDescending, sorting;
        private enum Button { None, Back, Previous, Next, Crumb }
        private Button hovered, pressed;
        private ArchiveEntryInfo hoverCrumb, pressedCrumb;
        private Rectangle backRect, prevRect, nextRect, infoBarRect;

        /// <summary>当前浏览的压缩包；无内容时为 null。</summary>
        public string CurrentPath
        {
            get { return paths.Count > 0 && index >= 0 && index < paths.Count ? paths[index] : null; }
        }

        private sealed class Crumb
        {
            public string Text;
            public Rectangle Bounds;
            public ArchiveEntryInfo Target;   // null：不可点击（当前目录或省略号）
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

        private Rectangle ListArea
        {
            get
            {
                int bottom = Height - InfoBarH - CardGap - PillH - CardGap;
                return new Rectangle(ChromePad, TopBarH, Math.Max(0, Width - ChromePad * 2), Math.Max(0, bottom - TopBarH));
            }
        }

        public ArchiveViewerControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Background;
            TabStop = true;
            Visible = false;
            loader = new PreviewLoader<ArchivePreview>(this);
            typeSorter = new PreviewLoader<int[]>(this);

            externalButton = new RoundButton { Text = "外部打开", Accent = false };
            externalButton.Click += delegate
            {
                if (paths.Count == 0) return;
                if (!Launcher.OpenWith(paths[index]))
                    MessageDialog.Show(this, "无法启动 Windows 打开方式选择器。", "外部打开", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            Controls.Add(externalButton);

            icons = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(16, 16) };
            rowSpacer = new ImageList { ImageSize = new Size(1, RowHeight) };
            list = new BlankAreaListView
            {
                View = View.Details,
                VirtualMode = true,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                BorderStyle = BorderStyle.None,
                HeaderStyle = ColumnHeaderStyle.Clickable,
                BackColor = Theme.Card,
                ForeColor = Theme.TextPrimary,
                Font = Theme.BodyFont,
                SmallImageList = rowSpacer,
                OwnerDraw = true,   // 表头和行按主题自绘，与程序里其它列表一致
                Visible = false
            };
            list.Columns.Add("名称");
            list.Columns.Add("大小", 90, HorizontalAlignment.Right);
            list.Columns.Add("类型");
            list.Columns.Add("修改时间");
            list.RetrieveVirtualItem += OnRetrieveItem;
            list.DrawColumnHeader += DrawHeaderCell;
            list.DrawItem += delegate(object sender, DrawListViewItemEventArgs e) { e.DrawDefault = false; };   // 整行由各单元格画
            list.DrawSubItem += DrawRowCell;
            // 自绘列表默认不双缓冲，选中、滚动时会闪
            typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .SetValue(list, true, null);
            list.ItemActivate += delegate { ActivateSelected(); };
            list.ColumnClick += delegate(object sender, ColumnClickEventArgs e) { SortBy(e.Column); };
            list.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Right)
                    RequestResourceContext(list.PointToScreen(e.Location));
            };
            list.MouseUp += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.XButton1) GoUp(); };
            list.HandleCreated += delegate
            {
                SetWindowTheme(list.Handle, "Explorer", null);   // 与资源管理器一致的悬停/选中样式
                UpdateSortArrows();
            };
            Controls.Add(list);

            hintTimer = new Timer { Interval = 3000 };
            hintTimer.Tick += delegate { hintTimer.Stop(); hint = null; Invalidate(infoBarRect); };
        }

        public void Open(List<string> archivePaths, int startIndex)
        {
            paths.Clear();
            if (archivePaths != null) paths.AddRange(archivePaths);
            if (paths.Count == 0) { ClosePreview(); RequestClose(); return; }
            index = Math.Min(Math.Max(startIndex, 0), paths.Count - 1);
            Visible = true;
            LoadCurrent();
        }

        public void ClosePreview()
        {
            loader.Clear();
            hintTimer.Stop();
            hint = null;
            ResetContent();
            loading = false;
            paths.Clear();
            Visible = false;
        }

        private void RequestClose()
        {
            Action handler = CloseRequested;
            if (handler != null) handler();
        }

        private void RequestResourceContext(Point screen)
        {
            string path = CurrentPath;
            if (path == null) return;
            Action<string, Point> handler = ResourceContextRequested;
            if (handler != null) handler(path, screen);
        }

        private void ResetContent()
        {
            CancelSort();
            current = null;
            folder = null;
            rows.Clear();
            list.SelectedIndices.Clear();
            list.VirtualListSize = 0;
            list.Visible = false;
            crumbs.Clear();
            ResetButtons();
        }

        internal void ReloadCurrent(string path)
        {
            if (Visible && CurrentPath != null && string.Equals(CurrentPath, path, StringComparison.OrdinalIgnoreCase))
                LoadCurrent();
        }

        private void LoadCurrent()
        {
            Focus();   // 切包时先从旧列表接回焦点，读取期间用户仍可转到搜索框。
            loader.Clear();
            ResetContent();
            hintTimer.Stop();
            hint = null;
            loadFailed = false;
            loading = true;
            failureText = null;
            string path = paths[index];
            LayoutChrome();
            loader.Load(delegate(System.Threading.CancellationToken cancellation)
            {
                ArchivePreview preview = ArchivePreview.Read(path, cancellation);
                // 默认按名称排序在后台完成，进入文件夹时无需再排
                SortTree(preview.Root, cancellation);
                return preview;
            }, delegate(ArchivePreview preview, Exception error)
            {
                loading = false;
                if (error != null)
                {
                    failureText = error.Message;
                    loadFailed = true;
                    LayoutChrome();
                }
                else
                {
                    current = preview;
                    ShowFolder(preview.Root, null);
                }
                Invalidate();
            });
            Invalidate();
        }

        // ===== 目录浏览 =====

        private void ShowFolder(ArchiveEntryInfo target, ArchiveEntryInfo select)
        {
            if (current == null || target == null) return;
            bool focusList = folder != null || Focused;
            if (folder != null) ResetButtons();   // 首次加载完成时保留正在按住的返回或切包按钮。
            hintTimer.Stop();
            hint = null;
            folder = target;
            FillRows();
            list.SelectedIndices.Clear();
            list.VirtualListSize = rows.Count;
            list.Visible = rows.Count > 0;
            if (rows.Count > 0)
            {
                // 默认选中第一个实际条目（而不是「上一级」），回车即可进入
                int selected = select != null ? rows.IndexOf(select) : -1;
                if (selected < 0) selected = rows[0] == null && rows.Count > 1 ? 1 : 0;
                list.SelectedIndices.Add(selected);
                list.Items[selected].Focused = true;
                list.EnsureVisible(selected);
                list.Invalidate();
                if (focusList) list.Focus();
            }
            LayoutChrome();
            Invalidate();
        }

        private void GoUp()
        {
            if (folder == null || folder.Parent == null) return;
            ShowFolder(folder.Parent, folder);
        }

        private void ActivateSelected()
        {
            if (list.SelectedIndices.Count == 0) return;
            int i = list.SelectedIndices[0];
            if (i < 0 || i >= rows.Count) return;
            ArchiveEntryInfo entry = rows[i];
            if (entry == null) GoUp();
            else if (entry.IsFolder) ShowFolder(entry, null);
            else ShowHint("请点「外部打开」查看包内文件");
        }

        private void ShowHint(string text)
        {
            hint = text;
            hintTimer.Stop();
            hintTimer.Start();
            Invalidate(infoBarRect);
        }

        private void Step(int delta)
        {
            if (paths.Count < 2) return;
            index = (index + delta + paths.Count) % paths.Count;
            LoadCurrent();
        }

        // ===== 列表项 =====

        private void OnRetrieveItem(object sender, RetrieveVirtualItemEventArgs e)
        {
            ArchiveEntryInfo entry = e.ItemIndex >= 0 && e.ItemIndex < rows.Count ? rows[e.ItemIndex] : null;
            ListViewItem item;
            if (entry == null)
            {
                item = new ListViewItem("..");
                item.SubItems.Add(string.Empty);
                item.SubItems.Add("上一级");
                item.SubItems.Add(string.Empty);
            }
            else
            {
                item = new ListViewItem(entry.Name);
                item.SubItems.Add(SizeText(entry));
                item.SubItems.Add(entry.Encrypted ? "已加密 · " + TypeText(entry) : TypeText(entry));
                item.SubItems.Add(entry.Modified == DateTime.MinValue ? string.Empty : entry.Modified.ToString("yyyy-MM-dd HH:mm"));
            }
            e.Item = item;
        }

        private static string SizeText(ArchiveEntryInfo entry)
        {
            if (entry.IsFolder) return entry.FileCount > 0 ? HumanSize(entry.Size) : string.Empty;
            return entry.Size < 0 ? "—" : HumanSize(entry.Size);
        }

        internal static string HumanSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return kb.ToString("0.#") + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return mb.ToString("0.#") + " MB";
            return (mb / 1024.0).ToString("0.##") + " GB";
        }

        /// <summary>
        /// 扩展名（小写含点）。手工解析：压缩包内的名称可能含 " &lt; &gt; | 或控制字符，
        /// .NET Framework 的 Path.GetExtension 遇到这些字符会抛异常。
        /// </summary>
        internal static string Extension(ArchiveEntryInfo entry)
        {
            string name = entry.Name ?? string.Empty;
            int dot = name.LastIndexOf('.');
            if (dot < 0 || dot == name.Length - 1 || name.Length - dot > 16) return string.Empty;
            string ext = name.Substring(dot);
            if (ext.IndexOfAny(InvalidNameChars) >= 0 || ext.IndexOf(' ') >= 0) return string.Empty;
            return ext.ToLowerInvariant();
        }

        private string TypeText(ArchiveEntryInfo entry)
        {
            return ResolveType(entry, typeNames);
        }

        private static string ResolveType(ArchiveEntryInfo entry, Dictionary<string, string> cache)
        {
            if (entry.IsFolder) return "文件夹";
            string ext = Extension(entry);
            string name;
            if (cache.TryGetValue(ext, out name)) return name;
            name = cache.Count < MaxTypeNames ? Icons.ExtensionTypeName(ext, false) : null;
            if (string.IsNullOrEmpty(name)) name = ext.Length > 0 ? ext.Substring(1).ToUpperInvariant() + " 文件" : "文件";
            if (cache.Count < MaxTypeNames) cache[ext] = name;
            return name;
        }

        private int IconFor(ArchiveEntryInfo entry)
        {
            bool isFolder = entry == null || entry.IsFolder;
            string key = isFolder ? "<folder>" : Extension(entry);
            int found;
            if (iconIndex.TryGetValue(key, out found)) return found;
            if (!isFolder && key.Length > 0 && iconIndex.Count >= MaxIconTypes)
            {
                key = string.Empty;   // 种类过多：共用无扩展名的通用文件图标
                if (iconIndex.TryGetValue(key, out found)) return found;
            }
            int result = -1;
            using (Bitmap bitmap = Icons.ExtensionIcon(key, isFolder, true))
            {
                if (bitmap != null)
                {
                    // 句柄已建时 Add 会把位图复制进系统图标表，随后即可释放原位图
                    IntPtr handle = icons.Handle;
                    icons.Images.Add(bitmap);
                    result = icons.Images.Count - 1;
                }
            }
            iconIndex[key] = result;
            return result;
        }

        /// <summary>图标随 DPI 缩放：尺寸变化时重建图标表，列表重新取图。</summary>
        private void EnsureIconSize()
        {
            if (rowSpacer.ImageSize.Height != Dpi(RowHeight)) rowSpacer.ImageSize = new Size(1, Dpi(RowHeight));
            int size = Dpi(16);
            if (icons.ImageSize.Width == size) return;
            icons.Images.Clear();
            icons.ImageSize = new Size(size, size);
            iconIndex.Clear();
            list.Invalidate();
        }

        // ===== 排序 =====

        private static int CompareByName(ArchiveEntryInfo a, ArchiveEntryInfo b)
        {
            if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
            int r = StrCmpLogicalW(a.Name, b.Name);
            return r != 0 ? r : string.CompareOrdinal(a.Name, b.Name);
        }

        /// <summary>后台按名称排好每个文件夹的子项（文件夹在前、自然排序），界面上的其它排序以此名次决胜。</summary>
        private static void SortTree(ArchiveEntryInfo root, System.Threading.CancellationToken cancellation)
        {
            Stack<ArchiveEntryInfo> stack = new Stack<ArchiveEntryInfo>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                ArchiveEntryInfo node = stack.Pop();
                // StrCmpLogicalW 对全角/上标数字等不满足传递性，排序可能报比较结果不一致：退回序号比较
                try { node.Children.Sort(CompareByName); }
                catch (InvalidOperationException) { node.Children.Sort(CompareOrdinalFoldersFirst); }
                foreach (ArchiveEntryInfo child in node.Children)
                    if (child.IsFolder && child.Children.Count > 0) stack.Push(child);
            }
        }

        private static int CompareOrdinalFoldersFirst(ArchiveEntryInfo a, ArchiveEntryInfo b)
        {
            if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
            return string.CompareOrdinal(a.Name, b.Name);
        }

        /// <summary>
        /// 按当前列排列当前文件夹的行。每行的排序键只算一次（类型名先查好并按区域性排出名次），
        /// 同值时用后台排好的名称名次决胜，界面线程上不再逐次调用系统接口或 StrCmpLogicalW。
        /// 文件夹始终在前，与资源管理器一致；倒序只作用于同类之间。
        /// </summary>
        private void FillRows()
        {
            CancelSort();
            List<ArchiveEntryInfo> children = folder.Children;   // 已按名称排好
            rows.Clear();
            if (folder.Parent != null) rows.Add(null);
            if (sortColumn == 2 && children.Count >= MaxTypeNames)
            {
                rows.AddRange(children);
                StartTypeSort();
            }
            else if (sortColumn == 0 || children.Count < 2)
            {
                rows.AddRange(children);
                if (sortDescending) ReverseGroups();
            }
            else AppendSorted(children, SortOrder(children, sortColumn, typeNames, CancellationToken.None));
        }

        private void CancelSort()
        {
            if (!sorting) return;
            typeSorter.Clear();
            sorting = false;
            Invalidate(infoBarRect);
        }

        // 子项在加载后不再变化。后台只写自己的类型缓存，发布时再取最新的方向和选中项。
        private void StartTypeSort()
        {
            ArchiveEntryInfo target = folder;
            Dictionary<string, string> cache = new Dictionary<string, string>(typeNames, StringComparer.OrdinalIgnoreCase);
            sorting = true;
            Invalidate(infoBarRect);
            typeSorter.Load(delegate(CancellationToken token) { return SortOrder(target.Children, 2, cache, token); },
                delegate(int[] order, Exception error)
                {
                    if (target != folder || sortColumn != 2) return;
                    sorting = false;
                    if (error != null)
                    {
                        sortColumn = 0;
                        sortDescending = false;
                        UpdateSortArrows();
                        ShowHint("类型排序失败，已按名称排列。可再次点击类型重试");
                    }
                    else typeNames = cache;
                    ReorderRows(false, order);
                    Invalidate(infoBarRect);
                });
        }

        private static int[] SortOrder(List<ArchiveEntryInfo> children, int column, Dictionary<string, string> cache, CancellationToken token)
        {
            int n = children.Count;
            long[] keys = new long[n];
            if (column == 2)
            {
                string[] types = new string[n];
                List<string> distinct = new List<string>();
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < n; i++)
                {
                    if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                    types[i] = ResolveType(children[i], cache);
                    if (seen.Add(types[i])) distinct.Add(types[i]);
                }
                StringComparer comparer = StringComparer.CurrentCulture;
                distinct.Sort(delegate(string x, string y)
                {
                    token.ThrowIfCancellationRequested();
                    return comparer.Compare(x, y);
                });
                Dictionary<string, int> rank = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < distinct.Count; i++) rank[distinct[i]] = i;
                for (int i = 0; i < n; i++) keys[i] = rank[types[i]];
            }
            else if (column == 1) for (int i = 0; i < n; i++) keys[i] = children[i].Size;
            else if (column == 3) for (int i = 0; i < n; i++) keys[i] = children[i].Modified.Ticks;
            int[] order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            Array.Sort(order, delegate(int x, int y)
            {
                token.ThrowIfCancellationRequested();
                bool fx = children[x].IsFolder, fy = children[y].IsFolder;
                if (fx != fy) return fx ? -1 : 1;
                int r = keys[x].CompareTo(keys[y]);
                if (r == 0) r = x.CompareTo(y);
                return r;
            });
            return order;
        }

        private void AppendSorted(List<ArchiveEntryInfo> children, int[] order)
        {
            foreach (int i in order) rows.Add(children[i]);
            if (sortDescending) ReverseGroups();
        }

        // 同列切换方向只需反转两段，保留「上一级」和文件夹优先的顺序。
        private void ReverseGroups()
        {
            int start = folder.Parent == null ? 0 : 1;
            int files = start;
            while (files < rows.Count && rows[files].IsFolder) files++;
            rows.Reverse(start, files - start);
            rows.Reverse(files, rows.Count - files);
        }

        private void SortBy(int column)
        {
            bool reverse = column == sortColumn;
            if (reverse) sortDescending = !sortDescending;
            else { sortColumn = column; sortDescending = column == 1 || column == 3; }   // 大小、时间默认从大到小
            UpdateSortArrows();
            if (current == null || folder == null) return;
            if (reverse && sorting) return;   // 复用在途的升序结果
            if (!reverse && column == 2 && folder.Children.Count >= MaxTypeNames) { StartTypeSort(); return; }
            ReorderRows(reverse, null);
        }

        private void ReorderRows(bool reverse, int[] order)
        {
            int old = list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : -1;
            ArchiveEntryInfo selected = old >= 0 && old < rows.Count ? rows[old] : null;   // null 也可能是「上一级」行
            if (order != null)
            {
                rows.Clear();
                if (folder.Parent != null) rows.Add(null);
                AppendSorted(folder.Children, order);
            }
            else if (reverse) ReverseGroups();
            else FillRows();
            list.SelectedIndices.Clear();
            int i = old < 0 ? -1 : selected != null ? rows.IndexOf(selected) : 0;   // 「上一级」行排序后仍在首行
            if (i >= 0) { list.SelectedIndices.Add(i); list.Items[i].Focused = true; list.EnsureVisible(i); }
            list.Invalidate();
        }

        // ===== 列表自绘 =====

        private const int RowHeight = 30;
        private const TextFormatFlags CellFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
            | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        /// <summary>表头：白底、底部一条分隔线，次要文字色；当前排序列文字加深并在右侧画箭头。</summary>
        private void DrawHeaderCell(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = e.Bounds;
            using (SolidBrush back = new SolidBrush(Theme.Card)) g.FillRectangle(back, r);
            using (Pen line = new Pen(Theme.Separator)) g.DrawLine(line, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
            bool sorted = e.ColumnIndex == sortColumn;
            int arrow = Dpi(8);
            Rectangle text = new Rectangle(r.X + Dpi(8), r.Y, Math.Max(0, r.Width - Dpi(16) - arrow - Dpi(4)), r.Height);
            TextFormatFlags flags = CellFlags | (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
            TextRenderer.DrawText(g, e.Header.Text, Theme.CaptionFont, text, sorted ? Theme.TextPrimary : Theme.TextSecondary, Theme.Card, flags);
            if (!sorted) return;
            float cx = r.Right - Dpi(8) - arrow / 2F, cy = r.Y + r.Height / 2F, half = arrow / 2F, rise = arrow / 4F;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (Pen pen = new Pen(Theme.TextSecondary, Math.Max(1.2F, Dpi(15) / 10F)))
            {
                pen.StartCap = pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                float tip = sortDescending ? cy + rise : cy - rise, tail = sortDescending ? cy - rise : cy + rise;
                g.DrawLines(pen, new PointF[] { new PointF(cx - half, tail), new PointF(cx, tip), new PointF(cx + half, tail) });
            }
        }

        /// <summary>行：白底，选中行用主题选中色；名称列前画类型图标，名称用主文字色，其余列用次要文字色。</summary>
        private void DrawRowCell(object sender, DrawListViewSubItemEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = e.Bounds;
            if (r.Width <= 0 || r.Height <= 0) return;
            Color back = e.Item.Selected ? Theme.SelectionBg : Theme.Card;
            using (SolidBrush fill = new SolidBrush(back)) g.FillRectangle(fill, r);
            Rectangle text = new Rectangle(r.X + Dpi(8), r.Y, Math.Max(0, r.Width - Dpi(16)), r.Height);
            if (e.ColumnIndex == 0)
            {
                int size = icons.ImageSize.Width;
                // 仅绘制名称列时查图标，虚拟列表取行无需预取。
                int icon = e.ItemIndex >= 0 && e.ItemIndex < rows.Count ? IconFor(rows[e.ItemIndex]) : -1;
                if (icon >= 0 && icon < icons.Images.Count)
                    icons.Draw(g, r.X + Dpi(8), r.Y + (r.Height - size) / 2, icon);
                text.X += size + Dpi(8);
                text.Width = Math.Max(0, text.Width - size - Dpi(8));
            }
            TextFormatFlags flags = CellFlags | (list.Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
            TextRenderer.DrawText(g, e.SubItem.Text, list.Font, text, e.ColumnIndex == 0 ? Theme.TextPrimary : Theme.TextSecondary, back, flags);
        }

        /// <summary>
        /// 自绘的详细信息列表：系统会在最后一行以下的空白处画出淡色的列分隔线，
        /// 自绘行里没有这些线，空白处单独露出来很突兀。每次绘制后把这块空白重新铺成底色。
        /// </summary>
        private sealed class BlankAreaListView : ListView
        {
            private const int WM_PAINT = 0x000F;

            [StructLayout(LayoutKind.Sequential)]
            private struct RECT { public int Left, Top, Right, Bottom; }

            [DllImport("user32.dll")]
            private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

            /// <summary>空列表时空白从表头下沿开始：表头是子窗口，不能把它一起盖掉。</summary>
            private int HeaderBottom()
            {
                IntPtr header = SendMessage(Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                RECT r;
                if (header == IntPtr.Zero || !GetWindowRect(header, out r)) return 0;
                return PointToClient(new Point(r.Left, r.Bottom)).Y;
            }

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg != WM_PAINT || !IsHandleCreated || VirtualListSize < 0) return;
                int count = VirtualMode ? VirtualListSize : Items.Count;
                int top = count > 0 ? GetItemRect(count - 1).Bottom : HeaderBottom();
                if (top < 0 || top >= ClientSize.Height) return;   // 最后一行在视口上方或下方：没有空白
                using (Graphics g = Graphics.FromHwnd(Handle))
                using (SolidBrush back = new SolidBrush(BackColor))
                    g.FillRectangle(back, 0, top, ClientSize.Width, ClientSize.Height - top);
            }
        }

        private void UpdateSortArrows()
        {
            list.Invalidate();   // 自绘表头按 sortColumn 画箭头；下面同时设置系统标记，供读屏软件识别排序列
            if (!list.IsHandleCreated) return;
            IntPtr header = SendMessage(list.Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
            if (header == IntPtr.Zero) return;
            for (int i = 0; i < list.Columns.Count; i++)
            {
                HDITEM item = new HDITEM { mask = HDI_FORMAT };
                if (SendMessage(header, HDM_GETITEMW, (IntPtr)i, ref item) == IntPtr.Zero) continue;
                item.fmt &= ~(HDF_SORTUP | HDF_SORTDOWN);
                if (i == sortColumn) item.fmt |= sortDescending ? HDF_SORTDOWN : HDF_SORTUP;
                SendMessage(header, HDM_SETITEMW, (IntPtr)i, ref item);
            }
        }

        // ===== 布局与绘制 =====

        private void LayoutChrome()
        {
            EnsureIconSize();
            int buttonY = Dpi(6), buttonH = Dpi(30);
            backRect = new Rectangle(ChromePad, buttonY, Dpi(76), buttonH);
            int buttonWidth = Math.Min(Dpi(96), Math.Max(0, Width - ChromePad - backRect.Right - Dpi(8)));
            externalButton.Bounds = new Rectangle(Width - ChromePad - buttonWidth, buttonY, buttonWidth, buttonH);
            int infoTop = Height - InfoBarH;
            infoBarRect = new Rectangle(0, infoTop, Width, InfoBarH);
            int pillW = PillBtnW * 2;
            int pillTop = infoTop - CardGap - PillH;
            prevRect = new Rectangle((Width - pillW) / 2, pillTop, PillBtnW, PillH);
            nextRect = new Rectangle(prevRect.Right, pillTop, PillBtnW, PillH);
            Rectangle area = ListArea;
            list.Bounds = new Rectangle(area.X + 1, area.Y + 1, Math.Max(0, area.Width - 2), Math.Max(0, area.Height - 2));
            LayoutColumns();
            LayoutCrumbs();
        }

        /// <summary>窄窗口先收窄类型列，再收窄名称列，保留大小和时间的可读性。</summary>
        private void LayoutColumns()
        {
            if (list.Columns.Count < 4) return;
            int size = Dpi(90), time = Dpi(140);
            int available = list.ClientSize.Width - size - time;
            int type = Math.Max(Dpi(90), Math.Min(Dpi(150), available - Dpi(160)));
            int name = Math.Max(Dpi(100), available - type);
            if (list.Columns[0].Width != name) list.Columns[0].Width = name;
            if (list.Columns[1].Width != size) list.Columns[1].Width = size;
            if (list.Columns[2].Width != type) list.Columns[2].Width = type;
            if (list.Columns[3].Width != time) list.Columns[3].Width = time;
        }

        /// <summary>顶部路径：压缩包名 › 文件夹 › …，放不下时从左侧省略。</summary>
        private void LayoutCrumbs()
        {
            crumbs.Clear();
            if (paths.Count == 0) return;
            int left = backRect.Right + Dpi(12), right = externalButton.Left - Dpi(12);
            if (right - left < Dpi(24)) return;
            List<Crumb> chain = new List<Crumb>();
            for (ArchiveEntryInfo node = folder; node != null; node = node.Parent)
                chain.Add(new Crumb { Text = node.Parent == null ? Path.GetFileName(paths[index]) : node.Name, Target = node });
            chain.Reverse();
            if (chain.Count == 0) chain.Add(new Crumb { Text = Path.GetFileName(paths[index]) });
            chain[chain.Count - 1].Target = null;   // 当前目录不可点击

            Font font = Theme.ButtonFont;
            TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            int sep = SeparatorWidth();
            int ellipsis = TextRenderer.MeasureText("…", font, Size.Empty, flags).Width + Dpi(4);
            int[] widths = new int[chain.Count];
            for (int i = 0; i < chain.Count; i++)
                widths[i] = TextRenderer.MeasureText(chain[i].Text, font, Size.Empty, flags).Width + Dpi(4);

            // 从当前目录向左累计，能放下多少段就放多少段
            int available = Math.Max(0, right - left);
            int first = chain.Count - 1, used = widths[first];
            while (first > 0 && used + sep + widths[first - 1] + (first - 1 > 0 ? sep + ellipsis : 0) <= available)
            {
                first--;
                used += sep + widths[first];
            }
            int x = left;
            if (first > 0 && available >= ellipsis + sep + Dpi(24))
            {
                crumbs.Add(new Crumb { Text = "…", Bounds = new Rectangle(x, 0, ellipsis, TopBarH) });
                x += ellipsis + sep;
            }
            for (int i = first; i < chain.Count; i++)
            {
                int w = Math.Min(widths[i], Math.Max(0, right - x));
                chain[i].Bounds = new Rectangle(x, 0, w, TopBarH);
                crumbs.Add(chain[i]);
                x += w + sep;
            }
        }

        private int SeparatorWidth()
        {
            return TextRenderer.MeasureText(" › ", Theme.ButtonFont, Size.Empty,
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChrome();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Background);
            DrawCanvas(g);
            DrawTopBar(g);
            DrawPill(g);
            DrawInfoBar(g);
        }

        private void DrawCanvas(Graphics g)
        {
            Rectangle area = ListArea;
            if (area.Width <= 0 || area.Height <= 0) return;
            using (SolidBrush b = new SolidBrush(Theme.Card)) g.FillRectangle(b, area);
            using (Pen p = new Pen(Theme.Separator, 1)) g.DrawRectangle(p, area);
            if (loading)
                using (SolidBrush b = new SolidBrush(Theme.TextSecondary))
                    Draw.DrawStringCenter(g, "正在读取…", Theme.BodyFont, b, area);
            else if (loadFailed)
                Draw.DrawEmptyState(g, area, "\uE7BA", "无法读取此压缩包", new[] { failureText, "可点右上角「外部打开」尝试查看。" }, DpiHelper.ForControl(this));
            else if (current != null && rows.Count == 0)
                Draw.DrawEmptyState(g, area, "\uE8B7", current.Warning == null ? "压缩包为空" : "没有可显示的条目",
                    current.Warning == null ? null : new[] { current.Warning }, DpiHelper.ForControl(this));
        }

        private void DrawTopBar(Graphics g)
        {
            Draw.DrawBackButton(g, backRect, hovered == Button.Back, pressed == Button.Back, DpiHelper.ForControl(this));
            TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
            int sep = SeparatorWidth();
            for (int i = 0; i < crumbs.Count; i++)
            {
                Crumb crumb = crumbs[i];
                bool last = i == crumbs.Count - 1;
                Color color = last ? Theme.TextPrimary
                    : crumb.Target != null && crumb.Target == hoverCrumb ? Theme.AccentText : Theme.TextSecondary;
                TextRenderer.DrawText(g, crumb.Text, Theme.ButtonFont, crumb.Bounds, color, flags);
                if (!last)
                    TextRenderer.DrawText(g, " › ", Theme.ButtonFont,
                        new Rectangle(crumb.Bounds.Right, 0, sep, TopBarH), Theme.TextTertiary, flags);
            }
        }

        private void DrawPill(Graphics g)
        {
            Rectangle pill = new Rectangle(prevRect.X, prevRect.Y, prevRect.Width + nextRect.Width, PillH);
            Draw.DrawShadow(g, pill, PillH / 2, 0.8f);
            using (SolidBrush b = new SolidBrush(Theme.TooltipBg))
                Draw.FillRoundedRect(g, b, pill, PillH / 2);
            DrawChevron(g, prevRect, true);
            DrawChevron(g, nextRect, false);
        }

        private void DrawChevron(Graphics g, Rectangle r, bool left)
        {
            Button button = left ? Button.Previous : Button.Next;
            if (hovered == button || pressed == button)
            {
                Rectangle hot = Rectangle.Inflate(r, -Dpi(3), -Dpi(3));
                using (SolidBrush b = new SolidBrush(Color.FromArgb(pressed == button ? 60 : 34, Color.White)))
                    Draw.FillRoundedRect(g, b, hot, hot.Height / 2);
            }
            using (Pen p = new Pen(paths.Count < 2 ? Color.FromArgb(90, 255, 255, 255) : Color.White, Dpi(18) / 10F))
            {
                p.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                float cx = r.X + r.Width / 2F;
                float cy = r.Y + r.Height / 2F;
                float dx = left ? Dpi(3) : -Dpi(3);
                g.DrawLine(p, cx + dx, cy - Dpi(6), cx - dx, cy);
                g.DrawLine(p, cx - dx, cy, cx + dx, cy + Dpi(6));
            }
        }

        private void DrawInfoBar(Graphics g)
        {
            using (Pen p = new Pen(Theme.Separator, 1))
                g.DrawLine(p, Dpi(12), infoBarRect.Y, infoBarRect.Right - Dpi(12), infoBarRect.Y);
            int pad = Dpi(16);
            int countW = Dpi(80);
            Rectangle countR = new Rectangle(infoBarRect.Right - pad - countW, infoBarRect.Y, countW, infoBarRect.Height);
            Rectangle textR = new Rectangle(infoBarRect.X + pad, infoBarRect.Y,
                Math.Max(0, countR.Left - Dpi(12) - (infoBarRect.X + pad)), infoBarRect.Height);
            TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            string warning = current == null ? null : current.Warning;
            if (current != null && current.HasEncrypted) warning = warning == null ? "含加密文件" : warning + " · 含加密文件";
            if (warning != null && textR.Width > Dpi(24))
            {
                int inset = Dpi(8), height = Dpi(24);
                int available = textR.Width;
                if (hint != null)
                    available = Math.Max(Dpi(48), available - TextRenderer.MeasureText(g, hint, Theme.BodyFont).Width - inset);
                int width = TextRenderer.MeasureText(g, warning, Theme.CaptionFont).Width + inset * 2;
                if (width > available && current.Warning != null && hint != null)
                {
                    warning = current.HasEncrypted ? "部分未显示 · 含加密文件" : "部分内容未显示";
                    width = TextRenderer.MeasureText(g, warning, Theme.CaptionFont).Width + inset * 2;
                }
                width = Math.Min(width, Math.Min(available, textR.Width));
                Rectangle badge = new Rectangle(textR.X, textR.Y + (textR.Height - height) / 2, width, height);
                using (SolidBrush fill = new SolidBrush(Theme.WarningBg)) Draw.FillRoundedRect(g, fill, badge, Dpi(Theme.RadiusControl));
                TextRenderer.DrawText(g, warning, Theme.CaptionFont, Rectangle.Inflate(badge, -inset, 0), Theme.WarningText, flags);
                textR.X += width + inset;
                textR.Width = Math.Max(0, textR.Width - width - inset);
            }
            if (textR.Width > 0) TextRenderer.DrawText(g, hint ?? (sorting ? "正在按类型排序…" : Summary()), Theme.BodyFont, textR,
                hint == null ? Theme.TextPrimary : Theme.AccentText, flags);
            if (paths.Count > 0)
                TextRenderer.DrawText(g, (index + 1) + " / " + paths.Count, Theme.CaptionFont, countR, Theme.TextSecondary,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        /// <summary>底栏先显示统计，文件名可在顶部路径查看。</summary>
        private string Summary()
        {
            if (paths.Count == 0 || index >= paths.Count) return string.Empty;
            string name = Path.GetFileName(paths[index]);
            if (current == null) return name;
            string text = (current.FolderCount > 0 ? current.FolderCount + " 个文件夹，" : string.Empty) + current.FileCount + " 个文件";
            if (current.SizeUnknown && current.TotalSize == 0) text += " · 解压后大小未知";
            else text += " · 解压后 " + HumanSize(current.TotalSize) + (current.SizeUnknown ? "+" : string.Empty);
            text += " · 压缩包 " + HumanSize(current.ArchiveBytes);
            return text + " · " + name;
        }

        // ===== 交互 =====

        private Button HitButton(Point p, out ArchiveEntryInfo target)
        {
            target = null;
            if (backRect.Contains(p)) return Button.Back;
            if (paths.Count > 1 && prevRect.Contains(p)) return Button.Previous;
            if (paths.Count > 1 && nextRect.Contains(p)) return Button.Next;
            foreach (Crumb crumb in crumbs)
                if (crumb.Target != null && crumb.Bounds.Contains(p)) { target = crumb.Target; return Button.Crumb; }
            return Button.None;
        }

        private void ResetButtons()
        {
            pressed = hovered = Button.None;
            pressedCrumb = hoverCrumb = null;
            Capture = false;
            Cursor = Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.XButton1) { GoUp(); return; }
            if (e.Button == MouseButtons.Right)
            {
                ResetButtons();
                Invalidate();
                RequestResourceContext(PointToScreen(e.Location));
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            pressed = HitButton(e.Location, out pressedCrumb);
            if (pressed != Button.None) { Capture = true; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || pressed == Button.None) return;
            ArchiveEntryInfo target;
            Button hit = HitButton(e.Location, out target);
            bool activate = hit == pressed && target == pressedCrumb;
            ResetButtons();
            Invalidate();
            if (!activate) return;
            if (hit == Button.Back) RequestClose();
            else if (hit == Button.Previous) Step(-1);
            else if (hit == Button.Next) Step(1);
            else if (target != null)
            {
                // 跳到上层目录时选中来时经过的那个子文件夹
                ArchiveEntryInfo from = folder;
                while (from != null && from.Parent != target) from = from.Parent;
                ShowFolder(target, from);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && pressed != Button.None) { ResetButtons(); Invalidate(); }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            ArchiveEntryInfo target;
            Button hit = HitButton(e.Location, out target);
            if (hit == hovered && target == hoverCrumb) return;
            hovered = hit;
            hoverCrumb = target;
            Cursor = hit == Button.None ? Cursors.Default : Cursors.Hand;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hovered == Button.None) return;
            hovered = Button.None;
            hoverCrumb = null;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { RequestClose(); return true; }
            if (keyData == (Keys.Alt | Keys.Left)) { Step(-1); return true; }
            if (keyData == (Keys.Alt | Keys.Right)) { Step(1); return true; }
            if (keyData == Keys.Back || keyData == (Keys.Alt | Keys.Up)) { GoUp(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                loader.Dispose();
                typeSorter.Dispose();
                hintTimer.Dispose();
                list.Dispose();
                icons.Dispose();
                rowSpacer.Dispose();
            }
            base.Dispose(disposing);
        }

        // ===== Win32 =====

        private const int LVM_GETHEADER = 0x101F;
        private const int HDM_GETITEMW = 0x120B;
        private const int HDM_SETITEMW = 0x120C;
        private const uint HDI_FORMAT = 0x0004;
        private const int HDF_SORTDOWN = 0x0200;
        private const int HDF_SORTUP = 0x0400;

        [StructLayout(LayoutKind.Sequential)]
        private struct HDITEM
        {
            public uint mask;
            public int cxy;
            public IntPtr pszText;
            public IntPtr hbm;
            public int cchTextMax;
            public int fmt;
            public IntPtr lParam;
            public int iImage;
            public int iOrder;
            public uint type;
            public IntPtr pvFilter;
            public uint state;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref HDITEM lParam);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hWnd, string appName, string idList);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int StrCmpLogicalW(string a, string b);
    }
}
